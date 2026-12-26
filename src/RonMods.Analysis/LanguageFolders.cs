using RonMods.Contracts;

namespace RonMods.Analysis;

/// <summary>
/// Paks that are the same thing in several languages: "VoiceCN" beside "VoiceJP", as folders or as file names. Nothing in
/// the paths collides, so without this the player would get all languages on top of each other.
/// </summary>
internal static class LanguageFolders
{
    public sealed record Choice(string Language, string Name, List<Item> Files);

    /// <param name="What">What the choices have in common ("Voice"); may be empty.</param>
    public sealed record Set(string What, List<Choice> Choices);

    public static List<Set> Find(List<Item> items)
    {
        var installable = items.Where(i => i.Target is not null || i.LooseVoiceFolder is not null).ToList();
        var sets = ByFolder(installable);
        if (sets.Count == 0 && ByFile(installable) is { } files) sets.Add(files);
        return sets;
    }

    private static bool IsPlainPak(Item item) => item is { Kind: FileKind.Pak, Target: not null, ScriptFolder: null };

    private static List<Set> ByFolder(List<Item> installable)
    {
        var folders = new Dictionary<string, (string Parent, int Depth, string Language, string What, string Name)>(StringComparer.Ordinal);
        foreach (var item in installable)
        {
            for (var depth = 0; depth < item.Segments.Length - 1; depth++)
            {
                var path = string.Join('/', item.Lower, 0, depth + 1) + "/";
                if (!folders.ContainsKey(path) && ModLanguage.Of(item.Segments[depth], out var rest) is { } language)
                    folders[path] = (string.Join('/', item.Lower, 0, depth), depth, language, rest, item.Segments[depth]);
            }
        }

        var result = new List<Set>();
        var used = new List<string>();
        foreach (var group in folders.GroupBy(f => (f.Value.Depth, f.Value.Parent, What: f.Value.What.ToLowerInvariant()))
                     .OrderBy(g => g.Key.Depth).ThenBy(g => g.Min(f => f.Key), StringComparer.Ordinal))
        {
            if (group.Count() < 2 || group.Select(f => f.Value.Language).Distinct().Count() != group.Count()) continue;
            if (group.Any(f => used.Any(u => f.Key.StartsWith(u, StringComparison.Ordinal)))) continue;
            var choices = group.OrderBy(f => f.Key, StringComparer.Ordinal)
                .Select(f => new Choice(f.Value.Language, f.Value.Name, installable.Where(i => string.Join('/', i.Lower).StartsWith(f.Key, StringComparison.Ordinal)).ToList())).ToList();
            // Character folders ("SWATJudge_CN") and script folders can be used side by side; real collisions are found elsewhere.
            if (choices.Any(c => !c.Files.All(IsPlainPak))) continue;
            used.AddRange(group.Select(f => f.Key));
            result.Add(new Set(group.First().Value.What, choices));
        }
        return result;
    }

    /// <summary>"x_CN_P.pak" beside "x_JP_P.pak". One pair is enough: what else is in one of these languages goes along with it.</summary>
    private static Set? ByFile(List<Item> installable)
    {
        var named = installable.Where(IsPlainPak)
            .Select(i => (Item: i, Language: ModLanguage.Of(SourceNames.ReadablePakName(Path.GetFileNameWithoutExtension(i.Name)), out var rest), What: rest))
            .Where(f => f.Language is not null).ToList();
        var languages = named.GroupBy(f => (f.Item.Dir, What: f.What.ToLowerInvariant()))
            .Select(g => g.Select(f => f.Language!).ToList()).Where(g => g.Count > 1 && g.Distinct().Count() == g.Count).SelectMany(g => g).Distinct().ToList();
        if (languages.Count < 2) return null;
        var choices = named.Where(f => languages.Contains(f.Language!)).GroupBy(f => f.Language!)
            .Select(g => new Choice(g.Key, "", g.Select(f => f.Item).ToList())).ToList();
        return new Set("", choices);
    }
}
