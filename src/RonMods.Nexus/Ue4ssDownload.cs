using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>The newest UE4SS, see <see cref="LatestRelease"/>.</summary>
public sealed partial class Ue4ssDownload : IUe4ssDownload
{
    private readonly LatestRelease _latest;

    public Ue4ssDownload(Func<GitHubMirrorOptions>? mirrorOptions = null) => _latest = new(Tool(Ue4ssPaths.KnownReleases[0].ZipSha256!), mirrorOptions);
    internal Ue4ssDownload(HttpMessageHandler handler, string besideProgram, string sha256, TimeSpan silence,
        Func<GitHubMirrorOptions>? mirrorOptions = null, IReadOnlyList<string>? mirrors = null) => _latest = new(Tool(sha256), handler, besideProgram, silence, mirrorOptions, mirrors);

    public Task<ToolRelease> FindAsync(CancellationToken ct, bool online = false) => _latest.FindAsync(online, ct);
    public Task<string> FetchAsync(ToolRelease release, string folder, IProgress<OperationProgress>? progress, CancellationToken ct) => _latest.FetchAsync(release, folder, progress, ct);

    private static GitHubTool Tool(string sha256) => new("UE4SS", Ue4ssPaths.Repository, Asset(), version => $"UE4SS_v{version}.zip", () => Ue4ssPaths.DownloadName,
        new("UE4SS", Ue4ssPaths.KnownReleases[0].Version, Ue4ssPaths.KnownFileName, Ue4ssPaths.KnownFileUrl, sha256, 8_758_673, IsKnown: true), []);

    // The same release has zDEV-UE4SS_v….zip, zCustomGameConfigs.zip and zMapGenBP.zip for developers.
    [GeneratedRegex(@"^UE4SS_v[\w.+-]+\.zip$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Asset();
}
