using System.Globalization;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>Any web page can open such a link, so only exactly the expected form is accepted.</summary>
internal static class NxmParser
{
    private const int MaxLength = 2048, MaxKey = 256;

    public static NxmLink? Parse(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != "nxm" || uri.UserInfo.Length > 0 || !uri.IsDefaultPort) return null;
        if (!Is(uri.Host, "readyornot")) return null;

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || !Is(parts[0], "mods") || !Is(parts[2], "files")) return null;
        if (!TryId(parts[1], out var mod) || mod > int.MaxValue || !TryId(parts[3], out var file)) return null;

        string? key = null;
        long? expires = null, user = null;
        foreach (var pair in uri.Query.TrimStart('?').Split('&'))
        {
            var split = pair.IndexOf('=');
            if (split < 0) continue;
            var value = Uri.UnescapeDataString(pair[(split + 1)..]);
            // The web site adds more, for example where the button was; that is nobody's business here.
            switch (pair[..split].ToLowerInvariant())
            {
                case "key":
                    if (key is not null || value.Length is 0 or > MaxKey || value.Any(char.IsControl)) return null;
                    key = value;
                    break;
                case "expires":
                    if (expires is not null || !TryId(value, out var time)) return null;
                    expires = time;
                    break;
                case "user_id":
                    if (user is not null || !TryId(value, out var id)) return null;
                    user = id;
                    break;
            }
        }
        // One without the other is worth nothing.
        return key is null || expires is null ? new NxmLink((int)mod, file, null, null, user) : new NxmLink((int)mod, file, key, expires, user);
    }

    private static bool Is(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static bool TryId(string text, out long id) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
}
