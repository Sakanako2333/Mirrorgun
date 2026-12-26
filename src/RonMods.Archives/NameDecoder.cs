using System.Text;
using SharpCompress.Common;

namespace RonMods.Archives;

/// <summary>
/// File names in zip and rar4 are raw bytes in whatever code page the author's Windows used.
/// SharpCompress decodes them one at a time, so the bytes are carried through it untouched (as lone
/// surrogates) and decoded afterwards, when all names of the archive are known.
/// </summary>
internal static class NameDecoder
{
    private const char Carrier = '\uDC00';

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Lazy<Encoding?[]> Legacy = new(LoadLegacy);

    // Index into Legacy.
    private const int Gbk = 0, Cp866 = 1, Cp1251 = 2, ShiftJis = 3, Big5 = 4, Korean = 5, Cp437 = 6;

    public static ArchiveEncoding CreateEncoding() => new() { CustomDecoder = Carry };

    private static string Carry(byte[] bytes, int start, int length, EncodingType type)
    {
        var span = bytes.AsSpan(start, length);
        if (type == EncodingType.UTF8)
        {
            try { return StrictUtf8.GetString(span); }
            catch (DecoderFallbackException) { }
        }
        if (!span.ContainsAnyInRange((byte)0x80, (byte)0xFF)) return Encoding.Latin1.GetString(span);
        return string.Create(length, (bytes, start), static (chars, state) =>
        {
            for (var i = 0; i < chars.Length; i++)
            {
                var b = state.bytes[state.start + i];
                // 0x5C is the second byte of many GBK and Shift-JIS characters; hidden so nothing treats it as a separator.
                chars[i] = b >= 0x80 || b == 0x5C ? (char)(Carrier + b) : (char)b;
            }
        });
    }

    /// <summary>Turns the keys SharpCompress returned into real names. The result depends only on the keys.</summary>
    public static string[] Decode(IReadOnlyList<string> keys)
    {
        var result = new string[keys.Count];
        var undecided = new List<(int Index, byte[] Bytes)>();
        for (var i = 0; i < keys.Count; i++)
        {
            if (!TryGetCarriedBytes(keys[i], out var bytes)) { result[i] = keys[i]; continue; }
            try { result[i] = StrictUtf8.GetString(bytes); }
            catch (DecoderFallbackException) { undecided.Add((i, bytes)); }
        }
        if (undecided.Count > 0)
        {
            var encoding = Choose(undecided.Select(u => u.Bytes).ToList());
            foreach (var (index, bytes) in undecided) result[index] = encoding.GetString(bytes);
        }
        return result;
    }

    private static bool TryGetCarriedBytes(string key, out byte[] bytes)
    {
        bytes = [];
        var carried = false;
        foreach (var c in key)
        {
            if (c < 0x80) continue;
            if (c is >= (char)(Carrier + 0x80) and <= (char)(Carrier + 0xFF) or (char)(Carrier + 0x5C)) carried = true;
            else return false;
        }
        if (!carried) return false;
        bytes = new byte[key.Length];
        for (var i = 0; i < key.Length; i++) bytes[i] = (byte)(key[i] < 0x80 ? key[i] : key[i] - Carrier);
        return true;
    }

    /// <summary>One code page for the whole archive: names from one packer share it, and more text makes the guess safer.</summary>
    private static Encoding Choose(List<byte[]> names)
    {
        var legacy = Legacy.Value;
        var high = names.Sum(n => n.Count(b => b >= 0x80));
        var cyrillic1251 = legacy[Cp1251] is not null && names.All(n => n.All(b => b < 0x80 || b >= 0xC0 || b is 0xA8 or 0xB8));
        var cyrillic866 = legacy[Cp866] is not null && high >= 3 && names.All(n => n.All(b => b < 0x80 || b is <= 0xAF or >= 0xE0 and <= 0xF1));
        var gbkValid = Decodes(legacy[Gbk], names);

        // Lower-case Russian in Windows-1251 is also valid GBK. Real Chinese names almost never consist
        // only of bytes from C0 up once there are a few characters, so a long run of them is taken as Russian.
        if (cyrillic1251 && high >= 12) return legacy[Cp1251]!;
        if (gbkValid && names.All(IsCommonChinese)) return legacy[Gbk]!;
        if (cyrillic866) return legacy[Cp866]!;
        if (cyrillic1251) return legacy[Cp1251]!;
        if (gbkValid) return legacy[Gbk]!;
        foreach (var index in (int[])[ShiftJis, Big5, Korean])
        {
            if (Decodes(legacy[index], names)) return legacy[index]!;
        }
        return legacy[Cp437] ?? Encoding.Latin1;
    }

    private static bool Decodes(Encoding? encoding, List<byte[]> names)
    {
        if (encoding is null) return false;
        try
        {
            foreach (var name in names) encoding.GetCharCount(name);
            return true;
        }
        catch (DecoderFallbackException) { return false; }
    }

    /// <summary>Every double-byte character lies in the GB2312 area (symbols and the 6763 everyday characters).</summary>
    private static bool IsCommonChinese(byte[] name)
    {
        for (var i = 0; i < name.Length; i++)
        {
            var lead = name[i];
            if (lead < 0x80) continue;
            if (++i >= name.Length) return false;
            var trail = name[i];
            if (lead is not (>= 0xA1 and <= 0xA9 or >= 0xB0 and <= 0xF7) || trail is < 0xA1 or > 0xFE) return false;
        }
        return true;
    }

    private static Encoding?[] LoadLegacy()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return [Load(936), Load(866), Load(1251), Load(932), Load(950), Load(949), Load(437)];

        static Encoding? Load(int codePage)
        {
            try { return Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return null; }
        }
    }
}
