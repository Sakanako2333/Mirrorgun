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

    /// <summary>
    /// A dll or .asi that runs because it lies beside the game's exe, or any other file that comes with it: settings, sounds, texts.
    /// See <see cref="GameDllPaths"/>. Installed only after the player said that they trust the source.
    /// </summary>
    GameDll,

    /// <summary>An .ini for the game's folder ReadyOrNot/Config, see <see cref="GameConfigPaths"/>. May replace one that ships with the game.</summary>
    GameConfig,

    // ---- recognised, never installed ----
    /// <summary>Any other .sav. May be the player's real progress. Never installed.</summary>
    PlayerSave,
    /// <summary>Any other .ini.</summary>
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
            or FileKind.ReShadePreset or FileKind.ReShadeShader or FileKind.ReShadeCore or FileKind.GameDll or FileKind.GameConfig;

    /// <summary>True when the target may be a file Steam owns.</summary>
    public static bool MayReplaceGameFile(this FileKind kind) => kind is FileKind.FmodBank or FileKind.Movie or FileKind.GameConfig;
}

/// <summary>One file kept in the mod library.</summary>
/// <param name="LibraryPath">Relative to the mod's own folder in the library, '/' separators.</param>
/// <param name="Target">
/// Null when the file is not installable. For <see cref="FileKind.Pak"/> this is the path WITHOUT load order:
/// ManagedPaks/&lt;file name or sub path&gt;; the per-mod ordered folder is inserted by <see cref="ILoadOrderPlanner"/>.
/// </param>
/// <param name="Selected">
/// True = the file is in the library and in use. False = it was left out on import (another variant, an optional part, or not
/// installable). Since 1.3.5 it lies in the mod's folder all the same, as everything that was in the archive; before, only its name was remembered.
/// </param>
public sealed record ModFile(string LibraryPath, FileKind Kind, InstallTarget? Target, long Size, bool Selected)
{
    /// <summary>
    /// Only when not <see cref="Selected"/>: the file is in the library all the same, for another answer to one of <see cref="ModPackage.Choices"/>
    /// or <see cref="ModPackage.Voices"/>.
    /// Whoever does not know about this takes the file for one that was left out, which is safe.
    /// </summary>
    public bool Kept { get; init; }

    public bool InLibrary => Selected || Kept;

    /// <summary>Why it does not go into the game. Null for nearly every file. Counts only without a <see cref="Target"/>: see <see cref="AskedPlace"/>.</summary>
    public FileRefusal? Refused { get; init; }

    /// <summary>
    /// Where it goes when the player says so: a dll whose archive does not name a folder, and what lies in one folder with it; or dlls and
    /// settings that came with the game's own program (<see cref="RefusalReason.WithTheGame"/>). Until then,
    /// and when they leave the latter out, the file has no <see cref="Target"/>. See <see cref="ModPackage.WithDlls"/>.
    /// </summary>
    public InstallTarget? AskedPlace { get; init; }

    /// <summary>With <see cref="AskedPlace"/>: its kind while it is not installed.</summary>
    public FileKind KindUnplaced { get; init; }

    /// <summary>
    /// The dll that the author put beside this file in an optional part and that cannot be installed; several are separated by '/'. The file
    /// itself can, but may do nothing without it. For <see cref="Refusals.Beside"/>.
    /// </summary>
    public string? BesideRefused { get; init; }

    /// <summary>By the name of its folder or its own a copy of the game's file that the author keeps, not a part of the mod. Only a guess: it is offered, and off at first.</summary>
    public bool LooksOriginal { get; init; }

    /// <summary>
    /// Settings of UE4SS that belong to this mod, and the layout of the UE4SS they lay beside, see <see cref="Ue4ssSettings"/>. Null for every other file.
    /// Such a file is never <see cref="Selected"/> and has no <see cref="Target"/>.
    /// </summary>
    public Ue4ssLayout? SettingsFor { get; init; }

    /// <summary>For a script that comes with UE4SS and has another content here. Null for the same content, for every other file and for mods from an older version.</summary>
    public BundledScriptState? BundledScript { get; init; }

    /// <summary>Could not be unpacked when the mod was imported, so it is not in the library although the mod needs it. Only said to the store, which does not keep it.</summary>
    public bool IsBroken { get; init; }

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
    public bool Editable => Target is not null && (Kind == FileKind.GameConfig || (Kind == FileKind.GameDll ? GameDllPaths.IsPlayerEditable(Target) : Kind is FileKind.Ue4ssMod or FileKind.Ue4ssCore && Ue4ssPaths.IsPlayerEditable(Target)));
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

    /// <summary>
    /// With <see cref="IsPatch"/>: the mod the import window asked about when the player said so. Settles for this pair what names and pages
    /// can only suggest; for all other mods those count as ever. It may be gone from the library, or null when none was named.
    /// </summary>
    public Guid? PatchOf { get; init; }

