using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Settings;

/// <summary>Files that one operation moved out of the way and that still lie in the library.</summary>
/// <param name="isSuperseded">One of <see cref="ManagerState.Superseded"/>, not of <see cref="ManagerState.SetAside"/>.</param>
public sealed class SetAsideRow(SetAsideEntry entry, bool isSuperseded = false)
{
    public string Id { get; } = entry.Id;
    public bool IsSuperseded { get; } = isSuperseded;
    public string Folder { get; } = entry.Folder;
    public int Count { get; } = entry.Files.Count;
    /// <summary>As they lie in the folder.</summary>
    public IReadOnlyList<string> Files { get; } = entry.Files;
    /// <summary>All of them, one in a line, as the player knows the places.</summary>
    public string FilesText => string.Join('\n', Files.Select(Shown));
    /// <summary>What the player knows it by. The time alone says nothing.</summary>
    public string Title { get; } = TitleOf(entry.Files, isSuperseded);
    public string Detail { get; } = $"{Format.Files(entry.Files.Count)} · {Format.Size(entry.TotalSize)} · " + entry.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    public string FilesTip { get; } = string.Join('\n', entry.Files.Take(12).Select(f => Shown(f, isSuperseded)))
        + (entry.Files.Count > 12 ? Trf($"\n……共 {Format.Files(entry.Files.Count)}") : string.Empty);

    private const int NamesInTitle = 3;

