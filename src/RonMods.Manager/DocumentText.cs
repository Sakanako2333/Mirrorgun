using System.Text;

namespace RonMods.Manager;

/// <summary>
/// Turns the bytes of a text into characters. Authors save their guides with whatever their editor uses, and a text file does not
/// say what that was. A wrong guess only looks bad: the file itself is never changed.
/// </summary>
internal static class DocumentText
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return Clean(Encoding.UTF8.GetString(bytes[3..]));
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Clean(Encoding.Unicode.GetString(bytes[2..]));
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Clean(Encoding.BigEndianUnicode.GetString(bytes[2..]));
        // Without a mark, but every second byte of English text is zero.
        if (bytes.Length >= 4 && bytes[1] == 0 && bytes[3] == 0) return Clean(Encoding.Unicode.GetString(bytes));
        try { return Clean(StrictUtf8.GetString(bytes)); }
        catch (DecoderFallbackException) { return Clean(Legacy(bytes)); }
    }

    private static string Legacy(ReadOnlySpan<byte> bytes)
    {
        // Chinese: the lead byte and the one after it both lie in the area of the everyday characters, all through the text.
        // Russian has words with an odd number of letters, and Western letters with an accent stand alone.
        int pairs = 0, broken = 0, high = 0, letters = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] < 0x80) { if (char.IsAsciiLetter((char)bytes[i])) letters++; continue; }
            if (i + 1 < bytes.Length && bytes[i] is >= 0xA1 and <= 0xF7 && bytes[i + 1] >= 0xA1) { pairs++; i++; }
            else broken++;
        }
        foreach (var b in bytes) if (b >= 0x80) high++;
        if (pairs > 0 && broken * 20 <= pairs) return Get(936).GetString(bytes);
        if (Get(932).GetString(bytes) is var japanese && japanese.Count(c => c is >= '\u3040' and <= '\u30FA') * 5 >= japanese.Count(c => c > 0x7F) && !japanese.Contains('\uFFFD')) return japanese;
        if (high > letters) return pairs > 0 && Get(950).GetString(bytes) is var traditional && IsChinese(traditional) ? traditional : Get(1251).GetString(bytes);
        return Get(1252).GetString(bytes);
    }

    private static bool IsChinese(string text) => !text.Contains('\uFFFD') && text.Count(c => c is >= '\u4E00' and <= '\u9FFF') * 10 >= text.Count(c => c > 0x7F) * 7;

    private static Encoding Get(int codePage) => CodePagesEncodingProvider.Instance.GetEncoding(codePage, EncoderFallback.ReplacementFallback, new DecoderReplacementFallback("\uFFFD"))!;

    /// <summary>A stranger wrote this: no control characters, and no marks that turn the reading direction round.</summary>
    private static string Clean(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r') { if (i + 1 < text.Length && text[i + 1] == '\n') continue; c = '\n'; }
            if ((char.IsControl(c) && c is not ('\n' or '\t')) || c is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') or '\uFEFF') continue;
            result.Append(c);
        }
        return result.ToString().Trim('\n').TrimEnd();
    }
}
