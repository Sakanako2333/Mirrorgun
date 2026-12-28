using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// Tags: words for finding mods. They only narrow the list down; groups are what switches and exports.
public sealed partial class MainViewModel
{
    private readonly Dictionary<string, TagViewModel> _tagsByName = new(ModTags.Comparer);
    /// <summary>A mod is shown when it has all of them.</summary>
    private readonly HashSet<string> _tagFilter = new(ModTags.Comparer);
    /// <summary>Some mod had all the chosen tags when last looked.</summary>
    private bool _tagFilterFits;
    private (string From, string To)? _renamingTag;

    [ObservableProperty] private bool _hasTags;
    [ObservableProperty] private bool _hasTagFilter;
    [ObservableProperty] private string _tagButtonText = string.Empty;
    [ObservableProperty] private string _tagButtonTip = string.Empty;

    /// <summary>Every tag that some mod has, by name.</summary>
    public ObservableCollection<TagViewModel> Tags { get; } = [];

    /// <summary>Raised when something was picked in the tag list that makes the list itself pointless to keep open.</summary>
    public event Action? CloseTagListRequested;

    /// <summary>Null = no mod in the selection has it, false = some have.</summary>
    public bool? SelectionHas(TagViewModel tag)
    {
        var having = _selectedRows.Count(r => HasTag(r, tag.Name));
        return having == 0 ? null : having == _selectedRows.Count;
    }

    private static bool HasTag(ModRowViewModel row, string tag) => row.Row.Mod.Tags.Contains(tag, ModTags.Comparer);

    private bool HasChosenTags(ModRowViewModel row) => _tagFilter.Count == 0 || HasAll(row.Row.Mod, _tagFilter);

    private static bool HasAll(ModPackage mod, IEnumerable<string> tags) => tags.All(t => mod.Tags.Contains(t, ModTags.Comparer));

