using System.Text;
using RonMods.Contracts;

namespace RonMods.Manager.Tests;

/// <summary>Call log, fault injection and an overlap detector shared by all fakes.</summary>
public sealed class Probe
{
    private readonly List<string> _calls = [];
    private int _inside;
    public volatile string? FailAt;
    /// <summary>Runs with every call; may throw.</summary>
    public Action<string>? OnHit;
    public Func<Exception> MakeFailure = () => new InvalidOperationException("boom");
    public volatile bool Overlapped;

    public IReadOnlyList<string> Calls { get { lock (_calls) return _calls.ToArray(); } }
    public int Count(string name) => Calls.Count(c => c == name);
    public void Clear() { lock (_calls) _calls.Clear(); }

    public System.Collections.Concurrent.ConcurrentDictionary<int, bool> ThreadIds { get; } = new();
    public ICollection<int> Threads => ThreadIds.Keys;

    public void Hit(string name)
    {
        ThreadIds[Environment.CurrentManagedThreadId] = true;
        lock (_calls) _calls.Add(name);
        if (FailAt == name) throw MakeFailure();
        OnHit?.Invoke(name);
    }

    /// <summary>Wrap a mutating call: two at the same time means the manager did not serialise.</summary>
    public IDisposable Exclusive()
    {
        if (Interlocked.Increment(ref _inside) != 1) Overlapped = true;
        Thread.Yield();
        return new Leave(this);
    }

    private sealed class Leave(Probe probe) : IDisposable
    {
        public void Dispose() => Interlocked.Decrement(ref probe._inside);
    }
}

public sealed class FakeLocator(Probe probe) : IGameLocator
{
    public GameInstall? Detected;
    public Dictionary<string, GameInstall> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public volatile bool Running;
    public int Launched;

    public GameInstall? Detect() { probe.Hit("locator.Detect"); return Detected; }
    public GameInstall? FromFolder(string folder) { probe.Hit("locator.FromFolder"); return Folders.GetValueOrDefault(folder); }
    public bool IsGameRunning() { probe.Hit("locator.IsGameRunning"); return Running; }
    public int Verified;
    public void VerifyFiles() { probe.Hit("locator.VerifyFiles"); Verified++; }
    /// <summary>Null: Steam's list cannot be read.</summary>
    public HashSet<string>? Originals;
    public bool SteamKnows = true;
    public IReadOnlySet<string>? OriginalFiles(GameInstall game) => Originals;
    public bool IsKnownToSteam(GameInstall game) => SteamKnows;
    public void Launch() { probe.Hit("locator.Launch"); Launched++; }
}

public sealed class FakeInspector(Probe probe) : IEnvironmentInspector
{
    public List<string> ForeignPaks { get; } = [];
    public List<EnvironmentFinding> Findings { get; } = [];
    /// <summary>What somebody else put into the game.</summary>
    public Ue4ssState ByOthers = Ue4ssState.None;
    public RonbankFound RonbankByOthers;
    /// <summary>A virus scanner took our dll out of the game; the engine still has it in its records.</summary>
    public bool RonbankIsGone;
    public ReShadeFound ReShadeByOthers;
    public bool ReShadeIsGone;
    public HashSet<string> ForeignShaders { get; } = new(StringComparer.OrdinalIgnoreCase);

    public EnvironmentReport Inspect(GameInstall game, AppSettings settings, IReadOnlySet<InstallTarget> managed)
    {
        probe.Hit("inspector.Inspect");
        return new EnvironmentReport(Findings.ToArray(), ForeignPaks.ToArray())
        {
            Ue4ss = Look(managed),
            Ronbank = managed.Contains(InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll)) && !RonbankIsGone ? RonbankFound.Managed : RonbankByOthers,
            ReShade = managed.Contains(InstallTarget.Create(TargetRoot.Game, ReShadePaths.Dll)) && !ReShadeIsGone ? ReShadeFound.Managed : ReShadeByOthers,
            ForeignShaders = ForeignShaders,
        };
    }

    /// <summary>Like the real one, our own files in the game count as well.</summary>
    private Ue4ssState Look(IReadOnlySet<InstallTarget> managed)
    {
        foreach (var layout in Enum.GetValues<Ue4ssLayout>())
        {
            var mods = Ue4ssPaths.ModsRoot(layout);
            bool Has(string path) => managed.Contains(InstallTarget.Create(TargetRoot.Game, path));
            if (ByOthers.Owner == Ue4ssOwner.None && Has(Ue4ssPaths.Root(layout) + "/UE4SS.dll"))
                return new Ue4ssState(Ue4ssOwner.Managed, layout, null, Ue4ssProblem.None) { BpModLoader = Has(mods + "/BPModLoaderMod/Scripts/main.lua") ? BpModLoaderState.On : BpModLoaderState.Missing };
            if (ByOthers is { BpModLoader: BpModLoaderState.Off } && ByOthers.Layout == layout && Has(mods + "/BPModLoaderMod/enabled.txt"))
                return ByOthers with { BpModLoader = BpModLoaderState.On };
        }
        return ByOthers;
    }
}

public sealed class FakeArchives(Probe probe) : IArchiveService
{
    public Dictionary<string, Dictionary<string, string>> Sources { get; } = [];
    public List<string> Extracted { get; } = [];
    public bool Truncate;
    /// <summary>Name of a file that a virus scanner takes away as soon as it is on the disk.</summary>
    public string? Quarantined;
    /// <summary>Name of a file whose content is damaged in the archive.</summary>
    public string? Damaged;

    public bool CanOpen(string path) => Sources.ContainsKey(path);
    public bool NoSpace;

    public Task<PackageListing> ListAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        probe.Hit("archives.List");
        ct.ThrowIfCancellationRequested();
        if (!Sources.TryGetValue(paths[0], out var entries)) throw new ArchiveException("压缩包已损坏，无法读取。");
        return Task.FromResult(new PackageListing(Path.GetFileName(paths[0]), entries.Select(e => new PackageEntry(e.Key, e.Value.All(c => c < 256) ? e.Value.Length : Encoding.UTF8.GetByteCount(e.Value))).ToArray(), []));
    }

    public async Task ExtractAsync(IReadOnlyList<string> paths, IReadOnlySet<string> entries, string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var _ = probe.Exclusive();
        await Task.Yield();
        foreach (var entry in entries)
        {
            if (NoSpace) throw new ArchiveException("磁盘空间不足。") { NoSpace = true };
            if (Path.GetFileName(entry) == Damaged) throw new ArchiveException("压缩包已损坏。");
            var full = Path.Combine(destination, entry);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var content = Sources[paths[0]][entry];
            // One byte per character where that is possible, as a dll needs it.
            File.WriteAllText(full, Truncate ? content[..^1] : content, content.All(c => c < 256) ? Encoding.Latin1 : new UTF8Encoding(false));
            Extracted.Add(entry);
            if (Path.GetFileName(entry) == Quarantined) File.Delete(full);
        }
        // Fails late on purpose: the partly written folder is the manager's problem then.
        probe.Hit("archives.Extract");
        ct.ThrowIfCancellationRequested();
    }
}