    /// <summary>More mods it is a patch for, as the import window listed them. A mod in here counts like <see cref="PatchOf"/>.</summary>
    // Always the same empty list, so that two sources without one are equal.
    public IReadOnlyList<Guid> AlsoPatchOf { get; init => field = value.Count == 0 ? [] : value; } = [];

    /// <summary>The player picked the mods in the window, so it is a patch for these and no others, whatever names and pages suggest.</summary>
    public bool PatchOfOnly { get; init; }

    /// <summary>All the mods it was said to be a patch for.</summary>
    public IEnumerable<Guid> SaidPatchOf => IsPatch != true ? [] : PatchOf is { } first ? AlsoPatchOf.Prepend(first) : AlsoPatchOf;

    /// <summary>
    /// Came in a group file, and the player did not say that they trust its sender. Only matters for a mod with a dll
    /// (<see cref="ModPackage.NeedsTrust"/>). Or was imported from an archive with a dll without a yes; it is in the library and stays off until
    /// there is one.
    /// </summary>
    public bool Untrusted { get; init; }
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

    /// <summary>Voices of which the archive does not say whose they are. Empty for most mods.</summary>
    public IReadOnlyList<VoiceGroup> Voices { get; init; } = [];

    /// <summary>Set by an update until the next apply.</summary>
    public SettingsReset? SettingsReset { get; init; }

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

    /// <summary>A patch with several languages, of which the one of the voices that are on goes into the game.</summary>
    public bool FollowsLanguage => Source.IsPatch == true && InstallFiles.Any(f => f.Language is not null);

    /// <summary>Puts a dll beside the game's exe.</summary>
    public bool HasGameDll => InstallFiles.Any(f => f.Kind == FileKind.GameDll);

    /// <summary>Has settings of the game itself.</summary>
    public bool HasGameConfig => InstallFiles.Any(f => f.Kind == FileKind.GameConfig);

    /// <summary>The player is asked before it is enabled for the first time, or when they pick the part with the dll, see <see cref="IModManager.TrustAsync"/>.</summary>
    public bool NeedsTrust => Source.Untrusted && HasGameDll;

    /// <summary>The player has answered what is asked before the mod is enabled for the first time, see <see cref="AsksFirst"/>.</summary>
    public bool IsSettled { get; init; }

    /// <summary>Has dlls or settings that go into the game only when the player says so, whatever they said so far.</summary>
    public bool CanPlaceDlls => Files.Any(f => f is { AskedPlace: not null, Refused: not null });

    /// <summary>The archive has the game's own program too (<see cref="RefusalReason.WithTheGame"/>). Then the rest can be installed without them.</summary>
    public bool PlacesFilesOfTheGame => Files.Any(f => f is { AskedPlace: not null, Refused.Reason: RefusalReason.WithTheGame });

    /// <summary>
    /// Has a dll of which the archive does not say where it goes, and the player has not said it either. Until they do nothing of the mod is
    /// installed: with the dll or not at all.
    /// </summary>
    public bool WaitsForPlace => CanPlaceDlls && !PlacesFilesOfTheGame && !HasPlacedDlls;

    /// <summary>They said yes.</summary>
    public bool HasPlacedDlls => Files.Any(f => f is { AskedPlace: not null, Refused: not null, Target: not null });

