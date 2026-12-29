using System.Text.RegularExpressions;

namespace RonMods.Contracts;

/// <summary>Where a copy of UE4SS keeps its files; its dwmapi.dll decides that. Mods must go to the same place.</summary>
public enum Ue4ssLayout
{
    /// <summary>Win64/ue4ss/UE4SS.dll and Win64/ue4ss/Mods: 4.0.0 and the test builds before it.</summary>
    New,
    /// <summary>Win64/UE4SS.dll and Win64/Mods: 3.0.1 and older.</summary>
    Old,
}

/// <summary>What the UE4SS part of one mod consists of. Derived from the file list, never trusted from disk.</summary>
/// <param name="Folders">Names of the script folders that are in the library, without shared.</param>
/// <param name="MadeForLayout">How the archive was packed; null when it does not show. Informative: the files fit both.</param>
/// <param name="BundledVersion">Set when the archive brought an official UE4SS we know. Informative.</param>
/// <param name="HasNativeDll">Has a C++ part, which often works with one UE4SS version only.</param>
/// <param name="NeedsBpModLoader">Has a LogicMods pak.</param>
/// <param name="PlayerFiles">Settings files, as "&lt;folder&gt;/&lt;path&gt;".</param>
/// <param name="NeedsReimport">Imported by a version that did not keep the UE4SS files, so they are not in the library.</param>
public sealed record Ue4ssInfo(
    IReadOnlyList<string> Folders,
    Ue4ssLayout? MadeForLayout,
    string? BundledVersion,
    bool HasNativeDll,
    bool NeedsBpModLoader,
    IReadOnlyList<string> PlayerFiles,
    bool NeedsReimport)
{
    internal static Ue4ssInfo? Of(IReadOnlyList<ModFile> files)
    {
        // Left out by the player: has a target. Left out by an old version: has none.
        var parts = files.Where(f => f.Kind is FileKind.Ue4ssMod or FileKind.LogicModPak && (f.Selected || f.Target is null)).ToArray();
        if (parts.Length == 0) return null;
        var scripts = parts.Where(f => f.Kind == FileKind.Ue4ssMod && f.Target is not null).ToArray();
        var folders = scripts.Select(f => Ue4ssPaths.ModFolder(f.Target!)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var dll = files.FirstOrDefault(f => f.Kind == FileKind.Ue4ssCore && Ue4ssPaths.FileName(f.LibraryPath).Equals("UE4SS.dll", StringComparison.OrdinalIgnoreCase));
        return new Ue4ssInfo(
            folders,
            parts.Where(f => f.Kind == FileKind.Ue4ssMod).Select(f => Ue4ssPaths.PackedFor(f.LibraryPath)).FirstOrDefault(l => l is not null),
            dll is null ? null : Ue4ssPaths.VersionOfDll(dll.Size),
            scripts.Any(f => Ue4ssPaths.PathInModFolder(f.Target!) is { } path && path.Equals("dlls/main.dll", StringComparison.OrdinalIgnoreCase)),
            parts.Any(f => f.Kind == FileKind.LogicModPak),
            scripts.Where(f => f.Editable && Ue4ssPaths.ModFolder(f.Target!) is not null)
                .Select(f => $"{Ue4ssPaths.ModFolder(f.Target!)}/{Ue4ssPaths.PathInModFolder(f.Target!)}").ToArray(),
            parts.Any(f => f.Target is null || !f.Selected));
    }
}

/// <param name="ZipSha256">Of the official zip, lower case; null when GitHub does not publish it.</param>
public sealed record Ue4ssRelease(string Version, Ue4ssLayout Layout, long DllSize, long ProxySize, string? ZipSha256);

/// <summary>
/// Everything that is known about UE4SS's folders, in one place. Pure text, no disk access; names ignore case.
/// In the library and in ronmods-mod.json script files always have targets of <see cref="Ue4ssLayout.New"/>; only the
/// load-order planner turns them into the layout in use.
/// </summary>
public static partial class Ue4ssPaths
{
    public const string Repository = "UE4SS-RE/RE-UE4SS";
    /// <summary>Always shows the newest official release.</summary>
    public const string DownloadPage = "https://github.com/" + Repository + "/releases/latest";

    /// <summary>For messages: the file to get by hand. Its real name has the number of the newest version, which nobody knows without asking GitHub.</summary>
    public static string DownloadName => Tr("UE4SS_v版本号.zip");

    /// <summary>The zip of the first of <see cref="KnownReleases"/>. Lying beside the program it is taken without going online.</summary>
    public const string KnownFileName = "UE4SS_v4.0.0.zip";
    public const string KnownFileUrl = "https://github.com/" + Repository + "/releases/download/v4.0.0/" + KnownFileName;

    /// <summary>
    /// Below the app's DataRoot: the player's versions of files in script folders, one folder per script folder name.
    /// The engine owns it; it is "player-files" inside the state folder the engine factory is given.
    /// </summary>
    public const string PlayerFilesFolder = "deploy/player-files";

    public const string Proxy = GameFolders.Binaries + "/dwmapi.dll";
    public const string BpModLoader = "BPModLoaderMod";
    public const string EnabledFile = "enabled.txt";

    public static IReadOnlyList<Ue4ssRelease> KnownReleases { get; } =
    [
        new("4.0.0", Ue4ssLayout.New, 20_713_984, 279_552, "251ad0d1381a241750e036f5918cbf2b5d7ec58ebc608cb2dd09d459d0c81e45"),
        new("3.0.1", Ue4ssLayout.Old, 16_263_680, 58_368, null),
    ];

    /// <summary>Compares the size only, so it is good enough to name a version, not to trust a file.</summary>
    public static string? VersionOfDll(long size) => KnownReleases.FirstOrDefault(r => r.DllSize == size)?.Version;

    /// <summary>"4.1.0" for "UE4SS_v4.1.0.zip", the way the official file is called. Null for every other name: guessing would hide that nobody knows the version.</summary>
    public static string? VersionOfFile(string fileName) => OfficialName().Match(fileName) is { Success: true } match ? match.Groups[1].Value : null;

    [GeneratedRegex(@"^UE4SS_v(\d+(?:\.\d+)+)\.zip\z", RegexOptions.CultureInvariant)]
    private static partial Regex OfficialName();

    /// <summary>Folders below Mods that come with UE4SS. No mod may bring or replace them.</summary>
    public static IReadOnlySet<string> BundledFolders { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "shared", BpModLoader, "BPML_GenericFunctions", "CheatManagerEnablerMod", "ConsoleCommandsMod", "ConsoleEnablerMod",
        "Keybinds", "LineTraceMod", "SplitScreenMod", "jsbLuaProfilerMod", "ActorDumperMod", "EventViewerMod", "KismetDebuggerMod",
    };

    // Order and state of the official 4.0.0 mods.txt; the two developer mods it leaves out stay off.
    private static readonly (string Name, bool On)[] ModsTxtLines =
    [
        ("CheatManagerEnablerMod", true), ("ActorDumperMod", false), ("ConsoleCommandsMod", true), ("ConsoleEnablerMod", true),
        ("SplitScreenMod", false), ("LineTraceMod", false), ("BPML_GenericFunctions", true), (BpModLoader, true),
        ("jsbLuaProfilerMod", false), ("Keybinds", true),
    ];

    // Files and folders below Mods/shared that come with UE4SS.
    private static readonly string[] BundledShared = ["Types.lua", "UEHelpers", "jsbProfiler"];
    // Beside the game's exe only names UE4SS is known to use may be written.
    private static readonly string[] OldLoaderFiles = ["UE4SS.dll", "UE4SS-settings.ini", "MemberVariableLayout.ini", "VTableLayout.ini"];
    private const string OldSignatures = "UE4SS_Signatures/";
    private static readonly string[] SettingsExtensions = [".ini", ".cfg", ".json", ".txt"];
    private static readonly string[] SettingsWords = ["config", "settings", "options", "keys", "override", "state"];
    private static readonly string[] NotSettings = ["readme", "license", "licence", "changelog", "minhook-license"];

    /// <summary>The folder that holds UE4SS.dll and Mods.</summary>
    public static string Root(Ue4ssLayout layout) => layout == Ue4ssLayout.New ? GameFolders.Binaries + "/ue4ss" : GameFolders.Binaries;

    public static string ModsRoot(Ue4ssLayout layout) => Root(layout) + "/Mods";

    /// <summary>Moves a target below Mods to the other layout. Any other target is returned unchanged.</summary>
    public static InstallTarget ToLayout(InstallTarget target, Ue4ssLayout layout) =>
        BelowMods(target) is { } below ? InstallTarget.Create(TargetRoot.Game, ModsRoot(layout) + "/" + below) : target;

    /// <summary>"Foo" for .../Mods/Foo/anything in either layout, bundled folders included. Null for shared, mods.txt and everything else.</summary>
    public static string? ModFolder(InstallTarget target)
    {
        if (BelowMods(target) is not { } below) return null;
        var slash = below.IndexOf('/');
        if (slash <= 0) return null;
        return Same(below[..slash], "shared") ? null : below[..slash];
    }

    /// <summary>"Scripts/main.lua" for .../Mods/Foo/Scripts/main.lua. Null when <see cref="ModFolder"/> is null.</summary>
    public static string? PathInModFolder(InstallTarget target) =>
        ModFolder(target) is { } folder ? BelowMods(target)![(folder.Length + 1)..] : null;

    /// <summary>In Mods/shared but not one of the libraries that come with UE4SS.</summary>
    public static bool IsShared(InstallTarget target) => SharedPath(target) is { } path && !IsBundledShared(path);

    /// <summary>
    /// May a file of this kind go there? Must hold for everything that is written or accepted from a pack. For
    /// <see cref="FileKind.Ue4ssMod"/> and <see cref="FileKind.Ue4ssCore"/> both layouts are fine. False for other kinds.
    /// </summary>
    public static bool Fits(FileKind kind, InstallTarget target)
    {
        if (target.Root != TargetRoot.Game) return false;
        var path = target.RelativePath;
        switch (kind)
        {
            case FileKind.LogicModPak:
                return Below(path, GameFolders.LogicMods) is not null && path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase);
            case FileKind.Ue4ssMod:
                return (IsShared(target) || (ModFolder(target) is { } folder && !BundledFolders.Contains(folder))) && !PosesAsBundled(target);
            case FileKind.Ue4ssCore:
                if (Same(path, Proxy)) return true;
                if (BelowMods(target) is { } below)
                    return Same(below, "mods.txt") || (ModFolder(target) is { } name && BundledFolders.Contains(name)) || (SharedPath(target) is { } shared && IsBundledShared(shared));
                if (Below(path, Root(Ue4ssLayout.New)) is { } inNew) return !Same(inNew, "Mods");
                return Below(path, Root(Ue4ssLayout.Old)) is { } inOld &&
                    (OldLoaderFiles.Contains(inOld, StringComparer.OrdinalIgnoreCase) || inOld.StartsWith(OldSignatures, StringComparison.OrdinalIgnoreCase));
            default:
                return false;
        }
    }

    /// <summary>
    /// Names that reach one of UE4SS's own folders although they are spelled differently: the short names Windows makes
    /// up (BPMODL~1, shared/UEHELP~1), and script folders with an ending, because UE4SS drops what follows the last dot.
    /// </summary>
    private static bool PosesAsBundled(InstallTarget target)
    {
        var name = ModFolder(target) ?? SharedPath(target)?.Split('/')[0];
        if (name is null) return false;
        var tilde = name.IndexOf('~');
        if (tilde is > 0 and <= 6 && name[(tilde + 1)..].Split('.')[0] is { Length: > 0 } digits && digits.All(char.IsAsciiDigit)) return true;
        return ModFolder(target) is not null && name.Contains('.') && BundledFolders.Contains(name[..name.LastIndexOf('.')]);
    }

    /// <summary>
    /// A settings file of a script mod, or UE4SS-settings.ini. Decides only what survives an update; every file the
    /// player changed is kept when a mod is switched off, whatever its name.
    /// </summary>
    public static bool IsPlayerEditable(InstallTarget target)
    {
        if (Same(target.RelativePath, Root(Ue4ssLayout.New) + "/UE4SS-settings.ini") || Same(target.RelativePath, Root(Ue4ssLayout.Old) + "/UE4SS-settings.ini"))
            return target.Root == TargetRoot.Game;
        if (ModFolder(target) is not { } folder || BundledFolders.Contains(folder)) return false;
        var name = FileName(target.RelativePath);
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var stem = Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
        if (Same(name, EnabledFile) || NotSettings.Any(stem.StartsWith)) return false;
        return SettingsExtensions.Contains(extension) || (extension == ".lua" && SettingsWords.Any(stem.Contains));
    }

    /// <summary>Files UE4SS writes itself, relative to the game folder; those ending with '/' are folders. They leave together with our copy of UE4SS.</summary>
    public static IReadOnlyList<string> RuntimeFiles(Ue4ssLayout layout) =>
        [Root(layout) + "/UE4SS.log", Root(layout) + "/imgui.ini", Root(layout) + "/cache/"];

    /// <summary>The mods.txt of our copy of UE4SS: the official one, reduced to the folders that are there.</summary>
    public static string StandardModsTxt(IEnumerable<string> folders)
    {
        var present = folders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return string.Concat(ModsTxtLines.Where(l => present.Contains(l.Name)).Select(l => $"{l.Name} : {(l.On ? 1 : 0)}\r\n"));
    }

    /// <summary>
    /// Reads mods.txt the way UE4SS does: lines with ';' and lines of up to four characters are skipped, spaces are
    /// removed. A line with 0 does not undo one with 1, so a name is on when any of its lines says 1.
    /// A folder with enabled.txt runs whatever this file says.
    /// </summary>
    public static IReadOnlySet<string> EnabledInModsTxt(string text)
    {
        var on = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.TrimStart('\uFEFF').Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Contains(';') || line.Length <= 4) continue;
            line = line.Replace(" ", string.Empty);
            var first = line.IndexOf(':');
            if (first > 0 && line[(line.LastIndexOf(':') + 1)..].StartsWith('1')) on.Add(line[..first]);
        }
        return on;
    }

    /// <summary>Which layout a path in an archive was packed for; null when it does not show.</summary>
    internal static Ue4ssLayout? PackedFor(string archivePath)
    {
        var path = "/" + archivePath;
        if (path.Contains("/ue4ss/Mods/", StringComparison.OrdinalIgnoreCase)) return Ue4ssLayout.New;
        return path.Contains("/Win64/Mods/", StringComparison.OrdinalIgnoreCase) ? Ue4ssLayout.Old : null;
    }

    internal static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static string? BelowMods(InstallTarget target) => target.Root != TargetRoot.Game ? null
        : Below(target.RelativePath, ModsRoot(Ue4ssLayout.New)) ?? Below(target.RelativePath, ModsRoot(Ue4ssLayout.Old));

    private static string? SharedPath(InstallTarget target) => BelowMods(target) is { } below ? Below(below, "shared") : null;

    private static bool IsBundledShared(string path) => BundledShared.Contains(path.Split('/')[0], StringComparer.OrdinalIgnoreCase);

    private static string? Below(string path, string folder) =>
        path.Length > folder.Length + 1 && path[folder.Length] == '/' && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? path[(folder.Length + 1)..] : null;

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}

