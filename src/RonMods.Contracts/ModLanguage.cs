using System.Text.RegularExpressions;

namespace RonMods.Contracts;

/// <summary>Finds the spoken language in a file or folder name: "VoiceCN" and "VoiceJP" are the same thing in two languages.</summary>
public static partial class ModLanguage
{
    // Two letters only where they are no ordinary word in a mod name ("it", "de", "es" and "no" are).
    private static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
    {
        ["cn"] = "zh", ["zh"] = "zh", ["chs"] = "zh", ["chn"] = "zh", ["zhcn"] = "zh", ["chinese"] = "zh", ["中文"] = "zh", ["国语"] = "zh", ["中配"] = "zh", // zh only
        ["cht"] = "zh-tw", ["tw"] = "zh-tw", ["繁中"] = "zh-tw", // zh only
        ["jp"] = "ja", ["ja"] = "ja", ["jpn"] = "ja", ["japanese"] = "ja", ["日文"] = "ja", ["日语"] = "ja", ["日配"] = "ja", // zh only
        ["en"] = "en", ["eng"] = "en", ["english"] = "en", ["英文"] = "en", ["英语"] = "en", ["英配"] = "en", // zh only
        ["kr"] = "ko", ["ko"] = "ko", ["kor"] = "ko", ["korean"] = "ko", ["韩文"] = "ko", ["韩语"] = "ko", ["韩配"] = "ko", // zh only
        ["ru"] = "ru", ["rus"] = "ru", ["russian"] = "ru", ["俄语"] = "ru", ["俄文"] = "ru", // zh only
        ["german"] = "de", ["french"] = "fr", ["spanish"] = "es", ["italian"] = "it", ["polish"] = "pl", ["portuguese"] = "pt",
    };

    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+|[^\x00-\x7F]+", RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    /// <summary>The language of a name that has exactly one, or null. <paramref name="rest"/> is the name without it and without numbers.</summary>
    public static string? Of(string name, out string rest)
    {
        string? found = null;
        var others = new List<string>();
        foreach (Match match in Token().Matches(name))
        {
            var word = match.Value.ToLowerInvariant();
            // Nor the V of "V10".
            if (char.IsAsciiDigit(word[0]) || (word == "v" && match.Index + 1 < name.Length && char.IsAsciiDigit(name[match.Index + 1]))) continue;
            var left = "";
            // Chinese has no spaces between words.
            if (word[0] > 127 && Words.Keys.FirstOrDefault(w => w[0] > 127 && word.Contains(w, StringComparison.Ordinal)) is { } part)
                (word, left) = (part, word.Replace(part, "", StringComparison.Ordinal));
            if (left.Length > 0) others.Add(left);
            if (!Words.TryGetValue(word, out var language)) others.Add(match.Value);
            else if (found is null) found = language;
            else if (found != language)
            {
                // "Chinese_to_English": no telling which one it is.
                rest = name;
                return null;
            }
        }
        rest = found is null ? name : string.Join(' ', others);
        return found;
    }

    public static string DisplayName(string language) => language switch
    {
        "zh" => Tr("中文"),
        "zh-tw" => Tr("繁体中文"),
        "ja" => Tr("日文"),
        "en" => Tr("英文"),
        "ko" => Tr("韩文"),
        "ru" => Tr("俄文"),
        "de" => Tr("德文"),
        "fr" => Tr("法文"),
        "es" => Tr("西班牙文"),
        "it" => Tr("意大利文"),
        "pl" => Tr("波兰文"),
        "pt" => Tr("葡萄牙文"),
        _ => language,
    };
}
