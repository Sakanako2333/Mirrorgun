using System.Collections.Concurrent;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>What the player says about mods with a dll, and mods that cannot be in the game together.</summary>
public sealed partial class ModManager
{
    public Task TrustAsync(IReadOnlyCollection<Guid> modIds) => Enqueue(Tr("信任 Mod"), op =>
    {
        RequireLibrary();
        op.Mutated = true;
        Trust(modIds);
    });

    private void Trust(IReadOnlyCollection<Guid> modIds)
    {
        foreach (var mod in store.Mods.Where(m => m.Source.Untrusted && modIds.Contains(m.Id)).ToArray())
            store.UpdateMod(mod with { Source = mod.Source with { Untrusted = false } });
    }

    public Task SettleAsync(IReadOnlyCollection<Guid> modIds, bool placeDlls) => Enqueue(Tr("记住怎么装 dll"), op =>
    {
        RequireLibrary();
        op.Mutated = true;
        var off = new HashSet<Guid>();
        foreach (var mod in store.Mods.Where(m => modIds.Contains(m.Id)).ToArray())
        {
            var answered = mod.WithDlls(placeDlls);
            if (answered.WaitsForPlace) off.Add(mod.Id);
            store.UpdateMod(answered with { IsSettled = !answered.WaitsForPlace });
        }
        // In other profiles it stays ticked and is blocked, see BlockOfPlace: whoever says the place later has it back there.
        if (store.ActiveProfile.Enabled.Overlaps(off)) store.SaveProfile(store.ActiveProfile with { Enabled = store.ActiveProfile.Enabled.Except(off).ToHashSet() });
    });

    /// <summary>For everything that switches mods on: what the player has to say first was said.</summary>
    private void RequireAgreed(IEnumerable<Guid> toEnable)
    {
        var ids = toEnable.Except(store.ActiveProfile.Enabled).ToHashSet();
        foreach (var mod in Library(store.ActiveProfile).Where(m => ids.Contains(m.Id)))
        {
            if (mod.AsksFirst) throw new ManagerException(Trf($"“{mod.Name}”里有要先问你的文件，还没有回答。什么都没有改动。"));
            if (mod.NeedsTrust) throw new ManagerException(Trf($"“{mod.Name}”带有 dll，还没有确认信任它的来源。什么都没有改动。"));
        }
    }

    /// <summary>
    /// After an update the player is asked again only when there is something new to ask. The same dll goes where they put the old one, and
    /// whether they trust the page it comes from is settled too.
    /// </summary>
    private static bool KeepsAnswer(ModPackage before, ModPackage after)
    {
        static HashSet<string> Asked(ModPackage mod) => [.. mod.Files.Where(f => f.Refused is { OnlyAPart: false }).Select(f => $"{Path.GetFileName(f.LibraryPath).ToLowerInvariant()}|{f.Refused!.Reason}|{f.AskedPlace is not null}")];
        return before.IsSettled && Asked(after).IsSubsetOf(Asked(before)) && (before.IsMapProject || !after.IsMapProject);
    }

    // ---- mods that cannot be in the game together ----

    private readonly ConcurrentDictionary<(string, long, long, string, long, long), bool> _sameFiles = new();

    /// <summary>Asked with every new state, and a LogicMods pak can be big.</summary>
    private bool SameLibraryFile((ModPackage Mod, ModFile File) loser, (ModPackage Mod, ModFile File) winner)
    {
        var (a, b) = (store.GetSourcePath(loser.Mod, loser.File), store.GetSourcePath(winner.Mod, winner.File));
        var (x, y) = (new FileInfo(a), new FileInfo(b));
        // Gone, but not needed as long as the other one is in its place. What it was is noted.
        if (!x.Exists && y.Exists) return loser.File.Sha256 is { } was ? winner.File.Sha256 == was : loser.File.Size == y.Length;
        if (!x.Exists || !y.Exists || x.Length != y.Length) return false;
        var key = (a, x.Length, x.LastWriteTimeUtc.Ticks, b, y.Length, y.LastWriteTimeUtc.Ticks);
        if (_sameFiles.TryGetValue(key, out var known)) return known;
        if (_sameFiles.Count > 4096) _sameFiles.Clear();
        var same = SameContent(a, b, out var held, out var unread);
        // Neither the same nor another one: applying stops because of a held file (_held), and until then nobody is blamed. Looked at again next time.
        if (unread) return held;
        return _sameFiles[key] = same;
    }

    /// <param name="free">Mods in load order that nothing else keeps out of the game.</param>
    /// <param name="contested">Gets those that only make room for another mod.</param>
    /// <param name="clashes">Gets who makes room for whom.</param>
    /// <returns>False when nothing was blocked.</returns>
    private bool BlockRivals(IReadOnlyList<ModPackage> free, Dictionary<Guid, ModBlock> blocks, HashSet<Guid> contested, List<Rivals.Clash> clashes, List<Rivals.Clash> patches)
    {
        var found = new Rivals(SameLibraryFile).Find(free, patches);
        foreach (var lost in found.GroupBy(c => c.Loser.Id))
        {
            var who = string.Join(Tr("；"), lost.Select(c => Trf($"和“{c.Winner.Name}”有同名的 {NamesOf(c.Items)}")));
            var winners = string.Join(Tr("、"), lost.Select(c => $"“{c.Winner.Name}”"));
            blocks[lost.Key] = new(BlockReason.Conflict, Trf($"{who}，内容不同，不能一起用。{winners}的优先级更高，所以这个 Mod 整个没有装进游戏。想用这个 Mod，就停用{winners}，或者把这个 Mod 的优先级调到它上面。"));
            contested.Add(lost.Key);
        }
        clashes.AddRange(found);
        return found.Count > 0;
    }

