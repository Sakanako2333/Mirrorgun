using System.Buffers;
using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using RonMods.Contracts;

namespace RonMods.Paks;

/// <summary>
/// Reads the footer and the index of a pak (format versions 1 to 12) and returns the file names.
/// Layout knowledge comes from the public readers repak and CUE4Parse; nothing here touches file data. Where a file is and how big it is
/// comes along; when that cannot be understood the names still count.
/// </summary>
internal static class PakIndexParser
{
    private const uint Magic = 0x5A6F12E1;
    private const int HashLength = 20;
    internal const int WindowLength = 128 * 1024;

    /// <summary>Enough for every known footer, with room to recognise a longer one from a newer engine.</summary>
    private const int TailLength = 512;

    // Limits that no real pak comes near. They keep a crafted file from costing much time or memory.
    internal const int MaxNameLength = 4096;
    internal const int MaxFiles = 1_000_000;
    /// <summary>Of files without names. They take a tenth of the memory.</summary>
    internal const int MaxHashes = 8_000_000;
    internal const long MaxNameCharsTotal = 100_000_000;
    internal const long MaxIndexBytes = 256L * 1024 * 1024;

    /// <summary>Of the packed records. A bigger list is skipped: then only the names are known.</summary>
    private const int MaxPackedBytes = 64 * 1024 * 1024;

    private const int LastSupportedVersion = 12;
    private const int FirstPathHashVersion = 10;
    /// <summary>Unreal 5.3, and so the game. Version 10 hashes paths in another way.</summary>
    private const int PathHashFixedVersion = 11;
    /// <summary>Written by Unreal 5.7 and later. The names of files are stored in another way, those of folders and everything else as before.</summary>
    private const int FirstUtf8NamesVersion = 12;

    /// <summary>Where the magic number sits, counted from the end of the file, for each footer shape.</summary>
    private static readonly FooterLayout[] Layouts =
    [
        new(204, FooterKind.FiveCompressionNames),
        new(205, FooterKind.FrozenFlag),
        new(172, FooterKind.FourCompressionNames),
        new(44, FooterKind.Plain),
    ];

    public static PakInfo Parse(string filePath, SafeFileHandle file, CancellationToken ct)
    {
        var window = ArrayPool<byte>.Shared.Rent(WindowLength);
        try
        {
            return Parse(filePath, file, new RegionReader(file, window), ct);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(window);
        }
    }

    private static PakInfo Parse(string filePath, SafeFileHandle file, RegionReader reader, CancellationToken ct)
    {
        var fileLength = RandomAccess.GetLength(file);
        var tailLength = (int)Math.Min(fileLength, TailLength);
        reader.SetRegion(fileLength - tailLength, tailLength);
        if (!reader.TryRead(tailLength, out var tail)) return Fail(filePath, PakReadStatus.Damaged, 0, PakMessages.CannotRead);

        Span<byte> indexHash = stackalloc byte[HashLength];
        switch (FindFooter(tail, indexHash, out var footer))
        {
            case FooterSearch.NotFound:
                return Fail(filePath, PakReadStatus.NotAPak, 0, PakMessages.NotAPak);
            case FooterSearch.UnknownShape:
                return Fail(filePath, PakReadStatus.UnsupportedVersion, footer.Version, PakMessages.UnknownVersion(footer.Version));
        }

        if (footer.Version > LastSupportedVersion)
            return Fail(filePath, PakReadStatus.UnsupportedVersion, footer.Version, PakMessages.UnknownVersion(footer.Version));

        var dataEnd = fileLength - footer.Length;
        if (dataEnd < 0 || !IsInside(footer.IndexOffset, footer.IndexSize, dataEnd))
            return Fail(filePath, PakReadStatus.Damaged, footer.Version, PakMessages.Damaged);
        if (footer.EncryptedIndex)
            return Fail(filePath, PakReadStatus.EncryptedIndex, footer.Version, PakMessages.Encrypted);
        if (footer.FrozenIndex)
            return Fail(filePath, PakReadStatus.UnsupportedVersion, footer.Version, PakMessages.FrozenIndex);
        if (footer.IndexSize > MaxIndexBytes)
            return Fail(filePath, PakReadStatus.UnsupportedVersion, footer.Version, PakMessages.TooLarge);

        reader.SetRegion(footer.IndexOffset, footer.IndexSize);
        if (!reader.RegionMatchesSha1(indexHash, ct))
            return Fail(filePath, PakReadStatus.Damaged, footer.Version, PakMessages.HashMismatch);
        if (!reader.TryReadString(MaxNameLength, out var mountPoint) || !reader.TryReadInt32(out var count) || count < 0)
            return Fail(filePath, PakReadStatus.Damaged, footer.Version, PakMessages.Damaged);

        var names = new NameList(mountPoint, count);
        var outcome = footer.Version >= FirstPathHashVersion
            ? ReadDirectoryIndex(reader, footer, dataEnd, names, ct)
            : ReadLegacyIndex(reader, footer, count, dataEnd, names, ct);

        return outcome switch
        {
            Outcome.Ok => new PakInfo(filePath, PakReadStatus.Ok, footer.Version, mountPoint, names.Paths, null) { Entries = names.Entries },
            Outcome.NoFileNames when ReadHashes(filePath, reader, footer, dataEnd, mountPoint, fileLength, ct) is { } hashes =>
                new PakInfo(filePath, PakReadStatus.Ok, footer.Version, mountPoint, [], null) { Hashes = hashes },
            Outcome.NoFileNames => Fail(filePath, PakReadStatus.UnsupportedVersion, footer.Version, PakMessages.NoFileNames),
            Outcome.TooLarge => Fail(filePath, PakReadStatus.UnsupportedVersion, footer.Version, PakMessages.TooLarge),
            _ => Fail(filePath, PakReadStatus.Damaged, footer.Version, PakMessages.Damaged),
        };
    }

