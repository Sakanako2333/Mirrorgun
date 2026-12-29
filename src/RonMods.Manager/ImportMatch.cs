using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Compares a package with the mods in the library: is it a newer version, a patch, or another file of the same Nexus
/// page? For the same mod the window starts without an answer, for the others with one, and players click through it, so that
/// has to be right. In doubt it is the answer that loses nothing: a mod of its own.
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
    /// <summary>
    /// The files alone look like a patch for <see cref="Existing"/>, but it has the same name and nobody calls it a patch: a new version that
    /// became smaller looks just like that. The player says which it is.
    /// </summary>
    public bool MayBeNewVersion { get; private init; }
    /// <summary>All that <see cref="Existing"/> was picked from, the likeliest first, then the mods this looks like a patch for.</summary>
    public IReadOnlyList<ModPackage> Candidates { get; private init; } = [];
    /// <summary>See <see cref="IImportSession.MayBePatch"/>.</summary>
    public bool MayBePatch { get; private init; }
    /// <summary>See <see cref="IImportSession.PatchVariants"/>.</summary>
    public IReadOnlyList<VariantGroup> PatchVariants { get; private init; } = [];

    [GeneratedRegex(@"\b(update\s*pack|patch|hotfix)\b|补丁|補丁|增量|更新包|修复包", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PatchWord();

    /// <summary>
    /// Also used by mods of their own ("Arrest Fix", "Add-on Only"), four times as often as by patches. Enough to offer the answer, not to tick it.
    /// </summary>
    [GeneratedRegex(@"\b(fix|compat\w*|add\s?on)\b|兼容|修复|修正", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MaybePatchWord();

    [GeneratedRegex(@"\b(v|ver|version)\s?\d+(\.\d+)*[a-z]?\b|\b\d+(\.\d+)+[a-z]?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionInName();

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Digits();

    /// <param name="hints">Names around the package, such as the folder a dropped folder lies in.</param>
    /// <param name="readName">Takes the Nexus additions off a file name.</param>
    /// <param name="exact">A patch in the library that is this very archive. Its mod may have the same name, but it is the one to compare with.</param>
    public static ImportMatch Find(PackageAnalysis analysis, IReadOnlyList<ModPackage> library, IReadOnlySet<Guid> enabled, IEnumerable<string> hints, Func<string, string> readName, Guid? exact = null)
    {
        if (analysis.IsLoaderOnly || analysis.IsBankLoaderOnly || analysis.IsReShadeOnly) return new ImportMatch { Analysis = analysis };
        var known = library.Select(m => KnownOf(m, enabled.Contains(m.Id), m.Source.OriginalFileName is { Length: > 0 } original ? [m.Name.Trim(), readName(original)] : [m.Name.Trim()])).ToList();
        var own = FilesOf(analysis.Files.Where(f => f.Kind.CanDeploy() && Tells(f.Kind) && !f.LooksOriginal && (f.Target is not null || f.Kind == FileKind.VoiceOver)).Select(f => (f.SourcePath, f.Kind, f.Target, f.Size)));
        var name = analysis.SuggestedName.Trim();
        var saysPatch = hints.Append(name).Any(h => PatchWord().IsMatch(Spaced(h)));

        var patched = Patched(own, saysPatch, known);
        IReadOnlyList<Known> candidates = [];
        var (existing, relation) = known.FirstOrDefault(k => k.Mod.Id == exact) is { } same ? (same, ExistingRelation.SameMod) : FindExisting(analysis, name, own, known, patched, out candidates);

        var mayBeNewVersion = existing is not null && relation == ExistingRelation.SameMod && patched.Contains(existing);

        var issues = analysis.Issues.ToList();
        var variants = analysis.Variants;
        if (patched.Count > 0 && !mayBeNewVersion)
        {
            variants = variants.Select(v => TickKnown(v, analysis, known)).ToList();
            // The doubt was about paks that may exclude each other. These are in use together already.
            if (variants.Where(v => v is { Mode: SelectionMode.AnyNumber, LooksExclusive: false }).SelectMany(v => v.Options).All(o => o.SelectedByDefault))
                issues.RemoveAll(i => i.Code == IssueCode.PossiblyExclusive);
            if (known.Any(k => string.Equals(k.Mod.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)) && !PatchWord().IsMatch(Spaced(name)))
                analysis = analysis with { SuggestedName = Trf($"{name}（补丁）") };
        }
        // Patches often bring only files with names of their own. What is of the same page or name may well be the mod, so nobody can say that it is missing.
        else if (saysPatch && own.Count > 0 && patched.Count == 0 && existing is null && !known.Any(k => IsNamedIn(k.Mod.Name, name)))
        {
            issues.Add(new AnalysisIssue(IssueSeverity.Info, IssueCode.PatchWithoutMod,
                Tr("从名字看，这是补丁或更新包，Mod 库里没有找到它要配合的 Mod。"), []));
        }

        if (existing is not null && relation == ExistingRelation.SameMod)
        {
            variants = variants.Select(v => ChoiceMatch.AsBefore(v, existing.Mod) ?? AsInstalled(v, existing.Mod)).ToList();
            var spoken = ChoiceMatch.Continued(existing.Mod.Voices, analysis.VoiceQuestions.Select(q => (q.Id, q.SourceFolder, q.SourcePaths)));
            if (spoken.Count > 0) analysis = analysis with { VoiceQuestions = [.. analysis.VoiceQuestions.Select(q => spoken.TryGetValue(q.Id, out var had) ? q with { Before = had.Folder ?? string.Empty } : q)] };
            var stale = known.Where(k => k != existing && k.Enabled
                && (Patched(k.Files, k.SaysPatch, known.Where(o => o != k).ToList()).Contains(existing) || (IsSaidPatchOf(k.Mod, existing.Mod) && k.Files.Keys.Any(existing.Files.ContainsKey)))).ToList();
            if (stale.Count > 0)
            {
                issues.Add(new AnalysisIssue(IssueSeverity.Warning, IssueCode.OldPatchStaysOnTop,
                    Trf($"{Names(stale)}像是给现在这个版本的补丁。更新以后它仍然启用，优先级不变；它的优先级更高时，两个都改到的内容用它的，不用新版本的。"), []));
            }
        }
        var related = known.Where(k => patched.Contains(k) || IsRelated(k, analysis, name)).ToList();
        IReadOnlyList<VariantGroup> asPatch = [];
        // One that only the player called a patch goes on being one: the files alone do not show it.
        if ((patched.Count > 0 && !mayBeNewVersion) || (existing is { Mod.Source.IsPatch: true } && relation == ExistingRelation.SameMod))
        {
            // Whoever picked one language for the patch before gets that one again.
            var picked = existing is { Mod.Source.IsPatch: not null } && relation == ExistingRelation.SameMod && !HasLanguages(existing.Mod);
            variants = variants.Select(v => WithAutomatic(picked ? v : InUsersLanguage(v, analysis, known, related, true), analysis, [.. known.Where(k => relation != ExistingRelation.SameMod || k != existing)], !picked)).ToList();
        }
        else
        {
            // The player may still say that it is a patch. Whatever mod it is for, that one stays in the library.
            if (variants.Any(HasLanguage)) asPatch = variants.Select(v => HasLanguage(v) ? WithAutomatic(InUsersLanguage(v, analysis, known, related, true), analysis, known, true) : v).ToList();
            variants = variants.Select(v => InUsersLanguage(v, analysis, known, related, false)).ToList();
        }

        static bool HasLanguage(VariantGroup group) => group.Options.Any(o => o.Language is not null);

        return new ImportMatch { Analysis = analysis with { Issues = issues, Variants = variants }, Existing = existing?.Mod, Relation = relation, MayBeNewVersion = mayBeNewVersion, MayBePatch = own.Count > 0 && (saysPatch || MaybePatchWord().IsMatch(Spaced(name))), Candidates = [.. candidates.Concat(patched).Select(k => k.Mod).DistinctBy(m => m.Id)], PatchFor = patched.Count > 0 ? Covered(analysis, known) : new Dictionary<string, PatchedMod>(), PatchVariants = asPatch };
    }

    // ---- name and version after an update ----

    [GeneratedRegex(@"\b(?:v|ver|version)\s?(?<version>\d+(?:\.\d+)*[a-z]?)\b|\b(?<version>\d+(?:\.\d+){2,}[a-z]?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionToRead();

    /// <summary>Paks are named for the game, archives for people.</summary>
    private static bool IsLoosePak(string? file) => file?.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// "1.2.5" of "Spectate Director v1.2.5", for archives without the name Nexus gives them. A number such as "5.56" may be a calibre, so two parts
    /// alone are not enough.
    /// </summary>
    public static string? VersionOf(PackageAnalysis analysis) =>
        !string.IsNullOrWhiteSpace(analysis.SuggestedVersion) ? analysis.SuggestedVersion
            : !IsLoosePak(analysis.Source.OriginalFileName) && VersionToRead().Match(Spaced(analysis.SuggestedName)) is { Success: true } found ? found.Groups["version"].Value : null;

    /// <summary>
    /// The name follows the archive as long as it came from one. What the player wrote stays. A name that differs only by an old version number was
    /// left behind by an update of a version up to 1.3.5, and is no choice of the player.
    /// </summary>
    public static string NameAfterUpdate(ModPackage mod, PackageAnalysis analysis, Func<string, string> readName)
    {
        if (mod.Source.OriginalFileName is not { Length: > 0 } file || (IsLoosePak(analysis.Source.OriginalFileName) && !IsLoosePak(file))) return mod.Name;
        var patch = Trf($"{string.Empty}（补丁）");
        string Plain(string name) => (name.EndsWith(patch, StringComparison.Ordinal) ? name[..^patch.Length] : name).Trim();
        var (now, from, next) = (Plain(mod.Name), readName(file).Trim(), Plain(analysis.SuggestedName));
        var follows = now.Equals(from, StringComparison.OrdinalIgnoreCase)
            || (VersionInName().IsMatch(Spaced(now)) && WithoutVersion(now) is { Length: > 0 } line && line == WithoutVersion(from));
        return !follows || next.Length == 0 ? mod.Name : mod.Name.EndsWith(patch, StringComparison.Ordinal) ? next + patch : next;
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

    /// <summary>The player answered "a patch" when the import window asked about this other mod.</summary>
    public static bool IsSaidPatchOf(ModPackage mod, ModPackage other) => mod.Source.SaidPatchOf.Contains(other.Id);

    /// <summary>Whether <paramref name="mod"/> is a patch for just this other one, by what the player said, its name or its files.</summary>
    public static bool IsPatchOf(ModPackage mod, ModPackage other)
    {
        if (mod.Source.IsPatch == false || other.Source.IsPatch == true) return false;
        if (IsSaidPatchOf(mod, other)) return true;
        if (mod.Source.PatchOfOnly) return false;
        static Known Of(ModPackage m) => KnownOf(m, true, m.Source.OriginalFileName is { Length: > 0 } original ? [m.Name.Trim(), original] : [m.Name.Trim()]);
        var (self, whole) = (Of(mod), Of(other));
        if (whole.SaysPatch) return false;
        var samePage = mod.Source.NexusModId is { } page && other.Source.NexusModId == page;
        var says = self.SaysPatch || mod.Source.IsPatch == true;
        if (!says && !samePage) return false;
        if (Patched(self.Files, says, [whole]).Count > 0) return true;
        // Its paks can have names of their own: then the page or the name has to say what it is for.
        return says && (samePage || IsNamedIn(other.Name, mod.Name));
    }

    /// <summary>"Night Kit" in "Night Kit Hotfix 2".</summary>
    private static bool IsNamedIn(string mod, string name) =>
        WithoutVersion(mod) is { Length: >= 5 } whole && WithoutVersion(name).Contains(whole, StringComparison.Ordinal);

    /// <summary>
    /// The same, but not because of what the program noted by itself on import: there any mod with some of the files of another one may count. Here
    /// a wrong guess would mix two mods that cannot work together, so the player, the name or the page has to say it.
    /// </summary>
    public static bool IsClearlyPatchOf(ModPackage mod, ModPackage other) =>
        IsSaidPatchOf(mod, other) || (mod.Source is { PatchOf: null, PatchOfOnly: false, IsPatch: not false } && IsPatchOf(mod with { Source = mod.Source with { IsPatch = null } }, other));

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

    private static (Known? Mod, ExistingRelation Relation) FindExisting(PackageAnalysis analysis, string name, Dictionary<string, long> own, List<Known> known, List<Known> patched, out IReadOnlyList<Known> all)
    {
        var line = WithoutVersion(name);
        var presets = PresetsOf(own.Keys);
        var loose = own.Keys.Select(Loose).ToHashSet(StringComparer.Ordinal);
        bool SameName(Known k) => string.Equals(k.Mod.Name.Trim(), name, StringComparison.OrdinalIgnoreCase);
        bool SameLine(Known k) => line.Length > 0 && k.Names.Any(n => WithoutVersion(n) == line);
        int Shared(Known k) => k.Files.Keys.Count(own.ContainsKey);
        var saysPatch = PatchWord().IsMatch(Spaced(name));
        // Most patches have paks with names of their own, so it is the name that says whose they are.
        int Named(Known k) => saysPatch && !k.SaysPatch ? k.Names.Where(n => IsNamedIn(n, name)).Select(n => WithoutVersion(n).Length).DefaultIfEmpty().Max() : 0;
        int LooselyShared(Known k) => k.Files.Keys.Count(f => loose.Contains(Loose(f)));
        ExistingRelation Judge(Known k)
        {
            var sameName = SameName(k) || SameLine(k);
            if (patched.Contains(k) && (!sameName || saysPatch)) return ExistingRelation.PatchedByThis;
            var alike = LooselyShared(k);
            // An author puts one look after the other on the page; "Look 2" is none that replaces "Look 1". In doubt both are kept.
            if (alike == 0 && presets.Length > 0 && PresetsOf(k.Files.Keys) is { Length: > 0 } theirs && !presets.Select(WithoutVersion).Intersect(theirs.Select(WithoutVersion)).Any())
                return ExistingRelation.OtherFileOfPage;
            // Also when it is much smaller or no file has its name any more. The window asks, and says what an update would lose.
            if (sameName) return ExistingRelation.SameMod;
            // Renamed by the author. Most files have to agree both ways: a small mod can be contained in a patch for many.
            if (patched.Count == 0 && alike * 2 > k.Files.Count && alike * 2 > own.Count) return ExistingRelation.SameMod;
            return saysPatch && !k.SaysPatch && own.Count > 0 && (Named(k) > 0 || k.Mod.Source.NexusModId is { } its && its == analysis.Source.NexusModId) ? ExistingRelation.PatchedByThis : ExistingRelation.OtherFileOfPage;
        }

        var page = analysis.Source.NexusModId is { } id ? known.Where(k => k.Mod.Source.NexusModId == id).ToList() : [];
        // Not every download comes from Nexus. Without the number the name without its version or the files have to tell; two different numbers are two mods.
        // One file of the same name is enough when it is a pak whose name says something: players often drop the pak without its archive. With
        // "pakchunk99-Mods_P.pak" or a sound bank of the game, which unrelated mods share, the names of the mods have to be alike as well.
        bool SharesTellingPak(Known k) => k.Files.Keys.Any(f => f.EndsWith(".pak", StringComparison.Ordinal) && loose.Contains(Loose(f)) && PatchedPaks.IsTelling(f));
        bool WithoutNumber(Known k) => (analysis.Source.NexusModId is null || k.Mod.Source.NexusModId is null) && Judge(k) == ExistingRelation.SameMod
            && (SameLine(k) || LooselyShared(k) > 1 || IsRelated(k, analysis, name) || SharesTellingPak(k));
        var candidates = page.Count > 0 ? page : known.Where(k => SameName(k) || WithoutNumber(k) || Named(k) > 0).ToList();
        var sorted = candidates.Select(k => (Mod: k, Relation: Judge(k)))
            // An update deletes what it replaces. Of several files of one page the one with the name of this one is meant, even when another shares more files.
            .OrderByDescending(c => c.Relation == ExistingRelation.SameMod && (SameName(c.Mod) || SameLine(c.Mod)))
            // A patch that is there already comes before the mod it belongs to.
            .ThenByDescending(c => c.Relation == ExistingRelation.SameMod && Shared(c.Mod) > 0)
            .ThenByDescending(c => c.Relation == ExistingRelation.SameMod)
            .ThenByDescending(c => SameName(c.Mod)).ThenByDescending(c => SameLine(c.Mod))
            .ThenByDescending(c => c.Relation == ExistingRelation.PatchedByThis)
            // "Black Uniform Gloves Patch" is for "Black Uniform Gloves" rather than for "Black Uniform".
            .ThenByDescending(c => c.Relation == ExistingRelation.PatchedByThis ? Named(c.Mod) : 0)
            .ThenByDescending(c => c.Relation == ExistingRelation.PatchedByThis && c.Mod.Enabled)
            .ThenByDescending(c => c.Mod.Enabled && SameLine(c.Mod))
            .ThenByDescending(c => c.Mod.Mod.ImportedAt).ToList();
        // Offered as well: the player may have another version without a number beside the files of the page.
        all = [.. sorted.Select(c => c.Mod), .. known.Where(k => !candidates.Contains(k) && (SameName(k) || WithoutNumber(k) || Named(k) > 0)).OrderByDescending(k => k.Mod.ImportedAt)];
        var best = sorted.FirstOrDefault();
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
        if (group.Mode != SelectionMode.ExactlyOne && !group.LooksExclusive) return group;
        var installed = mod.InstallFiles.Select(f => f.LibraryPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unique = OnlyIn(group);
        // More than one may have been ticked.
        if (group.LooksExclusive)
        {
            var had = group.Options.Where(o => unique[o].Exists(installed.Contains)).ToHashSet<VariantOption>(ReferenceEqualityComparer.Instance);
            return had.Count == 0 ? group : group with { Options = group.Options.Select(o => o with { SelectedByDefault = had.Contains(o) }).ToList() };
        }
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
        if (group.Mode != SelectionMode.AnyNumber || group.LooksExclusive) return group;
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
