using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Compares a package with the mods in the library: is it a newer version, a patch, or another file of the same Nexus
/// page? Players click through the import window, so what it starts with has to be right. In doubt the answer is the one
/// that loses nothing: a mod of its own.
/// </summary>
internal sealed partial record ImportMatch
{
    /// <summary>A mod in the library with what the comparison needs.</summary>
    private sealed record Known(ModPackage Mod, bool Enabled, Dictionary<string, long> Files, string[] Names)
    {
        public long Size { get; } = Files.Values.Sum();
        public bool SaysPatch { get; } = Names.Any(n => PatchWord().IsMatch(Spaced(n)));
    }

    public required PackageAnalysis Analysis { get; init; }
    public ModPackage? Existing { get; private init; }
    public ExistingRelation Relation { get; private init; }
    public IReadOnlyDictionary<string, PatchedMod> PatchFor { get; private init; } = new Dictionary<string, PatchedMod>();

    [GeneratedRegex(@"\b(update\s*pack|patch|hotfix)\b|补丁|補丁|增量|更新包|修复包", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PatchWord();

    [GeneratedRegex(@"\b(v|ver|version)\s?\d+(\.\d+)*[a-z]?\b|\b\d+(\.\d+)+[a-z]?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionInName();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Digits();

    /// <param name="hints">Names around the package, such as the folder a dropped folder lies in.</param>
    /// <param name="readName">Takes the Nexus additions off a file name.</param>
    public static ImportMatch Find(PackageAnalysis analysis, IReadOnlyList<ModPackage> library, IReadOnlySet<Guid> enabled, IEnumerable<string> hints, Func<string, string> readName)
    {
        if (analysis.IsLoaderOnly || analysis.IsBankLoaderOnly || analysis.IsReShadeOnly) return new ImportMatch { Analysis = analysis };
        var known = library.Select(m => KnownOf(m, enabled.Contains(m.Id), m.Source.OriginalFileName is { Length: > 0 } original ? [m.Name.Trim(), readName(original)] : [m.Name.Trim()])).ToList();
        var own = FilesOf(analysis.Files.Where(f => f.Kind.CanDeploy() && Tells(f.Kind) && (f.Target is not null || f.Kind == FileKind.VoiceOver)).Select(f => (f.SourcePath, f.Kind, f.Target, f.Size)));
        var name = analysis.SuggestedName.Trim();
        var saysPatch = hints.Append(name).Any(h => PatchWord().IsMatch(Spaced(h)));

        var patched = Patched(own, saysPatch, known);
        var (existing, relation) = FindExisting(analysis, name, own, known, patched);

        var issues = analysis.Issues.ToList();
        var variants = analysis.Variants;
        if (patched.Count > 0)
        {
            variants = variants.Select(v => TickKnown(v, analysis, known)).ToList();
            // The doubt was about paks that may exclude each other. These are in use together already.
            if (variants.Where(v => v.Mode == SelectionMode.AnyNumber).SelectMany(v => v.Options).All(o => o.SelectedByDefault))
                issues.RemoveAll(i => i.Code == IssueCode.PossiblyExclusive);
            if (known.Any(k => string.Equals(k.Mod.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)) && !PatchWord().IsMatch(Spaced(name)))
                analysis = analysis with { SuggestedName = Trf($"{name}（补丁）") };
        }
        else if (saysPatch && own.Count > 0 && !(existing is not null && relation == ExistingRelation.SameMod))
        {
            issues.Add(new AnalysisIssue(IssueSeverity.Info, IssueCode.PatchWithoutMod,
                Tr("从名字看，这是补丁或更新包，但 mod 库里没有它要配合的 mod。如果作者要求先装完整的 mod，请先导入那个。"), []));
        }

        if (existing is not null && relation == ExistingRelation.SameMod)
        {
            variants = variants.Select(v => ChoiceMatch.AsBefore(v, existing.Mod) ?? AsInstalled(v, existing.Mod)).ToList();
            var stale = known.Where(k => k != existing && k.Enabled && Patched(k.Files, k.SaysPatch, known.Where(o => o != k).ToList()).Contains(existing)).ToList();
            if (stale.Count > 0)
            {
                issues.Add(new AnalysisIssue(IssueSeverity.Warning, IssueCode.OldPatchStaysOnTop,
                    Trf($"{Names(stale)}像是给现在这个版本的补丁。更新以后它仍然生效，会用旧文件盖过新版本。更新后请停用它，除非作者说新版本还要用。"), []));
            }
        }
        var related = known.Where(k => patched.Contains(k) || IsRelated(k, analysis, name)).ToList();
        if (patched.Count > 0)
        {
            // Whoever picked one language for the patch before gets that one again.
            var picked = existing is { Mod.Source.IsPatch: not null } && relation == ExistingRelation.SameMod && !HasLanguages(existing.Mod);
            variants = variants.Select(v => WithAutomatic(picked ? v : InUsersLanguage(v, analysis, known, related, true), analysis, [.. known.Where(k => relation != ExistingRelation.SameMod || k != existing)], !picked)).ToList();
        }
        else variants = variants.Select(v => InUsersLanguage(v, analysis, known, related, false)).ToList();

        return new ImportMatch { Analysis = analysis with { Issues = issues, Variants = variants }, Existing = existing?.Mod, Relation = relation, PatchFor = patched.Count > 0 ? Covered(analysis, known) : new Dictionary<string, PatchedMod>() };
    }

    private static Known KnownOf(ModPackage mod, bool enabled, params string[] names) =>
        new(mod, enabled, FilesOf(mod.InstallFiles.Where(f => Tells(f.Kind)).Select(f => (f.LibraryPath, f.Kind, f.Target, f.Size))), names);

    /// <summary>
    /// Whether a mod in the library is a patch for some of the others. Without the player's answer only a clear case
    /// counts: it is called one, or is a small part of a mod of the same page.
    /// </summary>
    public static bool IsPatch(ModPackage mod, IReadOnlyList<ModPackage> others)
    {
        if (mod.Source.IsPatch is { } said) return said;
        static Known Of(ModPackage m) => KnownOf(m, true, m.Source.OriginalFileName is { Length: > 0 } original ? [m.Name.Trim(), original] : [m.Name.Trim()]);
        var self = Of(mod);
        var candidates = others.Where(o => o.Id != mod.Id && (self.SaysPatch || (mod.Source.NexusModId is { } page && o.Source.NexusModId == page))).Select(Of).ToList();
        return Patched(self.Files, self.SaysPatch, candidates).Count > 0;
    }

    /// <summary>Whether <paramref name="mod"/> is a patch for just this other one, by what the player said, its name or its files.</summary>
    public static bool IsPatchOf(ModPackage mod, ModPackage other)
    {
        if (mod.Source.IsPatch == false || other.Source.IsPatch == true) return false;
        static Known Of(ModPackage m) => KnownOf(m, true, m.Source.OriginalFileName is { Length: > 0 } original ? [m.Name.Trim(), original] : [m.Name.Trim()]);
        var (self, whole) = (Of(mod), Of(other));
        if (whole.SaysPatch) return false;
        var samePage = mod.Source.NexusModId is { } page && other.Source.NexusModId == page;
        var says = self.SaysPatch || mod.Source.IsPatch == true;
        if (!says && !samePage) return false;
        if (Patched(self.Files, says, [whole]).Count > 0) return true;
        // Its paks can have names of their own: then the page or the name has to say what it is for.
        var name = WithoutVersion(other.Name);
        return says && (samePage || (name.Length >= 5 && WithoutVersion(mod.Name).Contains(name, StringComparison.Ordinal)));
    }

    private static string Names(IEnumerable<Known> mods) => string.Join(Tr("、"), mods.Select(m => Trf($"“{m.Mod.Name}”")));

    /// <summary>Everybody brings the same few hundred shaders, so they say nothing about which mod it is.</summary>
    private static bool Tells(FileKind kind) => kind is not (FileKind.Ue4ssCore or FileKind.ReShadeShader);

    /// <summary>Paks count by file name, because authors keep it from version to version; the rest by its place in the game.</summary>
    private static Dictionary<string, long> FilesOf(IEnumerable<(string Path, FileKind Kind, InstallTarget? Target, long Size)> files)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var file in files) result[KeyOf(file.Path, file.Kind, file.Target)] = file.Size;
        return result;
    }

    private static string KeyOf(string path, FileKind kind, InstallTarget? target) =>
        kind == FileKind.Pak || target is null ? path[(path.LastIndexOf('/') + 1)..].ToLowerInvariant() : target.Key;

    private static string Spaced(string name) => name.Replace('_', ' ').Replace('-', ' ');

    /// <summary>"Char V9" and "Char V10" are one line of versions, "Part 1" and "Part 2" are not.</summary>
    private static string WithoutVersion(string name) =>
        string.Concat(VersionInName().Replace(Spaced(name), " ").Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>The mods this is a patch for: it brings some of their files, and most of what it brings is theirs.</summary>
    private static List<Known> Patched(Dictionary<string, long> own, bool saysPatch, List<Known> known)
    {
        var size = own.Values.Sum();
        bool Part(Known mod)
        {
            var shared = mod.Files.Where(f => own.ContainsKey(f.Key)).ToList();
            if (shared.Count == 0 || shared.Count == mod.Files.Count) return false;
            // Without a word from the author: clearly less than the whole mod. A new version may well drop a file or two.
            return saysPatch || (shared.Sum(f => f.Value) * 2 < mod.Size && size * 2 < mod.Size);
        }

        // Several versions of one mod can be in the library. The one in use counts, then the newest.
        var parts = known.Where(Part).OrderByDescending(k => k.Enabled).ThenByDescending(k => k.Mod.ImportedAt).ToList();
        var owners = new HashSet<Known>();
        var theirs = 0;
        foreach (var file in own.Keys)
        {
            if (known.Any(k => k.Files.ContainsKey(file))) theirs++;
            if (parts.FirstOrDefault(p => p.Files.ContainsKey(file)) is { } owner) owners.Add(owner);
        }
        return saysPatch || theirs * 2 >= own.Count ? parts.Where(owners.Contains).ToList() : [];
    }

    /// <summary>Whose file each file covers: a mod in use before one that is not, a whole mod before an earlier patch for it, the newest first.</summary>
    private static Dictionary<string, PatchedMod> Covered(PackageAnalysis analysis, List<Known> known)
    {
        var sorted = known.OrderByDescending(k => k.Enabled).ThenBy(k => k.SaysPatch).ThenByDescending(k => k.Mod.ImportedAt).ToList();
        var result = new Dictionary<string, PatchedMod>(StringComparer.Ordinal);
        foreach (var (path, key) in Keys(analysis))
            if (sorted.FirstOrDefault(k => k.Files.ContainsKey(key)) is { } mod) result[path] = new PatchedMod(mod.Mod, mod.Enabled);
        return result;
    }

    private static (Known? Mod, ExistingRelation Relation) FindExisting(PackageAnalysis analysis, string name, Dictionary<string, long> own, List<Known> known, List<Known> patched)
    {
        var line = WithoutVersion(name);
        var presets = PresetsOf(own.Keys);
        var loose = own.Keys.Select(Loose).ToHashSet(StringComparer.Ordinal);
        bool SameName(Known k) => string.Equals(k.Mod.Name.Trim(), name, StringComparison.OrdinalIgnoreCase);
        bool SameLine(Known k) => line.Length > 0 && k.Names.Any(n => WithoutVersion(n) == line);
        int Shared(Known k) => k.Files.Keys.Count(own.ContainsKey);
        int LooselyShared(Known k) => k.Files.Keys.Count(f => loose.Contains(Loose(f)));
        ExistingRelation Judge(Known k)
        {
            if (patched.Contains(k)) return ExistingRelation.PatchedByThis;
            var alike = LooselyShared(k);
            // An author puts one look after the other on the page; "Look 2" is none that replaces "Look 1". In doubt both are kept.
            if (alike == 0 && presets.Length > 0 && PresetsOf(k.Files.Keys) is { Length: > 0 } theirs && !presets.Select(WithoutVersion).Intersect(theirs.Select(WithoutVersion)).Any())
                return ExistingRelation.OtherFileOfPage;
            if (SameName(k) || SameLine(k))
                return alike == 0 && own.Values.Sum() * 4 < k.Size ? ExistingRelation.OtherFileOfPage : ExistingRelation.SameMod;
            // Renamed by the author. Most files have to agree both ways: a small mod can be contained in a patch for many.
            return patched.Count == 0 && alike * 2 > k.Files.Count && alike * 2 > own.Count ? ExistingRelation.SameMod : ExistingRelation.OtherFileOfPage;
        }

        var page = analysis.Source.NexusModId is { } id ? known.Where(k => k.Mod.Source.NexusModId == id).ToList() : [];
        var candidates = page.Count > 0 ? page : known.Where(SameName).ToList();
        var best = candidates.Select(k => (Mod: k, Relation: Judge(k)))
            // A patch that is there already comes before the mod it belongs to.
            .OrderByDescending(c => c.Relation == ExistingRelation.SameMod && Shared(c.Mod) > 0)
            .ThenByDescending(c => c.Relation == ExistingRelation.SameMod)
            .ThenByDescending(c => SameName(c.Mod)).ThenByDescending(c => SameLine(c.Mod))
            .ThenByDescending(c => c.Relation == ExistingRelation.PatchedByThis)
            .ThenByDescending(c => c.Mod.Enabled && SameLine(c.Mod))
            .ThenByDescending(c => c.Mod.Mod.ImportedAt).FirstOrDefault();
        return (best.Mod, best.Mod is null ? ExistingRelation.SameMod : best.Relation);
    }

    private static string[] PresetsOf(IEnumerable<string> keys) => keys.Where(IsPreset).Select(k => k[(k.LastIndexOf('/') + 1)..]).ToArray();

    private static bool IsPreset(string key) => key.Contains($"/{ReShadePaths.PresetsName}/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Without the numbers that change from version to version. In the name of a preset they tell one from the other.</summary>
    private static string Loose(string file) => IsPreset(file) ? file : Digits().Replace(file, "").Replace("_p.pak", ".pak", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal);

    // ---- the answers to start with ----

    private static VariantGroup WithDefault(VariantGroup group, VariantOption chosen) =>
        group with { Options = group.Options.Select(o => o with { SelectedByDefault = ReferenceEquals(o, chosen) }).ToList() };

    /// <summary>The one option with the highest score, or null when there is none or several share it.</summary>
    private static VariantOption? Best(VariantGroup group, Func<VariantOption, int> score)
    {
        var scores = group.Options.Select(o => (Option: o, Score: score(o))).OrderByDescending(s => s.Score).ToList();
        return scores[0].Score > 0 && (scores.Count == 1 || scores[1].Score < scores[0].Score) ? scores[0].Option : null;
    }

    /// <summary>An update starts with the version the player chose last time.</summary>
    private static VariantGroup AsInstalled(VariantGroup group, ModPackage mod)
    {
        if (group.Mode != SelectionMode.ExactlyOne) return group;
        var installed = mod.InstallFiles.Select(f => f.LibraryPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unique = OnlyIn(group);
        return Best(group, o => unique[o].Count(installed.Contains)) is { } chosen ? WithDefault(group, chosen) : group;
    }

    /// <summary>Per option the paths that no other option of the group has.</summary>
    private static Dictionary<VariantOption, List<string>> OnlyIn(VariantGroup group)
    {
        var uses = group.Options.SelectMany(o => o.SourcePaths.Distinct()).CountBy(p => p).ToDictionary(StringComparer.Ordinal);
        return group.Options.ToDictionary(o => o, o => o.SourcePaths.Where(p => uses[p] == 1).ToList());
    }

    private static VariantGroup TickKnown(VariantGroup group, PackageAnalysis analysis, List<Known> known)
    {
        if (group.Mode != SelectionMode.AnyNumber) return group;
        var keys = Keys(analysis);
        return group with { Options = group.Options.Select(o => o with { SelectedByDefault = o.SelectedByDefault || o.SourcePaths.Any(p => keys.TryGetValue(p, out var key) && known.Any(k => k.Files.ContainsKey(key))) }).ToList() };
    }

    private static Dictionary<string, string> Keys(PackageAnalysis analysis)
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in analysis.Files) keys[file.SourcePath] = KeyOf(file.SourcePath, file.Kind, file.Target);
        return keys;
    }

    private static bool IsRelated(Known mod, PackageAnalysis analysis, string name)
    {
        if (analysis.Source.NexusModId is { } id && mod.Mod.Source.NexusModId == id) return true;
        static string First(string text) => Spaced(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var first = First(name);
        return first.Length >= 5 && mod.Names.Any(n => string.Equals(First(n), first, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The language the player already has, first by the files in use, then by names; otherwise the one of the program.</summary>
    private static VariantGroup InUsersLanguage(VariantGroup group, PackageAnalysis analysis, List<Known> known, List<Known> related, bool isPatch)
    {
        if (group.Options.All(o => o.Language is null)) return group;
        var keys = Keys(analysis);
        // Files that come in every language say nothing about the language.
        var common = group.Options.Where(o => o.Language is not null).SelectMany(o => o.SourcePaths.Select(p => keys[p]).Distinct()).CountBy(k => k).Where(k => k.Value > 1).Select(k => k.Key).ToHashSet(StringComparer.Ordinal);
        int Files(VariantOption option, IEnumerable<Known> mods) =>
            option.SourcePaths.Select(p => keys[p]).Where(k => !common.Contains(k)).Count(k => mods.Any(m => m.Files.ContainsKey(k)));
        int Named(VariantOption option, IEnumerable<Known> mods) =>
            option.Language is null ? 0 : mods.Count(m => m.Names.Any(n => ModLanguage.Of(n, out _) == option.Language));

        var inUse = known.Where(k => k.Enabled).ToList();
        var chosen = Best(group, o => Files(o, inUse)) ?? Best(group, o => Named(o, related.Where(k => k.Enabled)))
            ?? Best(group, o => Files(o, known)) ?? Best(group, o => Named(o, related));
        // A patch for the characters alone: voices that are not there need none.
        if (chosen is null && isPatch && group.Options.All(o => Files(o, known) == 0 && Named(o, related) == 0)) chosen = group.Options.FirstOrDefault(o => o.SourcePaths.Count == 0);
        chosen ??= group.Options.FirstOrDefault(o => o.Language == (Language.IsEnglish ? "en" : "zh"));
        return chosen is null ? group : WithDefault(group, chosen);
    }
}
