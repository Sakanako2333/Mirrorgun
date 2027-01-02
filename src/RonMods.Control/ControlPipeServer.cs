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
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(MaxConcurrentClients, MaxConcurrentClients);
    private readonly ConcurrentDictionary<long, Task> _activeConnections = new();
    private readonly object _stateGate = new();
    private readonly Dictionary<long, CancellationTokenSource> _activeDispatches = [];
    private readonly Dictionary<long, CancellationTokenSource> _activeWrites = [];
    private TaskCompletionSource? _idleTcs;
    private Task? _listenTask;
    private long _nextConnectionId;
    private long _nextDispatchId;
    private bool _paused;
    private int _started;
    private int _disposed;

    public ControlPipeServer(string dataRoot, ControlDispatcher dispatcher)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentNullException.ThrowIfNull(dispatcher);

        PipeName = ControlProtocol.PipeNameFor(dataRoot);
        _dispatcher = dispatcher;
    }

    public string PipeName { get; }

    /// <summary>True while at least one dispatched control command is executing or flushing its response.</summary>
    public bool HasInFlightOperations
    {
        get
        {
            lock (_stateGate)
                return _activeDispatches.Count > 0;
        }
    }

    private bool IsClosing
    {
        get
        {
            lock (_stateGate)
                return _paused || Volatile.Read(ref _disposed) != 0;
        }
    }

    public void Listen()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            var token = _stop.Token;
            _listenTask = Task.Run(() => ListenAsync(token));
        }
    }

    /// <summary>
    /// Stops new control requests from starting while the host window is closing, replying immediately with
    /// <c>ServerClosing</c> so CLI <c>--mode auto</c> never mistakes a closing GUI for an absent pipe and falls back to headless.
    /// </summary>
    public void PauseAccepting()
    {
        CancellationTokenSource[] writes;
        lock (_stateGate)
        {
            _paused = true;
            writes = [.. _activeWrites.Values];
        }

        ClampWriteDeadlines(writes);
    }

    /// <summary>Resumes dispatching control requests after a cancelled window close.</summary>
    public void ResumeAccepting()
    {
        lock (_stateGate)
        {
            if (Volatile.Read(ref _disposed) == 0)
                _paused = false;
        }
    }

    /// <summary>Signals cooperative cancellation to all currently executing control commands.</summary>
    public void CancelInFlight()
    {
        CancellationTokenSource[] active;
        CancellationTokenSource[] writes;
        lock (_stateGate)
        {
            active = [.. _activeDispatches.Values];
            writes = [.. _activeWrites.Values];
        }

        foreach (var cts in active)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        ClampWriteDeadlines(writes);
    }

    private static void ClampWriteDeadlines(CancellationTokenSource[] writes)
    {
        foreach (var cts in writes)
        {
            try { cts.CancelAfter(ShutdownWriteTimeout); }
            catch (ObjectDisposedException) { }
        }
    }

    /// <summary>Completes once all currently executing control commands have finished and flushed their responses.</summary>
    public Task WaitForInFlightAsync()
    {
        lock (_stateGate)
        {
            if (_activeDispatches.Count == 0)
                return Task.CompletedTask;
            _idleTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _idleTcs.Task;
        }
    }

    private async Task ListenAsync(CancellationToken stopToken)
    {
        while (!stopToken.IsCancellationRequested)
        {
            try
            {
                await _slots.WaitAsync(stopToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            NamedPipeServerStream? pipe = null;
            var handedOff = false;
            try
            {
                pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipe.WaitForConnectionAsync(stopToken).ConfigureAwait(false);

                var connected = pipe;
                pipe = null;
                handedOff = true;
                TrackConnection(connected, stopToken);
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // Avoid a tight spin if the pipe name is briefly busy or a peer disconnects during handshake.
                try { await Task.Delay(200, stopToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
            finally
            {
                if (pipe is not null)
                    await pipe.DisposeAsync().ConfigureAwait(false);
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
                CancellationTokenSource? dispatchCts = null;
                long dispatchId = 0;
                try
                {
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
                            dispatchCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
                            dispatchCts.CancelAfter(DispatchTimeout);

                            var rejectedClosing = false;
                            lock (_stateGate)
                            {
                                if (_paused || Volatile.Read(ref _disposed) != 0)
                                {
                                    rejectedClosing = true;
                                }
                                else
                                {
                                    dispatchId = ++_nextDispatchId;
                                    _activeDispatches[dispatchId] = dispatchCts;
                                }
                            }

                            if (rejectedClosing)
                            {
                                response = new ControlResponse(
                                    request.Id ?? string.Empty,
                                    false,
                                    _dispatcher.Mode,
                                    null,
                                    "Mirrorgun is closing and no longer accepting control requests.",
                                    "ServerClosing");
                            }
                            else
                            {
                                response = await _dispatcher.DispatchAsync(request, dispatchCts.Token).ConfigureAwait(false);
                            }
                        }
                    }

                    // Use an independent timeout for writing the response so in-flight responses can still flush during shutdown
                    // before signaling idle to any WaitForInFlightAsync() caller. Start with WriteTimeout before registering so a
                    // concurrent PauseAccepting/CancelInFlight clamp to ShutdownWriteTimeout (500ms) can never be overwritten back to 10s.
                    using var writeCts = new CancellationTokenSource(stopToken.IsCancellationRequested || IsClosing ? ShutdownWriteTimeout : WriteTimeout);
                    if (dispatchId != 0)
                    {
                        bool clampNow;
                        lock (_stateGate)
                        {
                            _activeWrites[dispatchId] = writeCts;
                            clampNow = stopToken.IsCancellationRequested || _paused || Volatile.Read(ref _disposed) != 0;
                        }
                        if (clampNow)
                            writeCts.CancelAfter(ShutdownWriteTimeout);
                    }

                    try
                    {
                        await ControlFrameIo.WriteLineAsync(pipe, response, maxBytes: null, writeCts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        if (dispatchId != 0)
                        {
                            lock (_stateGate)
                            {
                                _activeWrites.Remove(dispatchId);
                            }
                        }
                    }
                }
                finally
                {
                    if (dispatchId != 0)
                    {
                        TaskCompletionSource? toComplete = null;
                        lock (_stateGate)
                        {
                            _activeDispatches.Remove(dispatchId);
                            if (_activeDispatches.Count == 0)
                            {
                                toComplete = _idleTcs;
                                _idleTcs = null;
                            }
                        }
                        toComplete?.TrySetResult();
                    }
                    dispatchCts?.Dispose();
                }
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

    private void TrackConnection(NamedPipeServerStream pipe, CancellationToken stopToken)
    {
        var id = Interlocked.Increment(ref _nextConnectionId);
        var task = Task.Run(async () =>
        {
            try
            {
                await HandleConnectionAsync(pipe, stopToken).ConfigureAwait(false);
            }
            finally
            {
                _activeConnections.TryRemove(id, out _);
            }
        });

        _activeConnections[id] = task;
        if (task.IsCompleted)
            _activeConnections.TryRemove(id, out _);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        lock (_stateGate)
        {
            _paused = true;
        }

        _stop.Cancel();
        CancelInFlight();

        // Wait briefly for the accept loop and in-flight responses to wind down without risking UI thread hangs.
        // Normal window closing already pauses acceptance and awaits WaitForInFlightAsync before Dispose runs.
        var pending = new List<Task>();
        if (_listenTask is { IsCompleted: false } listen)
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
