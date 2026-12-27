using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>The one ronbank release this program knows, see <see cref="ReleaseDownload"/>.</summary>
public sealed class RonbankDownload : IRonbankDownload
{
    private readonly ReleaseDownload _download;

    public RonbankDownload() => _download = new(Release(RonbankPaths.KnownReleases[0].ZipSha256));
    internal RonbankDownload(HttpMessageHandler handler, string besideProgram, string sha256, TimeSpan silence) => _download = new(Release(sha256), handler, besideProgram, silence);

    public Task<string> FetchAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct) => _download.FetchAsync(folder, progress, ct);

    // The zip has 0.2 MB.
    private static ReleaseFile Release(string sha256) => new("ronbank", "GitHub", RonbankPaths.DownloadName, RonbankPaths.DownloadUrl, sha256, 8L << 20);
}
