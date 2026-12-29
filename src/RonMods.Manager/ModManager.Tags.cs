using RonMods.Contracts;

namespace RonMods.Manager;

// Tags are words the player finds mods by. They live in the library entry of each mod, and nothing here looks at the game folder.
public sealed partial class ModManager
{
    public Task AddTagAsync(IReadOnlyCollection<Guid> modIds, string tag) => Enqueue(Tr("加标签"), op =>
    {
        var wanted = CleanTag(tag);
        RequireKnown(modIds);
        var written = store.Mods.SelectMany(m => m.Tags).FirstOrDefault(t => ModTags.Comparer.Equals(t, wanted)) ?? wanted;
        var targets = store.Mods.Where(m => modIds.Contains(m.Id) && !HasTag(m, written)).ToArray();
        if (targets.FirstOrDefault(m => m.Tags.Count >= ModTags.MaxPerMod) is { } full)
            throw new ManagerException(Trf($"“{full.Name}”已经有 {ModTags.MaxPerMod} 个标签，不能再加了。标签都没有改动，请先去掉几个。"));
        SaveTags(op, targets, m => [.. m.Tags, written]);
    });

    public Task RemoveTagAsync(IReadOnlyCollection<Guid> modIds, string tag) => Enqueue(Tr("去掉标签"), op =>
    {
        RequireKnown(modIds);
        SaveTags(op, store.Mods.Where(m => modIds.Contains(m.Id) && HasTag(m, tag)).ToArray(), m => Without(m, tag));
    });

    public Task RenameTagAsync(string tag, string name) => Enqueue(Tr("重命名标签"), op =>
    {
        var wanted = CleanTag(name);
        var targets = store.Mods.Where(m => HasTag(m, tag)).ToArray();
        if (targets.Length == 0) throw new ManagerException(Tr("没有 Mod 带这个标签了，什么都没有改动。"));
        // Another tag of that name keeps its spelling; for the same tag a change of case is what was asked for.
        if (!ModTags.Comparer.Equals(tag, wanted))
            wanted = store.Mods.SelectMany(m => m.Tags).FirstOrDefault(t => ModTags.Comparer.Equals(t, wanted)) ?? wanted;
        SaveTags(op, targets, m => [.. m.Tags.Select(t => ModTags.Comparer.Equals(t, tag) ? wanted : t).Distinct(ModTags.Comparer)]);
    });

    public Task DeleteTagAsync(string tag) => Enqueue(Tr("删除标签"), op =>
        SaveTags(op, store.Mods.Where(m => HasTag(m, tag)).ToArray(), m => Without(m, tag)));

    private static bool HasTag(ModPackage mod, string tag) => mod.Tags.Contains(tag, ModTags.Comparer);

    private static IReadOnlyList<string> Without(ModPackage mod, string tag) => [.. mod.Tags.Where(t => !ModTags.Comparer.Equals(t, tag))];

    private static string CleanTag(string? text) => ModTags.Clean(text)
        ?? throw new ManagerException(string.IsNullOrWhiteSpace(text) ? Tr("标签不能为空，什么都没有改动。") : Trf($"标签太长了，最多 {ModTags.MaxLength} 个字，什么都没有改动。"));

    /// <summary>One mod after the other, because that is what the store can do; so it has to be said when it stops half way.</summary>
    private void SaveTags(Op op, IReadOnlyList<ModPackage> mods, Func<ModPackage, IReadOnlyList<string>> change)
    {
        for (var i = 0; i < mods.Count; i++)
        {
            var tags = change(mods[i]);
            if (tags.SequenceEqual(mods[i].Tags, StringComparer.Ordinal)) continue;
            op.Mutated = true;
            try
            {
                store.UpdateMod(mods[i] with { Tags = tags });
            }
            catch (Exception ex) when (i > 0 && ex is not OperationCanceledException)
            {
                throw new ManagerException(Trf($"只改了前 {i} 个 Mod 的标签，其余 {mods.Count - i} 个没有改：{Translate(ex, Tr("保存标签")).Message}"), ex);
            }
        }
    }
}
