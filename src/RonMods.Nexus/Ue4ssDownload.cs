using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>The one UE4SS release this program knows, see <see cref="ReleaseDownload"/>.</summary>
public sealed class Ue4ssDownload : IUe4ssDownload
{
    private readonly ReleaseDownload _download;

    public Ue4ssDownload() => _download = new(Release(Ue4ssPaths.KnownReleases[0].ZipSha256!));
    internal Ue4ssDownload(HttpMessageHandler handler, string besideProgram, string sha256, TimeSpan silence) => _download = new(Release(sha256), handler, besideProgram, silence);

    public Task<string> FetchAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct) => _download.FetchAsync(folder, progress, ct);

    private static ReleaseFile Release(string sha256) => new("UE4SS", "GitHub", Ue4ssPaths.DownloadName, Ue4ssPaths.DownloadUrl, sha256, 64L << 20);
}
