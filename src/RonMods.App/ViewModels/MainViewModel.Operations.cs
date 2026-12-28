using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.ViewModels;

// Everything that takes a while or asks the player something first: import, remove, apply, launch, restore.
public sealed partial class MainViewModel
{
    private CancellationTokenSource? _busyCts;
    private BusyProgress? _busyProgress;
    private TaskCompletionSource? _exclusiveDone;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyMessage = string.Empty;
    [ObservableProperty] private double _busyValue;
    [ObservableProperty] private double _busyMaximum = 1;
    [ObservableProperty] private bool _busyIndeterminate = true;
    [ObservableProperty] private bool _busyCancellable;
    [ObservableProperty] private bool _isCancelling;

    // ---- one long operation at a time -----------------------------------------------------------------------

    /// <summary>
    /// Guards a command from its first line to its last, dialogs included, so nothing else can start in between.
    /// The progress bar is a separate matter (<see cref="RunBusyAsync"/>): it is not shown while a dialog is open.
    /// </summary>
    private async Task ExclusiveAsync(Func<Task> body)
    {
        if (_exclusive) return;
        _exclusive = true;
        var done = _exclusiveDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        UpdateCommands();
        string? error = null;
        try
        {
            await WaitForLightOpsAsync();
            await body();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Commands end in an async void: without this, a defect in a dialog would close the whole program.
            error = Describe(ex);
        }
        finally
        {
            _exclusive = false;
            UpdateCommands();
            if (_viewUnsaved) _ = SaveViewAsync();
            done.TrySetResult();
        }
        if (error is not null) await _shell.ShowErrorAsync(Tr("没有完成"), error);
    }

    // ---- closing the window ---------------------------------------------------------------------------------

    /// <summary>Nothing is running and nothing the player typed is waiting to be saved.</summary>
    public bool CanCloseNow => !_exclusive && !IsBusy && _lightCount == 0 && DirtyNotes().Count == 0;

    /// <summary>Finishes or cancels what is running and saves typed notes. False when the player wants to stay.</summary>
    public async Task<bool> PrepareCloseAsync()
    {
        // Again until nothing is left, because the player can go on typing and clicking while this waits.
        while (true)
        {
            if (IsBusy)
            {
                var message = Tr("还有操作没有完成，现在关闭吗？\n会先取消这个操作并收拾好文件，然后关闭程序。");
                if (!await _shell.ConfirmAsync(Tr("关闭程序"), message, Tr("取消操作并关闭"), destructive: false)) return false;
                if (CanCancel()) Cancel();
            }
            // Also what shows no progress, like taking a tag off many mods: closing would leave it half done.
            while (_exclusive && _exclusiveDone is { } running) await running.Task;
            await WaitForLightOpsAsync();
            var unsaved = DirtyNotes();
            var failed = false;
            foreach (var detail in unsaved) failed |= !await SaveLeftNotesAsync(detail);
            if (failed)
            {
                var names = string.Join(Tr("、"), DirtyNotes().Select(d => $"“{d.Name}”"));
                return await _shell.ConfirmAsync(Tr("备注没有保存"), Trf($"{names}的备注没有保存成功。现在关闭，刚才写的内容会丢失。"), Tr("仍然关闭"), destructive: true);
            }
            if (!_exclusive && _lightCount == 0 && DirtyNotes().Count == 0) return true;
        }
    }

    /// <summary>Shows progress while <paramref name="work"/> runs. Returns true when it finished, false when it failed or was cancelled.</summary>
    private async Task<bool> RunBusyAsync(string message, string errorTitle, bool cancellable, Func<IProgress<OperationProgress>, CancellationToken, Task> work)
    {
        using var cts = new CancellationTokenSource();
        var progress = new BusyProgress(this);
        _busyCts = cts;
        _busyProgress = progress;
        ResultText = string.Empty;
        BusyMessage = message;
        BusyIndeterminate = true;
        BusyValue = 0;
        BusyMaximum = 1;
        BusyCancellable = cancellable;
        IsCancelling = false;
        IsBusy = true;
        ShowPendingBar = false;
        UpdateCommands();

        string? error = null;
        var finished = false;
        try
        {
            await work(progress, cts.Token);
            finished = true;
        }
        catch (OperationCanceledException)
        {
            ResultText = Tr("已取消。");
        }
        catch (Exception ex)
        {
            error = Describe(ex);
        }
        finally
        {
            _busyCts = null;
            _busyProgress = null;
            IsBusy = false;
            IsCancelling = false;
        }

        SyncFromManager();
        ShowPendingBar = HasPending;
        UpdateCommands();
        if (error is not null) await _shell.ShowErrorAsync(errorTitle, error);
        return finished;
    }

