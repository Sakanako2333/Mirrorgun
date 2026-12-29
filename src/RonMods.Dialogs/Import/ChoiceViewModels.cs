using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Import;

public sealed partial class VariantOptionViewModel(VariantOption option, string detail) : ObservableObject
{
    public string Id { get; } = option.Id;
    public string Title { get; } = string.IsNullOrWhiteSpace(option.Title) ? option.Id : option.Title;

    /// <summary>What the option contains, e.g. "1 个 pak · 12 MB"; empty for "none of these".</summary>
    public string Detail { get; } = detail;

    /// <summary>What to know before picking it; empty for most.</summary>
    public string Remark { get; internal set; } = string.Empty;
    public bool HasRemark => Remark.Length > 0;

    public IReadOnlyList<string> SourcePaths { get; } = option.SourcePaths;
    public bool FollowsLanguage { get; } = option.FollowsLanguage;
    public bool SelectedByDefault { get; } = option.SelectedByDefault;

    [ObservableProperty]
    private bool _isSelected;

    // Read out by screen readers as the name of the list row.
    public override string ToString() => (Detail.Length == 0 ? Title : Trf($"{Title}，{Detail}")) + (HasRemark ? "\n" + Remark : string.Empty);
}

/// <summary>One question about alternative or optional parts of the archive.</summary>
public abstract class VariantGroupViewModel : ObservableObject
{
    protected VariantGroupViewModel(VariantGroup group, Func<VariantOption, string> describe, string fallbackTitle)
    {
        Id = group.Id;
        Title = string.IsNullOrWhiteSpace(group.Title) ? fallbackTitle : group.Title;
        Options = group.Options.Select(o => new VariantOptionViewModel(o, describe(o))).ToList();
    }

    public string Id { get; }
    public string Title { get; }
    public IReadOnlyList<VariantOptionViewModel> Options { get; }

    /// <summary>Warnings about this very choice, shown above its options.</summary>
    public IList<NoticeViewModel> Notices { get; } = [];
    public bool HasNotices => Notices.Count > 0;

    /// <summary>The player still has to answer before importing.</summary>
    public abstract bool IsMissing { get; }

    public IEnumerable<string> SelectedIds => Options.Where(o => o.IsSelected).Select(o => o.Id);

    /// <summary>Starts again with the answers of another mod.</summary>
    internal abstract void StartWith(IReadOnlySet<string> ids);

    /// <summary>Raised once per user action, also when many options change together.</summary>
    public event Action? Changed;

    protected void RaiseChanged() => Changed?.Invoke();
}

/// <summary>Versions that exclude each other: exactly one has to be picked.</summary>
public sealed class SingleChoiceGroupViewModel : VariantGroupViewModel
{
    private VariantOptionViewModel? _selectedOption;

    public SingleChoiceGroupViewModel(VariantGroup group, Func<VariantOption, string> describe) : base(group, describe, Tr("版本"))
    {
        // Several defaults for an either-or question mean the analysis is not sure; then the player decides.
        var defaults = Options.Where(o => o.SelectedByDefault).ToList();
        if (defaults.Count != 1) return;
        _selectedOption = defaults[0];
        _selectedOption.IsSelected = true;
    }

    public VariantOptionViewModel? SelectedOption
    {
        get => _selectedOption;
        set
        {
            if (!SetProperty(ref _selectedOption, value)) return;
            foreach (var option in Options) option.IsSelected = ReferenceEquals(option, value);
            OnPropertyChanged(nameof(IsMissing));
            if (value is not null) _twin?.Take(value.Id);
            RaiseChanged();
        }
    }

    public override bool IsMissing => _selectedOption is null;

    internal override void StartWith(IReadOnlySet<string> ids)
    {
        if (Options.Where(o => ids.Contains(o.Id)).ToList() is [var only]) SelectedOption = only;
    }

    private SingleChoiceGroupViewModel? _twin;

    /// <summary>
    /// The same question in two forms, of which one is on screen. What the player picks counts in both, unless the other form does not
    /// have it. Without a pick each keeps what it started with.
    /// </summary>
    internal static void Join(SingleChoiceGroupViewModel one, SingleChoiceGroupViewModel other) => (one._twin, other._twin) = (other, one);

    private void Take(string id)
    {
        if (Options.FirstOrDefault(o => o.Id == id) is not { } option || option == _selectedOption) return;
        _selectedOption = option;
        foreach (var each in Options) each.IsSelected = ReferenceEquals(each, option);
        OnPropertyChanged(nameof(SelectedOption));
        OnPropertyChanged(nameof(IsMissing));
    }
}

/// <summary>A collection: any number of parts, including none.</summary>
public sealed partial class MultiChoiceGroupViewModel : VariantGroupViewModel
{
    public MultiChoiceGroupViewModel(VariantGroup group, Func<VariantOption, string> describe) : base(group, describe, Tr("可选内容"))
    {
        foreach (var option in Options) option.IsSelected = option.SelectedByDefault;
    }

