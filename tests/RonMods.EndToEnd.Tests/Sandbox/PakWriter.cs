using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>One file inside a pak. <paramref name="Path"/> is relative to the mount point and uses '/'.</summary>
internal sealed record PakAsset(string Path, byte[] Data, bool Compress = false);

/// <summary>
/// Writes Unreal Engine pak files of version 11 (the version UE 4.26 to 5.x produce), following the public
/// descriptions of the format: per-file records, primary index, path hash index, full directory index, footer.
/// No encryption. Files are stored as they are or as one zlib block. Without names only the hashes of the paths are in it, as some authors pack them.
/// </summary>
internal static class PakWriter
{
    public const uint Magic = 0x5A6F12E1;
    public const int Version = 11;
    public const int FooterSize = 16 + 1 + 4 + 4 + 8 + 8 + 20 + 5 * 32;

    public static byte[] Build(string mountPoint, IReadOnlyList<PakAsset> assets, ulong pathHashSeed = 0x52_6F_4E_31, bool withNames = true)
    {
        if (!mountPoint.EndsWith('/')) throw new ArgumentException("A mount point ends with '/'.", nameof(mountPoint));

        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file, Encoding.ASCII, leaveOpen: true);
        using var encodedEntries = new MemoryStream();
        using var encoded = new BinaryWriter(encodedEntries, Encoding.ASCII, leaveOpen: true);
        var locations = new List<(string Path, int Location)>();
        var usesZlib = false;

        foreach (var asset in assets)
        {
            var recordOffset = file.Position;
            locations.Add((asset.Path, checked((int)encodedEntries.Position)));
            if (asset.Compress)
            {
                usesZlib = true;
                var compressed = Zlib(asset.Data);
                // Record: offset, sizes, method, hash, one block (start/end relative to the record), flags, block size.
                const long headerSize = 8 + 8 + 8 + 4 + 20 + 4 + 16 + 1 + 4;
                writer.Write(0L);
                writer.Write((long)compressed.Length);
                writer.Write((long)asset.Data.Length);
                writer.Write(1u);
                writer.Write(SHA1.HashData(compressed));
                writer.Write(1);
                writer.Write(headerSize);
                writer.Write(headerSize + compressed.Length);
                writer.Write((byte)0);
                writer.Write((uint)asset.Data.Length);
                writer.Write(compressed);

                // All three sizes fit 32 bits, method 1, one block, block size written out in full (0x3f).
                encoded.Write(0xE0000000u | (1u << 23) | (1u << 6) | 0x3Fu);
                encoded.Write((uint)asset.Data.Length);
                encoded.Write(checked((uint)recordOffset));
                encoded.Write((uint)asset.Data.Length);
                encoded.Write((uint)compressed.Length);
            }
            else
            {
                writer.Write(0L);
                writer.Write((long)asset.Data.Length);
                writer.Write((long)asset.Data.Length);
                writer.Write(0u);
                writer.Write(SHA1.HashData(asset.Data));
                writer.Write((byte)0);
                writer.Write(0u);
                writer.Write(asset.Data);

                encoded.Write(0xE0000000u);
                encoded.Write(checked((uint)recordOffset));
                encoded.Write((uint)asset.Data.Length);
            }
        }

        var indexOffset = file.Position;
        var encodedBytes = encodedEntries.ToArray();
        var pathHashIndex = PathHashIndex(locations, pathHashSeed);
        var fullDirectoryIndex = withNames ? FullDirectoryIndex(locations) : [];
        var primarySize = FStringSize(mountPoint) + 4 + 8 + 2 * 4 + (withNames ? 2 : 1) * (8 + 8 + 20) + 4 + encodedBytes.Length + 4;
        var pathHashIndexOffset = indexOffset + primarySize;
        var fullDirectoryIndexOffset = pathHashIndexOffset + pathHashIndex.Length;