    /// <summary>The names of the files. Those of one script mod count as one, because "main.lua" could be anybody's.</summary>
    private static string TitleOf(IReadOnlyList<string> files, bool isSuperseded)
    {
        var names = files.Select(file =>
        {
            var place = isSuperseded ? file[(file.IndexOf('/') + 1)..] : file;
            var script = SafePath.TryNormalize(place, out var clean, out _) ? Ue4ssPaths.ModFolder(InstallTarget.Create(TargetRoot.Game, clean)) : null;
            return script is null ? place[(place.LastIndexOf('/') + 1)..] : Trf($"脚本 {script}");
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var shown = string.Join(Tr("、"), names.Take(NamesInTitle));
        return names.Count > NamesInTitle ? Trf($"{shown} 等") : shown;
    }

    private string Shown(string file) => Shown(file, IsSuperseded);
    private static string Shown(string file, bool isSuperseded) => isSuperseded ? PlaceOf(file) : Format.TargetPath(TargetRoot.Game, file);

    /// <summary>"Game/ReadyOrNot/…" and "LocalAppData/…", as they lie in the folder.</summary>
    private static string PlaceOf(string file)
    {
        var slash = file.IndexOf('/');
        return slash > 0 && Enum.TryParse<TargetRoot>(file[..slash], out var root) && Enum.IsDefined(root) ? Format.TargetPath(root, file[(slash + 1)..]) : file.Replace('/', '\\');
    }
}

// What the program keeps in the library or beside it and never deletes by itself: old files, and its own logs.
public sealed partial class SettingsViewModel
{
    private readonly IProgramLogs? _logs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSetAside))]
    private IReadOnlyList<SetAsideRow> _setAside = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuperseded))]
    private IReadOnlyList<SetAsideRow> _superseded = [];

    public bool HasSetAside => SetAside.Count > 0;
    public bool HasSuperseded => Superseded.Count > 0;

    /// <summary>These two stand outside the lists, because the last entry takes the list with it.</summary>
    public InlineMessage SetAsideMessage { get; } = new();
    public InlineMessage SupersededMessage { get; } = new();

    public bool HasLogs => _logs is not null;
    [ObservableProperty] private string _logsText = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearLogsCommand))]
    private bool _hasOldLogs;
    public InlineMessage LogsMessage { get; } = new();

    private void LoadKept(ManagerState? state)
    {
        SetAside = Rows(state?.SetAside, isSuperseded: false);
        Superseded = Rows(state?.Superseded, isSuperseded: true);
        if (_logs?.Old is not { } old) return;
        HasOldLogs = old.Files > 0;
        LogsText = old.Files > 0 ? Trf($"可以清除 {Format.Files(old.Files)}，共 {Format.Size(old.Size)}。") : Tr("现在没有可以清除的日志。");

        static List<SetAsideRow> Rows(IReadOnlyList<SetAsideEntry>? entries, bool isSuperseded) =>
            entries?.OrderByDescending(e => e.CreatedAt).Select(e => new SetAsideRow(e, isSuperseded)).ToList() ?? [];
    }

    private InlineMessage MessageOf(SetAsideRow row) => row.IsSuperseded ? SupersededMessage : SetAsideMessage;

    [RelayCommand(CanExecute = nameof(CanUseSetAside))]
    private Task PutBackAsync(SetAsideRow row) => RunAsync(MessageOf(row), async () =>
    {
        var message = MessageOf(row);
        var noticesBefore = _manager.State?.Notices.ToHashSet() ?? [];
        IsPuttingBack = true;
        message.Set(Tone.Info, Tr("正在放回游戏……"));
        try
        {
            if (row.IsSuperseded) await _manager.PutBackSupersededAsync(row.Id, null, CancellationToken.None);
            else await _manager.PutBackAsync(row.Id, null, CancellationToken.None);
        }
        finally
        {
            IsPuttingBack = false;
        }
        Load();
        var left = (row.IsSuperseded ? Superseded : SetAside).FirstOrDefault(r => r.Id == row.Id)?.Count ?? 0;
        var news = _manager.State?.Notices.Where(n => !noticesBefore.Contains(n)).ToList() ?? [];
        if (left == 0 && news.Count == 0)
        {
            message.Set(Tone.Success, Trf($"已放回 {Format.Files(row.Count)}。"));
            return;
        }
        if (left > 0) news.Insert(0, Trf($"有 {Format.Files(left)}没有放回，原来的位置上已经有别的文件。它们还留在单独的文件夹里。"));
        message.Set(Tone.Warning, string.Join("\n", news));
    });

    [RelayCommand(CanExecute = nameof(CanUseSetAside))]
    private Task OpenSetAsideAsync(SetAsideRow row) => OpenAsync(row.Folder, MessageOf(row));

    [RelayCommand(CanExecute = nameof(CanUseSetAside))]
    private Task DeleteSetAsideAsync(SetAsideRow row) => RunAsync(MessageOf(row), async () =>
    {
        // The files of a run that replaced something have no list, so nobody can tell which came later. All are shown in both cases.
        var added = row.IsSuperseded ? [] : await _manager.ListAddedToSetAsideAsync(row.Id, CancellationToken.None);
        var others = "\n\n" + row.FilesText + (added.Count == 0 ? string.Empty
            : Trf($"\n\n这个文件夹里还有 {Format.Files(added.Count)}不是管理器移出来的，可能是你后来自己放的，会一起删除：\n{string.Join('\n', added.Select(f => f.Replace('/', '\\')))}"));
        if (!await _host.ConfirmAsync(Tr("删除旧文件"),
            Trf($"要删除这批文件吗？\n{row.Detail}{others}\n\n删除后不能恢复，也不能再放回游戏。"), Tr("删除"))) return;
        await WriteAsync(() => row.IsSuperseded ? _manager.DeleteSupersededAsync(row.Id, row.Files, CancellationToken.None) : _manager.DeleteSetAsideAsync(row.Id, added, CancellationToken.None));
        Load();
        MessageOf(row).Set(Tone.Success, Trf($"已删除 {Format.Files(row.Count + added.Count)}。"));
    });

    private bool CanUseSetAside(SetAsideRow? row) => IsIdle;

    private bool CanClearLogs() => IsIdle && HasOldLogs;

    [RelayCommand(CanExecute = nameof(CanClearLogs))]
    private Task ClearLogsAsync() => RunAsync(LogsMessage, async () =>
    {
        // The list may have grown since it was shown.
        var before = _logs!.Old.Files;
        var gone = await Task.Run(_logs.Clear);
        Load();
        if (gone < before) LogsMessage.Set(Tone.Warning, Trf($"清除了 {Format.Files(gone)}，还有 {Format.Files(before - gone)}删不掉，可能正被别的程序占用。"));
        else LogsMessage.Set(Tone.Success, Trf($"已清除 {Format.Files(gone)}。"));
    });
}