// ---------- what is in the game folder ----------

public enum Ue4ssOwner
{
    /// <summary>No UE4SS in the game.</summary>
    None,
    /// <summary>The UE4SS.dll in the game is our copy.</summary>
    Managed,
    ByHand,
    Vortex,
}

public enum Ue4ssProblem
{
    None,
    /// <summary>UE4SS.dll in both layouts.</summary>
    BothLayouts,
    /// <summary>dwmapi.dll, UE4SS.dll or its settings file is missing while the others are there.</summary>
    Incomplete,
    /// <summary>The dwmapi.dll of 3.0.1 with files in the new layout: it never finds them.</summary>
    ProxyDoesNotFit,
    /// <summary>dwmapi.dll belongs to something else; there is no UE4SS file.</summary>
    ProxyOfOtherTool,
}

public enum BpModLoaderState { Missing, Off, On }

/// <summary>UE4SS as found on disk. Reported by the environment inspector, which only reads.</summary>
/// <param name="Layout">Null when there is none or it is not clear.</param>
/// <param name="Version">Null when unknown.</param>
public sealed record Ue4ssState(Ue4ssOwner Owner, Ue4ssLayout? Layout, string? Version, Ue4ssProblem Problem)
{
    public static readonly Ue4ssState None = new(Ue4ssOwner.None, null, null, Ue4ssProblem.None);

