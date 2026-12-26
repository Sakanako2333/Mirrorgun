using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// How the list is shown: its direction and its column widths. Neither changes what is installed.
public sealed partial class MainViewModel
{
    /// <summary>
    /// The list starts with the mod that wins every conflict. Only the screen is turned round: the manager keeps getting
    /// the load order, first = loaded first = loses. <see cref="Turned{T}"/> is the one place that converts.
    /// </summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LowestPriorityFirst), nameof(DirectionText), nameof(ListName))]
    private bool _highestPriorityFirst;

    private bool _directionChosen;
    private bool _viewUnsaved, _savingView;
    private Task _settingsTurn = Task.CompletedTask;

    public bool LowestPriorityFirst => !HighestPriorityFirst;
    public string DirectionText => HighestPriorityFirst ? Tr("优先级从高到低") : Tr("优先级从低到高");
    public string ListName => HighestPriorityFirst ? Tr("mod 列表，优先级从高到低，靠上的生效") : Tr("mod 列表，优先级从低到高，靠下的生效");

    public ColumnLayout Columns { get; } = new();

    private string OrderExplanation => HighestPriorityFirst
        ? Tr("列表最下面的最先加载。两个 mod 改了同一个文件时，靠上的生效。")
        : Tr("列表顺序就是加载顺序。两个 mod 改了同一个文件时，靠下的生效。");

    partial void OnHighestPriorityFirstChanged(bool value) => RefreshVisibleRows();

    /// <summary>From the load order to the order on screen, and back again.</summary>
    private List<T> Turned<T>(IEnumerable<T> items)
    {
        var list = items.ToList();
        if (HighestPriorityFirst) list.Reverse();
        return list;
    }

    [RelayCommand]
    private Task ShowHighestFirstAsync() => ShowDirectionAsync(true);

    [RelayCommand]
    private Task ShowLowestFirstAsync() => ShowDirectionAsync(false);

    private Task ShowDirectionAsync(bool highestFirst)
    {
        if (highestFirst == HighestPriorityFirst) return Task.CompletedTask;
        _directionChosen = true;
        HighestPriorityFirst = highestFirst;
        return SaveViewAsync();
    }

    [RelayCommand(CanExecute = nameof(HasOwnWidths))]
    private void ResetColumns()
    {
        Columns.Reset();
        Columns.Settle();
    }

    private bool HasOwnWidths() => Columns.IsCustom;

    private void InitializeView()
    {
        Columns.Changed += ResetColumnsCommand.NotifyCanExecuteChanged;
        Columns.Settled += () => _ = SaveViewAsync();
    }

    /// <summary>Saved choices count until the player makes one here; a state that is still on its way must not undo it.</summary>
    private void SyncView(AppSettings settings)
    {
        Columns.Load(settings.ColumnWidths);
        if (!_directionChosen) HighestPriorityFirst = settings.HighestPriorityFirst;
    }

    /// <summary>
    /// Waits for the end of a long operation: moving the library changes the settings too, and saving the ones from
    /// before would take that back.
    /// </summary>
    private async Task SaveViewAsync()
    {
        _viewUnsaved = true;
        if (_savingView || State is null) return;
        _savingView = true;
        try
        {
            while (_viewUnsaved && !_exclusive && !_disposed)
            {
                _viewUnsaved = false;
                await RunLightAsync(() => ChangeSettingsAsync(s => s with { HighestPriorityFirst = HighestPriorityFirst, ColumnWidths = Columns.ToSettings() }), Tr("没有记住列表的显示方式"));
            }
        }
        finally
        {
            _savingView = false;
        }
    }

    /// <summary>One change after the other, each based on the result of the one before, so that none is lost.</summary>
    private async Task ChangeSettingsAsync(Func<AppSettings, AppSettings> change)
    {
        var before = _settingsTurn;
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _settingsTurn = turn.Task;
        try
        {
            await before;
            if ((_manager.State ?? State) is { } state) await _manager.UpdateSettingsAsync(change(state.Settings));
        }
        finally
        {
            turn.SetResult();
        }
    }
}
