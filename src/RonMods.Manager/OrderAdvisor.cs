using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Proposes an order for the enabled mods that change the same files. Of two such mods one always loses; which one is up to the
/// player. The proposal starts with the order that covers the least: a patch above its mod, a small mod above a big one.
/// </summary>
public static class OrderAdvisor
{
    /// <summary>From this share on a mod below the other would do practically nothing.</summary>
    private const double Nearly = 0.9;
    private const int MaxExamples = 5;

    private sealed class Overlap
    {
        public int Shared;
        public readonly List<string> Examples = [];
        /// <summary>See <see cref="ModConflict.PatchLost"/>.</summary>
        public Guid? Patch;
    }

    /// <param name="choices">The first ones count when they contradict each other.</param>
    public static OrderProposal Propose(ManagerState state, IReadOnlyList<OrderChoice> choices)
    {
        var before = state.ActiveProfile.Order;
        var place = PlacesOf(before);
        var mods = state.Mods.Where(r => r.Enabled).ToDictionary(r => r.Mod.Id, r => r.Mod);
        var pairs = Overlaps(state.Conflicts, mods)
            .Select(o => place[o.Key.One] < place[o.Key.Other] ? (Low: o.Key.One, High: o.Key.Other, Overlap: o.Value) : (Low: o.Key.Other, High: o.Key.One, Overlap: o.Value))
            .OrderBy(p => place[p.Low]).ThenBy(p => place[p.High]).ToList();
        var advice = Judge(pairs, mods, state.Conflicts.Contents);

        var above = new Dictionary<Guid, HashSet<Guid>>();
        var unmet = choices.Where(c => !place.ContainsKey(c.Loser) || !place.ContainsKey(c.Winner) || !Require(above, c.Loser, c.Winner)).ToList();
        // A patch that is above its mod already is no question, but nothing else may put it below.
        foreach (var (mod, patch) in state.Conflicts.Conflicts.Where(c => c is { Kind: ConflictKind.Patch, Participants.Count: 2 })
                     .Select(c => (Mod: c.Participants[0].ModId, Patch: c.Participants[1].ModId)).Where(p => p.Mod is { } a && p.Patch is { } b && place.ContainsKey(a) && place.ContainsKey(b))
                     .Select(p => (p.Mod!.Value, p.Patch!.Value)).Distinct().Order())
            Require(above, mod, patch);
        // Not all may be possible together. Which ones are followed must not depend on the order there is, or sorting twice would give two results.
        foreach (var (said, _) in pairs.Select((p, i) => (Said: advice[i], p.Overlap.Shared)).Where(a => a.Said is not null)
                     .OrderBy(a => a.Said!.Value.Reason).ThenByDescending(a => a.Shared).ThenBy(a => a.Said!.Value.Loser).ThenBy(a => a.Said!.Value.Winner))
            Require(above, said!.Value.Loser, said.Value.Winner);
        // Whatever is still open stays as it is: it must not turn round only because something else moved.
        foreach (var (low, high, _) in pairs) Require(above, low, high);

        var order = Sorted(before, above);
        var after = PlacesOf(order);
        var chosen = choices.Except(unmet).Select(c => (c.Loser, c.Winner)).ToHashSet();
        return new OrderProposal(state.ActiveProfile.Id, before, order, [.. pairs.Select((pair, i) =>
        {
            var turned = after[pair.Low] > after[pair.High];
            var (loser, winner) = turned ? (pair.High, pair.Low) : (pair.Low, pair.High);
            OrderReason? reason = chosen.Contains((loser, winner)) ? OrderReason.Chosen : advice[i] is { } said && said.Winner == winner ? said.Reason : null;
            return new OrderPair(loser, winner, reason, pair.Overlap.Shared, state.Conflicts.Contents.GetValueOrDefault(loser), turned, pair.Overlap.Examples);
        })]) { Unmet = unmet };
    }

