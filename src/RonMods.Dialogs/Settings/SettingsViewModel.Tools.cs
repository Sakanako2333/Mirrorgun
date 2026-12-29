using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Settings;

// ronbank, which plays the sounds that mods add, and ReShade, which draws the effects of presets.
public sealed partial class SettingsViewModel
{
    public ToolSection Ronbank { get; }
    public ToolSection ReShade { get; }

    internal bool CanOpenPages => _host.CanOpenPages;

    partial void OnIsBusyChanged(bool value)
    {
        Ronbank.NotifyIdle();
        ReShade.NotifyIdle();
    }

    private ToolSection CreateRonbank() => new(this,
        new("ronbank", Tr("ronbank（让游戏加载 Mod 新增声音的工具）"), Tr("打开下载页"), RonbankPaths.DownloadName, RonbankPaths.DownloadPage,
            Tr("正在从 GitHub 下载 ronbank（约 150 KB）…"), RonbankPaths.KnownReleases[0].Version, IsLatest: true),
        (progress, ct) => DownloadLatestAsync(Ronbank!.Latest, stop => _manager.FindRonbankAsync(stop), _manager.DownloadRonbankAsync, progress, ct), _manager.RemoveRonbankAsync,
        () => _manager.State?.Ronbank is { Game: RonbankFound.None or RonbankFound.Managed, NeededBy: > 0 and var count }
            ? Trf($"有 {Format.Count(count)} 个启用的 Mod 需要它。下次应用后，这些 Mod 新增的声音不会播放，别的部分不受影响。\n") : string.Empty,
        ct => _manager.FindRonbankAsync(ct, online: true));

    private ToolSection CreateReShade() => new(this,
        new("ReShade", Tr("ReShade（改变游戏画面的工具）"), Tr("打开官网"), ReShadePaths.DownloadName, ReShadePaths.DownloadPage,
            Tr("正在从 reshade.me 下载 ReShade（约 4 MB）…"), ReShadePaths.KnownReleases[0].Version, AlwaysShowPage: true),
        async (progress, ct) => await _manager.DownloadReShadeAsync(progress, ct), _manager.RemoveReShadeAsync,
        () => _manager.State?.ReShade is { Game: ReShadeFound.None or ReShadeFound.Managed, NeededBy: > 0 and var count }
            ? Trf($"有 {Format.Count(count)} 个启用的 Mod 需要它。下次应用后，这些 Mod 的画面效果不会出现，别的部分不受影响。\n") : string.Empty);

    private void LoadTools(ManagerState? state)
    {
        var sounds = state?.Ronbank ?? RonbankStatus.None;
        Ronbank.Show(sounds.Loader, state is not null && sounds.Game is RonbankFound.None or RonbankFound.Managed, sounds.Game == RonbankFound.OtherTool, Describe(sounds));
        var picture = state?.ReShade ?? ReShadeStatus.None;
        ReShade.Show(picture.Core, state is not null && picture.Game is ReShadeFound.None or ReShadeFound.Managed, picture.Game == ReShadeFound.OtherTool, Describe(picture), picture.LacksStandard);
    }

    private static (string Text, string Note, bool Attention) Describe(RonbankStatus status)
    {
        var needed = status.NeededBy > 0;
        var mods = Trf($"{Format.Count(status.NeededBy)} 个启用的 Mod ");
        return (status.Game, status.Loader) switch
        {
            (RonbankFound.OtherTool, _) => (Tr("ronbank 用不了"),
                Append(Tr("游戏里的 dsound.dll 是别的工具的，ronbank 要用同一个位置，不能同时装。"), needed ? Trf($"{mods}新增的声音不会播放，别的部分不受影响。") : string.Empty), needed),
            (RonbankFound.ByHand, _) => (Tr("游戏里有手动装的 ronbank"),
                Trf($"{(needed ? Trf($"{mods}在用它。") : Tr("现在没有启用的 Mod 需要它。"))}本工具直接用它，不会改动它。"), false),
            (_, { } loader) => (Trf($"ronbank {Format.Ue4ssVersion(loader.Version)}，已就绪，由本工具管理"),
                needed ? Trf($"{mods}需要它，应用时会一起装进游戏。") : Tr("现在没有启用的 Mod 需要它，所以不会装进游戏。"), false),
            (RonbankFound.Managed, _) => (Tr("ronbank 已经移除"), Tr("下次点“应用”时从游戏里取出。需要它的 Mod 还在，只是新增的声音不会播放。"), needed),
            _ => (Tr("还没有 ronbank"),
                Append(needed ? Trf($"{mods}需要它，现在听不到它们新增的声音。") : Tr("只有新增声音的 Mod 需要它，没有这类 Mod 就不用管。"),
                    Trf($"要用的话，点“下载 ronbank”，或者自己下载 {RonbankPaths.DownloadName}，不用解压，直接拖进主窗口。")), needed),
        };
    }

    private static (string Text, string Note, bool Attention) Describe(ReShadeStatus status)
    {
        var needed = status.NeededBy > 0;
        var mods = Trf($"{Format.Count(status.NeededBy)} 个启用的 Mod ");
        return (status.Game, status.Core) switch
        {
            (_, { } core) when status.LacksStandard => (Trf($"ReShade {Format.Ue4ssVersion(core.Version)}，还差公共着色器"),
                Append(Tr("公共着色器没有装全，有些画面效果可能不会出现。"), Tr("点“下载 ReShade”补上，再应用一次。")), needed),
            (ReShadeFound.OtherTool, _) => (Tr("ReShade 用不了"),
                Append(Tr("游戏里的 dxgi.dll 是别的工具的，ReShade 要用同一个位置，不能同时装。"), needed ? Trf($"{mods}的画面效果不会出现，别的部分不受影响。") : string.Empty), needed),
            (ReShadeFound.ByHand, _) => (Tr("游戏里有手动装的 ReShade"),
                Append(Trf($"{(needed ? Trf($"{mods}在用它。") : Tr("现在没有启用的 Mod 需要它。"))}本工具直接用它，不会改动它。"), needed ? Tr("进游戏按 Home 键选预设。") : string.Empty), false),
            (_, { } core) => (Trf($"ReShade {Format.Ue4ssVersion(core.Version)}，已就绪，由本工具管理"),
                (needed ? Append(Trf($"{mods}需要它，应用时会一起装进游戏。"), Tr("进游戏按 Home 键，可以换预设和调整效果。")) : Tr("现在没有启用的 Mod 需要它，所以不会装进游戏。"))
                    + (ReShadePackages.In(core) is { Count: > 0 } packages ? Trf($"\n库里还有 {Format.Count(packages.Count)} 个补齐用的着色器包，预设需要时才装。") : string.Empty), false),
            (ReShadeFound.Managed, _) => (Tr("ReShade 已经移除"), Tr("下次点“应用”时从游戏里取出。需要它的 Mod 还在，只是画面效果不会出现。"), needed),
            _ => (Tr("还没有 ReShade"),
                Append(needed ? Trf($"{mods}需要它，现在看不到它们的画面效果。") : Tr("只有画面预设和着色器需要它，没有这类 Mod 就不用管。"),
                    Trf($"要用的话，点“下载 ReShade”，或者自己下载 {ReShadePaths.DownloadName}，不用运行，直接拖进主窗口。")), needed),
        };
    }
}