public sealed class FakeAnalyzer(Probe probe) : IPackageAnalyzer
{
    public int? NexusId;
    public string? NexusVersion;
    public DateTimeOffset? NexusUploadedAt;
    public List<AnalysisIssue> Issues { get; } = [];
    /// <summary>For an archive with "Scripts/" at its top: the script folder it gets.</summary>
    public string? MadeUpFolder;

    public static (FileKind Kind, InstallTarget? Target) Classify(string path)
    {
        var name = Path.GetFileName(path);
        // "UE4SS/..." is UE4SS itself, "Mods/..." a script mod, "Lost/..." one from a version that did not keep scripts.
        if (path.StartsWith("UE4SS/")) return (FileKind.Ue4ssCore, null);
        if (path.StartsWith("Lost/")) return (FileKind.Ue4ssMod, null);
        if (path.StartsWith("Mods/")) return path == "Mods/mods.txt" ? (FileKind.Ue4ssCore, null) : (FileKind.Ue4ssMod, InstallTarget.Create(TargetRoot.Game, GameFolders.Binaries + "/ue4ss/" + path));
        if (path.StartsWith("ModBanks/")) return (FileKind.FmodBank, InstallTarget.Create(TargetRoot.Game, GameFolders.Fmod + "/" + path));
        if (path.StartsWith("LogicMods/")) return (FileKind.LogicModPak, InstallTarget.Create(TargetRoot.Game, GameFolders.Paks + "/" + path));
        if (path.StartsWith("Shaders/") || path.StartsWith("Textures/")) return (FileKind.ReShadeShader, InstallTarget.Create(TargetRoot.Game, ReShadePaths.ShaderRoot + "/" + path));
        if (path.StartsWith("Presets/")) return (FileKind.ReShadePreset, InstallTarget.Create(TargetRoot.Game, ReShadePaths.Presets + "/" + name));
        if (path.StartsWith(GameFolders.Binaries + "/")) return (FileKind.GameDll, InstallTarget.Create(TargetRoot.Game, path));
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".pak" => (FileKind.Pak, InstallTarget.Create(TargetRoot.Game, GameFolders.ManagedPaks + "/" + name)),
            ".bank" => (FileKind.FmodBank, InstallTarget.Create(TargetRoot.Game, GameFolders.Fmod + "/" + name)),
            ".sav" => (FileKind.WorldGenSave, InstallTarget.Create(TargetRoot.LocalAppData, GameFolders.SaveGames + "/" + name)),
            ".dll" => (FileKind.Injector, null),
            // Without the folder of a character, always.
            ".ogg" => (FileKind.VoiceOver, null),
            _ => (FileKind.Document, null),
        };
    }

    public PackageAnalysis Analyze(PackageListing listing)
    {
        probe.Hit("analyzer.Analyze");
        Hints.Add(listing.RonbankDll);
        PresetHints.Add(listing.ReShadePresets);
        var ronbank = Ronbank(listing);
        var reShade = listing.Entries.Where(e => e.Path == listing.ReShadeDll).Select(e => new BundledReShade(new PlannedFile(e.Path, e.Size, FileKind.ReShadeCore, InstallTarget.Create(TargetRoot.Game, ReShadePaths.Dll)))).SingleOrDefault();
        var files = listing.Entries.Select(e => e.Path == listing.ReShadeDll ? new PlannedFile(e.Path, e.Size, FileKind.ReShadeCore, null)
            : listing.ReShadePresets.Contains(e.Path) ? new PlannedFile(e.Path, e.Size, FileKind.ReShadePreset, InstallTarget.Create(TargetRoot.Game, ReShadePaths.Presets + "/" + Path.GetFileName(e.Path)))
            : ronbank?.Files.Any(f => f.SourcePath == e.Path) == true ? new PlannedFile(e.Path, e.Size, FileKind.BankLoader, null)
            : new PlannedFile(e.Path, e.Size, Classify(e.Path).Kind, Classify(e.Path).Target)).ToArray();
        if (MadeUpFolder is { } made)
            files = files.Select(f => f.SourcePath.StartsWith("Scripts/") || (f.SourcePath.EndsWith(".ini") && f.Kind != FileKind.ReShadePreset)
                ? f with { Kind = FileKind.Ue4ssMod, Target = InstallTarget.Create(TargetRoot.Game, $"{GameFolders.Binaries}/ue4ss/Mods/{made}/{f.SourcePath}") } : f).ToArray();
        return new PackageAnalysis(Path.GetFileNameWithoutExtension(listing.SourceName), "1.0",
            new ModSource(listing.SourceName, null, NexusId, NexusVersion, NexusUploadedAt), files, [], Voices(files), Issues.ToArray())
        {
            Loader = Loader(listing),
            BankLoader = ronbank,
            IsBankLoaderOnly = ronbank is not null && files.All(f => f.Target is null),
            NamedScriptFolder = MadeUpFolder,
            ReShade = reShade,
            IsReShadeOnly = reShade is not null && files.All(f => f.Target is null),
            IsLoaderOnly = listing.Entries.All(e => e.Path.StartsWith("UE4SS/")),
            ModsTxtPath = listing.Entries.FirstOrDefault(e => e.Path == "Mods/mods.txt")?.Path,
        };
    }

    /// <summary>The hint of every listing that was analysed.</summary>
    public List<string?> Hints { get; } = [];
    public List<IReadOnlySet<string>> PresetHints { get; } = [];

    /// <summary>Like the real one, a dll in the folder of a script mod belongs to that mod.</summary>
    private static BundledBankLoader? Ronbank(PackageListing listing)
    {
        if (listing.RonbankDll is not { } dll || dll.StartsWith("Mods/")) return null;
        var ini = dll[..^RonbankPaths.DllName.Length] + RonbankPaths.SettingsName;
        PlannedFile File(PackageEntry e, string target) => new(e.Path, e.Size, FileKind.BankLoader, InstallTarget.Create(TargetRoot.Game, target));
        return new BundledBankLoader([File(listing.Entries.Single(e => e.Path == dll), RonbankPaths.Dll), .. listing.Entries.Where(e => e.Path == ini).Select(e => File(e, RonbankPaths.Settings))]);
    }

    private static VoiceFolderQuestion[] Voices(IEnumerable<PlannedFile> files) =>
        [.. files.Where(f => f.Kind == FileKind.VoiceOver).GroupBy(f => Path.GetDirectoryName(f.SourcePath)!.Replace('\\', '/')).Select((g, i) => new VoiceFolderQuestion($"q{i + 1}", g.Key, [.. g.Select(f => f.SourcePath)], []))];

    public string CharacterFolder(string name) => name.Equals("SWATJudge", StringComparison.OrdinalIgnoreCase) ? "SWATJudge" : name;

    /// <summary>The path below "UE4SS/" is the one below Win64.</summary>
    private static BundledLoader? Loader(PackageListing listing)
    {
        var files = listing.Entries.Where(e => e.Path.StartsWith("UE4SS/"))
            .Select(e => new PlannedFile(e.Path, e.Size, FileKind.Ue4ssCore, InstallTarget.Create(TargetRoot.Game, GameFolders.Binaries + e.Path["UE4SS".Length..]))).ToArray();
        if (files.Length == 0) return null;
        var isNew = files.Any(f => f.SourcePath == "UE4SS/ue4ss/UE4SS.dll");
        return new BundledLoader(isNew ? Ue4ssLayout.New : Ue4ssLayout.Old, isNew ? "4.0.0" : "3.0.1", files.Any(f => f.SourcePath == "UE4SS/dwmapi.dll"), files);
    }

    public IReadOnlyList<ModFile> Resolve(PackageAnalysis analysis, ImportChoices choices)
    {
        probe.Hit("analyzer.Resolve");
        if (choices.Name == "?") throw new ImportChoiceException("还有一个选项没有选。");
        InstallTarget? PlaceOf(PlannedFile file) => file.Target ?? (analysis.VoiceQuestions.FirstOrDefault(q => q.SourcePaths.Contains(file.SourcePath)) is { } question
            && choices.VoiceFolders.TryGetValue(question.Id, out var folder) ? VoiceGroups.PlaceOf(folder, file.SourcePath) : null);
        return analysis.Files.Select(f => new ModFile(f.SourcePath, f.Kind, PlaceOf(f), f.Size, !(PlaceOf(f) is null && f.Kind.CanDeploy()))).ToArray();
    }
}

