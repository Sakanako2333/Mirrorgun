using RonMods.Contracts;

namespace RonMods.Paks.Tests;

internal static class Make
{
    public const string Paks = GameFolders.Paks + "/";
    public const string Mods = GameFolders.ManagedPaks + "/";

    public static Guid Id(int n) => new(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    public static MountedPak Pak(string gameRelativePath, Guid? modId = null, params string[] assets) =>
        new(modId, Path.GetFileNameWithoutExtension(gameRelativePath), gameRelativePath,
            new PakInfo("/library/" + gameRelativePath, PakReadStatus.Ok, 11, "../../../", assets, null));

    public static ModFile PakFile(string restOfTarget, bool selected = true) =>
        new("paks/" + restOfTarget, FileKind.Pak, InstallTarget.Create(TargetRoot.Game, Mods + restOfTarget), 1000, selected);

    /// <summary>A script file as the library has it: always with a target in the new layout.</summary>
    public static ModFile Script(string belowMods) =>
        new("scripts/" + belowMods, FileKind.Ue4ssMod, InstallTarget.Create(TargetRoot.Game, Ue4ssPaths.ModsRoot(Ue4ssLayout.New) + "/" + belowMods), 100, true);

    public static ModFile LogicPak(string belowLogicMods) =>
        new("LogicMods/" + belowLogicMods, FileKind.LogicModPak, InstallTarget.Create(TargetRoot.Game, GameFolders.LogicMods + "/" + belowLogicMods), 1000, true);

    public static ModFile Other(FileKind kind, TargetRoot root, string target) =>
        new("files/" + Path.GetFileName(target), kind, InstallTarget.Create(root, target), 500, true);

    public static ModPackage Mod(int n, string folderName, params ModFile[] files) =>
        new(Id(n), "Mod " + folderName, folderName, null, new ModSource(null, null, null, null, null), DateTimeOffset.UnixEpoch, files, null);
}
