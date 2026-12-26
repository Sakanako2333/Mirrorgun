using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// Mods that wait for UE4SS or for something else, and what the player can do about it.
public sealed partial class MainViewModel
{
    private string _launchWarningShown = string.Empty;

    /// <summary>Without the mods that were left out on purpose: nothing has to be done for them.</summary>
    private static IReadOnlyList<ModRow> BlockedMods(ManagerState state) =>
        state.Game is null ? [] : state.Mods.Where(m => m is { Enabled: true, Blocked.Reason: not BlockReason.NothingToInstall }).ToList();

    /// <summary>Mods that applying would really change. A blocked mod stays out, unless files of it are still in the game.</summary>
    private static int CountChanging(ManagerState state) => state.Mods.Count(m => !m.Applied && (m.Blocked is null || HasSteps(state, m.Mod.Id)));

    private static bool HasSteps(ManagerState state, Guid mod) => state.Preview.Steps.Any(s => s.ModId == mod);

    private static string BlockKey(IEnumerable<ModRow> blocked) =>
        string.Join('|', blocked.Select(m => $"{m.Mod.Id}:{m.Blocked!.Reason}").Order(StringComparer.Ordinal));

    /// <summary>One notice for everything that waits for UE4SS itself, one for the rest: the player should not read the same thing per mod.</summary>
    private IEnumerable<(string Key, string Text, NoticeAction Action)> BlockNotices(ManagerState state)
    {
        var blocked = BlockedMods(state);
        var missing = blocked.Where(m => m.Blocked!.Reason == BlockReason.Ue4ssMissing).ToList();
        if (missing.Count > 0)
        {
            yield return ($"block|missing|{BlockKey(missing)}",
                Trf($"{Subject(missing)}没有装进游戏，还差 UE4SS（运行脚本 mod 的工具）。可以自动下载，也可以自己下载 {BlockInfo.DownloadName} 拖进来。"), NoticeAction.Ue4ssDownload);
        }
        var broken = blocked.Where(m => m.Blocked!.Reason == BlockReason.Ue4ssBroken).ToList();
        if (broken.Count > 0)
        {
            var action = BlockInfo.ActionFor(BlockReason.Ue4ssBroken, state.Ue4ss);
            yield return ($"block|broken|{action}|{BlockKey(broken)}", Trf($"{Subject(broken)}没有装进游戏，因为游戏里的 UE4SS 有问题。"),
                action == BlockAction.TakeOver ? NoticeAction.TakeOver : NoticeAction.Blocked);
        }
        var rest = blocked.Except(missing).Except(broken).ToList();
        if (rest.Count > 0)
            yield return ($"block|rest|{BlockKey(rest)}", Trf($"{Subject(rest)}没有装进游戏。{(rest.Count == 1 ? Tr("选中它") : Tr("选中它们"))}，右边会写明原因和怎么处理。"), NoticeAction.Blocked);

        static string Subject(List<ModRow> mods) => mods.Count == 1 ? $"“{mods[0].Mod.Name}”" : Trf($"有 {Texts.Count(mods.Count)} 个 mod ");
    }

