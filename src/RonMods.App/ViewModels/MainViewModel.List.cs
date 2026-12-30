using System.Collections.ObjectModel;
using Avalonia.Controls.Selection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// The list: rows, search and filter, selection, enabling and ordering.
public sealed partial class MainViewModel
{
    private static string OrderBlocked => Tr("正在搜索或筛选，列表不完整，这时不能调整顺序。");

    private readonly Dictionary<Guid, ModRowViewModel> _rowsById = [];
    private readonly Dictionary<Guid, (bool Enabled, long Seq)> _enabledOverrides = [];
    private List<ModRowViewModel> _allRows = [];
    private IReadOnlyList<ModRowViewModel> _selectedRows = [];
    private (List<Guid> Order, long Seq)? _orderOverride;
    private long _seq;
    private bool _syncingRows;
    private int _lightCount;
    private TaskCompletionSource? _lightIdle;
    /// <summary>Panels that were left before their notes were saved. They come back when the row is selected again.</summary>
    private readonly Dictionary<Guid, DetailViewModel> _unsavedNotes = [];

    private FilterOptionViewModel _selectedFilter;

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private bool _isFiltered;
    [ObservableProperty] private bool _canReorder;
    [ObservableProperty] private string _orderHint = string.Empty;
    /// <summary>What narrows the list down at the moment, and how much of it is left.</summary>
    [ObservableProperty] private string _shownText = string.Empty;
    [ObservableProperty] private string _filterButtonTip = string.Empty;

    [ObservableProperty] private int _selectedCount;
    [ObservableProperty] private bool _hasSelection;
    [ObservableProperty] private DetailViewModel? _detail;
    [ObservableProperty] private bool _showDetailSingle;
    [ObservableProperty] private bool _showDetailMulti;
    /// <summary>The panel is there only while something is selected; without it the list has the whole width.</summary>
    [ObservableProperty] private bool _showDetail;
    [ObservableProperty] private string _multiTitle = string.Empty;
    [ObservableProperty] private string _multiInfo = string.Empty;

    /// <summary>
    /// The rows on screen. In load order (the first one is loaded first and loses, the last one wins), or the other way
    /// round with <see cref="HighestPriorityFirst"/>. <see cref="_allRows"/> is always in load order.
    /// </summary>
    public ObservableCollection<ModRowViewModel> Rows { get; } = [];

    /// <summary>Shared with the list control. Owned here so that selection can be kept by mod, not by position.</summary>
    public SelectionModel<ModRowViewModel> Selection { get; }

    public ObservableCollection<FilterOptionViewModel> Filters { get; }

