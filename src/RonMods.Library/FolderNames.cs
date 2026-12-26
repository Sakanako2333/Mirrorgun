using System.Text;
using RonMods.Contracts;

namespace RonMods.Library;

/// <summary>
/// Names of mod folders in the library. The name becomes part of the path the game loads paks from
/// (~mods/0001-&lt;name&gt;/x.pak), so it is plain ASCII, short and legal on Windows.
/// </summary>
internal static class FolderNames
{
    public const int MaxLength = 40;

    public static bool IsValid(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxLength) return false;
        foreach (var c in name)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) return false;
        if (name[0] == '.' || name[0] == '-') return false;
        // Also rejects a trailing dot and reserved device names such as CON or COM1.
        return SafePath.TryNormalize(name, out var normalized, out _) && normalized == name;
    }

    /// <summary>
    /// Picks a folder name: from the mod name when it has enough Latin letters or digits, otherwise from the archive
    /// file name, otherwise "mod-" plus the start of the id. A number is appended until <paramref name="isTaken"/> says no.
    /// </summary>
    public static string Create(string name, ModSource source, Guid id, Func<string, bool> isTaken)
    {
        var stem = Slug(name);
        if (!IsMeaningful(stem)) stem = Slug(Path.GetFileNameWithoutExtension(source.OriginalFileName?.Replace('\\', '/').Split('/')[^1] ?? string.Empty));
        if (!IsMeaningful(stem)) stem = source.NexusModId is { } nexus and > 0 ? $"nexus-{nexus}" : $"mod-{id:N}"[..12];
        if (!IsValid(stem)) stem = Slug("mod-" + stem);

        var candidate = stem;
        for (var n = 2; isTaken(candidate); n++)
        {
            var suffix = "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            candidate = stem[..Math.Min(stem.Length, MaxLength - suffix.Length)].TrimEnd('-', '_', '.') + suffix;
        }
        return candidate;
    }

    private static bool IsMeaningful(string slug) => slug.Count(char.IsAsciiLetterOrDigit) >= 3;

    private static string Slug(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormKD))
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '.') sb.Append(c);
            else if (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue; // accents left over from é -> e
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var slug = sb.ToString().Trim('-', '_', '.');
        while (slug.Contains("..", StringComparison.Ordinal)) slug = slug.Replace("..", ".", StringComparison.Ordinal);
        if (slug.Length > MaxLength) slug = slug[..MaxLength].TrimEnd('-', '_', '.');
        return slug;
    }
}
