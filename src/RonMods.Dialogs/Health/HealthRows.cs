using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Health;

/// <summary>A mod named by the report. The window only leads to mods that are still in the list.</summary>
/// <param name="Select">Closes the window and selects the mod.</param>
public sealed record ModLink(string Name, Action Select);

/// <summary>A message, the mod it is about, and file names or log lines on demand.</summary>
public abstract partial class HealthRow(Tone tone, string label, string message, IReadOnlyList<string> details, ModLink? link)
    : NoticeViewModel(tone, label, message, details, DetailLimit)
{
    private const int DetailLimit = 100;

    public override string PathsLabel => Trf($"查看细节（{Format.Count(PathCount)} 条）");

    public bool HasLink => link is not null;
    public string LinkName => link?.Name ?? string.Empty;

    [RelayCommand]
    private void SelectMod() => link?.Select();
}

public sealed class HealthItemRow(HealthItem item, ModLink? link) : HealthRow(
    item.Level switch
    {
        HealthLevel.Problem => Tone.Danger,
        HealthLevel.Warning => Tone.Warning,
        HealthLevel.Good => Tone.Success,
        _ => Tone.Info,
    },
    item.Level switch
    {
        HealthLevel.Problem => Tr("问题："),
        HealthLevel.Warning => Tr("注意："),
        HealthLevel.Good => string.Empty,
        _ => Tr("说明："),
    },
    item.Message, item.Details, link)
{
    /// <summary>What is fine takes one small line.</summary>
    public bool IsGood { get; } = item.Level == HealthLevel.Good;
    public string LinkText => Trf($"在列表里选中“{LinkName}”");
}

/// <summary>One of the mods, or something else, that the logs point at.</summary>
public sealed class SuspectRow(HealthSuspect suspect, ModLink? link) : HealthRow(
    suspect.Confidence == SuspectConfidence.Likely ? Tone.Warning : Tone.Info,
    suspect.Confidence == SuspectConfidence.Likely ? Tr("很可能") : Tr("可能"),
    suspect.Problem, suspect.Lines, link)
{
    public string Name { get; } = suspect.Name;
    public bool IsLikely { get; } = suspect.Confidence == SuspectConfidence.Likely;
    public string Evidence { get; } = suspect.Evidence;
    public bool HasEvidence => Evidence.Length > 0;
    public string Advice { get; } = suspect.Advice;
    public bool HasAdvice => Advice.Length > 0;
    public override string PathsLabel => Trf($"查看日志（{Format.Count(PathCount)} 行）");
    public override string ToString() => $"{Label} {Name} {Message}";
}

public sealed record HealthSection(string Title, IReadOnlyList<HealthItemRow> Rows);