    private static string NamesOf(IReadOnlyList<InstallTarget> items)
    {
        var names = items.Select(t => Ue4ssPaths.ModFolder(t) is null && Ue4ssPaths.ModFolder(InstallTarget.Create(t.Root, t.RelativePath + "/x")) is { } folder
            ? Trf($"脚本文件夹 {folder}") : Path.GetFileName(t.RelativePath)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return string.Join(Tr("、"), names.Take(4)) + (names.Length > 4 ? Trf($" 等 {names.Length} 个") : string.Empty);
    }

    /// <summary>For the list and the details: who is not installed because of whom, and which patch has put its files in the place of its mod's.</summary>
    private static IReadOnlyList<ModConflict> Describe(IReadOnlyList<ModConflict> conflicts, IReadOnlyList<Rivals.Clash> clashes, IReadOnlyList<Rivals.Clash> patches)
    {
        if (clashes.Count + patches.Count == 0) return conflicts;
        static ConflictParticipant Of(ModPackage mod) => new(mod.Id, mod.Name, string.Empty);
        static ModConflict As(ConflictKind kind, Rivals.Clash clash) => new(kind, [Of(clash.Loser), Of(clash.Winner)], [.. clash.Items.Select(i => i.RelativePath)], false) { PatchLost = clash.PatchLost };
        // A patch at work is no conflict.
        var rest = conflicts.Where(c => c is not { Kind: ConflictKind.SameTarget, Participants.Count: 2 } || !patches.Any(p => c.Items.Any(i => p.Items.Any(t => t.RelativePath.Equals(i, StringComparison.OrdinalIgnoreCase)))
            && c.Participants.All(who => who.ModId == p.Loser.Id || who.ModId == p.Winner.Id)));
        return [.. rest, .. clashes.Select(c => As(ConflictKind.NotTogether, c)), .. patches.Select(c => As(c.PatchLost ? ConflictKind.SameTarget : ConflictKind.Patch, c))];
    }

    // ---- why a mod with a dll cannot be installed ----

    private static ModBlock? BlockOfPlace(ModPackage mod) => mod is { IsMapProject: true, IsSettled: false }
        ? new(BlockReason.NotConfirmed, Tr("这是做地图用的工程文件，里面的游戏配置文件（ini）装进去可能影响游戏。你还没有确认，所以整个 Mod 都没有装进游戏。先停用它，再启用一次，会问你。"))
        : !mod.WaitsForPlace ? null
        : new(BlockReason.PlaceNotChosen, Trf($"压缩包里没有写明 {Refusals.Unplaced(mod)} 放在哪个文件夹，你还没有选，所以整个 Mod 都没有装进游戏。先停用它，再启用一次，会问你放哪里。"));

    private ModBlock? BlockOfDlls(ModPackage mod)
    {
        // The record of the library may be damaged or edited by hand: then a dll reads as something that is never installed, and the rest is no use alone.
        var files = mod.InstallFiles.Where(f => f.Kind == FileKind.GameDll).ToArray();
        if (mod.Files.FirstOrDefault(f => f is { Selected: true, Kind: FileKind.Injector, Target: not null }) is { } wrong || (files.Length > 0 && !files.Any(f => GameDllPaths.IsDll(f.Target!)) && (wrong = files[0]) is not null))
            return new(BlockReason.ReimportNeeded, Trf($"{Path.GetFileName(wrong.LibraryPath)} 在 Mod 库里的记录不对，所以整个 Mod 都没有装进游戏。请找到原来的压缩包，重新导入一次。"));
        if (files.Length == 0) return null;
        return mod.NeedsTrust ? new(BlockReason.NotTrusted, Tr("这个 Mod 带有 dll，还没有确认信任它的来源，所以没有装进游戏。先停用它，再启用一次，会问你信不信任。")) : FolderInTheWay(files.Select(f => f.Target!));
    }

    /// <summary>A file that is not ours is backed up and replaced. A folder of that name is not touched, and nothing is written through a link.</summary>
    private ModBlock? FolderInTheWay(IEnumerable<InstallTarget> targets)
    {
        if (_game is null) return null;
        var checkedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            var path = _game.Resolve(target);
            if (Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null)
                return new(BlockReason.FolderTaken, Trf($"游戏里 {target.RelativePath.Replace('/', '\\')} 的位置已经有同名的文件夹，不是管理器放的，所以没有动它，整个 Mod 都没有装进游戏。请先把它移走，再点“刷新”。"));
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_game.RootPath));
            for (var at = Path.GetFullPath(path); at.Length > root.Length && (at == path || checkedFolders.Add(at)); at = Path.GetDirectoryName(at)!)
                if (new FileInfo(at).LinkTarget is not null)
                    return new(BlockReason.FolderTaken, Trf($"游戏里的 {Path.GetRelativePath(root, at)} 是一个链接，指向别的地方，管理器不会往里面写文件，所以整个 Mod 都没有装进游戏。请先把这个链接移走，再点“刷新”。"));
        }
        return null;
    }
}
