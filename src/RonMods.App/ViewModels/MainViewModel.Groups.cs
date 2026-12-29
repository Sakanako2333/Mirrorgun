using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// Groups: mods that are switched together. A group narrows the list down like a filter does; it never changes the
// order of the list, because that is the load order.
public sealed partial class MainViewModel
{
    // For names that are typed here. The store takes longer ones, so that older groups and files of others keep theirs.
    // 30 Chinese characters or 60 Latin letters.
    private const int MaxGroupNameWidth = 60;
    public const string PackExtension = ".ronpack";

    private readonly Dictionary<Guid, GroupViewModel> _groupsById = [];
    private readonly Dictionary<Guid, GroupViewModel> _groupByMod = [];

    [ObservableProperty] private bool _hasGroups;
    [ObservableProperty] private GroupViewModel? _selectedGroup;
    [ObservableProperty] private string _groupButtonTip = string.Empty;

    public ObservableCollection<GroupViewModel> Groups { get; } = [];

    /// <summary>Raised when something was picked in the group list that makes the list itself pointless to keep open.</summary>
    public event Action? CloseGroupListRequested;

    public GroupViewModel? GroupOf(ModRowViewModel row) => _groupByMod.GetValueOrDefault(row.Id);

    private void SyncGroups(ManagerState state)
    {
        _groupByMod.Clear();
        var target = new List<GroupViewModel>(state.Groups.Count);
        foreach (var row in state.Groups)
        {
            var group = row.Group;
            if (!_groupsById.TryGetValue(group.Id, out var vm))
                _groupsById[group.Id] = vm = new GroupViewModel(group, ToggleGroupAsync, ToggleGroupFilter, RenameGroupAsync, ExportGroupAsync, DissolveGroupAsync);
            vm.Update(group);
            if (target.Contains(vm)) continue;
            target.Add(vm);
            foreach (var id in group.ModIds) _groupByMod.TryAdd(id, vm);
        }
        foreach (var gone in _groupsById.Keys.Where(id => target.All(g => g.Id != id)).ToList()) _groupsById.Remove(gone);
        ListSync.Apply(Groups, target);
        HasGroups = target.Count > 0;
        if (SelectedGroup is { } selected && !target.Contains(selected)) SetSelectedGroup(null);
        UpdateGroupButton();
    }

    private void CountGroups()
    {
        if (Groups.Count == 0) return;
        var members = _allRows.Where(r => _groupByMod.ContainsKey(r.Id)).ToLookup(r => _groupByMod[r.Id]);
        var canEdit = HasGame && !_exclusive;
        foreach (var group in Groups) group.Count(members[group].ToList(), canEdit);
    }

    private void UpdateGroupButton() =>
        GroupButtonTip = SelectedGroup is { } shown ? Trf($"正在看分组“{shown.Name}”") : Tr("分组：整组启用或停用，也可以只看一个分组");

    private void SetSelectedGroup(GroupViewModel? group)
    {
        if (SelectedGroup is { } old) old.IsSelected = false;
        SelectedGroup = group;
        if (group is not null) group.IsSelected = true;
        UpdateGroupButton();
    }

    private bool InSelectedGroup(ModRowViewModel row) => SelectedGroup is null || ReferenceEquals(GroupOf(row), SelectedGroup);

    /// <summary>Shows only this group; picking the one that is shown already goes back to all mods.</summary>
    public void ToggleGroupFilter(GroupViewModel group)
    {
        SetSelectedGroup(ReferenceEquals(SelectedGroup, group) ? null : group);
        RefreshVisibleRows();
        CloseGroupListRequested?.Invoke();
    }

    private Task ToggleGroupAsync(GroupViewModel group)
    {
        if (!CanEdit) return Task.CompletedTask;
        var enable = group.Switch != GroupSwitch.On;
        return SetEnabledAsync(group.Members.Select(m => m.Id).ToList(), enable, _ => _manager.SetGroupEnabledAsync(group.Id, enable));
    }

