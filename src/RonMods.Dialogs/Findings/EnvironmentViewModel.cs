using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Findings;

/// <summary>Findings about the game folder, most important first.</summary>
public sealed partial class EnvironmentViewModel : ObservableObject
{
    // Paths are the only detail here, so more of them are listed than in the import dialog.
    private const int PathLimit = 100;

    public EnvironmentViewModel(EnvironmentReport report)
    {
        var findings = report.Findings
            .OrderByDescending(f => f.Severity)
            .Select(f => new FindingViewModel(f, PathLimit))
            .ToList<NoticeViewModel>();

        if (report.ForeignPaks.Count > 0 && report.Findings.All(f => f.Kind != EnvironmentFindingKind.ForeignPak))
        {
            findings.Add(new NoticeViewModel(Tone.Info, Tr("说明："),
                Trf($"游戏里有 {Format.Count(report.ForeignPaks.Count)} 个不是由本工具安装的 pak。它们会照常加载，本工具不会改动它们。"),
                report.ForeignPaks.Select(p => Format.TargetPath(TargetRoot.Game, p)).ToList(), PathLimit));
        }

        Findings = findings;
        Summary = findings.Count == 0
            ? Tr("没有发现需要留意的情况。")
            : Tr("下面是在游戏文件夹里发现的情况。这里只是说明，没有改动任何文件。");
    }

    public string Summary { get; }
    public IReadOnlyList<NoticeViewModel> Findings { get; }
    public bool HasFindings => Findings.Count > 0;

    public event Action? CloseRequested;

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();

    private sealed class FindingViewModel(EnvironmentFinding finding, int limit) : NoticeViewModel(
        finding.Severity.ToTone(),
        finding.Severity switch
        {
            IssueSeverity.Blocking => Tr("问题："),
            IssueSeverity.Warning => Tr("注意："),
            _ => Tr("说明："),
        },
        finding.Message, finding.Paths, limit)
    {
        // Some findings are about folders.
        public override string PathsLabel => Trf($"查看位置（{Format.Count(PathCount)} 处）");
    }
}
