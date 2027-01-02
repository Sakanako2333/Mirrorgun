using System.Collections.ObjectModel;
using Avalonia.Controls.Selection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

/// <summary>
/// The main window without the window. Talks to <see cref="IModManager"/> and <see cref="IShell"/> only.
/// Rules that hold everywhere:
/// one long operation at a time (<see cref="CanEdit"/> is false meanwhile);
/// ticking a mod or dragging it shows at once and is confirmed or taken back when the manager answers;
/// row objects are reused for the same mod, so a new state does not disturb selection or scrolling.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IModManager _manager;
    private readonly IShell _shell;
    private readonly Action<Action> _post;
    private readonly Func<string, bool> _isDirectory;
    private readonly TimeProvider _clock;

    private bool _starting;
    private bool _exclusive;
    private bool _disposed;

    [ObservableProperty] private ManagerState? _state;
    [ObservableProperty] private string? _startError;
    [ObservableProperty] private bool _hasGame;
    /// <summary>The mods can be looked at: with a game, or while its folder cannot be read.</summary>
    [ObservableProperty] private bool _canBrowse;
    [ObservableProperty] private bool _showUnreachable;
    [ObservableProperty] private string _unreachableFolder = string.Empty;
    [ObservableProperty] private bool _canEdit;

    [ObservableProperty] private bool _showLoading = true;
    [ObservableProperty] private bool _showStartFailed;
    [ObservableProperty] private bool _showGameMissing;
    [ObservableProperty] private bool _showNoMods;
    [ObservableProperty] private bool _showNoMatches;
    [ObservableProperty] private bool _showList;
    [ObservableProperty] private bool _showResetFilter;
    [ObservableProperty] private bool _showOrderHint;
    [ObservableProperty] private bool _showWorkspace;
    [ObservableProperty] private string _noMatchesText = string.Empty;

    [ObservableProperty] private bool _hasPending;
    [ObservableProperty] private bool _canDiscardPending;
    [ObservableProperty] private string _pendingText = string.Empty;
    [ObservableProperty] private bool _showPendingBar;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _resultText = string.Empty;

    /// <param name="post">Runs an action on the UI thread; the default runs it in place, which is what tests want.</param>
    /// <param name="isDirectory">Tells dropped folders from dropped files.</param>
    public MainViewModel(IModManager manager, IShell shell, Action<Action>? post = null, Func<string, bool>? isDirectory = null, TimeProvider? clock = null)
    {
        _manager = manager;
        _shell = shell;
        _post = post ?? (action => action());
        _isDirectory = isDirectory ?? Directory.Exists;
        _clock = clock ?? TimeProvider.System;

        Filters =
        [
            new FilterOptionViewModel(ModFilter.All, Tr("全部")),
            new FilterOptionViewModel(ModFilter.Enabled, Tr("已启用")),
            new FilterOptionViewModel(ModFilter.Conflicts, Tr("有冲突")),
            new FilterOptionViewModel(ModFilter.NotApplied, Tr("未应用")),
        ];
        _selectedFilter = Filters[0];

        Selection = new SelectionModel<ModRowViewModel>(Rows) { SingleSelect = false };
        Selection.SelectionChanged += (_, _) =>
        {
            if (!_syncingRows) UpdateSelectionState();
        };

        _manager.StateChanged += ManagerStateChanged;
        InitializeView();
        UpdateOrderHint();
    }

    /// <summary>Raised when a row should be scrolled into view and focused, e.g. after it was moved with the keyboard.</summary>
    public event Action<ModRowViewModel>? BringIntoViewRequested;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _manager.StateChanged -= ManagerStateChanged;
        _busyCts?.Cancel();
        _updatesCts.Cancel();
    }

    /// <summary>False in the demo, which has nothing to log.</summary>
    public bool HasLog { get; init; }

    [RelayCommand]
    private async Task OpenLogFolderAsync()
    {
        if (!await _shell.OpenLogFolderAsync()) await _shell.ShowErrorAsync(Tr("没有打开日志文件夹"), Tr("请自己打开 %LocalAppData%\\Mirrorgun\\logs。"));
    }

    // ---- start ----------------------------------------------------------------------------------------------

    public async Task StartAsync()
    {
        if (_starting || State is not null) return;
        _starting = true;
        StartError = null;
        UpdateContentFlags();
        string? error = null;
        try
        {
            ApplyState(await _manager.StartAsync(CancellationToken.None));
        }
        catch (Exception ex)
        {
            error = Describe(ex);
        }
        finally
        {
            _starting = false;
        }

        if (error is null)
        {
            // Quiet by design: being offline is not worth a message at every start.
            if (IsCheckDue()) AutoCheck = RunUpdateCheckAsync();
            ProgramCheck = LookForProgramQuietlyAsync();
            CatchingUp = CatchUpQuietlyAsync();
            if (State?.LibraryMove is { Kind: LibraryMoveKind.Ask }) await ExclusiveAsync(() => AskToMoveLibraryAsync(asked: false));
            return;
        }
        StartError = error;
        UpdateContentFlags();
        UpdateCommands();
        await _shell.ShowErrorAsync(Tr("没有读取成功"), error);
    }

    /// <summary>For tests, which wait for it.</summary>
    internal Task CatchingUp { get; private set; } = Task.CompletedTask;

    private async Task CatchUpQuietlyAsync()
    {
        // What went wrong with one mod comes as a notice; when nothing at all is possible, the list already says why.
        try { await _manager.CatchUpAsync(CancellationToken.None); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    [RelayCommand]
    private Task RetryStartAsync() => StartAsync();

    // ---- state ----------------------------------------------------------------------------------------------

    // By the time this runs on the UI thread a newer state may be there already; an old one must not replace it.
    private void ManagerStateChanged(object? sender, ManagerState state) => _post(() => ApplyState(_manager.State ?? state));

    private void ApplyState(ManagerState state)
    {
        if (_disposed) return;
        State = state;
        StartError = null;
        HasGame = state.Game is not null;
        ShowUnreachable = !HasGame && state.UnreachableGameFolder is not null;
        UnreachableFolder = state.UnreachableGameFolder ?? string.Empty;
        CanBrowse = HasGame || ShowUnreachable;
        CanMoveLibrary = state.LibraryMove is not null;
        SyncTheme(state.Settings.Theme);
        SyncView(state.Settings);
        SyncVortex(state);
        SyncMigration(state);
        SyncNotices(state);
        SyncProfiles(state);
        UpdatePending(state);
        SyncGroups(state);
        SyncTags(state);
        SyncRows(state);
        if (_coveredLater is { } before && !state.Conflicts.Comparing)
        {
            _coveredLater = null;
            DescribeCovered(before);
        }
        // Last: the answer can come at once, and brings the next state with it.
        if (_dismissedChanges.Count > 0) _ = SaveDismissedAsync();
    }

    /// <summary>Shows what the manager knows now. Called after every call into it, so a failed change is taken back on screen.</summary>
    private void SyncFromManager()
    {
        if ((_manager.State ?? State) is { } state) ApplyState(state);
    }

    /// <summary>Applies a newer manager snapshot not yet processed on the UI thread (e.g. a just-finished control pipe write right before window close).</summary>
    internal void SyncPendingManagerState()
    {
        if (_manager.State is { } state && !ReferenceEquals(State, state)) ApplyState(state);
    }

    private void UpdatePending(ManagerState state)
    {
        var mods = CountChanging(state);
        var drifted = state.Preview.Drifted.Count(d => d.FixedByApply);
        HasPending = state.Preview.NeedsApply;
        CanDiscardPending = HasPending && state.CanDiscardPending;
        PendingText = !HasPending
            ? string.Empty
            : !state.Preview.HasChanges
                ? drifted > 0
                    ? Trf($"游戏里有 {Texts.Count(drifted)} 个文件和记录对不上")
                : state.Preview is { Unrecorded: 0, NextPreset: { } preset }
                    ? Trf($"默认的画面预设会换成“{ReShadeInfo.ShownName(preset)}”，还没有应用")
                    : Trf($"游戏里有 {Texts.Count(state.Preview.Unrecorded)} 个 Mod 文件还缺少记录")
            : mods > 0
                ? Trf($"{Texts.Count(mods)} 个 Mod 的改动还没有应用")
                : Trf($"有 {Texts.Count(state.PendingChanges)} 个文件要重新写入游戏");
        ShowPendingBar = HasPending && !IsBusy;
    }

    private void UpdateContentFlags()
    {
        var state = State;
        ShowLoading = state is null && StartError is null;
        ShowStartFailed = state is null && StartError is not null;
        ShowGameMissing = state is { Game: null, UnreachableGameFolder: null };
        var hasGame = state is not null && !ShowGameMissing;
        ShowNoMods = HasGame && _allRows.Count == 0;
        ShowNoMatches = hasGame && _allRows.Count > 0 && Rows.Count == 0;
        ShowList = hasGame && Rows.Count > 0;
        ShowWorkspace = ShowList || ShowNoMatches;
        ShowResetFilter = ShowWorkspace && IsFiltered;
        ShowOrderHint = ShowWorkspace && ShowUnreachable && !IsFiltered;
        if (ShowNoMatches) NoMatchesText = DescribeNoMatches();
    }

    private string DescribeNoMatches()
    {
        var search = SearchText.Trim();
        if (HasTagFilter)
        {
            return search.Length == 0 && Filter == ModFilter.All && SelectedGroup is null
                ? Trf($"没有同时带标签{ChosenTagNames()}的 Mod。")
                : Trf($"带标签{ChosenTagNames()}的 Mod 里，没有同时符合其他条件的。");
        }
        if (SelectedGroup is { } group)
        {
            return search.Length > 0 ? Trf($"分组“{group.Name}”里没有找到带“{search}”的 Mod。")
                : Filter == ModFilter.All ? Trf($"分组“{group.Name}”里还没有 Mod。")
                : Trf($"分组“{group.Name}”里没有“{SelectedFilter.Label}”的 Mod。");
        }
        if (search.Length > 0)
            return Filter == ModFilter.All ? Trf($"没有找到带“{search}”的 Mod。") : Trf($"“{SelectedFilter.Label}”里没有找到带“{search}”的 Mod。");
        return Filter switch
        {
            ModFilter.Enabled => Tr("这个方案里还没有启用任何 Mod。"),
            ModFilter.Conflicts => Tr("已启用的 Mod 之间没有冲突。"),
            ModFilter.NotApplied => Tr("启用的 Mod 都已经应用到游戏。"),
            _ => Tr("没有可以显示的 Mod。"),
        };
    }

    private void UpdateStatus()
    {
        if (!CanBrowse)
        {
            StatusText = string.Empty;
            return;
        }
        var text = Trf($"共 {Texts.Count(_allRows.Count)} 个 Mod，已启用 {Texts.Count(_allRows.Count(r => r.IsEnabled))} 个");
        StatusText = IsFiltered ? Trf($"{text}，当前显示 {Texts.Count(Rows.Count)} 个") : text;
    }

    /// <summary>Messages the player can act on are passed through; anything else is a defect and is labelled as unexpected.</summary>
    private static string Describe(Exception ex) => ex is ManagerException or ArchiveException or DeploymentException or ImportChoiceException or NexusException
        ? ex.Message
        : Trf($"出了没有预料到的问题：{ex.Message}\n可以在“更多”里点“刷新”，重新读取当前的状态。");

    private void UpdateCommands()
    {
        var canEdit = HasGame && !_exclusive;
        if (CanEdit != canEdit)
        {
            CanEdit = canEdit;
            foreach (var row in _allRows) row.CanEdit = canEdit;
            CountGroups();
        }
        var canReorder = canEdit && !IsFiltered;
        if (CanReorder != canReorder) CanReorder = canReorder;

        ImportCommand.NotifyCanExecuteChanged();
        MigrateVortexCommand.NotifyCanExecuteChanged();
        TakeOverCommand.NotifyCanExecuteChanged();
        ContinueMigrationCommand.NotifyCanExecuteChanged();
        DeclineHandPlacedCommand.NotifyCanExecuteChanged();
        IgnoreVortexCommand.NotifyCanExecuteChanged();
        ApplyCommand.NotifyCanExecuteChanged();
        ReviewPendingCommand.NotifyCanExecuteChanged();
        DiscardPendingCommand.NotifyCanExecuteChanged();
        LaunchCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        OpenSettingsCommand.NotifyCanExecuteChanged();
        OpenEnvironmentCommand.NotifyCanExecuteChanged();
        OpenHealthCommand.NotifyCanExecuteChanged();
        OpenSpaceCommand.NotifyCanExecuteChanged();
        RestoreAllCommand.NotifyCanExecuteChanged();
        PickGameFolderCommand.NotifyCanExecuteChanged();
        FullResetCommand.NotifyCanExecuteChanged();
        AcceptGameFilesCommand.NotifyCanExecuteChanged();
        EnableSelectedCommand.NotifyCanExecuteChanged();
        DisableSelectedCommand.NotifyCanExecuteChanged();
        ToggleSelectedCommand.NotifyCanExecuteChanged();
        RemoveSelectedCommand.NotifyCanExecuteChanged();
        RenameSelectedCommand.NotifyCanExecuteChanged();
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        MoveToTopCommand.NotifyCanExecuteChanged();
        MoveToBottomCommand.NotifyCanExecuteChanged();
        SortCommand.NotifyCanExecuteChanged();
        UndoSortCommand.NotifyCanExecuteChanged();
        NewProfileCommand.NotifyCanExecuteChanged();
        CopyProfileCommand.NotifyCanExecuteChanged();
        RenameProfileCommand.NotifyCanExecuteChanged();
        DeleteProfileCommand.NotifyCanExecuteChanged();
        ExportProfileCommand.NotifyCanExecuteChanged();
        NewGroupCommand.NotifyCanExecuteChanged();
        AddToGroupCommand.NotifyCanExecuteChanged();
        RemoveFromGroupCommand.NotifyCanExecuteChanged();
        PasteAddressCommand.NotifyCanExecuteChanged();
        DownloadUe4ssCommand.NotifyCanExecuteChanged();
        DownloadRonbankCommand.NotifyCanExecuteChanged();
        DownloadReShadeCommand.NotifyCanExecuteChanged();
        DownloadShadersCommand.NotifyCanExecuteChanged();
        ExportSelectedCommand.NotifyCanExecuteChanged();
        CheckUpdatesCommand.NotifyCanExecuteChanged();
        UpdateProgramCommand.NotifyCanExecuteChanged();
        OpenAboutCommand.NotifyCanExecuteChanged();
        InstallUpdateCommand.NotifyCanExecuteChanged();
        MoveLibraryCommand.NotifyCanExecuteChanged();
        OpenSelectedPageCommand.NotifyCanExecuteChanged();
        LinkSelectedCommand.NotifyCanExecuteChanged();
        UnlinkSelectedCommand.NotifyCanExecuteChanged();
        ResolveBlockCommand.NotifyCanExecuteChanged();
        NotifyTagCommands();
        TakeOverUe4ssCommand.NotifyCanExecuteChanged();
        ClearPlayerFilesCommand.NotifyCanExecuteChanged();
    }
}
