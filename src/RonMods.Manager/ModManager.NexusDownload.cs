using System.Collections.Concurrent;
using RonMods.Contracts;

namespace RonMods.Manager;

// "Mod Manager Download": fetches the file. What happens to it is up to the player, in the same window as for any other archive.
public sealed partial class ModManager
{
    private static readonly TimeSpan KeepDownloads = TimeSpan.FromDays(7);

    /// <summary>On the disk for temporary files, so that Windows can tidy up as well.</summary>
    internal string DownloadsFolder { get; init; } = Path.Combine(Path.GetTempPath(), "Mirrorgun-downloads");

    private readonly ConcurrentDictionary<string, NxmLink> _downloaded = new(StringComparer.OrdinalIgnoreCase);

    public NxmLink? ParseDownloadLink(string? text) => nexusDownloads?.ParseLink(text);

    public async Task<string> DownloadFromNexusAsync(NxmLink link, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        RequireState();
        if (nexusDownloads is null) throw new ManagerException(Tr("这个版本还不能从 Nexus 直接下载。请用浏览器下载，再把文件拖进来。"));
        // Before, not after several gigabytes.
        if (store.LibraryProblem is { } problem) throw new ManagerException(problem);
        var path = await Outside(Tr("从 Nexus 下载"), ct, () =>
        {
            RemoveOldDownloads();
            return nexusDownloads.FetchAsync(link, DownloadsFolder, progress, ct);
        }).ConfigureAwait(false);
        _downloaded[path] = link;
        return path;
    }

    public void DiscardDownload(string path)
    {
        if (_downloaded.TryRemove(path, out _) && Path.GetDirectoryName(path) is { } own) DeleteLeftovers(own);
    }

    /// <summary>Those that were never imported.</summary>
    private void RemoveOldDownloads()
    {
        try
        {
            if (!Directory.Exists(DownloadsFolder)) return;
            foreach (var old in new DirectoryInfo(DownloadsFolder).GetDirectories().Where(d => DateTime.UtcNow - d.LastWriteTimeUtc > KeepDownloads)) DeleteLeftovers(old.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The link says for certain which page and file it is; the name of the file is only a good guess.</summary>
    private PackageAnalysis WithPage(string[] sources, PackageAnalysis analysis)
    {
        if (sources is not [var path] || !_downloaded.TryGetValue(path, out var link)) return analysis;
        var source = analysis.Source;
        // Version and time were read from the name together with the number of the page.
        if (source.NexusModId != link.ModId) source = source with { NexusModId = link.ModId, NexusVersion = null, NexusUploadedAt = null };
        return analysis with { Source = source with { NexusFileId = link.FileId } };
    }
}
