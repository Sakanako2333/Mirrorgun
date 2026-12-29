using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    // Only touched from inside a queued operation.
    private bool _groupsLoaded;

    /// <summary>Groups are a convenience: whatever is wrong with them must not keep the mods from working.</summary>
    private void LoadGroups(List<string> notices)
    {
        _groupsLoaded = false;
        try
        {
            groups.Load(store.Mods.Select(m => m.Id).ToHashSet());
            _groupsLoaded = true;
            notices.AddRange(groups.LoadWarnings);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            notices.Add(Trf($"没能读取分组，所以暂时看不到分组，Mod 本身不受影响：{ex.Message}"));
        }
    }

    private void RequireGroups()
    {
        if (_groupsLoaded) return;
        var problems = new List<string>();
        LoadGroups(problems);
        if (!_groupsLoaded) throw new ManagerException(problems[0]);
    }

    private IReadOnlyList<GroupRow> BuildGroups(Dictionary<Guid, ModPackage> mods, Profile active)
    {
        if (!_groupsLoaded) return [];
        return groups.Groups.Select(g =>
        {
            var members = g.ModIds.Where(mods.ContainsKey).ToArray();
            var on = members.Count(active.Enabled.Contains);
            var state = members.Length == 0 ? GroupSwitch.Empty : on == 0 ? GroupSwitch.Off : on == members.Length ? GroupSwitch.On : GroupSwitch.Partial;
            return new GroupRow(members.Length == g.ModIds.Count ? g : g with { ModIds = members }, state, on);
        }).ToArray();
    }

    private ModGroup FindGroup(Guid id)
    {
        RequireGroups();
        return groups.Groups.FirstOrDefault(g => g.Id == id) ?? throw new ManagerException(Tr("找不到这个分组，它可能已经被删除。什么都没有改动。"));
    }

    private void RequireKnown(IReadOnlyCollection<Guid> modIds)
    {
        var known = store.Mods.Select(m => m.Id).ToHashSet();
        if (modIds.Any(id => !known.Contains(id))) throw new ManagerException(Tr("选中的 Mod 里有已经被删除的，什么都没有改动。请在刷新后的列表里重新选择。"));
    }

    /// <summary>The mod is already gone from the library, so a problem with the groups must not make the removal look failed.</summary>
    private void ForgetInGroups(Guid modId, List<string> notices)
    {
        if (!_groupsLoaded) return;
        try
        {
            groups.RemoveMods([modId]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Reading again drops the unknown id from memory; the next save drops it from disk.
            LoadGroups(notices);
        }
    }

    // The group store changes its memory only after the file is saved, so none of these needs op.Mutated.

    public Task<ModGroup> CreateGroupAsync(string name, IReadOnlyList<Guid> modIds) => Enqueue(Tr("新建分组"), CancellationToken.None, _ =>
    {
        RequireGroups();
        RequireKnown(modIds);
        return Task.FromResult(groups.Create(name, modIds));
    });

    public Task RenameGroupAsync(Guid groupId, string name) => Enqueue(Tr("重命名分组"), _ => groups.Rename(FindGroup(groupId).Id, name));

    public Task DeleteGroupAsync(Guid groupId) => Enqueue(Tr("删除分组"), _ => groups.Delete(FindGroup(groupId).Id));

    public Task AddToGroupAsync(Guid groupId, IReadOnlyCollection<Guid> modIds) => Enqueue(Tr("加入分组"), _ =>
    {
        var group = FindGroup(groupId);
        RequireKnown(modIds);
        groups.AddMods(group.Id, modIds);
    });

    public Task RemoveFromGroupAsync(IReadOnlyCollection<Guid> modIds) => Enqueue(Tr("移出分组"), _ =>
    {
        RequireGroups();
        groups.RemoveMods(modIds);
    });

    public Task SetGroupEnabledAsync(Guid groupId, bool enabled) => Enqueue(enabled ? Tr("启用分组") : Tr("停用分组"), op =>
    {
        var group = FindGroup(groupId);
        var profile = Normalize(store.ActiveProfile, store.Mods);
        var set = profile.Enabled.ToHashSet();
        if (enabled) RequireAgreed(group.ModIds);
        if (enabled) set.UnionWith(group.ModIds.Where(profile.Order.Contains)); else set.ExceptWith(group.ModIds);
        if (set.SetEquals(profile.Enabled)) return;
        op.Mutated = true;
        store.SaveProfile(profile with { Enabled = set });
    });
}
