namespace RonMods.Contracts;

/// <summary>
/// Mods that work through a dll beside the game's exe (version.dll, winmm.dll with an .asi, ...). Windows or the game loads it at
/// every start, so it is code. It goes where its archive says, or where the player says when that is missing, see <see cref="FileKind.GameDll"/>.
/// </summary>
public static class GameDllPaths
{
    private const string Root = GameFolders.Binaries + "/";

    /// <summary>Each of these names belongs to one tool that all mods share: UE4SS, ReShade, ronbank.</summary>
    public static IReadOnlyDictionary<string, string> Reserved { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["dwmapi.dll"] = "UE4SS", [ReShadePaths.DllName] = "ReShade", [RonbankPaths.DllName] = "ronbank",
    };

    // Steam, Epic Online Services, DLSS with Streamline, XeSS.
    private static readonly string[] OfTheGame = ["steam_api", "eossdk", "nvngx", "sl.", "libxess"];

    private static readonly string[] OtherFolders = ["ue4ss", "mods", "reshade-shaders", ReShadePaths.PresetsName];
    private static readonly string[] SettingsExtensions = [".ini", ".cfg", ".json", ".txt", ".toml"];
    private static readonly string[] NotSettings = ["readme", "license", "licence", "changelog"];
    private static readonly string[] Notes = ["readme", "license", "changelog", "credits", "notice", "说明"]; // zh only

    /// <summary>A library that the game itself brings. Never replaced.</summary>
    public static bool IsOfTheGame(string name) =>
        name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && OfTheGame.Any(s => name.StartsWith(s, StringComparison.OrdinalIgnoreCase));

    /// <summary>What Unreal's editor builds is for authors of maps; the game never loads it.</summary>
    public static bool IsOfTheEditor(string name) => name.StartsWith("UnrealEditor", StringComparison.OrdinalIgnoreCase) || name.StartsWith("UE4Editor", StringComparison.OrdinalIgnoreCase);

    /// <summary>The part that the game loads.</summary>
    public static bool IsDll(InstallTarget target) => Path.GetExtension(target.RelativePath).ToLowerInvariant() is ".dll" or ".asi";

    /// <summary>
    /// Something for the player to start, beside the dll. The game starts none of it, so it stays in the library. Only these: anything else
    /// that lies there may be read by the dll.
    /// </summary>
    public static bool IsProgram(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".exe" or ".bat" or ".cmd" or ".ps1" or ".vbs" or ".msi" or ".reg" or ".lnk" or ".jar" or ".py";

    /// <summary>
    /// A text about the mod, which nothing loads. Two mods with one of the same name are no conflict, and one that the player put there stays.
    /// </summary>
    public static bool IsNote(InstallTarget target)
    {
        var name = Path.GetFileName(target.RelativePath);
        return Path.GetExtension(name).ToLowerInvariant() is "" or ".txt" or ".md" or ".pdf" or ".html" && Notes.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Everything that runs. Only the library's copy ever goes into the game; one that was changed there is set aside.</summary>
    public static bool IsCode(InstallTarget target) => IsDll(target) || target.RelativePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>May a file of <see cref="FileKind.GameDll"/> go there? Must hold for everything that is written.</summary>
    public static bool Fits(InstallTarget target)
    {
        if (Inside(target) is not { } path) return false;
        var name = path[(path.LastIndexOf('/') + 1)..];
        var slash = path.IndexOf('/');
        if (IsOfTheGame(name) || IsOfTheEditor(name) || IsProgram(name)) return false;
        if (slash >= 0) return !OtherFolders.Contains(path[..slash], StringComparer.OrdinalIgnoreCase);
        return !Reserved.ContainsKey(name) && !name.StartsWith("UE4SS", StringComparison.OrdinalIgnoreCase)
            && !name.Equals(RonbankPaths.SettingsName, StringComparison.OrdinalIgnoreCase) && !name.Equals(ReShadePaths.SettingsName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Settings: the player's version survives an update of the mod.</summary>
    public static bool IsPlayerEditable(InstallTarget target)
    {
        if (!Fits(target)) return false;
        var name = Path.GetFileName(target.RelativePath);
        return SettingsExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) && !NotSettings.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Below the folder of the exe; null for other places.</summary>
    public static string? Inside(InstallTarget target) =>
        target.Root == TargetRoot.Game && target.RelativePath.StartsWith(Root, StringComparison.OrdinalIgnoreCase) ? target.RelativePath[Root.Length..] : null;

    private const string StoreStart = "Win64 (";

    /// <summary>
    /// <see cref="StoredPlayerFiles.Folder"/> for the changed files of one mod. Unlike scripts, two of these mods may call their settings
    /// the same without having anything to do with each other.
    /// </summary>
    /// <param name="modFolder"><see cref="ModPackage.FolderName"/>.</param>
    public static string StoreFolder(string modFolder) => StoreStart + modFolder + ")";

    public static bool IsStoreFolder(string folder) => folder.StartsWith(StoreStart, StringComparison.OrdinalIgnoreCase) && folder.EndsWith(')');
}
