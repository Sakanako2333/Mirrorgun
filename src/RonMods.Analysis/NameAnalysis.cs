using System.Globalization;
using System.Text.RegularExpressions;

namespace RonMods.Analysis;

internal enum NameRelation
{
    /// <summary>No pattern found.</summary>
    Unknown,
    /// <summary>Pieces of one mod that only work together.</summary>
    Parts,
    /// <summary>Alternative versions of the same thing.</summary>
    Alternatives,
}

/// <summary>Compares the names of files that sit side by side and says how they relate.</summary>
internal static partial class NameAnalysis
{
    private static readonly HashSet<string> PartWords = new(StringComparer.Ordinal)
    {
        "part", "pt", "main", "core", "base", "assets", "asset", "blueprints", "blueprint", "bp", "bps", "data",
        "content", "textures", "texture", "meshes", "mesh", "models", "model", "sounds", "sound", "audio", "sfx",
        "maps", "map", "materials", "anims", "animations", "shared", "common", "required", "resources", "files",
        "of", "the", "and", "code", "logic", "art",
    };

    private static readonly HashSet<string> ScaleWords = new(StringComparer.Ordinal)
    {
        "easy", "easier", "normal", "medium", "hard", "harder", "hardest", "veryhard", "very", "insane", "extreme",
        "nightmare", "casual", "low", "lower", "lowest", "moderate", "mid", "high", "higher", "highest", "max",
        "maximum", "min", "minimum", "ultra", "lite", "light", "heavy", "full", "half", "sp", "mp", "singleplayer",
        "multiplayer", "solo", "coop",
    };

    // Words that name a flavour of the same mod rather than a different mod.
    private static readonly HashSet<string> FlavourWords = new(StringComparer.Ordinal)
    {
        "vanilla", "extra", "default", "standard", "classic", "alt", "alternative", "alternate", "less", "more", "no",
        "gore", "lessgore", "nogore", "real", "realistic", "arcade", "hardcore", "lethal", "nonlethal", "slots",
        "red", "blue", "green", "yellow", "purple", "white", "black", "pink", "orange", "crimson", "graphite", "grey",
        "gray", "tan", "olive", "gold", "silver", "brown", "cyan", "dark", "bright",
    };

    private static readonly HashSet<string> AllInOneWords = new(StringComparer.Ordinal)
    {
        "aio", "allinone", "complete", "combined", "merged", "bundle",
    };

    private static readonly HashSet<string> NumberCompanions = new(StringComparer.Ordinal)
    {
        "v", "ver", "version", "x", "percent", "pct", "ms", "sec", "slots", "slot", "rounds", "rds", "rnd", "fov",
        "hz", "fps", "k",
    };

