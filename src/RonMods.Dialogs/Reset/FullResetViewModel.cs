using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Reset;

public enum ResetPhase { Looking, Asking, Copying, Working, Finished }

public sealed record ResetStep(string Number, string Text);

public sealed record ExtraRow(string Path, string Detail);

/// <summary>Back to the original game after files were overwritten or put in by hand: explain, do, tell what is left to do.</summary>
public sealed partial class FullResetViewModel(IModManager manager) : ObservableObject
{
    private CancellationTokenSource? _cancel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLooking), nameof(IsAsking), nameof(IsCopying), nameof(IsBusy), nameof(IsWorking), nameof(IsFinished), nameof(IsRunning), nameof(CanClose), nameof(CloseText))]
    [NotifyCanExecuteChangedFor(nameof(ResetCommand), nameof(CopyCommand), nameof(CloseCommand), nameof(CancelCommand))]
    private ResetPhase _phase = ResetPhase.Looking;

    public bool IsLooking => Phase == ResetPhase.Looking;
    public bool IsAsking => Phase == ResetPhase.Asking;
    public bool IsCopying => Phase == ResetPhase.Copying;
    public bool IsWorking => Phase == ResetPhase.Working;
    public bool IsFinished => Phase == ResetPhase.Finished;
    /// <summary>Null until it was done; perhaps something is left to do by hand.</summary>
    public FullResetResult? Result { get; private set; }
    public bool IsRunning => IsLooking || IsBusy;
    /// <summary>What can be cancelled.</summary>
    public bool IsBusy => IsCopying || IsWorking;

    /// <summary>Files are being deleted: the window stays until that has ended.</summary>
    public bool CanClose => !IsBusy;
    public string CloseText => IsFinished ? Tr("关闭") : Tr("取消");

    // ---- the question ----

    [ObservableProperty] private IReadOnlyList<ResetStep> _steps = [];

    /// <summary>What is deleted, for good.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasExtra))] private IReadOnlyList<ExtraRow> _extra = [];
    [ObservableProperty] private string _extraTitle = string.Empty;
    /// <summary>Above everything else, with "**" around what is red. Empty when nothing is deleted.</summary>
    [ObservableProperty] private string _alarmTitle = string.Empty;
    [ObservableProperty] private string _alarmText = string.Empty;
    /// <summary>What makes this restore riskier than others.</summary>
    [ObservableProperty] private string _alarmNote = string.Empty;
    [ObservableProperty] private string _resetText = Tr("还原成原版");
    [ObservableProperty] private IReadOnlyList<NoticeViewModel> _remarks = [];
    public bool HasExtra => Extra.Count > 0;
    private IReadOnlyList<ExtraRow> _few = [], _all = [];
    /// <summary>A folder that goes as a whole is one line at first. Everybody can see every file.</summary>
    [ObservableProperty] private bool _canShowAll;
    [ObservableProperty] private bool _showsAll;
    partial void OnShowsAllChanged(bool value) => Extra = value ? _all : _few;
    [ObservableProperty] private string _vanillaText = string.Empty;
    private IReadOnlyList<string> _shown = [];

    // ---- progress ----

    [ObservableProperty] private string _progressText = Tr("正在查看游戏文件夹…");
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _isProgressUnknown = true;

    // ---- the result ----

    [ObservableProperty] private Tone _resultTone;
    [ObservableProperty] private string _resultTitle = string.Empty;
    [ObservableProperty] private string _resultText = string.Empty;
    [ObservableProperty] private IReadOnlyList<ResetStep> _manualSteps = [];
    [ObservableProperty] private IReadOnlyList<NoticeViewModel> _warnings = [];
    [ObservableProperty] private string _afterwards = string.Empty;

    public event Action? CloseRequested;

    /// <summary>Looks what there is to do. Changes nothing.</summary>
    public async Task LoadAsync()
    {
        try
        {
            Show(await manager.PlanFullResetAsync(CancellationToken.None));
            Phase = ResetPhase.Asking;
        }
        catch (Exception e)
        {
            Fail(Tr("没能查看游戏文件夹"), e, Tr("没有改动任何文件。"));
        }
    }

    private void Show(FullResetPlan plan)
    {
        var files = plan.Entries.Sum(e => e.Files);
        _shown = plan.ExtraFiles;
        VanillaText = plan.KeepsProfile ? Tr("Mod 库、分组和现在的方案都保留。") : Tr("Mod 库和分组都保留。之后会切换到空方案“原版”（名字被占用时叫“原版 2”），原来的方案不变，切回去就能重新启用。");
        Steps =
        [
            new("1", plan.OurFiles > 0
                ? Trf($"移除本工具装进游戏的 {Format.Files(plan.OurFiles)}，放回备份的游戏原文件。")
                : Tr("移除本工具装进游戏的文件。现在没有，这一步会跳过。")),
            new("2", files > 0
                ? Tr("把下面列出的、不属于原版游戏的文件**直接删掉**，**不会备份**。")
                : Tr("删掉不属于原版游戏的文件。现在没有发现，这一步会跳过。")),
            new("3", !plan.SteamRepairs ? Tr("让 Steam 验证游戏文件。这份游戏不是 Steam 装在这里的，**这一步补不回缺少的文件**。") : Tr("让 Steam 验证游戏文件。被改过或缺少的文件，Steam 会重新下载，要联网，可能要等一会儿。**验证完之前，游戏可能打不开**。")),
        ];
        _all = [.. plan.ExtraFiles.Select(f => new ExtraRow(Format.TargetPath(TargetRoot.Game, f), string.Empty))];
        // Also for a folder with a single file: its name is not in the list. A link is what it says.
        CanShowAll = plan.Entries.Select(e => e.Path).Where(p => p.EndsWith('/')).Except(plan.ExtraFiles).Any();
        Extra = _few = [.. plan.Entries.Select(e => new ExtraRow(Format.TargetPath(TargetRoot.Game, e.Path), e.Path.EndsWith('/') && e.Size > 0 ? $"{Format.Files(e.Files)} · {Format.Size(e.Size)}" : e.Size > 0 ? Format.Size(e.Size) : string.Empty))];
        ExtraTitle = Trf($"会永久删除的（{Format.Files(files)}，{Format.Size(plan.Entries.Sum(e => e.Size))}）");
        AlarmTitle = files > 0 ? Trf($"{Format.Files(files)}会被永久删除") : string.Empty;
        AlarmText = files > 0 ? Tr("**没有备份**，也不进回收站，删了就**再也找不回来**。包括手动放的 Mod、语音、UE4SS、ReShade，还有别的工具放的文件（例如 version.dll）。想留着的，**现在就先复制出来**。") : string.Empty;
        ResetText = files > 0 ? Trf($"永久删除 {Format.Files(files)}并还原") : Tr("还原成原版");
        var risks = new List<string>();
        if (files > 0 && plan is { KnowsOriginals: false, SteamRepairs: true }) risks.Add(Tr("**这次读不到 Steam 的原版文件清单，所以认不出的也会删**，里面可能有游戏自带的声音和视频。Steam 会重新下载它们，可能比较大。"));
        var remarks = new List<NoticeViewModel>();
        if (manager.State?.RestoreWarning is { } warning)
        {
            if (files > 0) risks.Add(warning);
            else remarks.Add(new NoticeViewModel(Tone.Warning, Tr("注意："), warning, []));
        }
        AlarmNote = string.Join('\n', risks);
        if (plan.ModifiedGameFiles.Count > 0)
        {
            remarks.Add(new NoticeViewModel(Tone.Info, Tr("说明："), Trf($"已经知道有 {Format.Count(plan.ModifiedGameFiles.Count)} 个游戏自带的文件被改过。Steam 会检查所有文件，不只是这些。"),
                plan.ModifiedGameFiles.Select(p => Format.TargetPath(TargetRoot.Game, p)).ToList(), 100));
        }
        remarks.AddRange(plan.LeftAlone.Select(text => new NoticeViewModel(Tone.Info, Tr("说明："), text, [])));
        Remarks = remarks;
    }

    // ---- a copy, for those who want one ----

    /// <summary>Opens a folder in the file manager.</summary>
    public Func<string, Task> OpenFolder { get; set; } = _ => Task.CompletedTask;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCopy))] private string _copyFolder = string.Empty;
    [ObservableProperty] private string _copyText = string.Empty;
    public bool HasCopy => CopyFolder.Length > 0;

    [RelayCommand(CanExecute = nameof(IsAsking))]
    private async Task CopyAsync()
    {
        using var cancel = _cancel = new CancellationTokenSource();
        ProgressText = Tr("正在准备…");
        IsProgressUnknown = true;
        Phase = ResetPhase.Copying;
        try
        {
            var copy = await manager.CopyExtraFilesAsync(_shown, new Progress<OperationProgress>(Report), cancel.Token);
            CopyFolder = copy.Folder;
            CopyText = Trf($"已经复制 {Format.Files(copy.Count)}。这是临时文件夹，**系统可能会自动清理**，想长期留着的请自己挪走。")
                + (copy.Left.Count == 0 ? string.Empty : "\n" + Trf($"**有 {copy.Left.Count} 个没有复制成功**，还原以后就没有了：") + "\n" + string.Join('\n', copy.Left.Take(10)) + (copy.Left.Count > 10 ? "\n…" : string.Empty));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { CopyText = Tr("已取消，没有复制完。"); }
        // Nothing has been deleted yet, so the question stays open.
        catch (Exception e) { CopyText = Trf($"**没有复制成功**：{e.Message}"); }
        finally
        {
            _cancel = null;
            Phase = ResetPhase.Asking;
        }
    }

    [RelayCommand] private Task OpenCopyAsync() => OpenFolder(CopyFolder);

    [RelayCommand(CanExecute = nameof(IsAsking))]
    private async Task ResetAsync()
    {
        using var cancel = _cancel = new CancellationTokenSource();
        ProgressText = Tr("正在准备…");
        ProgressValue = 0;
        IsProgressUnknown = true;
        Phase = ResetPhase.Working;
        try
        {
            Finish(await manager.FullResetAsync(_shown, new Progress<OperationProgress>(Report), cancel.Token));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            SetResult(Tone.Warning, Tr("已取消"), Tr("没有全部完成，不属于原版的文件**可能已经删掉一部分**，也还没有让 Steam 验证游戏文件。请再做一次，做完才是原版。"));
        }
        catch (Exception e)
        {
            Fail(Tr("没有全部完成"), e, Tr("解决以后请再做一次，做完才是原版。"));
        }
        finally
        {
            _cancel = null;
        }
    }

    private void Finish(FullResetResult result)
    {
        Result = result;
        if (result.SteamStarted)
        {
            SetResult(result.Left > 0 || manager.State is { KeptInGame.Count: > 0 } ? Tone.Warning : Tone.Success, Tr("已经让 Steam 开始验证游戏文件"), Tr("进度在 Steam 里看，这个窗口可以关掉。验证完成之前，先不要启动游戏，也不要应用 Mod。"));
        }
        else
        {
            SetResult(Tone.Warning, Tr("还差最后一步，要在 Steam 里手动做"), Tr("没能让 Steam 自动开始验证。请按下面的步骤来："));
            ManualSteps =
            [
                new("1", Tr("打开 Steam 的“库”，右键 Ready or Not，选“属性”。")),
                new("2", Tr("点“已安装文件”，再点“验证游戏文件的完整性”。")),
                new("3", Tr("等 Steam 验证完，再启动游戏。")),
            ];
        }
        var notes = new List<string>();
        if (result.Deleted > 0) notes.Add(Trf($"已经删掉 {Format.Files(result.Deleted)}。"));
        if (HasCopy) notes.Add(Trf($"你复制出来的在 {CopyFolder}。"));
        notes.Add(Tr("Mod 库、方案和分组都还在。"));
        if (manager.State?.ActiveProfile.Name is { } profile && profile.StartsWith(IModManager.VanillaProfileName, StringComparison.Ordinal))
            notes.Add(Trf($"现在用的是方案“{profile}”，原来的方案没有变。想再用 Mod，切回原来的方案，再点“应用”。"));
        Afterwards = string.Join("\n", notes);
        Warnings = result.Warnings.Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => new NoticeViewModel(Tone.Warning, Tr("注意："), w, [])).ToList();
    }

    private void Fail(string title, Exception e, string after)
    {
        // Commands have no caller that could handle this; an unhandled one would end the program.
        var reason = e is ManagerException ? e.Message : Trf($"出现了意外的问题：{e.Message}");
        SetResult(Tone.Danger, title, $"{reason}\n{after}");
    }

    private void SetResult(Tone tone, string title, string text)
    {
        (ResultTone, ResultTitle, ResultText) = (tone, title, text);
        Phase = ResetPhase.Finished;
    }

    private void Report(OperationProgress progress)
    {
        // Reports are queued; one can arrive after the work has ended or was cancelled.
        if (_cancel is not { IsCancellationRequested: false }) return;
        ProgressText = progress.Total > 0 ? Trf($"{progress.Message}（{Format.Count(progress.Done)} / {Format.Count(progress.Total)}）") : progress.Message;
        IsProgressUnknown = progress.Total <= 0;
        ProgressValue = progress.Total > 0 ? Math.Clamp(100d * progress.Done / progress.Total, 0, 100) : 0;
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel()
    {
        _cancel?.Cancel();
        ProgressText = Tr("正在取消…");
        IsProgressUnknown = true;
    }

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close() => CloseRequested?.Invoke();
}
