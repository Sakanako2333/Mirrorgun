using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// Mods that wait for UE4SS or for something else, and what the player can do about it.
public sealed partial class MainViewModel
{

    /// <summary>Without the mods that were left out on purpose: nothing has to be done for them.</summary>
    private static IReadOnlyList<ModRow> BlockedMods(ManagerState state) =>
        state.Game is null ? [] : state.Mods.Where(m => m is { Enabled: true, Blocked.Reason: not BlockReason.NothingToInstall }).ToList();

    /// <summary>Mods that applying would really change. A blocked mod stays out, unless files of it are still in the game.</summary>
    private static int CountChanging(ManagerState state) => state.Mods.Count(m => !m.Applied && (m.Blocked is null || HasSteps(state, m.Mod.Id)));

    private static bool HasSteps(ManagerState state, Guid mod) => state.Preview.Steps.Any(s => s.ModId == mod);

    private static string BlockKey(IEnumerable<ModRow> blocked) =>
        string.Join('|', blocked.Select(m => $"{m.Mod.Id}:{m.Blocked!.Reason}").Order(StringComparer.Ordinal));

    /// <summary>
    /// One notice for everything that waits for a good UE4SS, one for the rest: the player should not read the same thing per mod.
    /// Mods without any UE4SS are in <see cref="ToolNotices"/>.
    /// </summary>
    private IEnumerable<(string Key, string Text, NoticeAction Action)> BlockNotices(ManagerState state)
    {
        var blocked = BlockedMods(state);
        var broken = blocked.Where(m => m.Blocked!.Reason == BlockReason.Ue4ssBroken).ToList();
        if (broken.Count > 0)
        {
            var action = BlockInfo.ActionFor(BlockReason.Ue4ssBroken, state.Ue4ss);
            yield return ($"block|broken|{action}|{BlockKey(broken)}", Trf($"{Subject(broken)}没有装进游戏，因为游戏里的 UE4SS 有问题。"),
                action == BlockAction.TakeOver ? NoticeAction.TakeOver : NoticeAction.Blocked);
        }
        var rest = blocked.Except(broken).Where(m => m.Blocked!.Reason != BlockReason.Ue4ssMissing).ToList();
        if (rest.Count > 0)
            yield return ($"block|rest|{BlockKey(rest)}", Trf($"{Subject(rest)}没有装进游戏。{(rest.Count == 1 ? Tr("选中它") : Tr("选中它们"))}，右边会写明原因和怎么处理。"), NoticeAction.Blocked);
    }

    private static string Subject(List<ModRow> mods) => mods.Count == 1 ? $"“{mods[0].Mod.Name}”" : Trf($"有 {Texts.Count(mods.Count)} 个 Mod ");

    /// <summary>Asked at every start and about all of them: the player may have come back only to play. The other mods work without these.</summary>
    private async Task<bool> ConfirmBlockedAsync(ManagerState state)
    {
        var blocked = BlockedMods(state);
        if (blocked.Count == 0) return true;
        var lost = blocked.Any(m => m.Blocked!.FileGone);
        var lines = blocked.OrderByDescending(m => m.Blocked!.FileGone).Select(m => Trf($"· {m.Mod.Name}：{(m.Blocked!.FileGone ? m.Blocked.Message : BlockInfo.Short(m.Blocked.Reason))}"));
        var message = Trf($"下面的 Mod 启用了，但没有装进游戏，这次玩不会生效：\n{string.Join('\n', lines)}\n\n其他 Mod 不受影响。想先处理，就点“取消”，在列表里选中它们看怎么做。");
        return await _shell.ConfirmAsync(Tr("有 Mod 没有装进游戏"), message, lost ? Tr("继续启动") : Tr("照常启动"), destructive: lost);
    }

    [RelayCommand]
    private void ShowBlocked()
    {
        ShowAll();
        if (_allRows.FirstOrDefault(r => r.IsBlocked) is not { } first) return;
        Filter = ModFilter.NotApplied;
        SelectMods([first.Id]);
    }

    [RelayCommand]
    private Task OpenUe4ssPageAsync() => OpenToolPageAsync(HelperTool.Ue4ss);

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task DownloadUe4ssAsync() => DownloadLatestAsync(HelperTool.Ue4ss, ct => _manager.FindUe4ssAsync(ct), _manager.DownloadUe4ssAsync);