    public static PakInfo Fail(string filePath, PakReadStatus status, int version, string error) =>
        new(filePath, status, version, string.Empty, [], error);

    private static FooterSearch FindFooter(ReadOnlySpan<byte> tail, Span<byte> indexHash, out Footer footer)
    {
        footer = default;
        foreach (var layout in Layouts)
        {
            var at = tail.Length - layout.MagicFromEnd;
            if (at < 0 || BinaryPrimitives.ReadUInt32LittleEndian(tail[at..]) != Magic) continue;
            var version = BinaryPrimitives.ReadInt32LittleEndian(tail[(at + 4)..]);
            if (!layout.Holds(version)) continue;

            // In front of the magic: the encrypted-index flag since version 4, a key id before that since version 7.
            var lead = version >= 7 ? 17 : version >= 4 ? 1 : 0;
            if (at < lead) continue;

            tail.Slice(at + 24, HashLength).CopyTo(indexHash);
            footer = new Footer(
                version,
                layout.MagicFromEnd + lead,
                BinaryPrimitives.ReadInt64LittleEndian(tail[(at + 8)..]),
                BinaryPrimitives.ReadInt64LittleEndian(tail[(at + 16)..]),
                EncryptedIndex: version >= 4 && tail[at - 1] != 0,
                FrozenIndex: layout.Kind == FooterKind.FrozenFlag && tail[at + 44] != 0,
                ByteCompressionIndex: layout.Kind == FooterKind.FourCompressionNames);
            return FooterSearch.Found;
        }

        // A newer engine may have grown the footer. Say which version it is instead of calling it "not a pak".
        Span<byte> magic = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(magic, Magic);
        var last = tail.LastIndexOf(magic);
        if (last >= 0 && last + 8 <= tail.Length)
        {
            var version = BinaryPrimitives.ReadInt32LittleEndian(tail[(last + 4)..]);
            if (version is >= 1 and <= 10_000)
            {
                footer = footer with { Version = version };
                return FooterSearch.UnknownShape;
            }
        }

        return FooterSearch.NotFound;
    }

