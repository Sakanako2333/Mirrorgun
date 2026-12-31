using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using Microsoft.Win32.SafeHandles;

namespace RonMods.Paks;

/// <summary>
/// Reads little-endian values from one byte range of a file through a fixed-size window. Every read is checked
/// against the range, so sizes and counts taken from the file can never make it read elsewhere or allocate more
/// than the window.
/// </summary>
internal sealed class RegionReader(SafeFileHandle file, byte[] window)
{
    private long _position;
    private long _end;
    private long _windowStart;
    private int _windowLength;

    public long Remaining => _end - _position;
    /// <summary>In the file.</summary>
    public long Position => _position;

    public void SetRegion(long start, long length)
    {
        _position = start;
        _end = start + length;
        _windowLength = 0;
    }

    /// <summary>
    /// SHA-1 of the current region compared with the value stored in the file. The engine refuses a pak whose
    /// index does not match its hash, so a mismatch means the game cannot use the file either.
    /// </summary>
    public bool RegionMatchesSha1(ReadOnlySpan<byte> expected, CancellationToken ct)
    {
        var start = _position;
        var length = _end - _position;
#pragma warning disable CA5350 // SHA-1 is what the pak format stores; it is a checksum here, not a security boundary
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
#pragma warning restore CA5350
        long done = 0;
        var firstChunk = 0;
        while (done < length)
        {
            ct.ThrowIfCancellationRequested();
            var want = (int)Math.Min(window.Length, length - done);
            var got = ReadFully(start + done, window.AsSpan(0, want));
            if (got < want) return false;
            sha.AppendData(window, 0, got);
            if (done == 0) firstChunk = got;
            done += got;
        }

        // A region that fits the window is still in it, so parsing does not have to read it again.
        if (length <= window.Length)
        {
            _windowStart = start;
            _windowLength = firstChunk;
        }
        else
        {
            _windowLength = 0;
        }

        Span<byte> actual = stackalloc byte[20];
        return sha.TryGetHashAndReset(actual, out var written) && written == 20 && actual.SequenceEqual(expected);
    }

    public bool TryRead(int count, out ReadOnlySpan<byte> bytes)
    {
        bytes = default;
        if (count < 0 || count > window.Length || count > _end - _position) return false;
        var offset = _position - _windowStart;
        if (offset < 0 || offset + count > _windowLength)
        {
            var want = (int)Math.Min(window.Length, _end - _position);
            _windowStart = _position;
            _windowLength = ReadFully(_position, window.AsSpan(0, want));
            if (_windowLength < count) return false;
            offset = 0;
        }

        bytes = window.AsSpan((int)offset, count);
        _position += count;
        return true;
    }

    /// <summary>More than fits the window. The caller limits how much; it is checked against the range before anything is allocated.</summary>
    public bool TryReadAll(int count, out byte[] bytes)
    {
        bytes = [];
        if (count < 0 || count > _end - _position) return false;
        bytes = new byte[count];
        if (ReadFully(_position, bytes) < count) return false;
        _position += count;
        return true;
    }

    public bool TrySkip(long count)
    {
        if (count < 0 || count > _end - _position) return false;
        _position += count;
        return true;
    }

    public bool TryReadByte(out byte value)
    {
        if (TryRead(1, out var bytes))
        {
            value = bytes[0];
            return true;
        }

        value = 0;
        return false;
    }

    public bool TryReadInt32(out int value)
    {
        if (TryRead(4, out var bytes))
        {
            value = BinaryPrimitives.ReadInt32LittleEndian(bytes);
            return true;
        }

        value = 0;
        return false;
    }

    public bool TryReadInt64(out long value)
    {
        if (TryRead(8, out var bytes))
        {
            value = BinaryPrimitives.ReadInt64LittleEndian(bytes);
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Unreal string: int32 length including the terminator, positive for 8-bit text, negative for UTF-16.
    /// Fails on a missing terminator and on control characters, which no real path contains.
    /// </summary>
    public bool TryReadString(int maxChars, out string value)
    {
        value = string.Empty;
        if (!TryReadInt32(out var length)) return false;
        if (length == 0) return true;
        if (length == int.MinValue) return false;

        if (length > 0)
        {
            if (length - 1 > maxChars || !TryRead(length, out var bytes) || bytes[^1] != 0) return false;
            // The engine writes this form for ASCII only; some third-party tools store UTF-8.
            return TryDecode(bytes[..^1], out value);
        }

        var units = -length;
        if (units - 1 > maxChars || units > window.Length / 2 || !TryRead(units * 2, out var wide)) return false;
        if (wide[^1] != 0 || wide[^2] != 0) return false;
        wide = wide[..^2];
        if (BitConverter.IsLittleEndian)
        {
            var chars = MemoryMarshal.Cast<byte, char>(wide);
            if (chars.ContainsAnyInRange('\0', '\u001f')) return false;
            value = new string(chars);
        }
        else
        {
            var chars = new char[units - 1];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(wide[(i * 2)..]);
                if (chars[i] < ' ') return false;
            }

            value = new string(chars);
        }

        return true;
    }

    /// <summary>The other form of a string, since pak version 12: int32 number of bytes, then UTF-8 without a terminator.</summary>
    public bool TryReadUtf8(int maxBytes, out string value)
    {
        value = string.Empty;
        return TryReadInt32(out var length) && length >= 0 && length <= maxBytes && TryRead(length, out var bytes) && TryDecode(bytes, out value);
    }

    private static bool TryDecode(ReadOnlySpan<byte> bytes, out string value)
    {
        value = string.Empty;
        if (bytes.ContainsAnyInRange((byte)0, (byte)31)) return false;
        value = Ascii.IsValid(bytes) ? Encoding.ASCII.GetString(bytes)
            : Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes)
            : Encoding.Latin1.GetString(bytes);
        return true;
    }

    private int ReadFully(long offset, Span<byte> destination)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = RandomAccess.Read(file, destination[total..], offset + total);
            if (read <= 0) break;
            total += read;
        }

        return total;
    }
}
