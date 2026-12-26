using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace RonMods.Archives.Tests;

internal static class Bytes
{
    public static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = new Crc32Reference();
        return crc.Compute(data);
    }

    public static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    public static byte[] U16(int v) { var b = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)v); return b; }
    public static byte[] U32(uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); return b; }
    public static byte[] U64(ulong v) { var b = new byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, v); return b; }
    public static byte[] Pattern(int length, int seed = 1) { var b = new byte[length]; for (var i = 0; i < length; i++) b[i] = (byte)((i * 7) + (seed * 31) + (i >> 8)); return b; }
}

/// <summary>Plain bit-by-bit CRC-32, deliberately not sharing code with the implementation under test.</summary>
internal readonly struct Crc32Reference
{
    public uint Compute(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }
}

/// <summary>Writes zip files byte by byte so that tests can produce what no well-behaved tool would.</summary>
internal sealed class ZipBuilder
{
    public sealed class Entry
    {
        public required byte[] Name { get; init; }
        public byte[] Data { get; init; } = [];
        public bool Deflate { get; init; } = true;
        public int Flags { get; init; }
        public uint ExternalAttributes { get; init; }
        public int MadeBy { get; init; } = 20;
        public long? DeclaredSize { get; init; }
        public uint? Crc { get; init; }
        public byte[]? LocalName { get; init; }
        public uint? LocalPackedSize { get; init; }
    }

    private readonly List<Entry> _entries = [];

    public ZipBuilder Add(string name, byte[] data, bool deflate = true) => Add(new Entry { Name = Encoding.UTF8.GetBytes(name), Data = data, Deflate = deflate, Flags = 0x800 });
    public ZipBuilder Add(Entry entry) { _entries.Add(entry); return this; }

    public byte[] Build()
    {
        var body = new MemoryStream();
        var directory = new MemoryStream();
        foreach (var e in _entries)
        {
            var packed = e.Deflate ? Deflated(e.Data) : e.Data;
            var crc = e.Crc ?? Bytes.Crc(e.Data);
            var size = (uint)(e.DeclaredSize ?? e.Data.Length);
            var method = e.Deflate ? 8 : 0;
            var offset = (uint)body.Length;
            var localName = e.LocalName ?? e.Name;
            body.Write(Bytes.Concat(Bytes.U32(0x04034b50), Bytes.U16(20), Bytes.U16(e.Flags), Bytes.U16(method), Bytes.U16(0), Bytes.U16(0x21),
                Bytes.U32(crc), Bytes.U32(e.LocalPackedSize ?? (uint)packed.Length), Bytes.U32(size), Bytes.U16(localName.Length), Bytes.U16(0), localName, packed));
            directory.Write(Bytes.Concat(Bytes.U32(0x02014b50), Bytes.U16(e.MadeBy), Bytes.U16(20), Bytes.U16(e.Flags), Bytes.U16(method), Bytes.U16(0), Bytes.U16(0x21),
                Bytes.U32(crc), Bytes.U32((uint)packed.Length), Bytes.U32(size), Bytes.U16(e.Name.Length), Bytes.U16(0), Bytes.U16(0), Bytes.U16(0), Bytes.U16(0),
                Bytes.U32(e.ExternalAttributes), Bytes.U32(offset), e.Name));
        }
        var start = (uint)body.Length;
        return Bytes.Concat(body.ToArray(), directory.ToArray(),
            Bytes.U32(0x06054b50), Bytes.U16(0), Bytes.U16(0), Bytes.U16(_entries.Count), Bytes.U16(_entries.Count), Bytes.U32((uint)directory.Length), Bytes.U32(start), Bytes.U16(0));
    }

    private static byte[] Deflated(byte[] data)
    {
        var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(data);
        return output.ToArray();
    }
}

/// <summary>Writes 7z archives with the "copy" (stored) method: real container structure, no compression.</summary>
internal sealed class SevenZipBuilder
{
    public sealed record File(string Name, byte[] Data, uint Attributes = 0x20);

    private readonly List<List<File>> _blocks = [];
    private readonly List<string> _emptyFiles = [];
    private readonly List<string> _folders = [];
    private bool _encrypted;
    private Func<byte[], byte[]>? _tamper;

