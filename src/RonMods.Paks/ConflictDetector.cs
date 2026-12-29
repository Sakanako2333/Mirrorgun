using System.Runtime.InteropServices;
using RonMods.Contracts;

namespace RonMods.Paks;

/// <summary>Finds mods that get in each other's way: the same target file or script folder, or the same asset inside paks.</summary>
public sealed class ConflictDetector(IPakPriority priority) : IConflictDetector
{
    private readonly IPakPriority _priority = priority ?? throw new ArgumentNullException(nameof(priority));

    public ConflictReport Detect(IReadOnlyList<DesiredFile> desired, IReadOnlyList<MountedPak> paks)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(paks);

        var conflicts = new List<ModConflict>();
        var contents = new Dictionary<Guid, int>();
        AddSameTargetConflicts(desired, conflicts, contents);
        paks = WithoutReplacedPaks(desired, paks);
        AddSameAssetConflicts(_priority.Sort(paks), conflicts, contents);

        var unreadable = new List<PakInfo>();
        foreach (var pak in paks)
        {
            if (pak.Info.Status == PakReadStatus.Ok) continue;
            unreadable.Add(pak.Info);
            if (pak.ModId is { } id) contents.Remove(id);
        }

        return new ConflictReport(conflicts, unreadable) { Contents = contents };
    }

    /// <summary>
    /// Two mods can bring a LogicMods pak of the same name. Only the later one is in the game, so the other cannot
    /// share assets with anything; the pair is already reported as the same target.
    /// </summary>
    private static IReadOnlyList<MountedPak> WithoutReplacedPaks(IReadOnlyList<DesiredFile> desired, IReadOnlyList<MountedPak> paks)
    {
        var owners = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in desired)
        {
            if (file.Kind == FileKind.LogicModPak && file.Target.Root == TargetRoot.Game) owners[file.Target.RelativePath] = file.ModId;
        }

        if (owners.Count == 0) return paks;
        return [.. paks.Where(p => p.ModId is null || !owners.TryGetValue(UnrealPakOrder.EnginePath(p.GameRelativePath), out var owner) || owner == p.ModId)];
    }

    private static void AddSameTargetConflicts(IReadOnlyList<DesiredFile> desired, List<ModConflict> conflicts, Dictionary<Guid, int> contents)
    {
        var contested = ContestedFolders(desired);
        var byTarget = new Dictionary<InstallTarget, List<DesiredFile>>();
        var order = new List<(InstallTarget Target, List<DesiredFile> Files)>();
        foreach (var file in desired)
        {
            // Mods that share a script folder are one conflict about the folder, however many files they have in it.
            var folder = ScriptFolder.Of(file.Kind, file.Target);
            var isContested = folder is not null && contested.Contains(folder);
            var target = isContested ? folder! : file.Target;
            if (!byTarget.TryGetValue(target, out var group))
            {
                group = [];
                byTarget.Add(target, group);
                order.Add((target, group));
            }

            // One entry per mod for a folder, placed where the mod's last file is: that decides who gets the folder.
            if (isContested) group.RemoveAll(f => f.ModId == file.ModId);
            group.Add(file);
        }

        foreach (var (target, group) in order)
        {
            // Paks count by what is in them.
            if (group[0].Kind != FileKind.Pak)
                foreach (var mod in group.Select(f => f.ModId).Distinct()) contents[mod] = contents.GetValueOrDefault(mod) + 1;
            if (group.Count < 2) continue;
            // Both mods work, whichever text is there.
            if (group.TrueForAll(f => f.Kind == FileKind.GameDll || (f.Kind == FileKind.Ue4ssMod && ScriptFolder.Of(f.Kind, f.Target) is null)) && GameDllPaths.IsNote(target)) continue;
            var participants = new ConflictParticipant[group.Count];
            for (var i = 0; i < participants.Length; i++) participants[i] = new ConflictParticipant(group[i].ModId, group[i].ModName, group[i].SourcePath);

            // The list is in load order and the last file is the one installed, so reordering mods changes the
            // winner unless every file comes from one mod.
            var oneMod = group.TrueForAll(f => f.ModId == group[0].ModId);
            // Spelled the way the winner spells it, because that is what ends up in the game folder.
            var shown = contested.Contains(target) ? ScriptFolder.Of(group[^1].Kind, group[^1].Target)! : group[^1].Target;
            conflicts.Add(new ModConflict(ConflictKind.SameTarget, participants, [shown.RelativePath], oneMod));
        }
    }

    /// <summary>Script folders that more than one mod has files in.</summary>
    private static HashSet<InstallTarget> ContestedFolders(IReadOnlyList<DesiredFile> desired)
    {
        var firstOwner = new Dictionary<InstallTarget, Guid>();
        var contested = new HashSet<InstallTarget>();
        foreach (var file in desired)
        {
            if (ScriptFolder.Of(file.Kind, file.Target) is not { } folder) continue;
            if (!firstOwner.TryAdd(folder, file.ModId) && firstOwner[folder] != file.ModId) contested.Add(folder);
        }

        return contested;
    }

    private void AddSameAssetConflicts(IReadOnlyList<MountedPak> lowestFirst, List<ModConflict> conflicts, Dictionary<Guid, int> contents)
    {
        var assets = new List<Asset>();
        var index = new Dictionary<string, int>(AssetPathComparer.Instance);
        var lookup = index.GetAlternateLookup<ReadOnlySpan<char>>();

        for (var rank = 0; rank < lowestFirst.Count; rank++)
        {
            var info = lowestFirst[rank].Info;
            if (info.Status != PakReadStatus.Ok) continue;
            var own = lowestFirst[rank].ModId;
            var count = 0;
            foreach (var path in info.AssetPaths)
            {
                if (AssetIdentity.IsIgnored(path)) continue;
                var key = AssetIdentity.KeyOf(path, out var isHeader);
                if (lookup.TryGetValue(key, out var slot))
                {
                    ref var asset = ref CollectionsMarshal.AsSpan(assets)[slot];
                    if (asset.LastRank != rank)
                    {
                        // Several paks of one mod can have the same asset; it is still one.
                        if (own is { } mod && lowestFirst[asset.LastRank].ModId != mod && asset.Ranks?.Exists(r => lowestFirst[r].ModId == mod) != true) count++;
                        (asset.Ranks ??= [asset.LastRank]).Add(rank);
                        asset.LastRank = rank;
                    }

                    if (isHeader && !asset.ShownIsHeader)
                    {
                        asset.Shown = path;
                        asset.ShownIsHeader = true;
                    }
                }
                else
                {
                    lookup[key] = assets.Count;
                    assets.Add(new Asset { Shown = path, ShownIsHeader = isHeader, LastRank = rank });
                    count++;
                }
            }

            if (own is { } owner) contents[owner] = contents.GetValueOrDefault(owner) + count;
        }

        // One conflict per set of paks, however many assets the set shares.
        var groups = new Dictionary<List<int>, List<string>>(RankListComparer.Instance);
        foreach (var asset in assets)
        {
            if (asset.Ranks is null) continue;
            if (!groups.TryGetValue(asset.Ranks, out var items)) groups.Add(asset.Ranks, items = []);
            items.Add(asset.Shown);
        }

        var ordered = new List<KeyValuePair<List<int>, List<string>>>(groups);
        ordered.Sort(static (a, b) => RankListComparer.Compare(a.Key, b.Key));
        foreach (var (ranks, items) in ordered)
        {
            var members = new MountedPak[ranks.Count];
            for (var i = 0; i < members.Length; i++) members[i] = lowestFirst[ranks[i]];
            // Several paks of one mod sharing an asset is how that mod is built, not a conflict between mods.
            if (members[0].ModId is { } onlyMod && Array.TrueForAll(members, m => m.ModId == onlyMod)) continue;

            var participants = new ConflictParticipant[members.Length];
            for (var i = 0; i < participants.Length; i++) participants[i] = new ConflictParticipant(members[i].ModId, members[i].DisplayName, members[i].GameRelativePath);
            items.Sort(StringComparer.OrdinalIgnoreCase);
            conflicts.Add(new ModConflict(ConflictKind.SameAsset, participants, items, WinnerSurvivesAnyOrder(members)));
        }
    }

    /// <summary>
    /// Asks the priority model whether the winner still wins in the order that is worst for it: its own mod moved
    /// to the front of the list and every other managed mod to the back. Paks we do not manage keep their place.
    /// If it still wins there, no order can change the outcome, which is what the user needs to know before
    /// dragging mods around.
    /// </summary>
    private bool WinnerSurvivesAnyOrder(MountedPak[] lowestFirst)
    {
        var winner = lowestFirst[^1];
        var trial = new MountedPak[lowestFirst.Length];
        MountedPak? trialWinner = null;
        for (var i = 0; i < trial.Length; i++)
        {
            var pak = lowestFirst[i];
            var moved = pak;
            if (pak.ModId is not null)
            {
                var slot = pak.ModId == winner.ModId ? ManagedPakLayout.FirstSlot - 1 : ManagedPakLayout.LastSlot;
                if (ManagedPakLayout.WithSlot(pak.GameRelativePath, slot) is { } path) moved = pak with { GameRelativePath = path };
            }

            trial[i] = moved;
            if (ReferenceEquals(pak, winner)) trialWinner = moved;
        }

        var sorted = _priority.Sort(trial);
        return sorted.Count == trial.Length && ReferenceEquals(sorted[^1], trialWinner);
    }

    private struct Asset
    {
        /// <summary>Path shown to the user: the .uasset/.umap when any pak has it, otherwise the first file seen.</summary>
        public string Shown;
        public bool ShownIsHeader;
        public int LastRank;
        /// <summary>Priority ranks of the paks that contain the asset, ascending. Null while only one pak does.</summary>
        public List<int>? Ranks;
    }

    private sealed class RankListComparer : IEqualityComparer<List<int>>
    {
        public static readonly RankListComparer Instance = new();

        public bool Equals(List<int>? x, List<int>? y) =>
            x is null || y is null ? ReferenceEquals(x, y) : CollectionsMarshal.AsSpan(x).SequenceEqual(CollectionsMarshal.AsSpan(y));

        public int GetHashCode(List<int> obj)
        {
            var hash = new HashCode();
            foreach (var rank in obj) hash.Add(rank);
            return hash.ToHashCode();
        }

        public static int Compare(List<int> x, List<int> y) => CollectionsMarshal.AsSpan(x).SequenceCompareTo(CollectionsMarshal.AsSpan(y));
    }
}
