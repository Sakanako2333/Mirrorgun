using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    private static readonly DeploymentPreview EmptyPreview = new([], []);
    private static readonly EnvironmentReport EmptyEnvironment = new([], []);
    private static readonly ConflictReport EmptyConflicts = new([], []);
    private const string ManagedPakPrefix = GameFolders.ManagedPaks + "/";

    private readonly Dictionary<string, (long Size, DateTime Stamp, PakInfo Info)> _pakCache = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\d+-(.+)$")]
    private static partial Regex OrderedFolder();

    /// <summary>For "~mods/0003-Foo/sub/x.pak" returns "Foo"; null for anything else.</summary>
    private static string? ManagedPakFolder(InstallTarget target)
    {
        if (target.Root != TargetRoot.Game || !target.RelativePath.StartsWith(ManagedPakPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        var below = target.RelativePath[ManagedPakPrefix.Length..];
        var slash = below.IndexOf('/');
        if (slash <= 0) return null;
        var match = OrderedFolder().Match(below[..slash]);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>The mods as the active profile sees them: with its answers to <see cref="ModPackage.Choices"/>. To be written back only by id.</summary>
    private ModPackage[] Library() => Library(store.ActiveProfile);

    private ModPackage[] Library(Profile profile) => [.. store.Mods.Select(m => m.With(profile.Choices.GetValueOrDefault(m.Id)))];

    private static Profile Normalize(Profile profile, IReadOnlyList<ModPackage> mods)
    {
        var known = mods.Select(m => m.Id).ToHashSet();
        var order = profile.Order.Where(known.Contains).Distinct().ToList();
        var listed = order.ToHashSet();
        order.AddRange(mods.Select(m => m.Id).Where(id => !listed.Contains(id)));
        var enabled = profile.Enabled.Where(known.Contains).ToHashSet();
        return order.SequenceEqual(profile.Order) && enabled.SetEquals(profile.Enabled) ? profile : profile with { Order = order, Enabled = enabled };
    }

    private static T? Guard<T>(List<string> notices, string what, Func<T?> read) where T : class
    {
        try
        {
            return read();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            notices.Add(Trf($"{what}时出了问题，下面显示的内容可能不完整，游戏目录没有被改动：{ex.Message}"));
            return null;
        }
    }

    private PakInfo ReadPak(string path, HashSet<string> used, CancellationToken ct)
    {
        used.Add(path);
        try
        {
            var file = new FileInfo(path);
            if (file.Exists) _contents.Saw(path, file.Length, file.LastWriteTimeUtc);
            else _contents.Lost(path);
            if (!file.Exists) return new PakInfo(path, PakReadStatus.Damaged, 0, string.Empty, [], Tr("找不到这个文件"));
            if (_pakCache.TryGetValue(path, out var hit) && hit.Size == file.Length && hit.Stamp == file.LastWriteTimeUtc) return hit.Info;
            var info = pakReader.Read(path, ct);
            _pakCache[path] = (file.Length, file.LastWriteTimeUtc, info);
            return info;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _contents.Lost(path);
            // Ends up in ConflictReport.Unreadable, which is how the user learns about it.
            return new PakInfo(path, PakReadStatus.Damaged, 0, string.Empty, [], ex.Message);
        }
    }

    /// <summary>Never throws except for cancellation: a stage that fails becomes a notice and an empty part.</summary>
    private ManagerState BuildState(IReadOnlyList<string> operationNotices, CancellationToken ct)
    {
        var notices = new List<string>(operationNotices);
        var settings = store.Settings;
        var libraryRoot = store.LibraryRoot;
        var mods = Library();
        var byId = mods.ToDictionary(m => m.Id);
        var active = Normalize(store.ActiveProfile, mods);
        var profiles = store.Profiles.Select(p => p.Id == active.Id ? active : Normalize(p, mods)).ToArray();
        var enabled = active.Order.Where(active.Enabled.Contains).Select(id => byId[id]).ToArray();
        var game = _game;
        var engine = _engine;

        if (_unreachableGame is not null) notices.Add(UnreachableMessage(_unreachableGame));
        if (game is not null && engine is not null && _needsRecovery) notices.Add(RecoveryMessage);
        var usable = game is not null && engine is not null && !_needsRecovery;

        // Without their source files all mods would look broken, so nothing is compared at all.
        var libraryProblem = store.LibraryProblem;
        var libraryMissing = libraryProblem is not null;
        if (libraryProblem is not null) notices.Add(libraryProblem);

        IReadOnlyList<SetAsideEntry> setAside = [], superseded = [];
        IReadOnlySet<InstallTarget>? managed = null;
        IReadOnlyDictionary<InstallTarget, Guid>? owners = null;
        DeploymentPreview? preview = null;
        EnvironmentReport? environment = null;
        // As the inspector found it; null when it could not look.
        EnvironmentReport? found = null;
        if (usable)
        {
            managed = Guard(notices, Tr("读取已安装的 Mod 文件记录"), () => engine!.ManagedTargets);
            if (managed is not null) owners = Guard(notices, Tr("读取已安装的 Mod 文件记录"), () => engine!.ManagedOwners);
            if (managed is not null) environment = Guard(notices, Tr("检查游戏目录"), () => inspector.Inspect(game!, settings, managed));
            found = environment;
            if (managed is not null && ModifiedGameFiles(game!, managed, notices) is { Count: > 0 } modified)
            {
                environment ??= EmptyEnvironment;
                environment = environment with { Findings = environment.Findings.Append(ModifiedFinding(game!, modified)).OrderByDescending(f => f.Severity).ToArray() };
            }
            setAside = Guard(notices, Tr("读取移出游戏的文件"), () => engine!.SetAside) ?? [];
            superseded = Guard(notices, Tr("读取被换下来的旧文件"), () => engine!.Superseded) ?? [];
        }
        // The window locks itself by these findings, also while nothing else is looked at.
        else if (game is not null && engine is not null) environment = _recoveryWaitsForVortex;

        Wanted? wanted;
        try
        {
            wanted = Want(enabled, found, managed, usable ? engine : null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or DeploymentException)
        {
            // No plan at all, e.g. more mods than there are numbers, with a message for the user. The list must stay
            // usable so that mods can be switched off or removed.
            notices.Add(ex.Message);
            wanted = null;
        }
        var plan = wanted?.Plan;
        var needUe4ss = enabled.Count(m => m.Ue4ss is not null);
        var needRonbank = enabled.Count(m => m.NeedsRonbank);
        var needReShade = enabled.Count(m => m.NeedsReShade);
        // Where to put script files, and whether to put ronbank and ReShade there, follows from the game folder. Not knowing it, nothing
        // true can be said about the steps.
        if (engine is not null) engine.Settings = SettingsNow(wanted);
        if (wanted is not null && owners is not null && !libraryMissing && (found is not null || (needUe4ss == 0 && needRonbank == 0 && needReShade == 0)))
            preview = Guard(notices, Tr("比较游戏目录和当前配置"), () => WithNextPreset(engine!.Preview(wanted.Files), engine, wanted));
        if (wanted is not null && !libraryMissing) AddUnneededNotices(notices, enabled, wanted);
        if (wanted is not null) notices.AddRange(wanted.UnreadHere);
        if (wanted is not null && preview is not null) wanted = WithSkipped(wanted, preview, owners!);
        if (wanted is not null && found is not null) AddLoaderNotices(notices, wanted, found.Ue4ss, preview);
        var ronbank = RonbankNow(found?.Ronbank ?? RonbankFound.None, needRonbank, !libraryMissing);
        AddRonbankNotices(notices, ronbank, wanted, preview);
        var reShade = ReShadeNow(found?.ReShade ?? ReShadeFound.None, needReShade, wanted, !libraryMissing);
        AddReShadeNotices(notices, reShade, wanted, preview);
        var stored = engine is null ? [] : Guard(notices, Tr("读取保管的文件"), () => WithoutLogs(engine.StoredPlayerFiles)) ?? [];

        _conflictsAgain = null;
        _contents.StartAsking();
        var conflicts = EmptyConflicts;
        if (plan is not null && !libraryMissing)
        {
            conflicts = FindConflicts(plan, wanted!, byId, game, environment, notices, ct);
            _conflictsAgain = () => FindConflicts(plan, wanted!, byId, game, environment, [], CancellationToken.None);
        }

        if (game is not null && settings.LastDeployedBuildId is { } lastBuild && game.BuildId is { } build && lastBuild != build
            && environment?.Findings.Any(f => f.Kind == EnvironmentFindingKind.GameUpdated) != true)
            notices.Add(Tr("游戏在上次应用 Mod 之后更新过，部分 Mod 可能已经失效或让游戏出错。可以先看看这些 Mod 有没有新版本，确认后点“应用”。"));

        var lost = mods.Where(LostRecord).ToArray();
        if (lost.Length > 0)
        {
            static string Names(IEnumerable<ModPackage> list) => string.Join(Tr("、"), list.Select(m => $"“{m.Name}”"));
            notices.Add(Trf($"这些 Mod 的文件记录在数据损坏后丢失了，现在不能安装，需要重新导入：{Names(lost)}。"));
            var folders = managed?.Select(ManagedPakFolder).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var installed = owners?.Values.ToHashSet();
            // A mod rebuilt from its folder alone has a new id, so only the folder name still connects it to its files.
            var stillInGame = lost.Where(m => installed?.Contains(m.Id) == true || folders?.Contains(m.FolderName) == true).ToArray();
            if (stillInGame.Length > 0)
                notices.Add(Trf($"{Names(stillInGame)}的文件现在还在游戏里，但记录已经丢失。下一次点“应用”会把这些文件移出游戏；想继续使用，请先重新导入。"));
        }

        var rows = BuildRows(mods, active, wanted, usable ? preview : null, owners, libraryMissing, conflicts);
        if (found is not null && wanted is not null && !libraryMissing) AddMissingShaders(rows, wanted, found.ForeignShaders, owners, preview);
        if (!libraryMissing) MarkIncomplete(rows, notices);
        if (!libraryMissing) MarkSettings(rows, wanted, found?.Ue4ss, preview);
        if (reShade.Game != ReShadeFound.OtherTool) reShade = reShade with { Fetchable = MarkFetchable(rows, reShade.Core) };
        var wantsHandPlaced = mods.Length == 0 || store.Settings.AsksForHandPlaced;
        var handPlacedScan = wantsHandPlaced && usable && managed is { } there ? new HandPlaced(game!, there) : null;
        SyncSessionBaseline(active, profiles, usable ? preview : null);
        var canDiscardPending = CanDiscardPendingNow(active, profiles, store.Mods, usable, usable ? preview : null);
        return new ManagerState(game, settings, libraryRoot, profiles, active, rows, conflicts,
            environment ?? EmptyEnvironment, preview ?? EmptyPreview, notices.Distinct().ToArray())
        {
            Groups = BuildGroups(byId, active),
            CanUndoSort = CanUndoSort(active),
            CanDiscardPending = canDiscardPending,
            Updates = CurrentUpdates(mods),
            SetAside = setAside,
            Superseded = superseded,
            Ue4ss = new Ue4ssStatus(found?.Ue4ss ?? Ue4ssState.None, store.Loader, needUe4ss) { LacksFiles = !libraryMissing && store.Loader is not null && !LoaderFilesThere() },
            Ronbank = ronbank,
            ReShade = reShade,
            StoredPlayerFiles = stored,
            UnreachableGameFolder = _unreachableGame,
            ComparisonFailed = usable && !libraryMissing && preview is null,
            RestoreWarning = libraryMissing ? RestoreWithoutLibrary : null,
            InterruptedRunWaits = _recoveryWaitsForVortex is not null,
            HandPlaced = handPlacedScan?.Mods.Count ?? 0,
            HandPlacedIncomplete = wantsHandPlaced && (handPlacedScan is null || handPlacedScan.Unread.Count > 0),
            LibraryMove = store.MoveOffer,
            OtherLibraryFound = libraryMissing && store.IsOtherLibrary,
        };
    }

    private ConflictReport FindConflicts(LoadOrderPlan plan, Wanted wanted, IReadOnlyDictionary<Guid, ModPackage> byId, GameInstall? game, EnvironmentReport? environment, List<string> notices, CancellationToken ct)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paks = new List<MountedPak>();
        // What a patch replaced is not in the game, so it cannot be in anybody's way.
        var replaced = plan.ReplacedPaks.Select(r => r.Old.Target).ToHashSet();
        foreach (var file in plan.All.Where(f => f.Kind is FileKind.Pak or FileKind.LogicModPak && f.Target.Root == TargetRoot.Game && !replaced.Contains(f.Target)))
        {
            ct.ThrowIfCancellationRequested();
            // The content comes from the library copy, the path is where the game will see it.
            paks.Add(new MountedPak(file.ModId, file.ModName, file.Target.RelativePath, ReadPak(file.SourcePath, used, ct)));
        }
        foreach (var foreign in environment?.ForeignPaks ?? [])
        {
            ct.ThrowIfCancellationRequested();
            var relative = foreign.Replace('\\', '/');
            var full = Path.Combine(game!.RootPath, relative.Replace('/', Path.DirectorySeparatorChar));
            paks.Add(new MountedPak(null, Path.GetFileName(relative), relative, ReadPak(full, used, ct)));
        }

        var conflicts = Guard(notices, Tr("检查 Mod 之间的冲突"), () =>
            conflictDetector.Detect([.. plan.All.Where(f => f.Kind != FileKind.ReShadeShader)], pakPriority.Sort(paks), _contents)) ?? EmptyConflicts;
        if (ShaderConflicts(plan, byId) is { Count: > 0 } shaders) conflicts = conflicts with { Conflicts = [.. conflicts.Conflicts, .. shaders] };
        if (plan.ReplacedPaks.Count > 0)
        {
            var comparing = conflicts.Comparing;
            List<ModConflict> patches = [];
            foreach (var patch in PatchedPaks.Describe(plan.ReplacedPaks)) patches.Add(WithSamePaks(patch, plan.ReplacedPaks, path => ReadPak(path, used, ct), ref comparing));
            conflicts = conflicts with { Conflicts = [.. conflicts.Conflicts, .. patches], Comparing = comparing };
        }
        if (_pakCache.Count > used.Count * 2 + 512)
        {
            foreach (var stale in _pakCache.Keys.Where(k => !used.Contains(k)).ToArray()) _pakCache.Remove(stale);
            _contents.Forget(used.Contains);
        }
        return conflicts with { Conflicts = Describe(conflicts.Conflicts, wanted.Clashes, wanted.Patches) };
    }

    private static List<ModRow> BuildRows(ModPackage[] mods, Profile active, Wanted? wanted, DeploymentPreview? preview,
        IReadOnlyDictionary<InstallTarget, Guid>? owners, bool libraryMissing, ConflictReport conflicts)
    {
        var byId = mods.ToDictionary(m => m.Id);

        // ---- what the pending steps mean for each mod ----
        var winning = new Dictionary<Guid, HashSet<InstallTarget>>();
        foreach (var file in wanted?.Plan.Files ?? [])
        {
            if (!winning.TryGetValue(file.ModId, out var set)) winning[file.ModId] = set = [];
            set.Add(file.Target);
        }
        // A step belongs to the mod it names, and also to the mod whose installed file it takes away.
        var touched = new HashSet<Guid>();
        foreach (var step in preview?.Steps ?? [])
        {
            if (step.ModId is { } mod) touched.Add(mod);
            if (owners!.TryGetValue(step.Target, out var owner)) touched.Add(owner);
        }
        // What applying cannot repair (a lost backup) is a warning; the mod itself is in the game.
        var drifted = preview?.Drifted.Where(d => d.FixedByApply || d.Kind == DriftKind.Changed).Select(d => d.Target).ToHashSet() ?? [];

        var installed = libraryMissing ? owners?.Values.ToHashSet() : null;

        bool IsApplied(ModPackage mod, bool enabled)
        {
            if (installed is not null) return installed.Contains(mod.Id) == (enabled && mod.InstallFiles.Any());
            if (preview is null) return !enabled || !mod.InstallFiles.Any();
            return !touched.Contains(mod.Id) && !(winning.TryGetValue(mod.Id, out var mine) && mine.Overlaps(drifted));
        }

        return NameConflicts([.. active.Order.Select((id, index) =>
        {
            var mod = byId[id];
            var enabled = active.Enabled.Contains(id);
            var block = wanted?.Blocks.GetValueOrDefault(id);
            return new ModRow(mod, enabled, index + 1, block is null && IsApplied(mod, enabled), [], [])
            {
                Blocked = block, Languages = wanted?.Plan.Languages.GetValueOrDefault(id),
            };
        })], conflicts);
    }

    /// <summary>The same rows, with the names of those that each has files in common with.</summary>
    private static List<ModRow> NameConflicts(IReadOnlyList<ModRow> rows, ConflictReport conflicts)
    {
        var byId = rows.ToDictionary(r => r.Mod.Id, r => r.Mod);
        var position = rows.Select((row, index) => (row.Mod.Id, index)).ToDictionary(x => x.Id, x => x.index);
        var sameAs = new Dictionary<Guid, List<ConflictParticipant>>();
        var overriddenBy = new Dictionary<Guid, List<ConflictParticipant>>();
        var overrides = new Dictionary<Guid, List<ConflictParticipant>>();
        var patchedBy = new Dictionary<Guid, List<ConflictParticipant>>();
        var patches = new Dictionary<Guid, List<ConflictParticipant>>();
        var coveredByPatched = new Dictionary<Guid, List<ConflictParticipant>>();
        foreach (var conflict in conflicts.Conflicts)
        {
            if (conflict.Participants.Count < 2) continue;
            var winner = conflict.Participants[^1];
            foreach (var (at, loser) in conflict.Participants.Take(conflict.Participants.Count - 1).Index())
            {
                if (loser.ModId is not null && loser.ModId == winner.ModId) continue;
                // The game gets the same, whoever of them wins.
                if (conflict.IsSameAsWinner(at))
                {
                    if (loser.ModId is { } one) Add(sameAs, one, winner);
                    if (winner.ModId is { } other) Add(sameAs, other, loser);
                    continue;
                }
                var isPatch = conflict.Kind == ConflictKind.Patch;
                if (loser.ModId is { } loserId) Add(isPatch ? patchedBy : overriddenBy, loserId, winner);
                if (conflict.Kind is ConflictKind.SameAsset or ConflictKind.SameTarget && !conflict.DecidedByFileName && loser.ModId is { } patch && winner.ModId is { } mod
                    && byId.TryGetValue(patch, out var patching) && byId.TryGetValue(mod, out var patched) && (conflict.PatchLost || ImportMatch.IsPatchOf(patching, patched))) Add(coveredByPatched, patch, winner);
                if (winner.ModId is { } winnerId) Add(isPatch ? patches : overrides, winnerId, loser);
            }
        }
        static void Add(Dictionary<Guid, List<ConflictParticipant>> map, Guid key, ConflictParticipant other)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = [];
            list.Add(other);
        }
        // Load order, foreign paks last; names once.
        IReadOnlyList<string> Names(Dictionary<Guid, List<ConflictParticipant>> map, Guid id) =>
            !map.TryGetValue(id, out var list) ? [] : list
                .Select(p => (Name: p.ModId is { } other && byId.TryGetValue(other, out var mod) ? mod.Name : p.DisplayName,
                              Rank: p.ModId is { } known && position.TryGetValue(known, out var index) ? index : int.MaxValue))
                .OrderBy(x => x.Rank).ThenBy(x => x.Name, StringComparer.CurrentCulture)
                .Select(x => x.Name).Distinct().ToArray();

        return [.. rows.Select(row =>
        {
            var id = row.Mod.Id;
            var (above, below) = (Names(overriddenBy, id), Names(overrides, id));
            return row with
            {
                OverriddenBy = above, Overrides = below, PatchedBy = Names(patchedBy, id), Patches = Names(patches, id), CoveredByPatched = Names(coveredByPatched, id),
                SameAs = [.. Names(sameAs, id).Except(above).Except(below)],
            };
        })];
    }
}
