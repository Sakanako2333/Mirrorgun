namespace RonMods.Contracts;

/// <param name="RootPath">Absolute path of the "Ready Or Not" folder.</param>
/// <param name="LocalAppDataPath">Absolute path of %LocalAppData%\ReadyOrNot (may not exist yet).</param>
/// <param name="BuildId">From the Steam app manifest; null when unknown.</param>
public sealed record GameInstall(string RootPath, string LocalAppDataPath, string? BuildId, DateTimeOffset? LastUpdated)
{
    public string Resolve(InstallTarget target)
    {
        var root = target.Root == TargetRoot.Game ? RootPath : LocalAppDataPath;
        return Path.Combine(root, target.RelativePath.Replace('/', Path.DirectorySeparatorChar));
    }
}

public interface IGameLocator
{
    /// <summary>Looks through all Steam libraries. Null when the game is not installed.</summary>
    GameInstall? Detect();

    /// <summary>Accepts the game folder or a folder inside it. Null when it is not Ready or Not.</summary>
    GameInstall? FromFolder(string folder);

    bool IsGameRunning();

    /// <summary>Starts the game through Steam (steam://rungameid/1144200).</summary>
    void Launch();

    /// <summary>
    /// Asks Steam to verify the game files (steam://validate/1144200); Steam then downloads changed or missing ones.
    /// Returns at once; there is no way to learn the result.
    /// </summary>
    void VerifyFiles() => throw new NotSupportedException();

    /// <summary>
    /// The files that belong to this version of the game, relative to its folder, '/' separators, any case. From the list Steam keeps for every
    /// installed game. Null when there is none or it cannot be read.
    /// </summary>
    IReadOnlySet<string>? OriginalFiles(GameInstall game) => null;

    /// <summary>For copies the player can take something out of. A sandbox has one of its own.</summary>
    string TempFolder => Path.GetTempPath();

    /// <summary>Steam has installed the game in this folder, so it can bring back what is missing there.</summary>
    bool IsKnownToSteam(GameInstall game) => game.BuildId is not null;
}

public enum EnvironmentFindingKind
{
    ForeignPak,
    ModIoFolder,
    Ue4ssInstalled,
    VortexManaged,
    IoStoreGame,
    LooseVoiceFolder,
    MissingFolder,
    GameUpdated,
    /// <summary>Files that ship with the game changed although the game version did not.</summary>
    GameFilesModified,
}

/// <param name="Message">Chinese, says what was found and what it means for the user.</param>
/// <param name="Paths">Absolute paths.</param>
public sealed record EnvironmentFinding(EnvironmentFindingKind Kind, IssueSeverity Severity, string Message, IReadOnlyList<string> Paths);

/// <param name="ForeignPaks">Paks that neither ship with the game nor were installed by us, relative to the game root.</param>
public sealed record EnvironmentReport(IReadOnlyList<EnvironmentFinding> Findings, IReadOnlyList<string> ForeignPaks)
{
    public Ue4ssState Ue4ss { get; init; } = Ue4ssState.None;

    public RonbankFound Ronbank { get; init; }

    public ReShadeFound ReShade { get; init; }

