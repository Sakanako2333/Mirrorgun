using RonMods.Contracts;

namespace RonMods.Library;

// Our one copy of UE4SS.
//   <LibraryRoot>/ue4ss/            its files and its own ronmods-mod.json with "role": "ue4ss"
//   <LibraryRoot>/ue4ss-replaced/   the old copy while SetLoader is running. Not in replaced/, where a mod whose
//                                   folder is called ue4ss would use the same name.
//   <LibraryRoot>/ue4ss-empty/      an empty enabled.txt, see EmptyFile
// library.json repeats the entry, so that the copy stays known while the library's drive is away. An older program
// drops it from there when it saves; the folder then brings it back.
public sealed partial class ModStore
{
    private const string LoaderName = "UE4SS";

    private StoredMod? _loader;

    private string LoaderFolder => Path.Combine(_libraryRoot, StoreFormat.LoaderRole);
    private string LoaderParked => Path.Combine(_libraryRoot, "ue4ss-replaced");
    private string EmptyFolder => Path.Combine(_libraryRoot, "ue4ss-empty");

    public ModPackage? Loader => _loader?.Package;

    public ModPackage SetLoader(string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(files);
        using var storeLock = Begin(LibraryName);
        RequireLibrary();
        var staging = CheckStagingFolder(stagingFolder);
        var targets = new HashSet<InstallTarget>();
        foreach (var file in files)
        {
            if (file is null || !StoreFormat.IsLoaderFile(file))
                throw new ArgumentException(Trf($"这个文件不能作为 UE4SS 的一部分：{file?.LibraryPath}。UE4SS 没有更换，文件没有动。"), nameof(files)).ForPlayer();
            if (!targets.Add(file.Target!))
                throw new ArgumentException(Trf($"UE4SS 里有多个文件要装到同一个位置：{file.Target!.RelativePath}。UE4SS 没有更换，文件没有动。"), nameof(files)).ForPlayer();
        }
        var checkedFiles = CheckStagedFiles(staging, files);

        var hasFolder = CheckLoaderFolder(Tr("更换"));
        if (hasFolder) SafeFolders.DeleteChild(LoaderParked, _libraryRoot); // left by an earlier run whose cleanup failed
        else if (Directory.Exists(LoaderParked)) throw new IOException(Tr("上一次更换 UE4SS 没有收尾，这次没有更换，文件没有动。请重新启动管理器后再试。")).ForPlayer();

        var package = new ModPackage(IModStore.LoaderId, LoaderName, StoreFormat.LoaderRole, version, source, DateTimeOffset.Now, checkedFiles, null);
        var stored = new StoredMod(package, Guid.NewGuid()) { Extra = _loader?.Extra };
        SwapIn(stored, staging, LoaderFolder, LoaderParked, "loader", () => WriteLibrary(_mods, stored), () => _loader = stored);
        return package;
    }

