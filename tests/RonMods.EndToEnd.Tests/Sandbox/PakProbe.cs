using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>What <see cref="PakProbe"/> found in a pak.</summary>
/// <param name="Files">Path relative to the mount point, with the stored data unpacked.</param>
internal sealed record ProbedPak(int Version, string MountPoint, IReadOnlyDictionary<string, byte[]> Files)
{
    /// <summary>Mount point + path with the leading "../../../" removed: the form the contracts use for asset paths.</summary>
    public IReadOnlyList<string> AssetPaths => [.. Files.Keys.Select(path => PakProbe.Normalise(MountPoint + path)).Order(StringComparer.Ordinal)];
}

/// <summary>
/// Reads a pak back the long way round (footer, hashes, every index, every record) and fails loudly on the first thing
/// that does not add up. It exists to check <see cref="PakWriter"/>; the product has its own reader.
/// </summary>
internal static class PakProbe
{
    public static string Normalise(string virtualPath)
    {
        var path = virtualPath.Replace('\\', '/');
        while (path.StartsWith("../", StringComparison.Ordinal)) path = path[3..];
        return path.TrimStart('/');
    }

    public static ProbedPak Read(byte[] pak)
    {
        if (pak.Length < PakWriter.FooterSize) throw new InvalidDataException("Shorter than a footer.");
        var footer = new BinaryReader(new MemoryStream(pak, pak.Length - PakWriter.FooterSize, PakWriter.FooterSize));
        footer.ReadBytes(16);
        if (footer.ReadByte() != 0) throw new InvalidDataException("Index is marked as encrypted.");
        if (footer.ReadUInt32() != PakWriter.Magic) throw new InvalidDataException("Magic number is wrong.");
        var version = footer.ReadInt32();
        var indexOffset = footer.ReadInt64();
        var indexSize = footer.ReadInt64();
        var indexHash = footer.ReadBytes(20);
        var methods = Enumerable.Range(0, 5).Select(_ => Encoding.ASCII.GetString(footer.ReadBytes(32)).TrimEnd('\0')).ToArray();

        var primaryBytes = Slice(pak, indexOffset, indexSize);
        if (!SHA1.HashData(primaryBytes).AsSpan().SequenceEqual(indexHash)) throw new InvalidDataException("Primary index hash is wrong.");
        var primary = new BinaryReader(new MemoryStream(primaryBytes));
        var mountPoint = ReadFString(primary);
        var count = primary.ReadInt32();
        var seed = primary.ReadUInt64();
        var pathHashes = ReadSecondary(primary, pak, "path hash index");
        var directories = ReadSecondary(primary, pak, "full directory index");
        var encoded = primary.ReadBytes(primary.ReadInt32());
        if (primary.ReadInt32() != 0) throw new InvalidDataException("Unexpected entries outside the encoded block.");
        if (primary.BaseStream.Position != primaryBytes.Length) throw new InvalidDataException("Primary index has trailing bytes.");
        if (pathHashes is null || directories is null) throw new InvalidDataException("A secondary index is missing.");

        var hashToLocation = new Dictionary<ulong, int>();
        var hashReader = new BinaryReader(new MemoryStream(pathHashes));
        for (var i = hashReader.ReadInt32(); i > 0; i--) hashToLocation.Add(hashReader.ReadUInt64(), hashReader.ReadInt32());
        if (hashReader.ReadInt32() != 0) throw new InvalidDataException("Pruned directory index should be empty.");

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var directoryReader = new BinaryReader(new MemoryStream(directories));
        for (var d = directoryReader.ReadInt32(); d > 0; d--)
        {
            var directory = ReadFString(directoryReader);
            if (!directory.EndsWith('/')) throw new InvalidDataException($"Directory '{directory}' does not end with '/'.");
            for (var f = directoryReader.ReadInt32(); f > 0; f--)
            {
                var name = ReadFString(directoryReader);
                var location = directoryReader.ReadInt32();
                var path = (directory == "/" ? "" : directory) + name;
                if (!hashToLocation.TryGetValue(PakWriter.PathHash(path, seed), out var hashed) || hashed != location)
                    throw new InvalidDataException($"Path hash index disagrees with the directory index for '{path}'.");
                files.Add(path, ReadFile(pak, encoded, location, methods));
            }
        }
        if (files.Count != count) throw new InvalidDataException($"Index announces {count} files, directory index lists {files.Count}.");
        return new ProbedPak(version, mountPoint, files);
    }

