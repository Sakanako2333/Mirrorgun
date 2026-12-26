using System.Globalization;
using RonMods.Contracts;

namespace RonMods.Nexus;

internal static class LinkParser
{
    private const string Game = "readyornot";
    private const int MaxLength = 2048;

    public static NexusLink? Parse(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort || uri.UserInfo.Length > 0) return null;
        if (!Is(uri.Host, "www.nexusmods.com") && !Is(uri.Host, "nexusmods.com")) return null;

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && Is(parts[0], "games")) parts = parts[1..];
        if (parts.Length < 3 || !Is(parts[0], Game) || !Is(parts[1], "mods") || !TryId(parts[2], out var modId) || modId > int.MaxValue) return null;

        long? fileId = null;
        foreach (var pair in uri.Query.TrimStart('?').Split('&'))
        {
            var split = pair.IndexOf('=');
            if (split < 0 || !Is(pair[..split], "file_id")) continue;
            // A damaged or contradictory file id must not silently become a link to the whole page.
            if (!TryId(pair[(split + 1)..], out var id) || (fileId is not null && fileId != id)) return null;
            fileId = id;
        }
        return new NexusLink((int)modId, fileId);
    }

    private static bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static bool TryId(string text, out long id) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
}