/// <summary>A "pak" in these tests is a text file with one asset path per line.</summary>
public sealed class FakePakReader(Probe probe) : IPakReader
{
    public PakInfo Read(string filePath, CancellationToken ct)
    {
        probe.Hit("pak.Read");
        return new PakInfo(filePath, PakReadStatus.Ok, 11, "../../../", File.ReadAllLines(filePath).Where(l => l.Contains('/')).ToArray(), null);
    }
}

public sealed class FakePriority : IPakPriority
{
    public IReadOnlyList<MountedPak> Sort(IEnumerable<MountedPak> paks) => paks.ToArray();
}

public sealed class FakeDetector(Probe probe) : IConflictDetector
{
    public IReadOnlyList<MountedPak> LastPaks = [];

    public ConflictReport Detect(IReadOnlyList<DesiredFile> desired, IReadOnlyList<MountedPak> paks)
    {
        probe.Hit("detector.Detect");
        LastPaks = paks;
        var conflicts = new List<ModConflict>();
        foreach (var group in desired.GroupBy(d => d.Target).Where(g => g.Count() > 1))
            conflicts.Add(new ModConflict(ConflictKind.SameTarget, group.Select(d => new ConflictParticipant(d.ModId, d.ModName, d.SourcePath)).ToArray(), [group.Key.RelativePath], false));
        var byAsset = paks.SelectMany(p => p.Info.AssetPaths.Select(a => (a, p))).GroupBy(x => x.a).Where(g => g.Count() > 1);
        foreach (var group in byAsset)
            conflicts.Add(new ModConflict(ConflictKind.SameAsset, group.Select(x => new ConflictParticipant(x.p.ModId, x.p.DisplayName, x.p.GameRelativePath)).ToArray(), [group.Key], false));
        return new ConflictReport(conflicts, paks.Where(p => p.Info.Status != PakReadStatus.Ok).Select(p => p.Info).ToArray());
    }
}

public sealed class FakePlanner(Probe probe) : ILoadOrderPlanner
{
    /// <summary>Name of a mod that cannot be placed.</summary>
    public string? Refuse;

    public LoadOrderPlan Plan(IReadOnlyList<ModPackage> enabledInOrder, Func<ModPackage, ModFile, string> sourcePath, Ue4ssLayout layout)
    {
        probe.Hit("planner.Plan");
        var all = new List<DesiredFile>();
        var number = 0;
        var refused = new List<RefusedMod>();
        foreach (var mod in enabledInOrder)
        {
            number++;
            if (mod.Name == Refuse) { refused.Add(new RefusedMod(mod.Id, "路径太长，所以整个 Mod 都没有装进游戏。")); continue; }
            foreach (var file in mod.InstallFiles)
            {
                var target = Ue4ssPaths.ToLayout(file.Target!, layout);
                if (file.Kind == FileKind.Pak)
                    target = InstallTarget.Create(TargetRoot.Game, $"{GameFolders.ManagedPaks}/{number:0000}-{mod.FolderName}/{target.RelativePath[(GameFolders.ManagedPaks.Length + 1)..]}");
                all.Add(new DesiredFile(mod.Id, mod.Name, sourcePath(mod, file), target, file.Kind, file.Size));
            }
        }
        var winners = all.GroupBy(f => f.Target).Select(g => g.Last()).ToHashSet();
        return new LoadOrderPlan(all.Where(winners.Contains).ToArray(), all.Where(f => !winners.Contains(f)).ToArray()) { All = all, Refused = refused };
    }
}

/// <summary>Remembers the content it "installed".</summary>
public sealed class FakeEngine(Probe probe) : IDeploymentEngine
{
    public Dictionary<InstallTarget, (string Content, string Mod, Guid Id)> Installed { get; } = [];
    public List<DriftedFile> Drift { get; } = [];
    public DeploymentResult? Interrupted;
    public List<string> Warnings { get; } = [];
    public int Unrecorded;
    public Action? OnRestore;
    /// <summary>Targets where taking our file out puts an original back.</summary>
    public List<InstallTarget> Backups { get; } = [];
    public List<SetAsideEntry> Aside { get; } = [];
    public IReadOnlyList<SetAsideEntry> SetAside => Aside.ToArray();
    public List<string> RestoreWarnings { get; } = [];
    public List<string> RemoveWarnings { get; } = [];
    public int Applies, Restores, Removals;
    /// <summary>Part of a target path that is too long for this game folder.</summary>
    public string? TooLong;
    /// <summary>Nobody may read this file in the game.</summary>
    public string? Unreadable;
    /// <summary>Wanted targets the engine leaves alone because the game has its own file there.</summary>
    public HashSet<InstallTarget> Occupied { get; } = [];
    public List<PlayerFileStep> PlayerSteps { get; } = [];
    /// <summary>File names a virus scanner does not let into the game.</summary>
    public HashSet<string> Scanned { get; } = [];
    public TakenCause ScannedBy = TakenCause.Scanner;
    /// <summary>What was handed over with each try.</summary>
    public List<IReadOnlyList<DesiredFile>> Tries { get; } = [];
    /// <summary>Another window writes its records: count it up.</summary>
    public int Records;
    /// <summary>Runs once, after the next preview was made.</summary>
    public Action? AfterPreview;
    public IReadOnlySet<InstallTarget> StayingFiles { get; set; } = new HashSet<InstallTarget>();
    public List<StoredPlayerFiles> Stored { get; } = [];
    public IReadOnlyList<StoredPlayerFiles> StoredPlayerFiles => Stored.ToArray();
    public Task DeletePlayerFilesAsync(string folder, CancellationToken ct)
    {
        probe.Hit("engine.DeletePlayerFiles");
        Stored.RemoveAll(s => s.Folder == folder);
        return Task.CompletedTask;
    }

