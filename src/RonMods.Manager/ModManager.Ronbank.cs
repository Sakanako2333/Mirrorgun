using System.Security.Cryptography;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    private const string BankLoaderName = "ronbank";

    /// <summary>How many files with the name of a loader are looked at in one archive.</summary>
    private const int MaxDllCandidates = 8;

    /// <summary>Replaced in tests, which cannot have a file with the hash of a real release.</summary>
    internal IReadOnlyList<RonbankRelease> RonbankReleases { get; init; } = RonbankPaths.KnownReleases;

    /// <summary>ronbank or ReShade in an archive.</summary>
    /// <param name="Entry">Path in the archive.</param>
    private sealed record FoundDll(string Entry, string Sha256);

    // ---- import ----

    /// <summary>
    /// Other tools use the names dsound.dll and dxgi.dll too, so only the content tells. Whatever goes wrong here, the import goes on
    /// as if there were no such file: it then counts as one of an unknown tool, which is never installed.
    /// </summary>
    /// <param name="hash">Gets a file on the disk; null when it is something else.</param>
    private Task<FoundDll?> FindDll(string[] sources, PackageListing listing, IReadOnlyList<string> names, long maxSize, Func<string, string?> hash, CancellationToken ct) =>
        LookInside(sources, listing.Entries.Where(e => e.Size <= maxSize && names.Any(n => IsNamed(e.Path, n))).Select(e => e.Path)
            .OrderBy(p => p.Count(c => c == '/')).ThenBy(p => p, StringComparer.Ordinal).Take(MaxDllCandidates).ToArray(), open =>
                open.Select(f => hash(f.Path) is { } sha ? new FoundDll(f.Entry, sha) : null).FirstOrDefault(f => f is not null), ct);

    /// <summary>Unpacks a few small files for a moment. Null when there are none, or when that failed for any reason but cancelling.</summary>
    /// <param name="read">Gets the entries, in the order they were given, with their places on the disk. A file may be gone: virus scanners are quick.</param>
    private async Task<T?> LookInside<T>(string[] sources, IReadOnlyList<string> candidates, Func<IEnumerable<(string Entry, string Path)>, T?> read, CancellationToken ct) where T : class
    {
        if (candidates.Count == 0) return null;
        string? staging = null;
        try
        {
            if (LibraryMissing) return null;
            staging = store.CreateStagingFolder();
            await archives.ExtractAsync(sources, candidates.ToHashSet(StringComparer.Ordinal), staging, null, ct).ConfigureAwait(false);
            return read(candidates.Select(entry => (entry, InStaging(staging, entry))));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (staging is not null) DeleteLeftovers(staging);
        }
    }

    private static bool IsNamed(string path, string name) => path[(path.LastIndexOf('/') + 1)..].Equals(name, StringComparison.OrdinalIgnoreCase);

    private RonbankCheck CheckOf(string sha256) => new(RonbankReleases.FirstOrDefault(r => r.DllSha256 == sha256)?.Version);

    /// <summary>Null when the file is not ronbank, or is gone because a virus scanner took it.</summary>
    private static string? RonbankHash(string path) => ReadMarked(path, RonbankPaths.ContentMark, RonbankPaths.MaxDllSize) is { } content ? Convert.ToHexStringLower(SHA256.HashData(content)) : null;

    private static byte[]? ReadMarked(string path, string mark, long maxSize)
    {
        if (new FileInfo(path) is not { Exists: true } file || file.Length > maxSize) return null;
        var content = File.ReadAllBytes(path);
        return content.AsSpan().IndexOf(Encoding.ASCII.GetBytes(mark)) < 0 ? null : content;
    }

    private Task<ModPackage> KeepBankLoader(Op op, ImportSession import, BundledBankLoader loader, bool trusted, ModSource source, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var files = loader.Files.Where(f => f.Target is not null && RonbankPaths.Fits(f.Target)).Select(f => new ModFile(f.SourcePath, FileKind.BankLoader, f.Target, f.Size, true)).ToArray();
        if (import.RonbankDll is not { } found || files.All(f => f.LibraryPath != found.Entry))
            throw new ManagerException(Trf($"这个压缩包里没有找到可以用的 ronbank，Mod 库没有改动。请下载 {RonbankPaths.DownloadName}，不用解压，直接拖进来。"));
        var check = CheckOf(found.Sha256);
        if (!check.IsKnown && !trusted && import.Release is null)
            throw new ManagerException(Trf($"没有核对过这个版本的 ronbank，它会在游戏里运行代码，所以没有收下，Mod 库没有改动。确定要用，请单独导入它，并在导入窗口里勾选同意；也可以改用 GitHub 上最新的 {RonbankPaths.DownloadName}。"));
        return Keep(op, import, files, staging =>
        {
            // The archive may have changed since the player saw what it is.
            if (RonbankHash(InStaging(staging, found.Entry)) != found.Sha256)
                throw new ManagerException(Tr("这次解压出来的 dsound.dll 和刚才检查的不一样，所以没有收下，Mod 库没有改动。请重新选择文件导入。"));
            return store.SetBankLoader(staging, import.Release?.Version ?? check.Version, source, files);
        }, progress, ct);
    }

    public Task<ToolRelease> FindRonbankAsync(CancellationToken ct, bool online = false) =>
        Find(Tr("查 ronbank 的最新版"), RonbankPaths.DownloadName, ronbankDownload is null ? null : stop => ronbankDownload.FindAsync(stop, online), ct);

    public Task<ModPackage> DownloadRonbankAsync(ToolRelease release, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Download(Tr("下载 ronbank"), RonbankPaths.DownloadName, ronbankDownload is null ? null : (folder, report, stop) => ronbankDownload.FetchAsync(release, folder, report, stop), session =>
        {
            // The file was checked, so it is ronbank. Only taking it out of the zip can have failed.
            if (!session.Analysis.IsBankLoaderOnly)
                throw new ManagerException(Tr("ronbank 已经下载，但解压出来的 dsound.dll 读不到，可能被杀毒软件拦下了，Mod 库没有改动。请在杀毒软件里允许它，再下载一次。"));
            session.Release = release;
        }, progress, ct);

    public Task RemoveRonbankAsync() => Enqueue(Tr("移除 ronbank"), op =>
    {
        RequireLibrary();
        if (store.BankLoader is null) return;
        op.Mutated = true;
        store.RemoveBankLoader();
    });

    // ---- what goes into the game ----

    /// <summary>Ours is installed only when the place is free. Without it the sounds are silent, which is no reason to hold back a mod.</summary>
    private void AddRonbank(List<DesiredFile> files, ModPackage[] free, RonbankFound? found, bool libraryThere)
    {
        if (found is not (RonbankFound.None or RonbankFound.Managed) || !free.Any(m => m.NeedsRonbank)) return;
        files.AddRange(FilesOf(Usable(store.BankLoader, libraryThere), BankLoaderName, FileKind.BankLoader));
    }

    private IEnumerable<DesiredFile> FilesOf(ModPackage? loader, string name, FileKind kind) => loader is null ? [] : loader.InstallFiles.Where(f => f.Kind == kind)
        .Select(f => new DesiredFile(loader.Id, name, store.GetSourcePath(loader, f), f.Target!, kind, f.Size));

    /// <summary>A copy that lost files or was changed cannot be used. It is reported as missing, so that the player is offered a new one.</summary>
    private ModPackage? Usable(ModPackage? loader, bool libraryThere) => loader is not null && (!libraryThere || IsUnchanged(loader)) ? loader : null;

    /// <summary>It runs in the game, so what goes there has to be the very file the player agreed to. Small enough to be read every time.</summary>
    private bool IsUnchanged(ModPackage loader) => FilesThere(loader) && loader.InstallFiles.All(file => IsUnchanged(loader, file));

    private RonbankStatus RonbankNow(RonbankFound found, int neededBy, bool libraryThere) => new(found, Usable(store.BankLoader, libraryThere), neededBy);

    private void AddRonbankNotices(List<string> notices, RonbankStatus ronbank, Wanted? wanted, DeploymentPreview? preview)
    {
        if (ronbank.NeededBy == 0) return;
        if (ronbank.IsBlocked)
            notices.Add(Tr("游戏 Win64 文件夹里的 dsound.dll 是别的工具的，或者读不出来。ronbank 也要用这个位置，管理器不会覆盖它，所以有些 Mod 的声音不会播放。想听到这些声音，请先停用或卸载那个工具，再点“刷新”。"));
        if (ronbank.Loader is null && store.BankLoader is not null && ronbank.Game is RonbankFound.None or RonbankFound.Managed)
            notices.Add(Trf($"Mod 库里的 ronbank 少了文件，或者和导入时不一样了（可能是杀毒软件动过），所以不能再用它。没有 ronbank，有些 Mod 的声音不会播放。请重新下载 {RonbankPaths.DownloadName}，不用解压，直接拖进来；如果又少了，请在杀毒软件里允许它。")
                + (ronbank.Game == RonbankFound.Managed ? Tr("在那之前点“应用”，游戏里的那份也会取出来。") : string.Empty));
        if (wanted?.TooLong.GetValueOrDefault(IModStore.BankLoaderId) is { } tooLong)
            notices.Add(Trf($"ronbank 放不进这个游戏文件夹，所以没有安装，有些 Mod 的声音不会播放。{tooLong}"));
        if (wanted?.Unreadable.GetValueOrDefault(IModStore.BankLoaderId) is { } unreadable)
            notices.Add(Trf($"ronbank 有文件读不了，所以这次没有安装，有些 Mod 的声音可能不会播放。{unreadable}"));
        if (GoneFromGame(wanted, preview, IModStore.BankLoaderId).Length > 0)
            notices.Add(Tr("游戏里 ronbank 的 dsound.dll 不见了，可能被杀毒软件隔离了，有些 Mod 的声音现在不会播放。点“应用”会重新放回去；如果又不见了，请在杀毒软件里允许它。"));
    }
}
