using RonMods.Contracts;

namespace RonMods.App.Demo;

public sealed partial class DemoManager
{
    private Task ChangeTagsAsync(Func<ModPackage, bool> which, Func<IReadOnlyList<string>, IEnumerable<string>> change) => RunAsync(_options.QuickDelay, default, () =>
    {
        foreach (var mod in _mods.Values.Where(which).ToList())
            _mods[mod.Id] = mod with { Tags = [.. change(mod.Tags).Distinct(ModTags.Comparer)] };
    });

    /// <summary>As some mod has it already, or as typed.</summary>
    private string Written(string tag) => _mods.Values.SelectMany(m => m.Tags).FirstOrDefault(t => ModTags.Comparer.Equals(t, tag)) ?? tag;

    public Task AddTagAsync(IReadOnlyCollection<Guid> modIds, string tag) => ChangeTagsAsync(m => modIds.Contains(m.Id), tags => [.. tags, Written(ModTags.Clean(tag)!)]);

    public Task RemoveTagAsync(IReadOnlyCollection<Guid> modIds, string tag) => ChangeTagsAsync(m => modIds.Contains(m.Id), tags => tags.Where(t => !ModTags.Comparer.Equals(t, tag)));

    public Task RenameTagAsync(string tag, string name)
    {
        var to = ModTags.Comparer.Equals(tag, name) ? name : Written(ModTags.Clean(name)!);
        return ChangeTagsAsync(m => m.Tags.Contains(tag, ModTags.Comparer), tags => tags.Select(t => ModTags.Comparer.Equals(t, tag) ? to : t));
    }

    public Task DeleteTagAsync(string tag) => ChangeTagsAsync(m => m.Tags.Contains(tag, ModTags.Comparer), tags => tags.Where(t => !ModTags.Comparer.Equals(t, tag)));
}