    /// <summary>What maps are made with: its settings are for the editor and may upset the game. Installed like any others, but never without asking.</summary>
    public bool IsMapProject => HasGameConfig && Files.Any(f => f.LibraryPath.EndsWith(".uproject", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Something the program cannot judge is to be settled by the player before the mod is enabled for the first time: where a dll goes, that
    /// a file is left out, or that this is a <see cref="IsMapProject"/>. See <see cref="IModManager.SettleAsync"/>.
    /// </summary>
    public bool AsksFirst => WaitsForPlace || (!IsSettled && (CanPlaceDlls || IsMapProject || (InstallFiles.Any() && Refusals.LeftOut(Files) is not null)));

    /// <summary>The mod after the player's answer about <see cref="CanPlaceDlls"/>.</summary>
    public ModPackage WithDlls(bool placed)
    {
        if (!CanPlaceDlls) return this;
        // Of two versions of a dll only the picked one is in use. The other one is ready to be switched to.
        var left = placed ? ModChoices.LeftOut(this) : new HashSet<string>();
        return this with
        {
            Files = [.. Files.Select(f => f.AskedPlace is null ? f : placed
                ? f with { Kind = GameConfigPaths.Fits(f.AskedPlace) ? FileKind.GameConfig : FileKind.GameDll, Target = f.AskedPlace, Selected = !left.Contains(f.LibraryPath), Kept = left.Contains(f.LibraryPath) }
                : f with { Kind = f.KindUnplaced, Target = null, Selected = f.KindUnplaced == FileKind.Document, Kept = false })],
        };
    }

    /// <summary>Folders of <see cref="StoredPlayerFiles"/> that hold what the player changed in this mod, for the versions that are in use. All there can be: <see cref="ModVersions.MayOwn"/>.</summary>
    public IReadOnlyList<string> StoreFolders
    {
        get
        {
            string[] folders = [.. Ue4ss?.Folders ?? [], .. HasGameDll || CanPlaceDlls ? new[] { GameDllPaths.StoreFolder(FolderName) } : [], .. HasGameConfig ? new[] { GameConfigPaths.StoreFolder(FolderName) } : []];
            var versions = Choices.Count == 0 ? null : ModVersions.InUse(this);
            return versions is null or { Count: 0 } ? folders : [.. folders.Select(f => ModVersions.StoreFolder(f, versions.GetValueOrDefault(f)))];
        }
    }

    /// <summary>Contains scripts or dlls that run on the player's PC.</summary>
    public bool HasCode => Files.Any(f => f.Selected && f.Kind is FileKind.Ue4ssMod or FileKind.GameDll);
}

/// <summary>A named set of enabled mods with their order.</summary>
/// <param name="Order">All known mods, first = loaded first = lowest priority. Later entries win conflicts.</param>
/// <param name="Enabled">Subset of <paramref name="Order"/>.</param>
public sealed record Profile(Guid Id, string Name, IReadOnlyList<Guid> Order, IReadOnlySet<Guid> Enabled)
{
    private static readonly IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> NoChoices = new Dictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>>();

    /// <summary>
    /// The answers of this profile to <see cref="ModPackage.Choices"/> and <see cref="ModPackage.Voices"/>: per mod the picked options by choice, and the
    /// folder of the character by group of voices. A mod or choice that is
    /// missing has the answer from the import. For <see cref="ModChoices.With"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> Choices { get; init; } = NoChoices;

    /// <summary>The last <see cref="KeptIn.Run"/> after which the mods that could not be taken out were ticked again here.</summary>
    public string? KeptInRun { get; init; }
}

/// <summary>The main window as the player left it, in units that do not depend on the scaling of the screen.</summary>
public sealed record WindowSize(double Width, double Height, bool Maximized)
{
    /// <summary>Somebody may have typed it in.</summary>
    public bool IsUsable => double.IsFinite(Width) && double.IsFinite(Height) && Width is > 0 and < 20_000 && Height is > 0 and < 20_000;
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

    /// <summary><see cref="Contracts.Language.Chinese"/>, <see cref="Contracts.Language.EnglishCode"/>, or null for the language of Windows. Used from the next start on.</summary>
    public string? Language { get; init; }

    /// <summary>The main list starts with the mod that wins every conflict. False = it ends with it. Only how it is shown.</summary>
    public bool HighestPriorityFirst { get; init; }

    /// <summary>Widths the player dragged the columns of the main list to, by column name. Null = as designed.</summary>
    public IReadOnlyDictionary<string, double>? ColumnWidths { get; init; }

    /// <summary>Null = as designed.</summary>
    public WindowSize? Window { get; init; }

    /// <summary>"dark", "light", or null to follow Windows.</summary>
    public string? Theme { get; init; }

    /// <summary>The program looks for new versions of itself by itself. It never downloads one unasked.</summary>
    public bool AutoUpdate { get; init; } = true;

    /// <summary>After a start the program asks Nexus by itself whether linked mods have new versions. False = only when the player asks for it.</summary>
    public bool AutoCheckMods { get; init; } = true;

    /// <summary>"mirror", "direct", or null for automatic (GitHub direct first, then mirrors).</summary>
    public string? GitHubMirrorMode { get; init; }

    /// <summary>Optional custom HTTPS mirror prefix for GitHub downloads (e.g. "https://mirror.example.com/").</summary>
    public string? GitHubMirrorUrl { get; init; }

    /// <summary>The library folder the player wants to keep where it is; asked about once.</summary>
    public string? LibraryStaysAt { get; init; }

    /// <summary>Names the records of Vortex that the player no longer cares about, e.g. after uninstalling it without a purge. A new deployment has others.</summary>
    public string? IgnoredVortexRecords { get; init; }

    /// <summary>
    /// The mods that were brought over from Vortex or from the game folder. As long as the library has no others and none was applied, more can be
    /// brought over, see <see cref="ManagerState.CanMigrate"/>.
    /// </summary>
    // Always the same empty list, so that two without one are equal.
    public IReadOnlyList<Guid> MigratedMods { get; init => field = value.Count == 0 ? [] : value; } = [];

    /// <summary>Mods were brought over, and the game has not been restored since. What they came from can still be in it.</summary>
    public bool RestoreAfterMigration { get; init; }

    /// <summary>Mods came over from Vortex, and the player has not said yet what becomes of those put into the game by hand. The restore deletes them.</summary>
    public bool AsksForHandPlaced { get; init; }

    /// <summary>Names of notices above the main list that the player dismissed and that would still be shown otherwise. Null = none.</summary>
    public IReadOnlyList<string>? DismissedNotices { get; init; }

    /// <summary>
    /// False = last used by a version up to 1.3.5, where some patches counted wherever they were in the list. Their places are put right once.
    /// </summary>
    public bool PatchesFollowOrder { get; init; }
}
