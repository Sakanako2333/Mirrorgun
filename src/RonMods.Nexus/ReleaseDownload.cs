using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <param name="Name">What players call it.</param>
/// <param name="Site">Where it is fetched from, as players know it.</param>
/// <param name="Sha256">Lower case. Null for an archive that the site packs anew: then the caller checks what is in it.</param>
/// <param name="MaxBytes">Anything bigger is certainly another file and is not downloaded to the end.</param>
internal sealed record ReleaseFile(string Name, string Site, string FileName, string Url, string? Sha256, long MaxBytes)
{
    /// <summary>What to do with the file after getting it by hand.</summary>
    public bool IsInstaller { get; init; }
    /// <summary>Belongs to something else that the player asked for; the caller says what that means.</summary>
    public bool IsPart { get; init; }
}

/// <summary>
/// Fetches one known release file from its author's site, only when the player asks for it. The file runs code in the game, so nothing
/// but exactly the known file is accepted. A copy beside the program is taken without going online, for players who
/// cannot reach the site.
/// </summary>
internal sealed class ReleaseDownload
{
    private readonly ReleaseFile _file;
    private readonly HttpClient _http;
    private readonly string _besideProgram;
    private readonly TimeSpan _silence;

    public ReleaseDownload(ReleaseFile file)
        : this(file, new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) }, AppContext.BaseDirectory, TimeSpan.FromSeconds(20)) { }

    /// <param name="silence">How long the server may send nothing. There is no limit for the whole file: slow is better than never.</param>
    public ReleaseDownload(ReleaseFile file, HttpMessageHandler handler, string besideProgram, TimeSpan silence)
    {
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        (_file, _besideProgram, _silence) = (file, besideProgram, silence);
    }

    public async Task<string> FetchAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, _file.FileName);
        if (await CopyFromBesideAsync(target, ct).ConfigureAwait(false)) return target;
        try
        {
            await DownloadAsync(target, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Failed(Trf($"{_file.Site} 太久没有回应")); }
        catch (HttpRequestException e) { throw Failed(e.StatusCode is { } code ? Trf($"{_file.Site} 没有给出这个文件（{(int)code}）") : Trf($"现在连不上 {_file.Site}"), e); }
        catch (HttpIOException e) { throw Failed(Tr("下载到一半断开了"), e); }
        if (_file.Sha256 is not null && await HashAsync(target, ct).ConfigureAwait(false) != _file.Sha256) throw NotTheRightFile();
        return target;
    }

    private async Task DownloadAsync(string target, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_silence);
        using var request = new HttpRequestMessage(HttpMethod.Get, _file.Url);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Mirrorgun", typeof(ReleaseDownload).Assembly.GetName().Version?.ToString(3) ?? "0"));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;
        if (total > _file.MaxBytes) throw NotTheRightFile();
        await using var input = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[1 << 16];
        for (long done = 0; ;)
        {
            limit.CancelAfter(_silence);
            var read = await input.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
            if (read == 0) return;
            if ((done += read) > _file.MaxBytes) throw NotTheRightFile();
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            progress?.Report(new OperationProgress(Trf($"正在下载 {_file.Name}…"), done, Math.Max(total, done)));
        }
    }

    private async Task<bool> CopyFromBesideAsync(string target, CancellationToken ct)
    {
        var beside = Path.Combine(_besideProgram, _file.FileName);
        try
        {
            if (_file.Sha256 is null || !File.Exists(beside) || await HashAsync(beside, ct).ConfigureAwait(false) != _file.Sha256) return false;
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

    internal ManagerException NotTheRightFile() => Failed(Tr("下载到的文件和官方公布的不一致，已经丢掉"));

    private ManagerException Failed(string why, Exception? inner = null) => new(_file.IsPart
        ? Trf($"{why}，{_file.Name} 没有下载成功。")
        : _file.IsInstaller
        ? Trf($"{why}，{_file.Name} 没有下载成功，什么都没有改动。可以再试一次，或者自己下载 {_file.FileName}，不用运行，直接拖进来。")
        : Trf($"{why}，{_file.Name} 没有下载成功，什么都没有改动。可以再试一次，或者自己下载 {_file.FileName}，不用解压，直接拖进来。"), inner);
}
