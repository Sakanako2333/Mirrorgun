using System.Buffers.Binary;

namespace RonMods.Archives;

/// <summary>
/// Looks at the record at the end of a zip before SharpCompress does. With impossible numbers in it the
/// library computes for many seconds without reading anything, where it cannot be cancelled. A real zip
/// passes: its directory lies inside the file and has room for the number of entries it claims, and the
/// header in front of each file's data does not contradict the directory about how long that data is.
/// </summary>
internal static class ZipPrecheck
{
    private const int EndRecordSize = 22, MaxComment = 65535, DirectoryEntrySize = 46, LocalHeaderSize = 30, LocatorSize = 20, Zip64RecordSize = 56;
    private const int MaxDirectorySize = 64 * 1024 * 1024;

    /// <param name="check">Called regularly; throws when the caller wants to stop.</param>
    /// <exception cref="InvalidDataException">The headers contradict the file they are in, or each other.</exception>
    public static void Validate(Stream stream, Action check)
    {
        var length = stream.Length;
        var tailSize = (int)Math.Min(length, EndRecordSize + MaxComment + LocatorSize);
        var tail = new byte[tailSize];
        stream.Position = length - tailSize;
        stream.ReadExactly(tail);

        var at = FindEndRecord(tail);
        // Not found: the library reports that quickly by itself.
        if (at < 0) return;
        var end = length - tailSize + at;
        long entries = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(at + 10));
        long size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(at + 12));
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(at + 16));
        var limit = end;

        if (entries == ushort.MaxValue || size == uint.MaxValue || offset == uint.MaxValue)
        {
            // The real values are in the zip64 record, which a locator right in front of this record points to.
            if (at < LocatorSize || BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(at - LocatorSize)) != 0x07064b50) throw new InvalidDataException("zip64 locator missing");
            var recordAt = BinaryPrimitives.ReadInt64LittleEndian(tail.AsSpan(at - LocatorSize + 8));
            if (recordAt < 0 || recordAt > end - LocatorSize - Zip64RecordSize) throw new InvalidDataException("zip64 record outside the file");
            Span<byte> record = stackalloc byte[Zip64RecordSize];
            stream.Position = recordAt;
            stream.ReadExactly(record);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06064b50) throw new InvalidDataException("zip64 record missing");
            entries = BinaryPrimitives.ReadInt64LittleEndian(record[32..]);
            size = BinaryPrimitives.ReadInt64LittleEndian(record[40..]);
            offset = BinaryPrimitives.ReadInt64LittleEndian(record[48..]);
            limit = recordAt;
        }

        if (entries < 0 || size < 0 || offset < 0 || offset > limit || size > limit - offset) throw new InvalidDataException("zip directory outside the file");
        if (entries > size / DirectoryEntrySize) throw new InvalidDataException("zip directory too small for its entries");
        if (size <= MaxDirectorySize) CheckLocalHeaders(stream, offset, (int)size, entries, check);
    }

    private static void CheckLocalHeaders(Stream stream, long directoryAt, int directorySize, long entries, Action check)
    {
        var directory = new byte[directorySize];
        stream.Position = directoryAt;
        stream.ReadExactly(directory);
        Span<byte> local = stackalloc byte[LocalHeaderSize];
        var at = 0;
        for (long i = 0; i < entries; i++)
        {
            check();
            // A directory the library may read differently is left to the library; only clear contradictions count.
            if (at + DirectoryEntrySize > directory.Length || BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(at)) != 0x02014b50) return;
            var entry = directory.AsSpan(at);
            long packed = BinaryPrimitives.ReadUInt32LittleEndian(entry[20..]);
            long unpacked = BinaryPrimitives.ReadUInt32LittleEndian(entry[24..]);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(entry[28..]);
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(entry[30..]);
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(entry[32..]);
            long localAt = BinaryPrimitives.ReadUInt32LittleEndian(entry[42..]);
            var next = at + DirectoryEntrySize + nameLength + extraLength + commentLength;
            if (next > directory.Length) return;
            at = next;
            // Values moved into the zip64 extra field are not followed here.
            if (packed == uint.MaxValue || unpacked == uint.MaxValue || localAt == uint.MaxValue) continue;
            if (localAt > directoryAt - LocalHeaderSize) throw new InvalidDataException("zip entry outside the file");

            stream.Position = localAt;
            stream.ReadExactly(local);
            if (BinaryPrimitives.ReadUInt32LittleEndian(local) != 0x04034b50) continue;
            long localPacked = BinaryPrimitives.ReadUInt32LittleEndian(local[18..]);
            long localUnpacked = BinaryPrimitives.ReadUInt32LittleEndian(local[22..]);
            long dataAt = localAt + LocalHeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(local[26..]) + BinaryPrimitives.ReadUInt16LittleEndian(local[28..]);
            // Zero: the sizes follow the data (streamed zips). All ones: they are in a zip64 extra field.
            if (localPacked is not (0 or uint.MaxValue) && localPacked != packed) throw new InvalidDataException("zip entry headers disagree about the packed size");
            if (localUnpacked is not (0 or uint.MaxValue) && localUnpacked != unpacked) throw new InvalidDataException("zip entry headers disagree about the size");
            if (dataAt > directoryAt || packed > directoryAt - dataAt) throw new InvalidDataException("zip entry data outside the file");
        }
    }

    /// <summary>The last signature whose comment ends exactly at the end of the file, else the last signature.</summary>
    private static int FindEndRecord(byte[] tail)
    {
        var fallback = -1;
        for (var i = tail.Length - EndRecordSize; i >= 0; i--)
        {
            if (tail[i] != 0x50 || tail[i + 1] != 0x4B || tail[i + 2] != 0x05 || tail[i + 3] != 0x06) continue;
            if (i + EndRecordSize + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20)) == tail.Length) return i;
            if (fallback < 0) fallback = i;
        }
        return fallback;
    }
}
