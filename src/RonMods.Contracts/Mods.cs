namespace RonMods.Contracts;

/// <summary>What a file inside a mod archive is.</summary>
public enum FileKind
{
    /// <summary>Normal .pak. Deployed into its own folder below <see cref="GameFolders.ManagedPaks"/>.</summary>
    Pak,
    /// <summary>.bank for FMOD. Usually replaces a file that ships with the game.</summary>
    FmodBank,
    /// <summary>.ogg and subtitle files (sub_*.csv) below VO_MOD/&lt;character&gt;. The game does not read .wav.</summary>
    VoiceOver,
    /// <summary>.mp4. Usually replaces a file that ships with the game.</summary>
    Movie,
    /// <summary>&lt;map&gt;_WorldGen_&lt;number&gt;.sav: a generated map cache, not player progress. Must match the version of its map.</summary>
    WorldGenSave,

    // ---- UE4SS; see Ue4ssPaths for where these may go ----
    /// <summary>A .pak below LogicMods, loaded by UE4SS's BPModLoaderMod. The game finds its content by the file name, so it is never renamed.</summary>
    LogicModPak,
    /// <summary>
    /// Any file of a script mod: everything below Mods/&lt;name&gt; (lua, dll, settings, images, ...) or a library of its own
    /// below Mods/shared. Code that runs on the player's PC. The target always names the new layout.
    /// </summary>
    Ue4ssMod,
    /// <summary>
    /// A file of UE4SS itself. In a mod's file list it has no target and is never selected; only the files of
    /// <see cref="IModStore.Loader"/> are installed, with targets in the layout that copy of UE4SS uses.
    /// </summary>
    Ue4ssCore,

    /// <summary>
    /// A file of ronbank, see <see cref="RonbankPaths"/>. In a mod's file list it has no target and is never selected; only the
    /// files of <see cref="IModStore.BankLoader"/> are installed.
    /// </summary>
    BankLoader,

    // ---- ReShade, see ReShadePaths ----
    /// <summary>A preset (.ini). Known by its content, see <see cref="ReShadePreset.Read"/>.</summary>
    ReShadePreset,
    /// <summary>A shader, a texture, or another file that belongs to them.</summary>
    ReShadeShader,
    /// <summary>
    /// ReShade itself and its settings. In a mod's file list it has no target and is never selected; only the files of
    /// <see cref="IModStore.ReShade"/> are installed.
    /// </summary>
    ReShadeCore,

    // ---- recognised, never installed ----
    /// <summary>Any other .sav. May be the player's real progress. Never installed.</summary>
    PlayerSave,
    Config,
    /// <summary>dxgi.dll and similar, add-ons of ReShade.</summary>
    Injector,
    Executable,
    NestedArchive,
    /// <summary>readme, images, links.</summary>
    Document,
    Unknown,
}

public static class FileKindExtensions
{
    /// <summary>True for every kind that can be put into the game, UE4SS included.</summary>
    public static bool CanDeploy(this FileKind kind) =>
        kind is FileKind.Pak or FileKind.FmodBank or FileKind.VoiceOver or FileKind.Movie or FileKind.WorldGenSave
            or FileKind.LogicModPak or FileKind.Ue4ssMod or FileKind.Ue4ssCore or FileKind.BankLoader
            or FileKind.ReShadePreset or FileKind.ReShadeShader or FileKind.ReShadeCore;

    /// <summary>
    /// True when the target may be a file Steam owns. Those are always copied, never hard linked: Steam may patch
    /// the file in place, which through a hard link would also change the copy in the mod library.
    /// </summary>
    public static bool MayReplaceGameFile(this FileKind kind) => kind is FileKind.FmodBank or FileKind.Movie;

    /// <summary>
    /// True for files that are never hard linked, whatever the settings say: Steam may patch banks and movies in
    /// place, the game may rewrite a WorldGen save in place, voice files (with subtitles) are small, players edit script files, and ReShade writes to presets.
    /// </summary>
    public static bool AlwaysCopy(this FileKind kind) => kind is not (FileKind.Pak or FileKind.LogicModPak);
}

