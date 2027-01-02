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
            if (_dismissedChanges.Count > 0) _ = SaveDismissedAsync();
            done.TrySetResult();
        }
        if (error is not null) await _shell.ShowErrorAsync(Tr("没有完成"), error);
    }

    // ---- closing the window ---------------------------------------------------------------------------------

    /// <summary>Coordinates in-flight external work (such as the CLI control pipe) with window closing.</summary>
    internal ExternalWorkGate? ExternalWork { get; init; }

    /// <summary>Nothing is running, nothing the player typed is waiting to be saved and no change is waiting to be applied.</summary>
    public bool CanCloseNow => !_exclusive && !IsBusy && _lightCount == 0 && DirtyNotes().Count == 0 && !HasPending && !NobodyKnowsWhatIsPending && ExternalWork?.IsRunning() != true;

    private bool NobodyKnowsWhatIsPending => HasGame && State?.ComparisonFailed == true;

    /// <summary>Finishes or cancels what is running, saves typed notes and asks about changes that are not applied. False when the player wants to stay.</summary>
    public async Task<bool> PrepareCloseAsync()
    {
        var notesGivenUp = false;
        // Again until nothing is left, because the player can go on typing and clicking while this waits.
        while (true)
        {
            if (IsBusy || ExternalWork?.IsRunning() == true)
            {
                var message = Tr("还有操作没有完成，现在关闭吗？\n会先取消这个操作并收拾好文件，然后关闭程序。");
                if (!await _shell.ConfirmAsync(Tr("关闭程序"), message, Tr("取消操作并关闭"), destructive: false)) return false;
                if (CanCancel()) Cancel();
                ExternalWork?.Cancel();
            }
            // Also what shows no progress, like taking a tag off many mods: closing would leave it half done.
            while (_exclusive && _exclusiveDone is { } running) await running.Task;
            if (ExternalWork is { } external)
            {
                await external.WaitAsync();
                SyncFromManager();
            }
            await WaitForLightOpsAsync();
            var unsaved = notesGivenUp ? [] : DirtyNotes();
            var failed = false;
            foreach (var detail in unsaved) failed |= !await SaveLeftNotesAsync(detail);
            if (failed)
            {
                var names = string.Join(Tr("、"), DirtyNotes().Select(d => $"“{d.Name}”"));
                if (!await _shell.ConfirmAsync(Tr("备注没有保存"), Trf($"{names}的备注没有保存成功。现在关闭，刚才写的内容会丢失。"), Tr("仍然关闭"), destructive: true)) return false;
                notesGivenUp = true;
            }
            if (_exclusive || _lightCount > 0 || ExternalWork?.IsRunning() == true || (!notesGivenUp && DirtyNotes().Count > 0)) continue;
            if (!HasPending)
                return !NobodyKnowsWhatIsPending || await _shell.ConfirmAsync(Tr("关闭程序"),
                    Tr("现在没能比较游戏文件夹和当前方案，不知道有没有改动还没应用，原因见上面的提示。现在关闭的话，从 Steam 启动游戏时，刚才的改动可能不会生效。"), Tr("仍然关闭"), destructive: true);
            if (await AskAboutPendingAsync() is { } close) return close;
        }
    }

    /// <summary>Whether to close; null when the changes were applied and there may be nothing left to ask.</summary>
    private async Task<bool?> AskAboutPendingAsync()
    {
        var title = Tr("关闭程序");
        var consequence = Trf($"{PendingText}。现在关闭的话，改动会留着，但游戏里还是原来的样子；从 Steam 启动游戏时，这些改动不会生效。");
        var obstacle = !HasGame ? Tr("现在不能应用：没有找到游戏。")
            : AsksForHandPlaced ? Tr("现在不能应用：还没有决定要不要接管手动放的 Mod。")
            : IsVortexLocked ? Tr("现在不能应用：Vortex 装的 Mod 还在游戏里，要先在 Vortex 里清除部署（Purge）。")
            : await Task.Run(() => _manager.IsGameRunning) ? Tr("现在不能应用：游戏正在运行。")
            : null;
        if (obstacle is not null) return await _shell.ConfirmAsync(title, $"{consequence}\n\n{obstacle}", Tr("直接关闭"), destructive: false);

        switch (await _shell.ChooseAsync(title, consequence, Tr("应用并关闭"), Tr("直接关闭")))
        {
            case null: return false;
            case false: return true;
        }
        // Something else may have started while the question was open; then all of it is asked again.
        if (_exclusive) return null;
        var applied = false;
        var known = State is { } before ? BlockedMods(before).Select(m => m.Mod.Id).ToHashSet() : [];
        await ExclusiveAsync(async () => applied = await ApplyCoreAsync(alwaysReview: false));
        // Nothing is pending for a mod that turned out to be blocked, but the player has not been told before.
        if (applied && !HasPending && State is { KeptInGame.Count: 0 } after && BlockedMods(after).All(m => known.Contains(m.Mod.Id))) return null;
        // An error was shown already. The window stays, so it has to say why.
        ResultText = Append(ResultText, Tr("改动没有全部应用，所以没有关闭程序。"));
        return false;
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

    /// <summary>A folder with archives in it is asked about, because as one mod nothing in them would be of any use.</summary>
    /// <param name="single">Gets what the player has just said to be a mod of its own.</param>
    /// <returns>Null when it was cancelled.</returns>
    private async Task<IReadOnlyList<IReadOnlyList<string>>?> TakeFoldersApartAsync(IReadOnlyList<IReadOnlyList<string>> groups, HashSet<string> single, ImportRun run, CancellationToken ct)
    {
        var result = new List<IReadOnlyList<string>>();
        foreach (var group in groups)
        {
            // A disk can hang on the first look already.
            if (group is not [var path] || ImportGrouping.IsArchive(path) || await ReadInBackgroundAsync(() => _isDirectory(path) ? ImportFolder.Look(path, ct) : null, ct) is not { } found)
            {
                result.Add(group);
                continue;
            }
            if (await _shell.ShowFolderAsync(found) is not { } decision) return null;
            if (decision.IsOne)
            {
                result.Add(group);
                continue;
            }
            result.AddRange(decision.Parts.Select(p => p.Paths));
            single.UnionWith(decision.Parts.SelectMany(p => p.Paths));
            // Then the folder must not be called superfluous afterwards.
            run.KeptEverything &= found.Unread.Count == 0 && decision.Parts.Count == found.Parts.Count;
        }
        return result;
    }

    /// <summary>Its key works in the whole window, also while the button is covered.</summary>
    private bool CanPickFiles() => CanImport() && !IsLocked;

    [RelayCommand(CanExecute = nameof(CanPickFiles))]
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
        var before = State!.Mods.Select(m => m.Mod.Id).ToHashSet();
        var run = new ImportRun(before);
        await RunBusyAsync(Tr("正在读取…"), Tr("没有导入成功"), cancellable: true, async (progress, ct) =>
        {
            groups = await ReadInBackgroundAsync(() => ImportGrouping.Group(paths, _isDirectory), ct);
            HashSet<string> single = [];
            if (await TakeFoldersApartAsync(groups, single, run, ct) is not { } apart)
            {
                groups = [];
                return;
            }
            groups = apart;
            if (groups.FirstOrDefault(ImportGrouping.MayBeSeveralMods) is { } loose)
            {
                var separate = await _shell.ChooseAsync(Tr("这些 pak 怎么导入"),
                    Trf($"你一起拖进来 {loose.Count} 个 pak：\n{Texts.FileName(loose[0])}\n{Texts.FileName(loose[1])}{(loose.Count > 2 ? "\n……" : "")}\n\n是各自独立的 Mod，还是同一个 Mod 的几个文件？独立的 Mod 每个有自己的开关。"),
                    Tr("每个单独导入"), Tr("合成一个 Mod"));
                if (separate is null) return;
                if (separate == true)
                {
                    single.UnionWith(loose);
                    groups = [.. groups.SelectMany(g => ReferenceEquals(g, loose) ? g.Select(p => (IReadOnlyList<string>)[p]) : [g])];
                }
            }
            await ImportEachAsync([.. groups.Select(g => new ImportJob(ImportGrouping.DisplayName(g), t => _manager.BeginImportAsync(g, t)) { Pack = g is [var file] ? file : null, IsQuiet = single.Contains(g[0]) })], run, progress, ct);
        });

        var (imported, packs, tools, failures) = (run.Imported, run.Packs, run.Tools, run.Failures.Select(f => f.Text).ToList());
        var whatCame = string.Empty;
        if (imported.Count + packs.Count > 0)
        {
            // The new mods must be visible, whatever the list was narrowed down to before.
            ShowAll();
            SelectMods([.. imported.Select(m => m.Id), .. packs.SelectMany(p => p.Group.ModIds)]);
            ResultText = (imported.Count, packs.Count) switch
            {
                (1, 0) => Trf($"已导入 {imported[0].Name}。"),
                (_, 0) => Trf($"已导入 {imported.Count} 个 Mod。"),
                (0, 1) => DescribePack(packs[0]),
                (0, _) => Trf($"已导入 {packs.Count} 个分组。"),
                _ => Trf($"已导入 {imported.Count} 个 Mod 和 {packs.Count} 个分组。"),
            };
            whatCame = ResultText;
            ResultText = Append(ResultText, DescribeImport(imported));
            // Said only when it is true for everything that was dropped: one that was skipped or failed must not be deleted with the others.
            // One that was updated by the next in the same drop is not in the library any more either.
            if (imported.Select(m => m.Id).Distinct().Count() == groups.Count && run.KeptEverything) ResultText = Append(ResultText, Tr("压缩包里的文件都在 Mod 库里了，外面的可以删掉。"));
            foreach (var pack in packs) KeepWarnings(pack);
        }
        foreach (var tool in tools) ResultText = Append(ResultText, DescribeTool(tool));
        if (failures.Count > 0)
            await _shell.ShowErrorAsync(groups.Count == 1 ? Tr("没有导入成功") : Trf($"有 {failures.Count} 个没有导入"), string.Join("\n\n", failures));
        await AskAfterImportAsync([.. imported.Select(m => m.Id)], run.ToEnable);
        // What is the same in two mods is not worth a word. It is known in a moment most of the time; otherwise it is told when it is.
        if (whatCame.Length > 0 && State is { Conflicts.Comparing: true })
        {
            await Task.WhenAny(_manager.ComparingAsync(), Task.Delay(TimeSpan.FromSeconds(1)));
            if (_manager.State is { } now) ApplyState(now);
            if (State is { Conflicts.Comparing: true })
            {
                _coveredLater ??= before;
                whatCame = string.Empty;
            }
        }
        // Only now it is known which of them are on. It is about what the first sentence names, so it goes behind that.
        if (whatCame.Length > 0 && DescribeCovered(before) is { Length: > 0 } covered)
            ResultText = ResultText.StartsWith(whatCame, StringComparison.Ordinal) ? Append(Append(whatCame, covered), ResultText[whatCame.Length..].TrimStart()) : Append(ResultText, covered);
        return groups.Count > 0 && imported.Count + packs.Count + tools.Count == groups.Count && run.KeptEverything;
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
            ? result with { Warnings = [.. result.Warnings, Trf($"里面 {Texts.Count(held)} 个含脚本的 Mod 没有启用。信任它们的话，自己勾选就能启用。")] }
            : result;
    }

    private static string DescribePack(PackImportResult pack)
    {
        var reused = pack.Reused > 0 ? Trf($"，{Texts.Count(pack.Reused)} 个用了 Mod 库里已有的") : string.Empty;
        return Trf($"已导入分组“{pack.Group.Name}”：新增 {Texts.Count(pack.Added)} 个 Mod{reused}。");
    }

    /// <summary>What the import could not do as expected stays above the list until it is dismissed.</summary>
    private void KeepWarnings(PackImportResult pack)
    {
        foreach (var warning in pack.Warnings.Where(w => !string.IsNullOrWhiteSpace(w)))
        {
            KeepNotice(Trf($"导入分组“{pack.Group.Name}”：{warning}"));
        }
    }

    // ---- remove, rename -------------------------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private Task RemoveSelectedAsync() => ExclusiveAsync(async () =>
    {
        var rows = _selectedRows.ToList();
        if (rows.Count == 0) return;
        var what = rows.Count == 1 ? Trf($"移除“{rows[0].Name}”？") : Trf($"移除选中的 {rows.Count} 个 Mod？");
        var consequence = Tr("文件会先从游戏目录移出，再从 Mod 库里删除。删除后不能恢复，以后要用得重新导入。");
        Dictionary<Guid, IReadOnlyList<string>> added = [];
        Dictionary<Guid, IReadOnlyList<ChangedFile>> changed = [];
        if (!await RunBusyAsync(Tr("正在查看 Mod 库里的文件…"), Tr("没有移除成功"), cancellable: true, async (_, ct) =>
        {
            added = await FindAddedFilesAsync(rows.Select(r => r.Id), ct);
            // Only mods with scripts, a dll or settings of the game have something the player can have changed.
            foreach (var row in rows.Where(r => ModVersions.KeepsSettings(r.Row.Mod)))
                if (await _manager.ListChangedFilesAsync(row.Id, ct) is { Count: > 0 } files) changed[row.Id] = files;
        })) return;
        if (changed.Count > 0)
        {
            const int shown = 12;
            var files = changed.Values.SelectMany(f => f).Select(f => $"{f.Folder}\\{f.Path.Replace('/', '\\')}").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            consequence += "\n\n" + Tr("这些文件会一起删掉（你改过的，或者 Mod 自己生成的）：") + "\n" + string.Join('\n', files.Take(shown)) + (files.Count > shown ? "\n" + Trf($"……共 {Texts.Count(files.Count)} 个") : string.Empty);
        }
        if (!await _shell.ConfirmAsync(Tr("移除 Mod"), $"{what}\n{consequence}", Tr("移除"), destructive: true)) return;
        if (added.Count > 0 && !await ConfirmAddedFilesAsync(Tr("移除 Mod"), [.. rows.Where(r => added.ContainsKey(r.Id)).Select(r => (r.Name, added[r.Id]))],
            Tr("移除会把它们一起删除，不能恢复。想留着的话，先点“取消”，把它们复制到别的地方再移除。"), Tr("移除并删除"))) return;

        var failures = new List<string>();
        var removed = 0;
        var finished = await RunBusyAsync(Tr("正在移除…"), Tr("没有移除成功"), cancellable: true, async (_, ct) =>
        {
            for (var i = 0; i < rows.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                ReportBusy(Trf($"正在移除 {rows[i].Name}"), i, rows.Count);
                try
                {
                    await _manager.RemoveModAsync(rows[i].Id, added.GetValueOrDefault(rows[i].Id) ?? [], ct);
                    removed++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add(Trf($"{rows[i].Name}：{Describe(ex)}"));
                }
            }
        });

        if (!finished && removed > 0) ResultText = Trf($"已取消。在这之前已经移除了 {removed} 个 Mod。");
        if (finished && failures.Count == 0) ResultText = removed == 1 ? Trf($"已移除 {rows[0].Name}。") : Trf($"已移除 {removed} 个 Mod。");
        if (failures.Count > 0)
            await _shell.ShowErrorAsync(rows.Count == 1 ? Tr("没有移除成功") : Trf($"有 {failures.Count} 个没有移除"), string.Join("\n\n", failures));
    });

    private bool CanRenameSelected() => CanEdit && _selectedRows.Count == 1;

    [RelayCommand(CanExecute = nameof(CanRenameSelected))]
    private Task RenameSelectedAsync() => ExclusiveAsync(async () =>
    {
        if (_selectedRows.Count != 1) return;
        var row = _selectedRows[0];
        var name = await _shell.PromptAsync(Tr("重命名 Mod"), Tr("名称"), row.Name, Tr("重命名"), text =>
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

    private bool CanApply() => CanEdit && HasPending && !IsLocked;

    /// <summary>
    /// Replacing a file that belongs to the game, or writing over a file that changed behind our back, is never done
    /// without showing it first. The same goes for code the player changed, which gives way to a new version.
    /// </summary>
    private static bool NeedsReview(DeploymentPreview preview) => preview.Drifted.Any(d => d.FixedByApply) || preview.Steps.Any(s => s.BacksUpOriginal)
        || preview.PlayerFiles.Any(f => f.Action == PlayerFileAction.Outdated);

    [RelayCommand(CanExecute = nameof(CanApply))]
    private Task ApplyAsync() => ExclusiveAsync(() => ApplyCoreAsync(alwaysReview: false));

    /// <summary>"预览改动": shows what would change; the dialog's confirm button applies.</summary>
    [RelayCommand(CanExecute = nameof(CanApply))]
    private Task ReviewPendingAsync() => ExclusiveAsync(() => ApplyCoreAsync(alwaysReview: true));

    private bool CanDiscard() => CanEdit && CanDiscardPending && !IsLocked;

    /// <summary>"取消": reverts unapplied profile edits made in this session without touching the game folder.</summary>
    [RelayCommand(CanExecute = nameof(CanDiscard))]
    private Task DiscardPendingAsync() => ExclusiveAsync(async () =>
    {
        DiscardPendingResult? result = null;
        if (!await GuardAsync(Tr("没有取消改动"), async () => result = await _manager.DiscardPendingAsync())) return;
        if (result is not { Reverted: true }) return;
        ResultText = result.SwitchedBackTo is { } name
            ? result.StillPending
                ? Trf($"已切回方案“{name}”并取消刚才的改动，但游戏里还有其他未应用的改动。")
                : Trf($"已切回方案“{name}”，未应用的改动已取消。")
            : result.StillPending
                ? Tr("已取消刚才的启用、停用和顺序改动，但游戏里还有其他未应用的改动。")
                : Tr("已取消未应用的改动。");
    });

    /// <returns>False when it failed, was cancelled or not confirmed.</returns>
    private async Task<bool> ApplyCoreAsync(bool alwaysReview)
    {
        var changed = false;
        if (await GoesOnWithMigrationAsync()) return false;
        while (State is { Game: not null } state)
        {
            if (!state.Preview.NeedsApply)
            {
                if (changed) ResultText = Tr("游戏里的文件有变化，已经重新读取，现在没有要应用的改动。");
                return true;
            }
            if ((alwaysReview || changed || NeedsReview(state.Preview)) && !await _shell.ShowApplyPreviewAsync(state.Preview)) return false;
            var mods = CountChanging(state);
            var recordsOnly = !state.Preview.HasChanges;
            var outcome = await RunPlanAsync(Tr("正在应用…"), Tr("没有应用成功"), (progress, ct) => _manager.ApplyAsync(state, progress, ct));
            if (outcome == PlanOutcome.Done && state.Preview is { HasChanges: false, NextPreset: { } preset })
                // The manager keeps what went wrong as a notice; the preset is still to be changed then.
                ResultText = State?.Preview.NextPreset is null ? Trf($"默认的画面预设已经换成“{ReShadeInfo.ShownName(preset)}”。") : Tr("默认的画面预设没有换成，原因见上面的提示。");
            else if (outcome == PlanOutcome.Done)
                ResultText = recordsOnly ? Tr("记录已更新，没有复制或移除文件。") : KeptText() is { } kept ? kept : LeftOut() is > 0 and var left ? Trf($"有 {left} 个 Mod 没有装上，原因见上面的提示。其他改动已应用。")
                    : mods > 0 ? Trf($"已应用 {mods} 个 Mod 的改动。") : Tr("已应用。");
            if (outcome != PlanOutcome.Changed) return outcome == PlanOutcome.Done;
            changed = true;
        }
        return false;
    }

    /// <summary>Right after applying, everything is applied but the mods of which a virus scanner took a file.</summary>
    private int LeftOut() => State is { } now ? CountChanging(now) : 0;

    /// <summary>Files could not be taken out of the game or replaced, so their mods are there as before. Null when that was not so.</summary>
    private string? KeptText()
    {
        if (State is not { KeptInGame.Count: > 0 } now) return null;
        var kept = now.Mods.Where(m => now.KeptInGame.Contains(m.Mod.Id)).ToList();
        // One that could not be updated is waiting, too.
        var others = LeftOut() - kept.Count(m => !m.Applied);
        var text = kept.Count == 0 ? Tr("有文件没能从游戏里移走，原因见上面的提示。") : Trf($"有 {kept.Count} 个 Mod 没能停用或更新，还在游戏里，原因见上面的提示。");
        if (others > 0) text = Append(text, Trf($"另外有 {others} 个没有装上。"));
        return Append(text, Tr("其他改动已应用。"));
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
        if (!IsVortexLocked && await GoesOnWithMigrationAsync()) return;
        while (State is { Game: not null } state)
        {
            if (IsVortexLocked && state.Preview.NeedsApply)
            {
                await _shell.ShowErrorAsync(Tr("没有启动游戏"), Tr("启动前要先应用改动，但 Vortex 装的 Mod 还在游戏里，现在不能应用。\n请先在 Vortex 里清除部署（Purge）。想接着用 Vortex 的 Mod 玩，请从 Vortex 或 Steam 启动游戏。"));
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
            ModsLeftOutException? leftOut = null;
            var outcome = await RunPlanAsync(pending ? Tr("正在应用改动，然后启动游戏…") : Tr("正在启动游戏…"), Tr("没有启动成功"), async (progress, ct) =>
            {
                try { await _manager.ApplyAndLaunchAsync(state, progress, ct); }
                catch (LaunchCancelledException) { onlyApplied = true; throw; }
                catch (ModsLeftOutException ex) { leftOut = ex; }
            });
            if (leftOut is not null && !await LaunchWithoutAsync(leftOut)) return;
            if (onlyApplied) ResultText = Tr("已取消启动游戏。改动在取消之前已经应用好了。");
            if (outcome == PlanOutcome.Done)
                ResultText = leftOut is { Kept.Count: > 0 } ? Append(Tr("游戏正在启动。"), KeptText() ?? string.Empty) : pending && LeftOut() is > 0 and var left ? Trf($"游戏正在启动。有 {left} 个 Mod 没有装上，原因见上面的提示。") : pending ? Tr("改动已应用，游戏正在启动。") : Tr("游戏正在启动。");
            if (outcome != PlanOutcome.Changed) return;
            changed = true;
        }
    });

    /// <summary>
    /// The changes are applied, but some mods, or a tool for sounds or effects, could not be installed. Asked every time: the player may
    /// have come back only to play.
    /// </summary>
    /// <returns>True when the game was started.</returns>
    private async Task<bool> LaunchWithoutAsync(ModsLeftOutException left)
    {
        var (title, end, stayed) = left.Kept.Count > 0 && left.Mods.Count > 0
            ? (Tr("有 Mod 没有处理好"), Append(Tr("现在启动的话，没能停用的 Mod 仍然会生效，没能更新的还是旧版。"), Tr("没有装上的 Mod 不会生效。")), Tr("没有启动游戏。有 Mod 没有处理好，原因见上面的提示。其他改动已应用。"))
            : left.Kept.Count > 0
            ? (Tr("有 Mod 没能停用或更新"), Tr("现在启动的话，没能停用的 Mod 仍然会生效，没能更新的还是旧版。"), Tr("没有启动游戏。有 Mod 没能停用或更新，原因见上面的提示。其他改动已应用。"))
            : left.Mods.Count > 0
            ? (Tr("有 Mod 没有装进游戏"), Tr("现在启动的话，这次玩没有装上的 Mod 不会生效。"), Tr("没有启动游戏。有 Mod 没有装上，原因见上面的提示。其他改动已应用。"))
            : (Tr("有的 Mod 不会完整生效"), Tr("现在启动的话，这次玩就没有这些声音或画面效果。"), Tr("没有启动游戏。有的 Mod 不会完整生效，原因见上面的提示。"));
        if (await _shell.ConfirmAsync(title, $"{string.Join("\n\n", left.Kept.Concat(left.Mods).Concat(left.Tools))}\n\n{end}", Tr("继续启动"), destructive: true))
            return await RunBusyAsync(Tr("正在启动游戏…"), Tr("没有启动成功"), cancellable: false, (_, ct) => _manager.LaunchAsync(ct));
        ResultText = stayed;
        return false;
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task RestoreAllAsync() => ExclusiveAsync(async () =>
    {
        var message = Tr("移除游戏里的所有 Mod？\n本工具放进游戏目录的文件都会移出，被替换的原文件会放回去。Mod 库保留。\n之后会切换到空方案“") + IModManager.VanillaProfileName + Tr("”（名字被占用时叫“") + IModManager.VanillaProfileName + Tr(" 2”），原来的方案不变，切回去就能重新启用。");
        var warning = State?.RestoreWarning is { } text ? "\n\n" + text : string.Empty;
        if (!await _shell.ConfirmAsync(Tr("移除所有 Mod"), message + warning, Tr("移除"), destructive: true)) return;
        if (await RunBusyAsync(Tr("正在移除…"), Tr("没有移除成功"), cancellable: true, (progress, ct) => _manager.RestoreAllAsync(progress, ct)))
            ResultText = State is { KeptInGame.Count: > 0 } ? Tr("能取出的都已经从游戏里取出，有的移不走，原因见上面的提示。") : State?.ActiveProfile.Name is { } name && name.StartsWith(IModManager.VanillaProfileName, StringComparison.Ordinal)
                ? Trf($"已移除所有 Mod。现在用的是方案“{name}”，切回原来的方案就能重新启用。") : Tr("已移除所有 Mod。");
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
        else if (read && IsVortexLocked) ResultText = Tr("Vortex 装的 Mod 还在游戏里。");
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
    private Task OpenHealthAsync() => ExclusiveAsync(async () => ShowInList(await _shell.ShowHealthAsync()));

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task OpenSpaceAsync() => ExclusiveAsync(async () => ShowInList(await _shell.ShowSpaceAsync()));

    private void ShowInList(Guid? named)
    {
        if (named is not { } mod || !_rowsById.ContainsKey(mod)) return;
        if (IndexOfRow(mod) < 0) ShowAll();
        SelectMods([mod]);
    }

    [RelayCommand(CanExecute = nameof(CanUseWindow))]
    private Task PickGameFolderAsync() => ExclusiveAsync(async () =>
    {
        var folder = await _shell.PickGameFolderAsync();
        if (folder is null) return;
        await GuardAsync(Tr("这个文件夹不能用"), () => _manager.SetGameFolderAsync(folder));
    });
}

internal sealed record ExternalWorkGate(Func<bool> IsRunning, Action Cancel, Func<Task> WaitAsync);