    private bool CanResolveBlock() => _selectedRows.Count == 1 && Detail?.Block is { } block && (block.Action == BlockAction.DownloadPage || (CanEdit && block.HasAction));

    /// <summary>The button beside the reason in the detail panel.</summary>
    [RelayCommand(CanExecute = nameof(CanResolveBlock))]
    private Task ResolveBlockAsync() => Detail?.Block?.Action switch
    {
        BlockAction.Download => DownloadUe4ssAsync(),
        BlockAction.DownloadPage => OpenUe4ssPageAsync(),
        BlockAction.TakeOver => TakeOverUe4ssAsync(),
        BlockAction.Reimport => ImportAsync(),
        _ => Task.CompletedTask,
    };

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task TakeOverUe4ssAsync() => ExclusiveAsync(async () =>
    {
        if (State?.Ue4ss is not { CanTakeOver: true, Loader: { } loader }) return;
        var version = string.IsNullOrWhiteSpace(loader.Version) ? "UE4SS" : $"UE4SS {loader.Version}";
        var message = Trf($"由管理器接管 UE4SS？\n游戏里现在的 UE4SS 会整套移到单独的文件夹，包括它的 Mods 文件夹和你自己放在里面的脚本 Mod。不会删除，以后可以在设置里放回去。\n" +
            $"之后点“应用”，会装上 Mod 库里的 {version}。自己放的脚本 Mod 要继续用，请把它们的压缩包重新导入。");
        if (!await _shell.ConfirmAsync(Tr("接管 UE4SS"), message, Tr("接管"), destructive: false)) return;
        if (await RunBusyAsync(Tr("正在移走游戏里的 UE4SS…"), Tr("没有接管成功"), cancellable: true, (progress, ct) => _manager.TakeOverUe4ssAsync(progress, ct)))
            ResultText = Tr("已经把原来的 UE4SS 移到一边。点“应用”后装上新的。");
    });

    private bool CanClearPlayerFiles() => CanEdit && Detail?.Script is { HasStored: true };

    [RelayCommand(CanExecute = nameof(CanClearPlayerFiles))]
    private Task ClearPlayerFilesAsync() => ExclusiveAsync(async () =>
    {
        if (Detail is not { Script: { HasStored: true } script } detail) return;
        var message = Trf($"清除“{detail.Name}”保管着的文件？\n这是你改过的设置和 Mod 生成的文件，清除后不能恢复。以后再装进游戏时，用的是 Mod 原来的设置。");
        if (!await _shell.ConfirmAsync(Tr("清除保管的文件"), message, Tr("清除"), destructive: true)) return;
        if (await GuardAsync(Tr("没有清除成功"), async () =>
        {
            foreach (var folder in script.StoredFolders) await _manager.DeletePlayerFilesAsync(folder, CancellationToken.None);
        })) ResultText = Tr("已清除保管的文件。");
    });

    /// <summary>What to say after an import when the new mods are not going to work yet.</summary>
    private string DescribeImport(IReadOnlyList<ModPackage> mods)
    {
        if (State is not { } state) return string.Empty;
        var ids = mods.Select(m => m.Id).ToHashSet();
        var blocked = BlockedMods(state).Where(m => ids.Contains(m.Mod.Id)).ToList();
        var text = blocked.Count switch
        {
            0 => string.Empty,
            1 when mods.Count == 1 => Trf($"它还没有装进游戏：{BlockInfo.Short(blocked[0].Blocked!.Reason)}。"),
            _ => Trf($"其中 {Texts.Count(blocked.Count)} 个还没有装进游戏，选中它们可以看到原因。"),
        };
        var silent = state.Ronbank.IsMissing ? SilentMods(state).Count(m => m.Blocked is null && ids.Contains(m.Mod.Id)) : 0;
        if (silent > 0) text = Append(text, mods.Count == 1 ? Tr("它的声音还不会播放：还差 ronbank。") : Trf($"其中 {Texts.Count(silent)} 个的声音还不会播放：还差 ronbank。"));
        var plain = state.ReShade.IsMissing ? PlainMods(state).Count(m => m.Blocked is null && ids.Contains(m.Mod.Id)) : 0;
        if (plain > 0) text = Append(text, mods.Count == 1 ? Tr("它的画面效果还不会出现：还差 ReShade。") : Trf($"其中 {Texts.Count(plain)} 个的画面效果还不会出现：还差 ReShade。"));
        return text;
    }
}
