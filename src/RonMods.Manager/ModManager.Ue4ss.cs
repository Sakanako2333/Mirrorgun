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

        /// <summary>The same because a file of it cannot be read.</summary>
        public IReadOnlyDictionary<Guid, string> Unreadable { get; init; } = new Dictionary<Guid, string>();

        /// <summary>What to tell the player about files that are installed and cannot be read.</summary>
        public IReadOnlyList<string> UnreadHere { get; init; } = [];

        /// <summary>As found in the game folder.</summary>
        public ReShadeFound ReShade { get; init; }
        public RonbankFound Ronbank { get; init; }

        /// <summary>The mod whose settings our UE4SS runs with; null for its own.</summary>
        public SettingsSource? Settings { get; init; }
        /// <summary>Mods that are not installed because they cannot work beside another one, and pairs of a mod and its patch.</summary>
        public IReadOnlyList<Rivals.Clash> Clashes { get; init; } = [];
        public IReadOnlyList<Rivals.Clash> Patches { get; init; } = [];

        /// <summary>Mods that bring the same settings.</summary>
        public IReadOnlySet<Guid> SameSettings { get; init; } = Nobody;
    }

    private ModPackage[] EnabledInOrder()
    {
        var mods = Library();
        var active = Normalize(store.ActiveProfile, mods);
        var byId = mods.ToDictionary(m => m.Id);
        return active.Order.Where(id => active.Enabled.Contains(id) || _staying.Contains(id)).Select(id => byId[id]).ToArray();
    }

    /// <summary>Looks at the game folder now, so that what is applied never follows from an older state.</summary>
    /// <param name="leftOut">Enabled mods that are not to be installed this time.</param>
    private Wanted Want(IDeploymentEngine engine, IReadOnlySet<Guid>? leftOut = null)
    {
        leftOut ??= Nobody;
        var enabled = EnabledInOrder().Where(m => !leftOut.Contains(m.Id)).ToArray();
        IReadOnlySet<InstallTarget>? managed = null;
        EnvironmentReport? found = null;
        if (enabled.Any(m => m.Ue4ss is not null || m.NeedsRonbank || m.NeedsReShade || m.HasGameDll))
        {
            managed = engine.ManagedTargets;
            found = inspector.Inspect(_game!, store.Settings, managed);
        }
        try
        {
            return Want(enabled, found, managed, engine, leftOut);
        }
        catch (InvalidOperationException ex)
        {
            throw new ManagerException(ex.Message, ex);
        }
    }

    /// <param name="found">Null when the game folder could not be looked at. Then only what follows from the library blocks a mod.</param>
    /// <param name="engine">Null when it cannot be used now; then nobody knows which paths are too long.</param>
    private Wanted Want(IReadOnlyList<ModPackage> enabledInOrder, EnvironmentReport? found, IReadOnlySet<InstallTarget>? managed, IDeploymentEngine? engine, IReadOnlySet<Guid>? leftOut = null)
    {
        managed ??= NothingManaged;
        // Without the library everything would look incomplete; that is reported once, not per mod.
        var libraryThere = !LibraryMissing;
        var needsUe4ss = enabledInOrder.Any(m => m.Ue4ss is not null);
        var choice = found is null || !needsUe4ss ? null : Ue4ssChoice.Of(found.Ue4ss, store.Loader, !libraryThere || LoaderFilesThere(butSettings: true));

        var blocks = new Dictionary<Guid, ModBlock>();
        var places = HeldPlaces(engine, enabledInOrder);
        var pins = PinsOf(places, engine);
        foreach (var mod in enabledInOrder.Where(m => !_staying.Contains(m.Id)))
            if ((BlockOfPlace(mod) ?? NeverInstalled(mod) ?? BlockOf(mod, choice) ?? BlockOfDlls(mod)) is { } block) blocks[mod.Id] = block;

        // Follow from which mods are free, so they are worked out anew when another one is blocked.
        var contested = new HashSet<Guid>();
        var clashes = new List<Rivals.Clash>();
        while (true)
        {
            var free = enabledInOrder.Where(m => !blocks.ContainsKey(m.Id)).ToArray();
            var plan = PlanFiles(free, choice?.Layout ?? Ue4ssLayout.New, leftOut ?? Nobody, pins);
            foreach (var refused in plan.Refused) blocks[refused.ModId] = new ModBlock(BlockReason.ReimportNeeded, refused.Message);
            if (plan.Refused.Count > 0 && contested.Count > 0)
            {
                StartAnew();
                continue;
            }
            var known = blocks.Count;
            if (plan.Refused.Count > 0) free = free.Where(m => !blocks.ContainsKey(m.Id)).ToArray();
            var files = plan.Files.ToList();
            if (libraryThere && GiveWay(files, plan, places, blocks))
            {
                StartAnew();
                continue;
            }
            SettingsSource? settings = null;
            IReadOnlySet<Guid> sameSettings = Nobody;
            if (choice is { Layout: { } layout })
            {
                if (choice.FromLibrary) settings = SettingsFrom(free, layout);
                if (libraryThere && settings is not null && !File.Exists(settings.Path))
                {
                    blocks.TryAdd(settings.Mod.Id, SettingsGone(settings));
                    StartAnew();
                    continue;
                }
                AddUe4ss(files, free, choice, layout, found!.Ue4ss, managed, settings);
                if (libraryThere) sameSettings = WithSameSettings(free, settings, layout);
            }
            AddRonbank(files, free, found?.Ronbank, libraryThere);
            if (leftOut?.Contains(IModStore.ReShadeId) != true) AddReShade(files, free, found, libraryThere, managed);

            files.RemoveAll(f => _staying.Contains(f.ModId));

            // Without these mods the rest is planned anew: a file they covered may come up, or UE4SS may not be needed.
            var tooLong = new Dictionary<Guid, string>();
            foreach (var refused in engine?.FindTooLong(files) ?? [])
            {
                if (refused.ModId == IModStore.BankLoaderId || refused.ModId == IModStore.ReShadeId) tooLong[refused.ModId] = refused.Message;
                else if (refused.ModId != IModStore.LoaderId) blocks[refused.ModId] = new ModBlock(BlockReason.PathTooLong, refused.Message);
                else foreach (var mod in free.Where(m => m.Ue4ss is not null))
                    blocks.TryAdd(mod.Id, new ModBlock(BlockReason.PathTooLong, Trf($"这个 Mod 需要 UE4SS，但 UE4SS 放不进这个游戏文件夹，{Ue4ssChoice.NotInstalled}{refused.Message}")));
            }
            var unreadable = new Dictionary<Guid, string>();
            var unreadHere = new List<string>();
            foreach (var refused in engine?.FindUnreadable(files) ?? [])
            {
                if (refused.IsInstalled) unreadHere.Add(Trf($"“{free.FirstOrDefault(m => m.Id == refused.ModId)?.Name ?? NameOfTool(new(refused.ModId, string.Empty, TakenCause.Refused, false, []))}”已经装在游戏里，但有文件读不了，可能不会正常生效。{refused.Message}"));
                else if (refused.ModId == IModStore.BankLoaderId || refused.ModId == IModStore.ReShadeId) unreadable[refused.ModId] = refused.Message;
                else if (refused.ModId != IModStore.LoaderId) blocks.TryAdd(refused.ModId, new ModBlock(BlockReason.Unreadable, refused.Message));
                else foreach (var mod in free.Where(m => m.Ue4ss is not null))
                    blocks.TryAdd(mod.Id, new ModBlock(BlockReason.Unreadable, Trf($"这个 Mod 需要 UE4SS，但 UE4SS 有文件读不了，{Ue4ssChoice.NotInstalled}{refused.Message}")));
            }
            if (blocks.Count != known)
            {
                StartAnew();
                continue;
            }
            // A text about the mod that the player has there stays, so the mod's own is not needed.
            files.RemoveAll(f => f.Kind == FileKind.GameDll && GameDllPaths.IsNote(f.Target) && !managed.Contains(f.Target) && !File.Exists(f.SourcePath) && _game is not null && File.Exists(_game.Resolve(f.Target)));
            if (libraryThere && BlockIncomplete(free, files, engine, blocks))
            {
                StartAnew();
                continue;
            }
            // Last, so that a mod that is not installed for another reason takes nobody's place.
            var patches = new List<Rivals.Clash>();
            if (libraryThere && BlockRivals([.. free.Where(m => !_staying.Contains(m.Id))], blocks, contested, clashes, patches)) continue;
            // No reason to block a mod: its sounds are only silent, its effects only not shown.
            files.RemoveAll(f => tooLong.ContainsKey(f.ModId) || unreadable.ContainsKey(f.ModId));
            return new Wanted(plan, files, blocks, choice) { TooLong = tooLong, Unreadable = unreadable, UnreadHere = unreadHere, ReShade = found?.ReShade ?? ReShadeFound.None, Ronbank = found?.Ronbank ?? RonbankFound.None, Settings = settings, SameSettings = sameSettings, Clashes = clashes, Patches = patches };
        }

        void StartAnew()
        {
            foreach (var id in contested) blocks.Remove(id);
            contested.Clear();
            clashes.Clear();
        }
    }

    /// <summary>
    /// For the list only: mods of which every file was left out. For a map cache that the game already has nothing has to
    /// be done; a file that was left out of the game folder is damaged in the library, which importing it again repairs.
    /// </summary>
    private static Wanted WithSkipped(Wanted wanted, DeploymentPreview preview, IReadOnlyDictionary<InstallTarget, Guid> owners)
    {
        // Of a pak that 1.2.0 or earlier shared with the library: changed in the game, and with it in the library.
        var damaged = preview.Drifted.Where(d => d is { Kind: DriftKind.Changed, FixedByApply: false } && owners.ContainsKey(d.Target)).ToLookup(d => owners[d.Target], d => Path.GetFileName(d.Target.RelativePath));
        if (preview.Skipped.Count == 0 && damaged.Count == 0) return wanted;
        var skipped = preview.Skipped.Select(s => s.Target).ToHashSet();
        var blocks = new Dictionary<Guid, ModBlock>(wanted.Blocks);
        foreach (var mod in preview.Skipped.GroupBy(s => s.ModId))
            if (wanted.Plan.Files.Where(f => f.ModId == mod.Key).All(f => skipped.Contains(f.Target)))
                blocks.TryAdd(mod.Key, new ModBlock(mod.Any(IsDamaged) ? BlockReason.ReimportNeeded : BlockReason.NothingToInstall, string.Join('\n', mod.Select(s => s.Reason).Distinct())));
        foreach (var mod in damaged)
            blocks.TryAdd(mod.Key, new ModBlock(BlockReason.ReimportNeeded, Trf($"游戏里的 {string.Join(Tr("、"), mod)} 被别的程序改写了。它是以前的版本装的，和 Mod 库里的是同一个文件，所以库里的那份也跟着变了，已经不是导入时的内容。请重新导入这个 Mod。")));
        return wanted with { Blocks = blocks };
    }

    private static bool IsDamaged(SkippedFile file) => file.Target.Root == TargetRoot.Game;

    private LoadOrderPlan PlanFiles(IReadOnlyList<ModPackage> enabledInOrder, Ue4ssLayout layout, IReadOnlySet<Guid> leftOut, SlotPins pins)
    {
        var languages = new Dictionary<Guid, IReadOnlyList<string>>();
        enabledInOrder = ImportMatch.OnlyLanguagesInUse(enabledInOrder, Library(), languages);
        var plan = OneOfEachEffect(PatchedPaks.LeaveOutReplaced(PlanWithGaps(enabledInOrder, layout, leftOut, pins), enabledInOrder, id => store.Mods.FirstOrDefault(m => m.Id == id)));
        return plan with { Languages = languages };
    }

    /// <summary>Our copy comes and goes with the mods that need it; one that is not ours gets at most one empty file.</summary>
    private void AddUe4ss(List<DesiredFile> files, ModPackage[] free, Ue4ssChoice choice, Ue4ssLayout layout, Ue4ssState found, IReadOnlySet<InstallTarget> managed, SettingsSource? settings)
    {
        if (choice.FromLibrary && free.Any(m => m.Ue4ss is not null))
            files.AddRange(store.Loader!.InstallFiles.Where(f => f.Kind == FileKind.Ue4ssCore)
                // Still a file of UE4SS, only with another content: what the player changes in it is kept by the same rules, whoever brought it.
                .Select(f => settings is not null && f.Target!.Equals(Ue4ssSettings.Target(layout)) ? OfLoader(settings.Path, f.Target, settings.File.Size) : OfLoader(store.GetSourcePath(store.Loader, f), f.Target!, f.Size)));

        if (!free.Any(m => m.Ue4ss is { NeedsBpModLoader: true })) return;
        var switchOn = InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(layout)}/{Ue4ssPaths.BpModLoader}/{Ue4ssPaths.EnabledFile}");
        // Once it is there the loader counts as on because of it, so it must stay as long as it is needed.
        var off = found.Layout == layout && found.BpModLoader == BpModLoaderState.Off;
        if ((off || managed.Contains(switchOn)) && files.All(f => !f.Target.Equals(switchOn))) files.Add(OfLoader(store.EmptyFile, switchOn, 0));

        static DesiredFile OfLoader(string source, InstallTarget target, long size) =>
            new(IModStore.LoaderId, LoaderName, source, target, FileKind.Ue4ssCore, size);
    }

    /// <param name="butSettings">A mod can have settings of its own for UE4SS. When it is those of UE4SS that are needed, <see cref="BlockIncomplete"/> finds that they are gone.</param>
    private bool LoaderFilesThere(bool butSettings = false) => store.Loader is { } loader
        && loader.InstallFiles.All(f => File.Exists(store.GetSourcePath(loader, f)) || (butSettings && Path.GetFileName(f.LibraryPath).Equals(Ue4ssSettings.FileName, StringComparison.OrdinalIgnoreCase)));

    private bool FilesThere(ModPackage loader) => loader.InstallFiles.All(f => File.Exists(store.GetSourcePath(loader, f)));

    // ---- why a mod cannot be installed ----

    private ModBlock? BlockOf(ModPackage mod, Ue4ssChoice? choice)
    {
        if (mod.Ue4ss is not { } parts) return null;
        if (parts.NeedsReimport || mod.InstallFiles.Any(f => f.Kind is FileKind.Ue4ssMod or FileKind.LogicModPak && !Ue4ssPaths.Fits(f.Kind, f.Target!)))
            return new(BlockReason.ReimportNeeded, Trf($"这个 Mod 的脚本部分没有存进 Mod 库，{Ue4ssChoice.NotInstalled}请找到原来的压缩包，重新导入一次。"));
        if (choice is null) return null;
        if (choice.Block is not null) return choice.Block;
        if (parts.NeedsBpModLoader && !choice.HasBpModLoader)
        {
            return new(BlockReason.BpModLoaderMissing, choice.FromLibrary
                ? Trf($"这个 Mod 需要 UE4SS 自带的 BPModLoaderMod，Mod 库里那份 UE4SS 没有它，{Ue4ssChoice.NotInstalled}点“下载 UE4SS”换掉它；也可以自己下载 {Ue4ssChoice.DownloadName}，不用解压，直接拖进来。")
                : Trf($"这个 Mod 需要 UE4SS 自带的 BPModLoaderMod，游戏里的 UE4SS 没有它，{Ue4ssChoice.NotInstalled}这份 UE4SS 不是管理器安装的，管理器不会改它。请下载 {Ue4ssChoice.DownloadName}，用里面的 BPModLoaderMod 文件夹补全。"));
        }
        return FolderInTheWay(mod.InstallFiles.Where(f => f.Kind == FileKind.Ue4ssMod).Select(f => Ue4ssPaths.ToLayout(f.Target!, choice.Layout!.Value)));
    }

    private bool SameContent(string a, string b) => SameContent(a, b, out _, out _);

    private bool SameContent(string a, string b, out bool held, out bool unread) => SameContent(a, b, null, out held, out unread);

    /// <param name="checksum">Gets the CRC-32 when they are the same.</param>
    /// <param name="held">Another program has one of them open.</param>
    /// <param name="unread">One could not be read, so nobody knows.</param>
    private bool SameContent(string a, string b, Action<uint>? checksum, out bool held, out bool unread)
    {
        (held, unread) = (false, false);
        var opening = a;
        try
        {
            using var first = Open(a);
            opening = b;
            using var second = Open(b);
            if (first.Length != second.Length) return false;
            var left = new byte[81920];
            var right = new byte[81920];
            var crc = new Crc32();
            while (true)
            {
                var read = first.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
                if (second.ReadAtLeast(right, right.Length, throwOnEndOfStream: false) != read || !left.AsSpan(0, read).SequenceEqual(right.AsSpan(0, read))) return false;
                if (checksum is not null) crc.Append(left.AsSpan(0, read));
                if (read == left.Length) continue;
                checksum?.Invoke(crc.Value);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            (held, unread) = (NoteIfHeld(ex, opening), true);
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
            notices.Add(Trf($"游戏里 UE4SS 的 {string.Join(Tr("、"), gone)} 不见了，可能被杀毒软件隔离了，脚本类 Mod 现在不会生效。点“应用”会重新放回去；如果又不见了，请在杀毒软件里允许它。"));
        if (DllsOf(wanted, IModStore.LoaderId).Count > 0 && found is { Owner: Ue4ssOwner.Managed, Problem: Ue4ssProblem.ProxyDoesNotFit })
            notices.Add(Tr("游戏里的 dwmapi.dll 被换成了旧版 3.0.1 的，UE4SS 不会启动，脚本类 Mod 现在不会生效。请删掉游戏 Win64 文件夹里的 dwmapi.dll，再点“应用”。"));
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
        var report = inspector.Inspect(_game!, store.Settings, managed);
        var status = new Ue4ssStatus(report.Ue4ss, store.Loader, 0);
        if (report.Ue4ss.Owner == Ue4ssOwner.Vortex)
            throw new ManagerException(Tr("游戏里的 UE4SS 由 Vortex 安装，管理器不能接管，什么都没有改动。请先在 Vortex 里清除已部署的 Mod（Purge），再点“刷新”。"));
        if (!status.CanTakeOver) throw new ManagerException(Tr("游戏里现在没有需要接管的 UE4SS，什么都没有改动。请点“刷新”看一下最新的情况。"));
        // Asked before anything moves: the player must not end up without any UE4SS.
        if (Ue4ssChoice.Of(Ue4ssState.None, store.Loader, LoaderFilesThere()).Block is not null)
            throw new ManagerException(Trf($"Mod 库里还没有可以用的 UE4SS，所以没有接管，什么都没有改动。请先下载 {Ue4ssChoice.DownloadName}，不用解压，直接拖进来，然后再接管。"));
        var files = report.Ue4ss.Files.ToArray();
        RequireNotVortex(report, managed, files);
        RequireNoVortex(op, engine, Tr("移动 UE4SS"));
        var others = OtherScriptMods(files);
        ct.ThrowIfCancellationRequested();
        op.Mutated = true;
        var aside = await engine.SetAsideAsync(files.Select(f => InstallTarget.Create(TargetRoot.Game, f)).ToArray(), progress, ct).ConfigureAwait(false);
        op.Notices.Add(Tr("游戏里原来的 UE4SS 已经整套移到一边，没有删除，可以在设置里放回去。点“应用”后会装上 Mod 库里的那份。")
            + (others.Count == 0 ? string.Empty : Trf($"这些脚本 Mod 也一起移走了：{string.Join(Tr("、"), others)}。想继续用，请把它们的压缩包重新导入。")));
        op.Notices.AddRange(aside.Warnings);
    });

    /// <summary>Vortex would put its files back with the next deployment, or complain about them.</summary>
    private void RequireNotVortex(EnvironmentReport report, IReadOnlySet<InstallTarget> managed, IReadOnlyList<string> paths)
    {
        if (report.Findings.All(f => f.Kind != EnvironmentFindingKind.VortexManaged)) return;
        if (new ForeignFiles(_game!, report).HasVortexFiles(paths))
            throw new ManagerException(Tr("要移走的文件里有一部分由 Vortex 安装，管理器不会动它们，什么都没有改动。请先在 Vortex 里清除已部署的 Mod（Purge），再点“刷新”。"));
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
        // What the windows show is of the last state.
        var seen = State?.StoredPlayerFiles.FirstOrDefault(s => s.Folder == folder)?.Files ?? [];
        await engine.DeletePlayerFilesAsync(folder, seen, ct).ConfigureAwait(false);
    });
}
