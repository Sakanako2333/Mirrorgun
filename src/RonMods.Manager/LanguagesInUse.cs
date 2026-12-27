using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// A patch can bring the same thing for several voice packs, one per language. All of it is in the library, and what goes
/// into the game follows the voice pack that is on. Players change the voices and do not think of the patch.
/// </summary>
internal sealed partial record ImportMatch
{
    /// <param name="languages">Per mod with files in several languages the ones that go into the game; may be empty.</param>
    public static List<ModPackage> OnlyLanguagesInUse(IReadOnlyList<ModPackage> enabledInOrder, IReadOnlyList<ModPackage> library, Dictionary<Guid, IReadOnlyList<string>> languages)
    {
        if (!enabledInOrder.Any(HasLanguages)) return [.. enabledInOrder];
        var on = enabledInOrder.Select(m => m.Id).ToHashSet();
        var known = library.Select(m => Installed(m, on.Contains(m.Id))).ToList();
        return enabledInOrder.Select(mod =>
        {
            if (!HasLanguages(mod)) return mod;
            var files = mod.InstallFiles.Where(f => f.Language is not null).Select(f => new LanguageFile(f.LibraryPath, KeyOf(f.LibraryPath, f.Kind, f.Target), f.Language!)).ToList();
            var used = Used(files, Installed(mod, true), known.Where(k => k.Mod.Id != mod.Id).ToList());
            languages[mod.Id] = files.Where(f => used.Contains(f.Path)).Select(f => f.Language.Language).Distinct().ToList();
            var targets = new HashSet<InstallTarget>();
            // Both voices on at once: a file that comes in every language can still be there only once.
            return mod with { Files = [.. mod.Files.Where(f => f.Language is null || !f.Selected || (used.Contains(f.LibraryPath) && targets.Add(f.Target!)))] };
        }).ToList();
    }

    private static bool HasLanguages(ModPackage mod) => mod.InstallFiles.Any(f => f.Language is not null);

    /// <summary>Files that follow others do not count as in use themselves: two patches would keep each other on.</summary>
    private static Known Installed(ModPackage mod, bool enabled) =>
        new(mod, enabled, FilesOf(mod.InstallFiles.Where(f => f.Language is null).Select(f => (f.LibraryPath, f.Kind, f.Target, f.Size))),
            mod.Source.OriginalFileName is { Length: > 0 } original ? [mod.Name.Trim(), original] : [mod.Name.Trim()]);

    private sealed record LanguageFile(string Path, string Key, FileLanguage Language);

    private static HashSet<string> Used(List<LanguageFile> files, Known self, List<Known> others)
    {
        var on = others.Where(o => o.Enabled).ToList();
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in files.GroupBy(f => f.Language.Group, StringComparer.Ordinal))
        {
            // Files that come in every language say nothing about the language.
            var common = group.GroupBy(f => f.Key).Where(g => g.Select(f => f.Language.Language).Distinct().Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            bool Replaces(LanguageFile f) => !common.Contains(f.Key) && on.Any(o => o.Files.ContainsKey(f.Key));
            // The voice pack this belongs to is there but off, or a part of it the player does not want.
            bool Unwanted(LanguageFile f) => !common.Contains(f.Key) && !Replaces(f) && (others.Any(o => o.Files.ContainsKey(f.Key))
                // Main voices in one language and chatter in the other: the chatter that is on is not to get a twin.
                || group.Any(g => g.Language.Language != f.Language.Language && Replaces(g) && What(g) == What(f)));
            var languages = group.Select(f => f.Language.Language).Distinct().ToList();
            var best = Only(languages, l => group.Count(f => f.Language.Language == l && Replaces(f)))
                ?? Only(languages, l => on.Count(o => Belongs(o, self) && o.Names.Any(n => ModLanguage.Of(n, out _) == l)));
            result.UnionWith(group.Where(f => Replaces(f) || (f.Language.Language == best && !Unwanted(f))).Select(f => f.Path));
        }
        return result;

        static string What(LanguageFile file) => ModLanguage.Of(Path.GetFileNameWithoutExtension(file.Path), out var rest) is null ? file.Path : rest.ToLowerInvariant();

        static string? Only(List<string> languages, Func<string, int> score)
        {
            var scores = languages.Select(l => (Language: l, Score: score(l))).OrderByDescending(s => s.Score).ToList();
            return scores[0].Score > 0 && (scores.Count == 1 || scores[1].Score < scores[0].Score) ? scores[0].Language : null;
        }
    }

    private static bool Belongs(Known other, Known self)
    {
        if (self.Mod.Source.NexusModId is { } page && other.Mod.Source.NexusModId == page) return true;
        static string First(string text) => Spaced(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return self.Names.Select(First).Any(f => f.Length >= 5 && other.Names.Any(n => string.Equals(First(n), f, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The answer a patch starts with: keep every language, and follow the voices that are on.</summary>
    private static VariantGroup WithAutomatic(VariantGroup group, PackageAnalysis analysis, List<Known> known, bool selected)
    {
        var languages = group.Options.Where(o => o.Language is not null).ToList();
        if (group.Mode != SelectionMode.ExactlyOne || languages.Count < 2) return group;
        var keys = Keys(analysis);
        var files = languages.SelectMany(o => o.SourcePaths.Select(p => new LanguageFile(p, keys[p], new FileLanguage(group.Id, o.Language!)))).ToList();
        var self = new Known(new ModPackage(Guid.Empty, analysis.SuggestedName, "", null, analysis.Source, default, [], null), true, [], [analysis.SuggestedName.Trim()]);
        var used = Used(files, self, known.Select(k => Installed(k.Mod, k.Enabled)).ToList());
        var now = files.Where(f => used.Contains(f.Path)).Select(f => f.Language.Language).Distinct().Select(ModLanguage.DisplayName).ToList();
        var title = now.Count > 0 ? Trf($"自动：跟着启用的语音包换（现在是{string.Join(Tr("、"), now)}）") : Tr("自动：跟着启用的语音包换（现在没有启用对应的语音包）");
        var automatic = new VariantOption(group.Id + ".auto", title, [.. files.Select(f => f.Path).Distinct()], selected) { FollowsLanguage = true };
        return group with { Options = [automatic, .. group.Options.Select(o => selected ? o with { SelectedByDefault = false } : o)] };
    }
}
