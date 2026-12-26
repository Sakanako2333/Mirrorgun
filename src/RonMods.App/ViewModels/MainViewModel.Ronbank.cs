using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// Sounds that stay silent without ronbank. Such a mod is installed all the same, so nothing here holds anything up.
public sealed partial class MainViewModel
{
    /// <summary>Between the keys of two notices that are shown as one.</summary>
    private const char KeySeparator = '\u001f';

    /// <summary>
    /// When UE4SS and ronbank are both missing they share one notice: only the first one is in sight, and both buttons
    /// should be. Dismissing it dismisses both.
    /// </summary>
    private IEnumerable<(string Key, string Text, NoticeAction Action)> ToolNotices(ManagerState state)
    {
        var sounds = SilentNotice(state);
        foreach (var notice in BlockNotices(state))
        {
            if (sounds is { } other && notice.Action == NoticeAction.Ue4ssDownload && !_dismissedNotices.Contains(notice.Key) && !_dismissedNotices.Contains(other.Key))
            {
                var blocked = BlockedMods(state).Count(m => m.Blocked!.Reason == BlockReason.Ue4ssMissing);
                yield return (notice.Key + KeySeparator + other.Key,
                    Append(Trf($"还差 UE4SS 和 ronbank 两个工具：{Texts.Count(blocked)} 个 mod 没有装进游戏，{Texts.Count(SilentMods(state).Count)} 个 mod 的声音不会播放。"),
                    Trf($"可以自动下载，也可以自己下载 {Ue4ssPaths.DownloadName} 和 {RonbankPaths.DownloadName} 拖进来。")), NoticeAction.BothDownloads);
                sounds = null;
            }
            else yield return notice;
        }
        if (sounds is { } alone) yield return alone;
    }

    private static List<ModRow> SilentMods(ManagerState state) => state.Mods.Where(m => m.Enabled && m.Mod.NeedsRonbank).ToList();

    private static (string Key, string Text, NoticeAction Action)? SilentNotice(ManagerState state)
    {
        if (state.Game is null || !state.Ronbank.IsMissing || SilentMods(state) is not { Count: > 0 } mods) return null;
        return ($"ronbank|missing|{string.Join('|', mods.Select(m => m.Mod.Id.ToString()).Order(StringComparer.Ordinal))}",
            Trf($"{Subject(mods)}的声音不会播放，还差 ronbank（让游戏加载 mod 新增声音的工具）。可以自动下载，也可以自己下载 {RonbankPaths.DownloadName} 拖进来。"), NoticeAction.RonbankDownload);
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task DownloadRonbankAsync() => DownloadToolAsync(HelperTool.Ronbank, _manager.DownloadRonbankAsync);

    /// <summary>The player's click is the consent. When it does not work, the page in the browser is offered instead.</summary>
    private Task DownloadToolAsync(HelperTool tool, Func<IProgress<OperationProgress>?, CancellationToken, Task<ModPackage>> download) => ExclusiveAsync(async () =>
    {
        ModPackage? loader = null;
        string? error = null;
        var done = await RunBusyAsync(Trf($"正在下载 {tool.Name}…"), Tr("没有下载成功"), cancellable: true, async (progress, ct) =>
        {
            try { loader = await download(progress, ct); }
            catch (ManagerException ex) { error = ex.Message; }
        });
        if (error is not null)
        {
            if (await _shell.ConfirmAsync(Tr("没有下载成功"), error, Tr("打开下载页"), destructive: false)) await OpenToolPageAsync(tool);
        }
        else if (done && loader is not null) ResultText = DescribeTool(loader);
    });

    private async Task OpenToolPageAsync(HelperTool tool)
    {
        if (await _shell.OpenPageAsync(new Uri(tool.Page)))
            ResultText = Trf($"下载页已经在浏览器里打开。下载 {tool.FileName}，不用解压，直接拖进这个窗口。");
        else
            await _shell.ShowErrorAsync(Tr("没有打开下载页"), Trf($"没能打开浏览器。可以复制这个地址，自己在浏览器里打开：\n{tool.Page}"));
    }

    /// <summary>UE4SS or ronbank arrived. It is no mod and has no row, so this line is all there is to see of it.</summary>
    private string DescribeTool(ModPackage loader)
    {
        if (State is not { } state) return string.Empty;
        var hasVersion = !string.IsNullOrWhiteSpace(loader.Version);
        if (loader.Id != IModStore.BankLoaderId)
        {
            var version = hasVersion ? $"UE4SS {loader.Version}" : Tr("UE4SS（版本不明）");
            var next = state.Ue4ss.CanTakeOver ? Tr("游戏里那份有问题的还在，要先由管理器接管。")
                : state.Preview.HasChanges && state.Ue4ss.NeededBy > 0 ? Tr("点“应用”后，需要它的 mod 就会装进游戏。") : string.Empty;
            return Trf($"{version} 已就绪。{next}");
        }
        var then = state.Ronbank.Game switch
        {
            RonbankFound.OtherTool => Tr("游戏里的 dsound.dll 是别的工具的，现在还装不进去。"),
            RonbankFound.ByHand => Tr("游戏里已经有手动装的 ronbank，会继续用那份。"),
            _ => state.Preview.HasChanges && state.Ronbank.NeededBy > 0 ? Tr("点“应用”后，需要它的声音就会播放。") : string.Empty,
        };
        return Trf($"{(hasVersion ? $"ronbank {loader.Version}" : "ronbank")} 已就绪。{then}");
    }
}