    /// <summary>The files of one call are stored together as one solid block.</summary>
    public SevenZipBuilder Block(params File[] files) { _blocks.Add([.. files]); return this; }
    public SevenZipBuilder Block(params (string Name, byte[] Data)[] files) => Block(files.Select(f => new File(f.Name, f.Data)).ToArray());
    public SevenZipBuilder EmptyFile(string name) { _emptyFiles.Add(name); return this; }
    public SevenZipBuilder Folder(string name) { _folders.Add(name); return this; }
    /// <summary>Declares AES for every block. The data is not really encrypted; readers stop at the missing password.</summary>
    public SevenZipBuilder Encrypted() { _encrypted = true; return this; }
    public SevenZipBuilder TamperData(Func<byte[], byte[]> tamper) { _tamper = tamper; return this; }

    public byte[] Build()
    {
        var copy = new byte[] { 0x01, 0x00 };
        var aes = Bytes.Concat([0x24, 0x06, 0xF1, 0x07, 0x01], Number(18), [0x53, 0x0F], Enumerable.Range(0, 16).Select(i => (byte)i).ToArray());
        var coder = Bytes.Concat(Number(1), _encrypted ? aes : copy);

        var packed = Bytes.Concat(_blocks.Select(b => Bytes.Concat(b.Select(f => f.Data).ToArray())).ToArray());
        var blockSizes = _blocks.Select(b => (ulong)b.Sum(f => f.Data.Length)).ToList();

        var streams = new MemoryStream();
        streams.Write([0x06]); streams.Write(Number(0)); streams.Write(Number((ulong)_blocks.Count));
        streams.Write([0x09]); foreach (var s in blockSizes) streams.Write(Number(s)); streams.Write([0x00]);
        streams.Write([0x07, 0x0B]); streams.Write(Number((ulong)_blocks.Count)); streams.Write([0x00]);
        foreach (var _ in _blocks) streams.Write(coder);
        streams.Write([0x0C]); foreach (var s in blockSizes) streams.Write(Number(s)); streams.Write([0x00]);
        streams.Write([0x08, 0x0D]); foreach (var b in _blocks) streams.Write(Number((ulong)b.Count));
        var sizes = _blocks.SelectMany(b => b.Take(b.Count - 1)).ToList();
        if (sizes.Count > 0) { streams.Write([0x09]); foreach (var f in sizes) streams.Write(Number((ulong)f.Data.Length)); }
        streams.Write([0x0A, 0x01]); foreach (var f in _blocks.SelectMany(b => b)) streams.Write(Bytes.U32(Bytes.Crc(f.Data)));
        streams.Write([0x00, 0x00]);

        var files = _blocks.SelectMany(b => b).Select(f => (f.Name, HasStream: true, IsFolder: false, f.Attributes))
            .Concat(_emptyFiles.Select(n => (Name: n, HasStream: false, IsFolder: false, Attributes: 0x20u)))
            .Concat(_folders.Select(n => (Name: n, HasStream: false, IsFolder: true, Attributes: 0x10u))).ToList();
        var info = new MemoryStream();
        info.Write([0x05]); info.Write(Number((ulong)files.Count));
        if (files.Any(f => !f.HasStream))
        {
            var empty = Bits(files.Select(f => !f.HasStream));
            info.Write([0x0E]); info.Write(Number((ulong)empty.Length)); info.Write(empty);
            var emptyFile = files.Where(f => !f.HasStream).Select(f => !f.IsFolder).ToList();
            if (emptyFile.Any(x => x)) { var bits = Bits(emptyFile); info.Write([0x0F]); info.Write(Number((ulong)bits.Length)); info.Write(bits); }
        }
        var names = Bytes.Concat(files.Select(f => Bytes.Concat(Encoding.Unicode.GetBytes(f.Name), [0, 0])).ToArray());
        info.Write([0x11]); info.Write(Number((ulong)names.Length + 1)); info.Write([0x00]); info.Write(names);
        var attributes = Bytes.Concat([0x01, 0x00], Bytes.Concat(files.Select(f => Bytes.U32(f.Attributes)).ToArray()));
        info.Write([0x15]); info.Write(Number((ulong)attributes.Length)); info.Write(attributes);
        info.Write([0x00]);

        var header = Bytes.Concat([0x01, 0x04], streams.ToArray(), info.ToArray(), [0x00]);
        if (_tamper is not null) packed = _tamper(packed);
        var start = Bytes.Concat(Bytes.U64((ulong)packed.Length), Bytes.U64((ulong)header.Length), Bytes.U32(Bytes.Crc(header)));
        return Bytes.Concat([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4], Bytes.U32(Bytes.Crc(start)), start, packed, header);
    }