    public DeploymentPreview Preview(IReadOnlyList<DesiredFile> desired)
    {
        probe.Hit("engine.Preview");
        var steps = new List<DeployStep>();
        var wanted = new HashSet<InstallTarget>();
        foreach (var file in desired)
        {
            wanted.Add(file.Target);
            if (Occupied.Contains(file.Target)) continue;
            if (!Installed.TryGetValue(file.Target, out var now)) steps.Add(new DeployStep(DeployAction.Add, file.Target, file.ModName, file.Size, false) { ModId = file.ModId });
            else if (now.Content != File.ReadAllText(file.SourcePath)) steps.Add(new DeployStep(DeployAction.Update, file.Target, file.ModName, file.Size, false) { ModId = file.ModId });
        }
        steps.AddRange(Installed.Where(i => !wanted.Contains(i.Key)).Select(i => new DeployStep(DeployAction.Remove, i.Key, i.Value.Mod, 0, false) { ModId = i.Value.Id }));
        steps.AddRange(Backups.Where(b => !wanted.Contains(b)).Select(b => new DeployStep(DeployAction.RestoreOriginal, b, null, 0, false)));
        var preview = new DeploymentPreview(steps, Drift.ToArray())
        {
            Unrecorded = Unrecorded, PlayerFiles = PlayerSteps.ToArray(),
            Skipped = desired.Where(d => Occupied.Contains(d.Target)).Select(d => new SkippedFile(d.Target, d.ModId, "游戏里已经有这张地图的缓存，没有覆盖它。")).ToArray(),
        };
        (var then, AfterPreview) = (AfterPreview, null);
        then?.Invoke();
        return preview;
    }

    public string RecordsVersion { get { probe.Hit("engine.RecordsVersion"); return Records.ToString(); } }
    public bool HasInterruptedRun => Interrupted is not null;

    public IReadOnlyList<RefusedMod> FindTooLong(IReadOnlyList<DesiredFile> desired) => TooLong is null ? [] : desired.Where(d => d.Target.RelativePath.Contains(TooLong))
        .GroupBy(d => d.ModId).Select(g => new RefusedMod(g.Key, $"路径太长：{g.First().Target.RelativePath}，所以整个 Mod 都没有装进游戏。")).ToArray();

    public IReadOnlyList<RefusedMod> FindUnreadable(IReadOnlyList<DesiredFile> desired) => Unreadable is null ? [] : desired.Where(d => d.Target.RelativePath.Contains(Unreadable))
        .GroupBy(d => d.ModId).Select(g => new RefusedMod(g.Key, $"读不了 {g.First().Target.RelativePath}。")).ToArray();

    public IReadOnlyList<DesiredFile> FindMissing(IReadOnlyList<DesiredFile> desired) =>
        desired.Where(d => !File.Exists(d.SourcePath)).ToArray();

    public Task<DeploymentResult> ApplyAsync(IReadOnlyList<DesiredFile> desired, string expectedRecords, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        expectedRecords != Records.ToString() ? throw new RecordsChangedException("另一个窗口刚刚改动过。") : ApplyAsync(desired, progress, ct);

    public async Task<DeploymentResult> ApplyAsync(IReadOnlyList<DesiredFile> desired, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var _ = probe.Exclusive();
        await Task.Yield();
        probe.Hit("engine.Apply");
        ct.ThrowIfCancellationRequested();
        Tries.Add(desired);
        // Like the real one it goes on by itself without ronbank or ReShade.
        var tools = desired.Where(d => d.Kind is FileKind.BankLoader or FileKind.ReShadeCore && Scanned.Contains(Path.GetFileName(d.Target.RelativePath))).ToArray();
        desired = desired.Where(d => tools.All(t => t.Kind != d.Kind)).ToArray();
        if (desired.FirstOrDefault(d => Scanned.Contains(Path.GetFileName(d.Target.RelativePath))) is { } taken)
            throw new DeploymentException("文件刚写入就不见了。这次的改动已全部撤回。") { Taken = new TakenFile(taken.ModId, Path.GetFileName(taken.Target.RelativePath), ScannedBy, false, []) };
        Applies++;
        Drift.Clear();
        Unrecorded = 0;
        PlayerSteps.Clear();
        Records++;
        var next = desired.Where(d => !Occupied.Contains(d.Target)).ToDictionary(d => d.Target, d => (File.ReadAllText(d.SourcePath), d.ModName, d.ModId));
        Installed.Clear();
        foreach (var pair in next) Installed[pair.Key] = pair.Value;
        progress?.Report(new OperationProgress("完成", 1, 1));
        string[] left = [.. tools.Select(t => $"{t.ModName} 的 {Path.GetFileName(t.Target.RelativePath)} 没能留在游戏里。")];
        return new DeploymentResult(0, 0, 0, 0, [.. left, .. Warnings]) { ToolsLeftOut = left };
    }

    public async Task<DeploymentResult> RestoreAllAsync(IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var _ = probe.Exclusive();
        await Task.Yield();
        probe.Hit("engine.RestoreAll");
        Restores++;
        OnRestore?.Invoke();
        Installed.Clear();
        return new DeploymentResult(0, 0, 0, 0, RestoreWarnings.ToArray());
    }

    public async Task<DeploymentResult> RemoveModAsync(Guid modId, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var _ = probe.Exclusive();
        await Task.Yield();
        probe.Hit("engine.RemoveMod");
        ct.ThrowIfCancellationRequested();
        Removals++;
        foreach (var target in Installed.Where(i => i.Value.Id == modId).Select(i => i.Key).ToArray()) Installed.Remove(target);
        return new DeploymentResult(0, 0, 0, 0, RemoveWarnings.ToArray());
    }

    public IReadOnlyDictionary<InstallTarget, Guid> ManagedOwners { get { probe.Hit("engine.ManagedOwners"); return Installed.ToDictionary(i => i.Key, i => i.Value.Id); } }

    public Task<DeploymentResult?> RecoverAsync(CancellationToken ct)
    {
        probe.Hit("engine.Recover");
        ct.ThrowIfCancellationRequested();
        var result = Interrupted;
        Interrupted = null;
        return Task.FromResult(result);
    }

    public Task<SetAsideEntry> SetAsideAsync(IReadOnlyList<InstallTarget> targets, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var _ = probe.Exclusive();
        probe.Hit("engine.SetAside");
        ct.ThrowIfCancellationRequested();
        var entry = new SetAsideEntry("aside" + (Aside.Count + 1), DateTimeOffset.UtcNow, targets.Select(t => t.RelativePath).ToArray(), 1, "/aside");
        Aside.Add(entry);
        return Task.FromResult(entry);
    }

    public string? GameRoot;
    public Task<DeletedFiles> DeleteOthersAsync(IReadOnlyList<AgreedFile> files, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var _ = probe.Exclusive();
        probe.Hit("engine.DeleteOthers");
        ct.ThrowIfCancellationRequested();
        foreach (var file in files) File.Delete(Path.Combine(GameRoot!, file.Path));
        return Task.FromResult(new DeletedFiles(files.Count, []));
    }

    public Task<DeploymentResult> PutBackAsync(string setAsideId, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var _ = probe.Exclusive();
        probe.Hit("engine.PutBack");
        Aside.RemoveAll(e => e.Id == setAsideId);
        return Task.FromResult(new DeploymentResult(0, 0, 0, 0, ["有一个位置已经被占用"]));
    }

    public List<SetAsideEntry> Replaced { get; } = [];
    public IReadOnlyList<SetAsideEntry> Superseded => Replaced.ToArray();

    public Task<DeploymentResult> PutBackSupersededAsync(string id, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var _ = probe.Exclusive();
        probe.Hit("engine.PutBackSuperseded");
        Replaced.RemoveAll(e => e.Id == id);
        return Task.FromResult(new DeploymentResult(0, 0, 0, 1, ["一个旧文件没有放回"]));
    }

    public IReadOnlyList<string> AddedToSetAside(string setAsideId) => ["mine.txt"];
    public Task DeleteSetAsideAsync(string setAsideId, IReadOnlyCollection<string> added, CancellationToken ct) => Delete(Aside, "engine.DeleteSetAside " + string.Join("|", added), setAsideId);
    public Task DeleteSupersededAsync(string id, IReadOnlyCollection<string> seen, CancellationToken ct) => Delete(Replaced, "engine.DeleteSuperseded " + string.Join("|", seen), id);

    private Task Delete(List<SetAsideEntry> entries, string call, string id)
    {
        using var _ = probe.Exclusive();
        probe.Hit(call);
        if (entries.RemoveAll(e => e.Id == id) == 0) throw new DeploymentException("找不到这批文件。");
        return Task.CompletedTask;
    }

    public List<string> Chosen { get; } = [];
    public string? ChooseWarning;
    public string? ChooseReShadePreset(string preset)
    {
        probe.Hit("engine.ChooseReShadePreset");
        if (ChooseWarning is null) Chosen.Add(preset);
        return ChooseWarning;
    }

    /// <summary>Like the real one, only when the settings in the game are ours.</summary>
    public bool WouldChooseReShadePreset(string preset)
    {
        probe.Hit("engine.WouldChooseReShadePreset");
        return Installed.ContainsKey(InstallTarget.Create(TargetRoot.Game, ReShadePaths.Settings)) && Chosen.LastOrDefault() != preset;
    }

    public IReadOnlyList<DriftedFile> CheckDrift() => Drift.ToArray();

    public IReadOnlySet<InstallTarget> ManagedTargets { get { probe.Hit("engine.ManagedTargets"); return Installed.Keys.ToHashSet(); } }
}

public sealed class FakeEngines(Probe probe) : IDeploymentEngineFactory
{
    public Dictionary<string, FakeEngine> ByRoot { get; } = [];

