namespace RonMods.Contracts;

/// <summary>
/// The UE4SS-settings.ini that a mod brings along with a UE4SS of its own. Of that UE4SS nothing else is used, but its author may have changed
/// the settings because the mod does not start without that. So ours runs with them while the mod is on. The file stays in the folder of
/// the mod and never counts as one of its installed files: older programs see a file of UE4SS that was left out.
/// </summary>
public static class Ue4ssSettings
{
    public const string FileName = "UE4SS-settings.ini";

    /// <summary>Where a UE4SS of this layout reads it.</summary>
    public static InstallTarget Target(Ue4ssLayout layout) => InstallTarget.Create(TargetRoot.Game, Ue4ssPaths.Root(layout) + "/" + FileName);

    /// <summary>
    /// The ones that lie beside a UE4SS.dll, with the layout that UE4SS has: at most one for each. Settings without a UE4SS are not among them;
    /// they are for another game or another purpose more often than not.
    /// Except in a zip this program made of a mod: that has the settings and never a UE4SS.
    /// </summary>
    /// <param name="paths">Of everything in the archive.</param>
    public static IReadOnlyDictionary<string, Ue4ssLayout> Find(IEnumerable<string> paths)
    {
        var all = paths.ToList();
        var known = all.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var exported = Target(Ue4ssLayout.New).RelativePath;
        if (known.Contains(ModDocuments.OwnGuideName) && all.Contains(exported)) return new Dictionary<string, Ue4ssLayout>(StringComparer.Ordinal) { [exported] = Ue4ssLayout.New };
        return all.Where(p => Ue4ssPaths.FileName(p).Equals(FileName, StringComparison.OrdinalIgnoreCase)).Select(p => (Path: p, Folder: p[..^FileName.Length]))
            .Where(f => known.Contains(f.Folder + "UE4SS.dll"))
            .Select(f => (f.Path, f.Folder, Layout: ("/" + f.Folder).EndsWith("/ue4ss/", StringComparison.OrdinalIgnoreCase) && !known.Contains(f.Folder + "dwmapi.dll") ? Ue4ssLayout.New : Ue4ssLayout.Old))
            .GroupBy(f => f.Layout).Select(g => g.OrderBy(f => f.Folder.Length).ThenBy(f => f.Path, StringComparer.Ordinal).First())
            .ToDictionary(f => f.Path, f => f.Layout, StringComparer.Ordinal);
    }

    /// <summary>
    /// The settings a mod has for a UE4SS of this layout. Those for the other layout are taken when there are no others: the names in the file are the same.
    /// Those that lie beside a version or part that is not in use do not count.
    /// </summary>
    public static ModFile? Of(ModPackage mod, Ue4ssLayout layout) => InUse(mod).OrderByDescending(f => f.SettingsFor == layout).FirstOrDefault();

    /// <summary>At most one for each layout. Those of a part that is ticked come before the ones of the mod itself: by hand they would be copied over them.</summary>
    public static IReadOnlyList<ModFile> InUse(ModPackage mod)
    {
        var noted = mod.Files.Where(f => f.SettingsFor is not null).ToList();
        if (noted.Count == 0) return [];
        var beside = noted.Select(f => (File: f, Options: mod.Choices.Select(c => OptionBeside(c, f.LibraryPath, mod.Files)).OfType<ModOption>().ToList())).ToList();
        return [.. beside.Where(f => f.Options.All(o => o.Picked)).OrderByDescending(f => f.Options.Count).Select(f => f.File).DistinctBy(f => f.SettingsFor)];
    }

    /// <summary>With several versions or parts in the archive each can have a UE4SS with settings beside it. All of them are noted; <see cref="InUse"/> picks.</summary>
    /// <param name="files">Everything in the archive.</param>
    public static IReadOnlyList<ModFile> ForVersions(IReadOnlyList<ModFile> files, IReadOnlyList<ModChoice> choices)
    {
        var core = files.Where(f => f is { Kind: FileKind.Ue4ssCore, Target: null, Generated: false }).Select(f => f.LibraryPath).ToList();
        if (core.Count == 0) return files;
        var versions = choices.Where(c => core.Exists(p => OptionBeside(c, p, files) is not null)).ToList();
        if (versions.Count == 0) return files;
        var found = new Dictionary<string, Ue4ssLayout>(StringComparer.Ordinal);
        foreach (var version in versions)
        {
            // Of versions each is looked at with what is for all of them; the parts and the mod itself each alone.
            var isOne = version.Mode == SelectionMode.ExactlyOne;
            foreach (var option in isOne ? version.Options : version.Options.Append<ModOption?>(null))
                foreach (var (path, layout) in Find(core.Where(p => OptionBeside(version, p, files) is var beside && (beside == option || (isOne && beside is null))))) found.TryAdd(path, layout);
        }
        return [.. files.Select(f => found.TryGetValue(f.LibraryPath, out var layout) && f.SettingsFor != layout ? f with { SettingsFor = layout } : f)];
    }

    /// <summary>
    /// The version or part whose files are nearer to this one than those of all others, and of a part also nearer than what is in the mod
    /// without it. Null when it is no nearer to one: then it is for all.
    /// </summary>
    /// <param name="files">Of the mod or the archive.</param>
    private static ModOption? OptionBeside(ModChoice choice, string path, IReadOnlyList<ModFile> files)
    {
        var folders = path.Split('/')[..^1];
        int Shared(string other)
        {
            var parts = other.Split('/')[..^1];
            var n = 0;
            while (n < folders.Length && n < parts.Length && folders[n].Equals(parts[n], StringComparison.OrdinalIgnoreCase)) n++;
            return n;
        }
        var near = choice.Options.Where(o => o.Files.Count > 0).Select(o => (Option: o, Shared: o.Files.Max(Shared))).OrderByDescending(o => o.Shared).Take(2).ToList();
        if (near.Count == 0 || near[0].Shared == 0 || (near.Count == 2 && near[0].Shared == near[1].Shared)) return null;
        if (choice.Mode == SelectionMode.ExactlyOne) return near[0].Option;
        var ofParts = choice.Options.SelectMany(o => o.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return files.Any(f => f is { Target: not null, Generated: false } && !ofParts.Contains(f.LibraryPath) && Shared(f.LibraryPath) >= near[0].Shared) ? null : near[0].Option;
    }

    /// <summary>As it is kept in the list of files of a mod.</summary>
    public static ModFile AsModFile(string libraryPath, long size, Ue4ssLayout layout) => new(libraryPath, FileKind.Ue4ssCore, null, size, false) { SettingsFor = layout };
}

public enum Ue4ssSettingsUse
{
    /// <summary>UE4SS runs with the settings of this mod, or with the same ones of another.</summary>
    InUse,
    /// <summary>Another mod with a higher priority has settings too.</summary>
    Covered,
    /// <summary>The player changed the file in the game. Theirs stays.</summary>
    ChangedByPlayer,
    /// <summary>The UE4SS in the game is not ours and keeps its own settings.</summary>
    NotOurUe4ss,
    /// <summary>No enabled mod needs UE4SS, so there is none in the game.</summary>
    NoUe4ss,
}

/// <param name="Winner">Name of the mod whose settings are used, for <see cref="Ue4ssSettingsUse.Covered"/>.</param>
/// <param name="IsPending">Only true after the next apply.</param>
public sealed record Ue4ssSettingsState(Ue4ssSettingsUse Use, string? Winner, bool IsPending);