    private static byte[] Number(ulong value)
    {
        byte first = 0, mask = 0x80;
        var i = 0;
        for (; i < 8; i++)
        {
            if (value < 1UL << (7 * (i + 1))) { first |= (byte)(value >> (8 * i)); break; }
            first |= mask;
            mask >>= 1;
        }
        return Bytes.Concat([first], Bytes.U64(value)[..i]);
    }

    private static byte[] Bits(IEnumerable<bool> flags)
    {
        var output = new List<byte>();
        byte current = 0, mask = 0x80;
        foreach (var flag in flags)
        {
            if (flag) current |= mask;
            mask >>= 1;
            if (mask == 0) { output.Add(current); current = 0; mask = 0x80; }
        }
        if (mask != 0x80) output.Add(current);
        return [.. output];
    }
}

/// <summary>
/// Writes rar archives with the "store" method by hand, following the published RAR 4 and RAR 5 format
/// notes. No tool on the build machine can create rar, so compressed rar data is not covered by tests.
/// </summary>
internal static class RarBuilder
{
    public static readonly byte[] Signature5 = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00];
    public static readonly byte[] Signature4 = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00];

    public static byte[] VInt(ulong n)
    {
        var output = new List<byte>();
        while (true)
        {
            var b = (byte)(n & 0x7F);
            n >>= 7;
            if (n != 0) output.Add((byte)(b | 0x80));
            else { output.Add(b); break; }
        }
        return [.. output];
    }

    // ---------- RAR 5 ----------
    private static byte[] Block5(int type, int flags, byte[] body, byte[]? extra = null, byte[]? data = null)
    {
        extra ??= [];
        var headerFlags = flags | (extra.Length > 0 ? 1 : 0) | (data is not null ? 2 : 0);
        var header = Bytes.Concat(VInt((ulong)type), VInt((ulong)headerFlags), extra.Length > 0 ? VInt((ulong)extra.Length) : [], data is not null ? VInt((ulong)data.Length) : [], body, extra);
        var size = VInt((ulong)header.Length);
        return Bytes.Concat(Bytes.U32(Bytes.Crc(Bytes.Concat(size, header))), size, header, data ?? []);
    }

    public static byte[] Main5(bool solid = false, bool volume = false, int volumeNumber = 0) =>
        Block5(1, 0, Bytes.Concat(VInt((ulong)((solid ? 4 : 0) | (volume ? 1 : 0) | (volumeNumber > 0 ? 2 : 0))), volumeNumber > 0 ? VInt((ulong)volumeNumber) : []));

    public static byte[] File5(string name, byte[] data, bool directory = false, bool solid = false, bool unix = false, uint? attributes = null, byte[]? extra = null,
        uint? crc = null, byte[]? storedData = null, int headerFlags = 0, long? declaredSize = null)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        var fileFlags = (directory ? 1 : 0) | 2 | (directory ? 0 : 4);
        var attr = attributes ?? (unix ? (directory ? 0x41EDu : 0x81A4u) : (directory ? 0x10u : 0x20u));
        var body = Bytes.Concat(VInt((ulong)fileFlags), VInt((ulong)(declaredSize ?? data.Length)), VInt(attr), Bytes.U32(1700000000),
            directory ? [] : Bytes.U32(crc ?? Bytes.Crc(data)), VInt((ulong)(solid ? 0x40 : 0)), VInt((ulong)(unix ? 1 : 0)), VInt((ulong)nameBytes.Length), nameBytes);
        return Block5(2, headerFlags, body, extra, directory ? [] : storedData ?? data);
    }

    private static byte[] Extra5(int type, byte[] payload)
    {
        var record = Bytes.Concat(VInt((ulong)type), payload);
        return Bytes.Concat(VInt((ulong)record.Length), record);
    }

    /// <param name="type">1 Unix symlink, 2 Windows symlink, 3 junction, 4 hard link, 5 file copy.</param>
    public static byte[] Redirect5(int type, string target, bool directory = false)
    {
        var t = Encoding.UTF8.GetBytes(target);
        return Extra5(5, Bytes.Concat(VInt((ulong)type), VInt((ulong)(directory ? 1 : 0)), VInt((ulong)t.Length), t));
    }

    /// <summary>The record WinRAR adds with "BLAKE2 checksum": hash type 0 and 32 bytes of BLAKE2sp.</summary>
    public static byte[] Blake2Hash5(byte[] hash) => Extra5(2, Bytes.Concat(VInt(0), hash));

    public static byte[] Encryption5() => Extra5(1, Bytes.Concat(VInt(0), VInt(1), [15], Range(0, 16), Range(16, 16), Range(1, 12)));
    public static byte[] EncryptedHeaders5() => Block5(4, 0, Bytes.Concat(VInt(0), VInt(1), [15], Range(0, 16), Range(1, 12)));
    public static byte[] End5(bool more = false) => Block5(5, 0, VInt((ulong)(more ? 1 : 0)));

    // ---------- RAR 4 ----------
    private static byte[] Header4(int type, int flags, byte[] rest)
    {
        var body = Bytes.Concat([(byte)type], Bytes.U16(flags), Bytes.U16(7 + rest.Length), rest);
        return Bytes.Concat(Bytes.U16((int)(Bytes.Crc(body) & 0xFFFF)), body);
    }

    public static byte[] Main4(bool solid = false, bool volume = false, bool first = false, bool password = false) =>
        Header4(0x73, (solid ? 0x08 : 0) | (volume ? 0x01 : 0) | (first ? 0x100 : 0) | (password ? 0x80 : 0), new byte[6]);

    public static byte[] File4(string name, byte[] data, bool directory = false, bool solid = false, int host = 2, uint? attributes = null, int flags = 0,
        uint? crc = null, byte[]? rawName = null, bool unicodeName = false, byte[]? storedData = null, byte[]? salt = null, long? declaredSize = null, uint? declaredPackedSize = null)
    {
        byte[] nameBytes;
        if (rawName is not null) nameBytes = rawName;
        else if (unicodeName) { nameBytes = Unicode4(name); flags |= 0x200; }
        else nameBytes = Encoding.ASCII.GetBytes(name);
        var payload = directory ? [] : storedData ?? data;
        var headerFlags = 0x8000 | flags | (directory ? 0xE0 : 0) | (solid ? 0x10 : 0) | (salt is not null ? 0x400 : 0);
        var rest = Bytes.Concat(Bytes.U32(declaredPackedSize ?? (uint)payload.Length), Bytes.U32((uint)(declaredSize ?? data.Length)), [(byte)host], Bytes.U32(crc ?? Bytes.Crc(data)),
            Bytes.U32(0x58210000), [29, 0x30], Bytes.U16(nameBytes.Length), Bytes.U32(attributes ?? (directory ? 0x10u : 0x20u)), nameBytes, salt ?? []);
        return Bytes.Concat(Header4(0x74, headerFlags, rest), payload);
    }

    public static byte[] End4(bool more = false) => Header4(0x7B, 0x4000 | (more ? 1 : 0), []);

    private static byte[] Unicode4(string name)
    {
        var ascii = Encoding.ASCII.GetBytes(new string(name.Select(c => c < 128 ? c : '_').ToArray()));
        var output = new List<byte> { 0 };
        for (var i = 0; i < name.Length; i += 4)
        {
            var group = name.Skip(i).Take(4).ToArray();
            var flags = 0;
            for (var k = 0; k < group.Length; k++) flags |= 2 << (6 - (2 * k));
            output.Add((byte)flags);
            foreach (var c in group) { output.Add((byte)(c & 0xFF)); output.Add((byte)(c >> 8)); }
        }
        return Bytes.Concat(ascii, [0], [.. output]);
    }

    private static byte[] Range(int start, int count) => Enumerable.Range(start, count).Select(i => (byte)i).ToArray();
}
