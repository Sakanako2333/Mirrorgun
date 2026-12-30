using System.Runtime.InteropServices;
using System.Text;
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
        private readonly Dictionary<Guid, int> _ofMod = [];

        /// <summary>A file of an asset. Its place in the pak is known when <see cref="Entry"/> says so.</summary>
        private readonly record struct Part(string End, PakInfo Pak, int Index)
        {
            public PakEntry Entry => Pak.Entries.Count == Pak.AssetPaths.Count ? Pak.Entries[Index] : PakEntry.Unknown;
            public bool HasSize => Entry.Offset >= 0;
            public bool CanTell => HasSize && !Entry.Encrypted;
        }

        public Comparison(IReadOnlyList<MountedPak> paks, IPakContents known, List<Asset> assets, int[]?[] slots, Func<List<int>, bool> isWithinOneMod)
        {
            (_paks, _known) = (paks, known);
            var wanted = new bool[assets.Count];
            var none = true;
            for (var slot = 0; slot < wanted.Length; slot++)
                if (assets[slot].Ranks is { } ranks && !isWithinOneMod(ranks)) (wanted[slot], none) = (true, false);
            if (none) return;

            for (var rank = 0; rank < paks.Count; rank++)
            {
                if (slots[rank] is not { } ofPak) continue;
                var paths = paks[rank].Info.AssetPaths;
                for (var i = 0; i < ofPak.Length; i++)
                {
                    if (ofPak[i] is not (>= 0 and var slot) || !wanted[slot]) continue;
                    var key = AssetIdentity.KeyOf(paths[i], out _);
                    ref var files = ref CollectionsMarshal.GetValueRefOrAddDefault(_files, (slot, rank), out _);
                    (files ??= []).Add((paths[i][key.Length..], i));
                }
            }
        }

        /// <summary>Something was asked for that is not read yet.</summary>
        public bool Pending { get; private set; }

        /// <param name="ranks">Of the paks that have the asset, ascending: the last one wins.</param>
        /// <returns>How each compares with the winner, and which are the same among themselves: see <see cref="ModConflict.Copies"/>.</returns>
        public (AssetMatch[] Matches, int[] Copies) Of(int slot, List<int> ranks)
        {
            // What each mod brings, all its paks together: they can have different files of one asset. Of the same file the highest counts.
            var brought = new List<(int At, List<Part> Parts)>(ranks.Count);
            var owner = new int[ranks.Count];
            _ofMod.Clear();
            for (var i = ranks.Count - 1; i >= 0; i--)
            {
                var pak = _paks[ranks[i]];
                if (pak.ModId is not { } mod || !_ofMod.TryGetValue(mod, out owner[i]))
                {
                    owner[i] = brought.Count;
                    if (pak.ModId is { } first) _ofMod[first] = owner[i];
                    brought.Add((i, []));
                }

                var parts = brought[owner[i]].Parts;
                var before = parts.Count;
                foreach (var (end, index) in _files[(slot, ranks[i])])
                    if (parts.FindIndex(0, before, p => p.End.Equals(end, StringComparison.OrdinalIgnoreCase)) < 0) parts.Add(new Part(end, pak.Info, index));
            }

            foreach (var (_, parts) in brought) parts.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.End, b.End));

            var match = new AssetMatch[brought.Count];
            var copy = new int[brought.Count];
            for (var i = 0; i < brought.Count; i++)
            {
                match[i] = i == 0 ? AssetMatch.Same : Compare(brought[i].Parts, brought[0].Parts);
                copy[i] = match[i] == AssetMatch.Same ? brought[0].At : brought[i].At;
            }
            if (brought.Count > 2) FindCopies(brought, match, copy);
            return (Array.ConvertAll(owner, o => match[o]), Array.ConvertAll(owner, o => copy[o]));
        }

        /// <summary>Those that are not like the winner can be alike. Found by what they are, not by comparing each with each: a file can be in hundreds of mods.</summary>
        private void FindCopies(List<(int At, List<Part> Parts)> brought, AssetMatch[] match, int[] copy)
        {
            var bySize = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; i < brought.Count; i++)
            {
                if (match[i] == AssetMatch.Same || !brought[i].Parts.TrueForAll(p => p.CanTell)) continue;
                var sizes = string.Join('|', brought[i].Parts.Select(p => $"{p.End}:{p.Entry.Size}"));
                if (!bySize.TryGetValue(sizes, out var alike)) bySize.Add(sizes, alike = []);
                alike.Add(i);
            }

            foreach (var alike in bySize.Values.Where(a => a.Count > 1))
            {
                var seen = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var i in alike)
                {
                    var text = new StringBuilder();
                    var isKnown = true;
                    foreach (var part in brought[i].Parts)
                    {
                        if (MarkOf(part) is { Sha1: not null } mark) text.Append(mark.Method).Append(':').Append(mark.PackedSize).Append(':').Append(mark.Sha1).Append('|');
                        else isKnown = false;
                    }
                    if (!isKnown) continue;
                    var all = text.ToString();
                    if (!seen.TryAdd(all, brought[i].At)) copy[i] = seen[all];
                }
            }
        }

        private static readonly PakMark NotKnown = default;

        /// <summary>Null = not read yet, and then something is pending. Without a hash when there is none to be trusted.</summary>
        private PakMark? MarkOf(Part part)
        {
            var mark = _known.MarkOf(part.Pak, part.Index);
            Pending |= mark is null;
            // A record that says something else than the index is not to be trusted.
            return mark is { } read && read.Size != part.Entry.Size ? NotKnown : mark;
        }

        private AssetMatch Compare(List<Part> ours, List<Part> theirs)
        {
            if (ours.Count != theirs.Count) return AssetMatch.Different;
            for (var i = 0; i < ours.Count; i++)
                if (!ours[i].End.Equals(theirs[i].End, StringComparison.OrdinalIgnoreCase) || (ours[i].HasSize && theirs[i].HasSize && ours[i].Entry.Size != theirs[i].Entry.Size)) return AssetMatch.Different;

            var worst = AssetMatch.Same;
            for (var i = 0; i < ours.Count; i++)
            {
                var match = AssetMatch.Unsure;
                if (ours[i].CanTell && theirs[i].CanTell)
                {
                    // Both are asked for, also when one is not there yet.
                    var (one, other) = (MarkOf(ours[i]), MarkOf(theirs[i]));
                    if (one is { Sha1: not null } mine && other is { Sha1: not null } its)
                        match = mine == its ? AssetMatch.Same
                            // The hash is that of the compressed data, and the same file can be compressed in many ways.
                            : mine.Method.Length == 0 && its.Method.Length == 0 ? AssetMatch.Different : AssetMatch.Unsure;
                }
                if (match < worst) worst = match;
            }

            return worst;
        }
    }
}
