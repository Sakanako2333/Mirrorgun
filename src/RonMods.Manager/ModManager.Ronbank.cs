using System.Security.Cryptography;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    private const string BankLoaderName = "ronbank";

    /// <summary>How many files called dsound.dll are looked at in one archive.</summary>
    private const int MaxRonbankCandidates = 8;

    /// <summary>Replaced in tests, which cannot have a file with the hash of a real release.</summary>
    internal IReadOnlyList<RonbankRelease> RonbankReleases { get; init; } = RonbankPaths.KnownReleases;

    /// <param name="Entry">Path in the archive.</param>
    private sealed record FoundRonbank(string Entry, string Sha256, RonbankCheck Check);

    // ---- import ----

    /// <summary>
    /// Other tools use the name dsound.dll too, so only the content tells. Whatever goes wrong here, the import goes on as
    /// if there were no ronbank: the file then counts as one of an unknown tool, which is never installed.
    /// </summary>
    private async Task<FoundRonbank?> FindRonbank(string[] sources, PackageListing listing, CancellationToken ct)
    {
        var candidates = listing.Entries.Where(e => e.Size <= RonbankPaths.MaxDllSize && IsNamed(e.Path, RonbankPaths.DllName))
            .Select(e => e.Path).OrderBy(p => p.Count(c => c == '/')).ThenBy(p => p, StringComparer.Ordinal).Take(MaxRonbankCandidates).ToArray();
        if (candidates.Length == 0) return null;
        string? staging = null;
        try
        {
            if (LibraryMissing) return null;
            staging = store.CreateStagingFolder();
            await archives.ExtractAsync(sources, candidates.ToHashSet(StringComparer.Ordinal), staging, null, ct).ConfigureAwait(false);
            foreach (var entry in candidates)
                if (RonbankHash(InStaging(staging, entry)) is { } hash) return new FoundRonbank(entry, hash, CheckOf(hash));
            return null;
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
    private static string? RonbankHash(string path)
    {
        if (new FileInfo(path) is not { Exists: true, Length: <= RonbankPaths.MaxDllSize }) return null;
        var content = File.ReadAllBytes(path);
        return content.AsSpan().IndexOf(Encoding.ASCII.GetBytes(RonbankPaths.ContentMark)) < 0 ? null : Convert.ToHexStringLower(SHA256.HashData(content));
    }

    private Task<ModPackage> KeepBankLoader(Op op, ImportSession import, BundledBankLoader loader, bool trusted, ModSource source, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var files = loader.Files.Where(f => f.Target is not null && RonbankPaths.Fits(f.Target)).Select(f => new ModFile(f.SourcePath, FileKind.BankLoader, f.Target, f.Size, true)).ToArray();
        if (import.FoundRonbank is not { } found || files.All(f => f.LibraryPath != found.Entry))
            throw new ManagerException(Trf($"这个压缩包里没有找到可以用的 ronbank，mod 库没有改动。请下载 {RonbankPaths.DownloadName}，不用解压，直接拖进来。"));
        if (!found.Check.IsKnown && !trusted)
            throw new ManagerException(Trf($"没有核对过这个版本的 ronbank，它会在游戏里运行代码，所以没有收下，mod 库没有改动。确定要用，请单独导入它，并在导入窗口里勾选同意；也可以改用核对过的 {RonbankPaths.DownloadName}。"));
        return Keep(op, import, files, staging =>
        {
            // The archive may have changed since the player saw what it is.
            if (RonbankHash(InStaging(staging, found.Entry)) != found.Sha256)
                throw new ManagerException(Tr("这次解压出来的 dsound.dll 和刚才检查的不一样，所以没有收下，mod 库没有改动。请重新选择文件导入。"));
            return store.SetBankLoader(staging, found.Check.Version, source, files);
        }, progress, ct);
    }

    public Task<ModPackage> DownloadRonbankAsync(IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Download(Tr("下载 ronbank"), RonbankPaths.DownloadName, ronbankDownload is null ? null : ronbankDownload.FetchAsync, analysis =>
        {
            // The file was checked, so it is ronbank. Only taking it out of the zip can have failed.
            if (!analysis.IsBankLoaderOnly)
                throw new ManagerException(Tr("ronbank 已经下载，但解压出来的 dsound.dll 读不到，可能被杀毒软件拦下了，mod 库没有改动。请在杀毒软件里允许它，再下载一次。"));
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
        if (store.BankLoader is { } loader && (!libraryThere || IsUnchanged(loader)))
            files.AddRange(loader.InstallFiles.Where(f => f.Kind == FileKind.BankLoader).Select(f =>
                new DesiredFile(IModStore.BankLoaderId, BankLoaderName, store.GetSourcePath(loader, f), f.Target!, FileKind.BankLoader, f.Size) { SeparateCopy = true }));
    }

    /// <summary>It runs in the game, so what goes there has to be the very file the player agreed to. Small enough to be read every time.</summary>
    private bool IsUnchanged(ModPackage loader) => FilesThere(loader) && loader.InstallFiles.All(file =>
    {
        if (file.Sha256 is not { } known) return true;
        try
        {
            using var stream = new FileStream(store.GetSourcePath(loader, file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return stream.Length == file.Size && string.Equals(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream)), known, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    });

    /// <summary>A copy that lost files or was changed cannot be used. It is reported as missing, so that the player is offered a new one.</summary>
    private RonbankStatus RonbankNow(RonbankFound found, int neededBy, bool libraryThere) =>
        new(found, store.BankLoader is { } loader && (!libraryThere || IsUnchanged(loader)) ? loader : null, neededBy);

    private void AddRonbankNotices(List<string> notices, RonbankStatus ronbank, Wanted? wanted, DeploymentPreview? preview)
    {
        if (ronbank.NeededBy == 0) return;
        if (ronbank.IsBlocked)
            notices.Add(Tr("游戏 Win64 文件夹里的 dsound.dll 是别的工具的，或者读不出来。ronbank 也要用这个位置，管理器不会覆盖它，所以有些 mod 的声音不会播放。想听到这些声音，请先停用或卸载那个工具，再点“刷新”。"));
        if (ronbank.Loader is null && store.BankLoader is not null && ronbank.Game is RonbankFound.None or RonbankFound.Managed)
            notices.Add(Trf($"mod 库里的 ronbank 少了文件，或者和导入时不一样了（可能是杀毒软件动过），所以不能再用它。没有 ronbank，有些 mod 的声音不会播放。请重新下载 {RonbankPaths.DownloadName}，不用解压，直接拖进来；如果又少了，请在杀毒软件里允许它。")
                + (ronbank.Game == RonbankFound.Managed ? Tr("在那之前点“应用”，游戏里的那份也会取出来。") : string.Empty));
        if (wanted?.RonbankTooLong is { } tooLong)
            notices.Add(Trf($"ronbank 放不进这个游戏文件夹，所以没有安装，有些 mod 的声音不会播放。{tooLong}"));
        if (GoneFromGame(wanted, preview, IModStore.BankLoaderId).Length > 0)
            notices.Add(Tr("游戏里 ronbank 的 dsound.dll 不见了，可能被杀毒软件隔离了，有些 mod 的声音现在不会播放。点“应用”会重新放回去；如果又不见了，请在杀毒软件里允许它。"));
    }
}
