using RonMods.Contracts;

namespace RonMods.Library;

// Our one copy each of UE4SS, ronbank and ReShade, see LoaderKind.
//   <LibraryRoot>/<role>/            its files and its own ronmods-mod.json with "role": "<role>"
//   <LibraryRoot>/<role>-replaced/   the old copy while a new one is put in. Not in replaced/, where a mod whose
//                                    folder is called ue4ss, ronbank or reshade would use the same name. When a
//                                    folder of the player has this name, ours gets a longer one. Its record tells.
//   <LibraryRoot>/ue4ss-empty/       an empty enabled.txt, see EmptyFile
// library.json repeats the entry, so that the copy stays known while the library's drive is away. An older program
// drops it from there when it saves; the folder then brings it back.
public sealed partial class ModStore
{
    private Dictionary<LoaderKind, StoredMod> _loaders = [];

    private string LoaderFolder(LoaderKind kind) => Path.Combine(_libraryRoot, kind.Role);
    private string LoaderParked(LoaderKind kind) => Path.Combine(_libraryRoot, kind.Role + "-replaced");

    /// <summary>Old copies that a change put aside, by the record in them. A folder without it only has the name, and is not ours to touch.</summary>
    private List<string> ParkedLoaders(LoaderKind kind) => !Directory.Exists(_libraryRoot) ? [] :
        [.. Directory.GetDirectories(_libraryRoot, kind.Role + "-replaced*").Where(f => IsParkedName(Path.GetFileName(f), kind.Role + "-replaced") && !SafeFolders.IsLink(f) && ReadMetaFile(f)?.Role == kind.Role)];

