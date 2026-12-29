using RonMods.Contracts;

namespace RonMods.Library;

// A mod's folder holds everything that was in its archive, also what is not in use; only the record says what is.
public sealed partial class ModStore
{
    public ModPackage AddFiles(Guid id, IReadOnlyList<ModFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        using var storeLock = Begin(LibraryName);
        RequireLibrary();
        var index = _mods.FindIndex(m => m.Package.Id == id);
        if (index < 0) throw new ArgumentException(Tr("找不到这个 Mod，可能已经被删除。没有保存。"), nameof(id)).ForPlayer();
        var old = _mods[index];
        var folder = ModFolder(old.Package.FolderName);
        if (!Directory.Exists(folder) || SafeFolders.IsLink(folder) || FolderMismatch(folder, old) is not null)
            throw new IOException(Trf($"Mod 库里的 {folder} 不是这个 Mod 的文件夹。没有补文件。")).ForPlayer();
        var added = CheckStagedFiles(folder, CheckNoLoaderFiles(files)).ToDictionary(f => f.LibraryPath, StringComparer.OrdinalIgnoreCase);
        if (added.Values.Any(f => old.Package.Files.FirstOrDefault(o => o.LibraryPath.Equals(f.LibraryPath, StringComparison.OrdinalIgnoreCase)) is not { Target: null, Kept: false }))
            throw new ArgumentException(Tr("要补的文件和库里的记录对不上。没有补文件。"), nameof(files)).ForPlayer();

        var package = old.Package with { Files = [.. old.Package.Files.Select(f => added.GetValueOrDefault(f.LibraryPath) ?? f)] };
        var stored = new StoredMod(package, old.Revision) { Extra = old.Extra, FileExtra = old.FileExtra, Others = old.Others };
        WriteMeta(folder, stored);
        var mods = new List<StoredMod>(_mods) { [index] = stored };
        WriteLibrary(mods);
        SetMods(mods);
        return package;
    }

    public ModPackage SetVoices(Guid id, IReadOnlyList<VoiceGroup> voices)
    {
        ArgumentNullException.ThrowIfNull(voices);
        return Note(id, (old, folder) =>
        {
            var files = CheckStagedFiles(folder, VoiceGroups.Kept(old.Files, voices).Where(f => voices.Any(v => v.Files.Contains(f.LibraryPath))).ToList()).ToDictionary(f => f.LibraryPath, StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<ModFile> all = [.. old.Files.Select(f => files.GetValueOrDefault(f.LibraryPath) ?? f)];
            return old with { Files = all, Voices = VoiceGroups.Usable(voices, all) };
        });
    }

    public ModPackage SetChoices(Guid id, IReadOnlyList<ModChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return Note(id, (old, _) =>
        {
            static IEnumerable<string> Ids(IEnumerable<ModChoice> of) => of.SelectMany(c => c.Options.Select(o => $"{c.Id} {o.Id}"));
            if (!Ids(old.Choices).SequenceEqual(Ids(choices))) throw new ArgumentException(Tr("要补的文件和库里的记录对不上。没有补文件。"), nameof(choices)).ForPlayer();
            return old with { Choices = ModChoices.Usable(choices, old.Files) };
        });
    }

    /// <summary>Changes only what is on record about a mod whose files are in its folder.</summary>
    private ModPackage Note(Guid id, Func<ModPackage, string, ModPackage> change)
    {
        using var storeLock = Begin(LibraryName);
        RequireLibrary();
        var index = _mods.FindIndex(m => m.Package.Id == id);
        if (index < 0) throw new ArgumentException(Tr("找不到这个 Mod，可能已经被删除。没有保存。"), nameof(id)).ForPlayer();
        var old = _mods[index];
        var folder = ModFolder(old.Package.FolderName);
        if (!Directory.Exists(folder) || SafeFolders.IsLink(folder) || FolderMismatch(folder, old) is not null)
            throw new IOException(Trf($"Mod 库里的 {folder} 不是这个 Mod 的文件夹。没有补文件。")).ForPlayer();
        var stored = new StoredMod(change(old.Package, folder), old.Revision) { Extra = old.Extra, FileExtra = old.FileExtra, Others = old.Others };
        WriteMeta(folder, stored);
        var mods = new List<StoredMod>(_mods) { [index] = stored };
        WriteLibrary(mods);
        SetMods(mods);
        return stored.Package;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, long), long> _sizes = new();

    /// <summary>With the files that are not in use. Asked for with every new state, so each mod is only looked at once.</summary>
    private long SizeOnDisk(StoredMod mod) => _sizes.GetOrAdd((mod.Package.Id, mod.Package.ImportedAt.UtcTicks), _ =>
    {
        try
        {
            var folder = new DirectoryInfo(ModFolder(mod.Package.FolderName));
            return folder.Exists && !SafeFolders.IsLink(folder) ? folder.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return mod.Package.LibrarySize; }
    });
}
