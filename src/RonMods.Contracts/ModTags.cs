namespace RonMods.Contracts;

/// <summary>The rules for tags, in one place. Two tags that differ only in case are the same.</summary>
public static class ModTags
{
    public const int MaxLength = 30;
    public const int MaxPerMod = 20;

    public static StringComparer Comparer => StringComparer.CurrentCultureIgnoreCase;

    /// <summary>Without spaces around it, line breaks and other control characters. Null when nothing is left or it is too long.</summary>
    public static string? Clean(string? text)
    {
        if (text is null) return null;
        var tag = string.Join(' ', new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return tag.Length is 0 or > MaxLength ? null : tag;
    }
}
