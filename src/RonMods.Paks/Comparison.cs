using System.Runtime.InteropServices;
using RonMods.Contracts;

namespace RonMods.Paks;

public sealed partial class ConflictDetector
{
    /// <summary>
    /// Tells for the assets that several paks have whether they are the same in them. An asset is several files, and all of them count. The size of
    /// each is in the index, so most that are different cost nothing.
    /// </summary>
    private sealed class Comparison
    {
        private readonly IReadOnlyList<MountedPak> _paks;
        private readonly IPakContents _known;
        /// <summary>By asset and pak: what the names of its files have behind that of the asset, and their places in the pak.</summary>
        private readonly Dictionary<(int Slot, int Rank), List<(string End, int Index)>> _files = [];

        public Comparison(IReadOnlyList<MountedPak> paks, IPakContents known, List<Asset> assets, Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> lookup, Func<List<int>, bool> isWithinOneMod)
        {
            (_paks, _known) = (paks, known);
            var wanted = new bool[assets.Count];
            var none = true;
            for (var slot = 0; slot < wanted.Length; slot++)
                if (assets[slot].Ranks is { } ranks && !isWithinOneMod(ranks)) (wanted[slot], none) = (true, false);
            if (none) return;

            for (var rank = 0; rank < paks.Count; rank++)
            {
                if (paks[rank].Info.Status != PakReadStatus.Ok) continue;
                var paths = paks[rank].Info.AssetPaths;
                for (var i = 0; i < paths.Count; i++)
                {
                    if (AssetIdentity.IsIgnored(paths[i])) continue;
                    var key = AssetIdentity.KeyOf(paths[i], out _);
                    if (!lookup.TryGetValue(key, out var slot) || !wanted[slot]) continue;
                    ref var files = ref CollectionsMarshal.GetValueRefOrAddDefault(_files, (slot, rank), out _);
                    (files ??= []).Add((paths[i][key.Length..], i));
                }
            }

            foreach (var files in _files.Values) files.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.End, b.End));
        }

        /// <summary>Something was asked for that is not read yet.</summary>
        public bool Pending { get; private set; }

        /// <param name="ranks">Of the paks that have the asset, ascending: the last one wins.</param>
        /// <returns>How each compares with the winner, and which are the same among themselves: see <see cref="ModConflict.Copies"/>.</returns>
        public (AssetMatch[] Matches, int[] Copies) Of(int slot, List<int> ranks)
        {
            var winner = ranks[^1];
            var matches = new AssetMatch[ranks.Count];
            var copies = new int[ranks.Count];
            matches[^1] = AssetMatch.Same;
            copies[^1] = ranks.Count - 1;
            for (var i = ranks.Count - 2; i >= 0; i--)
            {
                // Of several paks of one mod only the highest counts: that is what the mod would bring.
                var own = _paks[ranks[i]].ModId is { } mod ? ranks.FindLastIndex(r => _paks[r].ModId == mod) : i;
                if (own > i)
                {
                    (matches[i], copies[i]) = (matches[own], copies[own]);
                    continue;
                }

                matches[i] = Compare(slot, ranks[i], winner);
                copies[i] = matches[i] == AssetMatch.Same ? ranks.Count - 1 : i;
                for (var j = ranks.Count - 2; j > i && copies[i] == i; j--)
                    if (copies[j] == j && Compare(slot, ranks[i], ranks[j]) == AssetMatch.Same) copies[i] = j;
            }

            return (matches, copies);
        }

        private AssetMatch Compare(int slot, int rank, int winner)
        {
            var (ours, theirs) = (_files[(slot, rank)], _files[(slot, winner)]);
            if (ours.Count != theirs.Count) return AssetMatch.Different;
            for (var i = 0; i < ours.Count; i++)
                if (!ours[i].End.Equals(theirs[i].End, StringComparison.OrdinalIgnoreCase)) return AssetMatch.Different;

            var (a, b) = (_paks[rank].Info, _paks[winner].Info);
            var unsure = a.Entries.Count != a.AssetPaths.Count || b.Entries.Count != b.AssetPaths.Count;
            if (unsure) return AssetMatch.Unsure;
            for (var i = 0; i < ours.Count; i++)
            {
                var (one, other) = (a.Entries[ours[i].Index], b.Entries[theirs[i].Index]);
                if (one.Offset < 0 || other.Offset < 0) unsure = true;
                else if (one.Size != other.Size) return AssetMatch.Different;
                else unsure |= one.Encrypted || other.Encrypted;
            }
            if (unsure) return AssetMatch.Unsure;

            var result = AssetMatch.Same;
            var pending = false;
            for (var i = 0; i < ours.Count; i++)
            {
                // Both are asked for, also when one is not there yet.
                var (one, other) = (_known.MarkOf(a, ours[i].Index), _known.MarkOf(b, theirs[i].Index));
                if (one is not { } mine || other is not { } its) pending = true;
                else if (Compare(mine, its, a.Entries[ours[i].Index].Size) is var match && match < result) result = match;
            }
            if (result == AssetMatch.Different) return result;
            Pending |= pending;
            return pending ? AssetMatch.Unsure : result;
        }

        private static AssetMatch Compare(PakMark one, PakMark other, long size)
        {
            // A record that says something else than the index is not to be trusted.
            if (one.Sha1 is null || other.Sha1 is null || one.Size != size || other.Size != size) return AssetMatch.Unsure;
            if (one == other) return AssetMatch.Same;
            // The hash is that of the compressed data, and the same file can be compressed in many ways.
            return one.Method.Length == 0 && other.Method.Length == 0 ? AssetMatch.Different : AssetMatch.Unsure;
        }
    }
}