    private static byte[]? ReadSecondary(BinaryReader primary, byte[] pak, string what)
    {
        if (primary.ReadInt32() == 0) return null;
        var offset = primary.ReadInt64();
        var size = primary.ReadInt64();
        var hash = primary.ReadBytes(20);
        var bytes = Slice(pak, offset, size);
        if (!SHA1.HashData(bytes).AsSpan().SequenceEqual(hash)) throw new InvalidDataException($"Hash of the {what} is wrong.");
        return bytes;
    }

    private static byte[] ReadFile(byte[] pak, byte[] encoded, int location, string[] methods)
    {
        var entry = new BinaryReader(new MemoryStream(encoded, location, encoded.Length - location));
        var flags = entry.ReadUInt32();
        var method = (int)((flags >> 23) & 0x3F);
        var blockCount = (int)((flags >> 6) & 0xFFFF);
        if ((flags & (1u << 22)) != 0) throw new InvalidDataException("Entry is encrypted.");
        if ((flags & 0x3F) == 0x3F) entry.ReadUInt32();
        var offset = (flags & (1u << 31)) != 0 ? entry.ReadUInt32() : entry.ReadInt64();
        var uncompressedSize = (flags & (1u << 30)) != 0 ? entry.ReadUInt32() : entry.ReadInt64();
        var size = method == 0 ? uncompressedSize : (flags & (1u << 29)) != 0 ? entry.ReadUInt32() : entry.ReadInt64();

        var record = new BinaryReader(new MemoryStream(pak, (int)offset, pak.Length - (int)offset));
        if (record.ReadInt64() != 0) throw new InvalidDataException("Record offset field should be 0.");
        if (record.ReadInt64() != size || record.ReadInt64() != uncompressedSize) throw new InvalidDataException("Record sizes disagree with the index.");
        if (record.ReadUInt32() != method) throw new InvalidDataException("Record compression method disagrees with the index.");
        var hash = record.ReadBytes(20);
        if (method != 0)
        {
            if (record.ReadInt32() != blockCount || blockCount != 1) throw new InvalidDataException("Expected exactly one compression block.");
            var start = record.ReadInt64();
            var end = record.ReadInt64();
            if (end - start != size) throw new InvalidDataException("Block bounds disagree with the stored size.");
        }
        record.ReadByte();
        record.ReadUInt32();
        var stored = record.ReadBytes((int)size);
        if (stored.Length != size || !SHA1.HashData(stored).AsSpan().SequenceEqual(hash)) throw new InvalidDataException("Stored data does not match its hash.");
        if (method == 0) return stored;
        if (methods[method - 1] != "Zlib") throw new InvalidDataException($"Unknown compression method '{methods[method - 1]}'.");
        using var unpacked = new MemoryStream();
        using (var zlib = new ZLibStream(new MemoryStream(stored), CompressionMode.Decompress)) zlib.CopyTo(unpacked);
        if (unpacked.Length != uncompressedSize) throw new InvalidDataException("Unpacked size disagrees with the index.");
        return unpacked.ToArray();
    }

    private static byte[] Slice(byte[] pak, long offset, long size)
    {
        if (offset < 0 || size < 0 || offset + size > pak.Length) throw new InvalidDataException("An index points outside the file.");
        return pak.AsSpan((int)offset, (int)size).ToArray();
    }

    private static string ReadFString(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        if (length == 0) return string.Empty;
        if (length > 0) return Encoding.ASCII.GetString(reader.ReadBytes(length)).TrimEnd('\0');
        return Encoding.Unicode.GetString(reader.ReadBytes(-length * 2)).TrimEnd('\0');
    }
}
