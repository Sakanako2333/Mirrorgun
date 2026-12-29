using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>Which UE4SS the script mods run with, decided from what is in the game and in the library. No disk access.</summary>
/// <param name="Layout">Where script folders go. Null when there is no UE4SS that works; <paramref name="Block"/> is set then.</param>
/// <param name="FromLibrary">Ours is used, so its files have to be in the game too. False: the one in the game is used as it is.</param>
/// <param name="Block">Why no mod that needs UE4SS can be installed.</param>
internal sealed record Ue4ssChoice(Ue4ssLayout? Layout, bool FromLibrary, bool HasBpModLoader, ModBlock? Block)
{
    internal static string NotInstalled => Tr("所以整个 mod 都没有装进游戏。");
    private static string OldProxyInNewLayout => Tr("dwmapi.dll 是旧版 3.0.1 的，和其他文件对不上，UE4SS 不会启动");

    /// <summary>The file to download; players look for exactly this name.</summary>
    public static string DownloadName => Ue4ssPaths.DownloadName;

    /// <param name="loaderFilesThere">The files of <paramref name="loader"/> are really in the library folder.</param>
    public static Ue4ssChoice Of(Ue4ssState game, ModPackage? loader, bool loaderFilesThere)
    {
        if (game.Owner is Ue4ssOwner.ByHand or Ue4ssOwner.Vortex)
            return game.Usable ? new(game.Layout, false, game.BpModLoader != BpModLoaderState.Missing, null) : None(BlockReason.Ue4ssBroken, Broken(game));

        // Beside ours there is a second copy. Anything else that is wrong with ours is put right by installing it again.
        if (game is { Owner: Ue4ssOwner.Managed, Problem: Ue4ssProblem.BothLayouts, Files.Count: > 0 }) return None(BlockReason.Ue4ssBroken, Broken(game));

        if (loader is null)
            return None(BlockReason.Ue4ssMissing, Trf($"这个 mod 需要 UE4SS，现在还没有，{NotInstalled}点“下载 UE4SS”就会自动装好；也可以自己下载 {DownloadName}，不用解压，直接拖进来。"));
        if (!loaderFilesThere) return new(null, false, false, Incomplete);
        if (ProblemOf(loader.InstallFiles.Select(f => (f.Target!, f.Size))) is { } problem)
            return None(BlockReason.Ue4ssMissing, Trf($"这个 mod 需要 UE4SS，但 mod 库里那份不能用：{problem}，{NotInstalled}点“下载 UE4SS”换掉它；也可以自己下载 {DownloadName}，不用解压，直接拖进来。"));
        var layout = LayoutOf(loader.InstallFiles.Select(f => f.Target!))!.Value;
        var bpModLoader = InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(layout)}/{Ue4ssPaths.BpModLoader}/Scripts/main.lua");
        return new(layout, true, loader.InstallFiles.Any(f => f.Target!.Equals(bpModLoader)), null);
    }

    public static ModBlock Incomplete => new(BlockReason.Ue4ssMissing,
        Trf($"这个 mod 需要 UE4SS，但 mod 库里那份 UE4SS 少了文件，可能被杀毒软件隔离了，{NotInstalled}点“下载 UE4SS”重新下载；也可以自己下载 {DownloadName}，不用解压，直接拖进来。"));

    /// <summary>What keeps a copy of UE4SS from working wherever it is installed; null when nothing does.</summary>
    public static string? ProblemOf(IEnumerable<(InstallTarget Target, long Size)> files)
    {
        var sizes = files.DistinctBy(f => f.Target).ToDictionary(f => f.Target, f => f.Size);
        if (LayoutOf(sizes.Keys) is not { } layout) return Tr("缺少 UE4SS.dll");
        if (!sizes.TryGetValue(InstallTarget.Create(TargetRoot.Game, Ue4ssPaths.Proxy), out var proxy)) return Tr("缺少 dwmapi.dll");
        if (!sizes.ContainsKey(InstallTarget.Create(TargetRoot.Game, Ue4ssPaths.Root(layout) + "/UE4SS-settings.ini"))) return Tr("缺少 UE4SS-settings.ini");
        return layout == Ue4ssLayout.New && Ue4ssPaths.KnownReleases.Any(r => r.Layout == Ue4ssLayout.Old && r.ProxySize == proxy) ? OldProxyInNewLayout : null;
    }

    public static InstallTarget Dll(Ue4ssLayout layout) => InstallTarget.Create(TargetRoot.Game, Ue4ssPaths.Root(layout) + "/UE4SS.dll");

    private static Ue4ssLayout? LayoutOf(IEnumerable<InstallTarget> targets)
    {
        var all = targets.ToHashSet();
        return all.Contains(Dll(Ue4ssLayout.New)) ? Ue4ssLayout.New : all.Contains(Dll(Ue4ssLayout.Old)) ? Ue4ssLayout.Old : null;
    }

    private static Ue4ssChoice None(BlockReason reason, string message) => new(null, false, false, new ModBlock(reason, message));

    private static string Broken(Ue4ssState game)
    {
        var what = game.Problem switch
        {
            Ue4ssProblem.BothLayouts => Tr("游戏里新旧两个位置各有一份 UE4SS，没法确定哪一份会生效"),
            Ue4ssProblem.ProxyDoesNotFit => Tr("游戏里的 UE4SS 不会启动，它的 dwmapi.dll 是旧版 3.0.1 的，和其他文件对不上"),
            Ue4ssProblem.ProxyOfOtherTool => Tr("UE4SS 要用的 dwmapi.dll 已经被别的工具占用，管理器不会覆盖它"),
            _ => Tr("游戏里的 UE4SS 不完整，缺少文件或者有文件夹打不开"),
        };
        var next = game switch
        {
            { Owner: Ue4ssOwner.Vortex } => Tr("这些文件由 Vortex 安装，请先在 Vortex 里清除已部署的 mod（Purge），再点“刷新”。"),
            { Problem: Ue4ssProblem.ProxyOfOtherTool } => Tr("请先停用或卸载那个工具，再点“刷新”。"),
            _ when new Ue4ssStatus(game, null, 0).CanTakeOver => Tr("可以由管理器接管：把游戏里现在的 UE4SS 移到一边，换成 mod 库里的那份。"),
            _ => Tr("请检查 Win64 文件夹里的 UE4SS，补全或者整套删掉，再点“刷新”。"),
        };
        return Trf($"{what}，{NotInstalled}{next}");
    }
}