    public IDeploymentEngine Create(GameInstall game, string libraryRoot)
    {
        probe.Hit("engines.Create");
        LastLibrary = libraryRoot;
        if (!ByRoot.TryGetValue(game.RootPath, out var engine)) ByRoot[game.RootPath] = engine = new FakeEngine(probe);
        return engine;
    }

    public string? LastLibrary;
    /// <summary>Another window moved the library away from here.</summary>
    public string? Left;
    public bool LibraryLeft(string libraryRoot) => Left == libraryRoot;
    public bool Held;
    public IDisposable HoldGameFolders(CancellationToken ct)
    {
        probe.Hit("engines.Hold");
        if (Held) throw new DeploymentException("另一个管理器窗口正在改动游戏文件。");
        return new MemoryStream();
    }
    /// <summary>Old folder -> new folder that the records may follow.</summary>
    public Dictionary<string, string> Moves { get; } = [];
    public bool HasInstalledFiles(string gameRoot) { probe.Hit("engines.HasInstalledFiles"); return ByRoot.TryGetValue(gameRoot, out var engine) && engine.Installed.Count > 0; }

    public bool TryFollowMovedGame(string oldGameRoot, GameInstall newGame, string libraryRoot)
    {
        probe.Hit("engines.TryFollow");
        if (Moves.GetValueOrDefault(oldGameRoot) != newGame.RootPath || !ByRoot.Remove(oldGameRoot, out var engine)) return false;
        ByRoot[newGame.RootPath] = engine;
        return true;
    }

    public FakeEngine For(GameInstall game) => ByRoot.TryGetValue(game.RootPath, out var engine) ? engine : ByRoot[game.RootPath] = new FakeEngine(probe);
}

public sealed class FakeStore(Probe probe, string root) : IModStore
{
    private readonly List<ModPackage> _mods = [];
    private readonly List<Profile> _profiles = [];
    private int _staging;

    public AppSettings Settings { get; private set; } = new();
    public IReadOnlyList<ModPackage> Mods => _mods.ToArray();
    public IReadOnlyList<Profile> Profiles => _profiles.ToArray();
    public Profile ActiveProfile => _profiles.First(p => p.Id == Settings.ActiveProfileId);
    public string? OtherRoot;
    public string LibraryRoot => OtherRoot ?? Settings.LibraryRoot ?? Path.Combine(root, "library");
    public IReadOnlyList<string> LoadWarnings { get; set; } = [];
    public string? LibraryRefusal;
    public IReadOnlyList<ModPackage>? FoundInNewLibrary;
    /// <summary>What is wrong on the disk besides a missing folder.</summary>
    public string? Problem;
    public bool IsOtherLibrary { get; set; }
    public bool MoveUnfinished { get; set; }
    private bool _ready = true;
    private string? Diagnose() => Problem ?? ((_mods.Count > 0 && !Directory.Exists(Path.Combine(LibraryRoot, "mods"))) || (Loader is not null && !Directory.Exists(LibraryRoot))
        ? $"找不到 Mod 库文件夹 {LibraryRoot}。请接好硬盘后点“刷新”。" : null);
    /// <summary>Like the real one: a library that is back can be used only after the next load.</summary>
    public string? LibraryProblem => Diagnose() ?? (_ready ? null : "Mod 库现在可以访问了，但还没有重新读取它。请点“刷新”。");
    public void AdoptLibrary()
    {
        probe.Hit("store.AdoptLibrary");
        (Problem, IsOtherLibrary) = (null, false);
        LoadWarnings = ["已经改用现在的 Mod 库"];
        _ready = true;
    }
    /// <summary>What the player has put into the folder of a mod.</summary>
    public Func<IReadOnlyList<string>> Added = () => [];
    public IReadOnlyList<string> AddedFiles(Guid id) => Added();
    /// <summary>Runs before an import is undone, like another window that was faster.</summary>
    public Action? BeforeUndo;
    public string StagingRoot => Path.Combine(root, "staging");

    public void Load()
    {
        probe.Hit("store.Load");
        MoveUnfinished = false;
        _ready = Diagnose() is null;
        if (_profiles.Count > 0) return;
        var profile = new Profile(Guid.NewGuid(), "默认", [], new HashSet<Guid>());
        _profiles.Add(profile);
        Settings = Settings with { ActiveProfileId = profile.Id };
    }

    public void SaveSettings(AppSettings settings)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.SaveSettings");
        if (settings.LibraryRoot != Settings.LibraryRoot && settings.LibraryRoot is { } wanted)
        {
            if (LibraryRefusal is not null) throw new InvalidOperationException(LibraryRefusal);
            // The real store uses a sub folder of a folder with other content, and reads everything again.
            settings = settings with { LibraryRoot = Path.Combine(wanted, IAppPaths.LibraryFolderName) };
            Directory.CreateDirectory(Path.Combine(settings.LibraryRoot!, "mods"));
            if (FoundInNewLibrary is { } found) { _mods.Clear(); _mods.AddRange(found); }
            LoadWarnings = ["新的 Mod 库已经读取"];
            _ready = true;
        }
        Settings = settings;
    }

