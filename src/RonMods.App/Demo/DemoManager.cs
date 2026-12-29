using RonMods.Contracts;
using RonMods.Manager;

namespace RonMods.App.Demo;

/// <param name="QuickDelay">How long ticking a mod or changing the order takes.</param>
/// <param name="WorkDuration">How long importing, applying or restoring takes.</param>
/// <param name="FillerMods">Extra generated mods, for trying a long list.</param>
/// <param name="Groups">Number of groups at the start.</param>
/// <param name="Offline">Nexus cannot be reached.</param>
/// <param name="GameFilesChanged">Somebody overwrote files of the game.</param>
/// <param name="Ue4ss">Script mods and the UE4SS they find.</param>
/// <param name="Ronbank">Mods with new sounds and the ronbank they find.</param>
/// <param name="ReShade">Presets and the ReShade they find.</param>
/// <param name="Unwell">The health check finds problems, and the logs point at mods.</param>
/// <param name="GameUnreachable">The drive with the game is missing until the second look.</param>
public sealed record DemoOptions(TimeSpan StartDelay, TimeSpan QuickDelay, TimeSpan WorkDuration, bool GameFound = true, bool EmptyLibrary = false, int FillerMods = 0, int Groups = 3, bool Offline = false,
    bool GameFilesChanged = false, bool GameUnreachable = false, DemoUe4ss Ue4ss = DemoUe4ss.NoScripts, DemoTool Ronbank = DemoTool.NotNeeded, bool Unwell = false, DemoTool ReShade = DemoTool.NotNeeded)
{
    public static DemoOptions Default { get; } = new(TimeSpan.FromMilliseconds(600), TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(3), GameFilesChanged: true, Ue4ss: DemoUe4ss.Missing, Ronbank: DemoTool.Missing, Unwell: true, ReShade: DemoTool.Missing);

    /// <summary>No waiting at all, for tests and screenshots.</summary>
    public static DemoOptions Instant { get; } = new(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);
}

/// <summary>
/// Stand-in for the real manager when the app runs with --demo. Nothing touches the disk: the "game folder" is a
/// dictionary, and applying copies the plan into it. It does behave like the real thing where the window can tell the
/// difference: changes stay pending until applied, moving a pak mod changes its numbered folder, two mods with the
/// same Weapons.bank clash, and every call takes a moment.
/// </summary>
public sealed partial class DemoManager : IModManager
{
    private static readonly HashSet<string> GameOriginals = new(StringComparer.OrdinalIgnoreCase)
    {
        "Weapons.bank", "Music.bank", "VOID_Logo.mp4", "Intro_Sequence.mp4", "Loading_Briefing.mp4",
    };

    private sealed record Placed(Guid ModId, string ModName, InstallTarget Target, FileKind Kind, long Size);

    private sealed record Step(Guid ModId, DeployStep Deploy);

    private readonly DemoOptions _options;
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly Dictionary<Guid, ModPackage> _mods = [];
    private readonly Dictionary<Guid, DemoData.Entry> _traits = [];
    private readonly List<Profile> _profiles = [];
    private readonly Dictionary<string, Placed> _inGame = [];
    private readonly List<string> _notices = [];
    private Guid _activeProfile;
    private GameInstall? _game;
    private AppSettings _settings = new();
    private int _imports;

