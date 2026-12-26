using RonMods.Contracts;

namespace RonMods.Paks;

/// <summary>
/// Ranks paks the way Unreal Engine 5.3 does for paks it finds at startup: first by read order (folder plus
/// "_P" patch level), then by path, where the alphabetically later path wins.
/// </summary>
public sealed class PakPriority : IPakPriority
{
    public IReadOnlyList<MountedPak> Sort(IEnumerable<MountedPak> paks)
    {
        ArgumentNullException.ThrowIfNull(paks);
        var ranked = new List<Ranked>();
        foreach (var pak in paks)
        {
            var path = UnrealPakOrder.EnginePath(pak.GameRelativePath);
            ranked.Add(new Ranked(pak, UnrealPakOrder.ReadOrder(path), path, ranked.Count));
        }

        ranked.Sort(static (a, b) =>
        {
            var byOrder = a.ReadOrder.CompareTo(b.ReadOrder);
            if (byOrder != 0) return byOrder;
            var byPath = UnrealPakOrder.ComparePaths(a.Path, b.Path);
            // Two entries for one path cannot both exist on disk; keep the caller's order for them.
            return byPath != 0 ? byPath : a.Index.CompareTo(b.Index);
        });

        var result = new MountedPak[ranked.Count];
        for (var i = 0; i < result.Length; i++) result[i] = ranked[i].Pak;
        return result;
    }

    private readonly record struct Ranked(MountedPak Pak, uint ReadOrder, string Path, int Index);
}
