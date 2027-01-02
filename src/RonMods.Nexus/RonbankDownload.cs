using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>The newest ronbank, see <see cref="LatestRelease"/>.</summary>
public sealed partial class RonbankDownload : IRonbankDownload
{
    private readonly LatestRelease _latest;

    public RonbankDownload(Func<GitHubMirrorOptions>? mirrorOptions = null) => _latest = new(Tool(RonbankPaths.KnownReleases[0].ZipSha256), mirrorOptions);
    internal RonbankDownload(HttpMessageHandler handler, string besideProgram, string sha256, TimeSpan silence,
        Func<GitHubMirrorOptions>? mirrorOptions = null, IReadOnlyList<string>? mirrors = null) => _latest = new(Tool(sha256), handler, besideProgram, silence, mirrorOptions, mirrors);

    public Task<ToolRelease> FindAsync(CancellationToken ct, bool online = false) => _latest.FindAsync(online, ct);
    public Task<string> FetchAsync(ToolRelease release, string folder, IProgress<OperationProgress>? progress, CancellationToken ct) => _latest.FetchAsync(release, folder, progress, ct);

    private static GitHubTool Tool(string sha256) => new("ronbank", RonbankPaths.Repository, Asset(), version => $"ronbank-loader-{version}.zip", () => RonbankPaths.DownloadName,
        new("ronbank", RonbankPaths.KnownReleases[0].Version, RonbankPaths.KnownFileName, RonbankPaths.KnownFileUrl, sha256, 155_076, IsKnown: true),
        // Published on Nexus first; the same zip may come to GitHub.
        [.. RonbankPaths.KnownReleases.Skip(1).Select(r => r.ZipSha256)]);

    [GeneratedRegex(@"^ronbank-loader-[\w.+-]+\.zip$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Asset();
}
