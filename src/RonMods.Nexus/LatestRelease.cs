using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <param name="Repository">"owner/name" on GitHub.</param>
/// <param name="Asset">Matches the names of the file for players, never those for developers.</param>
/// <param name="FileOf">Name of that file for a version, as the author has always called it.</param>
/// <param name="ByHand">The file as it is called in messages.</param>
/// <param name="Known">The release of <paramref name="Repository"/> that was looked at.</param>
/// <param name="AlsoKnown">Checksums of other zips that were looked at.</param>
internal sealed record GitHubTool(string Name, string Repository, Regex Asset, Func<string, string> FileOf, Func<string> ByHand, ToolRelease Known, IReadOnlyList<string> AlsoKnown);

/// <summary>
/// Finds and fetches the newest official release of a tool. The file runs code in the game, so it has to match the checksum
/// GitHub publishes, and for a version that was looked at also the one written down in this program. Whenever something is missing
/// it fails and says so: quietly taking an older version instead would not be what the button promises.
/// </summary>
internal sealed partial class LatestRelease
{
    // The answer lists every file of the release and has its notes: 60 KB for UE4SS.
    private const int MaxAnswer = 4 << 20;
    private const int MaxVersion = 60;

    private readonly GitHubTool _tool;
    private readonly HttpMessageHandler _handler;
    private readonly HttpClient _http;
    private readonly string _besideProgram;
    private readonly TimeSpan _silence;
    private readonly Func<GitHubMirrorOptions>? _mirrorOptions;
    private readonly IReadOnlyList<string>? _mirrors;

    public LatestRelease(GitHubTool tool, Func<GitHubMirrorOptions>? mirrorOptions = null)
        : this(tool, new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) }, AppContext.BaseDirectory, TimeSpan.FromSeconds(20), mirrorOptions) { }

    public LatestRelease(GitHubTool tool, HttpMessageHandler handler, string besideProgram, TimeSpan silence,
        Func<GitHubMirrorOptions>? mirrorOptions = null, IReadOnlyList<string>? mirrors = null)
    {
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        (_tool, _handler, _besideProgram, _silence, _mirrorOptions, _mirrors) = (tool, handler, besideProgram, silence, mirrorOptions, mirrors);
    }

    public Task<string> FetchAsync(ToolRelease release, string folder, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        new ReleaseDownload(new(release.Name, "GitHub", release.FileName, release.Url, release.Sha256, release.Size), _handler, _besideProgram, _silence, _mirrorOptions, _mirrors).FetchAsync(folder, progress, ct);

    public async Task<ToolRelease> FindAsync(bool online, CancellationToken ct)
    {
        if (!online && await ReleaseDownload.IsFileAsync(Path.Combine(_besideProgram, _tool.Known.FileName), _tool.Known.Sha256, ct).ConfigureAwait(false)) return _tool.Known;
        try
        {
            using var answer = JsonDocument.Parse(await AskAsync(ct).ConfigureAwait(false));
            return Read(answer.RootElement);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Failed(Tr("GitHub 太久没有回应")); }
        catch (HttpRequestException e) { throw Failed(e.StatusCode is { } code ? Trf($"GitHub 没有说最新版是哪个（{(int)code}）") : Tr("现在连不上 GitHub"), e); }
        catch (IOException e) { throw Failed(Tr("GitHub 的回答读到一半断开了"), e); }
        // InvalidOperationException, KeyNotFoundException: some other JSON.
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { throw Failed(Tr("GitHub 的回答看不懂"), e); }
    }

    private async Task<byte[]> AskAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_silence);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{_tool.Repository}/releases/latest");
        request.Headers.UserAgent.Add(FileFetch.UserAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        using var content = new MemoryStream();
        var buffer = new byte[1 << 16];
        for (int read; (read = await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0;)
        {
            limit.CancelAfter(_silence);
            content.Write(buffer, 0, read);
            if (content.Length > MaxAnswer) throw new JsonException();
        }
        return content.ToArray();
    }

    private ToolRelease Read(JsonElement release)
    {
        // This address never gives another kind. Checked all the same, because only an official release was promised.
        if (IsTrue("prerelease") || IsTrue("draft")) throw Failed(Tr("GitHub 给出的不是正式版"));
        var tag = release.GetProperty("tag_name").GetString() ?? string.Empty;
        if (tag.Length > MaxVersion || !Tag().IsMatch(tag)) throw new FormatException();
        var version = tag.Length > 1 && tag[0] is 'v' or 'V' && char.IsAsciiDigit(tag[1]) ? tag[1..] : tag;

        var files = release.GetProperty("assets").EnumerateArray().Select(a => (Name: a.GetProperty("name").GetString() ?? string.Empty, Asset: a)).Where(a => _tool.Asset.IsMatch(a.Name)).ToList();
        if (files.Where(f => f.Name.Equals(_tool.FileOf(version), StringComparison.OrdinalIgnoreCase)).ToList() is { Count: 1 } exact) files = exact;
        // More than one and none called as usual: nobody can say which of them is meant for players.
        if (files is not [var (name, file)]) throw Failed(Trf($"GitHub 上的最新版 {version} 里没有找到 {_tool.ByHand()}"));

        if (!file.TryGetProperty("digest", out var given) || given.ValueKind != JsonValueKind.String || Digest().Match(given.GetString()!) is not { Success: true } digest)
            throw Failed(Trf($"GitHub 没有公布 {name} 的校验值，没法核对文件"));
        var sha256 = digest.Groups[1].Value.ToLowerInvariant();
        if (version == _tool.Known.Version && sha256 != _tool.Known.Sha256) throw Failed(Trf($"GitHub 上的 {name} 和管理器核对过的不是同一个文件"));

        var url = file.GetProperty("browser_download_url").GetString();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address is not { Scheme: "https", Host: "github.com" }) throw new FormatException();
        var size = file.GetProperty("size").GetInt64();
        return new ToolRelease(_tool.Name, version, name, address.AbsoluteUri, sha256, size, sha256 == _tool.Known.Sha256 || _tool.AlsoKnown.Contains(sha256));

        bool IsTrue(string what) => release.TryGetProperty(what, out var value) && value.ValueKind == JsonValueKind.True;
    }

    private ManagerException Failed(string why, Exception? inner = null) =>
        new(Trf($"{why}，所以没有下载 {_tool.Name}，什么都没有改动。可以再试一次，或者自己从 GitHub 下载 {_tool.ByHand()}，不用解压，直接拖进来。"), inner);

    [GeneratedRegex(@"^[\w.+-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Tag();

    [GeneratedRegex("^sha256:([0-9a-f]{64})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Digest();
}