    public DemoManager(DemoOptions? options = null)
    {
        _options = options ?? DemoOptions.Default;
        var entries = _options.EmptyLibrary ? [] : DemoData.Build().Concat(_options.Ue4ss == DemoUe4ss.NoScripts ? [] : DemoData.Scripts()).Concat(_options.Ronbank == DemoTool.NotNeeded ? [] : DemoData.Sounds(_options.Ronbank != DemoTool.Ready)).Concat(_options.ReShade == DemoTool.NotNeeded ? [] : DemoData.Pictures(_options.ReShade != DemoTool.Ready)).Concat(DemoData.Filler(_options.FillerMods)).ToList();
        foreach (var entry in entries)
        {
            _mods[entry.Mod.Id] = entry.Mod;
            _traits[entry.Mod.Id] = entry;
        }

        var order = entries.Select(e => e.Mod.Id).ToList();
        var daily = new Profile(Guid.Parse("70726f66-0000-4000-8000-000000000001"), Tr("日常联机"), order, entries.Where(e => e.Enabled).Select(e => e.Mod.Id).ToHashSet());
        var solo = new Profile(Guid.Parse("70726f66-0000-4000-8000-000000000002"), Tr("单人硬核"), order, entries.Where(e => e.Mod.Name.Contains("AI") || e.Mod.Name.Contains("HUD")).Select(e => e.Mod.Id).ToHashSet());
        var maps = new Profile(Guid.Parse("70726f66-0000-4000-8000-000000000003"), Tr("只开地图"), order, entries.Where(e => e.Mod.FolderName is "Forest_House" or "Hotel_Rooftop").Select(e => e.Mod.Id).ToHashSet());
        _profiles.AddRange([daily, solo, maps]);
        _activeProfile = daily.Id;

        _groups.AddRange(DemoData.Groups(entries, _options.EmptyLibrary ? 0 : _options.Groups));

        InitializeUe4ss();
        InitializeRonbank();
        InitializeReShade();

        // What is "in the game" at the start: the plan of the mods marked as deployed, in the same order.
        var deployedBefore = daily with { Enabled = entries.Where(e => e.Deployed).Select(e => e.Mod.Id).ToHashSet() };
        foreach (var placed in Plan(deployedBefore)) _inGame[placed.Target.Key] = placed;
        _chosenPreset = PresetToUse(deployedBefore);

        _gameFilesChanged = _options.GameFilesChanged;
        if (_options.GameUnreachable) _unreachable = DemoData.GameRoot;
        else if (_options.GameFound) _game = CreateGame(DemoData.GameRoot);
        if (!_options.EmptyLibrary) _notices.Add(Tr("上次应用到一半时程序被关掉了。没写完的改动已经撤回，游戏目录和那次应用之前一样。"));
    }

    public ManagerState? State { get; private set; }
    public event EventHandler<ManagerState>? StateChanged;

    private Profile Active => _profiles.First(p => p.Id == _activeProfile);

    public Task<ManagerState> StartAsync(CancellationToken ct) => RunAsync(_options.StartDelay, ct, () => { });

    public Task<ManagerState> RefreshAsync(CancellationToken ct) => RunAsync(_options.QuickDelay * 3, ct, () =>
    {
        if (_unreachable is null) return;
        _game = CreateGame(_unreachable);
        _unreachable = null;
    });

    public Task SetEnabledAsync(IReadOnlyCollection<Guid> modIds, bool enabled) => RunAsync(_options.QuickDelay, default, () =>
    {
        var set = Active.Enabled.ToHashSet();
        foreach (var id in modIds.Where(_mods.ContainsKey))
            if (enabled) set.Add(id); else set.Remove(id);
        Replace(Active with { Enabled = set });
    });

    public Task TrustAsync(IReadOnlyCollection<Guid> modIds) => RunAsync(_options.QuickDelay, default, () =>
    {
        foreach (var id in modIds)
            if (_mods.TryGetValue(id, out var mod)) _mods[id] = mod with { Source = mod.Source with { Untrusted = false } };
    });

    public Task SettleAsync(IReadOnlyCollection<Guid> modIds, bool placeDlls) => RunAsync(_options.QuickDelay, default, () =>
    {
        foreach (var id in modIds)
        {
            if (!_mods.TryGetValue(id, out var mod)) continue;
            var answered = mod.WithDlls(placeDlls);
            _mods[id] = answered with { IsSettled = !answered.WaitsForPlace };
            if (answered.WaitsForPlace) Replace(Active with { Enabled = Active.Enabled.Where(e => e != id).ToHashSet() });
        }
    });

    public Task SetOrderAsync(IReadOnlyList<Guid> order) => RunAsync(_options.QuickDelay, default, () =>
    {
        if (order.Count != _mods.Count || order.Distinct().Count() != order.Count || !order.All(_mods.ContainsKey))
            throw new ManagerException(Tr("新的顺序和 mod 库对不上，顺序没有改动。请刷新后再试。"));
        Replace(Active with { Order = order.ToList() });
    });

    private (Guid Profile, IReadOnlyList<Guid> Before, IReadOnlyList<Guid> After)? _sorted;

    public OrderProposal PlanOrder(IReadOnlyList<OrderChoice> choices) => OrderAdvisor.Propose(State!, choices);

