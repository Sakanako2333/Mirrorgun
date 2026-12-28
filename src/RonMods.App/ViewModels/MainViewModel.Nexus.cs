using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.ViewModels;

// Nexus: looking for updates, pasted addresses, links. Downloads happen in the browser, by the player.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);

    /// <summary>Results may come from a cache; anything older than this was not answered by the check just made.</summary>
    private static readonly TimeSpan FreshResult = TimeSpan.FromMinutes(15);

    private readonly CancellationTokenSource _updatesCts = new();
    private Task<string?>? _updateCheck;
    private CancellationTokenSource? _checkCts;

    /// <summary>A check runs, asked for or not. The menu then offers to stop it instead of starting one.</summary>
    [ObservableProperty] private bool _isCheckingUpdates;

    /// <summary>The quiet check after the start, for tests to wait on.</summary>
    internal Task AutoCheck { get; private set; } = Task.CompletedTask;

    // ---- updates --------------------------------------------------------------------------------------------

    private IEnumerable<ModPackage> Linked(ManagerState state) =>
        (UsingVortex ? _allRows.Select(r => r.Row.Mod) : state.Mods.Select(m => m.Mod)).Where(m => m.Source.NexusModId is > 0);

    /// <summary>At most once a day while the last results are known; without them there is nothing to show, so it runs.</summary>
    private bool IsCheckDue() => State is { } state && Linked(state).Any(m =>
        !state.Updates.TryGetValue(m.Id, out var info) || _clock.GetUtcNow() - info.CheckedAt >= CheckInterval);

    /// <summary>One check at a time, beside everything else. Returns what went wrong, or null.</summary>
    private Task<string?> RunUpdateCheckAsync()
    {
        if (_updateCheck is { IsCompleted: false } running) return running;
        return _updateCheck = Core();

        async Task<string?> Core()
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_updatesCts.Token);
            _checkCts = cts;
            IsCheckingUpdates = true;
            try
            {
                if (UsingVortex && State is { } state)
                {
                    var asked = Linked(state).ToDictionary(m => m.Id);
                    var updates = await _manager.CheckExternalUpdatesAsync(asked.Values.ToArray(), cts.Token);
                    if (UsingVortex)
                        foreach (var info in updates)
                            if (_rowsById.TryGetValue(info.ModId, out var row) && asked.TryGetValue(info.ModId, out var original)
                                && original.Source == row.Row.Mod.Source) _externalUpdates[info.ModId] = info;
                }
                else await _manager.CheckUpdatesAsync(cts.Token);
                return null;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                return Describe(ex);
            }
            finally
            {
                _checkCts = null;
                IsCheckingUpdates = false;
                if (!_disposed) SyncFromManager();
            }
        }
    }

    private bool CanCheckUpdates() => State is not null;

    /// <summary>The answer goes to the status line. Not a dialog: the player may be doing something else by then.</summary>
    [RelayCommand(CanExecute = nameof(CanCheckUpdates))]
    private async Task CheckUpdatesAsync()
    {
        if (State is null) return;
        if (!Linked(State).Any())
        {
            ResultText = Tr("还没有关联了 Nexus 页面的 mod，没有可以检查的。");
            return;
        }
        var checking = Tr("正在检查更新…");
        var started = _clock.GetUtcNow();
        ResultText = checking;
        _checkStopped = false;
        var error = await RunUpdateCheckAsync();
        // Whatever was done meanwhile has its own message by now; it is not replaced by one about the network.
        if (_disposed || ResultText != checking) return;
        if (_checkStopped)
        {
            ResultText = Tr("已停止检查更新。");
            return;
        }
        ResultText = error is not null ? Trf($"没有检查成功：{error}") : DescribeCheck(started);
    }

    private bool _checkStopped;

    [RelayCommand]
    private void StopCheckingUpdates()
    {
        _checkStopped = true;
        _checkCts?.Cancel();
    }

    private string DescribeCheck(DateTimeOffset started)
    {
        var state = State!;
        var sure = _allRows.Count(r => r.HasUpdate);
        var maybe = _allRows.Count(r => r.MayHaveUpdate);
        var found = (sure, maybe) switch
        {
            (0, 0) => Tr("没有发现更新。"),
            (_, 0) => Trf($"{Texts.Count(sure)} 个 mod 有更新。"),
            (0, _) => Trf($"{Texts.Count(maybe)} 个 mod 可能有新版。"),
            _ => Trf($"{Texts.Count(sure)} 个 mod 有更新，{Texts.Count(maybe)} 个可能有新版。"),
        };
        var incomplete = Linked(state).Any(m => !(UsingVortex ? _externalUpdates : state.Updates).TryGetValue(m.Id, out var info) || info.CheckedAt < started - FreshResult);
        return incomplete ? Trf($"{found}有些 mod 这次没有查到，看到的是以前的结果。") : found;
    }

    // ---- pages ----------------------------------------------------------------------------------------------

    /// <summary>Addresses that do not belong to Nexus are never opened, wherever they come from.</summary>
    private async Task OpenPageAsync(Uri? page)
    {
        if (page is null || !NexusPages.MayOpen(page))
        {
            await _shell.ShowErrorAsync(Tr("没有打开下载页"), Tr("这个 mod 没有可以打开的 Nexus 页面。"));
            return;
        }
        if (await _shell.OpenPageAsync(page)) ResultText = Tr("下载页已经在浏览器里打开。下载好后，把压缩包拖进这个窗口。");
        else await _shell.ShowErrorAsync(Tr("没有打开下载页"), Trf($"没能打开浏览器。可以复制这个地址，自己在浏览器里打开：\n{page.AbsoluteUri}"));
    }

    private bool HasOneSelected() => _selectedRows.Count == 1;

    [RelayCommand(CanExecute = nameof(HasOneSelected))]
    private async Task OpenSelectedPageAsync()
    {
        if (_selectedRows.Count != 1) return;
        try
        {
            var mod = _selectedRows[0].Row.Mod;
            if (UsingVortex && mod.Source.NexusModId is > 0 and var id)
            {
                var file = _externalUpdates.GetValueOrDefault(mod.Id)?.Candidate?.FileId ?? mod.Source.NexusFileId;
                var url = FormattableString.Invariant($"https://www.nexusmods.com/readyornot/mods/{id}?tab=files");
                if (file is > 0) url += FormattableString.Invariant($"&file_id={file}");
                await OpenPageAsync(new Uri(url));
            }
            else await OpenPageAsync(_manager.GetNexusPage(mod.Id));
        }
        catch (Exception ex)
        {
            await _shell.ShowErrorAsync(Tr("没有打开下载页"), Describe(ex));
        }
    }

    // ---- addresses ------------------------------------------------------------------------------------------

    private static string? ValidateAddress(string text) =>
        text.Trim().Length == 0 ? Tr("请粘贴 mod 页面的地址。")
        : NexusPages.IsNexusAddress(text) ? null
        : Tr("这不是 Nexus 的地址。地址一般是 https://www.nexusmods.com/readyornot/mods/ 加上编号。");

    private async Task<string> ClipboardAddressAsync()
    {
        var text = await _shell.GetClipboardTextAsync();
        return NexusPages.IsNexusAddress(text) ? text.Trim() : string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task PasteAddressAsync() => ExclusiveAsync(async () =>
    {
        var address = await _shell.PromptAsync(Tr("粘贴 Nexus 地址"), Tr("mod 在 Nexus 上的页面地址"), await ClipboardAddressAsync(), Tr("查看"), ValidateAddress);
        if (address is not null) await LookupCoreAsync(address.Trim());
    });

    /// <summary>Ctrl+V on the window: does nothing unless the clipboard holds a Nexus address.</summary>
    public Task PasteFromClipboardAsync() => !CanEdit ? Task.CompletedTask : ExclusiveAsync(async () =>
    {
        if (await ClipboardAddressAsync() is { Length: > 0 } address) await LookupCoreAsync(address);
    });

    private async Task LookupCoreAsync(string address)
    {
        NexusLookup? lookup = null;
        if (!await RunBusyAsync(Tr("正在查询 Nexus…"), Tr("没有查到这个 mod"), cancellable: true, async (_, ct) => lookup = await _manager.LookupNexusAsync(address, ct))) return;
        if (lookup is null || State is not { } state) return;
        var linkable = state.Mods.Select(m => m.Mod).Where(m => m.Source.NexusModId is null).ToList();
        switch (await _shell.ShowNexusModAsync(lookup, linkable))
        {
            case { Action: NexusAction.OpenPage }:
                await OpenPageAsync(lookup.FilePage);
                break;
            case { Action: NexusAction.Link, ModId: { } mod }:
                await LinkCoreAsync(mod, address);
                break;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRenameSelected))]
    private Task LinkSelectedAsync() => ExclusiveAsync(async () =>
    {
        if (_selectedRows.Count != 1) return;
        var row = _selectedRows[0];
        var address = await _shell.PromptAsync(Tr("关联 Nexus 页面"), Trf($"“{row.Name}”在 Nexus 上的页面地址"), await ClipboardAddressAsync(), Tr("关联"), ValidateAddress);
        if (address is not null) await LinkCoreAsync(row.Id, address.Trim());
    });

    private async Task LinkCoreAsync(Guid mod, string address)
    {
        if (!await RunBusyAsync(Tr("正在查询 Nexus…"), Tr("没有关联成功"), cancellable: true, async (_, ct) =>
        {
            if (_external.ContainsKey(mod))
            {
                var lookup = await _manager.LookupNexusAsync(address, ct);
                if (!lookup.Mod.Available) throw new ManagerException(Trf($"“{lookup.Mod.Name}”的 Nexus 页面已经被隐藏或删除，没有关联。"));
                await EditVortexAsync(mod, "link", lookup.Link);
            }
            else await _manager.LinkNexusAsync(mod, address, ct);
        })) return;
        SelectMods([mod]);
        ResultText = Tr("已关联 Nexus 页面，以后会检查它的更新。");
        // Tells at once whether the installed file is current. Quiet, because linking itself has worked.
        _ = CheckAgainAsync();
    }

    /// <summary>A check that is running already started without the new link, so it has to finish first.</summary>
    private async Task CheckAgainAsync()
    {
        if (_updateCheck is { IsCompleted: false } running) await running;
        if (!_disposed) await RunUpdateCheckAsync();
    }

    [RelayCommand(CanExecute = nameof(CanRenameSelected))]
    private Task UnlinkSelectedAsync() => ExclusiveAsync(async () =>
    {
        if (_selectedRows.Count != 1) return;
        var row = _selectedRows[0];
        var message = Trf($"取消“{row.Name}”和 Nexus 页面的关联？\n以后不再检查它的更新。mod 和它的文件都不变。");
        if (!await _shell.ConfirmAsync(Tr("取消关联"), message, Tr("取消关联"), destructive: false)) return;
        await GuardAsync(Tr("没有取消成功"), () => _external.ContainsKey(row.Id) ? EditVortexAsync(row.Id, "link") : _manager.LinkNexusAsync(row.Id, null, CancellationToken.None));
    });
}
