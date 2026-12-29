using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>
    /// Up to 1.3.5 a patch with files of the same names as its mod's counted wherever it was in the list. Now the order decides, as for
    /// everything else. For those who come from such a version the patches that were below their mods, and worked, are put above them. Once:
    /// from then on the order is the player's alone.
    /// </summary>
    private void PutPatchesAboveOnce(Op op)
    {
        if (store.Settings.PatchesFollowOrder) return;
        Guard(op.Notices, Tr("调整补丁的优先级"), () =>
        {
            var mods = store.Mods.ToDictionary(m => m.Id);
            var moved = new List<(string Patch, string Profile)>();
            foreach (var profile in store.Profiles.ToArray())
            {
                var enabled = profile.Order.Where(id => profile.Enabled.Contains(id) && mods.ContainsKey(id)).Select(id => mods[id].With(profile.Choices.GetValueOrDefault(id))).ToArray();
                var below = PatchedPaks.BelowTheirMods(enabled, mods.GetValueOrDefault);
                if (below.Count == 0) continue;
                var order = profile.Order.ToList();
                // From the highest down, so that several patches for one mod stay in the order they have.
                foreach (var patch in below.GroupBy(b => b.Patch).OrderByDescending(g => order.IndexOf(g.Key)).ToList())
                {
                    order.Remove(patch.Key);
                    order.Insert(patch.Max(b => order.IndexOf(b.Mod)) + 1, patch.Key);
                    moved.Add((mods[patch.Key].Name, profile.Name));
                }
                store.SaveProfile(profile with { Order = order });
                op.Mutated = true;
            }
            store.SaveSettings(store.Settings with { PatchesFollowOrder = true });
            if (moved.Count > 0)
            {
                var names = string.Join(Tr("、"), moved.Select(m => store.Profiles.Count > 1 ? Trf($"“{m.Patch}”（方案“{m.Profile}”）") : Trf($"“{m.Patch}”")));
                op.Notices.Add(Trf($"从这一版起，补丁和别的 Mod 一样看优先级。为了保持原来的效果，已经把这些补丁的优先级调到它们的原 Mod 之上：{names}。只调整这一次，以后按你排的顺序来。"));
            }
            return (string?)null;
        });
    }
}