    public string CreateStagingFolder()
    {
        probe.Hit("store.CreateStagingFolder");
        var folder = Path.Combine(StagingRoot, $"s{++_staging}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private string ModFolder(string folderName) => Path.Combine(LibraryRoot, "mods", folderName);

    public ModPackage AddMod(string stagingFolder, string name, string? version, ModSource source, IReadOnlyList<ModFile> files, bool enable, IReadOnlyList<ModChoice>? choices = null, IReadOnlyList<VoiceGroup>? voices = null, Guid? id = null)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.AddMod");
        var folderName = "m" + (_mods.Count + 1) + "-" + new string(name.Where(char.IsAsciiLetterOrDigit).ToArray());
        Directory.CreateDirectory(Path.Combine(LibraryRoot, "mods"));
        Directory.Move(stagingFolder, ModFolder(folderName));
        files = files.Select(f => WithHash(f, Path.Combine(ModFolder(folderName), f.LibraryPath))).ToArray();
        var mod = new ModPackage(id ?? Guid.NewGuid(), name, folderName, version, source, DateTimeOffset.UtcNow, files, null) { Choices = choices ?? [], Voices = voices ?? [] };
        _mods.Add(mod);
        for (var i = 0; i < _profiles.Count; i++)
        {
            var p = _profiles[i];
            var on = enable && p.Id == Settings.ActiveProfileId;
            _profiles[i] = p with { Order = [.. p.Order, mod.Id], Enabled = on ? p.Enabled.Append(mod.Id).ToHashSet() : p.Enabled };
        }
        return mod;
    }

    /// <summary>Like the real one, which fills it for some kinds only.</summary>
    private static ModFile WithHash(ModFile file, string path) => file is { Selected: true, Kind: FileKind.ReShadeShader or FileKind.ReShadePreset or FileKind.ReShadeCore }
        ? file with { Sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))) } : file;

    public ModPackage ReplaceMod(Guid id, string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files, IReadOnlyList<ModChoice>? choices = null, SettingsReset? reset = null, IReadOnlyList<VoiceGroup>? voices = null)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.ReplaceMod");
        var index = _mods.FindIndex(m => m.Id == id);
        var folder = ModFolder(_mods[index].FolderName);
        Directory.Delete(folder, true);
        Directory.Move(stagingFolder, folder);
        return _mods[index] = _mods[index] with { Version = version, Source = source, Files = files, Choices = choices ?? [], Voices = voices ?? [], SettingsReset = reset, ImportedAt = DateTimeOffset.UtcNow };
    }

    public ModPackage SetVoices(Guid id, IReadOnlyList<VoiceGroup> voices)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.SetVoices");
        var index = _mods.FindIndex(m => m.Id == id);
        return _mods[index] = _mods[index] with { Files = VoiceGroups.Kept(_mods[index].Files, voices), Voices = voices };
    }

    public ModPackage SetChoices(Guid id, IReadOnlyList<ModChoice> choices)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.SetChoices");
        var index = _mods.FindIndex(m => m.Id == id);
        return _mods[index] = _mods[index] with { Choices = choices };
    }

    public void UpdateMod(ModPackage mod)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.UpdateMod");
        _mods[_mods.FindIndex(m => m.Id == mod.Id)] = mod;
    }

    public void RemoveMod(Guid id)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.RemoveMod");
        var mod = _mods.First(m => m.Id == id);
        _mods.Remove(mod);
        Directory.Delete(ModFolder(mod.FolderName), true);
        for (var i = 0; i < _profiles.Count; i++)
            _profiles[i] = _profiles[i] with { Order = _profiles[i].Order.Where(x => x != id).ToArray(), Enabled = _profiles[i].Enabled.Where(x => x != id).ToHashSet() };
    }

    public bool RemoveModIfUnchanged(ModPackage added)
    {
        BeforeUndo?.Invoke();
        if (_mods.FirstOrDefault(m => m.Id == added.Id) is not { } now || now != added) return false;
        RemoveMod(added.Id);
        return true;
    }

    public ModPackage? Loader { get; private set; }

    public ModPackage SetLoader(string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.SetLoader");
        Assert.All(files, f => Assert.True(f.Selected && f.Kind == FileKind.Ue4ssCore && Ue4ssPaths.Fits(f.Kind, f.Target!) && File.Exists(Path.Combine(stagingFolder, f.LibraryPath))));
        var folder = Path.Combine(LibraryRoot, "ue4ss");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(LibraryRoot);
        Directory.Move(stagingFolder, folder);
        return Loader = new ModPackage(IModStore.LoaderId, "UE4SS", "ue4ss", version, source, DateTimeOffset.UtcNow, files, null);
    }

    public void RemoveLoader() { probe.Hit("store.RemoveLoader"); Loader = null; Directory.Delete(Path.Combine(LibraryRoot, "ue4ss"), true); }

    public ModPackage? BankLoader { get; private set; }

    public ModPackage SetBankLoader(string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.SetBankLoader");
        Assert.Contains(files, f => f.Target!.Equals(InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll)));
        Assert.All(files, f => Assert.True(f.Selected && f.Kind == FileKind.BankLoader && RonbankPaths.Fits(f.Target!) && File.Exists(Path.Combine(stagingFolder, f.LibraryPath))));
        var folder = Path.Combine(LibraryRoot, "ronbank");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(LibraryRoot);
        Directory.Move(stagingFolder, folder);
        return BankLoader = new ModPackage(IModStore.BankLoaderId, "ronbank", "ronbank", version, source, DateTimeOffset.UtcNow, files, null);
    }

    public void RemoveBankLoader() { probe.Hit("store.RemoveBankLoader"); BankLoader = null; Directory.Delete(Path.Combine(LibraryRoot, "ronbank"), true); }

    public ModPackage? ReShade { get; private set; }

    public ModPackage SetReShade(string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.SetReShade");
        Assert.Contains(files, f => f.Target!.Equals(InstallTarget.Create(TargetRoot.Game, ReShadePaths.Dll)));
        Assert.All(files, f => Assert.True(f.Selected && (f.Kind == FileKind.ReShadeCore ? ReShadePaths.Fits(f.Target!) : ReShadePaths.FitsMod(FileKind.ReShadeShader, f.Target!) && f.Kind == FileKind.ReShadeShader) && new FileInfo(Path.Combine(stagingFolder, f.LibraryPath)).Length == f.Size));
        var folder = Path.Combine(LibraryRoot, "reshade");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(LibraryRoot);
        Directory.Move(stagingFolder, folder);
        return ReShade = new ModPackage(IModStore.ReShadeId, "ReShade", "reshade", version, source, DateTimeOffset.UtcNow, files.Select(f => WithHash(f, Path.Combine(folder, f.LibraryPath))).ToArray(), null);
    }

    public void RemoveReShade() { probe.Hit("store.RemoveReShade"); ReShade = null; Directory.Delete(Path.Combine(LibraryRoot, "reshade"), true); }

    public string EmptyFile
    {
        get
        {
            var path = Path.Combine(LibraryRoot, "empty", "enabled.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, string.Empty);
            return path;
        }
    }

    public string GetSourcePath(ModPackage mod, ModFile file) => mod.Id == IModStore.LoaderId ? Path.Combine(LibraryRoot, "ue4ss", file.LibraryPath)
        : mod.Id == IModStore.BankLoaderId ? Path.Combine(LibraryRoot, "ronbank", file.LibraryPath)
        : mod.Id == IModStore.ReShadeId ? Path.Combine(LibraryRoot, "reshade", file.LibraryPath) : Path.Combine(ModFolder(mod.FolderName), file.LibraryPath);

    public void SetActiveProfile(Guid id)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.SetActiveProfile");
        Settings = Settings with { ActiveProfileId = id };
    }

    public Profile CreateProfile(string name, Guid? copyFrom)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.CreateProfile");
        var source = _profiles.FirstOrDefault(p => p.Id == copyFrom);
        var profile = new Profile(Guid.NewGuid(), name, _mods.Select(m => m.Id).ToArray(), source?.Enabled.ToHashSet() ?? []);
        if (source is not null) profile = profile with { Choices = source.Choices };
        _profiles.Add(profile);
        return profile;
    }

    public void SaveProfile(Profile profile)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.SaveProfile");
        _profiles[_profiles.FindIndex(p => p.Id == profile.Id)] = profile;
    }

    public void DeleteProfile(Guid id)
    {
        using var _ = probe.Exclusive();
        probe.Hit("store.DeleteProfile");
        _profiles.RemoveAll(p => p.Id == id);
    }

    /// <summary>Puts a mod straight into the library, the way an earlier import would have.</summary>
    public ModPackage AddFiles(Guid id, IReadOnlyList<ModFile> files)
    {
        var index = _mods.FindIndex(m => m.Id == id);
        return _mods[index] = _mods[index] with { Files = [.. _mods[index].Files.Select(f => files.FirstOrDefault(a => a.LibraryPath == f.LibraryPath) ?? f)] };
    }

    public ModPackage Seed(string name, bool enabled, params (string Path, string Content)[] files)
    {
        if (_profiles.Count == 0) Load();
        var folderName = "m" + (_mods.Count + 1) + "-" + name;
        var list = new List<ModFile>();
        foreach (var (path, content) in files)
        {
            var full = Path.Combine(ModFolder(folderName), path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            var (kind, target) = FakeAnalyzer.Classify(path);
            list.Add(WithHash(new ModFile(path, kind, target, Encoding.UTF8.GetByteCount(content), !(target is null && kind.CanDeploy())), full));
        }
        var mod = new ModPackage(Guid.NewGuid(), name, folderName, "1.0", new ModSource(null, null, null, null, null), DateTimeOffset.UtcNow, list, null);
        _mods.Add(mod);
        for (var i = 0; i < _profiles.Count; i++)
        {
            var p = _profiles[i];
            _profiles[i] = p with { Order = [.. p.Order, mod.Id], Enabled = enabled && p.Id == Settings.ActiveProfileId ? p.Enabled.Append(mod.Id).ToHashSet() : p.Enabled };
        }
        return mod;
    }
}

