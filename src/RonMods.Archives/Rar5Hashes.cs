namespace RonMods.Archives;

/// <summary>
/// Rar5 files packed with "BLAKE2 checksum" carry a BLAKE2sp hash in an extra record, and the CRC32 field
/// of their header is then not the CRC of the data. SharpCompress exposes that field as the CRC all the
/// same and offers no way to see the record, so the headers are read here just far enough to find it.
/// </summary>
internal static class Rar5Hashes
{
    private static ReadOnlySpan<byte> Signature => [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00];
    private const int FileHeader = 2, ServiceHeader = 3, EndHeader = 5, HashRecord = 2;
    private const int MaxHeaderSize = 2 * 1024 * 1024;

    /// <summary>
    /// False only when every file header of every volume was read and none has a hash record. Anything
    /// unexpected answers true, which merely means the CRC is not compared.
    /// </summary>
    public static bool MayBePresent(IReadOnlyList<Stream> volumes, CancellationToken ct)
    {
        try
        {
            foreach (var volume in volumes)
            {
                if (Scan(volume, ct)) return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or OverflowException)
        {
            return true;
        }
    }

    private static bool Scan(Stream stream, CancellationToken ct)
    {
        stream.Position = 0;
        Span<byte> signature = stackalloc byte[8];
        stream.ReadExactly(signature);
        // Rar4 and older always store a real CRC.
        if (signature[..6].SequenceEqual(Signature[..6]) && signature[6] == 0) return false;
        if (!signature.SequenceEqual(Signature)) throw new InvalidDataException();
        while (stream.Position < stream.Length)
        {
            ct.ThrowIfCancellationRequested();
            stream.Position += 4; // header CRC
            var size = checked((int)ReadVInt(stream));
            if (size is <= 0 or > MaxHeaderSize) throw new InvalidDataException();
            var header = new byte[size];
            stream.ReadExactly(header);
            var at = 0;
            var type = Next(header, ref at);
            var flags = Next(header, ref at);
            var extraSize = (flags & 1) != 0 ? Next(header, ref at) : 0;
            var dataSize = (flags & 2) != 0 ? Next(header, ref at) : 0;
            if (type == EndHeader) return false;
            if (type is FileHeader or ServiceHeader && extraSize > 0)
            {
                if (extraSize > (ulong)(size - at)) throw new InvalidDataException();
                var extra = size - (int)extraSize;
                while (extra < size)
                {
                    var recordSize = Next(header, ref extra);
                    var recordStart = extra;
                    if (recordSize == 0 || recordSize > (ulong)(size - recordStart)) throw new InvalidDataException();
                    if (type == FileHeader && Next(header, ref extra) == HashRecord) return true;
                    extra = recordStart + (int)recordSize;
                }
            }
            stream.Position = checked(stream.Position + (long)dataSize);
        }
        return false;
    }

    private static ulong ReadVInt(Stream stream)
    {
        ulong value = 0;
        for (var shift = 0; shift < 70; shift += 7)
        {
            var b = stream.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }
        throw new InvalidDataException();
    }

    private static ulong Next(byte[] data, ref int at)
    {
        ulong value = 0;
        for (var shift = 0; shift < 70; shift += 7)
        {
            if (at >= data.Length) throw new InvalidDataException();
            var b = data[at++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }
        throw new InvalidDataException();
    }
}
