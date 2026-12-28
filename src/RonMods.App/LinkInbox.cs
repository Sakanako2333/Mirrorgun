using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace RonMods.App;

/// <summary>
/// Windows starts the program again for every link. The new one gives the link to a window that is open already and leaves.
/// Only programs of the same user get through, and what arrives is as little trusted as any link.
/// </summary>
internal sealed class LinkInbox : IDisposable
{
    private const int MaxBytes = 16 * 1024;
    private const byte Taken = 1;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private readonly string _name;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly Queue<string> _waiting = new();
    private Action<string>? _open;

    /// <param name="dataRoot">One inbox for each data folder, so that a test never meets the real program.</param>
    public LinkInbox(string dataRoot) => _name = NameFor(dataRoot);

    private static string NameFor(string dataRoot) =>
        "Mirrorgun-nxm-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataRoot).ToUpperInvariant())))[..16];

    /// <summary>True when an open window took the link.</summary>
    public static bool Send(string dataRoot, string link)
    {
        try
        {
            using var limit = new CancellationTokenSource(Patience);
            using var pipe = new NamedPipeClientStream(".", NameFor(dataRoot), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            // There is nobody most of the time, and the player waits for the window.
            pipe.Connect(300);
            // The click was in the browser, so only this new program may bring a window to the front, and it hands that on.
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1);
            return SendAsync(pipe, link, limit.Token).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException) { return false; }
    }

    private static async Task<bool> SendAsync(NamedPipeClientStream pipe, string link, CancellationToken ct)
    {
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(link + "\n"), ct).ConfigureAwait(false);
        var answer = new byte[1];
        return await pipe.ReadAsync(answer, ct).ConfigureAwait(false) == 1 && answer[0] == Taken;
    }

    /// <summary>Starts at once; links are kept until <see cref="Open"/>, because the window takes a moment.</summary>
    public void Listen() => _ = Task.Run(ListenAsync);

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(Patience);
                if (await ReadLineAsync(pipe, limit.Token).ConfigureAwait(false) is not { Length: > 0 } link) continue;
                await pipe.WriteAsync(new[] { Taken }, limit.Token).ConfigureAwait(false);
                Take(link);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                // One bad visitor, or the name is taken; without a pause that would go round without end.
                try { await Task.Delay(200, _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private static async Task<string?> ReadLineAsync(Stream from, CancellationToken ct)
    {
        var bytes = new byte[MaxBytes];
        for (var length = 0; length < bytes.Length;)
        {
            var read = await from.ReadAsync(bytes.AsMemory(length), ct).ConfigureAwait(false);
            if (read == 0) return null;
            var end = bytes.AsSpan(length, read).IndexOf((byte)'\n');
            if (end >= 0) return Encoding.UTF8.GetString(bytes, 0, length + end);
            length += read;
        }
        return null;
    }

    /// <summary>Also for the link this program was started with.</summary>
    public void Take(string link)
    {
        Action<string>? open;
        lock (_gate)
        {
            open = _open;
            if (open is null) _waiting.Enqueue(link);
        }
        open?.Invoke(link);
    }

    /// <param name="open">Called on any thread.</param>
    public void Open(Action<string> open)
    {
        string[] waiting;
        lock (_gate)
        {
            _open = open;
            waiting = [.. _waiting];
            _waiting.Clear();
        }
        foreach (var link in waiting) open(link);
    }

    public void Dispose() => _stop.Cancel();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