    private void ReportBusy(string message, long done, long total)
    {
        if (!IsBusy) return;
        if (!IsCancelling && message.Length > 0) BusyMessage = message;
        BusyIndeterminate = total <= 0;
        BusyMaximum = total > 0 ? total : 1;
        BusyValue = total > 0 ? Math.Clamp(done, 0, total) : 0;
    }

    private bool CanCancel() => IsBusy && BusyCancellable && !IsCancelling;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        IsCancelling = true;
        BusyMessage = Tr("正在取消…");
        CancelCommand.NotifyCanExecuteChanged();
        _busyCts?.Cancel();
    }

    /// <summary>
    /// Progress may arrive from any thread and far more often than the screen needs it: only the latest value is
    /// shown, and at most one update is waiting for the UI thread.
    /// </summary>
    private sealed class BusyProgress(MainViewModel owner) : IProgress<OperationProgress>
    {
        private OperationProgress? _latest;
        private int _scheduled;

        public void Report(OperationProgress value)
        {
            Volatile.Write(ref _latest, value);
            if (Interlocked.Exchange(ref _scheduled, 1) != 0) return;
            owner._post(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (ReferenceEquals(owner._busyProgress, this) && Volatile.Read(ref _latest) is { } latest)
                    owner.ReportBusy(latest.Message, latest.Done, latest.Total);
            });
        }
    }

    // ---- import ---------------------------------------------------------------------------------------------

    private bool CanImport() => CanEdit;

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task ImportAsync() => ExclusiveAsync(async () => await ImportCoreAsync(await _shell.PickImportFilesAsync()));

    /// <summary>
    /// Imports dropped or picked paths one mod after another. A mod that cannot be read is reported at the end and
    /// does not stop the ones after it; cancelling stops the whole queue.
    /// </summary>
    public Task ImportPathsAsync(IReadOnlyList<string> paths) => ExclusiveAsync(() => ImportCoreAsync(paths));

    /// <returns>True when all of it is in the library now.</returns>
    private async Task<bool> ImportCoreAsync(IReadOnlyList<string> paths)
    {
        if (!HasGame) return false;
        if (paths.Count == 0) return false;
        if (await TakeProgramPackageAsync(paths)) return false;
        IReadOnlyList<IReadOnlyList<string>> groups = [];
        var imported = new List<ModPackage>();
        var packs = new List<PackImportResult>();
        var tools = new List<ModPackage>();
        var failures = new List<string>();
        await RunBusyAsync(Tr("正在读取…"), Tr("没有导入成功"), cancellable: true, async (progress, ct) =>
        {
            groups = await ReadInBackgroundAsync(() => ImportGrouping.Group(paths, _isDirectory), ct);
            HashSet<string> single = [];
            if (groups.FirstOrDefault(ImportGrouping.MayBeSeveralMods) is { } loose)
            {
                var separate = await _shell.ChooseAsync(Tr("这些 pak 怎么导入"),
                    Trf($"你一起拖进来 {loose.Count} 个 pak：\n{Texts.FileName(loose[0])}\n{Texts.FileName(loose[1])}{(loose.Count > 2 ? "\n……" : "")}\n\n是各自独立的 mod，还是同一个 mod 的几个文件？独立的 mod 每个有自己的开关。"),
                    Tr("每个单独导入"), Tr("合成一个 mod"));
                if (separate is null) return;
                if (separate == true)
                {
                    single = [.. loose];
                    groups = [.. groups.SelectMany(g => ReferenceEquals(g, loose) ? g.Select(p => (IReadOnlyList<string>)[p]) : [g])];
                }
            }
            for (var i = 0; i < groups.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var name = ImportGrouping.DisplayName(groups[i]);
                var position = groups.Count > 1 ? Trf($"（{i + 1}/{groups.Count}）") : string.Empty;
                ReportBusy(Trf($"正在读取 {name}{position}"), 0, 0);
                IImportSession? session = null;
                try
                {
                    if (groups[i] is [var file] && await ReadInBackgroundAsync(() => _manager.IsPack(file), ct))
                    {
                        if (await ImportPackAsync(file, position, progress, ct) is { } pack) packs.Add(pack);
                        continue;
                    }
                    session = await _manager.BeginImportAsync(groups[i], ct);
                    // The player just said what these are. A window for each of thirty would only be clicked away.
                    var decision = single.Contains(groups[i][0]) && NeedsNoLook(session) ? new ImportDecision(ImportChoices.Defaults(session.Analysis), null)
                        : await _shell.ShowImportAsync(session);
                    if (decision is null) continue;
                    ReportBusy(Trf($"正在导入 {ToolIn(session.Analysis) ?? decision.Choices.Name}{position}"), 0, 0);
                    var result = await _manager.CommitImportAsync(session, decision.Choices, decision.ReplaceModId, progress, ct);
                    // The tools are no mods: there is no row to show for them.
                    if (result.Id == IModStore.LoaderId || result.Id == IModStore.BankLoaderId || result.Id == IModStore.ReShadeId) tools.Add(result);
                    else imported.Add(result);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add(Trf($"{name}：{Describe(ex)}"));
                }
                finally
                {
                    if (session is not null) await session.DisposeAsync();
                }
            }
        });

        if (imported.Count + packs.Count > 0)
        {
            // The new mods must be visible, whatever the list was narrowed down to before.
            ShowAll();
            SelectMods([.. imported.Select(m => m.Id), .. packs.SelectMany(p => p.Group.ModIds)]);
            ResultText = (imported.Count, packs.Count) switch
            {
                (1, 0) => Trf($"已导入 {imported[0].Name}。"),
                (_, 0) => Trf($"已导入 {imported.Count} 个 mod。"),
                (0, 1) => DescribePack(packs[0]),
                (0, _) => Trf($"已导入 {packs.Count} 个分组。"),
                _ => Trf($"已导入 {imported.Count} 个 mod 和 {packs.Count} 个分组。"),
            };
            ResultText = Append(ResultText, DescribeImport(imported));
            foreach (var pack in packs) KeepWarnings(pack);
        }
        foreach (var tool in tools) ResultText = Append(ResultText, DescribeTool(tool));
        if (failures.Count > 0)
            await _shell.ShowErrorAsync(groups.Count == 1 ? Tr("没有导入成功") : Trf($"有 {failures.Count} 个没有导入"), string.Join("\n\n", failures));
        return groups.Count > 0 && imported.Count + packs.Count + tools.Count == groups.Count;
    }

    /// <summary>Name of the tool that an archive is, and nothing else; null for a mod.</summary>
    private static string? ToolIn(PackageAnalysis analysis) =>
        analysis.IsLoaderOnly ? HelperTool.Ue4ss.Name : analysis.IsBankLoaderOnly ? HelperTool.Ronbank.Name : analysis.IsReShadeOnly ? HelperTool.ReShade.Name : null;

    private static bool NeedsNoLook(IImportSession session) =>
        session is { ExistingMod: null, Analysis.NeedsUserInput: false } && ToolIn(session.Analysis) is null && session.Analysis.Issues.All(i => i.Severity == IssueSeverity.Info);

    /// <summary>For calls that read the disk and cannot be cancelled themselves: a disk that hangs is not waited for.</summary>
    private static Task<T> ReadInBackgroundAsync<T>(Func<T> read, CancellationToken ct) => Task.Run(read, ct).WaitAsync(ct);

    private async Task<PackImportResult?> ImportPackAsync(string path, string position, IProgress<OperationProgress> progress, CancellationToken ct)
    {
        var pack = await _manager.ReadPackAsync(path, ct);
        var enable = State?.Settings.EnableAfterImport ?? true;
        var decision = await _shell.ShowPackImportAsync(pack, FreeGroupName(pack.Contents.GroupName), enable, text => ValidateGroupName(text, null));
        if (decision is null) return null;
        ReportBusy(Trf($"正在导入分组 {decision.GroupName}{position}"), 0, 0);
        var result = await _manager.ImportPackAsync(pack, decision.GroupName, decision.Enable, decision.TrustCode, progress, ct);
        var held = pack.Mods.Count(m => m.NeedsTrust);
        return decision.Enable && !decision.TrustCode && held > 0
            ? result with { Warnings = [.. result.Warnings, Trf($"里面 {Texts.Count(held)} 个含脚本的 mod 没有启用。信任它们的话，自己勾选就能启用。")] }
            : result;
    }

    private static string DescribePack(PackImportResult pack)
    {
        var reused = pack.Reused > 0 ? Trf($"，{Texts.Count(pack.Reused)} 个用了 mod 库里已有的") : string.Empty;
        return Trf($"已导入分组“{pack.Group.Name}”：新增 {Texts.Count(pack.Added)} 个 mod{reused}。");
    }

    /// <summary>What the import could not do as expected stays above the list until it is dismissed.</summary>
    private void KeepWarnings(PackImportResult pack)
    {
        foreach (var warning in pack.Warnings.Where(w => !string.IsNullOrWhiteSpace(w)))
        {
            var text = Trf($"导入分组“{pack.Group.Name}”：{warning}");
            _dismissedNotices.Remove($"note|{text}");
            if (!_managerNotices.Contains(text)) _managerNotices.Add(text);
        }
        if (State is { } state) SyncNotices(state);
    }

    // ---- remove, rename -------------------------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private Task RemoveSelectedAsync() => ExclusiveAsync(async () =>
    {
        var rows = _selectedRows.ToList();
        if (rows.Count == 0) return;
        var what = rows.Count == 1 ? Trf($"移除“{rows[0].Name}”？") : Trf($"移除选中的 {rows.Count} 个 mod？");
        var consequence = Tr("文件会先从游戏目录移出，再从 mod 库里删除。删除后不能恢复，以后要用得重新导入。");
        if (!await _shell.ConfirmAsync(Tr("移除 mod"), $"{what}\n{consequence}", Tr("移除"), destructive: true)) return;

        var failures = new List<string>();
        var removed = 0;
        var gone = rows.Select(r => r.Row.Mod).ToList();
        var finished = await RunBusyAsync(Tr("正在移除…"), Tr("没有移除成功"), cancellable: true, async (_, ct) =>
        {
            for (var i = 0; i < rows.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                ReportBusy(Trf($"正在移除 {rows[i].Name}"), i, rows.Count);
                try
                {
                    await _manager.RemoveModAsync(rows[i].Id, ct);
                    removed++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add(Trf($"{rows[i].Name}：{Describe(ex)}"));
                }
            }
        });

        if (finished && failures.Count == 0) ResultText = removed == 1 ? Trf($"已移除 {rows[0].Name}。") : Trf($"已移除 {removed} 个 mod。");
        // The mod is gone from the list, so this is the last place that can say where its settings are.
        if (finished && State is { } after && ScriptInfo.Stored(gone, after) is { Count: > 0 } kept)
            ResultText += Trf($"你改过的脚本设置还留着，在“设置”里可以查看或清除：{string.Join(Tr("、"), kept.Select(s => s.Folder))}。");
        if (failures.Count > 0)
            await _shell.ShowErrorAsync(rows.Count == 1 ? Tr("没有移除成功") : Trf($"有 {failures.Count} 个没有移除"), string.Join("\n\n", failures));
    });

    private bool CanRenameSelected() => CanEdit && _selectedRows.Count == 1;

    [RelayCommand(CanExecute = nameof(CanRenameSelected))]
    private Task RenameSelectedAsync() => ExclusiveAsync(async () =>
    {
        if (_selectedRows.Count != 1) return;
        var row = _selectedRows[0];
        var name = await _shell.PromptAsync(Tr("重命名 mod"), Tr("名称"), row.Name, Tr("重命名"), text =>
            string.IsNullOrWhiteSpace(text) ? Tr("名称不能为空。") : text.Trim().Length > 80 ? Tr("名称太长了，最多 80 个字。") : null);
        if (name is null || name.Trim() == row.Name) return;
        await GuardAsync(Tr("没有重命名成功"), () => _manager.RenameModAsync(row.Id, name.Trim()));
    });

    /// <summary>A short manager call inside an exclusive command.</summary>
    private async Task<bool> GuardAsync(string errorTitle, Func<Task> call)
    {
        string? error = null;
        try
        {
            await call();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = Describe(ex);
        }
        SyncFromManager();
        if (error is not null) await _shell.ShowErrorAsync(errorTitle, error);
        return error is null;
    }

    // ---- apply, launch, restore -----------------------------------------------------------------------------

    private bool CanApply() => CanEdit && HasPending && !IsVortexLocked;

    /// <summary>
    /// Replacing a file that belongs to the game, or writing over a file that changed behind our back, is never done
    /// without showing it first. The same goes for code the player changed, which gives way to a new version.
    /// </summary>
    private static bool NeedsReview(DeploymentPreview preview) => preview.Drifted.Any(d => d.FixedByApply) || preview.Steps.Any(s => s.BacksUpOriginal)
        || preview.PlayerFiles.Any(f => f.Action == PlayerFileAction.Outdated);

    [RelayCommand(CanExecute = nameof(CanApply))]
    private Task ApplyAsync() => ExclusiveAsync(() => ApplyCoreAsync(alwaysReview: false));

    /// <summary>"查看": shows what would change; the dialog's confirm button applies.</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private Task ReviewPendingAsync() => ExclusiveAsync(() => ApplyCoreAsync(alwaysReview: true));

    private async Task ApplyCoreAsync(bool alwaysReview)
    {
        var changed = false;
        while (State is { Game: not null } state)
        {
            if (!state.Preview.NeedsApply)
            {
                if (changed) ResultText = Tr("游戏里的文件有变化，已经重新读取，现在没有要应用的改动。");
                return;
            }
            if ((alwaysReview || changed || NeedsReview(state.Preview)) && !await _shell.ShowApplyPreviewAsync(state.Preview)) return;
            var mods = CountChanging(state);
            var recordsOnly = !state.Preview.HasChanges;
            var outcome = await RunPlanAsync(Tr("正在应用…"), Tr("没有应用成功"), (progress, ct) => _manager.ApplyAsync(state, progress, ct));
            if (outcome == PlanOutcome.Done && state.Preview is { HasChanges: false, NextPreset: { } preset })
                // The manager keeps what went wrong as a notice; the preset is still to be changed then.
                ResultText = State?.Preview.NextPreset is null ? Trf($"默认的画面预设已经换成“{ReShadeInfo.ShownName(preset)}”。") : Tr("默认的画面预设没有换成，原因见上面的提示。");
            else if (outcome == PlanOutcome.Done)
                ResultText = recordsOnly ? Tr("记录已更新，没有复制或移除文件。") : mods > 0 ? Trf($"已应用 {mods} 个 mod 的改动。") : Tr("已应用。");
            if (outcome != PlanOutcome.Changed) return;
            changed = true;
        }
    }

    private enum PlanOutcome { Done, Stopped, Changed }

    /// <summary>Applies what the player has seen. When the situation is another one by now, nothing was done and the new one is on screen.</summary>
    private async Task<PlanOutcome> RunPlanAsync(string message, string errorTitle, Func<IProgress<OperationProgress>, CancellationToken, Task> work)
    {
        string? changed = null;
        var finished = await RunBusyAsync(message, errorTitle, cancellable: true, async (progress, ct) =>
        {
            try { await work(progress, ct); }
            catch (PlanChangedException ex) { changed = ex.Message; }
        });
        if (changed is null) return finished ? PlanOutcome.Done : PlanOutcome.Stopped;
        ResultText = changed;
        return PlanOutcome.Changed;
    }

    private bool CanLaunch() => CanEdit;

    [RelayCommand(CanExecute = nameof(CanLaunch))]
    private Task LaunchAsync() => ExclusiveAsync(async () =>
    {
        var changed = false;
        while (State is { Game: not null } state)
        {
            if (IsVortexLocked && state.Preview.NeedsApply)
            {
                await _shell.ShowErrorAsync(Tr("没有启动游戏"), Tr("启动前要先应用改动，但 Vortex 装的 mod 还在游戏里，现在不能应用。\n请先在 Vortex 里清除部署（Purge）。想接着用 Vortex 的 mod 玩，请从 Vortex 或 Steam 启动游戏。"));
                return;
            }
            if (!await ConfirmBlockedAsync(state)) return;
            var pending = state.Preview.NeedsApply;
            if (pending && (changed || NeedsReview(state.Preview)))
            {
                if (!await _shell.ShowApplyPreviewAsync(state.Preview)) return;
            }
            // Always a question before the next try, so that this can never go round by itself.
            else if (changed && !await _shell.ConfirmAsync(Tr("启动游戏"), Tr("游戏里的文件有变化，已经重新读取，现在没有要应用的改动。\n要启动游戏吗？"), Tr("启动游戏"), destructive: false)) return;
            var onlyApplied = false;
            var outcome = await RunPlanAsync(pending ? Tr("正在应用改动，然后启动游戏…") : Tr("正在启动游戏…"), Tr("没有启动成功"), async (progress, ct) =>
            {
                try { await _manager.ApplyAndLaunchAsync(state, progress, ct); }
                catch (LaunchCancelledException) { onlyApplied = true; throw; }
            });
            if (onlyApplied) ResultText = Tr("已取消启动游戏。改动在取消之前已经应用好了。");
            if (outcome == PlanOutcome.Done) ResultText = pending ? Tr("改动已应用，游戏正在启动。") : Tr("游戏正在启动。");
            if (outcome != PlanOutcome.Changed) return;
            changed = true;
        }
    });

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task RestoreAllAsync() => ExclusiveAsync(async () =>
    {
        var message = Tr("移除游戏里的所有 mod？\n本工具放进游戏目录的文件都会移出，被替换的原文件会放回去。mod 库保留。\n之后会切换到空方案“") + IModManager.VanillaProfileName + Tr("”（名字被占用时叫“") + IModManager.VanillaProfileName + Tr(" 2”），原来的方案不变，切回去就能重新启用。");
        var warning = State?.RestoreWarning is { } text ? "\n\n" + text : string.Empty;
        if (!await _shell.ConfirmAsync(Tr("移除所有 mod"), message + warning, Tr("移除"), destructive: true)) return;
        if (await RunBusyAsync(Tr("正在移除…"), Tr("没有移除成功"), cancellable: true, (progress, ct) => _manager.RestoreAllAsync(progress, ct)))
            ResultText = State?.ActiveProfile.Name is { } name && name.StartsWith(IModManager.VanillaProfileName, StringComparison.Ordinal)
                ? Trf($"已移除所有 mod。现在用的是方案“{name}”，切回原来的方案就能重新启用。") : Tr("已移除所有 mod。");
    });

    /// <summary>For a game in which files were overwritten or put in by hand. The dialog explains, does it and tells the result.</summary>
    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task FullResetAsync() => ExclusiveAsync(async () =>
    {
        await _shell.ShowFullResetAsync();
        SyncFromManager();
    });

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task AcceptGameFilesAsync() => ExclusiveAsync(async () =>
    {
        if (await GuardAsync(Tr("没有记下来"), _manager.AcceptGameFilesAsync)) ResultText = Tr("已记下，这些游戏文件不再提示。");
    });

    // ---- refresh, settings, game folder ---------------------------------------------------------------------

    private bool CanUseWindow() => State is not null && !_exclusive;

    [RelayCommand(CanExecute = nameof(CanUseWindow))]
    private Task RefreshAsync() => ExclusiveAsync(async () =>
    {
        var read = await RunBusyAsync(Tr("正在重新读取…"), Tr("没有读取成功"), cancellable: false, async (_, ct) => ApplyState(await _manager.RefreshAsync(ct)));
        if (read && ShowUnreachable) ResultText = Tr("还是读不到游戏文件夹。");
    });

    [RelayCommand(CanExecute = nameof(CanUseWindow))]
    private Task OpenSettingsAsync() => ExclusiveAsync(async () =>
    {
        await _shell.ShowSettingsAsync();
        SyncFromManager();
    });

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task OpenEnvironmentAsync() => ExclusiveAsync(async () =>
    {
        if (State is { } state) await _shell.ShowEnvironmentAsync(state.Environment);
    });

    /// <summary>The window can lead to a mod it names; that one has to be in sight then.</summary>
    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task OpenHealthAsync() => ExclusiveAsync(async () =>
    {
        if (await _shell.ShowHealthAsync() is not { } mod || !_rowsById.ContainsKey(mod)) return;
        if (IndexOfRow(mod) < 0) ShowAll();
        SelectMods([mod]);
    });

    [RelayCommand(CanExecute = nameof(CanUseWindow))]
    private Task PickGameFolderAsync() => ExclusiveAsync(async () =>
    {
        var folder = await _shell.PickGameFolderAsync();
        if (folder is null) return;
        await GuardAsync(Tr("这个文件夹不能用"), () => _manager.SetGameFolderAsync(folder));
    });
}