/// <summary>Like the real one, a check without a record records and reports nothing.</summary>
public sealed class FakeWatch(Probe probe) : IStockFileWatch
{
    public string? Build;
    public bool Forgotten;
    public void RecordAgainLater(GameInstall game) { probe.Hit("watch.RecordAgainLater"); Forgotten = true; }

    public List<string> Changed { get; } = [];
    public IReadOnlySet<InstallTarget> LastManaged = new HashSet<InstallTarget>();
    public StockNotCompared NotCompared;

    public StockCheck Compare(GameInstall game, IReadOnlySet<InstallTarget> managed) => new(Check(game, managed), NotCompared);

    public IReadOnlyList<string> Check(GameInstall game, IReadOnlySet<InstallTarget> managed)
    {
        probe.Hit("watch.Check");
        LastManaged = managed;
        if (Forgotten) Changed.Clear();
        Forgotten = false;
        Build = game.BuildId;
        return Changed.ToArray();
    }

    public void Accept(GameInstall game, IReadOnlySet<InstallTarget> managed)
    {
        probe.Hit("watch.Accept");
        Build = game.BuildId;
        Changed.Clear();
    }
}

public sealed class FakeLogs : IGameLogs
{
    public GameLogs Value = GameLogs.None;
    /// <summary>Runs while the logs are read.</summary>
    public Action<CancellationToken>? WhileReading;
    /// <summary>Runs when logs are to be kept, on whatever thread that is.</summary>
    public Action<GameInstall>? OnKeep;
    public void Keep(GameInstall game) => OnKeep?.Invoke(game);
    public GameLogs Read(GameInstall game, CancellationToken ct) { WhileReading?.Invoke(ct); return Value; }
}

