using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Health;

/// <summary>Looks at the game, the mods and the logs, and tells what was found. Changes nothing and sends nothing.</summary>
public sealed partial class HealthViewModel(IModManager manager, Func<string, Task> copyToClipboard) : ObservableObject
{
    private static string AboutTheReport => Tr("报告里有 Mod 名称和游戏位置。只会复制，不会自动发送。");

    private CancellationTokenSource? _cancel;
    private HealthReport? _report;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(HasReport), nameof(HasFailure))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(CancelCommand), nameof(CopyCommand))]
    private bool _isChecking;

    /// <summary>Why there is no report; null when there is one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport), nameof(HasFailure))]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    private string? _failure;

    [ObservableProperty] private Tone _summaryTone;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private string _checkedAt = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSuspects))] private IReadOnlyList<SuspectRow> _suspects = [];
    [ObservableProperty] private string _suspectsTitle = string.Empty;
    [ObservableProperty] private IReadOnlyList<HealthSection> _sections = [];

    [ObservableProperty] private string _copyNote = AboutTheReport;

    public bool IsIdle => !IsChecking;
    public bool HasFailure => IsIdle && Failure is not null;
    public bool HasReport => IsIdle && Failure is null && _report is not null;
    public bool HasSuspects => Suspects.Count > 0;

    /// <summary>The mod to select in the list; null = just closed.</summary>
    public event Action<Guid?>? CloseRequested;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task CheckAsync()
    {
        using var cancel = _cancel = new CancellationTokenSource();
        IsChecking = true;
        CopyNote = AboutTheReport;
        try
        {
            // A disk that hangs does not keep the player waiting after a cancel.
            var report = await manager.CheckHealthAsync(cancel.Token).WaitAsync(cancel.Token);
            Show(report);
            Failure = null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // The last result, or its failure, is still true for its time. Without one there is nothing to show.
            if (_report is null && Failure is null) CloseRequested?.Invoke(null);
        }
        catch (Exception e)
        {
            // Commands have no caller that could handle this; an unhandled one would end the program.
            Failure = e is ManagerException ? e.Message : Trf($"出现了意外的问题：{e.Message}");
        }
        finally
        {
            _cancel = null;
            IsChecking = false;
        }
    }

    private void Show(HealthReport report)
    {
        _report = report;
        var names = (manager.State?.Mods ?? []).DistinctBy(m => m.Mod.Id).ToDictionary(m => m.Mod.Id, m => m.Mod.Name);

        // The causes can also be the graphics driver or UE4SS; then the title must not blame mods.
        SuspectsTitle = report.Suspects.All(s => s.ModId is not null) ? Tr("可能有问题的 Mod") : Tr("可能出问题的地方");
        Suspects = report.Suspects.Select(s => new SuspectRow(s, LinkTo(s.ModId))).ToList();
        Sections = report.Items.GroupBy(i => i.Area).OrderBy(g => g.Key)
            .Select(g => new HealthSection(TitleOf(g.Key), g.OrderByDescending(i => i.Level).Select(i => new HealthItemRow(i, LinkTo(i.ModId))).ToList())).ToList();

        var problems = report.Items.Count(i => i.Level == HealthLevel.Problem);
        var warnings = report.Items.Count(i => i.Level == HealthLevel.Warning);
        SummaryTone = problems > 0 ? Tone.Danger : warnings + Suspects.Count > 0 ? Tone.Warning : Tone.Success;
        Summary = (problems, warnings) switch
        {
            ( > 0, > 0) => Trf($"发现 {problems} 个要处理的问题，另有 {warnings} 处要留意。"),
            ( > 0, _) => Trf($"发现 {problems} 个要处理的问题。"),
            (_, > 0) => Trf($"没有发现要处理的问题，有 {warnings} 处要留意。"),
            // Not "nothing found" right above a list of suspects.
            _ => HasSuspects ? Tr("文件没有发现问题，日志里有线索。") : Tr("没有发现要处理的问题。"),
        };
        CheckedAt = Trf($"{report.At.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)} 检查。这里只是查看，没有改动任何文件。没有发现问题，不代表所有 Mod 都兼容。");

        ModLink? LinkTo(Guid? id) => id is { } mod && names.TryGetValue(mod, out var name) ? new ModLink(name, () => CloseRequested?.Invoke(mod)) : null;
    }

    private static string TitleOf(HealthArea area) => area switch
    {
        HealthArea.Game => Tr("游戏"),
        HealthArea.Installed => Tr("装进游戏的文件"),
        HealthArea.Mods => Tr("Mod 的情况"),
        HealthArea.Tools => Tr("UE4SS、ronbank 和 ReShade"),
        _ => Tr("上次运行"),
    };

    /// <summary>Also when the window closes: nobody waits for the result then.</summary>
    [RelayCommand(CanExecute = nameof(IsChecking))]
    private void Cancel() => _cancel?.Cancel();

    [RelayCommand(CanExecute = nameof(HasReport))]
    private async Task CopyAsync()
    {
        try
        {
            await copyToClipboard(_report!.ForSharing);
            CopyNote = Tr("已复制。里面有 Mod 名称和游戏位置，发给别人前可以先看一遍。");
        }
        catch (Exception)
        {
            CopyNote = Tr("没能复制，可能有别的程序正在用剪贴板。请再试一次。");
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(null);
}