    /// <summary>On when mods.txt says 1 or the folder has an enabled.txt.</summary>
    public BpModLoaderState BpModLoader { get; init; }

    /// <summary>
    /// The files and folders (ending with '/') of a UE4SS that is not ours, relative to the game folder: what a take-over
    /// sets aside. Includes the Mods folder with everything in it that is not ours. With <see cref="Ue4ssOwner.Managed"/> only a
    /// second copy beside ours; normally empty then.
    /// </summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>Script mods can run with it.</summary>
    public bool Usable => Owner != Ue4ssOwner.None && Problem == Ue4ssProblem.None && Layout is not null;
}

// ---------- what the player's own files are ----------

public enum PlayerFileAction
{
    /// <summary>Changed by the player and left in the game as it is.</summary>
    Keep,
    /// <summary>Leaves the game with its mod and is kept.</summary>
    Store,
    /// <summary>Comes back into the game with its mod.</summary>
    PutBack,
    /// <summary>Changed code of an older version: the new version is installed, the changed file is kept apart.</summary>
    Outdated,
    /// <summary>Settings of a mod that was updated: those of the new version take their place, see <see cref="SettingsReset"/>. Deleted for good.</summary>
    Delete,
}

/// <param name="Folder">Script folder name, or "UE4SS" for UE4SS's own files.</param>
/// <param name="Path">Inside that folder.</param>
public sealed record PlayerFileStep(PlayerFileAction Action, string Folder, string Path);