    public Task SortAsync(OrderProposal seen, IReadOnlyList<OrderChoice> choices) => RunAsync(_options.QuickDelay, default, () =>
    {
        _sorted = (Active.Id, seen.Before, seen.Order);
        Replace(Active with { Order = seen.Order });
    });

    public Task UndoSortAsync() => RunAsync(_options.QuickDelay, default, () =>
    {
        if (_sorted is { } last) Replace(Active with { Order = last.Before });
        _sorted = null;
    });

    public Task RenameModAsync(Guid modId, string name) => RunAsync(_options.QuickDelay, default, () =>
    {
        if (_mods.TryGetValue(modId, out var mod)) _mods[modId] = mod with { Name = name };
    });

    public Task SetNotesAsync(Guid modId, string? notes) => RunAsync(_options.QuickDelay, default, () =>
    {
        if (_mods.TryGetValue(modId, out var mod)) _mods[modId] = mod with { Notes = notes };
    });

    public Task ChooseConfigAsync(Guid modId, string choiceId, IReadOnlyCollection<string> optionIds) => RunAsync(_options.QuickDelay, default, () =>
    {
        if (!_mods.TryGetValue(modId, out var mod)) return;
        _mods[modId] = mod.With(ModChoices.Picks(mod, choiceId, optionIds.ToHashSet()));
    });

    public Task<IReadOnlyList<ChangedFile>> ListChangedFilesAsync(Guid modId, CancellationToken ct) => Task.FromResult<IReadOnlyList<ChangedFile>>(!_mods.TryGetValue(modId, out var mod) ? []
        : [.. _stored.Where(s => mod.Ue4ss?.Folders.Contains(s.Folder, StringComparer.OrdinalIgnoreCase) == true).SelectMany(s => s.Files.Select(f => new ChangedFile(s.Folder, f, true, false)))]);

    public Task RemoveModAsync(Guid modId, CancellationToken ct) => RunAsync(_options.WorkDuration / 6, ct, () =>
    {
        if (!_mods.Remove(modId, out var removed)) return;
        _stored.RemoveAll(s => removed.Ue4ss?.Folders.Contains(s.Folder, StringComparer.OrdinalIgnoreCase) == true);
        _traits.Remove(modId);
        _updates.Remove(modId);
        LeaveGroups([modId]);
        foreach (var key in _inGame.Where(p => p.Value.ModId == modId).Select(p => p.Key).ToList()) _inGame.Remove(key);
        for (var i = 0; i < _profiles.Count; i++)
            _profiles[i] = _profiles[i] with { Order = _profiles[i].Order.Where(id => id != modId).ToList(), Enabled = _profiles[i].Enabled.Where(id => id != modId).ToHashSet() };
    });

    public Task ApplyAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => WorkAsync(Tr("正在写入游戏目录"), progress, ct, ApplyPlan);

    public Task RestoreAllAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => WorkAsync(Tr("正在把原文件放回去"), progress, ct, () =>
    {
        _inGame.Clear();
        UseVanilla();
    });

    public Task LaunchAsync(CancellationToken ct) => Task.Delay(_options.WorkDuration / 4, ct);

    public async Task ApplyAndLaunchAsync(IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (BuildSteps().Count > 0) await ApplyAsync(progress, ct);
        progress?.Report(new OperationProgress(Tr("正在通过 Steam 启动游戏"), 0, 0));
        await Task.Delay(_options.WorkDuration / 4, ct);
    }

    public Task SwitchProfileAsync(Guid profileId) => RunAsync(_options.QuickDelay, default, () =>
    {
        if (_profiles.All(p => p.Id != profileId)) throw new ManagerException(Tr("这个方案已经不存在了。"));
        _activeProfile = profileId;
    });

    public async Task<Profile> CreateProfileAsync(string name, bool copyCurrent)
    {
        Profile? created = null;
        await RunAsync(_options.QuickDelay, default, () =>
        {
            created = new Profile(Guid.NewGuid(), name, Active.Order, copyCurrent ? Active.Enabled : new HashSet<Guid>());
            _profiles.Add(created);
        });
        return created!;
    }

    public Task RenameProfileAsync(Guid profileId, string name) => RunAsync(_options.QuickDelay, default, () =>
    {
        var index = _profiles.FindIndex(p => p.Id == profileId);
        if (index >= 0) _profiles[index] = _profiles[index] with { Name = name };
    });