    private static readonly HashSet<string> DefaultWords = new(StringComparer.Ordinal)
    {
        "default", "normal", "medium", "moderate", "standard", "vanilla", "regular", "recommended", "main",
    };

    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+(?:\.\d+)*|[^\x00-\x7F]+", RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    [GeneratedRegex(@"^\d+(?:\.\d+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    /// <param name="AllInOneIndex">The entry that says it already contains the others ("AIO"), or -1.</param>
    public sealed record Result(NameRelation Relation, IReadOnlyList<string> Labels, int DefaultIndex, int AllInOneIndex);

    /// <param name="stems">File names without extension, already made readable.</param>
    /// <param name="markedExclusive">The author left a "choose only one" note next to the files.</param>
    public static Result Analyze(IReadOnlyList<string> stems, bool markedExclusive)
    {
        var labels = StripCommon(stems);
        var tokens = labels.Select(Tokens).ToList();
        var relation = markedExclusive ? NameRelation.Alternatives : Relate(labels, tokens);
        var allInOne = tokens.Select((t, i) => (t, i)).Where(p => IsAllInOne(p.t)).Select(p => p.i).ToList();
        return new Result(relation, labels, DefaultIndex(tokens), stems.Count > 1 && allInOne.Count == 1 ? allInOne[0] : -1);
    }

    public static List<string> Tokens(string label) =>
        // Spelled "BluePrints" it would read as the colour blue.
        Token().Matches(label.Replace("BluePrint", "Blueprint", StringComparison.Ordinal)).Select(m => m.Value.ToLowerInvariant()).ToList();

    private static bool IsAllInOne(List<string> tokens)
    {
        if (tokens.Any(AllInOneWords.Contains)) return true;
        for (var i = 0; i + 2 < tokens.Count; i++) if (tokens[i] == "all" && tokens[i + 1] == "in" && tokens[i + 2] == "one") return true;
        return false;
    }

    private static int DefaultIndex(List<List<string>> tokens)
    {
        var empty = tokens.FindIndex(t => t.Count == 0);
        if (empty >= 0) return empty;
        var named = tokens.FindIndex(t => t.Any(DefaultWords.Contains));
        return Math.Max(named, 0);
    }

    private static NameRelation Relate(IReadOnlyList<string> labels, List<List<string>> tokens)
    {
        if (labels.Count < 2) return NameRelation.Unknown;

        // Two files with the same readable name (one with "_P", one without) are builds of the same thing.
        var distinct = new List<int>();
        for (var i = 0; i < labels.Count; i++)
            if (!distinct.Any(d => string.Equals(labels[d], labels[i], StringComparison.OrdinalIgnoreCase))) distinct.Add(i);
        var hasTwins = distinct.Count < labels.Count;
        if (distinct.Count == 1) return NameRelation.Alternatives;

        var kept = distinct.Select(i => tokens[i]).ToList();
        var filled = kept.Where(t => t.Count > 0).ToList();
        var hasBase = filled.Count < kept.Count;
        if (kept.Count - filled.Count > 1 || filled.Count == 0) return NameRelation.Unknown;

        if (!hasTwins && LooksLikeParts(filled, hasBase)) return NameRelation.Parts;
        if (LooksLikeStrengths(filled, hasBase)) return NameRelation.Alternatives;

        bool Flavour(string w) => ScaleWords.Contains(w) || FlavourWords.Contains(w);
        if (filled.All(t => t.All(w => Flavour(w) || Number().IsMatch(w)) && t.Any(Flavour))
            && (filled.Count >= 2 || !filled[0].Contains("extra")))
            return NameRelation.Alternatives;

        if (LooksLikeGrid(distinct.Select(i => labels[i]).ToList()) || LooksLikeCombinations(filled, hasBase)) return NameRelation.Alternatives;

        // "THuntHigh", "THuntMax", "TerroristHuntModerate": different spellings, but each ends in a level.
        if (!hasBase && filled.All(t => ScaleWords.Contains(t[^1])) && filled.Select(t => t[^1]).Distinct().Count() == filled.Count)
            return NameRelation.Alternatives;
        return NameRelation.Unknown;
    }

    /// <summary>"High", "HighStun", "Max", "MaxStun": a few switches combined, every word used more than once.</summary>
    private static bool LooksLikeCombinations(List<List<string>> filled, bool hasBase)
    {
        if (filled.Count + (hasBase ? 1 : 0) < 4) return false;
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var tokens in filled)
            foreach (var token in tokens.Distinct()) uses[token] = uses.GetValueOrDefault(token) + 1;
        return uses.Count < filled.Count && uses.Values.All(count => count >= 2);
    }

    private static bool LooksLikeParts(List<List<string>> filled, bool hasBase)
    {
        if (filled.Count > 6) return false;
        var bareNumbers = new List<int>();
        var sawWord = false;
        foreach (var tokens in filled)
        {
            var words = 0;
            foreach (var token in tokens)
            {
                if (PartWords.Contains(token)) words++;
                else if (!(token.Length == 1 && char.IsAsciiDigit(token[0]))) return false;
            }
            if (words > 0) sawWord = true;
            else if (tokens.Count == 1) bareNumbers.Add(tokens[0][0] - '0');
            else return false;
        }
        if (bareNumbers.Count == 0) return sawWord;
        if (hasBase || bareNumbers.Count < 2 && !sawWord) return false;
        // "_1", "_2", "_3": numbered pieces. Anything else that is only a number is more likely a strength.
        bareNumbers.Sort();
        if (bareNumbers[0] > 1) return false;
        for (var i = 1; i < bareNumbers.Count; i++) if (bareNumbers[i] != bareNumbers[i - 1] + 1) return false;
        return true;
    }