    /// <summary>Versions 1 to 9: one list of "name + entry record".</summary>
    private static Outcome ReadLegacyIndex(RegionReader reader, Footer footer, int count, long dataEnd, NameList names, CancellationToken ct)
    {
        // The smallest name plus the smallest record of any version is larger than this.
        const int minBytesPerFile = 50;
        if (count > reader.Remaining / minBytesPerFile) return Outcome.Damaged;
        if (count > MaxFiles) return Outcome.TooLarge;

        for (var i = 0; i < count; i++)
        {
            if ((i & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
            if (!reader.TryReadString(MaxNameLength, out var name) || name.Length == 0) return Outcome.Damaged;
            if (!TryReadEntry(reader, footer.Version, footer.ByteCompressionIndex, dataEnd, out var deleted, out var entry)) return Outcome.Damaged;
            // A delete record hides the file in older paks of a patch chain; it is not a file of this pak.
            if (deleted) continue;
            var added = names.Add(null, name, entry);
            if (added != Outcome.Ok) return added;
        }

        return Outcome.Ok;
    }

    /// <summary>
    /// Versions 10 and later: the primary index only points to a separate "full directory index" that lists
    /// folders and file names, and for each file the place of its packed record. The path-hash index is not needed.
    /// </summary>
    private static Outcome ReadDirectoryIndex(RegionReader reader, Footer footer, long dataEnd, NameList names, CancellationToken ct)
    {
        if (!reader.TrySkip(8)) return Outcome.Damaged;
        if (!TryReadFlag(reader, out var hasPathHashIndex)) return Outcome.Damaged;
        if (hasPathHashIndex && !reader.TrySkip(8 + 8 + HashLength)) return Outcome.Damaged;
        if (!TryReadFlag(reader, out var hasDirectoryIndex)) return Outcome.Damaged;
        if (!hasDirectoryIndex) return Outcome.NoFileNames;
        if (!reader.TryReadInt64(out var offset) || !reader.TryReadInt64(out var size) || !reader.TrySkip(HashLength)) return Outcome.Damaged;

        // The rest of the primary index: the packed records and the few records that could not be
        // packed. Delete records are always among the latter, and the directory refers to them by index.
        if (!reader.TryReadInt32(out var packedSize) || packedSize < 0 || packedSize > reader.Remaining || !reader.TryReadAll(packedSize <= MaxPackedBytes ? packedSize : 0, out var packed) || !reader.TrySkip(packedSize - packed.Length)) return Outcome.Damaged;
        const int minBytesPerRecord = 53;
        if (!reader.TryReadInt32(out var recordCount) || recordCount < 0 || recordCount > reader.Remaining / minBytesPerRecord) return Outcome.Damaged;
        if (recordCount > MaxFiles) return Outcome.TooLarge;
        var records = recordCount == 0 ? [] : new (bool Deleted, PakEntry Entry)[recordCount];
        for (var i = 0; i < recordCount; i++)
        {
            if ((i & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
            if (!TryReadEntry(reader, footer.Version, false, dataEnd, out records[i].Deleted, out records[i].Entry)) return Outcome.Damaged;
        }

        if (!IsInside(offset, size, dataEnd)) return Outcome.Damaged;
        if (size > MaxIndexBytes) return Outcome.TooLarge;

        // The stored hash of this block is not checked. A game started normally finds files through the path-hash
        // index and never reads this block, so a wrong hash here does not stop the pak from working; every read
        // below is bounded either way.
        reader.SetRegion(offset, size);

        const int minBytesPerFolder = 8;
        var isUtf8 = footer.Version >= FirstUtf8NamesVersion;
        // The length, one letter with its terminator if there is one, and the location.
        var minBytesPerFile = isUtf8 ? 9 : 10;
        if (!reader.TryReadInt32(out var folderCount) || folderCount < 0 || folderCount > reader.Remaining / minBytesPerFolder) return Outcome.Damaged;
        for (var f = 0; f < folderCount; f++)
        {
            ct.ThrowIfCancellationRequested();
            if (!reader.TryReadString(MaxNameLength, out var folder)) return Outcome.Damaged;
            if (!reader.TryReadInt32(out var fileCount) || fileCount < 0 || fileCount > reader.Remaining / minBytesPerFile) return Outcome.Damaged;

            names.EnterFolder(folder);
            for (var i = 0; i < fileCount; i++)
            {
                if (!(isUtf8 ? reader.TryReadUtf8(MaxNameLength, out var name) : reader.TryReadString(MaxNameLength, out name)) || name.Length == 0 || !reader.TryReadInt32(out var location)) return Outcome.Damaged;
                // Negative: record number -(location + 1) in the unpacked list. int.MinValue means "no file".
                if (location == int.MinValue) continue;
                PakEntry entry;
                if (location < 0)
                {
                    var record = -(location + 1);
                    if (record >= records.Length) return Outcome.Damaged;
                    // See ReadLegacyIndex.
                    if (records[record].Deleted) continue;
                    entry = records[record].Entry;
                }
                else entry = Unpack(packed, location, dataEnd);

                var added = names.Add(folder, name, entry);
                if (added != Outcome.Ok) return added;
            }
        }

        return Outcome.Ok;
    }

    /// <summary>
    /// Of a pak without the directory index: the path-hash index, which is a list of hashes with their locations, and behind it the names of those
    /// files that are kept for the game to list them. Null when that is not there either, or cannot be understood.
    /// </summary>
    private static HashedPak? ReadHashes(string filePath, RegionReader reader, Footer footer, long dataEnd, string mountPoint, long fileLength, CancellationToken ct)
    {
        // Before, another hash was used, and nobody has seen how later ones do it.
        if (footer.Version != PathHashFixedVersion) return null;
        reader.SetRegion(footer.IndexOffset, footer.IndexSize);
        if (!reader.TryReadString(MaxNameLength, out _) || !reader.TrySkip(4) || !reader.TryReadInt64(out var seed) || !TryReadFlag(reader, out var hasHashes) || !hasHashes) return null;
        if (!reader.TryReadInt64(out var offset) || !reader.TryReadInt64(out var size) || !reader.TrySkip(HashLength) || !TryReadFlag(reader, out var hasDirectoryIndex) || hasDirectoryIndex) return null;
        if (!reader.TryReadInt32(out var packedLength) || packedLength < 0 || packedLength > reader.Remaining) return null;
        var packedStart = reader.Position;
        if (!reader.TrySkip(packedLength) || !TryReadRecords(reader, footer, dataEnd, out var records, ct) || !IsInside(offset, size, dataEnd) || size > MaxIndexBytes) return null;

        const int bytesPerHash = 12;
        reader.SetRegion(offset, size);
        if (!reader.TryReadInt32(out var count) || count < 0 || count > MaxHashes || count > reader.Remaining / bytesPerHash) return null;
        var hashes = new ulong[count];
        var locations = new int[count];
        var used = 0;
        for (var i = 0; i < count; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            if (!reader.TryRead(bytesPerHash, out var pair)) return null;
            var location = BinaryPrimitives.ReadInt32LittleEndian(pair[8..]);
            // As in ReadDirectoryIndex.
            if (location == int.MinValue || (location < 0 && (-(location + 1) >= records.Length || records[-(location + 1)].Deleted))) continue;
            (hashes[used], locations[used++]) = (BinaryPrimitives.ReadUInt64LittleEndian(pair), location);
        }
        if (used < count)
        {
            Array.Resize(ref hashes, used);
            Array.Resize(ref locations, used);
        }
        var pak = new HashedPak(filePath, fileLength, unchecked((ulong)seed), PakPath.NormalizeFolder(mountPoint), hashes, locations)
        {
            PackedStart = packedStart, PackedLength = packedLength, Records = records, DataEnd = dataEnd, NamesStart = reader.Position, NamesLength = reader.Remaining,
        };
        return pak.IsUnderstood(reader) ? pak : null;
    }

    /// <summary>The records that could not be packed.</summary>
    private static bool TryReadRecords(RegionReader reader, Footer footer, long dataEnd, out (bool Deleted, PakEntry Entry)[] records, CancellationToken ct)
    {
        records = [];
        const int minBytesPerRecord = 53;
        if (!reader.TryReadInt32(out var count) || count < 0 || count > reader.Remaining / minBytesPerRecord || count > MaxFiles) return false;
        records = count == 0 ? [] : new (bool Deleted, PakEntry Entry)[count];
        for (var i = 0; i < count; i++)
        {
            if ((i & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
            if (!TryReadEntry(reader, footer.Version, false, dataEnd, out records[i].Deleted, out records[i].Entry)) return false;
        }
        return true;
    }

    /// <summary>
    /// Reads one entry record: offset, sizes, compression method, (timestamp in version 1), hash, then since
    /// version 3 the compression blocks, a flags byte and the block size.
    /// </summary>
    private static bool TryReadEntry(RegionReader reader, int version, bool byteCompressionIndex, long dataEnd, out bool deleted, out PakEntry entry)
    {
        (deleted, entry) = (false, PakEntry.Unknown);
        var fixedPart = 8 + 8 + 8 + (byteCompressionIndex ? 1 : 4) + (version == 1 ? 8 : 0) + HashLength;
        if (!reader.TryRead(fixedPart, out var record)) return false;
        entry = Entry(BinaryPrimitives.ReadInt64LittleEndian(record), BinaryPrimitives.ReadInt64LittleEndian(record[16..]), false, dataEnd);
        if (version < 3) return true;

        var compressed = byteCompressionIndex ? record[24] != 0 : BinaryPrimitives.ReadInt32LittleEndian(record[24..]) != 0;
        if (compressed && (!reader.TryReadInt32(out var blocks) || blocks < 0 || !reader.TrySkip(blocks * 16L))) return false;
        if (!reader.TryRead(1 + 4, out var flagsAndBlockSize)) return false;
        deleted = version >= 6 && (flagsAndBlockSize[0] & 0x02) != 0;
        entry = entry with { Encrypted = (flagsAndBlockSize[0] & 0x01) != 0 };
        return true;
    }

    /// <summary>
    /// The packed form of a record: 32 bits that say how the rest is written, the block size when it is an odd one, offset and size with 4 or 8 bytes
    /// each. What follows is not needed.
    /// </summary>
    internal static PakEntry Unpack(ReadOnlySpan<byte> packed, int at, long dataEnd)
    {
        if (at > packed.Length - 4) return PakEntry.Unknown;
        var bits = BinaryPrimitives.ReadUInt32LittleEndian(packed[at..]);
        var rest = packed[(at + 4)..];
        if ((bits & 0x3F) == 0x3F)
        {
            if (rest.Length < 4) return PakEntry.Unknown;
            rest = rest[4..];
        }

        return TryTake(ref rest, (bits & 0x8000_0000) != 0, out var offset) && TryTake(ref rest, (bits & 0x4000_0000) != 0, out var size)
            ? Entry(offset, size, (bits & 0x0040_0000) != 0, dataEnd) : PakEntry.Unknown;

        static bool TryTake(ref ReadOnlySpan<byte> from, bool isShort, out long value)
        {
            var length = isShort ? 4 : 8;
            value = 0;
            if (from.Length < length) return false;
            value = isShort ? BinaryPrimitives.ReadUInt32LittleEndian(from) : BinaryPrimitives.ReadInt64LittleEndian(from);
            from = from[length..];
            return true;
        }
    }

    private static PakEntry Entry(long offset, long size, bool encrypted, long dataEnd) =>
        offset >= 0 && offset < dataEnd && size >= 0 ? new PakEntry(offset, size, encrypted) : PakEntry.Unknown;

    /// <summary>
    /// The record in front of the data of a file: like the one in an index before version 10, only that the offset in it is 0. It has the hash
    /// of the data, which newer indexes do not.
    /// </summary>
    public static Dictionary<long, PakMark> ReadMarks(SafeFileHandle file, IReadOnlyCollection<long> offsets, CancellationToken ct)
    {
        var marks = new Dictionary<long, PakMark>(offsets.Count);
        var fileLength = RandomAccess.GetLength(file);
        var tail = new byte[(int)Math.Min(fileLength, TailLength)];
        if (!ReadAt(file, fileLength - tail.Length, tail)) return marks;
        Span<byte> indexHash = stackalloc byte[HashLength];
        if (FindFooter(tail, indexHash, out var footer) != FooterSearch.Found || footer.Version > LastSupportedVersion) return marks;

        var fixedPart = 8 + 8 + 8 + (footer.ByteCompressionIndex ? 1 : 4) + (footer.Version == 1 ? 8 : 0) + HashLength;
        Span<byte> record = stackalloc byte[fixedPart];
        // In the order of the file: on a hard disk everything else takes many times as long.
        foreach (var offset in offsets.Order())
        {
            ct.ThrowIfCancellationRequested();
            if (offset < 0 || offset > fileLength - footer.Length - fixedPart || !ReadAt(file, offset, record)) continue;
            var method = footer.ByteCompressionIndex ? record[24] : BinaryPrimitives.ReadInt32LittleEndian(record[24..]);
            var hash = record[^HashLength..];
            var (packedSize, size) = (BinaryPrimitives.ReadInt64LittleEndian(record[8..]), BinaryPrimitives.ReadInt64LittleEndian(record[16..]));
            var name = NameOfMethod(tail, footer, method);
            // Whatever is no record of a file that can be there says nothing about one.
            var isSound = name is not null && size >= 0 && packedSize >= 0 && packedSize <= fileLength - footer.Length - fixedPart - offset && (method != 0 || packedSize == size)
                && hash.IndexOfAnyExcept((byte)0) >= 0;
            marks[offset] = new PakMark(size, packedSize, name ?? string.Empty, isSound ? Convert.ToHexStringLower(hash) : null);
        }

        return marks;
    }

    /// <summary>Since version 8 the number is a place in the list of names at the end of the file. Null when there is no such place.</summary>
    private static string? NameOfMethod(ReadOnlySpan<byte> tail, Footer footer, int method)
    {
        if (method == 0) return string.Empty;
        if (footer.Version < 8) return method > 0 ? $"#{method}" : null;
        const int nameLength = 32;
        var count = footer.ByteCompressionIndex ? 4 : 5;
        if (method < 0 || method > count) return null;
        var name = tail.Slice(tail.Length - ((count - method + 1) * nameLength), nameLength);
        var end = name.IndexOf((byte)0);
        return end <= 0 ? null : System.Text.Encoding.ASCII.GetString(name[..end]).ToLowerInvariant();
    }

    private static bool ReadAt(SafeFileHandle file, long offset, Span<byte> into)
    {
        while (into.Length > 0)
        {
            var read = RandomAccess.Read(file, into, offset);
            if (read <= 0) return false;
            into = into[read..];
            offset += read;
        }

        return true;
    }

    private static bool TryReadFlag(RegionReader reader, out bool value)
    {
        value = false;
        if (!reader.TryReadInt32(out var raw) || raw is not (0 or 1)) return false;
        value = raw == 1;
        return true;
    }

    private static bool IsInside(long offset, long size, long end) => offset >= 0 && size > 0 && offset <= end && size <= end - offset;

    private enum FooterSearch { NotFound, UnknownShape, Found }

    private enum FooterKind { Plain, FourCompressionNames, FiveCompressionNames, FrozenFlag }

    private enum Outcome { Ok, Damaged, NoFileNames, TooLarge }

    private readonly record struct FooterLayout(int MagicFromEnd, FooterKind Kind)
    {
        /// <summary>Which versions were written with this footer shape. Version 8 exists in two shapes.</summary>
        public bool Holds(int version) => Kind switch
        {
            FooterKind.Plain => version is >= 1 and <= 7,
            FooterKind.FourCompressionNames => version == 8,
            FooterKind.FrozenFlag => version == 9,
            _ => version == 8 || version >= FirstPathHashVersion,
        };
    }

    /// <param name="Length">Bytes from the start of the footer to the end of the file.</param>
    /// <param name="ByteCompressionIndex">The 4.22 variant of version 8 stores the compression method in one byte.</param>
    private readonly record struct Footer(int Version, int Length, long IndexOffset, long IndexSize, bool EncryptedIndex, bool FrozenIndex, bool ByteCompressionIndex);

    /// <summary>Collects the normalised paths and enforces the totals.</summary>
    private sealed class NameList(string mountPoint, int expectedCount)
    {
        private readonly List<string> _paths = new(Math.Clamp(expectedCount, 0, 65_536));
        private string? _prefix;
        private string? _prefixFolder;
        private long _chars;

        public IReadOnlyList<string> Paths => _paths;
        public List<PakEntry> Entries { get; } = new(Math.Clamp(expectedCount, 0, 65_536));

        public void EnterFolder(string folder)
        {
            _prefix = null;
            _prefixFolder = folder;
        }

        public Outcome Add(string? folder, string name, PakEntry entry)
        {
            string path;
            if (PakPath.IsClean(name))
            {
                _prefix ??= PakPath.NormalizeFolder(_prefixFolder is null ? mountPoint : mountPoint + "/" + _prefixFolder);
                path = _prefix + name;
            }
            else
            {
                path = PakPath.Normalize(folder is null ? mountPoint + "/" + name : mountPoint + "/" + folder + "/" + name);
                if (path.Length == 0) return Outcome.Damaged;
            }

            _chars += path.Length;
            if (_paths.Count >= MaxFiles || _chars > MaxNameCharsTotal) return Outcome.TooLarge;
            _paths.Add(path);
            Entries.Add(entry);
            return Outcome.Ok;
        }
    }
}
