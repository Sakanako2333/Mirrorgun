namespace RonMods.Contracts;

/// <summary>
/// A question of the import (which version, which parts) that can be answered again, because the files of the other
/// answers are in the library as well. Every profile has its own answers, see <see cref="Profile.Choices"/>.
/// </summary>
/// <param name="Id">Different after every import, so that an answer to an older version of the mod never fits a newer one by chance.</param>
public sealed record ModChoice(string Id, string Title, SelectionMode Mode, IReadOnlyList<ModOption> Options)
{
    public IReadOnlySet<string> Picked => Options.Where(o => o.Picked).Select(o => o.Id).ToHashSet();

    /// <summary>See <see cref="VariantGroup.LooksExclusive"/>.</summary>
    public bool LooksExclusive { get; init; }
}

/// <param name="Files">Library paths. An option without any means "none of these".</param>
/// <param name="Picked">In the store: the answer given on import, for profiles that have none of their own. In <see cref="ModRow"/>: the answer of the active profile.</param>
public sealed record ModOption(string Id, string Title, IReadOnlyList<string> Files, bool Picked)
{
    /// <summary>What the settings of the player are kept under while this option is picked, see <see cref="ModVersions"/>. Null when it has none of its own.</summary>
    public string? Version { get; init; }
}

/// <summary>What of an archive goes into the library when the other answers are kept too.</summary>
/// <param name="Groups">The questions that can be answered again, with the options that can be picked then.</param>
/// <param name="InLibrary">Paths in the archive, in use or not.</param>
/// <param name="ExtraSize">Bytes of the files that are not in use.</param>
public sealed record KeepPlan(IReadOnlyList<VariantGroup> Groups, IReadOnlySet<string> InLibrary, long ExtraSize)
{
    public static KeepPlan Nothing { get; } = new([], new HashSet<string>(), 0);
}

/// <summary>Pure rules, shared by the import, the store and the window.</summary>
public static class ModChoices
{
    /// <summary>Beside a question of which the options only look like versions of one thing.</summary>
    public static string LooksExclusiveNote => Tr("看起来是同一个东西的几个版本，作者可能要求只选一个，请看 mod 的说明。");

    /// <summary>
    /// A file goes into the game when, in every question that lists it, a picked option contains it; that is the rule of
    /// <see cref="IPackageAnalyzer.Resolve"/>. Left as they are on import: patches that follow the language of the voices.
    /// </summary>
    public static KeepPlan Plan(PackageAnalysis analysis, ImportChoices choices)
    {
        var files = new Dictionary<string, PlannedFile>(StringComparer.Ordinal);
        foreach (var file in analysis.Files) files.TryAdd(file.SourcePath, file);
        // Voices without a character get their place later, see VoiceGroup.
        var voices = analysis.VoiceQuestions.SelectMany(q => q.SourcePaths).ToHashSet(StringComparer.Ordinal);
        IReadOnlySet<string> PickedIn(VariantGroup group) => choices.SelectedOptions.GetValueOrDefault(group.Id) ?? new HashSet<string>();

        var open = new List<VariantGroup>();
        foreach (var group in analysis.Variants)
        {
            var picked = PickedIn(group);
            if (group.Options.Any(o => o.FollowsLanguage && picked.Contains(o.Id))) continue;
            if (!ModVersions.SwitchesGameConfigs && group.Mode == SelectionMode.ExactlyOne && group.Options.SelectMany(o => o.SourcePaths).Any(p => files.GetValueOrDefault(p)?.Kind == FileKind.GameConfig)) continue;
            var usable = group.Options.Where(o => !o.FollowsLanguage).ToList();
            if (usable.Count >= (group.Mode == SelectionMode.ExactlyOne ? 2 : 1)) open.Add(group with { Options = usable });
        }
        if (open.Count == 0) return KeepPlan.Nothing;

        var inLibrary = new HashSet<string>(StringComparer.Ordinal);
        long extra = 0;
        var openIds = open.ToDictionary(g => g.Id, g => g.Options.SelectMany(o => o.SourcePaths).ToHashSet(StringComparer.Ordinal));
        var listed = analysis.Variants.ToDictionary(g => g.Id, g => g.Options.SelectMany(o => o.SourcePaths).ToHashSet(StringComparer.Ordinal));
        var inUse = analysis.Variants.ToDictionary(g => g.Id, g => { var picked = PickedIn(g); return g.Options.Where(o => picked.Contains(o.Id)).SelectMany(o => o.SourcePaths).ToHashSet(StringComparer.Ordinal); });
        foreach (var file in files.Values)
        {
            var path = file.SourcePath;
            if (file.AskedPlace is null && (!CanBeKept(file.Kind) || (file.Target is null && !voices.Contains(path)))) continue;
            if (!analysis.Variants.All(g => !listed[g.Id].Contains(path) || (openIds.TryGetValue(g.Id, out var usable) ? usable : inUse[g.Id]).Contains(path))) continue;
            inLibrary.Add(path);
            if (!analysis.Variants.All(g => !listed[g.Id].Contains(path) || inUse[g.Id].Contains(path))) extra += file.Size;
        }
        return new KeepPlan(open, inLibrary, extra);
    }