    private static Dictionary<Guid, int> PlacesOf(IReadOnlyList<Guid> order) => order.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);

    /// <summary>Only conflicts whose winner follows from the list: not those the file names decide, and not what a patch replaced already.</summary>
    private static Dictionary<(Guid One, Guid Other), Overlap> Overlaps(ConflictReport report, Dictionary<Guid, ModPackage> mods)
    {
        var result = new Dictionary<(Guid One, Guid Other), Overlap>();
        foreach (var conflict in report.Conflicts.Where(c => c.Kind != ConflictKind.Patch && !c.DecidedByFileName && !c.IsSame))
        {
            var ids = conflict.Participants.Select(p => p.ModId).OfType<Guid>().Where(mods.ContainsKey).Distinct().ToList();
            for (var i = 0; i < ids.Count; i++)
                for (var j = i + 1; j < ids.Count; j++)
                {
                    // It makes no difference which of the two is above.
                    if (AreSame(conflict, ids[i], ids[j])) continue;
                    var pair = ids[i].CompareTo(ids[j]) < 0 ? (ids[i], ids[j]) : (ids[j], ids[i]);
                    if (!result.TryGetValue(pair, out var overlap)) result[pair] = overlap = new Overlap();
                    overlap.Shared += conflict.Items.Count;
                    if (conflict.PatchLost) overlap.Patch = conflict.Participants[0].ModId;
                    overlap.Examples.AddRange(conflict.Items.Take(MaxExamples - overlap.Examples.Count));
                }
        }
        return result;
    }

    private static bool AreSame(ModConflict conflict, Guid one, Guid other)
    {
        if (conflict.Copies.Count != conflict.Participants.Count) return false;
        int CopyOf(Guid mod) => conflict.Copies[conflict.Participants.Index().Last(p => p.Item.ModId == mod).Index];
        return CopyOf(one) == CopyOf(other);
    }

    /// <summary>One answer per pair, null where nothing speaks for either.</summary>
    private static List<(Guid Loser, Guid Winner, OrderReason Reason)?> Judge(List<(Guid Low, Guid High, Overlap Overlap)> pairs, Dictionary<Guid, ModPackage> mods, IReadOnlyDictionary<Guid, int> contents)
    {
        var result = new List<(Guid, Guid, OrderReason)?>(pairs.Count);
        // Pairs that are alike in size: how many of them each mod is in.
        var even = new Dictionary<Guid, int>();
        foreach (var (low, high, overlap) in pairs)
        {
            var (lowPatches, highPatches) = overlap.Patch is { } patch ? (patch == low, patch == high) : (ImportMatch.IsPatchOf(mods[low], mods[high]), ImportMatch.IsPatchOf(mods[high], mods[low]));
            if (lowPatches != highPatches)
            {
                result.Add(lowPatches ? (high, low, OrderReason.Patch) : (low, high, OrderReason.Patch));
                continue;
            }
            var (ofLow, ofHigh) = (contents.GetValueOrDefault(low), contents.GetValueOrDefault(high));
            // The bigger one goes below: the same files are a smaller part of it. Half as big again is not worth a move.
            if (ofLow > 0 && ofHigh > 0 && Math.Max(ofLow, ofHigh) >= 2L * Math.Min(ofLow, ofHigh))
            {
                var (big, small) = ofLow > ofHigh ? (low, high) : (high, low);
                result.Add((big, small, overlap.Shared >= contents[small] * Nearly ? OrderReason.Hidden : OrderReason.LessCovered));
                continue;
            }
            result.Add(null);
            foreach (var mod in new[] { low, high }) even[mod] = even.GetValueOrDefault(mod) + 1;
        }
        // One mod that shares files with several others: below them one mod is covered, above them all the others are.
        for (var i = 0; i < pairs.Count; i++)
            if (result[i] is null && even[pairs[i].Low] != even[pairs[i].High])
                result[i] = even[pairs[i].Low] > even[pairs[i].High] ? (pairs[i].Low, pairs[i].High, OrderReason.LessCovered) : (pairs[i].High, pairs[i].Low, OrderReason.LessCovered);
        return result;
    }

    /// <returns>False when the opposite follows from what was required before.</returns>
    private static bool Require(Dictionary<Guid, HashSet<Guid>> above, Guid loser, Guid winner)
    {
        if (loser == winner) return false;
        var seen = new HashSet<Guid> { winner };
        var todo = new Stack<Guid>(seen);
        while (todo.TryPop(out var id))
        {
            if (id == loser) return false;
            if (above.TryGetValue(id, out var next))
                foreach (var higher in next)
                    if (seen.Add(higher)) todo.Push(higher);
        }
        if (!above.TryGetValue(loser, out var winners)) above[loser] = winners = [];
        winners.Add(winner);
        return true;
    }

    /// <summary>A mod waits only until everything that must be below it is placed, so nothing moves that does not have to.</summary>
    private static List<Guid> Sorted(IReadOnlyList<Guid> before, Dictionary<Guid, HashSet<Guid>> above)
    {
        var place = PlacesOf(before);
        var waitsFor = before.ToDictionary(id => id, _ => 0);
        foreach (var winner in above.Values.SelectMany(w => w)) waitsFor[winner]++;
        var ready = new PriorityQueue<Guid, int>(before.Where(id => waitsFor[id] == 0).Select(id => (id, place[id])));
        var order = new List<Guid>(before.Count);
        while (ready.TryDequeue(out var id, out _))
        {
            order.Add(id);
            if (!above.TryGetValue(id, out var winners)) continue;
            foreach (var winner in winners)
                if (--waitsFor[winner] == 0) ready.Enqueue(winner, place[winner]);
        }
        return order;
    }
}