/// <summary>Everything wired together in a private temp folder.</summary>
public sealed class World : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "ronmods-manager-" + Guid.NewGuid().ToString("N"));
    public Probe Probe { get; } = new();
    public FakeLocator Locator { get; }
    public FakeInspector Inspector { get; }
    public FakeArchives Archives { get; }
    public FakeAnalyzer Analyzer { get; }
    public FakePakReader Paks { get; }
    public FakeDetector Detector { get; }
    public FakePlanner Planner { get; }
    public FakeStore Store { get; }
    public FakeEngines Engines { get; }
    public FakeGroups Groups { get; }
    public FakePacks Packs { get; }
    public FakeNexus Nexus { get; } = new();
    public FakeWatch Watch { get; }
    public FakeLogs Logs { get; } = new();
    public ModManager Manager { get; }
    public GameInstall Game { get; }

    public World(bool withGame = true)
    {
        Directory.CreateDirectory(Root);
        Locator = new FakeLocator(Probe);
        Inspector = new FakeInspector(Probe);
        Archives = new FakeArchives(Probe);
        Analyzer = new FakeAnalyzer(Probe);
        Paks = new FakePakReader(Probe);
        Detector = new FakeDetector(Probe);
        Planner = new FakePlanner(Probe);
        Store = new FakeStore(Probe, Root);
        Engines = new FakeEngines(Probe);
        Groups = new FakeGroups(Probe);
        Packs = new FakePacks(Probe);
        Watch = new FakeWatch(Probe);
        Game = new GameInstall(Path.Combine(Root, "game"), Path.Combine(Root, "localappdata"), "100", null);
        Engine.GameRoot = Game.RootPath;
        Locator.Folders[Game.RootPath] = Game;
        if (withGame) Locator.Detected = Game;
        Manager = new ModManager(Locator, Inspector, Archives, Analyzer, Paks, new FakePriority(), Detector, Planner, Store, Engines, Groups, Packs, Nexus, Watch, new FakeDownload(this), new FakeRonbankDownload(this), Logs, new FakeReShadeSetup(this), Downloads)
        {
            DownloadsFolder = Path.Combine(Root, "nexus"),
            RonbankReleases = [new RonbankRelease("0.1.0", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(KnownRonbank))), "")],
            IsStandard = (path, _) => File.Exists(path),
            ReShadeReleases = [new ReShadeRelease("6.9.1", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.Latin1.GetBytes(KnownReShade))), "")],
        };
    }

    public INexusDownloads? Downloads => new FakeNexusDownloads(this);
    public string NexusFileName { get; set; } = "Vests-111-1-0.zip";

    private sealed class FakeNexusDownloads(World world) : INexusDownloads
    {
        public NxmLink? ParseLink(string? text) => text == "ours" ? new NxmLink(1, 2, null, null, null) : null;
        public Task<string> FetchAsync(NxmLink link, string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
        {
            if (world.DownloadFailure is { } failure) throw failure;
            var path = Path.Combine(folder, $"{link.ModId}-{link.FileId}", world.NexusFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var made = world.Archive(world.NexusFileName, ("a.pak", "content"));
            File.Move(made, path, overwrite: true);
            world.Archives.Sources[path] = world.Archives.Sources[made];
            return Task.FromResult(path);
        }
    }

    /// <summary>What "GitHub" answers; null = the good file.</summary>
    public Exception? DownloadFailure { get; set; }
    /// <summary>What GitHub has now, made from the release that is known.</summary>
    public Func<ToolRelease, ToolRelease> Latest { get; set; } = known => known;
    /// <summary>What was asked for last.</summary>
    public ToolRelease? Fetched { get; private set; }
    /// <summary>The dll in the ronbank that is downloaded.</summary>
    public string DownloadedRonbank { get; set; } = KnownRonbank;
    /// <summary>The files in the UE4SS that is downloaded.</summary>
    public (string, string)[] DownloadedUe4ss { get; set; } = [("UE4SS/dwmapi.dll", "p"), ("UE4SS/ue4ss/UE4SS.dll", "d"), ("UE4SS/ue4ss/UE4SS-settings.ini", "s")];
    public string? DownloadFolder { get; private set; }
    /// <summary>Ids of the shader packages that were asked for, and those that cannot be had.</summary>
    public List<string> FetchedPackages { get; } = [];
    public HashSet<string> UnreachablePackages { get; } = [];
    /// <summary>The same for ReShade's standard shaders.</summary>
    public Exception? StandardFailure { get; set; }

    /// <summary>Content of the dll that counts as a known release here.</summary>
    public const string KnownRonbank = "MZ ronbank loader 0.1.0";

    /// <summary>A dll as far as anybody looks at it: the place of the header, the machine type, the text inside.</summary>
    public static string ReShadeDll(string text, bool is64Bit = true) =>
        "MZ" + new string('\0', 58) + "\u0040\0\0\0" + "PE\0\0" + (is64Bit ? "\u0064\u0086" : "\u004C\u0001") + "crosire's ReShade " + text;

    /// <summary>Content of the dll that counts as a known release here.</summary>
    public static readonly string KnownReShade = ReShadeDll("6.9.1");

    /// <summary>Installers by their path, with the dll in them.</summary>
    public Dictionary<string, string> Setups { get; } = [];

    public string Setup(string name, string dll)
    {
        var path = Path.Combine(Root, "downloads", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "installer " + dll);
        Setups[path] = dll;
        return path;
    }

    private sealed class FakeReShadeSetup(World world) : IReShadeSetup
    {
        public Task<string> FetchAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
        {
            world.DownloadFolder = folder;
            Directory.CreateDirectory(folder);
            if (world.DownloadFailure is { } failure) throw failure;
            return Task.FromResult(Pack(folder, "ReShade_Setup_6.9.1.zip", KnownReShade));
        }

        public Task<string> FetchStandardAsync(string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
        {
            if (world.StandardFailure is { } failure) throw failure;
            var standard = Path.Combine(folder, "standard");
            foreach (var file in ReShadePaths.StandardFiles)
            {
                var path = Path.Combine(standard, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "standard " + file.Path);
            }
            return Task.FromResult(standard);
        }

        public Task<string> FetchPackageAsync(ReShadePackage package, string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
        {
            world.DownloadFolder = folder;
            world.FetchedPackages.Add(package.Id);
            if (world.UnreachablePackages.Contains(package.Id)) throw new ManagerException($"现在连不上 GitHub，{package.Name} 没有下载成功。");
            var result = Path.Combine(folder, package.Id);
            foreach (var file in package.Files)
            {
                var path = Path.Combine(result, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, new string('x', (int)file.Size));
            }
            return Task.FromResult(result);
        }

        public string? Unpack(string setup, string folder)
        {
            world.DownloadFolder = folder;
            Directory.CreateDirectory(folder);
            return world.Setups.TryGetValue(setup, out var dll) ? Pack(folder, Path.GetFileNameWithoutExtension(setup) + ".zip", dll) : null;
        }

        private string Pack(string folder, string name, string dll)
        {
            var zip = Path.Combine(folder, name);
            File.WriteAllText(zip, dll);
            world.Archives.Sources[zip] = new() { [ReShadePaths.DllInSetup] = dll };
            return zip;
        }
    }

    private sealed class FakeRonbankDownload(World world) : IRonbankDownload
    {
        public Task<ToolRelease> FindAsync(CancellationToken ct, bool online = false) => Task.FromResult(world.Latest(new("ronbank", "0.1.0", RonbankPaths.KnownFileName, RonbankPaths.KnownFileUrl, "", 1, IsKnown: true)));

        public Task<string> FetchAsync(ToolRelease release, string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
        {
            world.Fetched = release;
            world.DownloadFolder = folder;
            Directory.CreateDirectory(folder);
            if (world.DownloadFailure is { } failure) throw failure;
            var zip = Path.Combine(folder, release.FileName);
            var made = world.Archive(release.FileName, ("Core/dsound.dll", world.DownloadedRonbank), ("Core/ronbank.ini", "log=1"), ("fomod/info.xml", "x"));
            File.Move(made, zip);
            world.Archives.Sources[zip] = world.Archives.Sources[made];
            return Task.FromResult(zip);
        }
    }

    private sealed class FakeDownload(World world) : IUe4ssDownload
    {
        public Task<ToolRelease> FindAsync(CancellationToken ct, bool online = false) => Task.FromResult(world.Latest(new("UE4SS", "4.0.0", Ue4ssPaths.KnownFileName, Ue4ssPaths.KnownFileUrl, "", 1, IsKnown: true)));

        public Task<string> FetchAsync(ToolRelease release, string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
        {
            world.Fetched = release;
            world.DownloadFolder = folder;
            Directory.CreateDirectory(folder);
            if (world.DownloadFailure is { } failure) throw failure;
            var zip = Path.Combine(folder, release.FileName);
            var made = world.Archive(release.FileName, world.DownloadedUe4ss);
            File.Move(made, zip);
            world.Archives.Sources[zip] = world.Archives.Sources[made];
            return Task.FromResult(zip);
        }
    }

    public FakeEngine Engine => Engines.For(Game);
    public ManagerState State => Manager.State!;
    public ModRow Row(ModPackage mod) => State.Mods.Single(r => r.Mod.Id == mod.Id);

    public string Archive(string fileName, params (string Path, string Content)[] entries)
    {
        var path = Path.Combine(Root, "downloads", fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join("|", entries.Select(e => e.Path + "=" + e.Content)));
        Archives.Sources[path] = entries.ToDictionary(e => e.Path, e => e.Content);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, true);
    }
}
