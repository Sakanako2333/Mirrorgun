using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Vortex;

/// <summary>Which of the archives Vortex has downloaded are imported. The window only asks; it changes nothing.</summary>
public sealed partial class VortexViewModel : ObservableObject
{
    private readonly Func<string, Task<VortexDownloads>> _look;
    private VortexDownloads _found;
    private List<ArchiveRow> _all = [];
    private bool _ticking;

    [ObservableProperty] private string _search = string.Empty;
    /// <summary>Why the last click did nothing.</summary>
    [ObservableProperty] private string _hint = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PickFolderCommand), nameof(ImportCommand))]
    private bool _isLooking;

    public VortexViewModel(VortexDownloads found, Func<string, Task<VortexDownloads>> look)
    {
        (_found, _look) = (found, look);
        Load();
    }

    /// <summary>Null = cancelled.</summary>
    public event Action<IReadOnlyList<string>?>? CloseRequested;

    /// <summary>Asks the player for a folder, starting at this one. Null = cancelled.</summary>
    public Func<string?, Task<string?>> PickFolder { get; set; } = _ => Task.FromResult<string?>(null);

    public IReadOnlyList<ArchiveRow> Rows { get; private set; } = [];
    public IReadOnlyList<NoticeViewModel> Remarks { get; private set; } = [];
    public string FolderText => _found.Folder is { } folder ? Trf($"下载文件夹：{folder}") : Tr("没有找到 Vortex 的下载文件夹。");
    public string FolderButtonText => _found.Folder is null ? Tr("选择文件夹…") : Tr("换一个文件夹…");
    public string CountText { get; private set; } = string.Empty;
    public bool HasArchives => _all.Count > 0;
    public bool HasInUse => _all.Any(r => r.IsInUse);
    public string EmptyText => _all.Count > 0 ? Tr("没有找到。")
        : _found.Problem is { } problem ? Trf($"这个文件夹打不开：{problem}")
        : _found.Folder is null ? Tr("请自己选择。位置在 Vortex 的 Settings → Downloads 里能看到。")
        : Tr("这个文件夹里没有压缩包。如果不是这里，请换一个。");
    public bool IsEmpty => Rows.Count == 0;

    partial void OnSearchChanged(string value) => Show();

    private void Load()
    {
        _all = [.. _found.Archives.Select(a => new ArchiveRow(a, Recount))];
        var remarks = new List<NoticeViewModel>();
        if (_found.MissingFolder is { } missing)
            remarks.Add(new(Tone.Warning, Tr("注意："), Trf($"Vortex 设置里的下载文件夹 {missing} 现在打不开，可能是硬盘没有接上，也可能是换过位置。这里列的是另一个文件夹里的。"), []));
        if (_found.WithoutArchive.Count > 0)
            remarks.Add(new MissingArchives(Tone.Warning, Tr("没有找到压缩包："), Tr("这些 Mod 正在用，但没有找到它们的原压缩包，这里没法导入。请在 Vortex 里重新下载，再来一次。"), [.. _found.WithoutArchive], 100));
        remarks.Add(new(Tone.Info, Tr("说明："), Tr("导入以后，这些 Mod 是停用的，先后顺序要重新排。里面有几个版本或者带脚本的，会再问你。Vortex 的文件都不会动；等你在 Vortex 里清除部署（Purge）以后，再回来启用。"), []));
        if (_found.MarksMayBeMissing)
            remarks.Add(new(Tone.Info, Tr("注意："), Tr("Vortex 的部署记录没有全部读出来，“正在用”可能标得不全。"), []));
        Remarks = remarks;
        Search = string.Empty;
        Show();
        Recount();
        foreach (var name in new[] { nameof(Remarks), nameof(FolderText), nameof(FolderButtonText), nameof(HasArchives), nameof(HasInUse) }) OnPropertyChanged(name);
    }

    private void Show()
    {
        var text = Search.Trim();
        Rows = [.. _all.Where(r => r.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))];
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    private void Recount()
    {
        if (_ticking) return;
        var chosen = _all.Where(r => r.IsChosen).ToList();
        CountText = Trf($"已选 {chosen.Count}/{_all.Count} 个，{Format.Size(chosen.Sum(r => r.Archive.Size))}");
        Hint = string.Empty;
        OnPropertyChanged(nameof(CountText));
    }

    private void Tick(Func<ArchiveRow, bool> chosen)
    {
        _ticking = true;
        foreach (var row in _all) row.IsChosen = chosen(row);
        _ticking = false;
        Recount();
    }

    // What the search hides is left as it is: nobody can see that it changes.
    [RelayCommand] private void SelectAll() => Tick(r => r.IsChosen || Rows.Contains(r));
    [RelayCommand] private void SelectNone() => Tick(r => r.IsChosen && !Rows.Contains(r));
    [RelayCommand] private void SelectInUse() => Tick(r => Rows.Contains(r) ? r.IsInUse : r.IsChosen);

    private bool IsReady() => !IsLooking;

    [RelayCommand(CanExecute = nameof(IsReady))]
    private async Task PickFolderAsync()
    {
        if (await PickFolder(_found.Folder) is not { } folder) return;
        IsLooking = true;
        try { _found = await _look(folder); }
        finally { IsLooking = false; }
        Load();
    }

    [RelayCommand(CanExecute = nameof(IsReady))]
    private void Import()
    {
        var chosen = _all.Where(r => r.IsChosen).Select(r => r.Archive.Path).ToList();
        if (chosen.Count == 0) Hint = Tr("请先勾选要导入的。");
        else CloseRequested?.Invoke(chosen);
    }

    [RelayCommand] private void Cancel() => CloseRequested?.Invoke(null);
}

/// <summary>Its list has mods in it, and no files.</summary>
internal sealed class MissingArchives(Tone tone, string label, string message, IReadOnlyList<string> mods, int previewLimit) : NoticeViewModel(tone, label, message, mods, previewLimit)
{
    public override string PathsLabel => Trf($"是哪 {PathCount} 个");
}

public sealed partial class ArchiveRow(VortexArchive archive, Action changed) : ObservableObject
{
    [ObservableProperty] private bool _isChosen;

    public VortexArchive Archive => archive;
    public string Name { get; } = Path.GetFileName(archive.Path);
    public string Detail { get; } = Format.Size(archive.Size);
    public bool IsInUse => archive.InUse;
    public string Remark { get; } = string.Join(Tr("；"), new[] { archive.InUse ? Tr("正在用") : string.Empty, archive.MayBeInLibrary ? Tr("Mod 库里可能已经有了") : string.Empty, archive.IsClosed ? Tr("这种格式打不开，只能原样存进 Mod 库") : string.Empty }.Where(t => t.Length > 0));
    public bool HasRemark => Remark.Length > 0;

    partial void OnIsChosenChanged(bool value) => changed();
}
