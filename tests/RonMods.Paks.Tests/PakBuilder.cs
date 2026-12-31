using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace RonMods.Paks.Tests;

/// <param name="Data">What stands in the pak, so compressed when <paramref name="Compressed"/>. Null: the file has a name only, and its record is made up.</param>
/// <param name="Size">Of the data without compression.</param>
/// <param name="Wide">Offset and size are written with 8 bytes each, as for a pak of many GB, and the block size is an odd one.</param>
internal sealed record PakFileSpec(string Name, bool Deleted = false, bool Compressed = false, bool Packed = true, byte[]? Data = null, long? Size = null, int Method = 1, bool Encrypted = false, bool NoHash = false, bool Wide = false);

/// <summary>Where the interesting parts of a built pak are, so tests can damage them precisely.</summary>
internal sealed record BuiltPak(byte[] Bytes, int IndexOffset, int IndexSize, int IndexHashOffset, int DirectoryOffset, int DirectorySize)
{
    public void FixIndexHash() => SHA1.HashData(Bytes.AsSpan(IndexOffset, IndexSize)).CopyTo(Bytes.AsSpan(IndexHashOffset));
}

/// <summary>
/// Writes paks the way the engine lays them out (versions 1 to 12; version 8 in both footer shapes). File data is
/// only padding, except for files that bring their own: those have a real record in front of it.
/// </summary>
internal sealed class PakBuilder
{
    public const uint Magic = 0x5A6F12E1;

    public int Version { get; init; } = 11;
    /// <summary>The 4.22 shape of version 8: four compression names, one-byte compression index.</summary>
    public bool EarlyVersion8 { get; init; }
    public string MountPoint { get; init; } = "../../../";
    public List<PakFileSpec> Files { get; } = [];
    public bool EncryptedIndex { get; init; }
    public bool FrozenIndex { get; init; }
    public bool WithDirectoryIndex { get; init; } = true;
    public bool WithPathHashIndex { get; init; } = true;
    /// <summary>Whose names are kept behind the hashes. Null = none, as in a pak that has the full list.</summary>
    public Func<string, bool>? KeepsName { get; init; }
    /// <summary>Hashes that are made in another way than the engine does it.</summary>
    public bool WrongHashes { get; init; }
    private const ulong Seed = 0x1122334455667788UL;
    public bool Utf8Names { get; init; }
    public int DataBytes { get; init; } = 64;
    /// <summary>Overrides the file count written to the primary index.</summary>
    public int? ClaimedFileCount { get; init; }

    private readonly Dictionary<PakFileSpec, long> _offsets = new(ReferenceEqualityComparer.Instance);
    public long OffsetOf(string name) => _offsets.Single(o => o.Key.Name == name).Value;

    public PakBuilder Add(PakFileSpec file)
    {
        Files.Add(file);
        return this;
    }

    public PakBuilder Add(params string[] names)
    {
        foreach (var name in names) Files.Add(new PakFileSpec(name));
        return this;
    }

    public BuiltPak Build()
    {
        var output = new MemoryStream();
        output.Write(new byte[DataBytes]);
        _offsets.Clear();
        foreach (var file in Files.Where(f => f.Data is not null))
        {
            _offsets[file] = output.Length;
            var header = new BinaryWriter(output);
            WriteEntry(header, file, inFront: true);
            header.Write(file.Data!);
            header.Flush();
        }
        var dataEnd = (int)output.Length;

        byte[] index;
        var directoryOffset = 0;
        var directory = Array.Empty<byte>();
        if (Version >= 10)
        {
            var pathHashIndex = WithPathHashIndex ? PathHashIndex() : [];
            directory = WithDirectoryIndex ? DirectoryIndex() : [];

            // The primary index has the same size whatever the offsets are, so build it twice.
            var size = PrimaryIndex(0, pathHashIndex, 0, directory).Length;
            var pathHashOffset = dataEnd + size;
            directoryOffset = pathHashOffset + pathHashIndex.Length;
            index = PrimaryIndex(pathHashOffset, pathHashIndex, directoryOffset, directory);
            output.Write(index);
            output.Write(pathHashIndex);
            output.Write(directory);
        }
        else
        {
            index = LegacyIndex();
            output.Write(index);
        }

        var w = new BinaryWriter(output);
        if (Version >= 7) w.Write(new byte[16]);
        if (Version >= 4) w.Write((byte)(EncryptedIndex ? 1 : 0));
        w.Write(Magic);
        w.Write(Version);
        w.Write((long)dataEnd);
        w.Write((long)index.Length);
        var hashOffset = (int)output.Length;
        w.Write(SHA1.HashData(index));
        if (Version == 9) w.Write((byte)(FrozenIndex ? 1 : 0));
        if (Version >= 8)
        {
            var names = new byte[(EarlyVersion8 ? 4 : 5) * 32];
            Encoding.ASCII.GetBytes("Zlib").CopyTo(names, 0);
            Encoding.ASCII.GetBytes("Oodle").CopyTo(names, 32);
            w.Write(names);
        }

        w.Flush();
        return new BuiltPak(output.ToArray(), dataEnd, index.Length, hashOffset, directoryOffset, directory.Length);
    }