    private string? ValidateGroupName(string text, Guid? renaming)
    {
        var name = text.Trim();
        if (name.Length == 0) return Tr("分组名称不能为空。");
        if (NameWidth.Of(name) > MaxGroupNameWidth) return Trf($"分组名称太长了，最多 {MaxGroupNameWidth / 2} 个汉字，或 {MaxGroupNameWidth} 个英文字母。");
        if (name.Any(char.IsControl)) return Tr("分组名称里有不能显示的字符，请删掉。");
        return Groups.Any(g => g.Id != renaming && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)) ? Tr("已经有同名的分组了，换一个名称。") : null;
    }

    private string FreeGroupName(string wanted)
    {
        wanted = new string(wanted.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (wanted.Length == 0) wanted = Tr("新分组");
        if (NameWidth.Of(wanted) > MaxGroupNameWidth) wanted = NameWidth.Cut(wanted, MaxGroupNameWidth - 5).TrimEnd();
        var name = wanted;
        for (var i = 2; ValidateGroupName(name, null) is not null && i < 1000; i++) name = $"{NameWidth.Cut(wanted, MaxGroupNameWidth - 5).TrimEnd()} {i}";
        return name;
    }

    /// <summary>Makes a group of the selected mods.</summary>
    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private Task NewGroupAsync()
    {
        CloseGroupListRequested?.Invoke();
        return ExclusiveAsync(async () =>
        {
            var ids = _selectedRows.Select(r => r.Id).ToList();
            if (ids.Count == 0) return;
            var moved = CountMoved(ids, null);
            var name = await _shell.PromptAsync(Tr("新建分组"), Trf($"把选中的 {Texts.Count(ids.Count)} 个 Mod 编成一组，分组名称"), FreeGroupName(HasTagFilter ? string.Join(" ", ChosenTags()) : Tr("新分组")), Tr("新建"), text => ValidateGroupName(text, null));
            if (name is null) return;
            if (await GuardAsync(Tr("没有建成分组"), () => _manager.CreateGroupAsync(name.Trim(), ids)))
                ResultText = Trf($"已建好分组“{name.Trim()}”，点左边的“分组”图标，可以一起启用或停用。{moved}");
        });
    }

    /// <summary>Adds the selected mods; a mod is in one group at most, so it leaves the one it was in.</summary>
    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private async Task AddToGroupAsync(GroupViewModel? group)
    {
        if (group is null) return;
        var ids = _selectedRows.Where(r => !ReferenceEquals(GroupOf(r), group)).Select(r => r.Id).ToList();
        if (ids.Count == 0) return;
        var moved = CountMoved(ids, group);
        if (await RunLightAsync(() => _manager.AddToGroupAsync(group.Id, ids), Tr("没有加入分组")))
            ResultText = Trf($"已把 {Texts.Count(ids.Count)} 个 Mod 加入分组“{group.Name}”。{moved}");
    }

    private string CountMoved(IEnumerable<Guid> ids, GroupViewModel? target)
    {
        var moved = ids.Count(id => _groupByMod.TryGetValue(id, out var old) && !ReferenceEquals(old, target));
        return moved > 0 ? Trf($"其中 {Texts.Count(moved)} 个是从别的分组移过来的。") : string.Empty;
    }

    private bool CanRemoveFromGroup() => CanEdit && _selectedRows.Any(r => _groupByMod.ContainsKey(r.Id));

    [RelayCommand(CanExecute = nameof(CanRemoveFromGroup))]
    private async Task RemoveFromGroupAsync()
    {
        var ids = _selectedRows.Where(r => _groupByMod.ContainsKey(r.Id)).Select(r => r.Id).ToList();
        if (ids.Count > 0 && await RunLightAsync(() => _manager.RemoveFromGroupAsync(ids), Tr("没有移出分组")))
            ResultText = Trf($"已把 {Texts.Count(ids.Count)} 个 Mod 移出分组。Mod 都还在，启用状态没有变。");
    }

    private Task RenameGroupAsync(GroupViewModel group)
    {
        CloseGroupListRequested?.Invoke();
        return ExclusiveAsync(async () =>
        {
            var name = await _shell.PromptAsync(Tr("重命名分组"), Tr("分组名称"), group.Name, Tr("重命名"), text => ValidateGroupName(text, group.Id));
            if (name is null || name.Trim() == group.Name) return;
            await GuardAsync(Tr("没有重命名成功"), () => _manager.RenameGroupAsync(group.Id, name.Trim()));
        });
    }

    private Task DissolveGroupAsync(GroupViewModel group)
    {
        CloseGroupListRequested?.Invoke();
        return ExclusiveAsync(async () =>
        {
            var message = Trf($"解散分组“{group.Name}”？\n里面的 Mod 都会保留，启用状态和顺序也不变，只是不再编在一起。");
            if (!await _shell.ConfirmAsync(Tr("解散分组"), message, Tr("解散"), destructive: true)) return;
            var name = group.Name;
            if (await GuardAsync(Tr("没有解散成功"), () => _manager.DeleteGroupAsync(group.Id))) ResultText = Trf($"已解散分组“{name}”，Mod 都还在。");
        });
    }

    private Task ExportGroupAsync(GroupViewModel group)
    {
        CloseGroupListRequested?.Invoke();
        return ExclusiveAsync(async () =>
        {
            var members = group.Members;
            if (members.Count == 0) return;
            var message = Trf($"把“{group.Name}”的 {Texts.Count(members.Count)} 个 Mod（共 {Texts.Size(members.Sum(m => m.Row.Mod.TotalSize))}）存成一个文件，只有本管理器能导入。\n" +
                $"发给别人之前，请先确认 Mod 作者允许转发。");
            var scripts = members.Count(m => m.Row.Mod.Ue4ss is { Folders.Count: > 0 });
            if (scripts > 0) message += Trf($"\n其中 {Texts.Count(scripts)} 个含脚本。不会带上 UE4SS 和你改过的脚本设置，对方要自己准备 UE4SS。");
            var dlls = members.Count(m => m.Row.Mod.HasGameDll);
            if (dlls > 0) message += Trf($"\n其中 {Texts.Count(dlls)} 个带有放在游戏程序旁边的 dll。对方要用 Mirrorgun 1.3.5 或更新的版本才能导入。");
            if (await ConfirmExportAsync(Tr("导出分组"), message) is not { } withNotes) return;
            var path = await _shell.PickPackDestinationAsync(PackFileName(group.Name));
            if (path is null) return;
            if (await RunBusyAsync(Trf($"正在导出 {group.Name}"), Tr("没有导出成功"), cancellable: true, (progress, ct) => _manager.ExportGroupAsync(group.Id, path, progress, ct, withNotes)))
                ResultText = Trf($"已导出分组“{group.Name}”：{path}");
        });
    }

    /// <summary>A group may be called anything, a Windows file may not.</summary>
    internal static string PackFileName(string groupName)
    {
        var name = new string(groupName.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        return (SafePath.TryNormalize(name, out var safe, out _) ? safe : Tr("分组")) + PackExtension;
    }
}
