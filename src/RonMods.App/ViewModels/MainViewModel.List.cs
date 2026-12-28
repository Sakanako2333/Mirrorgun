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

    [ObservableProperty] private int _selectedCount;
    [ObservableProperty] private bool _hasSelection;
    [ObservableProperty] private DetailViewModel? _detail;
    [ObservableProperty] private bool _showDetailSingle;
    [ObservableProperty] private bool _showDetailMulti;
    [ObservableProperty] private bool _showDetailEmpty = true;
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
                _post(() => OnPropertyChanged());
                return;
            }
            if (!SetProperty(ref _selectedFilter, value)) return;
            OnPropertyChanged(nameof(Filter));
            RefreshVisibleRows();
        }
    }

    public ModFilter Filter
    {
        get => _selectedFilter.Filter;
        set => SelectedFilter = Filters.FirstOrDefault(f => f.Filter == value) ?? Filters[0];
    }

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
        _sharedState = UsingVortex ? ProjectVortex(state) : null;
        state = _sharedState ?? state;
        SyncGroups(state);
        SyncTags(state);
        // Paks this app did not install take part in conflicts too, but a row only names other mods.
        var foreignWinners = new Dictionary<Guid, List<string>>();
        var foreignLosers = new Dictionary<Guid, List<string>>();
        foreach (var conflict in state.Conflicts.Conflicts)
        {
            if (conflict.Participants.Count < 2) continue;
            var winner = conflict.Participants[^1];
            foreach (var participant in conflict.Participants)
            {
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
                [.. row.OverriddenBy, .. foreignWinners.GetValueOrDefault(id) ?? []], [.. row.Overrides, .. foreignLosers.GetValueOrDefault(id) ?? []]);
            if (conflict == RowConflict.None && (row.PatchedBy.Count > 0 || row.Patches.Count > 0)) (text, tip) = PatchHint(row);
            var status = HasGame && !UsingVortex ? StatusOf(row, enabled, stepsByMod) : RowStatus.Unknown;
            var skipped = skippedByMod[id].ToList();
            // Left out on purpose: importing it again, the usual way out of a block, would change nothing.
            var leftOut = status == RowStatus.Blocked && row.Blocked?.Reason == BlockReason.NothingToInstall;
            if (leftOut || (status == RowStatus.Applied && skipped.Count > 0 && row.Mod.InstallFiles.All(f => skipped.Any(s => s.Target == f.Target)))) status = RowStatus.Skipped;
            vm.Update(row, enabled, status, text, tip, conflict,
                GroupOf(vm)?.Name ?? string.Empty, NexusInfo.MarkOf(row.Mod, state.Updates.GetValueOrDefault(id)), string.Join('\n', skipped.Select(s => s.Reason).Distinct()), UsingVortex ? null : ToolHint(row, state, enabled));
            if (UsingVortex) vm.ShowVortex(_external.GetValueOrDefault(id));
            vm.CanEdit = UsingVortex ? CanChangeVortex : canEdit;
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
            OnPropertyChanged(nameof(Filter));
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

    private static (string Text, string Tip, RowConflict Conflict) ConflictHint(IReadOnlyList<string> winners, IReadOnlyList<string> losers)
    {
        if (winners.Count > 0)
        {
            var names = Texts.Names(winners);
            var also = losers.Count > 0 ? Trf($"它自己又覆盖了 {Texts.Names(losers)}。") : string.Empty;
            return (Trf($"被 {names} 覆盖"), Trf($"改了同样的文件，现在生效的是 {names}。{also}选中这一行可以看详情。"), RowConflict.Loses);
        }
        return losers.Count > 0
            ? (Trf($"覆盖了 {Texts.Names(losers)}"), Trf($"和 {Texts.Names(losers)} 改了同样的文件，现在生效的是这个 mod。选中这一行可以看详情。"), RowConflict.Wins)
            : (string.Empty, string.Empty, RowConflict.None);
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
            ModFilter.Disabled => !row.IsEnabled,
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

        foreach (var option in Filters) option.Count = _allRows.Count(r => InScope(r) && Matches(r, option.Filter, string.Empty));
        // Inside a group every row would carry the same name.
        foreach (var row in _allRows) row.ShowGroup = SelectedGroup is null && row.GroupName.Length > 0;
        IsFiltered = search.Length > 0 || filter != ModFilter.All || SelectedGroup is not null || HasTagFilter;
        UpdateOrderHint();
        UpdateContentFlags();
        UpdateStatus();
        UpdateSelectionState();
    }

    /// <summary>What the group and the tags leave of the list; the filters count within it.</summary>
    private bool InScope(ModRowViewModel row) => InSelectedGroup(row) && HasChosenTags(row);

    private void UpdateOrderHint() => OrderHint = UsingVortex ? VortexHint : ShowUnreachable ? Tr("现在读不到游戏文件夹，只能查看，不能启用、停用或调整顺序。")
        : !IsFiltered ? OrderExplanation
        : HasTagFilter ? _tagFilter.Count == 1
            ? Trf($"只显示带标签{ChosenTagNames()}的 mod，这时不能调整顺序。") : Trf($"只显示同时带标签{ChosenTagNames()}的 mod，这时不能调整顺序。")
        : SelectedGroup is { } group ? Trf($"只显示分组“{group.Name}”里的 mod，这时不能调整顺序。") : OrderBlocked;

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
            var detail = previous?.ModId == row.Id ? previous : _unsavedNotes.GetValueOrDefault(row.Id) ?? new DetailViewModel(row.Id, SaveNotesAsync, MoveBehindAsync);
            detail.Update(_sharedState ?? state, row.Row, row.IsEnabled, row.Status, GroupOf(row)?.Name, HighestPriorityFirst);
            if (UsingVortex)
                detail.UpdateShared(row.Row.Mod, _external.GetValueOrDefault(row.Id), _externalUpdates.GetValueOrDefault(row.Id),
                    id => !IsFiltered && _external.GetValueOrDefault(id)?.Sortable == true);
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
        ShowDetailEmpty = !ShowDetailSingle && !ShowDetailMulti;
        if (rows.Count > 1)
        {
            MultiTitle = Trf($"选中了 {Texts.Count(rows.Count)} 个 mod");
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
        if (CanEdit || CanChangeVortex) _ = SetEnabledAsync([row.Id], enabled);
    }

    /// <param name="call">What to ask the manager for; the default switches exactly the mods that change.</param>
    private Task SetEnabledAsync(IReadOnlyCollection<Guid> ids, bool enabled, Func<IReadOnlyCollection<Guid>, Task>? call = null)
    {
        var changing = ids.Where(id => _rowsById.TryGetValue(id, out var row) && row.IsEnabled != enabled).ToList();
        if (changing.Count == 0) return Task.CompletedTask;

        if (UsingVortex) return ChangeVortexEnabledAsync(changing, enabled);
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

    private bool CanEnableSelected() => (CanEdit || CanChangeVortex) && _selectedRows.Any(r => !r.IsEnabled);
    private bool CanDisableSelected() => (CanEdit || CanChangeVortex) && _selectedRows.Any(r => r.IsEnabled);
    private bool CanChangeSelected() => CanManage && _selectedRows.Count > 0;

    [RelayCommand(CanExecute = nameof(CanEnableSelected))]
    private Task EnableSelectedAsync() => SetEnabledAsync(_selectedRows.Select(r => r.Id).ToList(), true);

    [RelayCommand(CanExecute = nameof(CanDisableSelected))]
    private Task DisableSelectedAsync() => SetEnabledAsync(_selectedRows.Select(r => r.Id).ToList(), false);

    /// <summary>Space bar: enables everything selected when anything in it is off, otherwise turns all of it off.</summary>
    private bool CanToggleRows() => CanChangeSelected() || (CanChangeVortex && _selectedRows.Count > 0);

    [RelayCommand(CanExecute = nameof(CanToggleRows))]
    private Task ToggleSelectedAsync() => SetEnabledAsync(_selectedRows.Select(r => r.Id).ToList(), _selectedRows.Any(r => !r.IsEnabled));

    // ---- order ----------------------------------------------------------------------------------------------

    private List<Guid> CurrentOrder() => _allRows.Select(r => r.Id).ToList();

    private Task SetOrderAsync(List<Guid> order)
    {
        if (UsingVortex)
        {
            if (!CanReorder || _snapshot == null) return Task.CompletedTask;
            var previous = _snapshot.Mods.Where(m => m.Sortable).Select(m => m.Id).ToArray();
            var next = order.Select(id => _external.GetValueOrDefault(id)).Where(m => m?.Sortable == true).Select(m => m!.Id).ToArray();
            if (previous.SequenceEqual(next)) return Task.CompletedTask;
            return ExclusiveAsync(() => VortexOperationAsync(async profile =>
                _snapshot = await Vortex!.OrderAsync(profile, previous, next)));
        }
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
        if (!CanMoveSelection) return Task.CompletedTask;
        var first = _selectedRows[0];
        var task = SetOrderAsync(MovedOnScreen(order => move(order, SelectedIds())));
        BringIntoViewRequested?.Invoke(first);
        return task;
    }

    private bool Sortable(ModRowViewModel row) => !UsingVortex || _external.GetValueOrDefault(row.Id)?.Sortable == true;
    internal bool CanMoveSelection => CanReorder && _selectedRows.Count > 0 && _selectedRows.All(Sortable);

    private bool CanMoveUp()
    {
        if (!CanMoveSelection) return false;
        var selected = _selectedRows.ToHashSet();
        for (var i = 1; i < Rows.Count; i++)
            if (selected.Contains(Rows[i]) && Sortable(Rows[i - 1]) && !selected.Contains(Rows[i - 1])) return true;
        return false;
    }

    private bool CanMoveDown()
    {
        if (!CanMoveSelection) return false;
        var selected = _selectedRows.ToHashSet();
        for (var i = 0; i < Rows.Count - 1; i++)
            if (selected.Contains(Rows[i]) && Sortable(Rows[i + 1]) && !selected.Contains(Rows[i + 1])) return true;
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
        if (!CanMoveSelection) return Task.CompletedTask;
        return SetOrderAsync(MovedOnScreen(order => OrderMoves.To(order, SelectedIds(), insertIndex)));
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
        _rowsById.ContainsKey(mod) ? RunLightAsync(() => _external.ContainsKey(mod) ? EditVortexAsync(mod, "notes", notes ?? "") : _manager.SetNotesAsync(mod, notes), Tr("备注没有保存成功")) : Task.FromResult(true);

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
