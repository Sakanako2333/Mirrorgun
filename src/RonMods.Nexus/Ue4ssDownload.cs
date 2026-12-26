using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>
/// Fetches the one UE4SS release this program knows from its GitHub page, only when the player asks for it. The file runs
/// code in the game, so nothing but exactly the known file is accepted. A copy beside the program is taken without going
/// online, for players who cannot reach GitHub.
/// </summary>
public sealed class Ue4ssDownload : IUe4ssDownload
{
    private const long MaxBytes = 64 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly string _besideProgram;
    private readonly string _sha256;
    private readonly TimeSpan _silence;

    public Ue4ssDownload() : this(new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) }, AppContext.BaseDirectory,
        Ue4ssPaths.KnownReleases[0].ZipSha256!, TimeSpan.FromSeconds(20)) { }

    /// <param name="silence">How long the server may send nothing. There is no limit for the whole file: slow is better than never.</param>
    internal Ue4ssDownload(HttpMessageHandler handler, string besideProgram, string sha256, TimeSpan silence)
    {
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        (_besideProgram, _sha256, _silence) = (besideProgram, sha256, silence);
    }

    public async Task<string> FetchAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Ue4ssPaths.DownloadName);
        if (await CopyFromBesideAsync(target, ct).ConfigureAwait(false)) return target;
        try
        {
            await DownloadAsync(target, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Failed(Tr("GitHub 太久没有回应")); }
        catch (HttpRequestException e) { throw Failed(e.StatusCode is { } code ? Trf($"GitHub 没有给出这个文件（{(int)code}）") : Tr("现在连不上 GitHub"), e); }
        catch (HttpIOException e) { throw Failed(Tr("下载到一半断开了"), e); }
        if (await HashAsync(target, ct).ConfigureAwait(false) != _sha256) throw Failed(Tr("下载到的文件和官方公布的不一致，已经丢掉"));
        return target;
    }

    private async Task DownloadAsync(string target, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_silence);
        using var request = new HttpRequestMessage(HttpMethod.Get, Ue4ssPaths.DownloadUrl);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Mirrorgun", typeof(Ue4ssDownload).Assembly.GetName().Version?.ToString(3) ?? "0"));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;
        if (total > MaxBytes) throw Failed(Tr("下载到的文件和官方公布的不一致，已经丢掉"));
        await using var input = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[1 << 16];
        for (long done = 0; ;)
        {
            limit.CancelAfter(_silence);
            var read = await input.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
            if (read == 0) return;
            if ((done += read) > MaxBytes) throw Failed(Tr("下载到的文件和官方公布的不一致，已经丢掉"));
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            progress?.Report(new OperationProgress(Tr("正在下载 UE4SS…"), done, Math.Max(total, done)));
        }
    }

    private async Task<bool> CopyFromBesideAsync(string target, CancellationToken ct)
    {
        var beside = Path.Combine(_besideProgram, Ue4ssPaths.DownloadName);
        try
        {
            if (!File.Exists(beside) || await HashAsync(beside, ct).ConfigureAwait(false) != _sha256) return false;
            File.Copy(beside, target, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
    }

    private static ManagerException Failed(string why, Exception? inner = null) =>
        new(Trf($"{why}，UE4SS 没有下载成功，什么都没有改动。可以再试一次，或者自己下载 {Ue4ssPaths.DownloadName}，不用解压，直接拖进来。"), inner);
}
