using RonMods.Contracts;

namespace RonMods.Paks;

/// <summary>
/// Turns the enabled mods, in load order, into the files to install. Every mod with paks gets a numbered folder
/// below ~mods; the numbers rise with the load order. LogicMods paks are found by their file name, so they keep it
/// and cannot be ordered. Script files go where the UE4SS in use looks for them. A mod with a file that cannot be placed
/// is refused as a whole and the others are planned without it. Throws <see cref="InvalidOperationException"/> with a
/// message for the user only when the numbers run out.
/// </summary>
public sealed class LoadOrderPlanner : ILoadOrderPlanner
{
    public LoadOrderPlanner(IPakPriority priority)
    {
        ArgumentNullException.ThrowIfNull(priority);
        EnsureLaterFolderWins(priority);
    }

    public LoadOrderPlan Plan(IReadOnlyList<ModPackage> enabledInOrder, Func<ModPackage, ModFile, string> sourcePath) =>
        Plan(enabledInOrder, sourcePath, Ue4ssLayout.New);

    public LoadOrderPlan Plan(IReadOnlyList<ModPackage> enabledInOrder, Func<ModPackage, ModFile, string> sourcePath, Ue4ssLayout layout) =>
        Plan(enabledInOrder, sourcePath, layout, SlotPins.None);

    public LoadOrderPlan Plan(IReadOnlyList<ModPackage> enabledInOrder, Func<ModPackage, ModFile, string> sourcePath, Ue4ssLayout layout, SlotPins pins)
    {
        ArgumentNullException.ThrowIfNull(pins);
        ArgumentNullException.ThrowIfNull(enabledInOrder);
        ArgumentNullException.ThrowIfNull(sourcePath);

        var all = new List<DesiredFile>();
        var refused = new List<RefusedMod>();
        // Counts up; a mod that keeps a number out of this order does not change it.
        var last = ManagedPakLayout.FirstSlot - 1;
        var frozen = pins.Slots.Where(p => pins.Frozen.Contains(p.Key)).Select(p => p.Value).ToHashSet();
        foreach (var mod in enabledInOrder)
        {
            var hasSlot = false;
            var slot = 0;
            var versions = mod.Choices.Count == 0 ? null : ModVersions.InUse(mod);
            var own = new List<DesiredFile>();
            string? problem = null;
            foreach (var file in mod.InstallFiles)
            {
                // UE4SS itself is never installed from a mod; the manager adds the library's own copy.
                if (file.Kind == FileKind.Ue4ssCore) continue;
                var target = file.Target!;
                if (file.Kind == FileKind.Pak)
                {
                    if (!hasSlot)
                    {
                        hasSlot = true;
                        if (pins.Slots.TryGetValue(mod.Id, out var pinned) && pinned > last) slot = last = pinned;
                        else if (pinned > 0 && pins.Frozen.Contains(mod.Id)) slot = pinned;
                        else
                        {
                            do last++;
                            while (frozen.Contains(last));
                            slot = last;
                        }
                        if (slot > ManagedPakLayout.LastSlot) throw new InvalidOperationException(PlannerMessages.TooManyMods(ManagedPakLayout.LastSlot)).ForPlayer();
                    }

                    // Asked for after the number is taken: a refused mod keeps it, so the folders of the others stay as they are.
                    if (PakTarget(mod, file, slot, out problem) is not { } numbered) break;
                    target = numbered;
                }
                else if (file.Kind == FileKind.Ue4ssMod) target = Ue4ssPaths.ToLayout(target, layout);
                own.Add(new DesiredFile(mod.Id, mod.Name, sourcePath(mod, file), target, file.Kind, file.Size)
                {
                    Version = versions is { Count: > 0 } && ModVersions.FolderOf(mod, file) is { } folder ? versions.GetValueOrDefault(folder) : null,
                });
            }

            if (problem is not null)
            {
                refused.Add(new RefusedMod(mod.Id, problem));
                continue;
            }
            all.AddRange(own);
        }

        // The last file in load order that wants a target gets it. Mods that cannot share a script folder never come here together.
        var winners = new Dictionary<string, int>(all.Count, StringComparer.Ordinal);
        for (var i = 0; i < all.Count; i++) winners[all[i].Target.Key] = i;

        var files = new List<DesiredFile>(winners.Count);
        var overridden = new List<DesiredFile>(all.Count - winners.Count);
        for (var i = 0; i < all.Count; i++)
        {
            var file = all[i];
            (winners[file.Target.Key] == i ? files : overridden).Add(file);
        }

        return new LoadOrderPlan(files, overridden) { All = all, Refused = refused };
    }

    private static InstallTarget? PakTarget(ModPackage mod, ModFile file, int slot, out string? problem)
    {
        problem = null;
        var rest = ManagedPakLayout.RestOfTarget(file.Target!);
        if (rest is null)
        {
            problem = PlannerMessages.PakOutsideManagedFolder(file.Target!.RelativePath);
            return null;
        }
        // The folder name becomes one path segment. Anything else would move the paks out of the mod's folder or
        // change how the folders sort.
        if (!SafePath.TryNormalize(mod.FolderName, out var folder, out _) || folder != mod.FolderName || folder.Contains('/'))
        {
            problem = PlannerMessages.BadFolderName(mod.FolderName);
            return null;
        }
        return InstallTarget.Create(TargetRoot.Game, ManagedPakLayout.PathFor(slot, folder, rest));
    }

    /// <summary>
    /// The numbering is only right for a priority model in which, among otherwise equal paks, the one in the
    /// higher-numbered folder wins. Checked once against the model actually in use, so a change there cannot
    /// silently turn the user's load order upside down.
    /// </summary>
    private static void EnsureLaterFolderWins(IPakPriority priority)
    {
        var info = new PakInfo(string.Empty, PakReadStatus.Ok, 0, string.Empty, [], null);
        var earlier = new MountedPak(null, "earlier", ManagedPakLayout.PathFor(ManagedPakLayout.FirstSlot, "z", "z.pak"), info);
        var later = new MountedPak(null, "later", ManagedPakLayout.PathFor(ManagedPakLayout.LastSlot, "a", "a.pak"), info);
        var sorted = priority.Sort([later, earlier]);
        if (sorted.Count != 2 || !ReferenceEquals(sorted[1], later))
            throw new ArgumentException("The priority model does not let the higher-numbered ~mods folder win, so numbered folders cannot express the load order.", nameof(priority));
    }
}

internal static class PlannerMessages
{
    private static string NotInstalled => Tr("所以整个 mod 都没有装进游戏。");

    public static string TooManyMods(int limit) =>
        Trf($"同时启用的 pak 类 mod 超过了 {limit} 个，无法继续编号。游戏目录没有被改动。请停用一部分 mod 后再应用。");

    public static string PakOutsideManagedFolder(string path) =>
        Trf($"这个 mod 里的 pak 没有被安排在 mod 专用文件夹下（{path}），管理器无法为它排序，{NotInstalled}请找到原来的压缩包，重新导入一次。");

    public static string BadFolderName(string folderName) =>
        Trf($"这个 mod 在库里的文件夹名“{folderName}”不能用作游戏目录里的文件夹名，{NotInstalled}请删除它，再用原来的压缩包重新导入。");
}
