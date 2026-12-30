using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>
/// Reads the lists of files Steam keeps in depotcache, one for every part of a game: a few blocks, each a number, a length and a message in the
/// format of Protocol Buffers. Only the names are taken out. Null for everything that is not exactly as expected: with half a list the files that
/// are missing in it would look like somebody else's.
/// </summary>
internal static class DepotManifest
{
    private const uint Payload = 0x71F617D0, Metadata = 0x1F4812BE, Signature = 0x1B81B817, End = 0x32C415AB;
    private const long MaxSize = 256L << 20;
    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    public static IReadOnlyList<string>? ReadFiles(string path, string depot, string version)
    {
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: > 8 and < MaxSize }) return null;
            var data = File.ReadAllBytes(path);
            if (data is [(byte)'P', (byte)'K', ..])
            {
                using var zip = new ZipArchive(new MemoryStream(data));
                if (zip.Entries is not [var only] || only.Length > MaxSize) return null;
                using var stream = only.Open();
                using var unpacked = new MemoryStream();
                stream.CopyTo(unpacked);
                data = unpacked.ToArray();
            }
            return Parse(data, depot, version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException or ArgumentException or IndexOutOfRangeException or NotSupportedException) { return null; }
    }

    private static List<string>? Parse(ReadOnlySpan<byte> data, string depot, string version)
    {
        List<string>? files = null;
        string? isOf = null, isVersion = null;
        while (data.Length >= 4)
        {
            var kind = BinaryPrimitives.ReadUInt32LittleEndian(data);
            // Without its end the list was cut off.
            if (kind == End) return isOf == depot && isVersion == version && files is { Count: > 0 } ? files : null;
            if (kind is not (Payload or Metadata or Signature) || data.Length < 8) return null;
            var length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data[4..]));
            var block = data.Slice(8, length);
            if (kind == Payload)
            {
                if (files is not null) return null;
                files = [];
                for (var rest = block; rest.Length > 0;)
                {
                    var field = Next(ref rest);
                    if (field.Number == 1 && !AddFile(field.Bytes, files)) return null;
                }
            }
            else if (kind == Metadata)
            {
                for (var rest = block; rest.Length > 0;)
                {
                    var field = Next(ref rest);
                    if (field.Number == 1) isOf = field.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (field.Number == 2) isVersion = field.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    // The names are in a secret writing then.
                    if (field.Number == 4 && field.Value != 0) return null;
                }
            }
            data = data[(8 + length)..];
        }
        return null;
    }

    private static bool AddFile(ReadOnlySpan<byte> mapping, List<string> into)
    {
        string? name = null;
        ulong flags = 0;
        for (var rest = mapping; rest.Length > 0;)
        {
            var field = Next(ref rest);
            if (field.Number == 1) name = Strict.GetString(field.Bytes);
            if (field.Number == 3) flags = field.Value;
        }
        const ulong directory = 64;
        if ((flags & directory) != 0) return true;
        if (!SafePath.TryNormalize(name, out var path, out _)) return false;
        into.Add(path);
        return true;
    }

    private readonly ref struct Field(int number, ReadOnlySpan<byte> value, ulong varint)
    {
        public int Number { get; } = number;
        public ReadOnlySpan<byte> Bytes { get; } = value;
        public ulong Value { get; } = varint;
    }

    private static Field Next(ref ReadOnlySpan<byte> data)
    {
        var key = Varint(ref data);
        var number = checked((int)(key >> 3));
        switch (key & 7)
        {
            case 0: return new(number, default, Varint(ref data));
            case 1: return new(number, Take(ref data, 8), 0);
            case 2: return new(number, Take(ref data, checked((int)Varint(ref data))), 0);
            case 5: return new(number, Take(ref data, 4), 0);
            default: throw new InvalidDataException();
        }
    }

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> data, int count)
    {
        var taken = data[..count];
        data = data[count..];
        return taken;
    }

    private static ulong Varint(ref ReadOnlySpan<byte> data)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var b = data[0];
            data = data[1..];
            value |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80) return value;
        }
        throw new InvalidDataException();
    }
}
