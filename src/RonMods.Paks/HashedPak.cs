using System.Buffers;
using System.Runtime.CompilerServices;
using Microsoft.Win32.SafeHandles;
using RonMods.Contracts;

namespace RonMods.Paks;

/// <summary>
/// The files of a pak that was made without a full list of names. For each there is the hash of its path, which is what the game looks files up by.
/// It cannot be turned back into a name, but every name another pak has can be looked for. Some paks keep the names of some files as well.
/// There can be a million files in one, so nothing but the hashes and where they lead stays in memory.
/// </summary>
internal sealed class HashedPak : PakHashes
{
    private const ulong Basis = 0xCBF29CE484222325, Prime = 0x100000001B3, PrimeTwice = unchecked(Prime * Prime);
    /// <summary>The files an asset can consist of, as in <see cref="AssetIdentity.KeyOf"/>.</summary>
    private static readonly string[] AssetEnds = [".uasset", ".umap", ".uexp", ".ubulk", ".m.ubulk", ".uptnl", ".ufont"];
    /// <summary>What a packed record can need.</summary>
    private const int RecordLength = 24;

    private readonly string _path;
    private readonly long _fileLength;
    private readonly ulong _start;
    private readonly string _prefix;
    private readonly ulong[] _hashes;
    private readonly int[] _locations;
    /// <summary>Where the hashes with the same first bits begin. They are as good as random, so there are only a few of each.</summary>
    private readonly int[] _buckets;
    private readonly int _shift;
    private readonly ConditionalWeakTable<PakInfo, SharedFiles> _shared = [];

    /// <param name="prefix">The mount point as a folder of the game, see <see cref="PakPath.NormalizeFolder"/>.</param>
    /// <param name="hashes">Sorted here, together with <paramref name="locations"/>.</param>
    public HashedPak(string path, long fileLength, ulong seed, string prefix, ulong[] hashes, int[] locations)
    {
        (_path, _fileLength, _start, _prefix, _hashes, _locations) = (path, fileLength, unchecked(Basis + seed), prefix, hashes, locations);
        Array.Sort(_hashes, _locations);
        var bits = Math.Clamp(System.Numerics.BitOperations.Log2((uint)Math.Max(_hashes.Length, 1)) - 1, 1, 24);
        _shift = 64 - bits;
        _buckets = new int[(1 << bits) + 1];
        foreach (var hash in _hashes) _buckets[(int)(hash >> _shift) + 1]++;
        for (var i = 1; i < _buckets.Length; i++) _buckets[i] += _buckets[i - 1];
    }

    public override int Count => _hashes.Length;

    /// <summary>The records of the files, for <see cref="EntryAt"/>.</summary>
    public required long PackedStart { get; init; }
    public required int PackedLength { get; init; }
    public required (bool Deleted, PakEntry Entry)[] Records { get; init; }
    public required long DataEnd { get; init; }
    /// <summary>Where the names are that were kept.</summary>
    public required long NamesStart { get; init; }
    public required long NamesLength { get; init; }

    /// <summary>What two paks both have, with the names they share.</summary>
    /// <param name="Theirs">Empty when the other one has a list of its own.</param>
    /// <param name="IsPartly">Neither says how all of its files are called, so there may be more.</param>
    internal sealed record SharedFiles(IReadOnlyList<(string Path, PakEntry Entry)> Ours, IReadOnlyList<(string Path, PakEntry Entry)> Theirs, bool IsPartly)
    {
        public static readonly SharedFiles None = new([], [], false);
    }

    // ---- the hash of a path ----

    private static ulong Step(ulong hash, char c)
    {
        // Two bytes for each letter, the lower one first. The upper one is 0 nearly always, and then only multiplies.
        if (c is >= 'A' and <= 'Z') c = (char)(c | 0x20);
        return unchecked(c < 0x100 ? (hash ^ c) * PrimeTwice : (((hash ^ (byte)c) * Prime) ^ (byte)(c >> 8)) * Prime);
    }

    private static ulong Step(ulong hash, ReadOnlySpan<char> text)
    {
        foreach (var c in text) hash = Step(hash, c);
        return hash;
    }

    private int Find(ulong hash)
    {
        var bucket = (int)(hash >> _shift);
        for (int i = _buckets[bucket], end = _buckets[bucket + 1]; i < end; i++)
            if (_hashes[i] == hash) return i;
        return -1;
    }

    /// <summary>Looks for the files of an asset. Names of one folder come one after the other, so the start of the path is only hashed once.</summary>
    private sealed class Search(HashedPak pak)
    {
        private string _folder = string.Empty;
        private bool _isReached = pak._prefix.Length == 0;
        private ulong _state = pak._start;

        /// <param name="path">Relative to the folder of the game.</param>
        /// <param name="found">Gets each file with its place in the pak.</param>
        public void Asset(ReadOnlySpan<char> path, List<(string Path, int At)> found)
        {
            var slash = path.LastIndexOf('/') + 1;
            if (slash != _folder.Length || !path[..slash].SequenceEqual(_folder))
            {
                _folder = path[..slash].ToString();
                _isReached = _folder.StartsWith(pak._prefix, StringComparison.OrdinalIgnoreCase);
                _state = _isReached ? Step(pak._start, _folder.AsSpan(pak._prefix.Length)) : 0;
            }
            if (!_isReached) return;
            var key = AssetIdentity.KeyOf(path, out _);
            var state = Step(_state, key[slash..]);
            // Anything else is a file of its own.
            if (key.Length == path.Length)
            {
                if (pak.Find(state) is >= 0 and var at) found.Add((path.ToString(), at));
                return;
            }
            // All of them: when the other pak lacks one, the two are different.
            foreach (var end in AssetEnds)
                if (pak.Find(Step(state, end)) is >= 0 and var at) found.Add((string.Concat(key, end), at));
        }
    }