/// <summary>One file kept in the mod library.</summary>
/// <param name="LibraryPath">Relative to the mod's own folder in the library, '/' separators.</param>
/// <param name="Target">
/// Null when the file is not installable. For <see cref="FileKind.Pak"/> this is the path WITHOUT load order:
/// ManagedPaks/&lt;file name or sub path&gt;; the per-mod ordered folder is inserted by <see cref="ILoadOrderPlanner"/>.
/// </param>
/// <param name="Selected">
/// True = the file is in the library and in use. False = it was left out on import (another variant, an optional part, or not
/// installable) and is only remembered by name; it does not exist on disk, unless <see cref="Kept"/> is set.
/// </param>
public sealed record ModFile(string LibraryPath, FileKind Kind, InstallTarget? Target, long Size, bool Selected)
{
    /// <summary>
    /// Only when not <see cref="Selected"/>: the file is in the library all the same, for another answer to one of <see cref="ModPackage.Choices"/>.
    /// Whoever does not know about this takes the file for one that was left out, which is safe.
    /// </summary>
    public bool Kept { get; init; }

    public bool InLibrary => Selected || Kept;

    /// <summary>Not in the archive but written by the manager on import, e.g. an empty enabled.txt.</summary>
    public bool Generated { get; init; }

    /// <summary>
    /// Set when the mod has the same thing in several languages and all are in the library: goes into the game only while
    /// that language is in use. Null for everything else.
    /// </summary>
    public FileLanguage? Language { get; init; }

    /// <summary>
    /// Lower-case hex. Filled by the store when a mod is added, for selected files of UE4SS, ronbank and ReShade only; null for everything else
    /// and for mods from an older version.
    /// </summary>
    public string? Sha256 { get; init; }

    /// <summary>Follows from kind and target; written to disk only for people who read the file.</summary>
    public ModPart Part => Kind switch
    {
        FileKind.Pak => ModPart.Pak,
        FileKind.LogicModPak => ModPart.LogicMod,
        FileKind.Ue4ssCore or FileKind.BankLoader or FileKind.ReShadeCore => ModPart.Loader,
        FileKind.Ue4ssMod => Target is not null && Ue4ssPaths.IsShared(Target) ? ModPart.Shared : ModPart.Script,
        _ => ModPart.Other,
    };

    /// <summary>A settings file: the player's version survives an update of the mod.</summary>
    public bool Editable => Kind is FileKind.Ue4ssMod or FileKind.Ue4ssCore && Target is not null && Ue4ssPaths.IsPlayerEditable(Target);
}

/// <param name="Group">The choice it belongs to; a mod can have several.</param>
/// <param name="Language">See <see cref="ModLanguage"/>.</param>
public sealed record FileLanguage(string Group, string Language);

public enum ModPart
{
    Pak,
    LogicMod,
    Script,
    /// <summary>A library below Mods/shared that does not come with UE4SS.</summary>
    Shared,
    /// <summary>UE4SS itself, ronbank or ReShade.</summary>
    Loader,
    /// <summary>Banks, voices, movies, map caches, and everything that is not installed.</summary>
    Other,
}

/// <summary>Where a mod came from. Every field may be unknown.</summary>
public sealed record ModSource(string? OriginalFileName, string? Sha256, int? NexusModId, string? NexusVersion, DateTimeOffset? NexusUploadedAt)
{
    /// <summary>The exact file on Nexus. Known when the linked address named it or the installed file could be matched.</summary>
    public long? NexusFileId { get; init; }

    /// <summary>What the player said on import: a patch for other mods or not. Null when nobody was asked, or before 0.5.1.</summary>
    public bool? IsPatch { get; init; }
}