    /// <summary>The two names a folder gets when it is put aside. "Foo - Copy" is what the player made of it, whatever the record in it says.</summary>
    private static bool IsParkedName(string name, string usual) => name.Equals(usual, StringComparison.OrdinalIgnoreCase)
        || (name.StartsWith(usual + "-", StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(name[(usual.Length + 1)..], "N", out _));

    /// <summary>With its files, though its record may be damaged. Where the folder itself is gone this can be all that is left.</summary>
    private static bool HasFilesOf(string folder, StoredMod stored) => stored.Package.Files.Where(f => f.InLibrary).Any(f => File.Exists(Path.Combine(folder, f.LibraryPath.Replace('/', Path.DirectorySeparatorChar))));

    private string EmptyFolder => Path.Combine(_libraryRoot, "ue4ss-empty");

    public ModPackage? Loader => _loaders.GetValueOrDefault(LoaderKind.Ue4ss)?.Package;
    public ModPackage? BankLoader => _loaders.GetValueOrDefault(LoaderKind.Ronbank)?.Package;
    public ModPackage? ReShade => _loaders.GetValueOrDefault(LoaderKind.ReShade)?.Package;

    public ModPackage SetLoader(string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files) => Set(LoaderKind.Ue4ss, stagingFolder, version, source, files);
    public ModPackage SetBankLoader(string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files) => Set(LoaderKind.Ronbank, stagingFolder, version, source, files);
    public ModPackage SetReShade(string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files) => Set(LoaderKind.ReShade, stagingFolder, version, source, files);
    public void RemoveLoader() => Remove(LoaderKind.Ue4ss);
    public void RemoveBankLoader() => Remove(LoaderKind.Ronbank);
    public void RemoveReShade() => Remove(LoaderKind.ReShade);

    private ModPackage Set(LoaderKind kind, string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(files);
        using var storeLock = Begin(LibraryName);
        RequireLibrary();
        var staging = CheckStagingFolder(stagingFolder);
        var targets = new HashSet<InstallTarget>();
        foreach (var file in files)
        {
            if (file is null || !kind.IsPart(file))
                throw new ArgumentException(Trf($"这个文件不能作为 {kind.Name} 的一部分：{file?.LibraryPath}。{kind.Name} 没有更换，文件没有动。"), nameof(files)).ForPlayer();
            if (!targets.Add(file.Target!))
                throw new ArgumentException(Trf($"{kind.Name} 里有多个文件要装到同一个位置：{file.Target!.RelativePath}。{kind.Name} 没有更换，文件没有动。"), nameof(files)).ForPlayer();
        }
        if (!kind.IsUsable(files))
            throw new ArgumentException(Trf($"{kind.Name} 里没有 {kind.MainFile}，不能用。{kind.Name} 没有更换，文件没有动。"), nameof(files)).ForPlayer();
        var checkedFiles = CheckStagedFiles(staging, files);

        var hasFolder = CheckLoaderFolder(kind, Tr("更换"));
        var left = ParkedLoaders(kind);
        if (hasFolder) foreach (var folder in left) SafeFolders.DeleteChild(folder, _libraryRoot); // by an earlier run whose cleanup failed
        else if (left.Count > 0) throw new IOException(Trf($"上一次更换 {kind.Name} 没有收尾，这次没有更换，文件没有动。请重新启动管理器后再试。")).ForPlayer();

        var package = new ModPackage(kind.Id, kind.Name, kind.Role, version, source, DateTimeOffset.Now, checkedFiles, null);
        var stored = new StoredMod(package, Guid.NewGuid()) { Extra = _loaders.GetValueOrDefault(kind)?.Extra };
        var loaders = new Dictionary<LoaderKind, StoredMod>(_loaders) { [kind] = stored };
        var parked = LoaderParked(kind);
        if (Directory.Exists(parked)) parked += $"-{Guid.NewGuid():N}";
        SwapIn(stored, staging, LoaderFolder(kind), parked, kind.Step, () => WriteLibrary(_mods, loaders), () => _loaders = loaders);
        return package;
    }

    private void Remove(LoaderKind kind)
    {
        using var storeLock = Begin(LibraryName);
        RequireLibrary();
        if (!_loaders.ContainsKey(kind)) return;
        string? trashed = null;
        if (CheckLoaderFolder(kind, Tr("移除")))
        {
            // An old copy that is still parked would come back at the next start.
            foreach (var folder in ParkedLoaders(kind)) SafeFolders.DeleteChild(folder, _libraryRoot);
            Directory.CreateDirectory(TrashRoot);
            trashed = Path.Combine(TrashRoot, $"{kind.Role}-{Guid.NewGuid():N}");
            try { MoveFolder(LoaderFolder(kind), trashed); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new IOException(Trf($"库里的 {kind.Name} 正被其他程序使用，所以没有移除，记录和文件都没有动。请关闭游戏后再试。"), e).ForPlayer();
            }
        }
        Fault?.Invoke(kind.Step + "-remove:trashed");
        var loaders = _loaders.Where(l => l.Key != kind).ToDictionary();
        try
        {
            WriteLibrary(_mods, loaders);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (trashed is not null) MoveFolder(trashed, LoaderFolder(kind));
            throw;
        }
        _loaders = loaders;
        Fault?.Invoke(kind.Step + "-remove:library-saved");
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
                throw new InvalidOperationException(Trf($"Mod 库里的文件夹 {EmptyFolder} 是一个链接，不是普通文件夹，所以没有使用它，文件没有动。请手动删除这个链接后再试。")).ForPlayer();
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
    private bool CheckLoaderFolder(LoaderKind kind, string action)
    {
        foreach (var folder in new[] { LoaderFolder(kind), LoaderParked(kind) })
            if (SafeFolders.IsLink(folder))
                throw new InvalidOperationException(Trf($"Mod 库里的文件夹 {folder} 是一个链接，不是普通文件夹，所以没有{action} {kind.Name}，文件没有动。请手动删除这个链接后再试。")).ForPlayer();
        return Directory.Exists(LoaderFolder(kind));
    }

    private static StoredMod? ReadLoader(LoaderKind kind, ModDto? entry, List<string> warnings, ref bool dirty)
    {
        if (entry is null) return null;
        var loader = StoreFormat.LoaderFromDto(kind, entry, out var dropped);
        if (loader is null) warnings.Add(Trf($"Mod 库记录里关于 {kind.Name} 的内容不合规，已忽略。文件没有动。"));
        else if (dropped > 0) warnings.Add(Trf($"Mod 库记录里有 {dropped} 个 {kind.Name} 文件的路径或类型不合规，已从记录中去掉，这些文件不会被安装。"));
        dirty |= loader is null || dropped > 0;
        return loader;
    }

    /// <summary>
    /// Finishes or undoes an interrupted Set and finds the copy again when library.json does not know it. Folders
    /// only ever arrive here complete, so a description in the folder that differs from the record is the newer one.
    /// </summary>
    private StoredMod? ReconcileLoader(LoaderKind kind, StoredMod? recorded, List<string> warnings, ref bool dirty)
    {
        var live = LoaderFolder(kind);
        if (SafeFolders.IsLink(live))
        {
            warnings.Add(Trf($"Mod 库里的 {kind.Name} 文件夹 {live} 是一个链接，不是普通文件夹。没有动它，也不会使用它。"));
            return null;
        }
        var old = ParkedLoaders(kind);
        if (old.Count == 0 && recorded is not null && !Directory.Exists(live) && LoaderParked(kind) is var named && Directory.Exists(named) && !SafeFolders.IsLink(named) && HasFilesOf(named, recorded)) old.Add(named);
        if (old is [var parked, ..] && !Directory.Exists(live))
        {
            MoveFolder(parked, live);
            warnings.Add(Trf($"上次更换 {kind.Name} 时被中断，已恢复为更换前的版本，文件完整。需要的话请重新更换一次。"));
        }
        if (!Directory.Exists(live))
        {
            if (recorded is not null) warnings.Add(Trf($"Mod 库里的 {kind.Name} 文件夹 {live} 找不到了，暂时无法安装 {kind.Name}。请重新拖入 {kind.Download}。"));
            return recorded;
        }

        var found = ReadMetaFile(live) is { } file && file.Role == kind.Role ? StoreFormat.LoaderFromDto(kind, file.Mod, out _) : null;
        if (found is not null && found.Revision != recorded?.Revision)
        {
            warnings.Add(recorded is null
                ? Trf($"已按文件夹里的信息找回库里的 {kind.Name}，文件完整。")
                : Trf($"上次更换 {kind.Name} 在最后一步被中断，新版本的文件已经完整，已完成更换。"));
            recorded = found;
            dirty = true;
        }
        else if (recorded is not null) RestoreMeta(live, recorded);
        else warnings.Add(Trf($"Mod 库里的 {kind.Name} 文件夹 {live} 缺少可用的记录，不会使用它，文件没有动。请重新拖入 {kind.Download}。"));

        foreach (var folder in old) TryDeleteChild(folder, _libraryRoot);
        return recorded;
    }
}