/// <summary>Player files that are kept outside the game at the moment.</summary>
/// <param name="Location">Absolute folder, to show in the file manager.</param>
/// <param name="Files">Relative to it, outdated ones included.</param>
public sealed record StoredPlayerFiles(string Folder, string Location, IReadOnlyList<string> Files, long TotalSize);

/// <summary>Gets the official UE4SS, when the player asks for it.</summary>
public interface IUe4ssDownload
{
    /// <summary>Asks GitHub for the newest official release. Not when the known one lies beside the program: that is for players who cannot reach GitHub.</summary>
    /// <param name="online">Asks GitHub in any case: the player wants to know whether there is something newer.</param>
    /// <exception cref="ManagerException">Not reachable, no such file, or no checksum; Chinese, says what else can be done. Never falls back to another version.</exception>
    Task<ToolRelease> FindAsync(CancellationToken ct, bool online = false);

    /// <param name="release">From <see cref="FindAsync"/>.</param>
    /// <returns>The zip in <paramref name="folder"/>, checked to be exactly the file of the release.</returns>
    /// <exception cref="ManagerException">Not reachable or not the right file; Chinese, says what else can be done.</exception>
    Task<string> FetchAsync(ToolRelease release, string folder, IProgress<OperationProgress>? progress, CancellationToken ct);
}