    /// <summary>File names (no folder) of the effects (.fx) and the files they include (.fxh, ...) in the game's reshade-shaders that are not ours. Empty when there is no such folder.</summary>
    public IReadOnlySet<string> ForeignShaders { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Read-only look at the game folder. Must never write.</summary>
public interface IEnvironmentInspector
{
    EnvironmentReport Inspect(GameInstall game, AppSettings settings, IReadOnlySet<InstallTarget> managed);
}

/// <summary>Why nothing can be said about changes to the game's own files.</summary>
public enum StockNotCompared
{
    /// <summary>They were compared.</summary>
    No,
    /// <summary>There was no record of this game yet; it was made in this run of the program.</summary>
    FirstTime,
    /// <summary>The record was of another version of the game; the one of this version was made in this run of the program.</summary>
    GameUpdated,
    /// <summary>Steam was asked to repair the files and may still be at it, see <see cref="IStockFileWatch.RecordAgainLater"/>.</summary>
    SteamRepairs,
    /// <summary>The game's version is not known.</summary>
    NoVersion,
    /// <summary>The record or a folder of the game cannot be read.</summary>
    Unreadable,
}

/// <param name="Changed">As <see cref="IStockFileWatch.Check"/> returns them.</param>
public sealed record StockCheck(IReadOnlyList<string> Changed, StockNotCompared NotCompared);

/// <summary>
/// Remembers size and time of the stock paks, banks and movies per build id (DataRoot/stock-files.json), to notice
/// when somebody overwrites them. Reads the game folder, never writes there.
/// </summary>
public interface IStockFileWatch
{
    /// <summary>
    /// Files that changed since they were recorded for this build, relative to the game folder. A new build id or a
    /// first run records the current files and returns nothing. Files we replaced ourselves are left out.
    /// </summary>
    IReadOnlyList<string> Check(GameInstall game, IReadOnlySet<InstallTarget> managed);

    /// <summary><see cref="Check"/>, and whether the files were really compared with an earlier record.</summary>
    StockCheck Compare(GameInstall game, IReadOnlySet<InstallTarget> managed) => new(Check(game, managed), StockNotCompared.No);

    /// <summary>Records the current files as good, e.g. after Steam verified them.</summary>
    void Accept(GameInstall game, IReadOnlySet<InstallTarget> managed);

    /// <summary>
    /// Steam is about to change files, and nobody learns when it is done: for the next 12 hours, also across restarts,
    /// every check records the current files and returns nothing, and so does the first check after that. From then on
    /// files are compared with the last record.
    /// <see cref="Accept"/> ends this period.
    /// </summary>
    void RecordAgainLater(GameInstall game);
}

/// <summary>
/// App folders. Environment variables override the defaults so tests and the Mac build never touch real data:
/// RONMODS_DATA (settings, state), RONMODS_LIBRARY, RONMODS_GAME (game folder), RONMODS_LOCALAPPDATA (replaces %LocalAppData%\ReadyOrNot),
/// RONMODS_VORTEXDATA (replaces %AppData%\Vortex).
/// </summary>
public interface IAppPaths
{
    /// <summary>
    /// Name of the mod library inside a folder that has other content. Not the name of the program: its own folder is
    /// often called that, and players want to keep the library in or beside it.
    /// </summary>
    const string LibraryFolderName = "Library";

    /// <summary>%LocalAppData%\Mirrorgun</summary>
    string DataRoot { get; }
    string GameLocalAppData { get; }

    /// <summary>
    /// The folder "Library" beside the program. When the program folder is not known (tests, development), the place
    /// used before 0.6.0.
    /// </summary>
    string DefaultLibraryRoot(string? gameRoot);

    /// <summary>
    /// The default before 0.6.0: DataRoot\Library when the game is on the system drive, otherwise
    /// &lt;drive&gt;:\Mirrorgun\Library. A library found there is moved to the program.
    /// </summary>
    string LegacyLibraryRoot(string? gameRoot) => DefaultLibraryRoot(gameRoot);

    /// <summary>Where Mirrorgun.exe is; null for tests and development. RONMODS_PROGRAM replaces it.</summary>
    string? ProgramFolder => null;

    /// <summary>Why no library can be kept beside the program where it is now, with what to do; null when it can.</summary>
    string? ProgramFolderProblem(string? gameRoot) => null;

    /// <summary>
    /// A build to try things with uses no game and no library outside this folder, whoever names it: the player or records that were
    /// copied from a real library. Null for every other program.
    /// </summary>
    string? OnlyInside => null;

    /// <summary>Where Vortex keeps its own data, the likelier place first. They may not exist. Empty when nobody may look.</summary>
    IReadOnlyList<string> VortexFolders => [];
}
