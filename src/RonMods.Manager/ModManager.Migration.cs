using RonMods.Contracts;

namespace RonMods.Manager;

// Bringing mods over from Vortex or from the game folder is for the beginning. Afterwards the game is restored, and what was brought over is all
// there is of these mods.
public sealed partial class ModManager
{
    private bool MayMigrate => store.Mods.All(m => store.Settings.MigratedMods.Contains(m.Id));

    private void RequireMigration()
    {
        if (!MayMigrate) throw new ManagerException(Tr("Mod 库里已经有 Mod 了，迁移只在刚开始用的时候能用。压缩包和 pak 可以直接拖进来导入。"));
    }

    /// <param name="id">Of the mod that is about to come into the library.</param>
    /// <param name="fromGame">It lay in the game, and was not an archive of Vortex.</param>
    /// <returns>The settings as they were.</returns>
    private AppSettings NoteMigrated(Guid id, bool fromGame)
    {
        var before = store.Settings;
        var known = store.Mods.Select(m => m.Id).ToHashSet();
        store.SaveSettings(before with { MigratedMods = [.. before.MigratedMods.Where(known.Contains), id], RestoreAfterMigration = true, AsksForHandPlaced = !fromGame || before.AsksForHandPlaced });
        return before;
    }

    /// <summary>It did not come in. While something else is reported nothing here fails: at worst the program offers to go on with a migration that has nothing left to do.</summary>
    private void ForgetMigrated(Guid id, AppSettings before)
    {
        // It could not be taken out again, and is still one that was brought over.
        if (store.Mods.Any(m => m.Id == id)) return;
        // The id stays: should its folder have been left behind, the next start lists it again. An id without a mod says nothing.
        try { store.SaveSettings(store.Settings with { RestoreAfterMigration = before.RestoreAfterMigration, AsksForHandPlaced = before.AsksForHandPlaced }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    /// <summary>Without the note the files are compared with those in the game before these are deleted, which only takes longer.</summary>
    private void NoteContent(ModPackage mod, IReadOnlyDictionary<string, uint> checksums)
    {
        try { store.NoteContent(mod, checksums); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public Task<IReadOnlyList<string>> UndoMigrationAsync(IReadOnlyList<ModPackage> added, IReadOnlyList<ModPackage> tools) => Enqueue<IReadOnlyList<string>>(Tr("撤回这次迁移"), CancellationToken.None, op =>
    {
        op.Mutated = true;
        var stay = new List<string>();
        // One that cannot go, because another program has a file of it open, must not keep the others here.
        void Undo(ModPackage one, Func<bool> remove)
        {
            try { if (remove()) return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            stay.Add(one.Name);
        }
        foreach (var mod in added.Where(m => store.Mods.Any(s => s.Id == m.Id))) Undo(mod, () => store.RemoveModIfUnchanged(mod));
        foreach (var tool in tools)
            Undo(tool, () =>
            {
                if (tool.Id == IModStore.LoaderId) store.RemoveLoader();
                else if (tool.Id == IModStore.BankLoaderId) store.RemoveBankLoader();
                else if (tool.Id == IModStore.ReShadeId) store.RemoveReShade();
                return true;
            });
        var left = store.Settings.MigratedMods.Where(id => store.Mods.Any(m => m.Id == id)).ToList();
        store.SaveSettings(store.Settings with { MigratedMods = left, RestoreAfterMigration = left.Count > 0 && store.Settings.RestoreAfterMigration, AsksForHandPlaced = left.Count > 0 && store.Settings.AsksForHandPlaced });
        return Task.FromResult<IReadOnlyList<string>>(stay);
    });

    /// <summary>Mods of ours are in the game now: from here on they are changed and updated like any others.</summary>
    private void EndMigration(Op op)
    {
        if (store.Settings is { MigratedMods.Count: 0, RestoreAfterMigration: false, AsksForHandPlaced: false } || store.ActiveProfile.Enabled.Count == 0) return;
        SaveMigration(op, store.Settings with { MigratedMods = [], RestoreAfterMigration = false, AsksForHandPlaced = false });
        if (store.Settings.MigratedMods.Count == 0) store.ForgetNotedContent();
    }

    private void SaveMigration(Op op, AppSettings settings)
    {
        try { store.SaveSettings(settings); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Costs a needless hint, and nothing else.
            op.Notices.Add(Trf($"设置没有保存成功：{Translate(ex, Tr("保存设置")).Message}"));
            if (ex is IOException) Reload(op.Notices);
        }
    }

    /// <summary>
    /// What was brought over is about to be deleted from the game, and then the library has the only copy. So it has to have every file with the content
    /// it came with.
    /// </summary>
    /// <param name="seen">What was found good a moment ago. Only what has changed since is looked at again.</param>
    /// <param name="untouched">For the player: what has not happened yet.</param>
    private void RequireMigrated(IDeploymentEngine engine, Dictionary<string, (long Size, long Written)> seen, string untouched, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (!store.Settings.RestoreAfterMigration) return;
        RequireLibrary();
        ILookup<(string, long), string>? inGame = null;
        var mods = store.Mods.Where(m => store.Settings.MigratedMods.Contains(m.Id)).ToList();
        foreach (var (index, mod) in mods.Index())
        {
            progress?.Report(new(Tr("正在核对 Mod 库里的文件…"), index, mods.Count));
            // Also what is only kept: nobody else has it.
            foreach (var file in mod.Files.Where(f => !f.Generated && !f.IsBroken && !HandPlaced.IsJunk(f.LibraryPath)))
            {
                ct.ThrowIfCancellationRequested();
                var there = new FileInfo(store.GetSourcePath(mod, file));
                if (there.Exists && seen.TryGetValue(there.FullName, out var then) && then == (there.Length, there.LastWriteTimeUtc.Ticks)) continue;
                if (!there.Exists || there.Length != file.Size || !(store.HasNotedContent(mod, file, ct) ?? MayBeGood(file, there.FullName)))
                    throw new ManagerException(Trf($"Mod 库里“{mod.Name}”的 {Path.GetFileName(file.LibraryPath)} 不见了、读不出来，或者变过，现在还原的话，这个 Mod 就找不回来了，所以{untouched}。请先从 Mod 库移除它，再迁移一次。"));
                seen[there.FullName] = (there.Length, there.LastWriteTimeUtc.Ticks);
            }
        }

        // Version 1.7.0 noted nothing, and neither does a program that is closed in the middle. Then those in the game say what it has to be, as long as they are there.
        bool MayBeGood(ModFile file, string path)
        {
            inGame ??= new HandPlaced(_game!, engine.ManagedTargets).Mods.SelectMany(m => m.Files.Select(f => (Name: Path.GetFileName(HandPlaced.SwitchedOn(m, f.Path)).ToUpperInvariant(), f.Size, f.Path)))
                .ToLookup(f => (f.Name, f.Size), f => HandPlaced.Full(_game!, f.Path));
            var originals = inGame[(Path.GetFileName(file.LibraryPath).ToUpperInvariant(), file.Size)].ToList();
            return originals.Count == 0 || originals.Any(o => SameContent(o, path));
        }
    }
}
