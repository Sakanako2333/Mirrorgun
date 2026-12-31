using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Library;

public sealed partial class ModStore
{
    public string CreateStagingFolder()
    {
        if (!_loaded) throw NotLoaded();
        RequireLibrary();
        Directory.CreateDirectory(StagingRoot);
        _stagingLock ??= new FileStream(Path.Combine(StagingRoot, _instance + ".lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        var folder = Path.Combine(StagingRoot, $"{_instance}-{++_stagingCounter}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    public string GetSourcePath(ModPackage mod, ModFile file)
    {
        ArgumentNullException.ThrowIfNull(mod);
        ArgumentNullException.ThrowIfNull(file);
        if (!_loaded) throw NotLoaded();
        if (!FolderNames.IsValid(mod.FolderName)) throw new ArgumentException(Trf($"Mod 的文件夹名不合规：{mod.FolderName}"), nameof(mod)).ForPlayer();
        var relative = SafePath.Normalize(file.LibraryPath);
        return Path.Combine(LoaderKind.Of(mod.Id) is { } kind ? LoaderFolder(kind) : ModFolder(mod.FolderName), relative.Replace('/', Path.DirectorySeparatorChar));
    }

    public ModPackage AddMod(string stagingFolder, string name, string? version, ModSource source, IReadOnlyList<ModFile> files, bool enable, IReadOnlyList<ModChoice>? choices = null, IReadOnlyList<VoiceGroup>? voices = null, Guid? id = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException(Tr("Mod 需要一个名字。没有导入。"), nameof(name)).ForPlayer();
        using var storeLock = Begin(LibraryName, ProfilesName);
        RequireLibrary();
        var staging = CheckStagingFolder(stagingFolder);
        var checkedFiles = CheckStagedFiles(staging, CheckNoLoaderFiles(files));

        var newId = id ?? Guid.NewGuid();
        var folderName = FolderNames.Create(name, source, newId, IsFolderNameTaken);
        var stored = new StoredMod(new ModPackage(newId, name.Trim(), folderName, version, source, DateTimeOffset.Now, checkedFiles, null) { Choices = ModChoices.Usable(choices ?? [], checkedFiles), Voices = VoiceGroups.Usable(voices ?? [], checkedFiles) }, Guid.NewGuid()) { Others = Unlisted(staging, checkedFiles) };
        var target = ModFolder(folderName);
        var metaInStaging = Path.Combine(staging, StoreFormat.ModMetaFileName);

        // From here on a failure must leave the staging folder as the caller handed it over.
        try
        {
            WriteMeta(staging, stored);
            Directory.CreateDirectory(ModsRoot);
            MoveFolder(staging, target); // a rename; fails instead of copying when staging is on another drive
        }
        catch
        {
            TryDeleteFile(metaInStaging);
            throw;
        }
        Fault?.Invoke("add:moved");

        var mods = new List<StoredMod>(_mods) { stored };
        var active = _settings.ActiveProfileId;
        var profiles = _profiles.Select(p => p with
        {
            Order = [.. p.Order, newId],
            Enabled = enable && p.Id == active ? p.Enabled.Append(newId).ToHashSet() : p.Enabled,
        }).ToList();
        var librarySaved = false;
        try
        {
            WriteLibrary(mods);
            librarySaved = true;
            Fault?.Invoke("add:library-saved");
            WriteProfiles(profiles);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (librarySaved) WriteLibrary(_mods);
                MoveFolder(target, staging);
                TryDeleteFile(metaInStaging);
            }
            catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
            {
                // Could not put things back. The folder carries its own description, so the next start lists the mod.
            }
            throw;
        }
        SetMods(mods);
        _profiles = profiles;
        _added[newId] = (stored.Revision, _libraryId);
        return stored.Package;
    }

    public ModPackage ReplaceMod(Guid id, string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files, IReadOnlyList<ModChoice>? choices = null, SettingsReset? reset = null, IReadOnlyList<VoiceGroup>? voices = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        // The profiles are not written here, but the caller brings their choices along next. With profiles that another window has changed that fails when the old version is gone.
        using var storeLock = Begin(LibraryName, ProfilesName);
        RequireLibrary();
        var index = _mods.FindIndex(m => m.Package.Id == id);
        if (index < 0) throw new ArgumentException(Tr("找不到要更新的 Mod，可能已经被删除。没有改动任何文件。"), nameof(id)).ForPlayer();
        var staging = CheckStagingFolder(stagingFolder);
        var checkedFiles = CheckStagedFiles(staging, CheckNoLoaderFiles(files));

        var old = _mods[index];
        var folderName = old.Package.FolderName;
        var live = ModFolder(folderName);
        var parked = Path.Combine(ReplacedRoot, folderName);
        var hadOld = Directory.Exists(live);
        if (hadOld && (SafeFolders.IsLink(live) || !SafeFolders.IsDirectChild(live, ModsRoot)))
            throw new InvalidOperationException(Trf($"“{old.Package.Name}”在库里的文件夹 {live} 是一个链接，不是普通文件夹，所以没有更新，文件没有动。请手动删除这个链接后再试。")).ForPlayer();
        if (hadOld && FolderMismatch(live, old) is { } mismatch) throw new InvalidOperationException(mismatch + Tr("这次没有更新，文件没有动。")).ForPlayer();
        // What is parked there is deleted afterwards, and that would then be somewhere else.
        if (Directory.Exists(ReplacedRoot) && SafeFolders.IsLink(ReplacedRoot))
            throw new InvalidOperationException(Trf($"Mod 库里的 {ReplacedRoot} 是一个链接，不是普通文件夹，所以没有更新，文件没有动。请手动删除这个链接后再试。")).ForPlayer();
        // Not ours: somebody put it there. It stays, and the old version gets another name; its own record says which mod it is.
        if (Directory.Exists(parked) && !IsParked(parked, id)) parked = Path.Combine(ReplacedRoot, $"{folderName}-{Guid.NewGuid():N}");
        if (Directory.Exists(parked))
        {
            // Left by an earlier replace whose cleanup failed. The live folder is the complete one (Load restores it otherwise).
            if (!hadOld) throw new IOException(Trf($"“{old.Package.Name}”上一次更新没有收尾，这次没有更新，文件没有动。请重新启动管理器后再试。")).ForPlayer();
            SafeFolders.DeleteChild(parked, ReplacedRoot);
        }

        var stored = new StoredMod(old.Package with { Version = version, Source = source, Files = checkedFiles, Choices = ModChoices.Usable(choices ?? [], checkedFiles), Voices = VoiceGroups.Usable(voices ?? [], checkedFiles), SettingsReset = reset, IsSettled = false, ImportedAt = DateTimeOffset.Now }, Guid.NewGuid()) { Extra = old.Extra, Others = Unlisted(staging, checkedFiles) };

        var mods = new List<StoredMod>(_mods) { [index] = stored };
        SwapIn(stored, staging, live, parked, "replace", () => WriteLibrary(mods), () => SetMods(mods));
        return stored.Package;
    }

    /// <summary>The folder of this mod as an earlier replace put it aside, and not one that merely has its name.</summary>
    private static bool IsParked(string folder, Guid id) => !SafeFolders.IsLink(folder) && ReadMeta(folder) is { } meta && meta.Package.Id == id;

    /// <summary>
    /// Old folder aside, new folder in, record saved, old folder deleted. Each step is one rename or one atomic file
    /// swap, and Load can tell from the parked folder and the revision number how far an interrupted run got. When a
    /// step fails, everything is put back, the staging folder included.
    /// </summary>
    private void SwapIn(StoredMod stored, string staging, string live, string parked, string step, Action save, Action saved)
    {
        var metaInStaging = Path.Combine(staging, StoreFormat.ModMetaFileName);
        var hadOld = Directory.Exists(live);
        try
        {
            WriteMeta(staging, stored);
            if (hadOld)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(parked)!);
                MoveFolder(live, parked);
            }
        }
        catch
        {
            TryDeleteFile(metaInStaging);
            throw;
        }
        Fault?.Invoke(step + ":old-parked");

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(live)!);
            MoveFolder(staging, live);
        }
        catch
        {
            if (hadOld) MoveFolder(parked, live);
            TryDeleteFile(metaInStaging);
            throw;
        }
        Fault?.Invoke(step + ":new-in-place");

        try
        {
            save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                MoveFolder(live, staging);
                if (hadOld) MoveFolder(parked, live);
                TryDeleteFile(metaInStaging);
            }
            catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
            {
                // Load sorts this out from the folder that is still parked.
            }
            throw;
        }
        saved();
        Fault?.Invoke(step + ":library-saved");

        if (hadOld) TryDeleteChild(parked, Path.GetDirectoryName(parked)!); // a leftover is removed by the next Load
    }

    public void UpdateMod(ModPackage mod)
    {
        ArgumentNullException.ThrowIfNull(mod);
        using var storeLock = Begin(LibraryName);
        var index = _mods.FindIndex(m => m.Package.Id == mod.Id);
        if (index < 0) throw new ArgumentException(Tr("找不到这个 Mod，可能已经被删除。没有保存。"), nameof(mod)).ForPlayer();
        var old = _mods[index];
        // Which files are in use is the business of the profiles, except for the answer about its dlls; a mod as one of them sees it must not become the one for all.
        if (old.Package.Choices.Count + old.Package.Voices.Count > 0) mod = mod with { Files = mod.HasPlacedDlls == old.Package.HasPlacedDlls ? old.Package.Files : old.Package.WithDlls(mod.HasPlacedDlls).Files, Choices = old.Package.Choices, Voices = old.Package.Voices };
        if (mod.FolderName != old.Package.FolderName) throw new ArgumentException(Tr("Mod 在库里的文件夹名导入后不能更改。没有保存。"), nameof(mod)).ForPlayer();
        if (string.IsNullOrWhiteSpace(mod.Name)) throw new ArgumentException(Tr("Mod 需要一个名字。没有保存。"), nameof(mod)).ForPlayer();

        var stored = new StoredMod(mod with { Name = mod.Name.Trim(), Tags = StoreFormat.CleanTags(mod.Tags), Files = CheckFileList(CheckNoLoaderFiles(mod.Files)) }, old.Revision)
        {
            Extra = old.Extra,
            FileExtra = old.FileExtra,
            Others = old.Others,
        };
        var folder = ModFolder(mod.FolderName);
        // With the library away, or the folder not provably this mod's, only the record is saved.
        if (LibraryProblem is null && Directory.Exists(folder) && !SafeFolders.IsLink(folder) && FolderMismatch(folder, old) is null) WriteMeta(folder, stored);
        var mods = new List<StoredMod>(_mods) { [index] = stored };
        WriteLibrary(mods);
        SetMods(mods);
    }

    public void RemoveMod(Guid id)
    {
        using var storeLock = Begin(LibraryName, ProfilesName);
        // Without the library folder the files could not be deleted, and the entry would come back with them later.
        RequireLibrary();
        Remove(_mods.FirstOrDefault(m => m.Package.Id == id) ?? throw new ArgumentException(Tr("找不到这个 Mod，可能已经被删除。"), nameof(id)).ForPlayer());
    }

    public bool RemoveModIfUnchanged(ModPackage added)
    {
        ArgumentNullException.ThrowIfNull(added);
        if (!_loaded) throw NotLoaded();
        using var storeLock = AcquireLock();
        // Another window may be the reason the import is being undone. Its changes are read first, not overwritten.
        if (new[] { LibraryName, ProfilesName }.Any(name => FileStamp.Of(DataFile(name)) != _stamps.GetValueOrDefault(DataFile(name)))) LoadLocked();
        if (!_added.TryGetValue(added.Id, out var mine)) return false;
        var stored = _mods.FirstOrDefault(m => m.Package.Id == added.Id);
        var current = stored?.Package;
        if (stored is null || stored.Revision != mine.Revision || _libraryId != mine.LibraryId
            || (current!.Name, current.Notes, current.Version, current.ImportedAt, current.FolderName) != (added.Name, added.Notes, added.Version, added.ImportedAt, added.FolderName)
            || !current.Tags.SequenceEqual(added.Tags))
            return false;
        RequireLibrary();
        var folder = ModFolder(current.FolderName);
        if (Directory.Exists(folder) && (FolderMismatch(folder, stored) is not null || AddedFiles(added.Id).Count > 0)) return false;
        Remove(stored);
        _added.Remove(added.Id);
        return true;
    }

    private void Remove(StoredMod stored)
    {
        var id = stored.Package.Id;
        var name = stored.Package.Name;
        var folder = ModFolder(stored.Package.FolderName);

        // Decide whether the folder may be deleted before anything changes.
        var hasFolder = Directory.Exists(folder) || SafeFolders.IsLink(folder);
        if (hasFolder && !SafeFolders.IsDirectChild(folder, ModsRoot))
            throw new InvalidOperationException(Trf($"“{name}”的文件夹 {folder} 不在 Mod 库里面，所以没有删除，记录和文件都没有动。")).ForPlayer();
        if (hasFolder && SafeFolders.IsLink(folder))
            throw new InvalidOperationException(Trf($"“{name}”在库里的文件夹 {folder} 是一个指向别处的链接，不是普通文件夹。为了不误删别处的文件，没有删除，记录和文件都没有动。请先手动删除这个链接，再从列表里删除。")).ForPlayer();
        if (hasFolder && FolderMismatch(folder, stored) is { } mismatch) throw new InvalidOperationException(mismatch + Tr("这次没有删除，记录和文件都没有动。")).ForPlayer();

        string? trashed = null;
        if (hasFolder)
        {
            Directory.CreateDirectory(TrashRoot);
            trashed = Path.Combine(TrashRoot, $"{stored.Package.FolderName}-{Guid.NewGuid():N}");
            try { MoveFolder(folder, trashed); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new IOException(Trf($"“{name}”的文件正被其他程序使用（游戏可能还开着），所以没有删除，记录和文件都没有动。请关闭游戏后再试。"), e).ForPlayer();
            }
        }
        Fault?.Invoke("remove:trashed");

        var mods = _mods.Where(m => m.Package.Id != id).ToList();
        var profiles = _profiles.Select(p => p with { Order = [.. p.Order.Where(x => x != id)], Enabled = p.Enabled.Where(x => x != id).ToHashSet(), Choices = p.Choices.ContainsKey(id) ? p.Choices.Where(c => c.Key != id).ToDictionary() : p.Choices }).ToList();
        try
        {
            WriteLibrary(mods);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (trashed is not null) MoveFolder(trashed, folder);
            throw;
        }
        SetMods(mods);
        _profiles = profiles;
        Fault?.Invoke("remove:library-saved");
        try
        {
            WriteProfiles(profiles);
        }
        finally
        {
            // A folder that cannot be deleted now stays in trash/ and is removed by the next Load.
            if (trashed is not null) TryDeleteChild(trashed, TrashRoot);
        }
    }

    // ---------------------------------------------------------------- checks

    private bool IsFolderNameTaken(string candidate) =>
        _mods.Any(m => m.Package.FolderName.Equals(candidate, StringComparison.OrdinalIgnoreCase))
        || Directory.Exists(ModFolder(candidate)) || File.Exists(ModFolder(candidate)) || Directory.Exists(Path.Combine(ReplacedRoot, candidate));

    private string CheckStagingFolder(string stagingFolder)
    {
        if (string.IsNullOrWhiteSpace(stagingFolder)) throw new ArgumentException(Tr("没有给出临时文件夹。"), nameof(stagingFolder)).ForPlayer();
        var staging = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingFolder));
        if (!SafeFolders.IsDirectChild(staging, StagingRoot) || !Directory.Exists(staging) || SafeFolders.IsLink(staging) || SafeFolders.IsLink(StagingRoot))
            throw new ArgumentException(Trf($"{stagingFolder} 不是管理器给出的临时文件夹，或者已经不存在。没有导入任何文件。"), nameof(stagingFolder)).ForPlayer();
        return staging;
    }

    /// <summary>In a mod the files of UE4SS, ronbank and ReShade are only remembered by name; what is installed comes from <see cref="Loader"/>, <see cref="BankLoader"/> and <see cref="ReShade"/>.</summary>
    private static IReadOnlyList<ModFile> CheckNoLoaderFiles(IReadOnlyList<ModFile> files)
    {
        if (files?.FirstOrDefault(f => f is not null && StoreFormat.IsInstalledLoader(f)) is { } file)
            throw new ArgumentException(Trf($"{LoaderKind.Of(file.Kind)!.Name} 自己的文件不能作为 Mod 的一部分安装：{file.LibraryPath}。没有改动任何文件。"), nameof(files)).ForPlayer();
        return files!;
    }

    private static List<ModFile> CheckFileList(IReadOnlyList<ModFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var result = new List<ModFile>(files.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            if (file is null) throw new ArgumentException(Tr("文件列表里有空项。没有改动任何文件。"), nameof(files)).ForPlayer();
            if (!SafePath.TryNormalize(file.LibraryPath, out var path, out var reason)) throw new ArgumentException(reason + Tr("。没有改动任何文件。"), nameof(files)).ForPlayer();
            // The other two are written and removed on the way to it.
            if (new[] { "", ".tmp", ".bak" }.Any(end => path.Equals(StoreFormat.ModMetaFileName + end, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(Trf($"{StoreFormat.ModMetaFileName} 这个文件名由管理器自己使用，Mod 里不能有同名文件。没有改动任何文件。"), nameof(files)).ForPlayer();
            if (!seen.Add(path)) throw new ArgumentException(Trf($"文件列表里有重复的路径：{path}。没有改动任何文件。"), nameof(files)).ForPlayer();
            if (file.Size < 0) throw new ArgumentException(Trf($"文件大小不对：{path}。没有改动任何文件。"), nameof(files)).ForPlayer();
            result.Add(path == file.LibraryPath ? file : file with { LibraryPath = path });
        }
        return [.. CopyMarks.Repair(result)];
    }

    /// <summary>
    /// Every selected file must be a real file inside the staging folder with exactly the listed size. Files the user
    /// left out are only remembered by name; they are not in the staging folder. Fills in the hashes.
    /// </summary>
    private static List<ModFile> CheckStagedFiles(string staging, IReadOnlyList<ModFile> files)
    {
        var result = CheckFileList(files);
        // None of them has to be in use: a mod with nothing to install is kept as well.
        if (result.Count == 0) throw new ArgumentException(Tr("没有选中任何文件。没有导入任何文件。"), nameof(files)).ForPlayer();
        var realFolders = new HashSet<string>(StringComparer.Ordinal);
        for (var n = 0; n < result.Count; n++)
        {
            var file = result[n];
            if (file.Sha256 is not null || file.IsBroken) result[n] = file with { Sha256 = null, IsBroken = false };
            // One that could not be unpacked is on record as missing, so that the mod is not taken for complete.
            if (!file.InLibrary || file.IsBroken) continue;
            var segments = file.LibraryPath.Split('/');
            var current = staging;
            // A link anywhere on the way would let a listed path point outside the staging folder.
            for (var i = 0; i < segments.Length - 1; i++)
            {
                current = Path.Combine(current, segments[i]);
                if (realFolders.Contains(current)) continue;
                var folder = new DirectoryInfo(current);
                if (!folder.Exists) throw new IOException(Trf($"临时文件夹里缺少文件：{file.LibraryPath}。没有导入，库没有变化。")).ForPlayer();
                if (SafeFolders.IsLink(folder)) throw new IOException(Trf($"临时文件夹里的 {file.LibraryPath} 经过一个链接，可能指向别处。没有导入，库没有变化。")).ForPlayer();
                realFolders.Add(current);
            }
            var info = new FileInfo(Path.Combine(current, segments[^1]));
            if (!info.Exists) throw new IOException(Trf($"临时文件夹里缺少文件：{file.LibraryPath}。没有导入，库没有变化。")).ForPlayer();
            if (SafeFolders.IsLink(info)) throw new IOException(Trf($"临时文件夹里的 {file.LibraryPath} 是一个链接，不是普通文件。没有导入，库没有变化。")).ForPlayer();
            if (info.Length != file.Size) throw new IOException(Trf($"文件大小和预期不一致：{file.LibraryPath}（预期 {file.Size} 字节，实际 {info.Length} 字节），解压可能不完整。没有导入，库没有变化。")).ForPlayer();
            if (StoreFormat.IsHashed(file))
            {
                using var content = info.OpenRead();
                result[n] = file with { Sha256 = Convert.ToHexStringLower(SHA256.HashData(content)) };
            }
        }
        return result;
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
