using System.Buffers;
using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using RonMods.Contracts;

namespace RonMods.Paks;

/// <summary>
/// Reads the footer and the index of a pak (format versions 1 to 12) and returns the file names.
/// Layout knowledge comes from the public readers repak and CUE4Parse; nothing here touches file data.
/// </summary>
internal static class PakIndexParser
{
    private const uint Magic = 0x5A6F12E1;
    private const int HashLength = 20;
    private const int WindowLength = 128 * 1024;

    /// <summary>Enough for every known footer, with room to recognise a longer one from a newer engine.</summary>
    private const int TailLength = 512;

    // Limits that no real pak comes near. They keep a crafted file from costing much time or memory.
    internal const int MaxNameLength = 4096;
    internal const int MaxFiles = 1_000_000;
    internal const long MaxNameCharsTotal = 100_000_000;
    internal const long MaxIndexBytes = 256L * 1024 * 1024;

    private const int LastSupportedVersion = 12;
    private const int FirstPathHashVersion = 10;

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
            : ReadLegacyIndex(reader, footer, count, names, ct);

        return outcome switch
        {
            Outcome.Ok => new PakInfo(filePath, PakReadStatus.Ok, footer.Version, mountPoint, names.Paths, null),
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

    /// <summary>Versions 1 to 9: one list of "name + entry record". The records are skipped, only their size matters.</summary>
    private static Outcome ReadLegacyIndex(RegionReader reader, Footer footer, int count, NameList names, CancellationToken ct)
    {
        // The smallest name plus the smallest record of any version is larger than this.
        const int minBytesPerFile = 50;
        if (count > reader.Remaining / minBytesPerFile) return Outcome.Damaged;
        if (count > MaxFiles) return Outcome.TooLarge;

        for (var i = 0; i < count; i++)
        {
            if ((i & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
            if (!reader.TryReadString(MaxNameLength, out var name) || name.Length == 0) return Outcome.Damaged;
            if (!TrySkipEntry(reader, footer.Version, footer.ByteCompressionIndex, out var deleted)) return Outcome.Damaged;
            // A delete record hides the file in older paks of a patch chain; it is not a file of this pak.
            if (deleted) continue;
            var added = names.Add(null, name);
            if (added != Outcome.Ok) return added;
        }

        return Outcome.Ok;
    }

    /// <summary>
    /// Versions 10 and later: the primary index only points to a separate "full directory index" that lists
    /// folders and file names. The packed entry records and the path-hash index are not needed.
    /// </summary>
    private static Outcome ReadDirectoryIndex(RegionReader reader, Footer footer, long dataEnd, NameList names, CancellationToken ct)
    {
        if (!reader.TrySkip(8)) return Outcome.Damaged;
        if (!TryReadFlag(reader, out var hasPathHashIndex)) return Outcome.Damaged;
        if (hasPathHashIndex && !reader.TrySkip(8 + 8 + HashLength)) return Outcome.Damaged;
        if (!TryReadFlag(reader, out var hasDirectoryIndex)) return Outcome.Damaged;
        if (!hasDirectoryIndex) return Outcome.NoFileNames;
        if (!reader.TryReadInt64(out var offset) || !reader.TryReadInt64(out var size) || !reader.TrySkip(HashLength)) return Outcome.Damaged;

        // The rest of the primary index: the packed records (skipped) and the few records that could not be
        // packed. Delete records are always among the latter, and the directory refers to them by index.
        if (!reader.TryReadInt32(out var packedSize) || !reader.TrySkip(packedSize)) return Outcome.Damaged;
        const int minBytesPerRecord = 53;
        if (!reader.TryReadInt32(out var recordCount) || recordCount < 0 || recordCount > reader.Remaining / minBytesPerRecord) return Outcome.Damaged;
        if (recordCount > MaxFiles) return Outcome.TooLarge;
        var deletedRecords = recordCount == 0 ? [] : new bool[recordCount];
        for (var i = 0; i < recordCount; i++)
        {
            if ((i & 0xFFF) == 0) ct.ThrowIfCancellationRequested();
            if (!TrySkipEntry(reader, footer.Version, false, out deletedRecords[i])) return Outcome.Damaged;
        }

        if (!IsInside(offset, size, dataEnd)) return Outcome.Damaged;
        if (size > MaxIndexBytes) return Outcome.TooLarge;

        // The stored hash of this block is not checked. A game started normally finds files through the path-hash
        // index and never reads this block, so a wrong hash here does not stop the pak from working; every read
        // below is bounded either way.
        reader.SetRegion(offset, size);

        const int minBytesPerFolder = 8;
        const int minBytesPerFile = 10;
        if (!reader.TryReadInt32(out var folderCount) || folderCount < 0 || folderCount > reader.Remaining / minBytesPerFolder) return Outcome.Damaged;
        for (var f = 0; f < folderCount; f++)
        {
            ct.ThrowIfCancellationRequested();
            if (!reader.TryReadString(MaxNameLength, out var folder)) return Outcome.Damaged;
            if (!reader.TryReadInt32(out var fileCount) || fileCount < 0 || fileCount > reader.Remaining / minBytesPerFile) return Outcome.Damaged;

            names.EnterFolder(folder);
            for (var i = 0; i < fileCount; i++)
            {
                if (!reader.TryReadString(MaxNameLength, out var name) || name.Length == 0 || !reader.TryReadInt32(out var location)) return Outcome.Damaged;
                // Negative: record number -(location + 1) in the unpacked list. int.MinValue means "no file".
                if (location == int.MinValue) continue;
                if (location < 0)
                {
                    var record = -(location + 1);
                    if (record >= deletedRecords.Length) return Outcome.Damaged;
                    // See ReadLegacyIndex.
                    if (deletedRecords[record]) continue;
                }

                var added = names.Add(folder, name);
                if (added != Outcome.Ok) return added;
            }
        }

        return Outcome.Ok;
    }

    /// <summary>
    /// Steps over one entry record: offset, sizes, compression method, (timestamp in version 1), hash, then since
    /// version 3 the compression blocks, a flags byte and the block size.
    /// </summary>
    private static bool TrySkipEntry(RegionReader reader, int version, bool byteCompressionIndex, out bool deleted)
    {
        deleted = false;
        var fixedPart = 8 + 8 + 8 + (byteCompressionIndex ? 1 : 4) + (version == 1 ? 8 : 0) + HashLength;
        if (!reader.TryRead(fixedPart, out var record)) return false;
        if (version < 3) return true;

        var compressed = byteCompressionIndex ? record[24] != 0 : BinaryPrimitives.ReadInt32LittleEndian(record[24..]) != 0;
        if (compressed && (!reader.TryReadInt32(out var blocks) || blocks < 0 || !reader.TrySkip(blocks * 16L))) return false;
        if (!reader.TryRead(1 + 4, out var flagsAndBlockSize)) return false;
        deleted = version >= 6 && (flagsAndBlockSize[0] & 0x02) != 0;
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

        public void EnterFolder(string folder)
        {
            _prefix = null;
            _prefixFolder = folder;
        }

        public Outcome Add(string? folder, string name)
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
            return Outcome.Ok;
        }
    }
}
