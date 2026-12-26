using System.Text;
using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>mods.txt has one short line per mod; anything bigger is something else.</summary>
    private const long MaxModsTxt = 1 << 20;

    private static string? LoaderProblem(BundledLoader loader) =>
        loader.Complete ? Ue4ssChoice.ProblemOf(loader.Files.Where(f => f.Target is not null).Select(f => (f.Target!, f.Size))) : Tr("缺少必要的文件");

    /// <summary>From the last look at the game folder; when that was wrong, a copy lies unused in the library.</summary>
    private bool MayKeepBundledLoader(PackageAnalysis analysis) =>
        analysis.Loader is { } loader && LoaderProblem(loader) is null && store.Loader is null && (_state?.Environment.Ue4ss.Owner ?? Ue4ssOwner.None) == Ue4ssOwner.None;

    /// <summary>
    /// UE4SS starts a script folder that has an enabled.txt, and we never write into mods.txt. When no folder brings the
    /// file, the author relied on the player to switch them on. When only some do, the others are off on purpose,
    /// except those the author's mods.txt switches on.
    /// </summary>
    /// <returns>The empty files to add; their library path is where the archive has the folder.</returns>
    private async Task<IReadOnlyList<ModFile>> MissingEnabledFiles(ImportSession import, IReadOnlyList<ModFile> needed, CancellationToken ct)
    {
        var folders = needed.Where(f => f.Kind == FileKind.Ue4ssMod && Ue4ssPaths.ModFolder(f.Target!) is not null)
            .GroupBy(f => Ue4ssPaths.ModFolder(f.Target!)!, StringComparer.OrdinalIgnoreCase).ToArray();
        var missing = folders.Where(g => !g.Any(f => string.Equals(Ue4ssPaths.PathInModFolder(f.Target!), Ue4ssPaths.EnabledFile, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (missing.Length == 0) return [];
        if (missing.Length < folders.Length)
        {
            var on = Ue4ssPaths.EnabledInModsTxt(await ReadModsTxt(import, ct).ConfigureAwait(false));
            missing = missing.Where(g => on.Contains(g.Key)).ToArray();
        }
        return missing.Select(g =>
        {
            var file = g.First();
            var inside = Ue4ssPaths.PathInModFolder(file.Target!)!;
            var below = file.LibraryPath.EndsWith("/" + inside, StringComparison.OrdinalIgnoreCase) ? file.LibraryPath[..^inside.Length] : g.Key + "/";
            return new ModFile(below + Ue4ssPaths.EnabledFile, FileKind.Ue4ssMod,
                InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{g.Key}/{Ue4ssPaths.EnabledFile}"), 0, true) { Generated = true };
        }).ToArray();
    }

    private async Task<string> ReadModsTxt(ImportSession import, CancellationToken ct)
    {
        if (import.Analysis.ModsTxtPath is not { } path || import.Analysis.Files.FirstOrDefault(f => f.SourcePath == path) is { Size: > MaxModsTxt }) return string.Empty;
        var staging = store.CreateStagingFolder();
        try
        {
            await archives.ExtractAsync(import.SourcePaths, new HashSet<string>(StringComparer.Ordinal) { path }, staging, null, ct).ConfigureAwait(false);
            return await File.ReadAllTextAsync(InStaging(staging, path), Encoding.UTF8, ct).ConfigureAwait(false);
        }
        finally
        {
            DeleteLeftovers(staging);
        }
    }

    private static string InStaging(string staging, string libraryPath) =>
        Path.Combine(staging, SafePath.Normalize(libraryPath).Replace('/', Path.DirectorySeparatorChar));

    private static void WriteGenerated(string staging, string libraryPath, string text)
    {
        var path = InStaging(staging, libraryPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    private async Task<ModPackage> KeepLoader(Op op, ImportSession import, BundledLoader loader, ModSource source, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (LoaderProblem(loader) is { } problem)
            throw new ManagerException(Trf($"这份 UE4SS 不能用：{problem}。mod 库没有改动。请下载 {Ue4ssChoice.DownloadName}，不用解压，直接拖进来。"));

        var dll = loader.Files.First(f => Ue4ssChoice.Dll(loader.Layout).Equals(f.Target)).SourcePath;
        // Written by us, because a mod's archive often switches other things on or off in there.
        var modsTxt = dll[..(dll.LastIndexOf('/') + 1)] + "Mods/mods.txt";
        var target = InstallTarget.Create(TargetRoot.Game, Ue4ssPaths.ModsRoot(loader.Layout) + "/mods.txt");
        var files = loader.Files.Where(f => f.Target is not null && !f.Target.Equals(target)).Select(f => new ModFile(f.SourcePath, FileKind.Ue4ssCore, f.Target, f.Size, true)).ToArray();
        var text = Ue4ssPaths.StandardModsTxt(files.Select(f => Ue4ssPaths.ModFolder(f.Target!)).OfType<string>());

        return await Keep(op, import, files, staging =>
        {
            WriteGenerated(staging, modsTxt, text);
            return store.SetLoader(staging, loader.Version, source, [.. files, new ModFile(modsTxt, FileKind.Ue4ssCore, target, Encoding.UTF8.GetByteCount(text), true) { Generated = true }]);
        }, progress, ct).ConfigureAwait(false);
    }

    /// <summary>For UE4SS and ronbank: extracts the files and hands the folder over to the store.</summary>
    /// <param name="handOver">Gets the staging folder. It is removed when this throws.</param>
    private async Task<ModPackage> Keep(Op op, ImportSession import, IReadOnlyList<ModFile> files, Func<string, ModPackage> handOver, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var staging = store.CreateStagingFolder();
        var handedOver = false;
        try
        {
            await archives.ExtractAsync(import.SourcePaths, files.Select(f => f.LibraryPath).ToHashSet(StringComparer.Ordinal), staging, progress, ct).ConfigureAwait(false);
            CheckExtracted(staging, files);
            ct.ThrowIfCancellationRequested();
            op.Mutated = true;
            var kept = handOver(staging);
            handedOver = true;
            return kept;
        }
        finally
        {
            if (!handedOver) DeleteLeftovers(staging);
        }
    }

    public Task<ModPackage> DownloadUe4ssAsync(IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Download(Tr("下载 UE4SS"), Ue4ssPaths.DownloadName, ue4ssDownload is null ? null : ue4ssDownload.FetchAsync, null, progress, ct);

    /// <param name="fetch">Null when this build cannot download it.</param>
    /// <param name="check">Throws when the downloaded file did not turn out to be what was asked for.</param>
    private async Task<ModPackage> Download(string what, string fileName, Func<string, IProgress<OperationProgress>?, CancellationToken, Task<string>>? fetch,
        Action<PackageAnalysis>? check, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        RequireState();
        if (fetch is null) throw new ManagerException(Trf($"现在不能自动下载。请自己下载 {fileName}，不用解压，直接拖进来。"));
        if (store.LibraryProblem is { } problem) throw new ManagerException(problem);
        var folder = Path.Combine(Path.GetTempPath(), "Mirrorgun-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Beside the queue: a slow connection must not hold up anything else.
            var zip = await Outside(what, ct, () => fetch(folder, progress, ct)).ConfigureAwait(false);
            await using var session = await BeginImportAsync([zip], ct).ConfigureAwait(false);
            check?.Invoke(session.Analysis);
            return await CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replaceModId: null, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* only a temporary file */ }
        }
    }

    /// <summary>The mod is in the library by now, so whatever goes wrong here is only a notice.</summary>
    private async Task KeepBundledLoader(Op op, ImportSession import, ModSource source, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        try
        {
            // The page the archive came from is the mod's, not that of UE4SS.
            await KeepLoader(op, import, import.Analysis.Loader!, new ModSource(source.OriginalFileName, source.Sha256, null, null, null), progress, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var why = ex is OperationCanceledException ? Tr("操作被取消了。") : Translate(ex, Tr("保存 UE4SS")).Message;
            op.Notices.Add(Trf($"mod 已经导入，但它自带的 UE4SS 没有存进 mod 库：{why}可以下载 {Ue4ssChoice.DownloadName}，不用解压，直接拖进来。"));
            // As after any refused write: what is in memory may no longer be what is on disk.
            if (ex is IOException) Reload(op.Notices);
        }
    }
}
