namespace RonMods.Contracts;

/// <summary>
/// Settings of the game itself that a mod brings: difficulty levels, how suspects behave. The game reads them from ReadyOrNot/Config, and
/// only files whose archive names that place are installed. Where the game has one of the same name it is backed up and comes back; what
/// the player changes in the game is kept like the settings of a script.
/// </summary>
public static class GameConfigPaths
{
    /// <summary>Not <see cref="GameFolders.Config"/>: the player's own options lie there, and no mod touches them.</summary>
    public const string Root = "ReadyOrNot/Config";
    public const string Extension = ".ini";

    /// <summary>May a file of <see cref="FileKind.GameConfig"/> go there? Must hold for everything that is written.</summary>
    public static bool Fits(InstallTarget target) => Inside(target) is { } path && path.Length > Extension.Length && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Below the folder; null for other places.</summary>
    public static string? Inside(InstallTarget target) =>
        target.Root == TargetRoot.Game && target.RelativePath.StartsWith(Root + "/", StringComparison.OrdinalIgnoreCase) ? target.RelativePath[(Root.Length + 1)..] : null;

    private const string StoreStart = "Config (";

    /// <summary>
    /// <see cref="StoredPlayerFiles.Folder"/> for the changed files of one mod. Two mods often bring the same file, and what was changed in
    /// one is nothing for the other.
    /// </summary>
    /// <param name="modFolder"><see cref="ModPackage.FolderName"/>.</param>
    public static string StoreFolder(string modFolder) => StoreStart + modFolder + ")";

    public static bool IsStoreFolder(string folder) => folder.StartsWith(StoreStart, StringComparison.OrdinalIgnoreCase) && folder.EndsWith(')');
}