    public void RemoveLoader()
    {
        using var storeLock = Begin(LibraryName);
        RequireLibrary();
        if (_loader is null) return;
        string? trashed = null;
        if (CheckLoaderFolder(Tr("移除")))
        {
            // An old copy that is still parked would come back at the next start.
            SafeFolders.DeleteChild(LoaderParked, _libraryRoot);
            Directory.CreateDirectory(TrashRoot);
            trashed = Path.Combine(TrashRoot, $"{StoreFormat.LoaderRole}-{Guid.NewGuid():N}");
            try { MoveFolder(LoaderFolder, trashed); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new IOException(Tr("库里的 UE4SS 正被其他程序使用，所以没有移除，记录和文件都没有动。请关闭游戏后再试。"), e).ForPlayer();
            }
        }
        Fault?.Invoke("loader-remove:trashed");
        try
        {
            WriteLibrary(_mods, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (trashed is not null) MoveFolder(trashed, LoaderFolder);
            throw;
        }
        _loader = null;
        Fault?.Invoke("loader-remove:library-saved");
        if (trashed is not null) TryDeleteChild(trashed, TrashRoot);
    }

    public string EmptyFile
    {
        get
        {
            if (!_loaded) throw NotLoaded();
            RequireLibrary();
            var path = Path.Combine(EmptyFolder, Ue4ssPaths.EnabledFile);
            if (IsGood()) return path;
            using var storeLock = AcquireLock();
            if (IsGood()) return path;
            if (SafeFolders.IsLink(EmptyFolder))
                throw new InvalidOperationException(Trf($"mod 库里的文件夹 {EmptyFolder} 是一个链接，不是普通文件夹，所以没有使用它，文件没有动。请手动删除这个链接后再试。")).ForPlayer();
            Directory.CreateDirectory(EmptyFolder);
            // Deleted and made anew, never emptied: behind a link that would clear a file somewhere else.
            var info = new FileInfo(path);
            if (OperatingSystem.IsWindows() && info.Exists && !SafeFolders.IsLink(info) && info.IsReadOnly) info.IsReadOnly = false;
            Retry.File(() => File.Delete(path));
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            return path;

            bool IsGood() => new FileInfo(path) is { Exists: true, Length: 0 } file && !SafeFolders.IsLink(file) && !SafeFolders.IsLink(EmptyFolder);
        }
    }

    /// <summary>True when there is a folder. Refuses a link: what it points at is not ours.</summary>
    private bool CheckLoaderFolder(string action)
    {
        foreach (var folder in new[] { LoaderFolder, LoaderParked })
            if (SafeFolders.IsLink(folder))
                throw new InvalidOperationException(Trf($"mod 库里的文件夹 {folder} 是一个链接，不是普通文件夹，所以没有{action} UE4SS，文件没有动。请手动删除这个链接后再试。")).ForPlayer();
        return Directory.Exists(LoaderFolder);
    }

    private static StoredMod? ReadLoader(LibraryFile? file, List<string> warnings, ref bool dirty)
    {
        if (file?.Loader is null) return null;
        var loader = StoreFormat.LoaderFromDto(file.Loader, out var dropped);
        if (loader is null) warnings.Add(Tr("mod 库记录里关于 UE4SS 的内容不合规，已忽略。文件没有动。"));
        else if (dropped > 0) warnings.Add(Trf($"mod 库记录里有 {dropped} 个 UE4SS 文件的路径或类型不合规，已从记录中去掉，这些文件不会被安装。"));
        dirty |= loader is null || dropped > 0;
        return loader;
    }

    /// <summary>
    /// Finishes or undoes an interrupted SetLoader and finds the copy again when library.json does not know it. Folders
    /// only ever arrive here complete, so a description in the folder that differs from the record is the newer one.
    /// </summary>
    private StoredMod? ReconcileLoader(StoredMod? recorded, List<string> warnings, ref bool dirty)
    {
        if (SafeFolders.IsLink(LoaderFolder) || SafeFolders.IsLink(LoaderParked))
        {
            warnings.Add(Trf($"mod 库里的 UE4SS 文件夹 {LoaderFolder} 是一个链接，不是普通文件夹。没有动它，也不会使用它。"));
            return null;
        }
        if (Directory.Exists(LoaderParked) && !Directory.Exists(LoaderFolder))
        {
            MoveFolder(LoaderParked, LoaderFolder);
            warnings.Add(Tr("上次更换 UE4SS 时被中断，已恢复为更换前的版本，文件完整。需要的话请重新更换一次。"));
        }
        if (!Directory.Exists(LoaderFolder))
        {
            if (recorded is not null) warnings.Add(Trf($"mod 库里的 UE4SS 文件夹 {LoaderFolder} 找不到了，暂时无法安装 UE4SS。请重新拖入 UE4SS 的压缩包。"));
            return recorded;
        }

        var found = ReadMetaFile(LoaderFolder) is { Role: StoreFormat.LoaderRole } file ? StoreFormat.LoaderFromDto(file.Mod, out _) : null;
        if (found is not null && found.Revision != recorded?.Revision)
        {
            warnings.Add(recorded is null
                ? Tr("已按文件夹里的信息找回库里的 UE4SS，文件完整。")
                : Tr("上次更换 UE4SS 在最后一步被中断，新版本的文件已经完整，已完成更换。"));
            recorded = found;
            dirty = true;
        }
        else if (recorded is not null) RestoreMeta(LoaderFolder, recorded);
        else warnings.Add(Trf($"mod 库里的 UE4SS 文件夹 {LoaderFolder} 缺少可用的记录，不会使用它，文件没有动。请重新拖入 UE4SS 的压缩包。"));

        if (Directory.Exists(LoaderParked)) TryDeleteChild(LoaderParked, _libraryRoot);
        return recorded;
    }
}
