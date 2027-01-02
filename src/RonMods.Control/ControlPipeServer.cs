using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace RonMods.Control;

/// <summary>
/// Same-user Windows named pipe server exposing <see cref="ControlDispatcher"/> for hot-reload CLI control
/// while the GUI process is running.
/// </summary>
public sealed class ControlPipeServer : IDisposable
{
    private const int MaxConcurrentClients = 16;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ShutdownWriteTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DispatchTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ShutdownWait = TimeSpan.FromMilliseconds(1500);

    private readonly ControlDispatcher _dispatcher;
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _slots = new(MaxConcurrentClients, MaxConcurrentClients);
    private readonly ConcurrentDictionary<long, Task> _activeConnections = new();
    private CancellationTokenSource? _acceptCts;
    private CancellationTokenSource _inFlightCts = new();
    private NamedPipeServerStream? _listeningPipe;
    private Task _listenTask = Task.CompletedTask;
    private long _nextConnectionId;
    private bool _started;
    private bool _paused;
    private bool _disposed;

    public ControlPipeServer(string dataRoot, ControlDispatcher dispatcher)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentNullException.ThrowIfNull(dispatcher);

        PipeName = ControlProtocol.PipeNameFor(dataRoot);
        _dispatcher = dispatcher;
    }

    public string PipeName { get; }

    /// <summary>True while at least one accepted control pipe request is still being processed.</summary>
    public bool HasInFlightOperations => !_activeConnections.IsEmpty;

    public void Listen()
    {
        lock (_stateLock)
        {
            if (_disposed || _started)
                return;

            _started = true;
            if (!_paused)
                StartListenLoopLocked();
        }
    }

    /// <summary>
    /// Stops accepting new pipe connections while allowing already accepted in-flight requests to finish
    /// or unwind cooperatively when <see cref="CancelInFlight"/> is called.
    /// </summary>
    public void PauseAccepting()
    {
        CancellationTokenSource? toCancel;
        NamedPipeServerStream? listeningPipe;
        lock (_stateLock)
        {
            if (_paused)
                return;

            _paused = true;
            toCancel = _acceptCts;
            _acceptCts = null;
            listeningPipe = _listeningPipe;
            _listeningPipe = null;
        }

        CancelQuietly(toCancel);
        DisposeQuietly(listeningPipe);
    }

    /// <summary>
    /// Resumes accepting new pipe connections after a cancelled window close.
    /// </summary>
    public void ResumeAccepting()
    {
        lock (_stateLock)
        {
            if (_disposed || !_paused)
                return;

            _paused = false;
            if (_inFlightCts.IsCancellationRequested)
            {
                // Intentionally leave the cancelled CTS undisposed (no timer/WaitHandle) so unwinding connections never hit ObjectDisposedException.
                _inFlightCts = new CancellationTokenSource();
            }

            if (_started)
                StartListenLoopLocked();
        }
    }

    /// <summary>
    /// Signals cooperative cancellation to currently in-flight pipe requests.
    /// </summary>
    public void CancelInFlight()
    {
        CancellationTokenSource toCancel;
        lock (_stateLock)
        {
            toCancel = _inFlightCts;
        }

        CancelQuietly(toCancel);
    }

    /// <summary>
    /// Waits until all accepted in-flight pipe requests have completed and flushed their responses.
    /// </summary>
    public async Task WaitForInFlightAsync()
    {
        while (true)
        {
            var pending = _activeConnections.Values.Where(t => !t.IsCompleted).ToArray();
            if (pending.Length == 0)
                return;

            try
            {
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Individual connection tasks isolate and swallow their own errors.
            }
        }
    }

    private void StartListenLoopLocked()
    {
        var acceptCts = new CancellationTokenSource();
        _acceptCts = acceptCts;
        var previous = _listenTask;
        _listenTask = Task.Run(() => RunListenLoopAsync(previous, acceptCts));
    }

    private async Task RunListenLoopAsync(Task previous, CancellationTokenSource acceptCts)
    {
        try
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Previous listen loop handles its own errors.
            }

            if (!acceptCts.IsCancellationRequested)
                await ListenAsync(acceptCts.Token).ConfigureAwait(false);
        }
        finally
        {
            acceptCts.Dispose();
        }
    }

    private async Task ListenAsync(CancellationToken acceptToken)
    {
        while (!acceptToken.IsCancellationRequested)
        {
            try
            {
                await _slots.WaitAsync(acceptToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            NamedPipeServerStream? pipe = null;
            var handedOff = false;
            try
            {
                lock (_stateLock)
                {
                    if (_disposed || _paused || acceptToken.IsCancellationRequested)
                        return;

                    // Create and register the server instance inside _stateLock so PauseAccepting/Dispose
                    // can never race against a newly created pipe before _listeningPipe is recorded.
                    pipe = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.InOut,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    _listeningPipe = pipe;
                }

                await pipe.WaitForConnectionAsync(acceptToken).ConfigureAwait(false);

                lock (_stateLock)
                {
                    if (ReferenceEquals(_listeningPipe, pipe))
                        _listeningPipe = null;
                }

                var connected = pipe;
                pipe = null;
                if (TryAcceptConnection(connected))
                    handedOff = true;
                else
                    await connected.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception) when (acceptToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // Avoid a tight spin if the pipe name is briefly busy or a peer disconnects during handshake.
                try { await Task.Delay(200, acceptToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
            finally
            {
                if (pipe is not null)
                {
                    lock (_stateLock)
                    {
                        if (ReferenceEquals(_listeningPipe, pipe))
                            _listeningPipe = null;
                    }
                    await pipe.DisposeAsync().ConfigureAwait(false);
                }
                if (!handedOff)
                    _slots.Release();
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken stopToken)
    {
        try
        {
            await using (pipe)
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
                readCts.CancelAfter(ReadTimeout);

                var frame = await ControlFrameIo.ReadLineAsync(pipe, ControlProtocol.MaxFrameBytes, readCts.Token).ConfigureAwait(false);
                if (frame.Status == FrameReadStatus.EndOfStream)
                    return;

                ControlResponse response;
                if (frame.Status == FrameReadStatus.TooLarge)
                {
                    response = new ControlResponse(
                        string.Empty,
                        false,
                        _dispatcher.Mode,
                        null,
                        $"Request frame exceeds maximum size of {ControlProtocol.MaxFrameBytes} bytes.",
                        "FrameTooLarge");
                }
                else
                {
                    ControlRequest? request = null;
                    string? parseError = null;
                    try
                    {
                        request = JsonSerializer.Deserialize<ControlRequest>(frame.Line!, ControlProtocol.Json);
                        if (request is null)
                            parseError = "Request frame deserialized to null.";
                    }
                    catch (JsonException ex)
                    {
                        parseError = $"Malformed JSON request: {ex.Message}";
                    }

                    if (request is null)
                    {
                        response = new ControlResponse(string.Empty, false, _dispatcher.Mode, null, parseError, nameof(JsonException));
                    }
                    else
                    {
                        using var dispatchCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
                        dispatchCts.CancelAfter(DispatchTimeout);
                        response = await _dispatcher.DispatchAsync(request, dispatchCts.Token).ConfigureAwait(false);
                    }
                }

                // Use an independent timeout for writing the response so in-flight responses can still flush during shutdown.
                using var writeCts = new CancellationTokenSource(stopToken.IsCancellationRequested ? ShutdownWriteTimeout : WriteTimeout);
                await ControlFrameIo.WriteLineAsync(pipe, response, maxBytes: null, writeCts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // A broken or misbehaving client connection must never terminate the server loop.
        }
        finally
        {
            _slots.Release();
        }
    }

    private bool TryAcceptConnection(NamedPipeServerStream pipe)
    {
        long id;
        CancellationToken inFlightToken;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_stateLock)
        {
            if (_disposed || _paused)
                return false;

            id = Interlocked.Increment(ref _nextConnectionId);
            _activeConnections[id] = done.Task;
            inFlightToken = _inFlightCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await HandleConnectionAsync(pipe, inFlightToken).ConfigureAwait(false);
            }
            finally
            {
                _activeConnections.TryRemove(id, out _);
                done.TrySetResult();
            }
        });

        return true;
    }

    public void Dispose()
    {
        CancellationTokenSource? acceptToCancel;
        CancellationTokenSource inFlightToCancel;
        NamedPipeServerStream? listeningPipe;
        Task listen;
        lock (_stateLock)
        {
            if (_disposed)
                return;

            _disposed = true;
            _paused = true;
            acceptToCancel = _acceptCts;
            _acceptCts = null;
            listeningPipe = _listeningPipe;
            _listeningPipe = null;
            inFlightToCancel = _inFlightCts;
            listen = _listenTask;
        }

        CancelQuietly(acceptToCancel);
        DisposeQuietly(listeningPipe);
        CancelQuietly(inFlightToCancel);

        // Wait briefly for the accept loop and any remaining connections to wind down without risking UI thread hangs.
        // Normal window closing already pauses acceptance and awaits WaitForInFlightAsync before Dispose runs.
        var pending = new List<Task>();
        if (!listen.IsCompleted)
            pending.Add(listen);
        foreach (var task in _activeConnections.Values)
        {
            if (!task.IsCompleted)
                pending.Add(task);
        }

        if (pending.Count == 0)
            return;

        try
        {
            Task.WaitAll(pending.ToArray(), ShutdownWait);
        }
        catch (AggregateException)
        {
            // Listener and connection loops handle their own errors.
        }
    }

    private static void CancelQuietly(CancellationTokenSource? cts)
    {
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static void DisposeQuietly(NamedPipeServerStream? pipe)
    {
        if (pipe is null)
            return;

        try
        {
            pipe.Dispose();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or IOException)
        {
        }
    }
}

internal enum FrameReadStatus
{
    Ok,
    EndOfStream,
    TooLarge,
}

internal readonly record struct FrameReadResult(FrameReadStatus Status, string? Line);

internal static class ControlFrameIo
{
    public static async Task<FrameReadResult> ReadLineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0)
                return new FrameReadResult(FrameReadStatus.EndOfStream, null);

            var newline = Array.IndexOf(chunk, (byte)'\n', 0, read);
            var toCopy = newline >= 0 ? newline : read;
            if (buffer.Length + toCopy > maxBytes)
                return new FrameReadResult(FrameReadStatus.TooLarge, null);

            if (toCopy > 0)
                buffer.Write(chunk, 0, toCopy);

            if (newline >= 0)
            {
                var span = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
                if (span.Length > 0 && span[^1] == (byte)'\r')
                    span = span[..^1];
                return new FrameReadResult(FrameReadStatus.Ok, Encoding.UTF8.GetString(span));
            }
        }
    }

    public static async Task WriteLineAsync<T>(Stream stream, T value, int? maxBytes, CancellationToken ct)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value, ControlProtocol.Json);
        var frameLength = json.Length + 1;
        if (maxBytes is { } limit && frameLength > limit)
            throw new InvalidOperationException($"Serialized control frame ({frameLength} bytes) exceeds maximum size ({limit} bytes).");

        var frame = new byte[frameLength];
        Buffer.BlockCopy(json, 0, frame, 0, json.Length);
        frame[json.Length] = (byte)'\n';
        await stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}
