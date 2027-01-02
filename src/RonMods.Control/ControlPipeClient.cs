using System.IO.Pipes;
using System.Text.Json;

namespace RonMods.Control;

/// <summary>
/// Same-user Windows named pipe client for talking to a running Mirrorgun GUI control server.
/// </summary>
public static class ControlPipeClient
{
    private const int MaxResponseBytes = 16 * ControlProtocol.MaxFrameBytes;
    private static readonly TimeSpan DefaultIoTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Attempts to send a request to a running GUI instance sharing <paramref name="dataRoot"/>.
    /// Returns <see langword="null"/> if no control server is listening or reachable during connection.
    /// </summary>
    public static async Task<ControlResponse?> TrySendAsync(
        string dataRoot,
        ControlRequest request,
        int connectTimeoutMs = 300,
        TimeSpan? ioTimeout = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegative(connectTimeoutMs);

        var pipeName = ControlProtocol.PipeNameFor(dataRoot);
        await using var pipe = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        try
        {
            await pipe.ConnectAsync(connectTimeoutMs, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }

        var timeout = ioTimeout ?? DefaultIoTimeout;
        using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout != Timeout.InfiniteTimeSpan)
            ioCts.CancelAfter(timeout);

        await ControlFrameIo.WriteLineAsync(pipe, request, ControlProtocol.MaxFrameBytes, ioCts.Token).ConfigureAwait(false);

        var frame = await ControlFrameIo.ReadLineAsync(pipe, MaxResponseBytes, ioCts.Token).ConfigureAwait(false);
        return frame.Status switch
        {
            FrameReadStatus.Ok => JsonSerializer.Deserialize<ControlResponse>(frame.Line!, ControlProtocol.Json)
                ?? throw new InvalidDataException("Control server returned an empty response frame."),
            FrameReadStatus.TooLarge => throw new IOException($"Control server response exceeded maximum size of {MaxResponseBytes} bytes."),
            _ => throw new IOException("Control pipe closed before a complete response frame was received."),
        };
    }
}