    private void SyncTags(ManagerState state)
    {
        var counts = new Dictionary<string, int>(ModTags.Comparer);
        foreach (var tag in state.Mods.SelectMany(m => m.Mod.Tags)) counts[tag] = counts.GetValueOrDefault(tag) + 1;

        foreach (var (name, count) in counts)
        {
            if (!_tagsByName.TryGetValue(name, out var vm)) _tagsByName[name] = vm = new TagViewModel(name, ToggleTagFilter, RenameTagCommand, DeleteTagCommand);
            vm.Update(name, count);
        }
        foreach (var gone in _tagsByName.Keys.Where(t => !counts.ContainsKey(t)).ToList()) _tagsByName.Remove(gone);
        ListSync.Apply(Tags, _tagsByName.Values.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
        HasTags = Tags.Count > 0;

        // A tag that is being renamed takes its place in the filter along; one that no mod has any more leaves it.
        if (_renamingTag is { } renaming && counts.ContainsKey(renaming.To) && !counts.ContainsKey(renaming.From) && _tagFilter.Remove(renaming.From)) _tagFilter.Add(renaming.To);
        _tagFilter.RemoveWhere(t => !counts.ContainsKey(t));
        // The last mod that had all of them lost one: an empty list would only look as if the mods were gone. A choice
        // that never fitted any mod stays, because then the player has just read why the list is empty.
        var fits = state.Mods.Any(m => HasAll(m.Mod, _tagFilter));
        if (_tagFilterFits && !fits) _tagFilter.Clear();
        ShowTagFilter(fits);
    }

    private void ShowTagFilter(bool fits)
    {
        _tagFilterFits = _tagFilter.Count > 0 && fits;
        foreach (var tag in Tags) tag.IsSelected = _tagFilter.Contains(tag.Name);
        HasTagFilter = _tagFilter.Count > 0;
        TagButtonText = HasTagFilter ? string.Join(" + ", ChosenTags()) : HasTags ? Trf($"标签 {Texts.Count(Tags.Count)}") : Tr("标签");
        TagButtonTip = HasTagFilter ? Trf($"正在看带标签{ChosenTagNames()}的 mod") : HasTags ? Tr("按标签找 mod") : Tr("给 mod 加上标签，以后可以按标签找");
    }

    private IEnumerable<string> ChosenTags() => Tags.Where(t => _tagFilter.Contains(t.Name)).Select(t => t.Name);

    private string ChosenTagNames() => string.Join(Tr("、"), ChosenTags().Select(t => $"“{t}”"));

    /// <summary>Adds the tag to the ones a mod must have, or takes it out again. The list of tags stays open for the next one.</summary>
    public void ToggleTagFilter(TagViewModel tag)
    {
        if (!_tagFilter.Remove(tag.Name)) _tagFilter.Add(tag.Name);
        ShowTagFilter(_allRows.Any(HasChosenTags));
        RefreshVisibleRows();
    }

    [RelayCommand]
    private void ClearTagFilter()
    {
        DropTagFilter();
        RefreshVisibleRows();
        CloseTagListRequested?.Invoke();
    }

    private void DropTagFilter()
    {
        _tagFilter.Clear();
        ShowTagFilter(false);
    }

    private static string? ValidateTag(string text) => string.IsNullOrWhiteSpace(text) ? Tr("标签不能为空。")
        : ModTags.Clean(text) is null ? Trf($"标签太长了，最多 {ModTags.MaxLength} 个字。") : null;

    /// <summary>Asks for a word and puts it on the selected mods. A tag that exists already is simply used.</summary>
    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private Task NewTagAsync()
    {
        CloseTagListRequested?.Invoke();
        return ExclusiveAsync(async () =>
        {
            var rows = _selectedRows.ToList();
            if (rows.Count == 0) return;
            var label = rows.Count == 1 ? Trf($"给“{rows[0].Name}”加的标签") : Trf($"给选中的 {Texts.Count(rows.Count)} 个 mod 加的标签");
            if (await _shell.PromptAsync(Tr("新建标签"), label, string.Empty, Tr("加上"), ValidateTag) is not { } text || ModTags.Clean(text) is not { } tag) return;
            if (await GuardAsync(Tr("没有加上标签"), () => UsingVortex ? _catalog!.AddTagAsync(rows.Select(r => r.Id).ToList(), tag) : _manager.AddTagAsync(rows.Select(r => r.Id).ToList(), tag))) ResultText = SaidTagged(rows, tag);
        });
    }

    /// <summary>From the menu: on all selected mods, or off when all of them have it.</summary>
    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private async Task ToggleTagAsync(TagViewModel? tag)
    {
        if (tag is null) return;
        if (SelectionHas(tag) == true)
        {
            await RemoveTagAsync(tag.Name);
            return;
        }
        var (rows, name) = (_selectedRows.Where(r => !HasTag(r, tag.Name)).ToList(), tag.Name);
        if (rows.Count > 0 && await RunLightAsync(() => UsingVortex ? _catalog!.AddTagAsync(rows.Select(r => r.Id).ToList(), name) : _manager.AddTagAsync(rows.Select(r => r.Id).ToList(), name), Tr("没有加上标签"))) ResultText = SaidTagged(rows, name);
    }

    [RelayCommand(CanExecute = nameof(CanChangeSelected))]
    private async Task RemoveTagAsync(string? tag)
    {
        if (tag is null) return;
        var rows = _selectedRows.Where(r => HasTag(r, tag)).ToList();
        if (rows.Count > 0 && await RunLightAsync(() => UsingVortex ? _catalog!.RemoveTagAsync(rows.Select(r => r.Id).ToList(), tag) : _manager.RemoveTagAsync(rows.Select(r => r.Id).ToList(), tag), Tr("没有去掉标签")))
            ResultText = rows.Count == 1 ? Trf($"已从“{rows[0].Name}”去掉标签“{tag}”。") : Trf($"已从 {Texts.Count(rows.Count)} 个 mod 去掉标签“{tag}”。");
    }

    private static string SaidTagged(List<ModRowViewModel> rows, string tag) =>
        rows.Count == 1 ? Trf($"已给“{rows[0].Name}”加上标签“{tag}”。") : Trf($"已给 {Texts.Count(rows.Count)} 个 mod 加上标签“{tag}”。");

    private bool CanChangeTag(TagViewModel? tag) => CanManage;

    [RelayCommand(CanExecute = nameof(CanChangeTag))]
    private Task RenameTagAsync(TagViewModel? tag)
    {
        if (tag is null) return Task.CompletedTask;
        CloseTagListRequested?.Invoke();
        return ExclusiveAsync(async () =>
        {
            var old = tag.Name;
            var text = await _shell.PromptAsync(Tr("重命名标签"), Trf($"{Texts.Count(tag.Count)} 个 mod 带着它。标签名称"), old, Tr("重命名"), ValidateTag);
            if (ModTags.Clean(text) is not { } name || name == old) return;
            if (!ModTags.Comparer.Equals(name, old) && _tagsByName.TryGetValue(name, out var other))
            {
                var message = Trf($"已经有标签“{other.Name}”了。把“{old}”合并进去吗？\n带“{old}”的 mod 都会改成带“{other.Name}”，合并后分不开。");
                if (!await _shell.ConfirmAsync(Tr("合并标签"), message, Tr("合并"), destructive: false)) return;
            }
            _renamingTag = (old, name);
            try { await GuardAsync(Tr("没有重命名成功"), () => UsingVortex ? _catalog!.RenameTagAsync(old, name) : _manager.RenameTagAsync(old, name)); }
            finally { _renamingTag = null; }
        });
    }

    [RelayCommand(CanExecute = nameof(CanChangeTag))]
    private Task DeleteTagAsync(TagViewModel? tag)
    {
        if (tag is null) return Task.CompletedTask;
        CloseTagListRequested?.Invoke();
        return ExclusiveAsync(async () =>
        {
            var name = tag.Name;
            var message = Trf($"删除标签“{name}”？\n会从 {Texts.Count(tag.Count)} 个 mod 上去掉它。mod 不会被删除，启用状态、顺序和分组也不变。");
            if (!await _shell.ConfirmAsync(Tr("删除标签"), message, Tr("删除"), destructive: true)) return;
            if (await GuardAsync(Tr("没有删除成功"), () => UsingVortex ? _catalog!.DeleteTagAsync(name) : _manager.DeleteTagAsync(name))) ResultText = Trf($"已删除标签“{name}”，mod 都还在。");
        });
    }

    private void NotifyTagCommands()
    {
        NewTagCommand.NotifyCanExecuteChanged();
        ToggleTagCommand.NotifyCanExecuteChanged();
        RemoveTagCommand.NotifyCanExecuteChanged();
        RenameTagCommand.NotifyCanExecuteChanged();
        DeleteTagCommand.NotifyCanExecuteChanged();
    }
}
