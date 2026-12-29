namespace RonMods.Contracts;

/// <summary>
/// Voices in one folder of the archive that does not say whose they are. The player says it, on import or any time later, and every profile
/// for itself: <see cref="Profile.Choices"/> has the folder under <paramref name="Id"/>, or nothing for "do not install".
/// </summary>
/// <param name="Id">Different after every import, as that of a <see cref="ModChoice"/>.</param>
/// <param name="SourceFolder">Folder in the archive; empty for its root.</param>
/// <param name="Files">Library paths. All of them are in the library.</param>
/// <param name="Suggestions">Folders of characters the name of the mod hints at, best first.</param>
/// <param name="Folder">Below <see cref="GameFolders.VoiceMod"/>. Null: not known yet or not wanted, so the files stay out of the game. As with <see cref="ModOption.Picked"/>, the store has the answer of the import and <see cref="ModRow"/> that of the active profile.</param>
public sealed record VoiceGroup(string Id, string SourceFolder, IReadOnlyList<string> Files, IReadOnlyList<string> Suggestions, string? Folder)
{
    public IReadOnlySet<string> Picked => Folder is null ? new HashSet<string>() : new HashSet<string> { Folder };
}

/// <summary>Pure rules about <see cref="VoiceGroup"/>, shared by the import, the store and the window.</summary>
public static class VoiceGroups
{
    /// <summary>What the player is told while there is no answer.</summary>
    public static string NotYet => Tr("还没选角色，暂时不会装进游戏，以后可以在详情里选。");

    /// <summary>Null for what cannot be the name of one folder.</summary>
    public static string? CleanFolder(string? text) =>
        text?.Trim() is { Length: > 0 } name && !name.Contains('/') && !name.Contains('\\') && SafePath.TryNormalize(name, out var folder, out _) && !folder.Contains('/') ? folder : null;

    public static InstallTarget PlaceOf(string folder, string path) => InstallTarget.Create(TargetRoot.Game, $"{GameFolders.VoiceMod}/{folder}/{path[(path.LastIndexOf('/') + 1)..]}");

    /// <summary>The questions of an import as they are kept with the mod, with every file that is or can be in use.</summary>
    /// <param name="import">Something that no other import has.</param>
    /// <param name="files">As <see cref="IPackageAnalyzer.Resolve"/> returns them.</param>
    public static IReadOnlyList<VoiceGroup> Of(PackageAnalysis analysis, ImportChoices choices, KeepPlan plan, IReadOnlyList<ModFile> files, string import)
    {
        if (analysis.VoiceQuestions.Count == 0) return [];
        var targets = files.ToDictionary(f => f.LibraryPath, f => f.Target, StringComparer.Ordinal);
        var leftOut = ModChoices.LeftOut(analysis, choices);
        var result = new List<VoiceGroup>();
        foreach (var question in analysis.VoiceQuestions)
        {
            string[] own = [.. question.SourcePaths.Where(p => targets.ContainsKey(p) && (plan.InLibrary.Contains(p) || !leftOut.Contains(p)))];
            if (own.Length > 0) result.Add(new VoiceGroup($"{import}.{question.Id}", question.SourceFolder, own, question.Suggestions, targets[own[0]] is { } target ? FolderOf(target) : null));
        }
        return result;
    }

    /// <summary>The folder of the character; null for a file that lies elsewhere or deeper.</summary>
    public static string? FolderOf(InstallTarget target)
    {
        const string root = GameFolders.VoiceMod + "/";
        return target.Root == TargetRoot.Game && target.RelativePath.StartsWith(root, StringComparison.OrdinalIgnoreCase) && target.RelativePath[root.Length..].Split('/') is [var folder, _] ? folder : null;
    }

    /// <summary>What can be used of groups that were read from a file: the paths and places in them have to be those of the mod.</summary>
    public static IReadOnlyList<VoiceGroup> Usable(IEnumerable<VoiceGroup> groups, IReadOnlyList<ModFile> files)
    {
        var byPath = files.Where(f => f.Kind == FileKind.VoiceOver).ToDictionary(f => f.LibraryPath, StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<VoiceGroup>();
        foreach (var group in groups)
        {
            var folder = CleanFolder(group.Folder);
            bool Fits(string path) => byPath.TryGetValue(path, out var file)
                && (folder is null ? file is { Target: null, Selected: false } : file.InLibrary && PlaceOf(folder, path).Equals(file.Target));
            string[] own = [.. group.Files.Where(p => Fits(p) && used.Add(p))];
            if (group.Id.Length > 0 && own.Length > 0 && ids.Add(group.Id))
                result.Add(group with { Files = own, Folder = folder, Suggestions = [.. group.Suggestions.Select(CleanFolder).OfType<string>()] });
        }
        // The one empty list there is, so that two mods without groups stay equal.
        if (result.Count == 0) return [];
        return result;
    }

    /// <summary>
    /// The files with every one that waits for a character marked as in the library. Versions before 1.3.0 drop that mark, because they know it
    /// only for files that have a place.
    /// </summary>
    public static IReadOnlyList<ModFile> Kept(IReadOnlyList<ModFile> files, IReadOnlyList<VoiceGroup> groups)
    {
        var waiting = groups.Where(g => g.Folder is null).SelectMany(g => g.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return waiting.Count == 0 ? files : [.. files.Select(f => f is { Selected: false, Kept: false } && waiting.Contains(f.LibraryPath) ? f with { Kind = FileKind.VoiceOver, Kept = true } : f)];
    }

    /// <summary>An answer that cannot be a folder leaves the one there is.</summary>
    internal static VoiceGroup Answer(VoiceGroup group, IReadOnlySet<string>? picked)
    {
        if (picked is null) return group;
        var folder = picked.Count == 0 ? null : CleanFolder(picked.First());
        return (folder is null && picked.Count > 0) || folder == group.Folder ? group : group with { Folder = folder };
    }

    /// <summary>False while the versions and parts that are picked leave all of its files out: then no answer changes anything.</summary>
    public static bool IsAsked(ModPackage mod, VoiceGroup group) => mod.Choices.Count == 0 || (ModChoices.LeftOut(mod) is var leftOut && group.Files.Any(p => !leftOut.Contains(p)));

    /// <summary>Those that would go into the game if somebody said whose voice it is.</summary>
    public static IEnumerable<VoiceGroup> Waiting(ModPackage mod) => mod.Voices.Where(g => g.Folder is null && IsAsked(mod, g));
}