    // ---- what is shared with another pak ----

    /// <summary>
    /// Read once for each two paks. The infos stay the same objects as long as their files do, see ModManager.ReadPak.
    /// </summary>
    public SharedFiles With(PakInfo other)
    {
        if (_shared.TryGetValue(other, out var known)) return known;
        try
        {
            var shared = other.Hashes is HashedPak hashed ? WithHashed(hashed) : WithNamed(other);
            _shared.AddOrUpdate(other, shared);
            return shared;
        }
        // Replaced or taken away since it was read. The next look at the file finds that out.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return SharedFiles.None; }
    }

    private SharedFiles WithNamed(PakInfo other)
    {
        var found = new List<(string, int)>();
        var search = new Search(this);
        foreach (var path in other.AssetPaths)
            if (!AssetIdentity.IsIgnored(path)) search.Asset(path, found);
        return found.Count == 0 ? SharedFiles.None : new(Entries(found), [], false);
    }

    /// <summary>Only by the names this one has kept. Whoever calls it takes the one with fewer files for that.</summary>
    private SharedFiles WithHashed(HashedPak other)
    {
        var names = 0;
        List<(string, int)> ours = [], theirs = [];
        var (inOurs, inTheirs) = (new Search(this), new Search(other));
        using var file = Open();
        var window = ArrayPool<byte>.Shared.Rent(PakIndexParser.WindowLength);
        try
        {
            var reader = new RegionReader(file, window);
            reader.SetRegion(NamesStart, NamesLength);
            Span<char> path = stackalloc char[2 * PakIndexParser.MaxNameLength + _prefix.Length];
            if (!reader.TryReadInt32(out var folders)) return new([], [], true);
            for (var f = 0; f < folders; f++)
            {
                if (!reader.TryReadString(PakIndexParser.MaxNameLength, out var folder) || !reader.TryReadInt32(out var count)) break;
                var start = Join(path, folder);
                for (var i = 0; i < count; i++)
                {
                    if (!reader.TryReadString(PakIndexParser.MaxNameLength, out var name) || !reader.TrySkip(4)) { f = folders; break; }
                    names++;
                    name.CopyTo(path[start..]);
                    var full = path[..(start + name.Length)];
                    if (AssetIdentity.IsIgnored(full)) continue;
                    var before = theirs.Count;
                    inTheirs.Asset(full, theirs);
                    if (theirs.Count > before) inOurs.Asset(full, ours);
                }
            }
        }
        finally { ArrayPool<byte>.Shared.Return(window); }
        return new(ours.Count == 0 ? [] : Entries(ours), theirs.Count == 0 ? [] : other.Entries(theirs), names < Count);
    }

    /// <returns>How long the start of every path in this folder is.</returns>
    private int Join(Span<char> path, string folder)
    {
        _prefix.CopyTo(path);
        var inside = folder.AsSpan().TrimStart('/');
        inside.CopyTo(path[_prefix.Length..]);
        return _prefix.Length + inside.Length;
    }

    private SafeFileHandle Open()
    {
        var file = File.OpenHandle(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
        if (RandomAccess.GetLength(file) == _fileLength) return file;
        file.Dispose();
        throw new IOException("Another file by now.");
    }

    /// <summary>Where the files are and how big they are. Only those that matter are looked up, so the records need not be kept.</summary>
    private List<(string Path, PakEntry Entry)> Entries(List<(string Path, int At)> found)
    {
        var result = new List<(string, PakEntry)>(found.Count);
        using var file = Open();
        Span<byte> packed = stackalloc byte[RecordLength];
        // The .uasset and the .uexp each find both.
        foreach (var (path, at) in found.DistinctBy(f => f.At))
        {
            var location = _locations[at];
            if (location < 0)
            {
                var record = -(location + 1);
                if (record < Records.Length && !Records[record].Deleted) result.Add((path, Records[record].Entry));
                continue;
            }
            var length = Math.Clamp(PackedLength - location, 0, RecordLength);
            var read = length == 0 ? 0 : RandomAccess.Read(file, packed[..length], PackedStart + location);
            result.Add((path, PakIndexParser.Unpack(packed[..read], 0, DataEnd)));
        }
        return result;
    }

    /// <summary>Whether the kept names are found by their hashes. When not, they are made in a way that is not known here, and finding nothing would mean nothing.</summary>
    public bool IsUnderstood(RegionReader reader)
    {
        const int enough = 64;
        reader.SetRegion(NamesStart, NamesLength);
        if (!reader.TryReadInt32(out var folders)) return true;
        var seen = 0;
        for (var f = 0; f < folders && seen < enough; f++)
        {
            if (!reader.TryReadString(PakIndexParser.MaxNameLength, out var folder) || !reader.TryReadInt32(out var count)) return false;
            var state = Step(_start, folder.AsSpan().TrimStart('/'));
            for (var i = 0; i < count; i++)
            {
                if (!reader.TryReadString(PakIndexParser.MaxNameLength, out var name) || !reader.TryReadInt32(out var location)) return false;
                if (seen >= enough || location == int.MinValue) continue;
                seen++;
                if (Find(Step(state, name)) < 0) return false;
            }
        }
        return true;
    }
}