/// <summary>An installed ("in the library") mod.</summary>
/// <param name="FolderName">Folder in the library that holds the files. ASCII, unique, stable after import.</param>
public sealed record ModPackage(
    Guid Id,
    string Name,
    string FolderName,
    string? Version,
    ModSource Source,
    DateTimeOffset ImportedAt,
    IReadOnlyList<ModFile> Files,
    string? Notes)
{
    /// <summary>
    /// The player's own words for finding mods, any number per mod, in the order they were added. Written the same way for every
    /// mod that has them; see <see cref="ModTags"/>. Unlike groups they switch and export nothing.
    /// </summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Questions of the import that can be answered again. Empty for most mods.</summary>
    public IReadOnlyList<ModChoice> Choices { get; init; } = [];

    /// <summary>Of the files in use.</summary>
    public long TotalSize => Files.Where(f => f.Selected).Sum(f => f.Size);
    /// <summary>With the files that wait for another answer to <see cref="Choices"/>.</summary>
    public long LibrarySize => Files.Where(f => f.InLibrary).Sum(f => f.Size);
    /// <summary>What has to be in the game while the mod is on. All of it or nothing.</summary>
    public IEnumerable<ModFile> InstallFiles => Files.Where(f => f.Selected && f.Target is not null && f.Kind.CanDeploy());

    /// <summary>Null when no part of the mod needs UE4SS. Worked out from <see cref="Files"/> on every call.</summary>
    public Ue4ssInfo? Ue4ss => Ue4ssInfo.Of(Files);

    /// <summary>Has sounds that only play with ronbank. They are installed without it too.</summary>
    public bool NeedsRonbank => InstallFiles.Any(f => f.Kind == FileKind.FmodBank && RonbankPaths.NeedsLoader(f.Target!));

    /// <summary>Has presets or shaders for ReShade. They are installed without it too.</summary>
    public bool NeedsReShade => InstallFiles.Any(f => f.Kind is FileKind.ReShadePreset or FileKind.ReShadeShader);

    /// <summary>Contains scripts or dlls that run on the player's PC.</summary>
    public bool HasCode => Files.Any(f => f.Selected && f.Kind == FileKind.Ue4ssMod);
}

/// <summary>A named set of enabled mods with their order.</summary>
/// <param name="Order">All known mods, first = loaded first = lowest priority. Later entries win conflicts.</param>
/// <param name="Enabled">Subset of <paramref name="Order"/>.</param>
public sealed record Profile(Guid Id, string Name, IReadOnlyList<Guid> Order, IReadOnlySet<Guid> Enabled)
{
    private static readonly IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> NoChoices = new Dictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>>();

    /// <summary>
    /// The answers of this profile to <see cref="ModPackage.Choices"/>: per mod the picked options by choice. A mod or choice that is
    /// missing has the answer from the import. For <see cref="ModChoices.With"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> Choices { get; init; } = NoChoices;
}

public sealed record AppSettings
{
    /// <summary>The "Ready Or Not" folder. Null until found or picked.</summary>
    public string? GameRoot { get; init; }
    /// <summary>Folder for mod files and original-file backups. Null = <see cref="IAppPaths.DefaultLibraryRoot"/>.</summary>
    public string? LibraryRoot { get; init; }
    public Guid? ActiveProfileId { get; init; }
    /// <summary>Steam build id seen at the last successful deploy; used to warn after a game update.</summary>
    public string? LastDeployedBuildId { get; init; }
    public bool EnableAfterImport { get; init; } = true;

    /// <summary>
    /// True: the game gets its own copy of every mod file, so that a file overwritten in the game folder can be put
    /// right from the library. False: paks share one file with the library (hard link), which saves space.
    /// </summary>
    public bool KeepSeparateCopies { get; init; } = true;

    /// <summary><see cref="Contracts.Language.Chinese"/>, <see cref="Contracts.Language.EnglishCode"/>, or null for the language of Windows. Used from the next start on.</summary>
    public string? Language { get; init; }

    /// <summary>The main list starts with the mod that wins every conflict. False = it ends with it. Only how it is shown.</summary>
    public bool HighestPriorityFirst { get; init; }

    /// <summary>Widths the player dragged the columns of the main list to, by column name. Null = as designed.</summary>
    public IReadOnlyDictionary<string, double>? ColumnWidths { get; init; }

    /// <summary>"dark", "light", or null to follow Windows.</summary>
    public string? Theme { get; init; }

    /// <summary>The program looks for new versions of itself by itself. It never downloads one unasked.</summary>
    public bool AutoUpdate { get; init; } = true;

    /// <summary>The library folder the player wants to keep where it is; asked about once.</summary>
    public string? LibraryStaysAt { get; init; }

    /// <summary>Names the records of Vortex that the player no longer cares about, e.g. after uninstalling it without a purge. A new deployment has others.</summary>
    public string? IgnoredVortexRecords { get; init; }
}
