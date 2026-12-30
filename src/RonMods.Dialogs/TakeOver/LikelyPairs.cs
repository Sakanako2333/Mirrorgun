using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Dialogs.TakeOver;

/// <summary>
/// Which paks and scripts have names that sound like one mod. Of real mods with both, three in four are found, and about one hint in a game with
/// 60 mods is wrong. Good enough to be offered, not to be done without asking.
/// </summary>
internal static partial class LikelyPairs
{
    private const int MostInOne = 6;

    /// <summary>In the names of many mods that have nothing to do with each other.</summary>
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "mods", "mod", "the", "ron", "main", "pak", "windows", "ready", "or", "not", "fix", "new", "for", "and", "of", "menu", "weapon", "weapons", "gun", "swat", "ai", "lib",
        "shared", "ui", "pack", "core", "bp", "ver", "version", "update", "scripts", "ue4ss",
    };

    [GeneratedRegex(@"pakchunk\d*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Chunk();

    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", RegexOptions.CultureInvariant)]
    private static partial Regex Hump();

    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Gap();

    private static string[] Words(string name) =>
        [.. Gap().Split(Hump().Replace(Chunk().Replace(name, " "), " ")).Where(w => w.Length > 0 && !w.All(char.IsAsciiDigit)).Select(w => w.ToLowerInvariant())];

    public static bool Alike(string a, string b)
    {
        var (x, y) = (Words(a), Words(b));
        static string Own(IEnumerable<string> words) => string.Concat(words.Where(w => !Common.Contains(w)));
        // With the common words as well: "WeaponsFree" in "zz_WeaponsFree_Scoring".
        static bool Within(string p, string q, int least) => Math.Min(p.Length, q.Length) >= least && (p.Contains(q, StringComparison.Ordinal) || q.Contains(p, StringComparison.Ordinal));
        return Within(Own(x), Own(y), 5) || (Own(x).Length > 0 && Own(y).Length > 0 && Within(string.Concat(x), string.Concat(y), 8))
            || x.Where(w => w.Length >= 4 && !Common.Contains(w)).Intersect(y).Count() >= 2;
    }

    /// <summary>Groups in which each one sounds like another. A long chain says more about the author than about a mod.</summary>
    public static IReadOnlyList<IReadOnlyList<HandPlacedMod>> Find(IReadOnlyList<HandPlacedMod> mods)
    {
        var group = Enumerable.Range(0, mods.Count).ToArray();
        for (var i = 0; i < mods.Count; i++)
            for (var j = 0; j < i; j++)
                if (group[i] != group[j] && Alike(mods[i].Name, mods[j].Name))
                {
                    var (from, to) = (group[i], group[j]);
                    for (var k = 0; k < group.Length; k++) if (group[k] == from) group[k] = to;
                }
        return [.. Enumerable.Range(0, mods.Count).GroupBy(i => group[i]).Where(g => g.Count() is > 1 and <= MostInOne).Select(g => (IReadOnlyList<HandPlacedMod>)[.. g.Select(i => mods[i])])];
    }
}
