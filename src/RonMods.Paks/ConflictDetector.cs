using System.Runtime.InteropServices;
using RonMods.Contracts;

namespace RonMods.Paks;

/// <summary>Finds mods that get in each other's way: the same target file or script folder, or the same asset inside paks.</summary>
public sealed partial class ConflictDetector(IPakPriority priority) : IConflictDetector
{
    private readonly IPakPriority _priority = priority ?? throw new ArgumentNullException(nameof(priority));

    public ConflictReport Detect(IReadOnlyList<DesiredFile> desired, IReadOnlyList<MountedPak> paks) => Detect(desired, paks, null);

    ConflictReport IConflictDetector.Detect(IReadOnlyList<DesiredFile> desired, IReadOnlyList<MountedPak> paks, IPakContents contents) => Detect(desired, paks, contents);

    /// <param name="known">Null: nothing is compared, and every conflict counts.</param>
    internal ConflictReport Detect(IReadOnlyList<DesiredFile> desired, IReadOnlyList<MountedPak> paks, IPakContents? known)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(paks);

        var conflicts = new List<ModConflict>();
        var contents = new Dictionary<Guid, int>();
        AddSameTargetConflicts(desired, conflicts, contents);
        paks = WithNames(WithoutReplacedPaks(desired, paks), out var partly);
        var lowestFirst = _priority.Sort(paks);
        var pending = AddSameAssetConflicts(lowestFirst, conflicts, contents, known);
        if (known is not null) pending |= AddSamePaks(lowestFirst, conflicts, known);

        var unreadable = new List<PakInfo>();
        foreach (var pak in paks)
        {
            if (pak.Info.Status == PakReadStatus.Ok) continue;
            unreadable.Add(pak.Info);
            if (pak.ModId is { } id) contents.Remove(id);
        }