// ---------- what the manager says about it ----------

public enum BlockReason
{
    /// <summary>No UE4SS in the game and none in the library.</summary>
    Ue4ssMissing,
    /// <summary>There is one, but it cannot work (<see cref="Ue4ssState.Problem"/>).</summary>
    Ue4ssBroken,
    /// <summary>The mod needs BPModLoaderMod and the UE4SS in use does not have it.</summary>
    BpModLoaderMissing,
    /// <summary>Where a script or dll of the mod goes is a folder of that name. A file there is backed up and replaced.</summary>
    FolderTaken,
    /// <summary>
    /// The mod as it is in the library cannot be installed: see <see cref="Ue4ssInfo.NeedsReimport"/>, a file is gone, or
    /// one cannot be placed (<see cref="LoadOrderPlan.Refused"/>, also for mods without scripts).
    /// </summary>
    ReimportNeeded,
    /// <summary>Its full path in this game folder is too long (<see cref="IDeploymentEngine.FindTooLong"/>). Importing again does not help.</summary>
    PathTooLong,
    /// <summary>A file of it cannot be read (<see cref="IDeploymentEngine.FindUnreadable"/>): no permission, or a virus scanner.</summary>
    Unreadable,
    /// <summary>It cannot work beside another mod with a higher priority: both have the same script folder, dll or settings file, with other content.</summary>
    Conflict,
    /// <summary><see cref="ModPackage.NeedsTrust"/>, but it is enabled: an older program or somebody's hand did that.</summary>
    NotTrusted,
    /// <summary><see cref="ModPackage.WaitsForPlace"/>, but it is enabled: an update brought the dll, or another profile had the mod on.</summary>
    PlaceNotChosen,
    /// <summary><see cref="ModPackage.IsMapProject"/>, enabled without the player's word: an update or another option brought its settings.</summary>
    NotConfirmed,
    /// <summary>Every file of it was left out on purpose (<see cref="DeploymentPreview.Skipped"/>), or it has none that can be installed. Nothing has to be done.</summary>
    NothingToInstall,
}

/// <summary>Why no file of an enabled mod is put into the game.</summary>
/// <param name="Message">Chinese: what is missing, that nothing of the mod was installed, what to do.</param>
public sealed record ModBlock(BlockReason Reason, string Message)
{
    /// <summary>A file it needs is gone from the library.</summary>
    public bool FileGone { get; init; }
}

/// <param name="Game">What is in the game folder now.</param>
/// <param name="Loader">Our copy in the library; null when there is none.</param>
/// <param name="NeededBy">Number of enabled mods that need UE4SS.</param>
public sealed record Ue4ssStatus(Ue4ssState Game, ModPackage? Loader, int NeededBy)
{
    public static readonly Ue4ssStatus None = new(Ue4ssState.None, null, 0);

    /// <summary>Files of <see cref="Loader"/> are gone from the library.</summary>
    public bool LacksFiles { get; init; }

    /// <summary>A take-over can help: the UE4SS in the game is broken and does not belong to Vortex or another tool.</summary>
    public bool CanTakeOver => Game.Owner is Ue4ssOwner.ByHand or Ue4ssOwner.Managed && Game.Files.Count > 0 && Game.Problem is Ue4ssProblem.BothLayouts or Ue4ssProblem.Incomplete or Ue4ssProblem.ProxyDoesNotFit;
}