    public FilterOptionViewModel SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            // A list control may report "nothing selected" for a moment; the filter never is nothing.
            if (value is null)
            {
                _post(() =>
                {
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(MarkedFilter));
                });
                return;
            }
            if (!SetProperty(ref _selectedFilter, value)) return;
            OnPropertyChanged(nameof(Filter));
            OnPropertyChanged(nameof(IsFilterChosen));
            RefreshVisibleRows();
        }
    }

    /// <summary>
    /// What the lists of filters mark. "All" is marked only while really all mods are shown, so inside a group or a tag it is
    /// not, and choosing it leaves them. The other filters work within the group and the tags.
    /// </summary>
    public FilterOptionViewModel? MarkedFilter
    {
        get => Filter == ModFilter.All && (SelectedGroup is not null || HasTagFilter) ? null : _selectedFilter;
        set
        {
            if (value is { Filter: ModFilter.All })
            {
                SetSelectedGroup(null);
                DropTagFilter();
            }
            SelectedFilter = value!;
            if (value is not null) RefreshVisibleRows();
        }
    }

    public ModFilter Filter
    {
        get => _selectedFilter.Filter;
        set => SelectedFilter = Filters.FirstOrDefault(f => f.Filter == value) ?? Filters[0];
    }

    public bool IsFilterChosen => Filter != ModFilter.All;

    public IReadOnlyList<ModRowViewModel> SelectedRows => _selectedRows;

    partial void OnSearchTextChanged(string value) => RefreshVisibleRows();

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    /// <summary>Back to the whole list, which is also what makes reordering possible again.</summary>
    [RelayCommand]
    private void ShowAll()
    {
        SetSelectedGroup(null);
        DropTagFilter();
        SearchText = string.Empty;
        Filter = ModFilter.All;
        RefreshVisibleRows();
    }

    // ---- rows -----------------------------------------------------------------------------------------------

    private void SyncRows(ManagerState state)
    {
        // Paks this app did not install take part in conflicts too, but a row only names other mods.
        var foreignWinners = new Dictionary<Guid, List<string>>();
        var foreignLosers = new Dictionary<Guid, List<string>>();
        foreach (var conflict in state.Conflicts.Conflicts)
        {
            if (conflict.Participants.Count < 2) continue;
            var winner = conflict.Participants[^1];
            foreach (var (at, participant) in conflict.Participants.Index())
            {
                if (conflict.IsSameAsWinner(at)) continue;
                if (winner.ModId is null && participant.ModId is { } loser) AddName(foreignWinners, loser, winner.DisplayName);
                if (winner.ModId is { } winning && participant.ModId is null) AddName(foreignLosers, winning, participant.DisplayName);
            }
        }

        var skippedByMod = state.Preview.Skipped.ToLookup(s => s.ModId);
        var stepsByMod = state.Preview.Steps.Where(s => s.ModId is not null || s.ModName is not null).ToLookup(s => s.ModId?.ToString() ?? s.ModName!);

        IEnumerable<ModRow> ordered = state.Mods.OrderBy(m => m.Order);
        if (_orderOverride is { } pending)
        {
            var rank = new Dictionary<Guid, int>();
            for (var i = 0; i < pending.Order.Count; i++) rank[pending.Order[i]] = i;
            ordered = ordered.OrderBy(m => rank.GetValueOrDefault(m.Mod.Id, int.MaxValue));
        }

        var seen = new HashSet<Guid>();
        var all = new List<ModRowViewModel>(state.Mods.Count);
        var canEdit = HasGame && !_exclusive;
        foreach (var row in ordered)
        {
            var id = row.Mod.Id;
            if (!seen.Add(id)) continue;
            if (!_rowsById.TryGetValue(id, out var vm)) _rowsById[id] = vm = new ModRowViewModel(row, RequestEnabled);
            var enabled = _enabledOverrides.TryGetValue(id, out var over) ? over.Enabled : row.Enabled;
            var (text, tip, conflict) = ConflictHint(
                [.. row.OverriddenBy.Union(foreignWinners.GetValueOrDefault(id) ?? [])], [.. row.Overrides.Union(foreignLosers.GetValueOrDefault(id) ?? [])], row.SameAs);
            if (row.CoveredByPatched.Count > 0) (text, tip) = (Trf($"补丁被 {Texts.Names(row.CoveredByPatched)} 盖住"), CoveredPatch(row));
            if (conflict == RowConflict.None && (row.PatchedBy.Count > 0 || row.Patches.Count > 0)) (text, tip) = PatchHint(row);
            var status = HasGame ? StatusOf(row, enabled, stepsByMod) : RowStatus.Unknown;
            var skipped = skippedByMod[id].ToList();
            // Left out on purpose: importing it again, the usual way out of a block, would change nothing.
            var leftOut = status == RowStatus.Blocked && row.Blocked?.Reason == BlockReason.NothingToInstall;
            if (leftOut || (status == RowStatus.Applied && skipped.Count > 0 && row.Mod.InstallFiles.All(f => skipped.Any(s => s.Target == f.Target)))) status = RowStatus.Skipped;
            var reasons = skipped.Select(s => s.Reason);
            if (leftOut && skipped.Count == 0) reasons = [row.Blocked!.Message];
            else reasons = reasons.Concat(Refusals.Remarks(row.Mod));
            vm.Update(row, enabled, status, text, tip, conflict,
                GroupOf(vm)?.Name ?? string.Empty, NexusInfo.MarkOf(row.Mod, state.Updates.GetValueOrDefault(id)), string.Join('\n', reasons.Distinct()), ToolHint(row, state, enabled));
            vm.CanEdit = canEdit;
            all.Add(vm);
        }
        foreach (var gone in _rowsById.Keys.Where(id => !seen.Contains(id)).ToList()) _rowsById.Remove(gone);

        _allRows = all;
        SyncUpdateFilter();
        RefreshVisibleRows();
    }

    /// <summary>What a part of the mod still needs, for the list; one thing at a time, the one that matters most.</summary>
    private static RowHint? ToolHint(ModRow row, ManagerState state, bool enabled)
    {
        if (RonbankInfo.Of(row.Mod, state, enabled) is { Hint.Length: > 0 } sounds) return new(sounds.Hint, sounds.Message);
        return ReShadeInfo.HintOf(row, state, enabled);
    }

    /// <summary>The filter for updates is there only while it would find something.</summary>
    private void SyncUpdateFilter()
    {
        var option = Filters.FirstOrDefault(f => f.Filter == ModFilter.Updates);
        var wanted = _allRows.Any(r => r.HasUpdate);
        if (wanted == option is not null) return;
        if (option is null)
        {
            Filters.Add(new FilterOptionViewModel(ModFilter.Updates, Tr("有更新")));
            return;
        }
        if (ReferenceEquals(_selectedFilter, option))
        {
            _selectedFilter = Filters[0];
            OnPropertyChanged(nameof(SelectedFilter));
            OnPropertyChanged(nameof(MarkedFilter));
            OnPropertyChanged(nameof(Filter));
            OnPropertyChanged(nameof(IsFilterChosen));
        }
        Filters.Remove(option);
    }

    /// <summary>
    /// What the status column says. <paramref name="enabled"/> may be ahead of the row (a click the manager has not
    /// answered yet); then "matches the game" is the opposite of what the row says.
    /// </summary>
    internal static RowStatus StatusOf(ModRow row, bool enabled, ILookup<string, DeployStep> stepsByMod)
    {
        var applied = enabled == row.Enabled ? row.Applied : !row.Applied;
        // Names are not unique; they are only used when a step does not say which mod it belongs to.
        var steps = stepsByMod[row.Mod.Id.ToString()].Concat(stepsByMod[row.Mod.Name]).ToList();
        if (row is { Enabled: true, Blocked: not null })
        {
            // Files may still be there from before the part went missing; switching off then really takes something away.
            return enabled ? RowStatus.Blocked : steps.Any(s => s.Action is DeployAction.Remove or DeployAction.RestoreOriginal) ? RowStatus.WillDisable : RowStatus.Off;
        }
        // Different from the game although nothing will be copied or removed: only the records are out of date.
        if (!applied && enabled == row.Enabled && steps.Count == 0) return RowStatus.WillUpdate;
        if (!enabled) return applied ? RowStatus.Off : RowStatus.WillDisable;
        if (applied) return RowStatus.Applied;
        if (enabled != row.Enabled) return RowStatus.WillEnable;
        // Enabled before and after, yet different from the game: files of it are already there when the pending
        // steps take something of this mod away or rewrite it.
        var touchesExisting = steps.Any(s => s.Action is DeployAction.Remove or DeployAction.Update);
        return touchesExisting ? RowStatus.WillUpdate : RowStatus.WillEnable;
    }

    private static void AddName(Dictionary<Guid, List<string>> map, Guid id, string name)
    {
        if (!map.TryGetValue(id, out var names)) map[id] = names = [];
        if (!names.Contains(name)) names.Add(name);
    }

    private static (string Text, string Tip, RowConflict Conflict) ConflictHint(IReadOnlyList<string> winners, IReadOnlyList<string> losers, IReadOnlyList<string> same)
    {
        if (winners.Count > 0)
        {
            var names = Texts.Names(winners);
            var also = losers.Count > 0 ? Trf($"它自己又覆盖了 {Texts.Names(losers)}。") : string.Empty;
            return (Trf($"被 {names} 覆盖"), Trf($"改了同样的文件，现在生效的是 {names}。{also}选中这一行可以看详情。"), RowConflict.Loses);
        }
        return losers.Count > 0
            ? (Trf($"覆盖了 {Texts.Names(losers)}"), Trf($"和 {Texts.Names(losers)} 改了同样的文件，现在生效的是这个 Mod。选中这一行可以看详情。"), RowConflict.Wins)
            // No conflict, but how the player finds out that a mod is there twice.
            : same.Count > 0
            ? (Trf($"和 {Texts.Names(same)} 内容相同"), Trf($"和 {Texts.Names(same)} 有同样的文件，内容也一样，谁生效都没有区别，不用处理。选中这一行可以看详情。"), RowConflict.None)
            : (string.Empty, string.Empty, RowConflict.None);
    }

    /// <summary>Where to move it depends on which end of the list wins.</summary>
    private string CoveredPatch(ModRow row)
    {
        var names = Texts.Names(row.CoveredByPatched);
        return State?.Settings.HighestPriorityFirst == true
            ? Trf($"“{row.Mod.Name}”是 {names} 的补丁，但优先级更低，两个都改到的内容现在用的不是补丁的。列表里靠上的生效，把补丁移到它上面，就用补丁的。")
            : Trf($"“{row.Mod.Name}”是 {names} 的补丁，但优先级更低，两个都改到的内容现在用的不是补丁的。列表里靠下的生效，把补丁移到它下面，就用补丁的。");
    }

    /// <summary>A patch at work is worth saying but no conflict: no warning, and not in that filter.</summary>
    private static (string Text, string Tip) PatchHint(ModRow row) => row.PatchedBy.Count > 0
        ? (Trf($"有补丁 {Texts.Names(row.PatchedBy)}"), Trf($"{Texts.Names(row.PatchedBy)} 换掉了它的一部分文件。停用补丁就换回原来的。"))
        : (Trf($"是 {Texts.Names(row.Patches)} 的补丁"), Trf($"它换掉了 {Texts.Names(row.Patches)} 里同名的文件。停用它就换回原来的。"));

    private static bool Matches(ModRowViewModel row, ModFilter filter, string search)
    {
        var passes = filter switch
        {
            ModFilter.Enabled => row.IsEnabled,
            ModFilter.Conflicts => row.HasConflict,
            ModFilter.NotApplied => row.IsPending || row.IsBlocked,
            ModFilter.Updates => row.HasUpdate,
            _ => true,
        };
        return passes && (search.Length == 0 || row.SearchText.Contains(search, StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshVisibleRows()
    {
        var search = SearchText.Trim();
        var filter = Filter;
        var target = Turned(_allRows.Where(r => InScope(r) && Matches(r, filter, search)));

        var selected = SelectedIds();
        var anchor = Selection.AnchorIndex >= 0 && Selection.AnchorIndex < Rows.Count ? Rows[Selection.AnchorIndex].Id : (Guid?)null;
        _syncingRows = true;
        try
        {
            ListSync.Apply(Rows, target);
            RestoreSelection(selected, anchor);
        }
        finally
        {
            _syncingRows = false;
        }

        // The number is what a click on the line shows: "all" leaves the group and the tags, the others stay within them.
        foreach (var option in Filters) option.Count = option.Filter == ModFilter.All ? _allRows.Count : _allRows.Count(r => InScope(r) && Matches(r, option.Filter, string.Empty));
        ShowGroupNames();
        CountGroups();
        IsFiltered = search.Length > 0 || filter != ModFilter.All || SelectedGroup is not null || HasTagFilter;
        OnPropertyChanged(nameof(MarkedFilter));
        FilterButtonTip = MarkedFilter is { } marked ? Trf($"筛选：{marked.Label}") : Tr("筛选");
        UpdateOrderHint();
        UpdateShownText(search);
        UpdateContentFlags();
        UpdateStatus();
        UpdateSelectionState();
    }

    // Inside a group every row would carry the same name, and beside the panel the names of the mods need the room.
    private void ShowGroupNames()
    {
        foreach (var row in _allRows) row.ShowGroup = SelectedGroup is null && !ShowDetail && row.GroupName.Length > 0;
    }

    partial void OnShowDetailChanged(bool value) => ShowGroupNames();

    /// <summary>What the group and the tags leave of the list; the filters count within it.</summary>
    private bool InScope(ModRowViewModel row) => InSelectedGroup(row) && HasChosenTags(row);

    private void UpdateOrderHint() => OrderHint = ShowUnreachable ? Tr("现在读不到游戏文件夹，只能查看，不能启用、停用或调整顺序。")
        : !IsFiltered ? OrderExplanation
        : HasTagFilter ? _tagFilter.Count == 1
            ? Trf($"只显示带标签{ChosenTagNames()}的 Mod，这时不能调整顺序。") : Trf($"只显示同时带标签{ChosenTagNames()}的 Mod，这时不能调整顺序。")
        : SelectedGroup is { } group ? Trf($"只显示分组“{group.Name}”里的 Mod，这时不能调整顺序。") : OrderBlocked;

    private void UpdateShownText(string search)
    {
        var parts = new List<string>();
        if (SelectedGroup is { } group) parts.Add(Trf($"分组“{group.Name}”"));
        if (Filter != ModFilter.All) parts.Add($"“{SelectedFilter.Label}”");
        if (search.Length > 0) parts.Add(Trf($"搜索“{search}”"));
        // The number comes first, because a long name is cut off at the end. The tags have a line of their own below.
        ShownText = parts.Count > 0
            ? Trf($"正在只看 {Texts.Count(Rows.Count)} / {Texts.Count(_allRows.Count)} 个：{string.Join(" + ", parts)}")
            : Trf($"正在按标签筛选（{Texts.Count(Rows.Count)} / {Texts.Count(_allRows.Count)} 个）");
        ListSync.Apply(ShownTags, Tags.Where(t => t.IsSelected).ToList());
    }

    // ---- selection ------------------------------------------------------------------------------------------

    private HashSet<Guid> SelectedIds()
    {
        var ids = new HashSet<Guid>();
        foreach (var row in Selection.SelectedItems)
            if (row is not null) ids.Add(row.Id);
        return ids;
    }

    private void RestoreSelection(HashSet<Guid> ids, Guid? anchor)
    {
        var wanted = new List<int>();
        for (var i = 0; i < Rows.Count; i++)
            if (ids.Contains(Rows[i].Id)) wanted.Add(i);

        if (!wanted.SequenceEqual(Selection.SelectedIndexes.Order()))
        {
            using (Selection.BatchUpdate())
            {
                Selection.Clear();
                for (var i = 0; i < wanted.Count; i++)
                {
                    var start = wanted[i];
                    while (i + 1 < wanted.Count && wanted[i + 1] == wanted[i] + 1) i++;
                    Selection.SelectRange(start, wanted[i]);
                }
            }
        }

        if (anchor is not { } anchorId) return;
        var anchorIndex = IndexOfRow(anchorId);
        if (anchorIndex >= 0 && Selection.AnchorIndex != anchorIndex) Selection.AnchorIndex = anchorIndex;
    }

    private int IndexOfRow(Guid id)
    {
        for (var i = 0; i < Rows.Count; i++)
            if (Rows[i].Id == id) return i;
        return -1;
    }

    /// <summary>Makes one row the selection, e.g. when a drag starts on a row that was not selected.</summary>
    public void SelectOnly(ModRowViewModel row)
    {
        var index = Rows.IndexOf(row);
        if (index < 0) return;
        using (Selection.BatchUpdate())
        {
            Selection.Clear();
            Selection.Select(index);
        }
    }

    private readonly Dictionary<Guid, string> _openDocuments = [];

    /// <summary>The panel of the selected mod fills the window, for reading. Ends by itself when that mod is no longer the only one selected.</summary>
    [ObservableProperty] private bool _isDetailFull;

    [RelayCommand]
    private void ToggleDetailFull() => IsDetailFull = !IsDetailFull && ShowDetailSingle;

    /// <summary>Closes the detail panel.</summary>
    [RelayCommand]
    private void ClearSelection() => Selection.Clear();

    private void SelectMods(IReadOnlyCollection<Guid> ids)
    {
        _syncingRows = true;
        try
        {
            RestoreSelection([.. ids], ids.FirstOrDefault());
        }
        finally
        {
            _syncingRows = false;
        }
        UpdateSelectionState();
        if (_selectedRows.Count > 0) BringIntoViewRequested?.Invoke(_selectedRows[0]);
    }

    private void UpdateSelectionState()
    {
        var rows = new List<ModRowViewModel>();
        foreach (var row in Selection.SelectedItems)
            if (row is not null) rows.Add(row);
        _selectedRows = rows;
        SelectedCount = rows.Count;
        HasSelection = rows.Count > 0;

        var previous = Detail;
        if (rows.Count == 1 && State is { } state)
        {
            var row = rows[0];
            var detail = previous?.ModId == row.Id ? previous : _unsavedNotes.GetValueOrDefault(row.Id) ?? new DetailViewModel(row.Id, SaveNotesAsync, MoveBehindAsync, ChooseConfigAsync, id => _manager.ReadDocumentsAsync(id, CancellationToken.None), _openDocuments, PlaceDllsAsync);
            detail.Update(state, row.Row, row.IsEnabled, row.Status, GroupOf(row)?.Name, HighestPriorityFirst);
            Detail = detail;
        }
        else
        {
            Detail = null;
        }
        // Notes typed for the mod that just left the panel are not thrown away.
        if (previous is not null && !ReferenceEquals(previous, Detail) && previous.NotesDirty) _ = SaveLeftNotesAsync(previous);

        ShowDetailSingle = Detail is not null;
        ShowDetailMulti = rows.Count > 1;
        ShowDetail = ShowDetailSingle || ShowDetailMulti;
        if (!ShowDetailSingle) IsDetailFull = false;
        if (rows.Count > 1)
        {
            MultiTitle = Trf($"选中了 {Texts.Count(rows.Count)} 个 Mod");
            MultiInfo = Trf($"共 {Texts.Size(rows.Sum(r => r.Row.Mod.TotalSize))}，其中 {Texts.Count(rows.Count(r => r.IsEnabled))} 个已启用。");
        }
        UpdateCommands();
    }

    // ---- quick changes: shown at once, confirmed by the manager -------------------------------------------------

    /// <summary>
    /// Runs a short manager call without blocking the list. Whatever happens, the screen ends up showing the
    /// manager's state, so a refused change is taken back.
    /// </summary>
    private async Task<bool> RunLightAsync(Func<Task> call, string errorTitle, Action? done = null)
    {
        string? error = null;
        _lightCount++;
        try
        {
            await call();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = Describe(ex);
        }
        finally
        {
            done?.Invoke();
            if (--_lightCount == 0)
            {
                _lightIdle?.TrySetResult();
                _lightIdle = null;
            }
        }
        SyncFromManager();
        if (error is not null) await _shell.ShowErrorAsync(errorTitle, error);
        return error is null;
    }

    /// <summary>Long operations start from a settled state: they wait for quick changes that are still on their way.</summary>
    private Task WaitForLightOpsAsync() =>
        _lightCount == 0 ? Task.CompletedTask : (_lightIdle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    private void RenderOverrides()
    {
        if (State is { } state) SyncRows(state);
    }

    private void RequestEnabled(ModRowViewModel row, bool enabled)
    {
        if (CanEdit) _ = SetEnabledAsync([row.Id], enabled);
    }

    /// <param name="call">What to ask the manager for; the default switches exactly the mods that change.</param>
    private Task SetEnabledAsync(IReadOnlyCollection<Guid> ids, bool enabled, Func<IReadOnlyCollection<Guid>, Task>? call = null)
    {
        var unsure = !enabled ? [] : ids.Select(id => _rowsById.GetValueOrDefault(id)).OfType<ModRowViewModel>().Where(r => !r.IsEnabled && (r.Row.Mod.NeedsTrust || r.Row.Mod.AsksFirst)).ToList();
        return unsure.Count == 0 ? SwitchAsync(ids, enabled, call) : AskAndEnableAsync(ids, unsure, call);
    }

    private Task SwitchAsync(IReadOnlyCollection<Guid> ids, bool enabled, Func<IReadOnlyCollection<Guid>, Task>? call)
    {
        var changing = ids.Where(id => _rowsById.TryGetValue(id, out var row) && row.IsEnabled != enabled).ToList();
        if (changing.Count == 0) return Task.CompletedTask;

        var seq = ++_seq;
        foreach (var id in changing) _enabledOverrides[id] = (enabled, seq);
        RenderOverrides();
        return RunLightAsync(() => call?.Invoke(changing) ?? _manager.SetEnabledAsync(changing, enabled), enabled ? Tr("没有启用成功") : Tr("没有停用成功"), () =>
        {
            // A newer click on the same mod owns the override now and removes it itself.
            foreach (var id in changing)
                if (_enabledOverrides.TryGetValue(id, out var over) && over.Seq == seq) _enabledOverrides.Remove(id);
        });
    }

    private bool CanEnableSelected() => CanEdit && _selectedRows.Any(r => !r.IsEnabled);
    private bool CanDisableSelected() => CanEdit && _selectedRows.Any(r => r.IsEnabled);
    private bool CanChangeSelected() => CanEdit && _selectedRows.Count > 0;

    [RelayCommand(CanExecute = nameof(CanEnableSelected))]
    private Task EnableSelectedAsync() => SetEnabledAsync(_selectedRows.Select(r => r.Id).ToList(), true);

    [RelayCommand(CanExecute = nameof(CanDisableSelected))]
    private Task DisableSelectedAsync() => SetEnabledAsync(_selectedRows.Select(r => r.Id).ToList(), false);

    /// <summary>Space bar: enables everything selected when anything in it is off, otherwise turns all of it off.</summary>
    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private Task ToggleSelectedAsync() => SetEnabledAsync(_selectedRows.Select(r => r.Id).ToList(), _selectedRows.Any(r => !r.IsEnabled));

    // ---- order ----------------------------------------------------------------------------------------------

    private List<Guid> CurrentOrder() => _allRows.Select(r => r.Id).ToList();

    private Task SetOrderAsync(List<Guid> order)
    {
        if (!CanEdit || CurrentOrder().SequenceEqual(order)) return Task.CompletedTask;
        var seq = ++_seq;
        _orderOverride = (order, seq);
        RenderOverrides();
        return RunLightAsync(() => _manager.SetOrderAsync(order), Tr("没有调整成功"), () =>
        {
            if (_orderOverride?.Seq == seq) _orderOverride = null;
        });
    }

    /// <summary>"Up", "top" and a gap between two rows mean what the player sees; the result is a load order again.</summary>
    private List<Guid> MovedOnScreen(Func<IReadOnlyList<Guid>, List<Guid>> move) => Turned(move(Turned(CurrentOrder())));

    private Task MoveSelectedAsync(Func<IReadOnlyList<Guid>, IReadOnlySet<Guid>, List<Guid>> move)
    {
        if (!CanReorder || _selectedRows.Count == 0) return Task.CompletedTask;
        var first = _selectedRows[0];
        var task = SetOrderAsync(MovedOnScreen(order => move(order, SelectedIds())));
        BringIntoViewRequested?.Invoke(first);
        return task;
    }

    private bool CanMoveUp()
    {
        if (!CanReorder || _selectedRows.Count == 0) return false;
        var selected = _selectedRows.ToHashSet();
        for (var i = 1; i < Rows.Count; i++)
            if (selected.Contains(Rows[i]) && !selected.Contains(Rows[i - 1])) return true;
        return false;
    }

    private bool CanMoveDown()
    {
        if (!CanReorder || _selectedRows.Count == 0) return false;
        var selected = _selectedRows.ToHashSet();
        for (var i = 0; i < Rows.Count - 1; i++)
            if (selected.Contains(Rows[i]) && !selected.Contains(Rows[i + 1])) return true;
        return false;
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private Task MoveUpAsync() => MoveSelectedAsync(OrderMoves.Up);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private Task MoveDownAsync() => MoveSelectedAsync(OrderMoves.Down);

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private Task MoveToTopAsync() => MoveSelectedAsync(OrderMoves.ToTop);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private Task MoveToBottomAsync() => MoveSelectedAsync(OrderMoves.ToBottom);

    /// <summary>Drop of the selected rows into the gap before row <paramref name="insertIndex"/> (Count = after the last row).</summary>
    public Task MoveSelectionToAsync(int insertIndex)
    {
        if (!CanReorder || _selectedRows.Count == 0) return Task.CompletedTask;
        return SetOrderAsync(MovedOnScreen(order => OrderMoves.To(order, SelectedIds(), insertIndex)));
    }

    private async Task ChooseConfigAsync(Guid mod, string choice, IReadOnlyCollection<string> options, Action settled)
    {
        // A dll that was not picked on import was not asked about then, see ModSource.Untrusted.
        var asks = State?.Mods.FirstOrDefault(r => r.Mod.Id == mod)?.Mod is { NeedsTrust: false } now
            && now.With(new Dictionary<string, IReadOnlySet<string>> { [choice] = options.ToHashSet() }) is { NeedsTrust: true } ? now : null;
        if (asks is not null)
        {
            var picked = string.Join(Tr("、"), asks.Choices.First(c => c.Id == choice).Options.Where(o => !o.Picked && options.Contains(o.Id)).Select(o => $"“{o.Title}”"));
            bool? trusted = null;
            await ExclusiveAsync(async () => trusted = await _shell.ConfirmWithOptionAsync(Tr("信任这个来源吗？"),
                Trf($"“{asks.Name}”的{picked}会把 dll 放在游戏程序旁边，游戏每次启动都会运行里面的代码。你还没有确认过信任它的来源。"), Tr("使用"), destructive: false,
                Tr("我信任它的来源"), Tr("管理器没有核对过里面的代码。不勾选就保持原来的选择。")));
            if (trusted != true)
            {
                settled();
                // Back to what is really in use.
                UpdateSelectionState();
                if (trusted == false) ResultText = Trf($"没有勾选信任，所以“{asks.Name}”保持原来的选择。");
                return;
            }
        }
        // Settings of a map project that were not picked before. An answer to another question does not count for them.
        var before = State?.Mods.FirstOrDefault(r => r.Mod.Id == mod)?.Mod;
        var brings = before is { IsMapProject: false } && before.With(new Dictionary<string, IReadOnlySet<string>> { [choice] = options.ToHashSet() }).IsMapProject
            && (!before.IsSettled || before.CanPlaceDlls || Refusals.LeftOut(before.Files) is not null);
        if (brings)
        {
            var agreed = false;
            await ExclusiveAsync(async () => agreed = await _shell.ConfirmAsync(Tr("启用前先看一下"),
                Trf($"“{before!.Name}”是做地图用的工程文件，这个选项里的游戏配置文件（ini）装进去可能影响游戏。要用吗？"), Tr("使用"), destructive: true));
            if (!agreed)
            {
                settled();
                UpdateSelectionState();
                return;
            }
        }
        await RunLightAsync(async () =>
        {
            if (asks is not null) await _manager.TrustAsync([mod]);
            await _manager.ChooseConfigAsync(mod, choice, options);
            if (brings) await _manager.SettleAsync([mod], before!.HasPlacedDlls);
        }, Tr("没有切换成功"), settled);
    }

    /// <summary>
    /// "Make this one win": loads a mod directly after the one that beats it, whichever way round the list is shown.
    /// Allowed while the list is filtered, because the target is named and nothing depends on rows the player cannot see.
    /// </summary>
    private Task MoveBehindAsync(Guid mod, Guid winner) => SetOrderAsync(OrderMoves.Below(CurrentOrder(), mod, winner));

    /// <summary>
    /// Also while a long operation runs, because the notes box may lose focus to exactly that; the manager queues the
    /// call. A mod that was removed meanwhile has no notes to keep.
    /// </summary>
    private Task<bool> SaveNotesAsync(Guid mod, string? notes) =>
        _rowsById.ContainsKey(mod) ? RunLightAsync(() => _manager.SetNotesAsync(mod, notes), Tr("备注没有保存成功")) : Task.FromResult(true);

    private async Task<bool> SaveLeftNotesAsync(DetailViewModel detail)
    {
        _unsavedNotes[detail.ModId] = detail;
        var saved = await detail.SaveNotesAsync();
        if (saved) _unsavedNotes.Remove(detail.ModId);
        return saved;
    }

    private List<DetailViewModel> DirtyNotes() =>
        _unsavedNotes.Values.Append(Detail).OfType<DetailViewModel>().Where(d => d.NotesDirty).Distinct().ToList();
}
