using System.Globalization;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Analysis;

internal static partial class SourceNames
{
    private static readonly string[] KnownExtensions = [".zip", ".7z", ".rar", ".pak", ".tar", ".gz", ".ini", ".fx"];

    [GeneratedRegex(@"\s*\(\d+\)$", RegexOptions.CultureInvariant)]
    private static partial Regex BrowserCopySuffix();

    [GeneratedRegex(@"^pakchunk[^-]*-", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PakChunkPrefix();

    [GeneratedRegex(@"^(v|ver|rc|r|b|beta|alpha|hotfix|fix|final|a)?\d+[a-z]?$|^(beta|alpha|hotfix|fix|final|rc)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionWord();

    public static (string Name, string? Version, ModSource Source) Parse(string? sourceName)
    {
        var original = string.IsNullOrWhiteSpace(sourceName) ? null : sourceName.Trim();
        if (original is null) return (Tr("未命名的 Mod"), null, new ModSource(null, null, null, null, null));

        var stem = original;
        foreach (var extension in KnownExtensions)
        {
            if (!stem.EndsWith(extension, StringComparison.OrdinalIgnoreCase) || stem.Length == extension.Length) continue;
            stem = stem[..^extension.Length];
            break;
        }
        stem = BrowserCopySuffix().Replace(stem, "").Trim();

        string name = stem;
        string? version = null;
        int? modId = null;
        DateTimeOffset? uploaded = null;
        if (TryParseNewNexus(stem, out var nexusName, out var id, out var nexusVersion, out var time) || TryParseNexus(stem, out nexusName, out id, out nexusVersion, out time))
        {
            (name, modId, version, uploaded) = (nexusName, id, nexusVersion, time);
        }

        name = ReadablePakName(name);
        if (name.Length == 0) name = stem.Length > 0 ? stem : original;
        return (name, version, new ModSource(original, null, modId, version, uploaded));
    }

    /// <summary>"pakchunk99-Mods_Name_P" → "Name". Returns the input when nothing is left.</summary>
    public static string ReadablePakName(string name)
    {
        var match = PakChunkPrefix().Match(name);
        if (!match.Success) return name.Trim();
        var result = BrowserCopySuffix().Replace(name[match.Length..], "");
        if (result.EndsWith("_P", StringComparison.OrdinalIgnoreCase)) result = result[..^2];
        if (result.StartsWith("Mods_", StringComparison.OrdinalIgnoreCase)) result = result[5..];
        result = result.Trim(' ', '_', '-');
        return result.Length > 0 ? result : name.Trim();
    }

    public static string WithoutPakChunk(string name) => PakChunkPrefix().Replace(name, "");

    // "KFC HUD 9600 1 2026-12-07T14-37Z EFI1bKfQz": the names Nexus gives since autumn 2026. The time is that of the
    // upload, without the seconds. The name may end in digits itself, so the last possible mod id counts.
    [GeneratedRegex(@"^(?<name>.+)\s(?<id>[1-9]\d{0,5})\s(?<version>\S+)\s(?<time>\d{4}-\d\d-\d\dT\d\d-\d\d)Z\s[A-Za-z0-9_-]{6,14}$", RegexOptions.CultureInvariant)]
    private static partial Regex NewNexusName();

    private static bool TryParseNewNexus(string stem, out string name, out int modId, out string version, out DateTimeOffset uploaded)
    {
        (name, modId, version, uploaded) = ("", 0, "", default);
        var match = NewNexusName().Match(stem);
        if (!match.Success || !DateTimeOffset.TryParseExact(match.Groups["time"].Value, "yyyy-MM-dd'T'HH-mm", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out uploaded)) return false;
        (name, modId, version) = (match.Groups["name"].Value.Trim(), int.Parse(match.Groups["id"].Value, CultureInfo.InvariantCulture), match.Groups["version"].Value);
        return true;
    }

    /// <summary>
    /// Nexus names downloads "Name-modId-version-time", with the dots of the version turned into dashes.
    /// The name may itself contain dashes and digits, so every possible position of the mod id is scored.
    /// </summary>
    private static bool TryParseNexus(string stem, out string name, out int modId, out string version, out DateTimeOffset uploaded)
    {
        (name, modId, version, uploaded) = ("", 0, "", default);
        var parts = stem.Split('-');
        if (parts.Length < 4) return false;
        var last = parts[^1];
        if (last.Length is < 9 or > 10 || !IsDigits(last) || !long.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)) return false;
        // 2015 .. 2100: the game did not exist before, and a larger number is not a date.
        if (seconds is < 1_420_000_000 or > 4_102_444_800) return false;

        var best = -1;
        var bestPenalty = int.MaxValue;
        for (var i = 1; i <= parts.Length - 3; i++)
        {
            var id = parts[i];
            if (id.Length is 0 or > 6 || !IsDigits(id) || id[0] == '0') continue;
            if (string.Join('-', parts, 0, i).Trim().Length == 0) continue;

            var penalty = 0;
            var valid = true;
            var count = parts.Length - 2 - i;
            for (var v = i + 1; v <= parts.Length - 2 && valid; v++)
            {
                var part = parts[v];
                if (part.Length == 0 || !VersionWord().IsMatch(part)) valid = false;
                else if (!IsDigits(part)) penalty += 1;
                else if (part.Length <= 3) penalty += 0;
                else if (part.Length == 4 && part.StartsWith("20", StringComparison.Ordinal)) penalty += 1;
                else if (part.Length == 8 && part.StartsWith("20", StringComparison.Ordinal)) penalty += 1;
                else penalty += 5;
            }
            if (!valid) continue;
            if (count > 4) penalty += 2 * (count - 4);
            // A name that ends in "-1234" more likely still contains the real mod id.
            if (i >= 2 && parts[i - 1].Length >= 3 && IsDigits(parts[i - 1])) penalty += 2;
            if (penalty < bestPenalty) (best, bestPenalty) = (i, penalty);
        }
        if (best < 0) return false;

        name = string.Join('-', parts, 0, best).Trim();
        modId = int.Parse(parts[best], CultureInfo.InvariantCulture);
        version = string.Join('.', parts, best + 1, parts.Length - 2 - best);
        uploaded = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return true;
    }

    private static bool IsDigits(string text)
    {
        foreach (var c in text) if (c is < '0' or > '9') return false;
        return text.Length > 0;
    }
}
