using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>Finds the answers given for one version of a mod again in the next one, where folders and numbers may be called differently.</summary>
internal static partial class ChoiceMatch
{
    [GeneratedRegex(@"\b(v|ver|version)\s?\d+(\.\d+)*[a-z]?\b|\b\d+(\.\d+)+[a-z]?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Version();

    private static string Plain(string title) => string.Concat(Version().Replace(title.Replace('_', ' ').Replace('-', ' '), " ").Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>The question of an update with the answer that is in use now; null when it does not say.</summary>
    public static VariantGroup? AsBefore(VariantGroup group, ModPackage mod)
    {
        var options = group.Options.Where(o => !o.FollowsLanguage).ToList();
        var choice = new ModChoice(group.Id, group.Title, group.Mode, [.. options.Select(o => new ModOption(o.Id, o.Title, o.SourcePaths, o.SelectedByDefault))]);
        return Carry(mod.Choices, choice).Picked is { } picked ? group with { Options = [.. group.Options.Select(o => o with { SelectedByDefault = picked.Contains(o.Id) })] } : null;
    }

    /// <returns>
    /// The options to pick, or null to leave the ones that are picked. Known: the old version had this question. Without an answer
    /// to a known question the picked option is gone.
    /// </returns>
    public static (IReadOnlySet<string>? Picked, bool Known) Carry(IReadOnlyList<ModChoice> before, ModChoice choice)
    {
        var best = before.Where(b => b.Mode == choice.Mode).Select(b => (Choice: b, Pairs: Pairs(b.Options, choice.Options)))
            .Where(b => b.Pairs.Any(p => p.Value.Files.Count > 0)).OrderByDescending(b => b.Pairs.Count).FirstOrDefault();
        if (best.Choice is null) return (null, false);
        if (choice.Mode == SelectionMode.ExactlyOne)
            return best.Pairs.FirstOrDefault(p => p.Value.Picked).Key is { } same ? (new HashSet<string> { same.Id }, true) : (null, true);
        // A part that is new starts as the import has it.
        return (choice.Options.Where(o => best.Pairs.TryGetValue(o, out var old) ? old.Picked : o.Picked).Select(o => o.Id).ToHashSet(), true);
    }

    /// <summary>For the options of the new version the one each continues. What fits two of them is no answer.</summary>
    private static Dictionary<ModOption, ModOption> Pairs(IReadOnlyList<ModOption> before, IReadOnlyList<ModOption> after)
    {
        var result = new Dictionary<ModOption, ModOption>(ReferenceEqualityComparer.Instance);
        var oldFiles = Own(before);
        var newFiles = Own(after);
        Func<ModOption, ModOption, bool>[] rules =
        [
            (a, b) => a.Files.Count == 0 && b.Files.Count == 0,
            (a, b) => a.Files.Count > 0 && b.Files.Count > 0 && string.Equals(a.Title, b.Title, StringComparison.OrdinalIgnoreCase),
            (a, b) => oldFiles[a].Overlaps(newFiles[b]),
            (a, b) => a.Files.Count > 0 && b.Files.Count > 0 && Plain(a.Title) is { Length: > 0 } title && title == Plain(b.Title),
        ];
        foreach (var fits in rules)
        {
            var oldLeft = before.Where(o => !result.Values.Contains(o, ReferenceEqualityComparer.Instance)).ToList();
            var newLeft = after.Where(o => !result.ContainsKey(o)).ToList();
            foreach (var option in newLeft)
                if (oldLeft.Where(o => fits(o, option)).ToList() is [var only] && newLeft.Count(o => fits(only, o)) == 1) result[option] = only;
        }
        return result;
    }

    /// <summary>Per option the files that no other option has.</summary>
    private static Dictionary<ModOption, HashSet<string>> Own(IReadOnlyList<ModOption> options)
    {
        var uses = options.SelectMany(o => o.Files.Distinct(StringComparer.OrdinalIgnoreCase)).CountBy(f => f, StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<ModOption, HashSet<string>>(ReferenceEqualityComparer.Instance);
        foreach (var option in options) result[option] = option.Files.Where(f => uses[f] == 1).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return result;
    }
}
