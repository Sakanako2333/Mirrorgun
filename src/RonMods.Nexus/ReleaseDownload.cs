using System.Net.Sockets;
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
/// Fetches one release file from its author's site (with optional HTTPS mirror fallback for github.com), only when the
/// player asks for it. The file runs code in the game, so nothing but exactly the file with this checksum (or caller-verified
/// per-file checksums) is accepted. A copy beside the program is taken without going online, for players who cannot reach the site.
/// </summary>
internal sealed class ReleaseDownload
{
    private readonly ReleaseFile _file;
    private readonly HttpClient _http;
    private readonly string _besideProgram;
    private readonly TimeSpan _silence;
    private readonly Func<GitHubMirrorOptions>? _mirrorOptions;
    private readonly IReadOnlyList<string>? _mirrors;

    public ReleaseDownload(ReleaseFile file, Func<GitHubMirrorOptions>? mirrorOptions = null)
        : this(file, new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(8) }, AppContext.BaseDirectory, TimeSpan.FromSeconds(20), mirrorOptions) { }

    /// <param name="silence">How long the server may send nothing. There is no limit for the whole file: slow is better than never.</param>
    public ReleaseDownload(ReleaseFile file, HttpMessageHandler handler, string besideProgram, TimeSpan silence,
        Func<GitHubMirrorOptions>? mirrorOptions = null, IReadOnlyList<string>? mirrors = null)
    {
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        (_file, _besideProgram, _silence, _mirrorOptions, _mirrors) = (file, besideProgram, silence, mirrorOptions, mirrors);
    }

    public Task<string> FetchAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        FetchAsync(folder, progress, ct, verify: null);

    /// <param name="verify">
    /// Optional content validator run on the downloaded file before accepting it. Returning false discards the file and
    /// falls back to the next candidate route (for archives whose per-file checksums are verified after extraction).
    /// </param>
    public async Task<string> FetchAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct, Func<string, CancellationToken, Task<bool>>? verify)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, _file.FileName);
        if (await CopyFromBesideAsync(target, ct).ConfigureAwait(false))
        {
            if (verify is null || await verify(target, ct).ConfigureAwait(false)) return target;
            TryDelete(target);
        }

        var original = new Uri(_file.Url);
        var routes = GitHubMirrors.Plan(original, _mirrorOptions?.Invoke(), _mirrors);
        ManagerException? firstError = null;
        ManagerException? directError = null;

        void Record(GitHubRoute route, ManagerException error)
        {
            firstError ??= error;
            if (!route.IsMirror) directError ??= error;
        }

        foreach (var route in routes)
        {
            ct.ThrowIfCancellationRequested();
            var part = Path.Combine(folder, $"{_file.FileName}.{Guid.NewGuid():N}.part");
            try
            {
                var label = route.IsMirror ? Trf($"正在通过镜像下载 {_file.Name}…") : Trf($"正在下载 {_file.Name}…");
                var address = route.Apply(original);
                var withinLimit = await FileFetch.SaveAsync(_http, address, part, _file.MaxBytes, _silence,
                    (done, total) => progress?.Report(new OperationProgress(label, done, Math.Max(total, done))), ct).ConfigureAwait(false);
                if (!withinLimit)
                {
                    Record(route, NotTheRightFile());
                    continue;
                }
                if (_file.Sha256 is not null && await HashAsync(part, ct).ConfigureAwait(false) != _file.Sha256)
                {
                    Record(route, NotTheRightFile());
                    continue;
                }
                if (verify is not null && !await verify(part, ct).ConfigureAwait(false))
                {
                    Record(route, NotTheRightFile());
                    continue;
                }
                File.Move(part, target, overwrite: true);
                return target;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                Record(route, Failed(Trf($"{_file.Site} 太久没有回应")));
            }
            catch (HttpRequestException e)
            {
                Record(route, Failed(e.StatusCode is { } code ? Trf($"{_file.Site} 没有给出这个文件（{(int)code}）") : Trf($"现在连不上 {_file.Site}"), e));
            }
            catch (IOException e) when (e is HttpIOException || e.InnerException is SocketException)
            {
                Record(route, Failed(Tr("下载到一半断开了"), e));
            }
            finally
            {
                TryDelete(part);
            }
        }

        throw directError ?? firstError ?? Failed(Trf($"现在连不上 {_file.Site}"));
    }

    private async Task<bool> CopyFromBesideAsync(string target, CancellationToken ct)
    {
        var beside = Path.Combine(_besideProgram, _file.FileName);
        try
        {
            if (_file.Sha256 is not { } sha256 || !await IsFileAsync(beside, sha256, ct).ConfigureAwait(false)) return false;
            File.Copy(beside, target, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>False also when it is not there or cannot be read.</summary>
    internal static async Task<bool> IsFileAsync(string path, string sha256, CancellationToken ct)
    {
        try { return File.Exists(path) && await HashAsync(path, ct).ConfigureAwait(false) == sha256; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal ManagerException NotTheRightFile() => Failed(Tr("下载到的文件和官方公布的不一致，已经丢掉"));

    private ManagerException Failed(string why, Exception? inner = null) => new(_file.IsPart
        ? Trf($"{why}，{_file.Name} 没有下载成功。")
        : _file.IsInstaller
        ? Trf($"{why}，{_file.Name} 没有下载成功，什么都没有改动。可以再试一次，或者自己下载 {_file.FileName}，不用运行，直接拖进来。")
        : Trf($"{why}，{_file.Name} 没有下载成功，什么都没有改动。可以再试一次，或者自己下载 {_file.FileName}，不用解压，直接拖进来。"), inner);
}
