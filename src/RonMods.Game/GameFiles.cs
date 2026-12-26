using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>Recognises files by name. Nothing here looks at the disk.</summary>
internal static class GameFiles
{
    /// <summary>Folders directly below Paks that the game's built-in mod.io client is said to use.</summary>
    private static readonly string[] ModIoFolders = ["mod.io", "modio"];

    /// <summary>
    /// True for the names of files that ship with the game. Only meaningful for files directly in Paks: the same
    /// name in a sub folder is somebody's mod.
    /// </summary>
    public static bool HasStockName(string fileName) => StockNames.IsStockPak(fileName);

    public static bool IsPak(string fileName) => HasExtension(fileName, ".pak");

    /// <summary>The two files that replace a plain pak when the engine's IoStore packaging is used.</summary>
    public static bool IsIoStoreContainer(string fileName) => HasExtension(fileName, ".utoc") || HasExtension(fileName, ".ucas");

    public static bool IsVoiceFile(string fileName) => HasExtension(fileName, ".ogg") || HasExtension(fileName, ".wav");

    /// <summary>Vortex leaves vortex.deployment.json or vortex.deployment.&lt;type&gt;.json in every folder it deploys to.</summary>
    public static bool IsVortexManifest(string fileName) =>
        fileName.StartsWith("vortex.deployment", StringComparison.OrdinalIgnoreCase) && HasExtension(fileName, ".json");

    public static bool IsModIoFolder(string? folderName) =>
        folderName is not null && ModIoFolders.Contains(folderName, StringComparer.OrdinalIgnoreCase);

    private static bool HasExtension(string fileName, string extension) =>
        fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
}