    public string WriteTo(string folder, string fileName = "test.pak")
    {
        var path = Path.Combine(folder, fileName);
        File.WriteAllBytes(path, Build().Bytes);
        return path;
    }

    /// <summary>Writes the pak behind a hole of the given size, which costs no disk space on APFS and NTFS.</summary>
    public string WriteSparseTo(string folder, long holeBytes, string fileName = "big.pak")
    {
        var built = Build();
        var path = Path.Combine(folder, fileName);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        stream.Seek(holeBytes, SeekOrigin.Begin);
        // Offsets in the pak count from the start of the file, so move them behind the hole.
        var bytes = built.Bytes;
        var footerOffsetField = built.IndexHashOffset - 16;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(footerOffsetField), built.IndexOffset + holeBytes);
        if (Version >= 10)
        {
            var at = built.IndexOffset + StringBytes(MountPoint).Length + 4 + 8;
            if (WithPathHashIndex)
            {
                at += 4;
                BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(at), BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(at)) + holeBytes);
                at += 36;
            }
            else
            {
                at += 4;
            }

            if (WithDirectoryIndex)
            {
                at += 4;
                BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(at), BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(at)) + holeBytes);
            }

            built.FixIndexHash();
        }

        stream.Write(bytes);
        return path;
    }

    public byte[] StringBytes(string text)
    {
        var buffer = new MemoryStream();
        var w = new BinaryWriter(buffer);
        if (text.Length == 0)
        {
            w.Write(0);
        }
        else if (Ascii.IsValid(text) || Utf8Names)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            w.Write(bytes.Length + 1);
            w.Write(bytes);
            w.Write((byte)0);
        }
        else
        {
            w.Write(-(text.Length + 1));
            w.Write(Encoding.Unicode.GetBytes(text));
            w.Write((ushort)0);
        }

        return buffer.ToArray();
    }

    /// <summary>As Unreal 5.7 and later write the names of files, but not those of folders: no terminator, and the length does not count one.</summary>
    private static byte[] Utf8Bytes(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var all = new byte[4 + bytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(all, bytes.Length);
        bytes.CopyTo(all, 4);
        return all;
    }

    private byte[] LegacyIndex()
    {
        var buffer = new MemoryStream();
        var w = new BinaryWriter(buffer);
        w.Write(StringBytes(MountPoint));
        w.Write(ClaimedFileCount ?? Files.Count);
        foreach (var file in Files)
        {
            w.Write(StringBytes(file.Name));
            WriteEntry(w, file);
        }

        return buffer.ToArray();
    }

    private byte[] PrimaryIndex(long pathHashOffset, byte[] pathHashIndex, long directoryOffset, byte[] directory)
    {
        var buffer = new MemoryStream();
        var w = new BinaryWriter(buffer);
        w.Write(StringBytes(MountPoint));
        w.Write(ClaimedFileCount ?? Files.Count);
        w.Write(Seed);
        w.Write(WithPathHashIndex ? 1 : 0);
        if (WithPathHashIndex)
        {
            w.Write(pathHashOffset);
            w.Write((long)pathHashIndex.Length);
            w.Write(SHA1.HashData(pathHashIndex));
        }

        w.Write(WithDirectoryIndex ? 1 : 0);
        if (WithDirectoryIndex)
        {
            w.Write(directoryOffset);
            w.Write((long)directory.Length);
            w.Write(SHA1.HashData(directory));
        }

        var packed = Files.Count(IsPacked);
        w.Write(Files.Where(IsPacked).Sum(PackedLength));
        foreach (var file in Files.Where(IsPacked)) WritePacked(w, file);
        w.Write(Files.Count - packed);
        foreach (var file in Files)
        {
            if (!IsPacked(file)) WriteEntry(w, file);
        }

        return buffer.ToArray();
    }

    /// <summary>Where the record of each file is, as both indexes say it.</summary>
    private List<(PakFileSpec File, int Location)> Locations()
    {
        var packedOffset = 0;
        var unpacked = 0;
        var all = new List<(PakFileSpec, int)>();
        foreach (var file in Files)
        {
            all.Add((file, IsPacked(file) ? packedOffset : -(++unpacked)));
            if (IsPacked(file)) packedOffset += PackedLength(file);
        }
        return all;
    }

    /// <summary>FNV-1a over the path in small letters as UTF-16, starting with the seed. Byte by byte, as it is written down everywhere.</summary>
    private ulong HashOf(string name)
    {
        var hash = unchecked(0xCBF29CE484222325 + Seed + (WrongHashes ? 1UL : 0));
        foreach (var b in Encoding.Unicode.GetBytes(name.ToLowerInvariant())) hash = unchecked((hash ^ b) * 0x100000001B3);
        return hash;
    }

    private byte[] PathHashIndex()
    {
        var buffer = new MemoryStream();
        var w = new BinaryWriter(buffer);
        w.Write(Files.Count);
        foreach (var (file, location) in Locations())
        {
            w.Write(HashOf(file.Name));
            w.Write(location);
        }
        w.Write(DirectoryIndex(KeepsName ?? (_ => false)));
        return buffer.ToArray();
    }

    private byte[] DirectoryIndex(Func<string, bool>? keeps = null)
    {
        var folders = new Dictionary<string, List<(string Name, int Location)>>(StringComparer.Ordinal);
        foreach (var (file, location) in Locations())
        {
            if (keeps?.Invoke(file.Name) == false) continue;
            var slash = file.Name.LastIndexOf('/');
            var folder = slash < 0 ? "/" : file.Name[..(slash + 1)];
            if (!folders.TryGetValue(folder, out var list)) folders.Add(folder, list = []);
            list.Add((file.Name[(slash + 1)..], location));
        }

        var buffer = new MemoryStream();
        var w = new BinaryWriter(buffer);
        w.Write(folders.Count);
        foreach (var (folder, list) in folders)
        {
            w.Write(StringBytes(folder));
            w.Write(list.Count);
            foreach (var (name, location) in list)
            {
                w.Write(Version >= 12 ? Utf8Bytes(name) : StringBytes(name));
                w.Write(location);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>The engine can only pack records of files that are not deleted.</summary>
    private static bool IsPacked(PakFileSpec file) => file.Packed && !file.Deleted;

    private static int PackedLength(PakFileSpec file) => file.Wide ? 24 : 12;

    /// <summary>The reader needs no more than this of it; for compressed files more would follow.</summary>
    private void WritePacked(BinaryWriter w, PakFileSpec file)
    {
        if (file.Data is null)
        {
            w.Write(new byte[PackedLength(file)]);
            return;
        }

        w.Write((file.Wide ? 0x3Fu : 0xE000_0000u) | (file.Compressed ? (uint)file.Method << 23 : 0) | (file.Encrypted ? 1u << 22 : 0));
        if (file.Wide)
        {
            w.Write(12345);
            w.Write(_offsets[file]);
            w.Write(file.Size ?? file.Data.Length);
        }
        else
        {
            w.Write((uint)_offsets[file]);
            w.Write((uint)(file.Size ?? file.Data.Length));
        }
    }

    private void WriteEntry(BinaryWriter w, PakFileSpec file, bool inFront = false)
    {
        w.Write(inFront ? 0L : _offsets.GetValueOrDefault(file));
        w.Write(file.Data?.LongLength ?? 16L);
        w.Write(file.Size ?? file.Data?.LongLength ?? 16L);
        if (Version == 8 && EarlyVersion8) w.Write((byte)(file.Compressed ? file.Method : 0));
        else w.Write(file.Compressed ? file.Method : 0);
        if (Version == 1) w.Write(0L);
        w.Write(file.Data is null || file.NoHash ? new byte[20] : SHA1.HashData(file.Data));
        if (Version < 3) return;
        if (file.Compressed)
        {
            w.Write(2);
            w.Write(new byte[32]);
        }

        w.Write((byte)((file.Deleted ? 0x02 : 0) | (file.Encrypted ? 0x01 : 0)));
        w.Write(file.Compressed ? 65536 : 0);
    }
}

/// <summary>A folder of its own below the system temp folder, removed when the test class is done.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("ronmods-paks-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(Path, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
