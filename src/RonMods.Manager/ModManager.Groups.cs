using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    // Only touched from inside a queued operation.
    private bool _groupsLoaded;

    /// <summary>Mods whose library files are being read outside the queue, with the number of readers. Lock before use.</summary>
    private readonly Dictionary<Guid, int> _exporting = [];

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
            notices.Add(Trf($"没能读取分组，所以暂时看不到分组，mod 本身不受影响：{ex.Message}"));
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
        if (modIds.Any(id => !known.Contains(id))) throw new ManagerException(Tr("选中的 mod 里有已经被删除的，什么都没有改动。请在刷新后的列表里重新选择。"));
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
        if (enabled) set.UnionWith(group.ModIds.Where(profile.Order.Contains)); else set.ExceptWith(group.ModIds);
        if (set.SetEquals(profile.Enabled)) return;
        op.Mutated = true;
        store.SaveProfile(profile with { Enabled = set });
    });

    // ---- export ----

    private void RequireNotExporting(ModPackage mod, string action)
    {
        lock (_exporting)
            if (_exporting.ContainsKey(mod.Id))
                throw new ManagerException(Trf($"“{mod.Name}”正在导出，现在不能{action}。什么都没有改动，请等导出完成或取消导出后再试。"));
    }

    private sealed record ExportJob(string GroupName, IReadOnlyList<ModPackage> Mods, IReadOnlyDictionary<(Guid, string), string> Paths, string? BuildId);

    /// <summary>
    /// Copying gigabytes would hold up the queue, so only the preparation runs in it. Meanwhile everything except
    /// removing or updating an exported mod is harmless: other operations only read the library files.
    /// </summary>
    public async Task ExportGroupAsync(Guid groupId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var job = await Enqueue(Tr("导出分组"), ct, _ =>
        {
            if (string.IsNullOrWhiteSpace(destination)) throw new ManagerException(Tr("没有选择导出的位置，没有生成文件。"));
            RequireLibrary();
            var group = FindGroup(groupId);
            var members = group.ModIds.ToHashSet();
            var byId = store.Mods.ToDictionary(m => m.Id);
            var mods = Normalize(store.ActiveProfile, store.Mods).Order.Where(members.Contains).Select(id => byId[id]).ToArray();
            if (mods.Length == 0) throw new ManagerException(Trf($"分组“{group.Name}”里没有 mod，没有生成文件。请先把 mod 加入分组。"));
            var hollow = mods.Where(m => !m.InstallFiles.Any() || m.Ue4ss is { NeedsReimport: true }).Select(m => $"“{m.Name}”").ToArray();
            if (hollow.Length > 0)
                throw new ManagerException(Trf($"这些 mod 的文件不在 mod 库里，或者不完整，不能导出：{string.Join(Tr("、"), hollow)}。没有生成文件。请先把它们移出分组，或者重新导入后再试。"));
            var paths = new Dictionary<(Guid, string), string>();
            foreach (var mod in mods)
                foreach (var file in mod.Files) paths[(mod.Id, file.LibraryPath)] = store.GetSourcePath(mod, file);
            // Last, so that nothing can fail between taking the mods and handing the job over.
            lock (_exporting)
                foreach (var mod in mods) _exporting[mod.Id] = _exporting.GetValueOrDefault(mod.Id) + 1;
            return Task.FromResult(new ExportJob(group.Name, mods, paths, _game?.BuildId));
        }, publish: false).ConfigureAwait(false);
        try
        {
            await Outside(Tr("导出分组"), ct, async () =>
            {
                await packs.ExportAsync(job.GroupName, job.Mods, (mod, file) => job.Paths[(mod.Id, file.LibraryPath)], job.BuildId, destination, progress, ct).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);
        }
        finally
        {
            lock (_exporting)
                foreach (var mod in job.Mods)
                    if (--_exporting[mod.Id] == 0) _exporting.Remove(mod.Id);
        }
    }
}