    /// <summary>Once per situation, and it never stands in the way: the other mods work without these.</summary>
    private async Task<bool> ConfirmBlockedAsync(ManagerState state)
    {
        var blocked = BlockedMods(state);
        var key = BlockKey(blocked);
        if (blocked.Count == 0 || key == _launchWarningShown) return true;
        _launchWarningShown = key;
        const int max = 5;
        var lines = blocked.Take(max).Select(m => Trf($"· {m.Mod.Name}：{BlockInfo.Short(m.Blocked!.Reason)}")).ToList();
        if (blocked.Count > max) lines.Add(Trf($"……共 {Texts.Count(blocked.Count)} 个"));
        var message = Trf($"下面的 mod 启用了，但没有装进游戏，这次玩不会生效：\n{string.Join('\n', lines)}\n\n其他 mod 不受影响。想先处理，就点“取消”，在列表里选中它们看怎么做。");
        return await _shell.ConfirmAsync(Tr("有 mod 没有装进游戏"), message, Tr("照常启动"), destructive: false);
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
    private async Task OpenUe4ssPageAsync()
    {
        if (await _shell.OpenPageAsync(new Uri(Ue4ssPaths.DownloadPage)))
            ResultText = Trf($"下载页已经在浏览器里打开。下载 {BlockInfo.DownloadName}，不用解压，直接拖进这个窗口。");
        else
            await _shell.ShowErrorAsync(Tr("没有打开下载页"), Trf($"没能打开浏览器。可以复制这个地址，自己在浏览器里打开：\n{Ue4ssPaths.DownloadPage}"));
    }

    /// <summary>The player's click is the consent. When it does not work, the page in the browser is offered instead.</summary>
    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task DownloadUe4ssAsync() => ExclusiveAsync(async () =>
    {
        ModPackage? loader = null;
        string? error = null;
        var done = await RunBusyAsync(Tr("正在下载 UE4SS…"), Tr("没有下载成功"), cancellable: true, async (progress, ct) =>
        {
            try { loader = await _manager.DownloadUe4ssAsync(progress, ct); }
            catch (ManagerException ex) { error = ex.Message; }
        });
        if (error is not null)
        {
            if (await _shell.ConfirmAsync(Tr("没有下载成功"), error, Tr("打开下载页"), destructive: false)) await OpenUe4ssPageAsync();
        }
        else if (done) ResultText = DescribeImport([], loader);
    });

    private bool CanResolveBlock() => _selectedRows.Count == 1 && Detail?.Block is { } block && (block.Action == BlockAction.DownloadPage || (CanEdit && block.HasAction));

    /// <summary>The button beside the reason in the detail panel.</summary>
    [RelayCommand(CanExecute = nameof(CanResolveBlock))]
    private Task ResolveBlockAsync() => Detail?.Block?.Action switch
    {
        BlockAction.Download => DownloadUe4ssAsync(),
        BlockAction.DownloadPage => OpenUe4ssPageAsync(),
        BlockAction.TakeOver => TakeOverUe4ssAsync(),
        BlockAction.SetAside => SetFoldersAsideAsync(_selectedRows[0]),
        BlockAction.Reimport => ImportAsync(),
        _ => Task.CompletedTask,
    };

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task TakeOverUe4ssAsync() => ExclusiveAsync(async () =>
    {
        if (State?.Ue4ss is not { CanTakeOver: true, Loader: { } loader }) return;
        var version = string.IsNullOrWhiteSpace(loader.Version) ? "UE4SS" : $"UE4SS {loader.Version}";
        var message = Trf($"由管理器接管 UE4SS？\n游戏里现在的 UE4SS 会整套移到单独的文件夹，包括它的 Mods 文件夹和你自己放在里面的脚本 mod。不会删除，以后可以在设置里放回去。\n" +
            $"之后点“应用”，会装上 mod 库里的 {version}。自己放的脚本 mod 要继续用，请把它们的压缩包重新导入。");
        if (!await _shell.ConfirmAsync(Tr("接管 UE4SS"), message, Tr("接管"), destructive: false)) return;
        if (await RunBusyAsync(Tr("正在移走游戏里的 UE4SS…"), Tr("没有接管成功"), cancellable: true, (progress, ct) => _manager.TakeOverUe4ssAsync(progress, ct)))
            ResultText = Tr("已经把原来的 UE4SS 移到一边。点“应用”后装上新的。");
    });

    private Task SetFoldersAsideAsync(ModRowViewModel row) => ExclusiveAsync(async () =>
    {
        var folders = string.Join(Tr("、"), row.Row.Mod.Ue4ss?.Folders ?? []);
        var message = Trf($"把游戏里的同名脚本文件夹移到一边？\n游戏里已经有 {folders}，不是本工具放进去的，内容也和“{row.Name}”的不同。它会移到单独的文件夹，不会删除，以后可以在设置里放回去。\n之后点“应用”，会装上“{row.Name}”。");
        if (!await _shell.ConfirmAsync(Tr("移走同名脚本"), message, Tr("移到一边"), destructive: false)) return;
        if (await RunBusyAsync(Tr("正在移走同名脚本…"), Tr("没有移走"), cancellable: true, (progress, ct) => _manager.SetScriptFoldersAsideAsync(row.Id, progress, ct)))
            ResultText = Trf($"已经移到一边。点“应用”后，“{row.Name}”会装进游戏。");
    });

    private bool CanClearPlayerFiles() => CanEdit && Detail?.Script is { HasStored: true };

    [RelayCommand(CanExecute = nameof(CanClearPlayerFiles))]
    private Task ClearPlayerFilesAsync() => ExclusiveAsync(async () =>
    {
        if (Detail is not { Script: { HasStored: true } script } detail) return;
        var message = Trf($"清除“{detail.Name}”保管着的文件？\n这是你改过的设置和 mod 生成的文件，清除后不能恢复。以后再装进游戏时，用的是 mod 原来的设置。");
        if (!await _shell.ConfirmAsync(Tr("清除保管的文件"), message, Tr("清除"), destructive: true)) return;
        if (await GuardAsync(Tr("没有清除成功"), async () =>
        {
            foreach (var folder in script.StoredFolders) await _manager.DeletePlayerFilesAsync(folder, CancellationToken.None);
        })) ResultText = Tr("已清除保管的文件。");
    });

    /// <summary>What to say after an import when the new mods are not going to work yet, or when UE4SS itself arrived.</summary>
    private string DescribeImport(IReadOnlyList<ModPackage> mods, ModPackage? loader)
    {
        if (State is not { } state) return string.Empty;
        if (loader is not null)
        {
            var version = string.IsNullOrWhiteSpace(loader.Version) ? Tr("UE4SS（版本不明）") : $"UE4SS {loader.Version}";
            var next = state.Ue4ss.CanTakeOver ? Tr("游戏里那份有问题的还在，要先由管理器接管。")
                : state.Preview.HasChanges && state.Ue4ss.NeededBy > 0 ? Tr("点“应用”后，需要它的 mod 就会装进游戏。") : string.Empty;
            return Trf($"{version} 已就绪。{next}");
        }
        var ids = mods.Select(m => m.Id).ToHashSet();
        var blocked = BlockedMods(state).Where(m => ids.Contains(m.Mod.Id)).ToList();
        return blocked.Count switch
        {
            0 => string.Empty,
            1 when mods.Count == 1 => Trf($"它还没有装进游戏：{BlockInfo.Short(blocked[0].Blocked!.Reason)}。"),
            _ => Trf($"其中 {Texts.Count(blocked.Count)} 个还没有装进游戏，选中它们可以看到原因。"),
        };
    }
}
