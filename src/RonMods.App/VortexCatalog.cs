using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.App;

// Vortex categories are single-valued and cannot represent Mirrorgun's switches and tags.
internal sealed class VortexCatalog
{
    private sealed record Data(List<ModGroup> Groups, Dictionary<Guid, IReadOnlyList<string>> Tags);
    private Data _data;
    private readonly string _path;
    internal bool Damaged { get; }
    internal IReadOnlyList<ModGroup> Groups => _data.Groups;
    internal IReadOnlyList<string> Tags(ModPackage mod) => _data.Tags.GetValueOrDefault(mod.Id, mod.Tags);

    internal VortexCatalog(string path, ManagerState state)
    {
        _path = path;
        _data = new(state.Groups.Select(g => g.Group).ToList(), state.Mods.ToDictionary(m => m.Mod.Id, m => m.Mod.Tags));
        try
        {
            if (!File.Exists(path)) return;
            var saved = JsonSerializer.Deserialize<Data>(File.ReadAllText(path));
            if (saved?.Groups == null || saved.Tags == null || saved.Groups.Any(g => g?.ModIds == null || g.Name == null)
                || saved.Tags.Values.Any(tags => tags == null || tags.Any(t => t == null))) throw new JsonException();
            foreach (var pair in _data.Tags) saved.Tags.TryAdd(pair.Key, pair.Value);
            _data = saved;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { Damaged = true; }
    }

    private Task Change(Action<Data> edit)
    {
        if (Damaged) throw new ManagerException(Tr("无法读取兼容模式的分组和标签，已保留原文件。"));
        Data next = new([.. _data.Groups], new(_data.Tags));
        edit(next);
        var temp = _path + "." + Guid.NewGuid() + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(next));
            File.Move(temp, _path, true);
            _data = next;
        }
        finally { File.Delete(temp); }
        return Task.CompletedTask;
    }

    private static void Move(Data data, Guid? target, IReadOnlyCollection<Guid> ids)
    {
        for (var i = 0; i < data.Groups.Count; i++)
        {
            var group = data.Groups[i];
            var members = group.ModIds.Except(ids).ToList();
            if (group.Id == target) members.AddRange(ids);
            data.Groups[i] = group with { ModIds = members };
        }
    }

    internal Task CreateGroupAsync(string name, IReadOnlyList<Guid> ids) => Change(data =>
    {
        Move(data, null, ids);
        data.Groups.Add(new(Guid.NewGuid(), name, ids));
    });
    internal Task AddToGroupAsync(Guid id, IReadOnlyCollection<Guid> ids) => Change(data => Move(data, id, ids));
    internal Task RemoveFromGroupAsync(IReadOnlyCollection<Guid> ids) => Change(data => Move(data, null, ids));
    internal Task RenameGroupAsync(Guid id, string name) => Change(data =>
    {
        var i = data.Groups.FindIndex(g => g.Id == id);
        data.Groups[i] = data.Groups[i] with { Name = name };
    });
    internal Task DeleteGroupAsync(Guid id) => Change(data => data.Groups.RemoveAll(g => g.Id == id));

    internal Task AddTagAsync(List<Guid> ids, string name) => Change(data =>
    {
        foreach (var id in ids)
        {
            var tags = (data.Tags.GetValueOrDefault(id) ?? []).Append(name).Distinct(ModTags.Comparer).ToArray();
            if (tags.Length > ModTags.MaxPerMod) throw new ManagerException(Trf($"每个 mod 最多添加 {ModTags.MaxPerMod} 个标签。"));
            data.Tags[id] = tags;
        }
    });
    internal Task RemoveTagAsync(List<Guid> ids, string tag) => ReplaceTag(ids, tag, null);
    internal Task RenameTagAsync(string tag, string name) => ReplaceTag(_data.Tags.Keys, tag, name);
    internal Task DeleteTagAsync(string tag) => ReplaceTag(_data.Tags.Keys, tag, null);
    private Task ReplaceTag(IEnumerable<Guid> ids, string tag, string? name) => Change(data =>
    {
        foreach (var id in ids)
            data.Tags[id] = (data.Tags.GetValueOrDefault(id) ?? []).Select(t => ModTags.Comparer.Equals(t, tag) ? name : t)
                .OfType<string>().Distinct(ModTags.Comparer).ToArray();
    });
}