    private static bool LooksLikeStrengths(List<List<string>> filled, bool hasBase)
    {
        var values = new List<double>();
        foreach (var tokens in filled)
        {
            if (tokens.Count is 0 or > 2) return false;
            var numbers = tokens.Where(t => Number().IsMatch(t)).ToList();
            if (numbers.Count != 1 || tokens.Any(t => !Number().IsMatch(t) && !NumberCompanions.Contains(t))) return false;
            values.Add(double.TryParse(numbers[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0);
        }
        if (values.Count >= 2) return true;
        // "Name" next to "Name_2" says too little; "Name" next to "Name_100" is a strength.
        return hasBase && values[0] >= 10;
    }

    /// <summary>Names like A_X, A_Y, B_X, B_Y: every combination of a few settings.</summary>
    private static bool LooksLikeGrid(IReadOnlyList<string> labels)
    {
        var rows = labels.Where(l => l.Length > 0).Select(l => l.Split(['_', '-', ' '], StringSplitOptions.RemoveEmptyEntries)).ToList();
        if (rows.Count < 4) return false;
        var width = rows[0].Length;
        if (width < 2 || rows.Any(r => r.Length != width)) return false;
        long combinations = 1;
        for (var column = 0; column < width; column++)
        {
            var distinct = rows.Select(r => r[column]).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (distinct < 2) return false;
            combinations *= distinct;
        }
        return combinations <= rows.Count + Math.Max(1, rows.Count / 3);
    }

    /// <summary>
    /// Removes what all names share at the start and at the end, cutting only at word boundaries, and returns
    /// the differing middle parts. One entry may come out empty (the plain version).
    /// </summary>
    public static List<string> StripCommon(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return [];
        if (names.Count == 1) return [Pretty(names[0])];

        var prefix = names.Min(n => n.Length);
        for (var n = 1; n < names.Count && prefix > 0; n++)
        {
            var i = 0;
            while (i < prefix && char.ToUpperInvariant(names[n][i]) == char.ToUpperInvariant(names[0][i])) i++;
            prefix = i;
        }
        while (prefix > 0 && !names.All(n => IsBoundary(n, prefix))) prefix--;
        var rest = names.Select(n => n[prefix..]).ToList();

        if (rest.All(r => r.Length > 0))
        {
            var suffix = rest.Min(r => r.Length);
            for (var n = 1; n < rest.Count && suffix > 0; n++)
            {
                var i = 0;
                while (i < suffix && char.ToUpperInvariant(rest[n][^(i + 1)]) == char.ToUpperInvariant(rest[0][^(i + 1)])) i++;
                suffix = i;
            }
            while (suffix > 0 && !rest.All(r => IsBoundary(r, r.Length - suffix))) suffix--;
            if (suffix > 0) rest = rest.Select(r => r[..^suffix]).ToList();
        }
        return rest.Select(Pretty).ToList();
    }

    private static string Pretty(string text) => text.Replace('_', ' ').Trim(' ', '-', '.', '(', ')', '[', ']');

    private static bool IsSeparator(char c) => c is '_' or '-' or ' ' or '.' or '(' or ')' or '[' or ']';

    /// <summary>True when a cut before position <paramref name="index"/> does not split a word or a number.</summary>
    private static bool IsBoundary(string text, int index)
    {
        if (index <= 0 || index >= text.Length) return true;
        var before = text[index - 1];
        var after = text[index];
        if (IsSeparator(before) || IsSeparator(after)) return true;
        if (char.IsLower(before) && char.IsUpper(after)) return true;
        return char.IsUpper(after) && index + 1 < text.Length && char.IsLower(text[index + 1]) && !char.IsLower(before);
    }
}

/// <summary>Orders "Part 2" before "Part 10".</summary>
internal sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                int si = i, sj = j;
                while (i < x.Length && char.IsAsciiDigit(x[i])) i++;
                while (j < y.Length && char.IsAsciiDigit(y[j])) j++;
                var a = x.AsSpan(si, i - si).TrimStart('0');
                var b = y.AsSpan(sj, j - sj).TrimStart('0');
                if (a.Length != b.Length) return a.Length.CompareTo(b.Length);
                var c = a.SequenceCompareTo(b);
                if (c != 0) return c;
                continue;
            }
            var cx = char.ToUpperInvariant(x[i]);
            var cy = char.ToUpperInvariant(y[j]);
            if (cx != cy) return cx.CompareTo(cy);
            i++;
            j++;
        }
        var rest = (x.Length - i).CompareTo(y.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(x, y);
    }
}
