using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>Settings of UE4SS that mods bring along, see <see cref="Ue4ssSettings"/>.</summary>
public sealed partial class ModManager
{
    private sealed record SettingsSource(ModPackage Mod, ModFile File, string Path);

    /// <summary>As with every other file that only one can have: the mod with the highest priority wins. For the others this is no reason to stay out.</summary>
    /// <param name="free">The mods that are installed, in load order.</param>
    private SettingsSource? SettingsFrom(IEnumerable<ModPackage> free, Ue4ssLayout layout) =>
        free.Reverse().Select(m => Ue4ssSettings.Of(m, layout) is { } file ? new SettingsSource(m, file, store.GetSourcePath(m, file)) : null).FirstOrDefault(s => s is not null);

    /// <summary>What the mod has for UE4SS is needed now and gone from the library. As with any other file, it is not installed without it.</summary>
    private static ModBlock SettingsGone(SettingsSource settings) => new(BlockReason.ReimportNeeded,
        Trf($"mod 库里少了这个 mod 的文件 {Path.GetFileName(settings.Path)}，可能被杀毒软件隔离了，所以整个 mod 都没有装进游戏。请找到原来的压缩包，重新导入一次。")) { FileGone = true };

    /// <summary>Says for every installed mod with settings of its own whether they are the ones in use.</summary>
    private static void MarkSettings(List<ModRow> rows, Wanted? wanted, Ue4ssState? found, DeploymentPreview? preview)
    {
        if (wanted is null || found is null) return;
        var target = wanted.Ue4ss?.Layout is { } layout ? Ue4ssSettings.Target(layout) : null;
        var isPending = preview?.Steps.Any(s => s.Target.Equals(target)) == true;
        var isChanged = preview?.PlayerFiles.Any(f => f.Action is PlayerFileAction.Keep or PlayerFileAction.PutBack && f.Folder == LoaderName && f.Path.Equals(Ue4ssSettings.FileName, StringComparison.OrdinalIgnoreCase)) == true;
        for (var i = 0; i < rows.Count; i++)
        {
            var mod = rows[i].Mod;
            if (!rows[i].Enabled || rows[i].Blocked is not null || mod.Files.All(f => f.SettingsFor is null)) continue;
            var (use, winner) = wanted.Ue4ss switch
            {
                null or { Layout: null } => (Ue4ssSettingsUse.NoUe4ss, null),
                { FromLibrary: false } => (Ue4ssSettingsUse.NotOurUe4ss, null),
                _ when isChanged => (Ue4ssSettingsUse.ChangedByPlayer, null),
                _ when wanted.Settings is { } other && other.Mod.Id != mod.Id && !wanted.SameSettings.Contains(mod.Id) => (Ue4ssSettingsUse.Covered, other.Mod.Name),
                _ => (Ue4ssSettingsUse.InUse, (string?)null),
            };
            rows[i] = rows[i] with { Ue4ssSettings = new Ue4ssSettingsState(use, winner, isPending) };
        }
    }

    /// <summary>Mods whose own settings say the same as the ones in use.</summary>
    private HashSet<Guid> WithSameSettings(IEnumerable<ModPackage> free, SettingsSource? used, Ue4ssLayout layout) => used is null ? [] :
        [.. free.Where(m => m.Id != used.Mod.Id && Ue4ssSettings.Of(m, layout) is { } own && own.Size == used.File.Size && SameContent(store.GetSourcePath(m, own), used.Path)).Select(m => m.Id)];

    // ---- imported before the program knew about them ----

    /// <summary>Settings that lie in the folder of the mod, as everything in its archive does since 1.3.0, but are not noted as such. Empty when they are not there: then the mod stays as it is.</summary>
    private IReadOnlyList<ModFile> UnnotedSettings(ModPackage mod)
    {
        if (mod.Files.Any(f => f.SettingsFor is not null) || !mod.InstallFiles.Any()) return [];
        var core = mod.Files.Where(f => f is { Kind: FileKind.Ue4ssCore, Target: null, Generated: false }).ToDictionary(f => f.LibraryPath, StringComparer.Ordinal);
        if (core.Count == 0) return [];
        return [.. Ue4ssSettings.Find(core.Keys).Select(s => core[s.Key] with { SettingsFor = s.Value }).Where(f => File.Exists(store.GetSourcePath(mod, f)))];
    }
}
