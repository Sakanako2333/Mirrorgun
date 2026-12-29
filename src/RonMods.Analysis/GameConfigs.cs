using RonMods.Contracts;

namespace RonMods.Analysis;

/// <summary>
/// Finds the .ini files for the game's own folder ReadyOrNot/Config, whatever folders lie around it. Without "ReadyOrNot" only a folder
/// Config/Difficulties counts: nothing else in a mod is called that.
/// </summary>
internal static class GameConfigs
{
    /// <summary>Runs after everything else has its kind: presets and the settings of scripts and tools are none of these.</summary>
    public static void Place(List<Item> items, bool hasGameProgram)
    {
        foreach (var item in items.Where(i => i is { Kind: FileKind.Config, Notes: Note.None }))
        {
            if (DepthOf(item) is not (> 0 and var depth)) continue;
            if (!SafePath.TryNormalize(GameConfigPaths.Root + "/" + string.Join('/', item.Segments, depth, item.Segments.Length - depth), out var path, out _)) continue;
            var target = InstallTarget.Create(TargetRoot.Game, path);
            if (!GameConfigPaths.Fits(target)) continue;
            // See GameDlls: the author may have packed the whole folder of the game.
            if (hasGameProgram) (item.AskedPlace, item.Refused) = (target, new(RefusalReason.WithTheGame, false));
            else (item.Kind, item.Target, item.GameRootDepth) = (FileKind.GameConfig, target, depth);
        }
    }

    /// <summary>Number of segments down to the folder Config, the folders before it included. 0 when the file lies below none.</summary>
    private static int DepthOf(Item item)
    {
        for (var i = 0; i + 2 < item.Lower.Length; i++)
            if (item.Lower[i] == "readyornot" && item.Lower[i + 1] == "config") return i + 2;
        return item.Lower.Length > 2 && item.Lower[^3] == "config" && item.Lower[^2] == "difficulties" ? item.Lower.Length - 2 : 0;
    }
}
