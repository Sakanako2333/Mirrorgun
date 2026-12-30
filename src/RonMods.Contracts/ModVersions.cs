namespace RonMods.Contracts;

/// <summary>
/// Settings of the player when one archive has several versions of a script, a dll or settings of the game: every version has its own, and
/// what was changed in one never shows up in another. A mod without such versions has nothing of this; its settings are kept as they always were.
/// </summary>
public static class ModVersions
{
    /// <summary>Whether versions of settings of the game (<see cref="FileKind.GameConfig"/>) can be switched as well. False leaves them as they were picked on import.</summary>
    public const bool SwitchesGameConfigs = true;

    private const string Start = " (版本 "; // zh only
    private const string And = " + ";
    private const int MaxLength = 40;

    /// <summary>A script folder, the dlls or the settings of the game of a mod: what a player's settings belong to as a whole. Null for every other file.</summary>
    /// <returns>The folder of <see cref="StoredPlayerFiles"/> as it is called without a version.</returns>
    public static string? FolderOf(ModPackage mod, ModFile file) => file.Target is null ? null : file.Kind switch
    {
        FileKind.Ue4ssMod => Ue4ssPaths.ModFolder(file.Target),
        FileKind.GameDll => GameDllPaths.StoreFolder(mod.FolderName),
        FileKind.GameConfig => GameConfigPaths.StoreFolder(mod.FolderName),
        _ => null,
    };

    /// <param name="version">Null = the folder of a mod without versions.</param>
    public static string StoreFolder(string folder, string? version) => version is null ? folder : folder + Start + version + ")";

    public static bool IsStoreFolder(string folder) => folder.Contains(Start, StringComparison.OrdinalIgnoreCase) && folder.EndsWith(')');

    public static string WithoutVersion(string storeFolder) => IsStoreFolder(storeFolder) ? storeFolder[..storeFolder.IndexOf(Start, StringComparison.OrdinalIgnoreCase)] : storeFolder;

    /// <summary>The version in the name of a folder of <see cref="StoredPlayerFiles"/>; null when it is not one of this folder.</summary>
    public static string? VersionIn(string storeFolder, string folder) =>
        storeFolder.StartsWith(folder + Start, StringComparison.OrdinalIgnoreCase) && storeFolder.EndsWith(')') ? storeFolder[(folder.Length + Start.Length)..^1] : null;

    /// <summary>With several questions about one folder its version has one part for each.</summary>
    public static IReadOnlyList<string> Parts(string version) => version.Split(And);

    /// <summary>The questions that decide which version of a folder is in use, by folder.</summary>
    public static ILookup<string, ModChoice> Questions(ModPackage mod)
    {
        var questions = mod.Choices.Where(c => c.Mode == SelectionMode.ExactlyOne && c.Options.Any(o => o.Version is not null)).ToList();
        if (questions.Count == 0) return Enumerable.Empty<(string, ModChoice)>().ToLookup(p => p.Item1, p => p.Item2);
        var files = FoldersByPath(mod);
        return questions.SelectMany(q => q.Options.SelectMany(o => o.Files).Select(files.GetValueOrDefault).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Select(f => (Folder: f, Question: q)))
            .ToLookup(p => p.Folder, p => p.Question, StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string?> FoldersByPath(ModPackage mod)
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in mod.Files) if (FolderOf(mod, file) is { } folder) result[file.LibraryPath] = folder;
        return result;
    }

    /// <summary>The version of every folder that has several, with the answers the mod has now.</summary>
    public static IReadOnlyDictionary<string, string> InUse(ModPackage mod) =>
        Questions(mod).ToDictionary(q => q.Key, q => Join(q.Select(c => c.Options.First(o => o.Picked).Version!)), StringComparer.OrdinalIgnoreCase);

    public static string Join(IEnumerable<string> parts) => string.Join(And, parts.Order(StringComparer.Ordinal));

    /// <summary>With any answer the mod has a file the player may change, or a place where it writes some itself.</summary>
    public static bool KeepsSettings(ModPackage mod) => mod.StoreFolders.Count > 0 || mod.Files.Any(f => f.InLibrary && FolderOf(mod, f) is not null);

