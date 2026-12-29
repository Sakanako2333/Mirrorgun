using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Mods whose files cannot be taken out of the game or replaced, because it is not allowed. Such a mod stays as a whole, exactly as it is:
/// half of it, or two versions mixed, could do anything. All other changes are made. As long as it is in the game it is ticked, whatever was
/// asked for, so that the list says what the game does.
/// </summary>
public sealed partial class ModManager
{
    /// <summary>Set while an operation runs that found some. They count as enabled for everything that is planned.</summary>
    private HashSet<Guid> _staying = [];

    private static bool IsTool(Guid id) => id == IModStore.LoaderId || id == IModStore.BankLoaderId || id == IModStore.ReShadeId;

    /// <summary>The run was undone because of this file. Its mod is left alone in the next try; each try adds one, so there are never more than mods.</summary>
    /// <returns>False when it was something else.</returns>
    private bool HoldBack(TakenFile taken, HashSet<Guid> leftOut, LeftOutNews left)
    {
        if (taken.Stuck is not { } path || !_staying.Add(taken.ModId)) return false;
        // It was to be kept out for another reason, and now it is still there.
        leftOut.Remove(taken.ModId);
        left.Forget(taken.ModId);
        var mod = store.Mods.FirstOrDefault(m => m.Id == taken.ModId);
        var again = Tr("请先改好这个文件和它所在文件夹的权限，或者在杀毒软件里允许它，再点“应用”。");
        left.Kept.Add(mod is null
            ? Language.Append(Trf($"{NameOfTool(taken)} 没有动：{path} 移不走，可能是没有权限，也可能被杀毒软件拦住了。它的文件原样留在游戏里，其他改动已经照常完成。"), again)
            : IsEnabled(mod.Id)
                ? Language.Append(Trf($"没能换掉“{mod.Name}”在游戏里的文件：{path} 换不掉，可能是没有权限，也可能被杀毒软件拦住了。游戏里还是原来的那一份，仍然会生效，其他改动已经照常完成。"), again)
                : Language.Append(Trf($"没能停用“{mod.Name}”：{path} 移不走，可能是没有权限，也可能被杀毒软件拦住了。它的文件原样留在游戏里，仍然会生效，所以列表里恢复成勾选。其他改动已经照常完成。"), Tr("请先改好这个文件和它所在文件夹的权限，或者在杀毒软件里允许它，再取消勾选，点“应用”。")));
        left.Kept.AddRange(taken.Warnings);
        return true;
    }

    private static string NameOfTool(TakenFile taken) => taken.ModId == IModStore.LoaderId ? LoaderName : taken.ModId == IModStore.BankLoaderId ? BankLoaderName : taken.ModId == IModStore.ReShadeId ? ReShadeName : taken.FileName;

    /// <summary>
    /// The engine noted with its records which mods stayed, and the profile which of these runs it knows. So the ticks are put back in one
    /// write after the run, and when the program was stopped in between, with the next start.
    /// </summary>
    /// <returns>The mods that are ticked again.</returns>
    private IReadOnlyList<ModPackage> TickKept(Op op, IDeploymentEngine engine)
    {
        if (engine.KeptIn is not { } kept || !Guid.TryParse(kept.Note, out var id) || store.Profiles.FirstOrDefault(p => p.Id == id) is not { } profile || profile.KeptInRun == kept.Run) return [];
        var back = store.Mods.Where(m => kept.Mods.Contains(m.Id) && !profile.Enabled.Contains(m.Id)).ToArray();
        op.Mutated = true;
        // The order is left as it is: a mod that is switched off keeps its place in it.
        store.SaveProfile(Normalize(profile, store.Mods) with { Enabled = profile.Enabled.Union(back.Select(m => m.Id)).ToHashSet(), KeptInRun = kept.Run });
        return back;
    }

    private void TickKeptAfterRun(Op op, IDeploymentEngine engine)
    {
        try { TickKept(op, engine); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The game is as it should be; the next refresh or start tries again.
            op.Notices.Add(Trf($"没能在列表里恢复勾选：{Translate(ex, Tr("保存方案")).Message}点“刷新”会再试一次。"));
            if (ex is IOException) Reload(op.Notices);
        }
    }