    public Task DeleteProfileAsync(Guid profileId) => RunAsync(_options.QuickDelay, default, () =>
    {
        if (_profiles.Count <= 1) throw new ManagerException(Tr("至少要留一个方案，这个方案没有删除。"));
        _profiles.RemoveAll(p => p.Id == profileId);
        if (_activeProfile == profileId) _activeProfile = _profiles[0].Id;
    });

    public Task SetGameFolderAsync(string folder) => RunAsync(_options.QuickDelay, default, () =>
    {
        if (!folder.Contains("Ready Or Not", StringComparison.OrdinalIgnoreCase))
            throw new ManagerException(Tr("这个文件夹里没有找到 Ready or Not。请选名为 Ready Or Not 的文件夹，它里面有一个 ReadyOrNot 文件夹。"));
        _game = CreateGame(folder);
        _unreachable = null;
    });

    public Task UpdateSettingsAsync(Func<AppSettings, AppSettings> change) => RunAsync(_options.QuickDelay, default, () => _settings = change(_settings));

    // ---- import ---------------------------------------------------------------------------------------------

    private sealed class Session(IReadOnlyList<string> paths, PackageAnalysis analysis, ModPackage? existing) : IImportSession
    {
        public IReadOnlyList<string> SourcePaths { get; } = paths;
        public PackageAnalysis Analysis { get; } = analysis;
        public ModPackage? ExistingMod { get; } = existing;
        public ModPackage? CurrentLoader { get; init; }
        public bool CanUseBundledLoader { get; init; }
        public RonbankCheck? Ronbank { get; init; }
        public ModPackage? CurrentBankLoader { get; init; }
        public ReShadeCheck? ReShade { get; init; }
        public ModPackage? CurrentReShade { get; init; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public async Task<IImportSession> BeginImportAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        await Task.Delay(_options.WorkDuration / 6, ct);
        var fileName = Path.GetFileName(paths[0].TrimEnd('/', '\\'));
        if (fileName.Contains("损坏") || fileName.Contains("broken", StringComparison.OrdinalIgnoreCase)) // zh only
            throw new ManagerException(Trf($"{fileName} 打不开，文件可能没有下载完整。mod 库和游戏目录都没有改动，重新下载后再导入。"));

        if (BeginRonbank(paths, fileName) is { } ronbank) return ronbank;
        if (BeginReShade(paths, fileName) is { } reShade) return reShade;
        var name = Path.GetFileNameWithoutExtension(fileName);
        var dash = name.IndexOf('-');
        if (dash > 0 && name[(dash + 1)..].All(c => char.IsDigit(c) || c == '-')) name = name[..dash];
        if (AnalyzeScripts(fileName, name) is { } scripts)
        {
            return new Session(paths, scripts, scripts.IsLoaderOnly ? null : _mods.Values.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                CurrentLoader = _loader,
                CanUseBundledLoader = !scripts.IsLoaderOnly && _loader is null && _handMade == Ue4ssState.None,
            };
        }
        var pak = $"pakchunk99-Mods_{new string(name.Where(char.IsLetterOrDigit).ToArray())}_P.pak";
        var size = (40 + 37 * (++_imports % 9)) * 1024L * 1024L;
        var files = new[] { new PlannedFile(pak, size, FileKind.Pak, DemoData.Target(TargetRoot.Game, $"{GameFolders.ManagedPaks}/{pak}")) };
        var analysis = new PackageAnalysis(name, null, new ModSource(fileName, null, null, null, null), files, [], [], []);
        return new Session(paths, analysis, _mods.Values.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)));
    }

    public Task<ModPackage> CommitImportAsync(IImportSession session, ImportChoices choices, bool replaceExisting, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        CommitImportAsync(session, choices, replaceExisting ? session.ExistingMod?.Id : null, progress, ct);

    public async Task<ModPackage> CommitImportAsync(IImportSession session, ImportChoices choices, Guid? replaceModId, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        ModPackage? result = null;
        await WorkAsync(Tr("正在把文件放进 mod 库"), progress, ct, () =>
        {
            if (session.Analysis.IsBankLoaderOnly)
            {
                result = KeepBankLoader(session, choices);
                return;
            }
            if (session.Analysis.IsReShadeOnly)
            {
                result = KeepReShade(session, choices);
                return;
            }
            if (KeepLoader(session, choices) && session.Analysis.IsLoaderOnly)
            {
                result = _loader;
                return;
            }
            var files = session.Analysis.Files.Where(f => f.Kind != FileKind.Ue4ssCore).Select(f => new ModFile(f.SourcePath, f.Kind, f.Target, f.Size, true)).ToList();
            if (replaceModId is { } replaced && _mods.TryGetValue(replaced, out var existing))
            {
                result = _mods[existing.Id] = existing with { Files = files, Source = session.Analysis.Source with { NexusModId = existing.Source.NexusModId }, ImportedAt = DateTimeOffset.Now };
                _updates.Remove(existing.Id);
                return;
            }
            var folder = new string(choices.Name.Where(c => c < 128 && char.IsLetterOrDigit(c)).ToArray());
            result = new ModPackage(Guid.NewGuid(), choices.Name, folder.Length > 0 ? folder : $"Mod{_imports}", session.Analysis.SuggestedVersion, session.Analysis.Source, DateTimeOffset.Now, files, null);
            _mods[result.Id] = result;
            _traits[result.Id] = new DemoData.Entry(result, false, false, []);
            for (var i = 0; i < _profiles.Count; i++)
            {
                var enable = _settings.EnableAfterImport && _profiles[i].Id == _activeProfile;
                _profiles[i] = _profiles[i] with
                {
                    Order = [.. _profiles[i].Order, result.Id],
                    Enabled = enable ? _profiles[i].Enabled.Append(result.Id).ToHashSet() : _profiles[i].Enabled,
                };
            }
        });
        return result!;
    }

    // ---- the simulated game folder --------------------------------------------------------------------------

    private static GameInstall CreateGame(string root) => new(root, @"C:\Users\Player\AppData\Local\ReadyOrNot", "17438516", new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero));

    private void Replace(Profile profile) => _profiles[_profiles.FindIndex(p => p.Id == profile.Id)] = profile;

    /// <summary>Everything the profile wants in the game. When two mods want the same file the later one gets it.</summary>
    private List<Placed> Plan(Profile profile)
    {
        var byTarget = new Dictionary<string, Placed>();
        for (var i = 0; i < profile.Order.Count; i++)
        {
            if (!profile.Enabled.Contains(profile.Order[i]) || !_mods.TryGetValue(profile.Order[i], out var mod) || BlockOf(mod) is not null) continue;
            foreach (var file in mod.InstallFiles)
            {
                var target = file.Kind == FileKind.Pak
                    ? DemoData.Target(TargetRoot.Game, $"{GameFolders.ManagedPaks}/{i + 1:0000}-{mod.FolderName}/{Path.GetFileName(file.LibraryPath)}")
                    : file.Target!;
                byTarget[target.Key] = new Placed(mod.Id, mod.Name, target, file.Kind, file.Size);
            }
        }
        foreach (var file in LoaderFiles(profile).Concat(BankLoaderFiles(profile)).Concat(ReShadeFiles(profile))) byTarget[file.Target.Key] = file;
        return [.. byTarget.Values];
    }

    private List<Step> BuildSteps()
    {
        var wanted = Plan(Active).ToDictionary(p => p.Target.Key);
        var steps = new List<Step>();
        foreach (var (key, there) in _inGame)
        {
            if (wanted.ContainsKey(key)) continue;
            var original = there.Kind.MayReplaceGameFile() && GameOriginals.Contains(Path.GetFileName(there.Target.RelativePath));
            steps.Add(new Step(there.ModId, new DeployStep(original ? DeployAction.RestoreOriginal : DeployAction.Remove, there.Target, Name(there), there.Size, false) { ModId = there.ModId }));
        }
        foreach (var (key, want) in wanted)
        {
            if (_inGame.TryGetValue(key, out var there))
            {
                if (there.ModId != want.ModId) steps.Add(new Step(want.ModId, new DeployStep(DeployAction.Update, want.Target, Name(want), want.Size, false) { ModId = want.ModId }));
                continue;
            }
            var original = want.Kind.MayReplaceGameFile() && GameOriginals.Contains(Path.GetFileName(want.Target.RelativePath));
            steps.Add(new Step(want.ModId, new DeployStep(original ? DeployAction.Replace : DeployAction.Add, want.Target, Name(want), want.Size, original) { ModId = want.ModId }));
        }
        return steps;

        string Name(Placed placed) => _mods.TryGetValue(placed.ModId, out var mod) ? mod.Name : placed.ModName;
    }

    private void ApplyPlan()
    {
        _inGame.Clear();
        foreach (var placed in Plan(Active)) _inGame[placed.Target.Key] = placed;
        _chosenPreset = PresetToUse(Active) ?? _chosenPreset;
        if (_game is not null) _settings = _settings with { LastDeployedBuildId = _game.BuildId };
    }

    private List<ModConflict> BuildConflicts(Profile profile)
    {
        var conflicts = new List<ModConflict>();
        var enabled = profile.Order.Where(id => profile.Enabled.Contains(id) && _mods.ContainsKey(id)).ToList();

        // Two mods that both bring a file with a fixed place, e.g. Weapons.bank.
        var sameTarget = enabled
            .SelectMany(id => _mods[id].InstallFiles.Where(f => f.Kind != FileKind.Pak).Select(f => (Id: id, f.Target)))
            .GroupBy(x => x.Target!.Key)
            .Where(g => g.Select(x => x.Id).Distinct().Count() > 1);
        foreach (var group in sameTarget)
            conflicts.Add(new ModConflict(ConflictKind.SameTarget, group.Select(x => Participant(x.Id)).ToList(), [group.First().Target!.RelativePath], false));

        // Paks with the same assets inside.
        var sameAssets = enabled.Where(id => _traits[id].Assets.Count > 0).GroupBy(id => _traits[id].Assets[0]);
        foreach (var group in sameAssets)
        {
            var ids = group.ToList();
            var assets = _traits[ids[0]].Assets;
            var byFileName = ids.Count > 1 && ids.All(id => _traits[id].FileNameRank > 0);
            if (byFileName) ids = [.. ids.OrderBy(id => _traits[id].FileNameRank)];
            var participants = ids.Select(Participant).ToList();
            if (!_foreignAside && ReferenceEquals(assets, DemoData.LaserAssets))
                participants.Insert(0, new ConflictParticipant(null, Path.GetFileName(DemoData.ForeignPak), ForeignPakPath()));
            if (participants.Count > 1) conflicts.Add(new ModConflict(ConflictKind.SameAsset, participants, assets, byFileName));
        }
        return conflicts;

        ConflictParticipant Participant(Guid id) => new(id, _mods[id].Name, $@"D:\Mirrorgun\Library\mods\{_mods[id].FolderName}");
    }

    private string ForeignPakPath() => $@"{_game?.RootPath ?? DemoData.GameRoot}\{DemoData.ForeignPak.Replace('/', '\\')}";

    private ManagerState BuildState()
    {
        var profile = Active;
        var steps = BuildSteps();
        var touched = steps.Select(s => s.ModId).ToHashSet();
        var conflicts = _game is null ? [] : BuildConflicts(profile);

        var overriddenBy = new Dictionary<Guid, List<string>>();
        var overrides = new Dictionary<Guid, List<string>>();
        foreach (var conflict in conflicts)
        {
            var winner = conflict.Participants[^1];
            foreach (var loser in conflict.Participants.Take(conflict.Participants.Count - 1))
            {
                if (loser.ModId is not { } loserId || winner.ModId is not { } winnerId) continue;
                Names(overriddenBy, loserId).Add(winner.DisplayName);
                Names(overrides, winnerId).Add(loser.DisplayName);
            }
        }

        var rows = profile.Order.Where(_mods.ContainsKey).Select((id, index) => new ModRow(
            _mods[id], profile.Enabled.Contains(id), index, !touched.Contains(id) && Block(id) is null,
            overriddenBy.GetValueOrDefault(id) ?? [], overrides.GetValueOrDefault(id) ?? []) { Blocked = Block(id), MissingShaders = MissingShadersOf(_mods[id], profile), FetchableShaders = FetchableOf(MissingShadersOf(_mods[id], profile)) }).ToList();

        ModBlock? Block(Guid id) => _game is not null && profile.Enabled.Contains(id) ? BlockOf(_mods[id]) : null;

        var findings = new List<EnvironmentFinding>();
        var foreign = new List<string>();
        if (_game is not null && !_options.EmptyLibrary)
        {
            if (!_foreignAside) foreign.Add(DemoData.ForeignPak);
            if (!_foreignAside) findings.Add(new EnvironmentFinding(EnvironmentFindingKind.ForeignPak, IssueSeverity.Warning,
                Trf($"游戏目录里有 1 个不是本工具放进去的 pak：{Path.GetFileName(DemoData.ForeignPak)}。它会一直生效，在这里停用不了，还可能和列表里的 mod 冲突。"), [ForeignPakPath()]));
            findings.Add(new EnvironmentFinding(EnvironmentFindingKind.ModIoFolder, IssueSeverity.Info,
                Tr("发现了游戏内置 mod.io 的文件夹。那里的 mod 由游戏自己管理，本工具不会改动。"), [$@"{_game.RootPath}\ReadyOrNot\Content\Paks\mod.io"]));
        }

        if (_game is not null && _gameFilesChanged)
        {
            findings.Add(new EnvironmentFinding(EnvironmentFindingKind.GameFilesModified, IssueSeverity.Warning,
                Trf($"游戏自带的 {DemoData.ChangedGameFiles.Length} 个文件被改过，游戏版本却没有变，可能是手动覆盖的。游戏出问题时，可以还原成原版。"),
                DemoData.ChangedGameFiles.Select(f => $@"{_game.RootPath}\{f.Replace('/', '\\')}").ToList()));
        }

        var notices = _notices.ToList();
        _notices.Clear();
        return new ManagerState(_game, _settings with { GameRoot = _game?.RootPath, ActiveProfileId = _activeProfile }, @"D:\Mirrorgun\Library",
            _profiles.ToList(), profile, rows, new ConflictReport(conflicts, []) { Contents = _mods.Values.ToDictionary(m => m.Id, m => _traits.TryGetValue(m.Id, out var t) && t.Assets.Count > 0 ? t.Assets.Count + (int)(m.TotalSize / (8 << 20)) : m.InstallFiles.Count()) }, new EnvironmentReport(findings, foreign),
            new DeploymentPreview(_game is null ? [] : steps.Select(s => s.Deploy).ToList(), []) { NextPreset = _game is not null && PresetToUse(profile) is { } preset && preset != _chosenPreset ? preset : null }, notices)
        {
            Groups = _groups.Select(g => GroupRowOf(g, profile)).ToList(),
            CanUndoSort = _sorted is { } last && last.Profile == profile.Id && last.After.SequenceEqual(profile.Order),
            Updates = new Dictionary<Guid, UpdateInfo>(_updates),
            SetAside = _setAside.ToList(),
            Ue4ss = Ue4ssStatusOf(profile),
            Ronbank = RonbankStatusOf(profile),
            ReShade = ReShadeStatusOf(profile),
            StoredPlayerFiles = _stored.ToList(),
            UnreachableGameFolder = _unreachable,
        };

        static List<string> Names(Dictionary<Guid, List<string>> map, Guid id) => map.TryGetValue(id, out var list) ? list : map[id] = [];
    }

    // ---- plumbing -------------------------------------------------------------------------------------------

    /// <summary>One call at a time, a pause to feel like work, then a new state for everybody.</summary>
    private async Task<ManagerState> RunAsync(TimeSpan delay, CancellationToken ct, Action change)
    {
        await _serial.WaitAsync(ct);
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
            change();
            return Publish();
        }
        finally
        {
            _serial.Release();
        }
    }

    /// <summary>A long operation: reports progress in steps and can be cancelled until the last step, after which the change happens at once.</summary>
    private async Task WorkAsync(string message, IProgress<OperationProgress>? progress, CancellationToken ct, Action change)
    {
        await _serial.WaitAsync(ct);
        try
        {
            const int ticks = 40;
            for (var i = 0; i < ticks; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new OperationProgress(message, i, ticks));
                if (_options.WorkDuration > TimeSpan.Zero) await Task.Delay(_options.WorkDuration / ticks, ct);
            }
            change();
            Publish();
        }
        finally
        {
            _serial.Release();
        }
    }

    private ManagerState Publish()
    {
        var state = State = BuildState();
        StateChanged?.Invoke(this, state);
        return state;
    }
}
