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
    /// <param name="files">With those that are only kept for another answer: that one needs the file as well.</param>
    /// <returns>The empty files to add; their library path is where the archive has the folder. The questions list them beside the scripts they belong to.</returns>
    private async Task<(IReadOnlyList<ModFile> Files, IReadOnlyList<ModChoice> Questions)> MissingEnabledFiles(ImportSession import, IReadOnlyList<ModFile> files, IReadOnlyList<ModChoice> questions, CancellationToken ct)
    {
        IReadOnlySet<string>? on = null;
        var generated = new Dictionary<string, ModFile>(StringComparer.OrdinalIgnoreCase);
        // The options each of them goes with. None: it is always there.
        var owners = new Dictionary<string, HashSet<ModOption>>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<ModOption> OptionsWith(string path) => questions.SelectMany(q => q.Options).Where(o => o.Files.Contains(path, StringComparer.OrdinalIgnoreCase));

        async Task AddFor(IEnumerable<ModFile> inUse, bool selected, IReadOnlySet<InstallTarget>? brought = null)
        {
            var folders = inUse.Where(f => f.Kind == FileKind.Ue4ssMod && Ue4ssPaths.ModFolder(f.Target!) is not null)
                .GroupBy(f => Ue4ssPaths.ModFolder(f.Target!)!, StringComparer.OrdinalIgnoreCase).ToArray();
            var missing = folders.Where(g => !g.Any(f => string.Equals(Ue4ssPaths.PathInModFolder(f.Target!), Ue4ssPaths.EnabledFile, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (missing.Length == 0) return;
            if (missing.Length < folders.Length && !import.RunsEveryScript)
            {
                on ??= Ue4ssPaths.EnabledInModsTxt(await ReadModsTxt(import, ct).ConfigureAwait(false));
                missing = missing.Where(g => on.Contains(g.Key)).ToArray();
            }
            foreach (var g in missing)
            {
                if (brought?.Contains(InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{g.Key}/{Ue4ssPaths.EnabledFile}")) == true) continue;
                var file = g.FirstOrDefault(f => OptionsWith(f.LibraryPath).Any()) ?? g.First();
                var inside = Ue4ssPaths.PathInModFolder(file.Target!)!;
                var path = (file.LibraryPath.EndsWith("/" + inside, StringComparison.OrdinalIgnoreCase) ? file.LibraryPath[..^inside.Length] : g.Key + "/") + Ue4ssPaths.EnabledFile;
                if (files.Any(f => f.InLibrary && f.LibraryPath.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
                generated.TryAdd(path, new ModFile(path, FileKind.Ue4ssMod, InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{g.Key}/{Ue4ssPaths.EnabledFile}"), 0, selected) { Generated = true, Kept = !selected });
                if (!owners.TryGetValue(path, out var known)) owners.Add(path, known = new(ReferenceEqualityComparer.Instance));
                known.UnionWith(OptionsWith(file.LibraryPath));
            }
        }

        await AddFor(files.Where(f => f.Selected && f.Target is not null && f.Kind.CanDeploy()), selected: true).ConfigureAwait(false);
        if (questions.Count > 0)
        {
            var mod = new ModPackage(Guid.Empty, "", "", null, import.Analysis.Source, default, files, null) { Choices = questions };
            // An optional script that brings its own says nothing about the main ones: those have to run as well when it is unticked later.
            var brings = files.Where(f => f.InLibrary && f.Target is not null).Select(f => f.Target!).ToHashSet();
            var alone = mod.With(questions.Where(q => q.Mode == SelectionMode.AnyNumber).ToDictionary(q => q.Id, q => (IReadOnlySet<string>)new HashSet<string>()));
            await AddFor(alone.InstallFiles, selected: true, brings).ConfigureAwait(false);
            // Every script that waits for another answer, looked at with that answer. Those of one part are looked at together.
            foreach (var part in files.Where(f => f is { Kept: true, Kind: FileKind.Ue4ssMod }).GroupBy(f => string.Join('|', OptionsWith(f.LibraryPath).Select(o => o.Id))))
            {
                var with = OptionsWith(part.First().LibraryPath).ToHashSet(ReferenceEqualityComparer.Instance);
                var picks = questions.Where(q => q.Options.Any(with.Contains)).ToDictionary(q => q.Id, q => (IReadOnlySet<string>)(q.Mode == SelectionMode.ExactlyOne
                    ? q.Options.Where(with.Contains).Take(1) : q.Options.Where(o => o.Picked || with.Contains(o))).Select(o => o.Id).ToHashSet());
                var folders = part.Select(f => Ue4ssPaths.ModFolder(f.Target!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var next = mod.With(picks);
                var before = generated.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
                await AddFor(next.InstallFiles, selected: false).ConfigureAwait(false);
                // What the others miss was settled with the answers they were looked at with.
                foreach (var path in generated.Keys.Where(p => !before.Contains(p) && !folders.Contains(Ue4ssPaths.ModFolder(generated[p].Target!))).ToArray()) generated.Remove(path);
            }
        }
        foreach (var (path, file) in generated.ToArray())
        {
            // Another version brings its own: then this one is for all but that.
            foreach (var own in files.Where(f => f.InLibrary && file.Target!.Equals(f.Target)))
                foreach (var question in questions.Where(q => q.Options.Any(o => o.Files.Contains(own.LibraryPath, StringComparer.OrdinalIgnoreCase)) && !q.Options.Any(owners[path].Contains)).ToArray())
                    owners[path].UnionWith(question.Options.Where(o => o.Files.Count > 0 && !o.Files.Contains(own.LibraryPath, StringComparer.OrdinalIgnoreCase)));
        }
        if (generated.Count == 0) return ([], questions);
        return ([.. generated.Values], [.. questions.Select(q => q with { Options = [.. q.Options.Select(o => o with { Files = [.. o.Files, .. generated.Keys.Where(p => owners[p].Contains(o))] })] })]);
    }

    private async Task<string> ReadModsTxt(ImportSession import, CancellationToken ct)
    {
        if (import.Analysis.ModsTxtPath is not { } path || import.Analysis.Files.FirstOrDefault(f => f.SourcePath == path) is { Size: > MaxModsTxt }) return string.Empty;
        var staging = store.CreateStagingFolder();
        try
        {
            await archives.ExtractAsync(import.Readable, new HashSet<string>(StringComparer.Ordinal) { path }, staging, null, ct).ConfigureAwait(false);
            return await File.ReadAllTextAsync(InStaging(staging, path), Encoding.UTF8, ct).ConfigureAwait(false);
        }
        // No reason to keep the scripts out of the library.
        catch (ArchiveException ex) when (ex.IsDamaged)
        {
            import.HasBrokenModsTxt = true;
            return string.Empty;
        }
        finally
        {
            DeleteLeftovers(staging);
        }
    }

    /// <summary>Of a mod in which others have the file that switches them on.</summary>
    private static IReadOnlyList<string> ScriptsWithoutEnabledFile(IReadOnlyList<ModFile> files)
    {
        var folders = files.Where(f => f is { InLibrary: true, Kind: FileKind.Ue4ssMod, Target: not null }).GroupBy(f => Ue4ssPaths.ModFolder(f.Target!) ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        return [.. folders.Where(g => g.Key.Length > 0 && !g.Any(f => Ue4ssPaths.EnabledFile.Equals(Ue4ssPaths.PathInModFolder(f.Target!), StringComparison.OrdinalIgnoreCase))).Select(g => g.Key)];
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
            throw new ManagerException(Trf($"这份 UE4SS 不能用：{problem}。Mod 库没有改动。请下载 {Ue4ssChoice.DownloadName}，不用解压，直接拖进来。"));

        var dll = loader.Files.First(f => Ue4ssChoice.Dll(loader.Layout).Equals(f.Target)).SourcePath;
        // Written by us, because a mod's archive often switches other things on or off in there.
        var modsTxt = dll[..(dll.LastIndexOf('/') + 1)] + "Mods/mods.txt";
        var target = InstallTarget.Create(TargetRoot.Game, Ue4ssPaths.ModsRoot(loader.Layout) + "/mods.txt");
        var files = loader.Files.Where(f => f.Target is not null && !f.Target.Equals(target)).Select(f => new ModFile(f.SourcePath, FileKind.Ue4ssCore, f.Target, f.Size, true)).ToArray();
        var text = Ue4ssPaths.StandardModsTxt(files.Select(f => Ue4ssPaths.ModFolder(f.Target!)).OfType<string>());

        return await Keep(op, import, files, staging =>
        {
            WriteGenerated(staging, modsTxt, text);
            // A new release is not in the list of known ones, but its tag says which it is.
            return store.SetLoader(staging, import.Release?.Version ?? loader.Version, source, [.. files, new ModFile(modsTxt, FileKind.Ue4ssCore, target, Encoding.UTF8.GetByteCount(text), true) { Generated = true }]);
        }, progress, ct).ConfigureAwait(false);
    }

    /// <summary>For UE4SS, ronbank and ReShade: extracts the files and hands the folder over to the store.</summary>
    /// <param name="handOver">Gets the staging folder. It is removed when this throws.</param>
    private async Task<ModPackage> Keep(Op op, ImportSession import, IReadOnlyList<ModFile> files, Func<string, ModPackage> handOver, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var staging = store.CreateStagingFolder();
        var handedOver = false;
        try
        {
            await archives.ExtractAsync(import.Readable, files.Select(f => f.LibraryPath).ToHashSet(StringComparer.Ordinal), staging, progress, ct).ConfigureAwait(false);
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

    public Task<ToolRelease> FindUe4ssAsync(CancellationToken ct, bool online = false) =>
        Find(Tr("查 UE4SS 的最新版"), Ue4ssPaths.DownloadName, ue4ssDownload is null ? null : stop => ue4ssDownload.FindAsync(stop, online), ct);

    public Task<ModPackage> DownloadUe4ssAsync(ToolRelease release, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Download(Tr("下载 UE4SS"), Ue4ssPaths.DownloadName, ue4ssDownload is null ? null : (folder, report, stop) => ue4ssDownload.FetchAsync(release, folder, report, stop), session =>
        {
            // A later release may be packed in another way; then it must not end up in the list as some mod.
            if (!session.Analysis.IsLoaderOnly)
                throw new ManagerException(Trf($"UE4SS {release.Version} 已经下载，但管理器认不出里面的文件，所以没有收下，Mod 库没有改动。"));
            session.Release = release;
        }, progress, ct);

    private async Task<ToolRelease> Find(string what, string fileName, Func<CancellationToken, Task<ToolRelease>>? find, CancellationToken ct)
    {
        RequireState();
        if (find is null) throw CannotDownload(fileName);
        // Nobody should be asked about a version that could not be kept.
        if (store.LibraryProblem is { } problem) throw new ManagerException(problem);
        return await Outside(what, ct, () => find(ct)).ConfigureAwait(false);
    }

    private static ManagerException CannotDownload(string fileName) => new(Trf($"现在不能自动下载。请自己下载 {fileName}，直接拖进来。"));

    private static string TemporaryFolder() => Path.Combine(Path.GetTempPath(), "Mirrorgun-" + Guid.NewGuid().ToString("N"));

    /// <param name="fetch">Null when this build cannot download it.</param>
    /// <param name="check">Throws when the downloaded file did not turn out to be what was asked for.</param>
    private async Task<ModPackage> Download(string what, string fileName, Func<string, IProgress<OperationProgress>?, CancellationToken, Task<string>>? fetch,
        Action<ImportSession>? check, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        RequireState();
        if (fetch is null) throw CannotDownload(fileName);
        if (store.LibraryProblem is { } problem) throw new ManagerException(problem);
        var folder = TemporaryFolder();
        try
        {
            // Beside the queue: a slow connection must not hold up anything else.
            var zip = await Outside(what, ct, () => fetch(folder, progress, ct)).ConfigureAwait(false);
            await using var session = await BeginImportAsync([zip], ct).ConfigureAwait(false);
            check?.Invoke((ImportSession)session);
            return await CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replaceModId: null, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            DeleteLeftovers(folder);
        }
    }

    /// <summary>The mod is in the library by now, so whatever goes wrong here is only a notice.</summary>
    private async Task KeepBundledLoader(Op op, ImportSession import, ModSource source, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        try
        {
            // The page the archive came from is the mod's, not that of UE4SS.
            import.KeptLoader = await KeepLoader(op, import, import.Analysis.Loader!, new ModSource(source.OriginalFileName, source.Sha256, null, null, null), progress, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var why = ex is OperationCanceledException ? Tr("操作被取消了。") : Translate(ex, Tr("保存 UE4SS")).Message;
            op.Notices.Add(Trf($"Mod 已经导入，但它自带的 UE4SS 没有存进 Mod 库：{why}可以下载 {Ue4ssChoice.DownloadName}，不用解压，直接拖进来。"));
            // As after any refused write: what is in memory may no longer be what is on disk.
            if (ex is IOException) Reload(op.Notices);
        }
    }
}