    /// <summary>After a start or a refresh: the program was stopped between the run and the ticks.</summary>
    private void TickKeptLater(Op op)
    {
        if (_engine is not { } engine || _needsRecovery) return;
        Guard(op.Notices, Tr("恢复勾选"), () =>
        {
            if (TickKept(op, engine) is { Count: > 0 } back)
                op.Notices.Add(Trf($"上次没能停用{string.Join(Tr("、"), back.Select(m => $"“{m.Name}”"))}：文件移不走，还留在游戏里，仍然会生效，所以列表里恢复成勾选。"));
            return (string?)null;
        });
    }

    // ---- what they are in the way of ----

    /// <summary>
    /// Places in the game that nobody else can have now: those of mods that are left alone in this run, and of those that were in an earlier
    /// one, until they leave or are replaced.
    /// </summary>
    private IReadOnlyDictionary<InstallTarget, Guid> HeldPlaces(IDeploymentEngine? engine, IReadOnlyList<ModPackage> enabled)
    {
        if (engine is null) return NoPlaces;
        var kept = engine.KeptIn is { } known ? known.Mods.Where(id => enabled.Any(m => m.Id == id)).Concat(_staying).ToHashSet() : _staying;
        return kept.Count == 0 ? NoPlaces : engine.ManagedOwners.Where(o => kept.Contains(o.Value)).ToDictionary();
    }

    private static readonly IReadOnlyDictionary<InstallTarget, Guid> NoPlaces = new Dictionary<InstallTarget, Guid>();

    /// <summary>Their paks cannot be renamed, so their numbers count for the others.</summary>
    private SlotPins PinsOf(IReadOnlyDictionary<InstallTarget, Guid> places, IDeploymentEngine? engine)
    {
        var numbered = engine?.KeptIn?.Numbered ?? [];
        if (places.Count + numbered.Count == 0) return SlotPins.None;
        var slots = new Dictionary<Guid, int>();
        foreach (var (target, mod) in numbered.Count == 0 ? places : places.Concat(engine!.ManagedOwners.Where(o => numbered.Contains(o.Value))))
            if (ManagedPakFolder(target) is not null) slots[mod] = int.Parse(target.RelativePath.AsSpan(ManagedPakPrefix.Length, 4), System.Globalization.CultureInfo.InvariantCulture);
        return new SlotPins(slots, _staying.ToHashSet());
    }

    /// <summary>
    /// A mod that needs one of these places is not installed for now, whatever its priority. Where it has the very same file, or only a text
    /// about itself, the one that is there does.
    /// </summary>
    /// <returns>True when one was blocked.</returns>
    private bool GiveWay(List<DesiredFile> files, LoadOrderPlan plan, IReadOnlyDictionary<InstallTarget, Guid> places, Dictionary<Guid, ModBlock> blocks)
    {
        if (places.Count == 0) return false;
        var before = blocks.Count;
        // Of an earlier run only what the mod still wants: the rest leaves with the next apply.
        var wanted = plan.All.ToLookup(f => f.Target, f => f.ModId);
        var held = places.Where(p => _staying.Contains(p.Value) || wanted[p.Key].Contains(p.Value)).ToDictionary();
        var folders = new Dictionary<InstallTarget, Guid>();
        foreach (var (target, mod) in held)
            if (ScriptFolderOf(target) is { } folder) folders.TryAdd(folder, mod);

        Guid? HolderOf(InstallTarget target) => held.TryGetValue(target, out var mod) ? mod : ScriptFolderOf(target) is { } folder && folders.TryGetValue(folder, out mod) ? mod : null;
        bool Matters(DesiredFile file) => !held.ContainsKey(file.Target) || !(GameDllPaths.IsNote(file.Target) || Path.GetFileName(file.Target.RelativePath).Equals(Ue4ssPaths.EnabledFile, StringComparison.OrdinalIgnoreCase)
            || SameContent(file.SourcePath, _game!.Resolve(file.Target)));

        foreach (var mod in files.Where(f => !IsTool(f.ModId) && !_staying.Contains(f.ModId) && HolderOf(f.Target) is { } holder && holder != f.ModId).GroupBy(f => f.ModId).ToArray())
        {
            if (mod.Where(Matters).ToArray() is { Length: > 0 } needed)
            {
                var names = string.Join(Tr("、"), needed.Select(f => HolderOf(f.Target)!.Value).Distinct().Select(id => $"“{store.Mods.FirstOrDefault(m => m.Id == id)?.Name ?? LoaderName}”"));
                blocks.TryAdd(mod.Key, new(BlockReason.Conflict, Trf($"{names}的文件移不走，还在游戏里占着 {NamesOf([.. needed.Select(f => ScriptFolderOf(f.Target) ?? f.Target).Distinct()])}，所以这个 Mod 整个没有装进游戏。请先处理好移不走的文件，再停用{names}，点“应用”。")));
                continue;
            }
            foreach (var file in mod)
            {
                files.Remove(file);
                files.AddRange(plan.All.Where(f => f.Target.Equals(file.Target) && f.ModId == held[file.Target]).Take(1));
            }
        }
        return blocks.Count != before;
    }

