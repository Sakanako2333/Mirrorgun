using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    private const string LoaderName = "UE4SS";
    private static readonly IReadOnlySet<InstallTarget> NothingManaged = new HashSet<InstallTarget>();

    /// <summary>What the active profile puts into the game: preview, apply and the list all use the same one.</summary>
    /// <param name="Plan">The mods that are not blocked, without UE4SS itself.</param>
    /// <param name="Files">Everything for the engine: the plan's files and what is needed of UE4SS, ronbank and ReShade.</param>
    /// <param name="Blocks">Enabled mods of which nothing is installed.</param>
    private sealed record Wanted(LoadOrderPlan Plan, IReadOnlyList<DesiredFile> Files, IReadOnlyDictionary<Guid, ModBlock> Blocks, Ue4ssChoice? Ue4ss)
    {
        /// <summary>Why ronbank or ReShade (by its id) had to be left out: its path is too long here.</summary>
        public IReadOnlyDictionary<Guid, string> TooLong { get; init; } = new Dictionary<Guid, string>();

        /// <summary>As found in the game folder.</summary>
        public ReShadeFound ReShade { get; init; }
    }

    private ModPackage[] EnabledInOrder()
    {
        var mods = store.Mods.ToArray();
        var active = Normalize(store.ActiveProfile, mods);
        var byId = mods.ToDictionary(m => m.Id);
        return active.Order.Where(active.Enabled.Contains).Select(id => byId[id]).ToArray();
    }

    /// <summary>Looks at the game folder now, so that what is applied never follows from an older state.</summary>
    private Wanted Want(IDeploymentEngine engine)
    {
        var enabled = EnabledInOrder();
        IReadOnlySet<InstallTarget>? managed = null;
        EnvironmentReport? found = null;
        if (enabled.Any(m => m.Ue4ss is not null || m.NeedsRonbank || m.NeedsReShade))
        {
            managed = engine.ManagedTargets;
            found = inspector.Inspect(_game!, store.LibraryRoot, store.Settings, managed);
        }
        try
        {
            return Want(enabled, found, managed, engine);
        }
        catch (InvalidOperationException ex)
        {
            throw new ManagerException(ex.Message, ex);
        }
    }

    /// <param name="found">Null when the game folder could not be looked at. Then only what follows from the library blocks a mod.</param>
    /// <param name="engine">Null when it cannot be used now; then nobody knows which paths are too long.</param>
    private Wanted Want(IReadOnlyList<ModPackage> enabledInOrder, EnvironmentReport? found, IReadOnlySet<InstallTarget>? managed, IDeploymentEngine? engine)
    {
        managed ??= NothingManaged;
        // Without the library everything would look incomplete; that is reported once, not per mod.
        var libraryThere = !LibraryMissing;
        var needsUe4ss = enabledInOrder.Any(m => m.Ue4ss is not null);
        var choice = found is null || !needsUe4ss ? null : Ue4ssChoice.Of(found.Ue4ss, store.Loader, !libraryThere || LoaderFilesThere());

        var blocks = new Dictionary<Guid, ModBlock>();
        foreach (var mod in enabledInOrder)
            if (BlockOf(mod, choice, managed, libraryThere) is { } block) blocks[mod.Id] = block;

        while (true)
        {
            var free = enabledInOrder.Where(m => !blocks.ContainsKey(m.Id)).ToArray();
            var plan = PlanFiles(free, choice?.Layout ?? Ue4ssLayout.New);
            foreach (var refused in plan.Refused) blocks[refused.ModId] = new ModBlock(BlockReason.ReimportNeeded, refused.Message);
            if (plan.Refused.Count > 0) free = free.Where(m => !blocks.ContainsKey(m.Id)).ToArray();
            var files = plan.Files.ToList();
            if (choice is { Layout: { } layout }) AddUe4ss(files, free, choice, layout, found!.Ue4ss, managed);
            AddRonbank(files, free, found?.Ronbank, libraryThere);
            AddReShade(files, free, found?.ReShade, libraryThere);

            // Without these mods the rest is planned anew: a file they covered may come up, or UE4SS may not be needed.
            var before = blocks.Count;
            var tooLong = new Dictionary<Guid, string>();
            foreach (var refused in engine?.FindTooLong(files) ?? [])
            {
                if (refused.ModId == IModStore.BankLoaderId || refused.ModId == IModStore.ReShadeId) tooLong[refused.ModId] = refused.Message;
                else if (refused.ModId != IModStore.LoaderId) blocks[refused.ModId] = new ModBlock(BlockReason.PathTooLong, refused.Message);
                else foreach (var mod in free.Where(m => m.Ue4ss is not null))
                    blocks.TryAdd(mod.Id, new ModBlock(BlockReason.PathTooLong, Trf($"这个 mod 需要 UE4SS，但 UE4SS 放不进这个游戏文件夹，{Ue4ssChoice.NotInstalled}{refused.Message}")));
            }
            if (blocks.Count != before) continue;
            // No reason to block a mod: its sounds are only silent, its effects only not shown.
            files.RemoveAll(f => tooLong.ContainsKey(f.ModId));
            return new Wanted(plan, files, blocks, choice) { TooLong = tooLong, ReShade = found?.ReShade ?? ReShadeFound.None };
        }
    }

    /// <summary>
    /// For the list only: mods of which every file was left out. For a map cache that the game already has nothing has to
    /// be done; a file that was left out of the game folder is damaged in the library, which importing it again repairs.
    /// </summary>
    private static Wanted WithSkipped(Wanted wanted, DeploymentPreview preview, IReadOnlyDictionary<InstallTarget, Guid> owners)
    {
        // Changed in the game and, through the hard link, in the library as well.
        var damaged = preview.Drifted.Where(d => d is { Kind: DriftKind.Changed, FixedByApply: false } && owners.ContainsKey(d.Target)).ToLookup(d => owners[d.Target], d => Path.GetFileName(d.Target.RelativePath));
        if (preview.Skipped.Count == 0 && damaged.Count == 0) return wanted;
        var skipped = preview.Skipped.Select(s => s.Target).ToHashSet();
        var blocks = new Dictionary<Guid, ModBlock>(wanted.Blocks);
        foreach (var mod in preview.Skipped.GroupBy(s => s.ModId))
            if (wanted.Plan.Files.Where(f => f.ModId == mod.Key).All(f => skipped.Contains(f.Target)))
                blocks.TryAdd(mod.Key, new ModBlock(mod.Any(IsDamaged) ? BlockReason.ReimportNeeded : BlockReason.NothingToInstall, string.Join('\n', mod.Select(s => s.Reason).Distinct())));
        foreach (var mod in damaged)
            blocks.TryAdd(mod.Key, new ModBlock(BlockReason.ReimportNeeded, Trf($"游戏里的 {string.Join(Tr("、"), mod)} 被别的程序改写了。因为选了“省空间”，mod 库里的那份也跟着变了，已经不是导入时的内容。请重新导入这个 mod。")));
        return wanted with { Blocks = blocks };
    }

    private static bool IsDamaged(SkippedFile file) => file.Target.Root == TargetRoot.Game;

    private LoadOrderPlan PlanFiles(IReadOnlyList<ModPackage> enabledInOrder, Ue4ssLayout layout)
    {
        var separate = store.Settings.KeepSeparateCopies;
        var languages = new Dictionary<Guid, IReadOnlyList<string>>();
        enabledInOrder = ImportMatch.OnlyLanguagesInUse(enabledInOrder, store.Mods, languages);
        var plan = OneOfEachEffect(PatchedPaks.LeaveOutReplaced(planner.Plan(enabledInOrder, store.GetSourcePath, layout), enabledInOrder));
        return plan with { Files = Mark(plan.Files), Overridden = Mark(plan.Overridden), All = Mark(plan.All), Languages = languages };

        DesiredFile[] Mark(IReadOnlyList<DesiredFile> files) => files.Select(f => f with { SeparateCopy = separate || f.Kind.AlwaysCopy() }).ToArray();
    }

    /// <summary>Our copy comes and goes with the mods that need it; one that is not ours gets at most one empty file.</summary>
    private void AddUe4ss(List<DesiredFile> files, ModPackage[] free, Ue4ssChoice choice, Ue4ssLayout layout, Ue4ssState found, IReadOnlySet<InstallTarget> managed)
    {
        if (choice.FromLibrary && free.Any(m => m.Ue4ss is not null))
            files.AddRange(store.Loader!.InstallFiles.Where(f => f.Kind == FileKind.Ue4ssCore).Select(f => OfLoader(store.GetSourcePath(store.Loader, f), f.Target!, f.Size)));

        if (!free.Any(m => m.Ue4ss is { NeedsBpModLoader: true })) return;
        var switchOn = InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(layout)}/{Ue4ssPaths.BpModLoader}/{Ue4ssPaths.EnabledFile}");
        // Once it is there the loader counts as on because of it, so it must stay as long as it is needed.
        var off = found.Layout == layout && found.BpModLoader == BpModLoaderState.Off;
        if ((off || managed.Contains(switchOn)) && files.All(f => !f.Target.Equals(switchOn))) files.Add(OfLoader(store.EmptyFile, switchOn, 0));

        static DesiredFile OfLoader(string source, InstallTarget target, long size) =>
            new(IModStore.LoaderId, LoaderName, source, target, FileKind.Ue4ssCore, size) { SeparateCopy = true };
    }

    private bool LoaderFilesThere() => store.Loader is { } loader && FilesThere(loader);

    private bool FilesThere(ModPackage loader) => loader.InstallFiles.All(f => File.Exists(store.GetSourcePath(loader, f)));

    // ---- why a mod cannot be installed ----

    private ModBlock? BlockOf(ModPackage mod, Ue4ssChoice? choice, IReadOnlySet<InstallTarget> managed, bool libraryThere)
    {
        if (mod.Ue4ss is not { } parts) return null;
        if (parts.NeedsReimport || mod.InstallFiles.Any(f => f.Kind is FileKind.Ue4ssMod or FileKind.LogicModPak && !Ue4ssPaths.Fits(f.Kind, f.Target!)))
            return new(BlockReason.ReimportNeeded, Trf($"这个 mod 的脚本部分没有存进 mod 库，{Ue4ssChoice.NotInstalled}请找到原来的压缩包，重新导入一次。"));
        // Virus scanners like to take single dlls out of a folder. Without this check the whole apply would fail over it.
        if (libraryThere && mod.InstallFiles.FirstOrDefault(f => !File.Exists(store.GetSourcePath(mod, f))) is { } gone)
            return new(BlockReason.ReimportNeeded, Trf($"mod 库里少了这个 mod 的文件 {Path.GetFileName(gone.LibraryPath)}，可能被杀毒软件隔离了，{Ue4ssChoice.NotInstalled}请找到原来的压缩包，重新导入一次。"));
        if (choice is null) return null;
        if (choice.Block is not null) return choice.Block;
        if (parts.NeedsBpModLoader && !choice.HasBpModLoader)
        {
            return new(BlockReason.BpModLoaderMissing, choice.FromLibrary
                ? Trf($"这个 mod 需要 UE4SS 自带的 BPModLoaderMod，mod 库里那份 UE4SS 没有它，{Ue4ssChoice.NotInstalled}点“下载 UE4SS”换掉它；也可以自己下载 {Ue4ssChoice.DownloadName}，不用解压，直接拖进来。")
                : Trf($"这个 mod 需要 UE4SS 自带的 BPModLoaderMod，游戏里的 UE4SS 没有它，{Ue4ssChoice.NotInstalled}这份 UE4SS 不是管理器安装的，管理器不会改它。请下载 {Ue4ssChoice.DownloadName}，用里面的 BPModLoaderMod 文件夹补全。"));
        }
        if (!libraryThere) return null;
        var taken = TakenPlaces(mod, choice.Layout!.Value, managed).Select(t => Ue4ssPaths.ModFolder(t) ?? "shared").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return taken.Length == 0 ? null : new(BlockReason.FolderTaken,
            Trf($"游戏里已经有同名的脚本文件夹 {string.Join(Tr("、"), taken)}，不是管理器放进去的，内容也和这个 mod 的不同，{Ue4ssChoice.NotInstalled}可以把它移到一边再装，不会删除。"));
    }

    /// <summary>
    /// Where a script file of the mod would go but a file that is not ours, with other content, already is. In a folder
    /// we installed, such a file was written by the mod or left from an older version; the engine knows how to keep it.
    /// </summary>
    private List<InstallTarget> TakenPlaces(ModPackage mod, Ue4ssLayout layout, IReadOnlySet<InstallTarget> managed)
    {
        var taken = new List<InstallTarget>();
        var ours = managed.Where(t => Ue4ssPaths.ToLayout(t, layout).Equals(t)).Select(Ue4ssPaths.ModFolder).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in mod.InstallFiles.Where(f => f.Kind == FileKind.Ue4ssMod))
        {
            var target = Ue4ssPaths.ToLayout(file.Target!, layout);
            if (managed.Contains(target) || (Ue4ssPaths.ModFolder(target) is { } folder && ours.Contains(folder))) continue;
            var path = _game!.Resolve(target);
            if (Directory.Exists(path) || (File.Exists(path) && !SameContent(path, store.GetSourcePath(mod, file)))) taken.Add(target);
        }
        return taken;
    }

    private static bool SameContent(string a, string b)
    {
        try
        {
            using var first = Open(a);
            using var second = Open(b);
            if (first.Length != second.Length) return false;
            var left = new byte[81920];
            var right = new byte[81920];
            while (true)
            {
                var read = first.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
                if (second.ReadAtLeast(right, right.Length, throwOnEndOfStream: false) != read || !left.AsSpan(0, read).SequenceEqual(right.AsSpan(0, read))) return false;
                if (read < left.Length) return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not known to be the same, so it must not be taken over.
            return false;
        }

        static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    /// <summary>Things about our own copy in the game that applying puts right, or that need the player.</summary>
    private static void AddLoaderNotices(List<string> notices, Wanted wanted, Ue4ssState found, DeploymentPreview? preview)
    {
        if (wanted.Ue4ss is not { FromLibrary: true }) return;
        var gone = GoneFromGame(wanted, preview, IModStore.LoaderId);
        if (gone.Length > 0)
            notices.Add(Trf($"游戏里 UE4SS 的 {string.Join(Tr("、"), gone)} 不见了，可能被杀毒软件隔离了，脚本类 mod 现在不会生效。点“应用”会重新放回去；如果又不见了，请在杀毒软件里允许它。"));
        if (DllsOf(wanted, IModStore.LoaderId).Count > 0 && found is { Owner: Ue4ssOwner.Managed, Problem: Ue4ssProblem.ProxyDoesNotFit })
            notices.Add(Tr("游戏里的 dwmapi.dll 被换成了旧版 3.0.1 的，UE4SS 不会启动，脚本类 mod 现在不会生效。请删掉游戏 Win64 文件夹里的 dwmapi.dll，再点“应用”。"));
    }

    private static HashSet<InstallTarget> DllsOf(Wanted wanted, Guid loaderId) =>
        wanted.Files.Where(f => f.ModId == loaderId && f.Target.RelativePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Select(f => f.Target).ToHashSet();

    /// <summary>Names of the dlls of UE4SS, ronbank or ReShade that we installed and that are gone. Virus scanners take them.</summary>
    private static string[] GoneFromGame(Wanted? wanted, DeploymentPreview? preview, Guid loaderId)
    {
        if (wanted is null || preview is null) return [];
        var dlls = DllsOf(wanted, loaderId);
        return preview.Drifted.Where(d => d.Kind == DriftKind.Missing && dlls.Contains(d.Target)).Select(d => Path.GetFileName(d.Target.RelativePath)).ToArray();
    }

    /// <summary>
    /// After lost records our own UE4SS, ronbank or ReShade looks like one put in by hand. The same dll as in the library is the only hint,
    /// good enough for a message but not for removing it.
    /// </summary>
    private bool HasUnrecorded(IDeploymentEngine engine, ModPackage? loader, params InstallTarget[] dlls) =>
        loader?.InstallFiles.FirstOrDefault(f => dlls.Contains(f.Target)) is { } dll
        && File.Exists(_game!.Resolve(dll.Target!)) && !engine.ManagedTargets.Contains(dll.Target!)
        && SameContent(_game.Resolve(dll.Target!), store.GetSourcePath(loader, dll));

    /// <summary>UE4SS's own logs are kept in the same place, but they are nothing the player changed.</summary>
    private static StoredPlayerFiles[] WithoutLogs(IReadOnlyList<StoredPlayerFiles> stored) => stored.Select(s =>
    {
        var files = s.Files.Where(f => !f.Replace('\\', '/').StartsWith("_日志/", StringComparison.Ordinal)).ToArray(); // zh only
        return files.Length == s.Files.Count ? s : s with { Files = files, TotalSize = files.Sum(f => new FileInfo(Path.Combine(s.Location, f)) is { Exists: true } info ? info.Length : 0) };
    }).Where(s => s.Files.Count > 0).ToArray();

    // ---- what the player can do about it ----

    public Task TakeOverUe4ssAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("接管 UE4SS"), ct, async op =>
    {
        RequireLibrary();
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        RequireNotRunning(Tr("移动 UE4SS"));
        var managed = engine.ManagedTargets;
        var report = inspector.Inspect(_game!, store.LibraryRoot, store.Settings, managed);
        var status = new Ue4ssStatus(report.Ue4ss, store.Loader, 0);
        if (report.Ue4ss.Owner == Ue4ssOwner.Vortex)
            throw new ManagerException(Tr("游戏里的 UE4SS 由 Vortex 安装，管理器不能接管，什么都没有改动。请先在 Vortex 里清除已部署的 mod（Purge），再点“刷新”。"));
        if (!status.CanTakeOver) throw new ManagerException(Tr("游戏里现在没有需要接管的 UE4SS，什么都没有改动。请点“刷新”看一下最新的情况。"));
        // Asked before anything moves: the player must not end up without any UE4SS.
        if (Ue4ssChoice.Of(Ue4ssState.None, store.Loader, LoaderFilesThere()).Block is not null)
            throw new ManagerException(Trf($"mod 库里还没有可以用的 UE4SS，所以没有接管，什么都没有改动。请先下载 {Ue4ssChoice.DownloadName}，不用解压，直接拖进来，然后再接管。"));
        var files = report.Ue4ss.Files.ToArray();
        RequireNotVortex(report, managed, files);
        var others = OtherScriptMods(files);
        ct.ThrowIfCancellationRequested();
        op.Mutated = true;
        await engine.SetAsideAsync(files.Select(f => InstallTarget.Create(TargetRoot.Game, f)).ToArray(), progress, ct).ConfigureAwait(false);
        op.Notices.Add(Tr("游戏里原来的 UE4SS 已经整套移到一边，没有删除，可以在设置里放回去。点“应用”后会装上 mod 库里的那份。")
            + (others.Count == 0 ? string.Empty : Trf($"这些脚本 mod 也一起移走了：{string.Join(Tr("、"), others)}。想继续用，请把它们的压缩包重新导入。")));
    });

    public Task SetScriptFoldersAsideAsync(Guid modId, IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("移走同名脚本"), ct, async op =>
    {
        var mod = FindMod(modId);
        RequireLibrary();
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        RequireNotRunning(Tr("移动脚本文件夹"));
        var managed = engine.ManagedTargets;
        var report = inspector.Inspect(_game!, store.LibraryRoot, store.Settings, managed);
        var choice = Ue4ssChoice.Of(report.Ue4ss, store.Loader, LoaderFilesThere());
        if (choice.Layout is not { } layout) throw new ManagerException(Tr("现在还没有可以用的 UE4SS，请先处理它，再来移走同名的脚本文件夹。什么都没有改动。"));
        var taken = TakenPlaces(mod, layout, managed);
        if (taken.Count == 0) throw new ManagerException(Trf($"游戏里没有和“{mod.Name}”冲突的脚本文件夹，什么都没有改动。请点“刷新”看一下最新的情况。"));
        // The whole folder, unless some of it is ours: then only the files that are in the way.
        var paths = taken.Select(t => Ue4ssPaths.ModFolder(t) is { } name && !managed.Any(m => string.Equals(Ue4ssPaths.ModFolder(m), name, StringComparison.OrdinalIgnoreCase) && Ue4ssPaths.ToLayout(m, layout).Equals(m))
            ? $"{Ue4ssPaths.ModsRoot(layout)}/{name}/" : t.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        RequireNotVortex(report, managed, paths);
        ct.ThrowIfCancellationRequested();
        op.Mutated = true;
        await engine.SetAsideAsync(paths.Select(p => InstallTarget.Create(TargetRoot.Game, p)).ToArray(), progress, ct).ConfigureAwait(false);
    });

    /// <summary>Vortex would put its files back with the next deployment, or complain about them.</summary>
    private void RequireNotVortex(EnvironmentReport report, IReadOnlySet<InstallTarget> managed, IReadOnlyList<string> paths)
    {
        if (report.Findings.All(f => f.Kind != EnvironmentFindingKind.VortexManaged)) return;
        if (new ForeignFiles(_game!, report, managed, [], NothingManaged).HasVortexFiles(paths))
            throw new ManagerException(Tr("要移走的文件里有一部分由 Vortex 安装，管理器不会动它们，什么都没有改动。请先在 Vortex 里清除已部署的 mod（Purge），再点“刷新”。"));
    }

    /// <summary>Script folders of others that lie in <paramref name="moving"/>, without those that come with UE4SS.</summary>
    private List<string> OtherScriptMods(IReadOnlyList<string> moving)
    {
        bool Moves(string folder) => moving.Any(m => (folder + "/").StartsWith(m.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase) || m.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase));
        return Enum.GetValues<Ue4ssLayout>().SelectMany(l => ScriptFolders(l).Where(name => Moves($"{Ue4ssPaths.ModsRoot(l)}/{name}")))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Names of the folders in Mods that do not come with UE4SS.</summary>
    private string[] ScriptFolders(Ue4ssLayout layout)
    {
        try
        {
            var folder = new DirectoryInfo(Path.Combine(_game!.RootPath, Ue4ssPaths.ModsRoot(layout).Replace('/', Path.DirectorySeparatorChar)));
            return !folder.Exists ? [] : folder.EnumerateDirectories().Where(d => !Ue4ssPaths.BundledFolders.Contains(d.Name) && d.EnumerateFileSystemInfos().Any()).Select(d => d.Name).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only used to name them in a message.
            return [];
        }
    }

    public Task RemoveUe4ssAsync() => Enqueue(Tr("移除 UE4SS"), op =>
    {
        RequireLibrary();
        if (store.Loader is null) return;
        op.Mutated = true;
        store.RemoveLoader();
    });

    public Task DeletePlayerFilesAsync(string folder, CancellationToken ct) => Enqueue(Tr("清除保管的文件"), ct, async op =>
    {
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        op.Mutated = true;
        await engine.DeletePlayerFilesAsync(folder, ct).ConfigureAwait(false);
    });
}
