using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Dialogs.Shell;
using RonMods.Ui;

namespace RonMods.Dialogs.FolderImport;

/// <summary>What the contents of a folder with archives in it are: mods of their own, or all of it one mod. The window only asks.</summary>
public sealed partial class FolderViewModel : ObservableObject
{
    private readonly List<PartRow> _all;
    private bool _ticking;

    [ObservableProperty] private string _search = string.Empty;
    /// <summary>Why the last click did nothing.</summary>
    [ObservableProperty] private string _hint = string.Empty;

    public FolderViewModel(FolderParts found)
    {
        _all = [.. found.Parts.Select(p => new PartRow(p, Recount) { IsChosen = p.IsSuggested })];
        Intro = Trf($"“{Path.GetFileName(Path.TrimEndingDirectorySeparator(found.Folder))}”里有 {found.Parts.Count(p => p.Kind == FolderPartKind.Archive)} 个压缩包。下面勾选的，每一项单独算一个 Mod，各有自己的开关。");
        Remarks = found.Unread.Count == 0 ? [] : [new(Tone.Warning, Tr("注意："), Trf($"有 {found.Unread.Count} 处打不开，或者是指向别处的链接，里面的没有列出来。"), found.Unread)];
        Show();
        Recount();
    }

    /// <summary>Null = cancelled.</summary>
    public event Action<FolderDecision?>? CloseRequested;

    public string Intro { get; }
    public IReadOnlyList<NoticeViewModel> Remarks { get; }
    public IReadOnlyList<PartRow> Rows { get; private set; } = [];
    public bool IsEmpty => Rows.Count == 0;
    public string CountText { get; private set; } = string.Empty;

    partial void OnSearchChanged(string value) => Show();

    private void Show()
    {
        var text = Search.Trim();
        Rows = [.. _all.Where(r => r.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))];
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void Recount()
    {
        if (_ticking || _all is null) return;
        var chosen = _all.Where(r => r.IsChosen).ToList();
        CountText = Trf($"已选 {chosen.Count}/{_all.Count} 个，{Format.Size(chosen.Sum(r => r.Part.Size))}");
        Hint = string.Empty;
        OnPropertyChanged(nameof(CountText));
    }

    // What the search hides is left as it is: nobody can see that it changes.
    private void TickShown(bool chosen)
    {
        _ticking = true;
        foreach (var row in Rows) row.IsChosen = chosen;
        _ticking = false;
        Recount();
    }

    [RelayCommand] private void SelectAll() => TickShown(true);
    [RelayCommand] private void SelectNone() => TickShown(false);

    [RelayCommand]
    private void Import()
    {
        var chosen = _all.Where(r => r.IsChosen).Select(r => r.Part).ToList();
        if (chosen.Count == 0) Hint = Tr("请先勾选要导入的。");
        else CloseRequested?.Invoke(new(false, chosen));
    }

    [RelayCommand] private void AsOne() => CloseRequested?.Invoke(new(true, []));
    [RelayCommand] private void Cancel() => CloseRequested?.Invoke(null);
}

public sealed partial class PartRow(FolderPart part, Action changed) : ObservableObject
{
    [ObservableProperty] private bool _isChosen;

    public FolderPart Part => part;
    public string Name => part.Name;
    public string Detail { get; } = Format.Size(part.Size);
    public string Remark { get; } = string.Join(Tr("；"), new[]
    {
        part.Kind == FolderPartKind.Folder ? Trf($"文件夹，{Format.Files(part.Files)}") : string.Empty,
        part.IsSuggested ? string.Empty : Tr("没有认出 Mod 的文件，所以没有勾选"),
    }.Where(t => t.Length > 0));
    public bool HasRemark => Remark.Length > 0;

    partial void OnIsChosenChanged(bool value) => changed();
}
