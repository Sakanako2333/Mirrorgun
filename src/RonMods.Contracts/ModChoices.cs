namespace RonMods.Contracts;

/// <summary>
/// A question of the import (which version, which parts) that can be answered again, because the files of the other
/// answers are in the library as well. Every profile has its own answers, see <see cref="Profile.Choices"/>.
/// </summary>
/// <param name="Id">Different after every import, so that an answer to an older version of the mod never fits a newer one by chance.</param>
public sealed record ModChoice(string Id, string Title, SelectionMode Mode, IReadOnlyList<ModOption> Options)
{
    public IReadOnlySet<string> Picked => Options.Where(o => o.Picked).Select(o => o.Id).ToHashSet();
}

/// <param name="Files">Library paths. An option without any means "none of these".</param>
/// <param name="Picked">In the store: the answer given on import, for profiles that have none of their own. In <see cref="ModRow"/>: the answer of the active profile.</param>
public sealed record ModOption(string Id, string Title, IReadOnlyList<string> Files, bool Picked);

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
    /// <summary>
    /// A file goes into the game when, in every question that lists it, a picked option contains it; that is the rule of
    /// <see cref="IPackageAnalyzer.Resolve"/>. Left as they are on import: questions about script folders, because the player's settings
    /// lie in them and would follow from one version to the other, and patches that follow the language of the voices.
    /// </summary>
    public static KeepPlan Plan(PackageAnalysis analysis, ImportChoices choices)
    {
        var files = new Dictionary<string, PlannedFile>(StringComparer.Ordinal);
        foreach (var file in analysis.Files) files.TryAdd(file.SourcePath, file);
        // Voices without a character have no place in the game.
        var homeless = analysis.VoiceQuestions.Where(q => !choices.VoiceFolders.TryGetValue(q.Id, out var folder) || string.IsNullOrWhiteSpace(folder))
            .SelectMany(q => q.SourcePaths).ToHashSet(StringComparer.Ordinal);
        var placed = analysis.VoiceQuestions.SelectMany(q => q.SourcePaths).Where(p => !homeless.Contains(p)).ToHashSet(StringComparer.Ordinal);
        IReadOnlySet<string> PickedIn(VariantGroup group) => choices.SelectedOptions.GetValueOrDefault(group.Id) ?? new HashSet<string>();

        var open = new List<VariantGroup>();
        foreach (var group in analysis.Variants)
        {
            var picked = PickedIn(group);
            if (group.Options.Any(o => o.FollowsLanguage && picked.Contains(o.Id))) continue;
            if (group.Options.SelectMany(o => o.SourcePaths).Any(p => files.GetValueOrDefault(p) is { Kind: FileKind.Ue4ssMod })) continue;
            var usable = group.Options.Where(o => !o.FollowsLanguage && !o.SourcePaths.Any(homeless.Contains)).ToList();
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
            if (!CanBeKept(file.Kind) || (file.Target is null && !placed.Contains(path))) continue;
            if (!analysis.Variants.All(g => !listed[g.Id].Contains(path) || (openIds.TryGetValue(g.Id, out var usable) ? usable : inUse[g.Id]).Contains(path))) continue;
            inLibrary.Add(path);
            if (!analysis.Variants.All(g => !listed[g.Id].Contains(path) || inUse[g.Id].Contains(path))) extra += file.Size;
        }
        return new KeepPlan(open, inLibrary, extra);
    }

    private static bool CanBeKept(FileKind kind) => kind.CanDeploy() && kind is not (FileKind.Ue4ssCore or FileKind.BankLoader or FileKind.ReShadeCore);

    /// <summary>The questions as they are kept with the mod.</summary>
    /// <param name="import">Something that no other import has.</param>
    public static IReadOnlyList<ModChoice> Of(KeepPlan plan, ImportChoices choices, string import) =>
        [.. plan.Groups.Select(g => new ModChoice($"{import}.{g.Id}", g.Title, g.Mode, [.. g.Options.Select(o =>
            new ModOption($"{import}.{o.Id}", o.Title, [.. o.SourcePaths.Where(plan.InLibrary.Contains)], choices.SelectedOptions.GetValueOrDefault(g.Id)?.Contains(o.Id) == true))]))];

    /// <summary>
    /// The mod with these answers: other files are selected. An answer that is missing or does not fit leaves the one from the
    /// import. The very same mod when nothing changes.
    /// </summary>
    /// <param name="picks">Ids of options by id of the choice.</param>
    public static ModPackage With(this ModPackage mod, IReadOnlyDictionary<string, IReadOnlySet<string>>? picks)
    {
        if (mod.Choices.Count == 0 || picks is null || picks.Count == 0) return mod;
        var choices = mod.Choices.Select(c => Answer(c, picks.GetValueOrDefault(c.Id))).ToList();
        if (choices.SequenceEqual(mod.Choices, ReferenceEqualityComparer.Instance)) return mod;

        var listed = choices.SelectMany(c => c.Options).SelectMany(o => o.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var questions = choices.Select(c => (All: Paths(c.Options), InUse: Paths(c.Options.Where(o => o.Picked)))).ToList();
        // The same shader can come with several parts and is there once.
        var shaders = new Dictionary<InstallTarget, string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in mod.Files.Where(f => f.InLibrary).OrderBy(f => f.LibraryPath, StringComparer.Ordinal))
        {
            var isShader = file.Kind == FileKind.ReShadeShader && file.Target is not null;
            if (listed.Contains(file.LibraryPath) ? questions.All(q => !q.All.Contains(file.LibraryPath) || q.InUse.Contains(file.LibraryPath)) : file.Selected || isShader)
                if (!isShader || shaders.TryAdd(file.Target!, file.LibraryPath)) used.Add(file.LibraryPath);
        }
        return mod with
        {
            Choices = choices,
            Files = [.. mod.Files.Select(f => !f.InLibrary || f.Selected == used.Contains(f.LibraryPath) ? f : f with { Selected = !f.Selected, Kept = f.Selected })],
        };

        static HashSet<string> Paths(IEnumerable<ModOption> options) => options.SelectMany(o => o.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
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
        var there = files.Where(f => f.InLibrary).Select(f => f.LibraryPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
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