    public override bool IsMissing => false;

    public int SelectedCount => Options.Count(o => o.IsSelected);

    public string CountText => Trf($"已选 {Format.Count(SelectedCount)} / {Format.Count(Options.Count)}");

    public void Toggle(VariantOptionViewModel option)
    {
        option.IsSelected = !option.IsSelected;
        Notify();
    }

    [RelayCommand]
    private void SelectAll() => SetAll(true);

    [RelayCommand]
    private void SelectNone() => SetAll(false);

    private void SetAll(bool selected)
    {
        foreach (var option in Options) option.IsSelected = selected;
        Notify();
    }

    internal override void StartWith(IReadOnlySet<string> ids)
    {
        foreach (var option in Options) option.IsSelected = ids.Contains(option.Id);
        Notify();
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(CountText));
        RaiseChanged();
    }
}

/// <summary>Loose voice files: which character folder do they belong to. No answer is fine: then they only go into the library.</summary>
public sealed partial class VoiceQuestionViewModel : ObservableObject
{
    private bool _edited;

    public VoiceQuestionViewModel(VoiceFolderQuestion question)
    {
        Id = question.Id;
        SourceFolder = Format.ArchivePath(question.SourceFolder ?? string.Empty).Trim('/');
        SourcePaths = question.SourcePaths;
        Suggestions = question.Suggestions;
        Description = SourceFolder.Length == 0
            ? Trf($"压缩包里有 {Format.VoiceFiles(SourcePaths)}没有放在角色文件夹里。")
            : Trf($"“{SourceFolder}”里有 {Format.VoiceFiles(SourcePaths)}没有按角色分文件夹。");
        Hint = Suggestions.Count > 0
            ? Tr("可以从列表里选，也可以自己输入游戏里的角色文件夹名称。不想现在选，就留空。")
            : Tr("输入游戏里的角色文件夹名称，例如 SWATJudge。不想现在选，就留空。");
        _folder = question.Default;
        Validate();
    }

    public string Id { get; }
    public string SourceFolder { get; }
    public IReadOnlyList<string> SourcePaths { get; }
    public IReadOnlyList<string> Suggestions { get; }
    public string Description { get; }
    public string Hint { get; }

    [ObservableProperty]
    private string? _folder;

    /// <summary>False when the chosen variants leave all of these files out; then no answer is needed.</summary>
    [ObservableProperty]
    private bool _isApplicable = true;

    /// <summary>What is wrong with the typed name; null when it is usable.</summary>
    public string? Error { get; private set; }

    /// <summary>Shown under the field once the player has typed something.</summary>
    public string? VisibleError => _edited && IsApplicable ? Error : null;

    public bool HasVisibleError => VisibleError is not null;

    public bool IsEmpty => string.IsNullOrWhiteSpace(Folder);

    /// <summary>The validated folder name; empty while <see cref="Error"/> is set, and without an answer.</summary>
    public string NormalizedFolder { get; private set; } = string.Empty;

    /// <summary>Where the files will end up, as a line under the field.</summary>
    public string TargetText => Error is null && !IsEmpty
        ? Tr("会放到 ") + Format.TargetPath(TargetRoot.Game, $"{GameFolders.VoiceMod}/{NormalizedFolder}") + "\\"
        : string.Empty;

    public bool HasTargetText => Error is null && !IsEmpty && IsApplicable;

    /// <summary>They stay out of the game for now.</summary>
    public bool IsOpen => IsEmpty && IsApplicable;

    public event Action? Changed;

    partial void OnFolderChanged(string? value)
    {
        _edited = true;
        Validate();
        RaiseStateChanged();
        Changed?.Invoke();
    }

    partial void OnIsApplicableChanged(bool value) => RaiseStateChanged();

    private void Validate()
    {
        var folder = string.Empty;
        Error = IsEmpty ? null : VoiceFolderRule.Check(Folder, Suggestions, out folder);
        NormalizedFolder = folder;
    }

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(VisibleError));
        OnPropertyChanged(nameof(HasVisibleError));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(NormalizedFolder));
        OnPropertyChanged(nameof(TargetText));
        OnPropertyChanged(nameof(HasTargetText));
        OnPropertyChanged(nameof(IsOpen));
    }
}

/// <summary>One finding of the analysis, with its files on demand.</summary>
public sealed class IssueViewModel(AnalysisIssue issue) : NoticeViewModel(
    issue.Severity.ToTone(),
    issue.Severity switch
    {
        IssueSeverity.Blocking => Tr("无法导入："),
        IssueSeverity.Warning => Tr("注意："),
        _ => Tr("说明："),
    },
    issue.Message,
    issue.Paths.Select(Format.ArchivePath).ToList())
{
    public IssueSeverity Severity { get; } = issue.Severity;
    public IssueCode Code { get; } = issue.Code;
}