    /// <summary>Folders of <see cref="StoredPlayerFiles"/> this mod can have, whatever is picked.</summary>
    public static bool MayOwn(ModPackage mod, string storeFolder)
    {
        if (mod.StoreFolders.Contains(storeFolder, StringComparer.OrdinalIgnoreCase)) return true;
        var questions = Questions(mod);
        foreach (var folder in mod.Files.Where(f => f.InLibrary).Select(f => FolderOf(mod, f)).OfType<string>().Concat(mod.SettingsReset?.Folders ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (folder.Equals(storeFolder, StringComparison.OrdinalIgnoreCase)) return true;
            if (VersionIn(storeFolder, folder) is not { } version) continue;
            var known = questions[folder].SelectMany(q => q.Options).Select(o => o.Version);
            if (Parts(version).All(p => known.Contains(p, StringComparer.OrdinalIgnoreCase))) return true;
        }
        return false;
    }

    /// <summary>The same with versions the mod had once. Only for a folder that no other mod may own.</summary>
    public static bool IsOf(ModPackage mod, string storeFolder) => MayOwn(mod, storeFolder)
        || mod.Files.Select(f => FolderOf(mod, f)).OfType<string>().Concat(mod.SettingsReset?.Folders ?? []).Any(f => VersionIn(storeFolder, f) is not null);

    /// <summary>Gives every option of a question about versions a name for its settings that stays the same for good.</summary>
    /// <param name="keeps">The name an option already has, e.g. from the version of the mod before.</param>
    public static IReadOnlyList<ModChoice> Named(IReadOnlyList<ModChoice> choices, IReadOnlyList<ModFile> files, Func<ModOption, string?> keeps)
    {
        var own = files.Where(f => f.AskedPlace is not null || (f.Target is not null && (f.Kind is FileKind.GameDll or FileKind.GameConfig || (f.Kind == FileKind.Ue4ssMod && Ue4ssPaths.ModFolder(f.Target) is not null)))).Select(f => f.LibraryPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (own.Count == 0 || !choices.Any(IsAboutVersions)) return choices;
        return [.. choices.Select(choice =>
        {
            if (!IsAboutVersions(choice)) return choice;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var kept = choice.Options.Select(o => keeps(o) is { } name && Clean(name) == name ? name : null).ToList();
            var names = kept.Select((name, i) => name is not null && kept.IndexOf(name) == i ? name : null).ToArray();
            used.UnionWith(names.OfType<string>());
            for (var i = 0; i < names.Length; i++)
            {
                if (names[i] is not null) continue;
                var plain = Clean(choice.Options[i].Title);
                var name = plain;
                for (var n = 2; !used.Add(name); n++) name = $"{plain} {n}";
                names[i] = name;
            }
            return choice with { Options = [.. choice.Options.Select((o, i) => o with { Version = names[i] })] };
        })];

        bool IsAboutVersions(ModChoice choice) => choice.Mode == SelectionMode.ExactlyOne && choice.Options.Any(o => o.Files.Any(own.Contains));
    }

    /// <summary>Fit for the name of a folder, and never with what separates its parts.</summary>
    private static string Clean(string title)
    {
        var text = string.Concat(title.Select(c => c is '(' ? '[' : c is ')' ? ']' : char.IsControl(c) || char.IsSurrogate(c) || "<>:\"/\\|?*+".Contains(c) ? ' ' : c));
        text = string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > MaxLength) text = text[..MaxLength];
        text = text.Trim(' ', '.');
        return text.Length == 0 ? "1" : text;
    }
}

/// <summary>
/// The mod was updated. As when the new one is copied over the old one by hand, its settings are the author's again: what the player changed
/// in a settings file of the mod is deleted, in all versions. The next apply does it in the same run, so that nothing is lost when that
/// fails, is undone, or never comes.
/// </summary>
/// <param name="Id">Different for every update; the engine notes what it has done.</param>
/// <param name="Folders">Of the old and the new archive, as <see cref="ModVersions.FolderOf"/> has them.</param>
public sealed record SettingsReset(string Id, IReadOnlyList<string> Folders)
{
    private const string TakenOver = "taken-over-";

    /// <summary>
    /// For a script that was taken over from the game: the settings it came with are the player's of today. What is kept from an earlier mod with
    /// such a folder does not go over them, but is put away and not deleted.
    /// </summary>
    public static SettingsReset ForTakenOver(IReadOnlyList<string> folders) => new(TakenOver + Guid.NewGuid().ToString("N"), folders);
    public bool PutsAway => Id.StartsWith(TakenOver, StringComparison.Ordinal);
}

/// <summary>What the engine has to know about the settings of mods. See <see cref="IDeploymentEngine.Settings"/>.</summary>
/// <param name="Files">Files that belong to one version of their folder, of all mods in the library.</param>
public sealed record ModSettings(IReadOnlyList<ResetTask> Resets, IReadOnlyList<VersionFile> Files)
{
    public static ModSettings None { get; } = new([], []);
}

/// <summary>A <see cref="SettingsReset"/> with what the library knows about it.</summary>
/// <param name="Versions">The versions there are now, by folder. A folder without any is missing.</param>
/// <param name="Spares">Folders of <see cref="StoredPlayerFiles"/> that another mod has as well.</param>
public sealed record ResetTask(string Id, Guid ModId, string ModName, IReadOnlyList<string> Folders, ILookup<string, string> Versions, Func<string, bool> Spares)
{
    /// <summary>The updated mod is switched on but cannot be installed now. Until it is, what the player changed stays kept.</summary>
    public bool Waits { get; init; }

    /// <summary>See <see cref="SettingsReset.PutsAway"/>.</summary>
    public bool PutsAway { get; init; }

    /// <summary>Does the mod still have this version of the folder? Null = the folder has none.</summary>
    public bool Knows(string folder, string? version) => version is null ? !Versions.Contains(folder)
        : Versions.Contains(folder) && ModVersions.Parts(version).All(p => Versions[folder].Contains(p, StringComparer.OrdinalIgnoreCase));
}

/// <param name="SourcePath">Absolute path in the library.</param>
/// <param name="Version">See <see cref="ModOption.Version"/>.</param>
public sealed record VersionFile(string SourcePath, string Version);

/// <param name="Folder">As in <see cref="StoredPlayerFiles"/>.</param>
/// <param name="IsSettings">The mod brought this settings file and the player changed it. False: changed code, or a file the archive does not have.</param>
/// <param name="WasThere">In the game before the mod. Never deleted.</param>
public sealed record ChangedFile(string Folder, string Path, bool IsSettings, bool WasThere);