    /// <summary>A folder in Mods is one script, see <see cref="Rivals"/>.</summary>
    private static InstallTarget? ScriptFolderOf(InstallTarget target) =>
        Ue4ssPaths.ModFolder(target) is not null && Ue4ssPaths.PathInModFolder(target) is { } inside ? InstallTarget.Create(target.Root, target.RelativePath[..^(inside.Length + 1)]) : null;

    // ---- taking out one mod, or all ----

    /// <summary>The mod stays in the library, or nobody could ever take its files out of the game.</summary>
    private ManagerException NotRemoved(Op op, ModPackage mod, string path)
    {
        var text = Language.Append(Trf($"没能移除“{mod.Name}”：{path} 移不走，可能是没有权限，也可能被杀毒软件拦住了。它的文件原样留在游戏里，仍然会生效，所以它还在列表里，而且勾着；改过的设置也没有删除。"),
            Tr("请先改好这个文件和它所在文件夹的权限，或者在杀毒软件里允许它，再移除一次。"));
        op.Mutated = true;
        op.Kept.Add(mod.Id);
        op.Notices.Add(text);
        Tick(op, [mod.Id]);
        return new ManagerException(text);
    }

    private void Tick(Op op, IReadOnlyCollection<Guid> mods)
    {
        var profile = Normalize(store.ActiveProfile, store.Mods);
        var known = mods.Where(id => store.Mods.Any(m => m.Id == id) && !profile.Enabled.Contains(id)).ToArray();
        if (known.Length == 0) return;
        try { store.SaveProfile(profile with { Enabled = profile.Enabled.Union(known).ToHashSet() }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            op.Notices.Add(Trf($"没能在列表里恢复勾选：{Translate(ex, Tr("保存方案")).Message}"));
            if (ex is IOException) Reload(op.Notices);
        }
    }

    /// <summary>
    /// Takes out what can be taken out. What a mod that stays needs (UE4SS, ronbank, ReShade) stays with it: it goes on working, and the list
    /// says so.
    /// </summary>
    private async Task<DeploymentResult> TakeAllOut(Op op, IDeploymentEngine engine, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var said = new List<string>();
        var alone = new HashSet<Guid>();
        try
        {
            while (true)
            {
                engine.LeaveAlone = new(alone, null);
                try
                {
                    var result = await engine.RestoreAllAsync(progress, ct).ConfigureAwait(false);
                    op.Kept.AddRange(alone);
                    return result with { Warnings = [.. said, .. result.Warnings] };
                }
                catch (DeploymentException ex) when (ex.Taken is { Stuck: { } path } taken && alone.Add(taken.ModId))
                {
                    var mod = store.Mods.FirstOrDefault(m => m.Id == taken.ModId);
                    if (mod?.Ue4ss is not null) alone.Add(IModStore.LoaderId);
                    if (mod?.NeedsRonbank == true) alone.Add(IModStore.BankLoaderId);
                    if (mod?.NeedsReShade == true) alone.Add(IModStore.ReShadeId);
                    said.Add(Language.Append(mod is null
                        ? Trf($"没能取出 {NameOfTool(taken)}：{path} 移不走，可能是没有权限，也可能被杀毒软件拦住了。它的文件原样留在游戏里，其他能取出的都已经取出。")
                        : Trf($"没能取出“{mod.Name}”：{path} 移不走，可能是没有权限，也可能被杀毒软件拦住了。它的文件原样留在游戏里，仍然会生效，所以在现在的方案里是勾选的。其他能取出的都已经取出。"),
                        Tr("请先改好这个文件和它所在文件夹的权限，或者在杀毒软件里允许它，再取出一次。")));
                    said.AddRange(taken.Warnings);
                }
            }
        }
        finally { engine.LeaveAlone = LeaveAlone.Nothing; }
    }
}
