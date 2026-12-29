using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>Saved game folder that cannot be read although our records say that mods are installed there.</summary>
    private string? _unreachableGame;

    private static string UnreachableMessage(string folder) =>
        Trf($"读不到游戏文件夹：{folder}，但里面还装着 Mod。如果它在移动硬盘上，请接好硬盘后点“刷新”；如果游戏已经换了地方，请在设置里选择现在的文件夹。");

    /// <summary>When the records cannot be read the answer is yes: switching by mistake would lose track of installed files.</summary>
    private bool HasInstalledFiles(string root)
    {
        try
        {
            return engines.HasInstalledFiles(root);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return true;
        }
    }

    /// <summary>
    /// The old folder still has mods but cannot be read. Either the whole game moved, then the records follow it, or
    /// we wait: another installation that happens to be found must not silently take its place.
    /// </summary>
    private void FollowOrWait(Op op, string old, GameInstall? found)
    {
        if (found is not null && !SamePath(old, found.RootPath) && Follow(op, old, found))
        {
            SaveSettings(op, store.Settings with { GameRoot = found.RootPath });
            UseGame(found, op.Notices);
            return;
        }
        UseGame(null, op.Notices);
        _unreachableGame = old;
    }

    private void LookAgain(Op op, string root)
    {
        GameInstall? fresh;
        try
        {
            fresh = locator.FromFolder(root);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Says nothing about whether the folder is there, so nothing is decided from it.
            op.Notices.Add(Trf($"读取游戏文件夹时出了问题，显示的内容可能不是最新的，游戏目录没有被改动：{ex.Message}"));
            return;
        }
        if (fresh is not null) UseGame(fresh, op.Notices);
        else if (HasInstalledFiles(root)) FollowOrWait(op, root, Guard(op.Notices, Tr("查找游戏"), locator.Detect));
        else op.Notices.Add(Trf($"现在读不到游戏文件夹：{root}。如果游戏被移动或卸载了，请先把它放回原处，或者在设置里重新选择文件夹。"));
    }

    /// <param name="picked">
    /// The user chose the folder. Then nothing goes on without the answer (another window may be at work): the settings would
    /// name the new folder, and nobody would look for the records of the old one again.
    /// </param>
    private bool Follow(Op op, string old, GameInstall next, bool picked = false)
    {
        try
        {
            if (!engines.TryFollowMovedGame(old, next, store.LibraryRoot)) return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !(picked && ex is DeploymentException))
        {
            op.Notices.Add(Trf($"没能确认游戏是不是从 {old} 移到了 {next.RootPath}：{ex.Message}"));
            return false;
        }
        op.Notices.Add(Trf($"游戏从 {old} 移到了 {next.RootPath}，已安装 Mod 的记录也跟着换到了新位置。"));
        return true;
    }

    /// <summary>The user picked another folder. Refused only while the mods in the old one could still be taken out first.</summary>
    private async Task LeaveGameFolder(Op op, string old, GameInstall next)
    {
        if (locator.FromFolder(old) is not null)
        {
            var installed = _game is null
                ? HasInstalledFiles(old)
                : (await RequireEngine(op, CancellationToken.None).ConfigureAwait(false)).ManagedTargets.Count > 0;
            if (installed)
                throw new ManagerException(Trf($"原来的游戏文件夹里还装着 Mod，设置没有改动。请先点{(_game is null ? Tr("“刷新”，然后点") : string.Empty)}“移除所有 Mod”，再更换游戏文件夹。"));
            return;
        }
        if (!HasInstalledFiles(old) || Follow(op, old, next, picked: true)) return;
        op.Notices.Add(Trf($"原来的游戏文件夹 {old} 里还装着 Mod，现在读不到它，所以没有取出来。以后想清理的话，请先接好硬盘，在设置里选回那个文件夹，再点“移除所有 Mod”。"));
    }
}