        using var primaryStream = new MemoryStream();
        using (var primary = new BinaryWriter(primaryStream, Encoding.ASCII, leaveOpen: true))
        {
            WriteFString(primary, mountPoint);
            primary.Write(assets.Count);
            primary.Write(pathHashSeed);
            primary.Write(1);
            primary.Write(pathHashIndexOffset);
            primary.Write((long)pathHashIndex.Length);
            primary.Write(SHA1.HashData(pathHashIndex));
            primary.Write(withNames ? 1 : 0);
            if (withNames)
            {
                primary.Write(fullDirectoryIndexOffset);
                primary.Write((long)fullDirectoryIndex.Length);
                primary.Write(SHA1.HashData(fullDirectoryIndex));
            }
            primary.Write(encodedBytes.Length);
            primary.Write(encodedBytes);
            primary.Write(0);
        }
        var primaryBytes = primaryStream.ToArray();
        if (primaryBytes.Length != primarySize) throw new InvalidOperationException("Primary index size was computed wrongly.");

        writer.Write(primaryBytes);
        writer.Write(pathHashIndex);
        writer.Write(fullDirectoryIndex);

        writer.Write(new byte[16]);
        writer.Write((byte)0);
        writer.Write(Magic);
        writer.Write(Version);
        writer.Write(indexOffset);
        writer.Write((long)primaryBytes.Length);
        writer.Write(SHA1.HashData(primaryBytes));
        var methods = new byte[5 * 32];
        if (usesZlib) "Zlib"u8.CopyTo(methods);
        writer.Write(methods);
        writer.Flush();
        return file.ToArray();
    }

    /// <summary>Hash of a path relative to the mount point, as the engine computes it for version 11.</summary>
    public static ulong PathHash(string relativePath, ulong seed)
    {
        var hash = 0xcbf29ce484222325UL + seed;
        foreach (var b in Encoding.Unicode.GetBytes(relativePath.ToLowerInvariant()))
        {
            hash ^= b;
            hash *= 0x00000100000001b3UL;
        }
        return hash;
    }

    private static byte[] PathHashIndex(List<(string Path, int Location)> locations, ulong seed)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(locations.Count);
        foreach (var (path, location) in locations)
        {
            writer.Write(PathHash(path, seed));
            writer.Write(location);
        }
        // The pruned directory index is empty because the full one is written.
        writer.Write(0);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] FullDirectoryIndex(List<(string Path, int Location)> locations)
    {
        // Every ancestor folder gets an entry, the mount point itself is "/".
        var directories = new SortedDictionary<string, SortedDictionary<string, int>>(StringComparer.Ordinal);
        foreach (var (path, location) in locations)
        {
            var slash = path.LastIndexOf('/');
            var directory = slash < 0 ? "/" : path[..(slash + 1)];
            var name = path[(slash + 1)..];
            for (var parent = directory; ;)
            {
                if (!directories.ContainsKey(parent)) directories[parent] = new SortedDictionary<string, int>(StringComparer.Ordinal);
                if (parent == "/") break;
                var cut = parent.LastIndexOf('/', parent.Length - 2);
                parent = cut < 0 ? "/" : parent[..(cut + 1)];
            }
            directories[directory][name] = location;
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(directories.Count);
        foreach (var (directory, files) in directories)
        {
            WriteFString(writer, directory);
            writer.Write(files.Count);
            foreach (var (name, location) in files)
            {
                WriteFString(writer, name);
                writer.Write(location);
            }
        }
        writer.Flush();
        return stream.ToArray();
    }

    private static bool IsAscii(string text) => text.All(c => c < 128);

    private static int FStringSize(string text) =>
        text.Length == 0 ? 4 : IsAscii(text) ? 4 + text.Length + 1 : 4 + 2 * (text.Length + 1);

    /// <summary>Length-prefixed, zero-terminated; a negative length announces UTF-16.</summary>
    private static void WriteFString(BinaryWriter writer, string text)
    {
        if (text.Length == 0)
        {
            writer.Write(0);
        }
        else if (IsAscii(text))
        {
            writer.Write(text.Length + 1);
            writer.Write(Encoding.ASCII.GetBytes(text));
            writer.Write((byte)0);
        }
        else
        {
            writer.Write(-(text.Length + 1));
            writer.Write(Encoding.Unicode.GetBytes(text));
            writer.Write((ushort)0);
        }
    }

    private static byte[] Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(data);
        return output.ToArray();
    }
}