        return new ConflictReport(conflicts, unreadable) { Contents = contents, Comparing = pending, PartlyKnown = partly };
    }

    /// <summary>
    /// Paks without a list of names get those of the files they share with others, found by the hashes of their paths. From there on they are like any
    /// other pak that has nothing else in it.
    /// </summary>
    /// <param name="partly">See <see cref="ConflictReport.PartlyKnown"/>.</param>
    private static IReadOnlyList<MountedPak> WithNames(IReadOnlyList<MountedPak> paks, out IReadOnlyList<PakInfo> partly)
    {
        partly = [];
        if (!paks.Any(p => p.Info.Hashes is HashedPak)) return paks;
        var pairs = new List<(int Hashed, int Other)>();
        for (var i = 0; i < paks.Count; i++)
        {
            if (paks[i].Info.Hashes is not HashedPak hashed) continue;
            for (var j = 0; j < paks.Count; j++)
            {
                // What the paks of one mod share is no conflict.
                if (i == j || paks[j].Info.Status != PakReadStatus.Ok || (paks[i].ModId is { } mod && mod == paks[j].ModId)) continue;
                // Of two without names the smaller one is gone through, and each two only once.
                if (paks[j].Info.Hashes is { } other && (hashed.Count, i).CompareTo((other.Count, j)) > 0) continue;
                pairs.Add((i, j));
            }
        }

        // It takes a moment the first time and is remembered after that.
        var shared = new HashedPak.SharedFiles[pairs.Count];
        Parallel.For(0, pairs.Count, n => shared[n] = ((HashedPak)paks[pairs[n].Hashed].Info.Hashes!).With(paks[pairs[n].Other].Info));

        var found = new Dictionary<int, Dictionary<string, PakEntry>>();
        var half = new SortedSet<int>();
        void Add(int pak, IReadOnlyList<(string Path, PakEntry Entry)> files)
        {
            if (files.Count == 0) return;
            if (!found.TryGetValue(pak, out var names)) found.Add(pak, names = new(StringComparer.OrdinalIgnoreCase));
            foreach (var (path, entry) in files) names.TryAdd(path, entry);
        }
        foreach (var ((hashed, other), files) in pairs.Zip(shared))
        {
            Add(hashed, files.Ours);
            Add(other, files.Theirs);
            if (files.IsPartly) half.UnionWith([hashed, other]);
        }
        partly = [.. half.Select(i => paks[i].Info)];
        return [.. paks.Select((pak, i) => found.TryGetValue(i, out var names) ? pak with { Info = pak.Info with { AssetPaths = [.. names.Keys], Entries = [.. names.Values] } } : pak)];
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

    /// <summary>
    /// Of a pak that cannot be read nobody knows what it shares with others, and of one without names not everything. Only when another one is the
    /// very same file it is clear.
    /// </summary>
    /// <returns>True when something is not compared yet.</returns>
    private bool AddSamePaks(IReadOnlyList<MountedPak> lowestFirst, List<ModConflict> conflicts, IPakContents known)
    {
        var pending = false;
        // Each file is read once, however many of them have the same size.
        foreach (var alike in lowestFirst.Where(p => p.Info.Status != PakReadStatus.Ok || p.Info.Hashes is not null).GroupBy(p => known.SizeOf(p.Info)).Where(g => g.Key > 0))
        {
            var paks = alike.ToArray();
            // Nothing to compare it with, and reading it takes long.
            if (paks.Length < 2 || paks[0].ModId is { } only && Array.TrueForAll(paks, p => p.ModId == only)) continue;
            var hashes = Array.ConvertAll(paks, p => known.HashOf(p.Info));
            pending |= hashes.Contains(null);
            for (var i = 0; i < paks.Length; i++)
            {
                if (string.IsNullOrEmpty(hashes[i])) continue;
                var winner = paks.Length - 1;
                while (winner > i && (hashes[winner] != hashes[i] || (paks[winner].ModId is { } mod && mod == paks[i].ModId))) winner--;
                if (winner <= i) continue;
                MountedPak[] both = [paks[i], paks[winner]];
                // Said already of the files whose names are known. This says it of all.
                conflicts.RemoveAll(c => c is { Kind: ConflictKind.SameAsset, IsSame: true, Participants.Count: 2 } && c.Participants.Select(p => p.FilePath).SequenceEqual(both.Select(p => p.GameRelativePath)));
                conflicts.Add(new ModConflict(ConflictKind.SameAsset, Array.ConvertAll(both, Of), [both[1].GameRelativePath[(both[1].GameRelativePath.LastIndexOf('/') + 1)..]], WinnerSurvivesAnyOrder(both)) { Matches = [AssetMatch.Same, AssetMatch.Same], Copies = [1, 1] });
            }
        }

        return pending;
    }

    private static ConflictParticipant Of(MountedPak pak) => new(pak.ModId, pak.DisplayName, pak.GameRelativePath);

    /// <returns>True when something is not compared yet.</returns>
    private bool AddSameAssetConflicts(IReadOnlyList<MountedPak> lowestFirst, List<ModConflict> conflicts, Dictionary<Guid, int> contents, IPakContents? known)
    {
        var assets = new List<Asset>();
        var index = new Dictionary<string, int>(AssetPathComparer.Instance);
        var lookup = index.GetAlternateLookup<ReadOnlySpan<char>>();

        // Which asset each file belongs to, so that they need not be looked up a second time; -1 for those that do not count.
        var slots = new int[]?[lowestFirst.Count];
        for (var rank = 0; rank < lowestFirst.Count; rank++)
        {
            var info = lowestFirst[rank].Info;
            if (info.Status != PakReadStatus.Ok) continue;
            var ownSlots = known is null ? null : slots[rank] = new int[info.AssetPaths.Count];
            var own = lowestFirst[rank].ModId;
            var count = 0;
            for (var at = 0; at < info.AssetPaths.Count; at++)
            {
                var path = info.AssetPaths[at];
                if (ownSlots is not null) ownSlots[at] = -1;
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
                    lookup[key] = slot = assets.Count;
                    assets.Add(new Asset { Shown = path, ShownIsHeader = isHeader, LastRank = rank });
                    count++;
                }

                if (ownSlots is not null) ownSlots[at] = slot;
            }

            // The shared ones are only a part of it. An asset can be two files, so this is a little too much.
            if (info.Hashes is { } all) count = all.Count;
            if (own is { } owner) contents[owner] = contents.GetValueOrDefault(owner) + count;
        }

        // Several paks of one mod sharing an asset is how that mod is built, not a conflict between mods.
        bool IsWithinOneMod(List<int> ranks) => lowestFirst[ranks[0]].ModId is { } only && ranks.TrueForAll(r => lowestFirst[r].ModId == only);
        var compared = known is null ? null : new Comparison(lowestFirst, known, assets, slots, IsWithinOneMod);

        // One conflict per set of paks, however many assets the set shares, and for each way they compare.
        var groups = new Dictionary<List<int>, Dictionary<string, (AssetMatch[] Matches, int[] Copies, List<string> Items)>>(RankListComparer.Instance);
        for (var slot = 0; slot < assets.Count; slot++)
        {
            var asset = assets[slot];
            if (asset.Ranks is null || IsWithinOneMod(asset.Ranks)) continue;
            var (matches, copies) = compared?.Of(slot, asset.Ranks) ?? ([], []);
            if (!groups.TryGetValue(asset.Ranks, out var ways)) groups.Add(asset.Ranks, ways = []);
            var key = string.Concat(matches.Select(m => (char)('0' + (int)m)).Concat(copies.Select(c => (char)(' ' + c))));
            if (!ways.TryGetValue(key, out var way)) ways.Add(key, way = (matches, copies, []));
            way.Items.Add(asset.Shown);
        }

        var ordered = new List<KeyValuePair<List<int>, Dictionary<string, (AssetMatch[] Matches, int[] Copies, List<string> Items)>>>(groups);
        ordered.Sort(static (a, b) => RankListComparer.Compare(a.Key, b.Key));
        foreach (var (ranks, ways) in ordered)
        {
            var members = new MountedPak[ranks.Count];
            for (var i = 0; i < members.Length; i++) members[i] = lowestFirst[ranks[i]];
            var participants = Array.ConvertAll(members, Of);
            var decided = WinnerSurvivesAnyOrder(members);
            // The worst first.
            foreach (var (matches, copies, items) in ways.Values.OrderBy(w => w.Matches.Length == 0 ? AssetMatch.Different : w.Matches.Min()).ThenBy(w => w.Matches.Sum(m => (int)m)))
            {
                items.Sort(StringComparer.OrdinalIgnoreCase);
                conflicts.Add(new ModConflict(ConflictKind.SameAsset, participants, items, decided) { Matches = matches, Copies = copies });
            }
        }

        return compared?.Pending == true;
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
