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
    private Task? _listenTask;
    private long _nextConnectionId;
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

        _stop.Cancel();

        // Wait briefly for the accept loop and in-flight responses to wind down without risking UI thread hangs.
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
