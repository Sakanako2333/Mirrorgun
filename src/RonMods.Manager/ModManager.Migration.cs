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

    /// <param name="fromGame">It lay in the game, and was not an archive of Vortex.</param>
    private void NoteMigrated(ModPackage added, bool fromGame)
    {
        var known = store.Mods.Select(m => m.Id).ToHashSet();
        try { store.SaveSettings(store.Settings with { MigratedMods = [.. store.Settings.MigratedMods.Where(known.Contains), added.Id], RestoreAfterMigration = true, AsksForHandPlaced = !fromGame || store.Settings.AsksForHandPlaced }); }
        catch
        {
            // Without the note it would look like a mod the player has imported, and that ends the migration.
            store.RemoveModIfUnchanged(added);
            throw;
        }
    }

    public Task<IReadOnlyList<string>> UndoMigrationAsync(IReadOnlyList<ModPackage> added, IReadOnlyList<ModPackage> tools) => Enqueue<IReadOnlyList<string>>(Tr("撤回这次迁移"), CancellationToken.None, op =>
    {
        op.Mutated = true;
        var stay = added.Where(m => store.Mods.Any(s => s.Id == m.Id) && !store.RemoveModIfUnchanged(m)).Select(m => m.Name).ToList();
        foreach (var tool in tools)
            if (tool.Id == IModStore.LoaderId) store.RemoveLoader();
            else if (tool.Id == IModStore.BankLoaderId) store.RemoveBankLoader();
            else if (tool.Id == IModStore.ReShadeId) store.RemoveReShade();
        var left = store.Settings.MigratedMods.Where(id => store.Mods.Any(m => m.Id == id)).ToList();
        store.SaveSettings(store.Settings with { MigratedMods = left, RestoreAfterMigration = left.Count > 0 && store.Settings.RestoreAfterMigration, AsksForHandPlaced = left.Count > 0 && store.Settings.AsksForHandPlaced });
        return Task.FromResult<IReadOnlyList<string>>(stay);
    });

    /// <summary>Mods of ours are in the game now: from here on they are changed and updated like any others.</summary>
    private void EndMigration(Op op)
    {
        if (store.Settings is { MigratedMods.Count: 0, RestoreAfterMigration: false, AsksForHandPlaced: false } || store.ActiveProfile.Enabled.Count == 0) return;
        SaveMigration(op, store.Settings with { MigratedMods = [], RestoreAfterMigration = false, AsksForHandPlaced = false });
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

    /// <summary>What was brought over is about to be deleted from the game, and then the library has the only copy.</summary>
    private void RequireMigrated()
    {
        if (!store.Settings.RestoreAfterMigration) return;
        RequireLibrary();
        foreach (var mod in store.Mods.Where(m => store.Settings.MigratedMods.Contains(m.Id)))
            // Also what is only kept: nobody else has it.
            foreach (var file in mod.Files.Where(f => !f.Generated && !f.IsBroken))
                if (!HandPlaced.IsJunk(file.LibraryPath) && (new FileInfo(store.GetSourcePath(mod, file)) is not { Exists: true } there || there.Length != file.Size))
                    throw new ManagerException(Trf($"Mod 库里“{mod.Name}”的 {Path.GetFileName(file.LibraryPath)} 不见了或者变过，现在还原的话，这个 Mod 就找不回来了，所以什么都没有改动。请先从 Mod 库移除它，再迁移一次。"));
    }
}
