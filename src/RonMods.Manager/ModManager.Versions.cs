using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>Settings the player changed in a mod: each version has its own (<see cref="ModVersions"/>), and an update or a removal takes them along.</summary>
public sealed partial class ModManager
{
    /// <summary>What the engine is told before it plans or runs.</summary>
    /// <param name="wanted">The plan, when there is one. Null: nothing is installed.</param>
    /// <param name="leftOut">Mods that were taken out of the plan on the way.</param>
    private ModSettings SettingsNow(Wanted? wanted = null, IReadOnlySet<Guid>? leftOut = null)
    {
        var mods = store.Mods;
        if (mods.All(m => m.SettingsReset is null && m.Choices.All(c => c.Options.All(o => o.Version is null)))) return ModSettings.None;
        var files = new List<VersionFile>();
        foreach (var mod in mods.Where(m => m.Choices.Count > 0))
            foreach (var question in ModVersions.Questions(mod))
            {
                // With two questions about one folder a file tells only half of its version.
                if (question.ToList() is not [var only]) continue;
                foreach (var file in mod.Files.Where(f => f.InLibrary && question.Key.Equals(ModVersions.FolderOf(mod, f), StringComparison.OrdinalIgnoreCase)))
                    if (only.Options.Where(o => o.Files.Contains(file.LibraryPath, StringComparer.OrdinalIgnoreCase)).Take(2).ToList() is [var option])
                        files.Add(new VersionFile(store.GetSourcePath(mod, file), option.Version!));
            }
        return new ModSettings([.. mods.Where(m => m.SettingsReset is not null).Select(m => new ResetTask(m.SettingsReset!.Id, m.Id, m.Name, m.SettingsReset.Folders,
            ModVersions.Questions(m).SelectMany(q => q.SelectMany(c => c.Options).Select(o => (Folder: q.Key, Version: o.Version!))).ToLookup(v => v.Folder, v => v.Version, StringComparer.OrdinalIgnoreCase),
            folder => m.SettingsReset.PutsAway ? StoresOfTools.Contains(folder) : IsOfAnother(m.Id, folder)) { PutsAway = m.SettingsReset.PutsAway, Waits = wanted?.Blocks.ContainsKey(m.Id) == true || leftOut?.Contains(m.Id) == true
            // Until it is really installed, what is kept is for the other mods with a folder of that name.
            || (m.SettingsReset.PutsAway && wanted?.Files.Any(f => f.ModId == m.Id) != true) })], files);
    }

    /// <summary>A script folder is known by its name alone, so what is kept for it belongs to every mod that has one of that name.</summary>
    private bool IsOfAnother(Guid mod, string storeFolder) => StoresOfTools.Contains(storeFolder) || store.Mods.Any(m => m.Id != mod && ModVersions.MayOwn(m, storeFolder));

    /// <summary>The engine has noted what it did, so nothing happens twice when this cannot be saved now.</summary>
    private void ForgetResets(Op op, IReadOnlyList<ResetTask> done)
    {
        foreach (var mod in store.Mods.Where(m => m.SettingsReset is { } reset && done.Any(r => r.Id == reset.Id && !r.Waits)).ToArray())
            try { store.UpdateMod(mod with { SettingsReset = null }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // As after any refused write: what is in memory may no longer be what is on disk.
                if (ex is IOException) Reload(op.Notices);
                return;
            }
    }

    /// <summary>Names the versions of a mod that is imported. In an update a version that goes on keeps its name, and with it what its script wrote.</summary>
    /// <param name="files">As they go into the library.</param>
    private static (IReadOnlyList<ModChoice> Questions, SettingsReset? Reset) NameVersions(ModPackage? existing, IReadOnlyList<ModFile> files, IReadOnlyList<ModChoice> questions)
    {
        var fresh = ModVersions.Named(questions, files, _ => null);
        if (existing is null) return (fresh, null);
        var goesOn = new Dictionary<string, ModOption>();
        var before = existing.Choices.Where(c => c.Options.Any(o => o.Version is not null)).ToList();
        if (before.Count > 0)
            foreach (var question in fresh.Where(c => c.Options.Any(o => o.Version is not null)))
                foreach (var (now, old) in ChoiceMatch.Continued(before, question)) goesOn[now.Id] = old;
        string[] folders = [.. FoldersOf(existing).Concat(FoldersOf(existing with { Files = files })).Concat(existing.SettingsReset?.Folders ?? []).Distinct(StringComparer.OrdinalIgnoreCase)];
        return (ModVersions.Named(questions, files, o => goesOn.GetValueOrDefault(o.Id)?.Version), folders.Length == 0 ? null : new SettingsReset(Guid.NewGuid().ToString("N"), folders));
    }

    private static IEnumerable<string> FoldersOf(ModPackage mod) => mod.Files.Select(f => ModVersions.FolderOf(mod, f)).OfType<string>().Concat(mod.CanPlaceDlls ? [GameDllPaths.StoreFolder(mod.FolderName)] : []);

    // ---- what an update or a removal deletes, for the windows ----

    public Task<IReadOnlyList<ChangedFile>> ListChangedFilesAsync(Guid modId, CancellationToken ct) => Enqueue(Tr("查看改过的设置"), ct,
        _ => Task.FromResult<IReadOnlyList<ChangedFile>>([.. ChangedFilesOf(FindMod(modId)).Where(f => !f.WasThere)]), publish: false);

    /// <summary>Only for telling the player. Empty when the game folder cannot be read now.</summary>
    private IReadOnlyList<ChangedFile> ChangedFilesOf(ModPackage mod)
    {
        if (_game is not { } game || !ModVersions.KeepsSettings(mod)) return [];
        try
        {
            // One of its own: the import window can ask at any time.
            var engine = engines.Create(game, store.LibraryRoot);
            engine.Settings = SettingsNow();
            return [.. engine.ChangedFiles(mod.Id, s => ModVersions.IsOf(mod, s)).Where(f => !IsOfAnother(mod.Id, f.Folder))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DeploymentException) { return []; }
    }
}
