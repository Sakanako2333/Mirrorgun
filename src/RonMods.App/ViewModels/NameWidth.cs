using System.Text;

namespace RonMods.App.ViewModels;

/// <summary>How much room a name takes, in Latin letters: a Chinese, Japanese or Korean character or an emoji is as wide as two.</summary>
internal static class NameWidth
{
    private const int FirstWide = 0x1100;

    public static int Of(string text) => text.EnumerateRunes().Sum(Of);

    /// <summary>As much of the beginning as fits; never half a character.</summary>
    public static string Cut(string text, int width)
    {
        var kept = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if ((width -= Of(rune)) < 0) break;
            kept.Append(rune.ToString());
        }
        return kept.ToString();
    }

    // Typographic marks such as dashes and curly quotes (U+2000 to U+206F) are narrow.
    private static int Of(Rune rune) => rune.Value < FirstWide || rune.Value is >= 0x2000 and <= 0x206F ? 1 : 2;
}