    /// <summary>What the answers leave out, by the rule of <see cref="IPackageAnalyzer.Resolve"/>.</summary>
    public static IReadOnlySet<string> LeftOut(PackageAnalysis analysis, ImportChoices choices) => LeftOut(analysis.Variants.Select(g => g.Options.Select(o =>
        (choices.SelectedOptions.GetValueOrDefault(g.Id)?.Contains(o.Id) == true, o.SourcePaths))), StringComparer.Ordinal);

    /// <summary>The same for a mod in the library, by its answers to <see cref="ModPackage.Choices"/>.</summary>
    public static IReadOnlySet<string> LeftOut(ModPackage mod) => LeftOut(mod.Choices.Select(c => c.Options.Select(o => (o.Picked, o.Files))), StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> LeftOut(IEnumerable<IEnumerable<(bool Picked, IReadOnlyList<string> Paths)>> questions, StringComparer comparer)
    {
        var result = new HashSet<string>(comparer);
        foreach (var question in questions)
        {
            var options = question.ToList();
            var inUse = options.Where(o => o.Picked).SelectMany(o => o.Paths).ToHashSet(comparer);
            result.UnionWith(options.SelectMany(o => o.Paths).Where(p => !inUse.Contains(p)));
        }
        return result;
    }

    private static bool CanBeKept(FileKind kind) => kind.CanDeploy() && kind is not (FileKind.Ue4ssCore or FileKind.BankLoader or FileKind.ReShadeCore);

    /// <summary>The questions as they are kept with the mod.</summary>
    /// <param name="import">Something that no other import has.</param>
    public static IReadOnlyList<ModChoice> Of(KeepPlan plan, ImportChoices choices, string import) =>
        [.. plan.Groups.Select(g => new ModChoice($"{import}.{g.Id}", g.Title, g.Mode, [.. g.Options.Select(o =>
            new ModOption($"{import}.{o.Id}", o.Title, [.. o.SourcePaths.Where(plan.InLibrary.Contains)], choices.SelectedOptions.GetValueOrDefault(g.Id)?.Contains(o.Id) == true))]) { LooksExclusive = g.LooksExclusive })];

    /// <summary>
    /// The mod with these answers: other files are selected. An answer that is missing or does not fit leaves the one from the
    /// import. The very same mod when nothing changes.
    /// </summary>
    /// <param name="picks">Ids of options by id of the choice.</param>
    public static ModPackage With(this ModPackage mod, IReadOnlyDictionary<string, IReadOnlySet<string>>? picks)
    {
        if ((mod.Choices.Count == 0 && mod.Voices.Count == 0) || picks is null || picks.Count == 0) return mod;
        var choices = mod.Choices.Select(c => Answer(c, picks.GetValueOrDefault(c.Id))).ToList();
        var voices = mod.Voices.Select(v => VoiceGroups.Answer(v, picks.GetValueOrDefault(v.Id))).ToList();
        var sameVoices = voices.SequenceEqual(mod.Voices, ReferenceEqualityComparer.Instance);
        if (sameVoices && choices.SequenceEqual(mod.Choices, ReferenceEqualityComparer.Instance)) return mod;
        if (!sameVoices)
        {
            var folders = voices.SelectMany(v => v.Files, (v, path) => (path, v.Folder)).ToDictionary(p => p.path, p => p.Folder, StringComparer.OrdinalIgnoreCase);
            mod = mod with { Voices = voices, Files = [.. mod.Files.Select(f => folders.TryGetValue(f.LibraryPath, out var folder) ? f with { Target = folder is null ? null : VoiceGroups.PlaceOf(folder, f.LibraryPath) } : f)] };
        }
        // In use as soon as somebody said whose they are, unless a version or part leaves them out.
        var spoken = voices.SelectMany(v => v.Files, (v, path) => (path, v.Folder)).ToDictionary(p => p.path, p => p.Folder is not null, StringComparer.OrdinalIgnoreCase);

        var listed = choices.SelectMany(c => c.Options).SelectMany(o => o.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var questions = choices.Select(c => (All: Paths(c.Options), InUse: Paths(c.Options.Where(o => o.Picked)))).ToList();
        // The same shader can come with several parts and is there once.
        var shaders = new Dictionary<InstallTarget, string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in mod.Files.Where(f => f.InLibrary && !Waits(f)).OrderBy(f => f.LibraryPath, StringComparer.Ordinal))
        {
            var isShader = file.Kind == FileKind.ReShadeShader && file.Target is not null;
            if (spoken.TryGetValue(file.LibraryPath, out var hasPlace) && !hasPlace) continue;
            if (listed.Contains(file.LibraryPath) ? questions.All(q => !q.All.Contains(file.LibraryPath) || q.InUse.Contains(file.LibraryPath)) : file.Selected || isShader || hasPlace)
                if (!isShader || shaders.TryAdd(file.Target!, file.LibraryPath)) used.Add(file.LibraryPath);
        }
        return mod with
        {
            Choices = choices.Count == 0 ? mod.Choices : choices,
            Files = [.. mod.Files.Select(f => !f.InLibrary || Waits(f) || f.Selected == used.Contains(f.LibraryPath) ? f : f with { Selected = !f.Selected, Kept = f.Selected })],
        };

        // Which version counts for a dll without a place is asked again when it gets one, see ModPackage.WithDlls.
        static bool Waits(ModFile file) => file is { AskedPlace: not null, Target: null };
        static HashSet<string> Paths(IEnumerable<ModOption> options) => options.SelectMany(o => o.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>All answers the mod has now, for <see cref="Profile.Choices"/>.</summary>
    /// <param name="id">Of the one question that is answered with <paramref name="picked"/> instead.</param>
    public static Dictionary<string, IReadOnlySet<string>> Picks(ModPackage mod, string id, IReadOnlySet<string> picked)
    {
        var picks = mod.Choices.ToDictionary(c => c.Id, c => c.Picked);
        foreach (var group in mod.Voices) picks[group.Id] = group.Picked;
        picks[id] = picked;
        return picks;
    }

    private static ModChoice Answer(ModChoice choice, IReadOnlySet<string>? picked)
    {
        if (picked is null) return choice;
        var known = choice.Options.Where(o => picked.Contains(o.Id)).Select(o => o.Id).ToHashSet();
        if (choice.Mode == SelectionMode.ExactlyOne && known.Count != 1) return choice;
        // Nothing but ids of an older import: that is no "none of them".
        if (known.Count == 0 && picked.Count > 0) return choice;
        return known.SetEquals(choice.Picked) ? choice : choice with { Options = [.. choice.Options.Select(o => o with { Picked = known.Contains(o.Id) })] };
    }

    /// <summary>Two files in use that want the same place in the game; null when there are none.</summary>
    public static (ModFile, ModFile)? Clash(ModPackage mod)
    {
        var taken = new Dictionary<(InstallTarget, string?), ModFile>();
        foreach (var file in mod.InstallFiles)
            if (!taken.TryAdd((file.Target!, file.Language?.Language), file)) return (taken[(file.Target!, file.Language?.Language)], file);
        return null;
    }

    /// <summary>What can be used of choices that were read from a file: every option needs all of its files in the library.</summary>
    public static IReadOnlyList<ModChoice> Usable(IEnumerable<ModChoice> choices, IReadOnlyList<ModFile> files)
    {
        var there = files.Where(f => f.InLibrary || f.AskedPlace is not null).Select(f => f.LibraryPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ModChoice>();
        foreach (var choice in choices)
        {
            var options = choice.Options.Where(o => o.Id.Length > 0 && o.Files.All(there.Contains) && ids.Add(o.Id)).ToList();
            var single = choice.Mode == SelectionMode.ExactlyOne;
            if (choice.Id.Length == 0 || options.Count < (single ? 2 : 1) || (single && options.Count(o => o.Picked) != 1) || !ids.Add(choice.Id)) continue;
            result.Add(options.Count == choice.Options.Count ? choice : choice with { Options = options });
        }
        // The one empty list there is, so that two mods without choices stay equal.
        if (result.Count == 0) return [];
        return result;
    }
}
