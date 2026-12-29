using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Import;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Reset;

public enum ResetPhase { Looking, Asking, Working, Finished }

public sealed record ResetStep(string Number, string Text);

/// <summary>Back to the original game after files were overwritten or put in by hand: explain, do, tell what is left to do.</summary>
public sealed partial class FullResetViewModel(IModManager manager) : ObservableObject
{
    private CancellationTokenSource? _cancel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLooking), nameof(IsAsking), nameof(IsWorking), nameof(IsFinished), nameof(IsRunning), nameof(CanClose), nameof(CloseText))]
    [NotifyCanExecuteChangedFor(nameof(ResetCommand), nameof(CloseCommand), nameof(CancelCommand))]
    private ResetPhase _phase = ResetPhase.Looking;

    public bool IsLooking => Phase == ResetPhase.Looking;
    public bool IsAsking => Phase == ResetPhase.Asking;
    public bool IsWorking => Phase == ResetPhase.Working;
    public bool IsFinished => Phase == ResetPhase.Finished;
    public bool IsRunning => IsLooking || IsWorking;

    /// <summary>Files are being moved: the window stays until that has ended.</summary>
    public bool CanClose => !IsWorking;
    public string CloseText => IsFinished ? Tr("关闭") : Tr("取消");

    // ---- the question ----

    [ObservableProperty] private IReadOnlyList<ResetStep> _steps = [];

    /// <summary>Files that are not ours; all ticked, because the point is an untouched game.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasForeign))] private MultiChoiceGroupViewModel? _foreign;
    [ObservableProperty] private IReadOnlyList<NoticeViewModel> _remarks = [];
    public bool HasForeign => Foreign is not null;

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
        var foreign = plan.ForeignFiles.Count;
        Steps =
        [
            new("1", plan.OurFiles > 0
                ? Trf($"移除本工具装进游戏的 {Format.Files(plan.OurFiles)}，放回备份的游戏原文件。")
                : Tr("移除本工具装进游戏的文件。现在没有，这一步会跳过。")),
            new("2", foreign > 0
                ? Tr("把下面勾选的、不是本工具放进去的文件移到单独的文件夹。不会删除，以后可以在设置里放回游戏。")
                : Tr("把别的 mod 文件移到单独的文件夹。现在没有发现，这一步会跳过。")),
            new("3", Tr("让 Steam 验证游戏文件。被改过或缺少的文件，Steam 会重新下载，可能要等一会儿。")),
        ];
        // The paths are the option ids, so the selection is exactly what the manager is given back.
        Foreign = foreign == 0 ? null : new MultiChoiceGroupViewModel(
            new VariantGroup("foreign", Tr("不是本工具放进去的文件"), SelectionMode.AnyNumber,
                plan.ForeignFiles.Distinct(StringComparer.Ordinal).Select(p => new VariantOption(p, Format.TargetPath(TargetRoot.Game, p), [p], true)).ToList()),
            option => option.Id.EndsWith('/') ? Tr("整个文件夹") : string.Empty);
        var remarks = new List<NoticeViewModel>();
        if (plan.ModifiedGameFiles.Count > 0)
        {
            remarks.Add(new NoticeViewModel(Tone.Info, Tr("说明："), Trf($"已经知道有 {Format.Count(plan.ModifiedGameFiles.Count)} 个游戏自带的文件被改过。Steam 会检查所有文件，不只是这些。"),
                plan.ModifiedGameFiles.Select(p => Format.TargetPath(TargetRoot.Game, p)).ToList(), 100));
        }
        if (manager.State?.RestoreWarning is { } warning) remarks.Add(new NoticeViewModel(Tone.Warning, Tr("注意："), warning, []));
        remarks.AddRange(plan.LeftAlone.Select(text => new NoticeViewModel(Tone.Info, Tr("不会动："), text, [])));
        Remarks = remarks;
    }

    [RelayCommand(CanExecute = nameof(IsAsking))]
    private async Task ResetAsync()
    {
        var chosen = Foreign?.SelectedIds.ToList() ?? [];
        using var cancel = _cancel = new CancellationTokenSource();
        ProgressText = Tr("正在准备…");
        ProgressValue = 0;
        IsProgressUnknown = true;
        Phase = ResetPhase.Working;
        try
        {
            Finish(await manager.FullResetAsync(chosen, new Progress<OperationProgress>(Report), cancel.Token));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            SetResult(Tone.Warning, Tr("已取消"), Tr("没有全部完成，也没有让 Steam 验证游戏文件。需要时可以再做一次。"));
        }
        catch (Exception e)
        {
            Fail(Tr("没有全部完成"), e, Tr("需要时可以再做一次。"));
        }
        finally
        {
            _cancel = null;
        }
    }

    private void Finish(FullResetResult result)
    {
        if (result.SteamStarted)
        {
            SetResult(manager.State is { KeptInGame.Count: > 0 } ? Tone.Warning : Tone.Success, Tr("已经让 Steam 开始验证游戏文件"), Tr("进度在 Steam 里看，这个窗口可以关掉。验证完成之前，先不要启动游戏，也不要应用 mod。"));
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
        if (result.SetAside is { Files.Count: > 0 } aside)
            notes.Add(Trf($"移出来的 {Format.Files(aside.Files.Count)}没有删除，可以在设置里放回游戏。"));
        notes.Add(Tr("mod 库、方案和分组都还在。"));
        if (manager.State?.ActiveProfile.Name is { } profile && profile.StartsWith(IModManager.VanillaProfileName, StringComparison.Ordinal))
            notes.Add(Trf($"现在用的是方案“{profile}”，原来的方案没有变。想再用 mod，切回原来的方案，再点“应用”。"));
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

    [RelayCommand(CanExecute = nameof(IsWorking))]
    private void Cancel()
    {
        _cancel?.Cancel();
        ProgressText = Tr("正在取消…");
        IsProgressUnknown = true;
    }

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close() => CloseRequested?.Invoke();
}
