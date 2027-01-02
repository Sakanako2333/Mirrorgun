using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using RonMods.Contracts;

namespace RonMods.Library;

/// <summary>
/// The mod library on disk.
/// <code>
/// &lt;DataRoot&gt;/settings.json, library.json, profiles.json   each with a .bak (the version before the last save)
/// &lt;LibraryRoot&gt;/mods/&lt;FolderName&gt;/...                   the files of one mod, plus ronmods-mod.json
/// &lt;LibraryRoot&gt;/staging/&lt;instance&gt;-&lt;n&gt;/                 extraction folders handed out by CreateStagingFolder
/// &lt;LibraryRoot&gt;/replaced/&lt;FolderName&gt;/                  the old files of a mod while ReplaceMod is running
/// &lt;LibraryRoot&gt;/trash/                                  folders on their way to being deleted
/// &lt;LibraryRoot&gt;/ue4ss/, ue4ss-replaced/, ue4ss-empty/     our copy of UE4SS; see ModStore.Loader.cs
/// &lt;LibraryRoot&gt;/ronbank/, ronbank-replaced/               our copy of ronbank; the same
/// &lt;LibraryRoot&gt;/reshade/, reshade-replaced/               our copy of ReShade; the same
/// </code>
/// ronmods-mod.json repeats the library entry of its mod (id, name, version, source, file list with targets), so
/// when library.json and its .bak are both unusable the library is rebuilt from the folders with ids intact and
/// profiles keep working. A folder without that file is taken back as a mod with a new id whose files have kind
/// Unknown and no target: it is kept and visible, but must be imported again before it can be installed.
///
/// The library root carries a marker file, ronmods-library.json, with an id. Nothing is ever cleaned up, recovered,
/// taken over or rebuilt in a folder without that marker, and the marker is only written into a folder that is new
/// or empty. A folder the player picks that has other content gets a folder of ours inside it and that one is
/// used (see <see cref="LibraryLocation.Resolve"/>); Settings.LibraryRoot then holds the real path.
/// originals/ and set-aside/ in the root belong to the deployment engine and are never touched here.
///
/// When the library folder is not there at start although mods are recorded (drive unplugged, folder moved), no new
/// library is created at that path: the mods stay listed, a warning explains it, and everything that would write
/// into the library is refused until the folder is back or another place is picked. The same goes for a marker with
/// a different id than the recorded one (another drive got the letter): its folders may have the names of ours, so
/// the records are not paired with them. The mods stay listed until the right library returns; the player can also
/// take the other one on (<see cref="AdoptLibrary"/>, or by picking another place and then this one again).
/// <see cref="LibraryProblem"/> reads the marker again each time, and so does every operation that writes or deletes.
/// A library that was not usable at Load has to be loaded again once it is back: Load is what recovers and reconciles.
///
/// LibraryRoot can be changed through SaveSettings when the current root holds no mod folder, no originals and no
/// set-aside files, or when the new place already is a library of ours; the store then reads everything again from
/// the new place. <see cref="MoveLibrary"/> takes a library that is in use to another folder, see ModStore.Move.cs.
/// The default is the folder beside the program. A library that is still at the default of older versions keeps its
/// place in the settings until it is moved.
/// library-location.json in the data folder repeats path and id, so losing settings.json does not lose the library.
/// </summary>
public sealed partial class ModStore : IModStore, IDisposable
{
    private const string SettingsName = "settings.json";
    private const string LibraryName = "library.json";
    private const string ProfilesName = "profiles.json";
    private const string PointerName = "library-location.json";
    private static string DefaultProfileName => Tr("默认方案");

    private readonly IAppPaths _paths;
    private readonly Dictionary<string, FileStamp> _stamps = new(StringComparer.Ordinal);
    private readonly string _instance = Guid.NewGuid().ToString("N");

    private AppSettings _settings = new();
    private Dictionary<string, JsonElement>? _settingsExtra;
    private List<StoredMod> _mods = [];
    private IReadOnlyList<ModPackage> _modsView = [];
    private List<Profile> _profiles = [];
    private List<string> _warnings = [];
    private string _libraryRoot = string.Empty;
    /// <summary>Id of the library the records belong to. Not necessarily the one that is at the root right now.</summary>
    private Guid? _libraryId;
    /// <summary>Load found the library usable and has recovered and reconciled it.</summary>
    private bool _ready;
    /// <summary>Why no library could be created at the root, when that is what Load tried.</summary>
    private string? _createProblem;
    /// <summary>Old folders of finished replaces; deleted only after the record that no longer needs them is saved.</summary>
    private readonly List<string> _parkedDone = [];
    /// <summary>Revision of every mod this instance added, for <see cref="RemoveModIfUnchanged"/>.</summary>
    private readonly Dictionary<Guid, (Guid Revision, Guid? LibraryId)> _added = [];
    private bool _loaded;
    private FileStream? _stagingLock;
    private int _stagingCounter;

    /// <summary>Test hook, called with a step name at the points where a crash or a disk error matters.</summary>
    internal Action<string>? Fault { get; set; }
    internal DiskRetry Retry { get; set; } = DiskRetry.Default;

    public ModStore(IAppPaths paths) => _paths = paths ?? throw new ArgumentNullException(nameof(paths));

    public AppSettings Settings => _settings;
    public IReadOnlyList<ModPackage> Mods => _modsView;
    public IReadOnlyList<Profile> Profiles => _profiles;
    public Profile ActiveProfile => _profiles.FirstOrDefault(p => p.Id == _settings.ActiveProfileId) ?? throw NotLoaded();
    public string LibraryRoot => _loaded ? _libraryRoot : throw NotLoaded();
    public IReadOnlyList<string> LoadWarnings => _warnings;

    private string DataFile(string name) => Path.Combine(_paths.DataRoot, name);
    private string ModsRoot => Path.Combine(_libraryRoot, "mods");
    private string StagingRoot => Path.Combine(_libraryRoot, "staging");
    private string ReplacedRoot => Path.Combine(_libraryRoot, "replaced");
    private string TrashRoot => Path.Combine(_libraryRoot, "trash");
    private string ModFolder(string folderName) => Path.Combine(ModsRoot, folderName);

    private static InvalidOperationException NotLoaded() => new(Tr("Mod 库还没有读取，请先调用 Load。"));

    public void Dispose()
    {
        _stagingLock?.Dispose();
        _stagingLock = null;
    }

    // ---------------------------------------------------------------- load

    public void Load()
    {
        Directory.CreateDirectory(_paths.DataRoot);
        using var storeLock = AcquireLock();
        if (_loaded && !_ready) Dispose(); // the staging lock was opened on a drive that has been away since
        LoadLocked(OpenMove.Settle);
    }

    public string? LibraryProblem => !_loaded ? Tr("Mod 库还没有读取。")
        : Diagnose() ?? (_ready ? null : Trf($"Mod 库文件夹 {_libraryRoot} 现在可以访问了，但管理器还没有重新读取它，所以暂时不能导入、更新或删除。请点“刷新”。"));

    public bool IsOtherLibrary =>
        _loaded && LibraryLocation.ReadMarker(_libraryRoot) is { Exists: true, Id: { } found } && _libraryId is { } expected && found != expected;

    /// <summary>What is wrong with the library folder right now, from the disk; null when it is the library the records belong to.</summary>
    private string? Diagnose()
    {
        var root = _libraryRoot;
        var marker = LibraryLocation.ReadMarker(root);
        if (marker.Exists)
            return marker.Id is { } found && _libraryId is { } expected && found != expected
                ? Trf($"{root} 里现在是另一个 Mod 库，不是列表里这些 Mod 所在的那个（可能换了一块硬盘，或文件夹被替换过）。为了不弄错文件，管理器不会在里面导入、更新或删除任何东西；列表里的 Mod 都保留着。接回原来的硬盘后点“刷新”即可。如果确实想以后都用现在这个库，点“改用这个库”。")
                : null;
        if (_createProblem is not null) return _createProblem;
        return LibraryLocation.IsMissingOrEmpty(root)
            // The real library may come back (a drive that is not plugged in). Creating an empty one here would hide that.
            ? Trf($"找不到 Mod 库文件夹 {root}，可能是所在的硬盘没有接上，或者文件夹被移走了。列表里的 Mod 都保留着，但现在无法安装、导入或删除。接上硬盘后点“刷新”即可；如果已经把它搬到别处，请在设置里选择新的位置。")
            : Trf($"{root} 里有别的文件，而且没有 Mod 库的标记文件（{LibraryLocation.MarkerFileName}），所以管理器不会在里面读写任何东西。请在设置里选择另一个文件夹作为 Mod 库，可以新建一个空文件夹。");
    }

    /// <summary>
    /// Takes the library that is at the root now as the one to use, although the records were made with another. Mods
    /// whose folder is not in it stay listed as missing; a folder that holds a different mod is listed as that mod.
    /// </summary>
    public void AdoptLibrary()
    {
        using var storeLock = Begin(SettingsName, LibraryName, ProfilesName);
        if (LibraryLocation.ReadMarker(_libraryRoot) is not { Exists: true, Id: { } found } || found == _libraryId) return;
        var previous = _libraryId;
        _libraryId = found;
        try { WriteSettings(_settings); }
        catch { _libraryId = previous; throw; }
        Dispose();
        WritePointer();
        LoadLocked();
    }

    private void LoadLocked(OpenMove openMove = OpenMove.Leave)
    {
        var warnings = new List<string>();

        // Everything is read into locals first; a file from a newer version throws here and leaves this instance as it was.
        var settingsFile = ReadWithFallback(SettingsName, Tr("设置"), StoreJsonContext.Readable.SettingsFile, f => f.Format >= 1, warnings, out _, out _);
        var libraryFile = ReadWithFallback(LibraryName, Tr("Mod 库记录"), StoreJsonContext.Readable.LibraryFile, f => f.Format >= 1 && f.Mods is not null, warnings, out var libraryRecovered, out var libraryLost);
        var profilesFile = ReadWithFallback(ProfilesName, Tr("配置方案"), StoreJsonContext.Readable.ProfilesFile, f => f.Format >= 1 && f.Profiles is not null, warnings, out var profilesRecovered, out _);

        var settings = new AppSettings();
        if (settingsFile is not null)
        {
            settings = new AppSettings
            {
                GameRoot = settingsFile.GameRoot,
                LibraryRoot = settingsFile.LibraryRoot,
                ActiveProfileId = settingsFile.ActiveProfileId,
                LastDeployedBuildId = settingsFile.LastDeployedBuildId,
                EnableAfterImport = settingsFile.EnableAfterImport,
                Language = settingsFile.Language,
                Theme = settingsFile.Theme,
                HighestPriorityFirst = settingsFile.HighestPriorityFirst,
                ColumnWidths = settingsFile.ColumnWidths,
                Window = WindowDto.Read(settingsFile.Window),
                AutoUpdate = settingsFile.AutoUpdate ?? true,
                AutoCheckMods = settingsFile.AutoCheckMods ?? true,
                GitHubMirrorMode = settingsFile.GitHubMirrorMode,
                GitHubMirrorUrl = settingsFile.GitHubMirrorUrl,
                LibraryStaysAt = settingsFile.LibraryStaysAt,
                PatchesFollowOrder = settingsFile.PatchesFollowOrder,
                IgnoredVortexRecords = settingsFile.IgnoredVortexRecords,
                MigratedMods = settingsFile.MigratedMods ?? [],
                RestoreAfterMigration = settingsFile.RestoreAfterMigration,
                AsksForHandPlaced = settingsFile.AsksForHandPlaced,
                DismissedNotices = settingsFile.DismissedNotices?.OfType<string>().ToArray(),
            };
            if (settings.LibraryRoot is not null && !Path.IsPathFullyQualified(settings.LibraryRoot))
            {
                warnings.Add(Trf($"设置里的 Mod 库文件夹“{settings.LibraryRoot}”不是完整路径，已改用默认位置。"));
                settings = settings with { LibraryRoot = null };
            }
            // Records of a real library that were copied to try something with them still name it.
            else if (settings.LibraryRoot is { } recorded && !MayUse(recorded)) settings = settings with { LibraryRoot = null };
            // The same for the game. Otherwise the program would wait for the folder in which the records have mods.
            if (_paths.OnlyInside is not null && settings.GameRoot is { } game && !(Path.IsPathFullyQualified(game) && MayUse(game))) settings = settings with { GameRoot = null };
        }
        _settingsExtra = settingsFile?.Extra;

        var libraryDirty = libraryRecovered;
        var mods = ReadMods(libraryFile, warnings, ref libraryDirty);
        var loaders = new Dictionary<LoaderKind, StoredMod>();
        foreach (var kind in LoaderKind.All)
            if (ReadLoader(kind, kind.EntryIn(libraryFile), warnings, ref libraryDirty) is { } recorded) loaders[kind] = recorded;

        var settingsDirty = false;
        FollowMove(openMove, ref settings, settingsFile?.LibraryId, warnings, ref settingsDirty);
        LocateLibrary(ref settings, settingsFile?.LibraryId, mods.Count > 0 || loaders.Count > 0, warnings, ref settingsDirty);
        _parkedDone.Clear();
        if (_ready)
        {
            RecoverInterruptedReplace(mods, warnings, ref libraryDirty);
            ReconcileWithFolders(mods, libraryLost, warnings, ref libraryDirty);
            foreach (var kind in LoaderKind.All)
                if (ReconcileLoader(kind, loaders.GetValueOrDefault(kind), warnings, ref libraryDirty) is { } actual) loaders[kind] = actual;
                else loaders.Remove(kind);
        }

        var profilesDirty = profilesRecovered;
        var profiles = ReadProfiles(profilesFile, mods, warnings, ref profilesDirty);
        if (profiles.All(p => p.Id != settings.ActiveProfileId)) settings = settings with { ActiveProfileId = profiles[0].Id };

        StoreFormat.AlignTags(mods);
        _settings = settings;
        SetMods(mods);
        _loaders = loaders;
        _profiles = profiles;
        _warnings = warnings;
        _loaded = true;

        if (_ready) CleanLeftovers(warnings);
        if (settingsDirty) WriteSettings(settings);
        if (_ready) WritePointer();
        FinishMove(warnings);
        if (libraryDirty) WriteLibrary(mods);
        if (profilesDirty) WriteProfiles(profiles);
        // Only now: until the corrected record is on disk, the parked folder is what tells the next start about it.
        foreach (var parked in _parkedDone) TryDeleteChild(parked, ReplacedRoot);
        _parkedDone.Clear();
    }

    /// <summary>
    /// Decides which folder is the library and whether it may be used. Sets <see cref="_libraryRoot"/>,
    /// <see cref="_libraryId"/> and <see cref="_ready"/>.
    /// </summary>
    private void LocateLibrary(ref AppSettings settings, Guid? recordedId, bool modsRecorded, List<string> warnings, ref bool settingsDirty)
    {
        var pointer = ReadPointer();
        var expected = recordedId;
        string root;
        if (settings.LibraryRoot is not null)
        {
            root = LibraryLocation.Full(settings.LibraryRoot);
        }
        else
        {
            root = LibraryLocation.Full(_paths.DefaultLibraryRoot(settings.GameRoot));
            // No explicit place in the settings, yet the library was last used somewhere else: the settings were lost
            // or reset. Go back there when it is ours, or when it is away and would otherwise be replaced by an empty one.
            if (pointer is { } last && !SafeFolders.SamePath(last.Path, root))
            {
                var there = LibraryLocation.ReadMarker(last.Path);
                var isOurs = there.Exists && (there.Id is null || last.Id is null || there.Id == last.Id);
                var isAway = !Directory.Exists(last.Path) && modsRecorded;
                if (isOurs || isAway)
                {
                    root = LibraryLocation.Full(last.Path);
                    expected = last.Id;
                    settings = settings with { LibraryRoot = root };
                    settingsDirty = true;
                    warnings.Add(Trf($"设置里没有记下 Mod 库的位置，已按上次使用的位置 {root} 找回。"));
                }
            }
        }
        if (pointer is { } same && SafeFolders.SamePath(same.Path, root)) expected ??= same.Id;

        _libraryRoot = root;
        _libraryId = expected;
        _createProblem = null;
        var marker = LibraryLocation.ReadMarker(root);
        if (marker.Exists)
        {
            if (expected is null || marker.Id is null) _libraryId = marker.Id ?? expected;
            else if (marker.Id != expected && !modsRecorded)
            {
                // Nothing is recorded that could be paired with the wrong folder, so there is nothing to wait for.
                warnings.Add(Trf($"{root} 里现在是另一个 Mod 库（可能换了一块硬盘，或文件夹被替换过）。已改用这个库，文件没有改动。"));
                _libraryId = marker.Id;
            }
        }
        else if (LibraryLocation.IsMissingOrEmpty(root) && !(expected is not null && modsRecorded))
        {
            try
            {
                if (settings.LibraryRoot is null && _paths.ProgramFolderProblem(settings.GameRoot) is { } unfit) throw new InvalidOperationException(unfit).ForPlayer();
                var resolved = LibraryLocation.Resolve(root, settings.GameRoot, _paths.GameLocalAppData, _paths.OnlyInside, out _);
                if (!SafeFolders.SamePath(resolved, root))
                {
                    _libraryRoot = root = resolved;
                    settings = settings with { LibraryRoot = resolved };
                    settingsDirty = true;
                }
                _libraryId = LibraryLocation.ReadMarker(root) is { Exists: true } existing ? existing.Id : LibraryLocation.CreateWithMarker(root, Retry);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _libraryId = null;
                _createProblem = e is InvalidOperationException
                    ? e.Message
                    : Trf($"无法创建 Mod 库文件夹 {root}（{e.Message}）。请检查这个位置是否可写，或在设置里选择另一个文件夹。");
            }
        }
        // Another window moved the library: our lock file would keep the old folder in use, and protects nothing in the new one.
        if (_stagingLock is { } held && !SafeFolders.SamePath(Path.GetDirectoryName(held.Name)!, StagingRoot)) Dispose();
        var problem = Diagnose();
        _ready = problem is null;
        if (problem is not null) warnings.Add(problem);
        settingsDirty |= _ready && _libraryId != recordedId;
    }

    private bool MayUse(string folder) => _paths.OnlyInside is not { } only || LibraryLocation.IsInside(folder, only);

    private (string Path, Guid? Id)? ReadPointer()
    {
        try
        {
            var path = DataFile(PointerName);
            if (!File.Exists(path)) return null;
            var file = JsonSerializer.Deserialize(File.ReadAllBytes(path), StoreJsonContext.Readable.LibraryPointerFile);
            return file is { Format: >= 1 and <= StoreFormat.Current, Path: { } target } && Path.IsPathFullyQualified(target) && MayUse(target) ? (target, file.LibraryId) : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void WritePointer()
    {
        if (ReadPointer() is { } current && current.Id == _libraryId && string.Equals(current.Path, _libraryRoot, StringComparison.Ordinal)) return;
        var file = new LibraryPointerFile { Format = StoreFormat.Current, Path = _libraryRoot, LibraryId = _libraryId };
        try
        {
            AtomicFile.Write(DataFile(PointerName), JsonSerializer.SerializeToUtf8Bytes(file, StoreJsonContext.Readable.LibraryPointerFile), null, Retry);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only a convenience for the day settings.json is lost.
        }
    }

    /// <summary>Asked again before every write into the library: the drive may have been swapped since Load.</summary>
    private void RequireLibrary()
    {
        if (LibraryProblem is { } problem) throw new InvalidOperationException(Tr("这次操作没有执行，文件没有变化。") + problem).ForPlayer();
    }

    /// <summary>
    /// Null when the folder is the one this record describes: same mod, same set of files. Otherwise what to tell the
    /// player. Asked before a folder is deleted or replaced, because a folder name alone proves nothing.
    /// </summary>
    private static string? FolderMismatch(string folder, StoredMod stored)
    {
        var meta = ReadMeta(folder);
        if (meta is null)
            return Trf($"“{stored.Package.Name}”的文件夹 {folder} 里没有可用的 {StoreFormat.ModMetaFileName}，无法确认它就是这个 Mod。请点“刷新”后再试。");
        if (meta.Package.Id != stored.Package.Id)
            return Trf($"“{stored.Package.Name}”的文件夹 {folder} 里现在是另一个 Mod（{meta.Package.Name}）。请点“刷新”，列表会按文件夹里实际的内容更正。");
        if (meta.Revision != stored.Revision)
            return Trf($"“{stored.Package.Name}”的文件夹 {folder} 里的文件和记录不是同一个版本。请点“刷新”，记录会按文件夹里实际的内容更正。");
        return null;
    }

    /// <summary>
    /// Current file, else the .bak, else nothing. Damaged files are renamed, never deleted. Throws without touching
    /// anything when a file was written by a newer major format, and when a file cannot be read at all (locked,
    /// no permission): neither case proves the file is bad.
    /// </summary>
    private T? ReadWithFallback<T>(string name, string label, JsonTypeInfo<T> type, Func<T, bool> isUsable, List<string> warnings, out bool recovered, out bool lost)
        where T : class
    {
        recovered = lost = false;
        var path = DataFile(name);
        var backup = AtomicFile.BackupPath(path);
        _stamps[path] = FileStamp.Of(path);

        var currentExists = File.Exists(path);
        var backupExists = File.Exists(backup);
        if (currentExists && TryParse(path, name, type, isUsable) is { } current) return current;

        var fromBackup = backupExists ? TryParse(backup, name + ".bak", type, isUsable) : null;
        if (!currentExists && !backupExists) return null;

        if (currentExists)
        {
            var aside = AtomicFile.SetAside(path, Retry);
            _stamps[path] = default;
            if (fromBackup is not null)
                warnings.Add(Trf($"{label}文件 {name} 已损坏，已改用上一次保存的版本，最近一次改动可能没有保留。损坏的文件改名保存为 {Path.GetFileName(aside)}。"));
        }
        else if (fromBackup is not null)
        {
            warnings.Add(Trf($"{label}文件 {name} 不见了，已改用上一次保存的版本，最近一次改动可能没有保留。"));
        }
        if (fromBackup is not null) { recovered = true; return fromBackup; }

        if (backupExists) AtomicFile.SetAside(backup, Retry);
        lost = true;
        warnings.Add(name switch
        {
            SettingsName => Trf($"设置文件和它的备份都已损坏，已恢复为默认设置。损坏的文件已改名保留在 {_paths.DataRoot}。如果 Mod 库不在默认位置，请在设置里重新选择。"),
            LibraryName => Trf($"Mod 库记录和它的备份都已损坏，损坏的文件已改名保留在 {_paths.DataRoot}。Mod 文件没有动，将按 Mod 库文件夹里的内容重新建立记录。"),
            _ => Trf($"配置方案文件和它的备份都已损坏，损坏的文件已改名保留在 {_paths.DataRoot}。已新建一个默认方案，所有 Mod 暂时为停用状态，请重新勾选。"),
        });
        return null;
    }

    private static T? TryParse<T>(string path, string name, JsonTypeInfo<T> type, Func<T, bool> isUsable) where T : class
    {
        var bytes = File.ReadAllBytes(path);
        if (StoreFormat.PeekFormat(bytes) is > StoreFormat.Current)
            throw new NotSupportedException(Trf($"{name} 是更新版本的管理器保存的，这个版本读不了。文件没有改动，请使用新版本的管理器。（{path}）")).ForPlayer();
        try
        {
            var value = JsonSerializer.Deserialize(bytes, type);
            return value is not null && isUsable(value) ? value : null;
        }
        catch (JsonException) { return null; }
    }

    private static List<StoredMod> ReadMods(LibraryFile? file, List<string> warnings, ref bool dirty)
    {
        var mods = new List<StoredMod>(file?.Mods?.Count ?? 0);
        if (file?.Mods is null) return mods;
        var ids = new HashSet<Guid>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int badEntries = 0, badFiles = 0;
        foreach (var dto in file.Mods)
        {
            var stored = StoreFormat.ModFromDto(dto, out var dropped);
            if (stored is null || ids.Contains(stored.Package.Id) || folders.Contains(stored.Package.FolderName)) { badEntries++; continue; }
            ids.Add(stored.Package.Id);
            folders.Add(stored.Package.FolderName);
            badFiles += dropped;
            mods.Add(stored);
        }
        if (badEntries > 0) warnings.Add(Trf($"Mod 库记录里有 {badEntries} 条内容不合规或重复，已忽略。对应的文件夹没有动。"));
        if (badFiles > 0) warnings.Add(Trf($"Mod 库记录里有 {badFiles} 个文件的路径或类型不合规，已从记录中去掉，这些文件不会被安装。"));
        // As 1.5.0 wrote it. It means the same here, but not to 1.3.5, see ModDto.PatchOf.
        var forOlder = file.Mods.Any(m => m is { PatchOf: not null, AlsoPatchOf: not null });
        dirty |= badEntries > 0 || badFiles > 0 || forOlder;
        return mods;
    }

    /// <summary>
    /// ReplaceMod parks the old folder in replaced/ before moving the new one in. Whatever is still parked there
    /// tells how far an interrupted replace got.
    /// </summary>
    private void RecoverInterruptedReplace(List<StoredMod> mods, List<string> warnings, ref bool dirty)
    {
        if (!Directory.Exists(ReplacedRoot) || SafeFolders.IsLink(ReplacedRoot)) return;
        // Those with a record first: beside them a folder without one is not what is left of a mod.
        foreach (var (parked, old) in Directory.GetDirectories(ReplacedRoot).Where(f => !SafeFolders.IsLink(f)).Select(f => (Folder: f, Old: ReadMeta(f))).OrderBy(f => f.Old is null).ToList())
        {
            // Its record has the name of the mod's folder: this one is called differently when something of the player was in the way.
            var folderName = old?.Package.FolderName ?? Path.GetFileName(parked);
            if (!FolderNames.IsValid(folderName) || !IsParkedName(Path.GetFileName(parked), folderName)) continue;
            var index = mods.FindIndex(m => m.Package.FolderName.Equals(folderName, StringComparison.OrdinalIgnoreCase));
            var display = index >= 0 ? mods[index].Package.Name : folderName;
            var live = ModFolder(folderName);
            // Somebody put it there. Only where the files of a mod are missing it may be all that is left of them, with a damaged record.
            if (old is null ? index < 0 || Directory.Exists(live) || !HasFilesOf(parked, mods[index]) : index >= 0 && old.Package.Id != mods[index].Package.Id) continue;

            if (!Directory.Exists(live))
            {
                Directory.CreateDirectory(ModsRoot);
                MoveFolder(parked, live);
                warnings.Add(Trf($"上次更新“{display}”时被中断，已恢复为更新前的版本，文件完整。需要的话请重新更新一次。"));
                continue;
            }

            // The new folder was moved in as a whole, so it is complete; only the library entry may still be the old one.
            if (index >= 0 && ReadMeta(live) is { } meta && meta.Package.Id == mods[index].Package.Id && meta.Revision != mods[index].Revision)
            {
                mods[index] = meta with { Package = meta.Package with { FolderName = mods[index].Package.FolderName } };
                dirty = true;
                warnings.Add(Trf($"上次更新“{display}”在最后一步被中断，新版本的文件已经完整，已完成更新。"));
            }
            _parkedDone.Add(parked);
        }
    }

    private void ReconcileWithFolders(List<StoredMod> mods, bool libraryLost, List<string> warnings, ref bool dirty)
    {
        var known = new HashSet<string>(mods.Select(m => m.Package.FolderName), StringComparer.OrdinalIgnoreCase);
        var onDisk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<string>();
        var bare = new List<string>();
        var untouched = new List<string>();

        if (Directory.Exists(ModsRoot))
        {
            foreach (var folder in Directory.GetDirectories(ModsRoot).Order(StringComparer.OrdinalIgnoreCase))
            {
                var folderName = Path.GetFileName(folder);
                onDisk.Add(folderName);
                if (known.Contains(folderName))
                {
                    // The name alone does not prove that the folder is what the record describes.
                    var index = mods.FindIndex(m => m.Package.FolderName.Equals(folderName, StringComparison.OrdinalIgnoreCase));
                    var recorded = mods[index];
                    var inFolder = SafeFolders.IsLink(folder) ? null : ReadMeta(folder);
                    if (inFolder is null || (inFolder.Package.Id == recorded.Package.Id && inFolder.Revision == recorded.Revision))
                    {
                        RestoreMeta(folder, recorded);
                        continue;
                    }
                    if (inFolder.Package.Id == recorded.Package.Id)
                    {
                        // Folders only ever arrive complete, so these are the files of another replace than the recorded one.
                        mods[index] = inFolder with { Package = inFolder.Package with { FolderName = recorded.Package.FolderName } };
                        dirty = true;
                        warnings.Add(Trf($"“{recorded.Package.Name}”的记录和文件夹里的文件不是同一个版本（上次更新可能被中断），已按文件夹里实际的文件更正记录，文件完整。"));
                        continue;
                    }
                    mods.RemoveAt(index);
                    known.Remove(folderName);
                    dirty = true;
                    warnings.Add(Trf($"“{recorded.Package.Name}”的文件夹 {folderName} 里现在是另一个 Mod（{inFolder.Package.Name}），所以“{recorded.Package.Name}”已从列表里去掉，文件没有动。"));
                }
                if (!FolderNames.IsValid(folderName) || SafeFolders.IsLink(folder) || ReadMetaFile(folder)?.Role is not null) { untouched.Add(folderName); continue; }

                var meta = ReadMeta(folder);
                if (meta is not null && mods.All(m => m.Package.Id != meta.Package.Id))
                {
                    mods.Add(meta with { Package = meta.Package with { FolderName = folderName } });
                    found.Add(meta.Package.Name);
                }
                else if (RebuildFromFiles(folder, folderName) is { } rebuilt)
                {
                    mods.Add(rebuilt);
                    bare.Add(folderName);
                    try { WriteMeta(folder, rebuilt); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* still listed; gets a new id next start */ }
                }
                else continue;
                known.Add(folderName);
                dirty = true;
            }
        }

        var missing = mods.Where(m => !onDisk.Contains(m.Package.FolderName)).Select(m => m.Package.Name).ToList();
        if (missing.Count > 0)
            warnings.Add(Trf($"有 {missing.Count} 个 Mod 的文件夹在 {ModsRoot} 里找不到：{Shorten(missing)}。它们仍保留在列表里，但无法安装。如果 Mod 库在移动硬盘或被挪到了别处，请接上硬盘或在设置里重新选择；确实不要了可以在列表里删除。"));
        if (found.Count > 0)
            warnings.Add(libraryLost
                ? Trf($"已按文件夹里的信息找回 {found.Count} 个 Mod：{Shorten(found)}。")
                : Trf($"Mod 库文件夹里有 {found.Count} 个没有登记的 Mod（可能是上次导入或删除时被中断），已重新登记为停用状态：{Shorten(found)}。"));
        if (bare.Count > 0)
            warnings.Add(Trf($"有 {bare.Count} 个文件夹缺少 Mod 信息：{Shorten(bare)}。文件已保留并列在库里，但类型和安装位置未知，需要重新导入原压缩包后才能安装。"));
        if (untouched.Count > 0)
            warnings.Add(Trf($"Mod 库文件夹里有 {untouched.Count} 个不是由管理器创建的文件夹或链接：{Shorten(untouched)}。没有动它们，也不会使用它们。"));
    }

    /// <summary>Every mod folder describes itself; a description that was deleted or damaged is written again from the record.</summary>
    private void RestoreMeta(string folder, StoredMod stored)
    {
        if (SafeFolders.IsLink(folder) || ReadMetaFile(folder) is { Mod: not null }) return;
        try { WriteMeta(folder, stored); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the record is complete without it */ }
    }

    private static string Shorten(List<string> names) =>
        names.Count <= 8 ? string.Join(Tr("、"), names) : string.Join(Tr("、"), names.Take(8)) + Trf($" 等 {names.Count} 个");

    /// <summary>The description of a mod; null when there is none, it cannot be used, or it describes something else.</summary>
    private static StoredMod? ReadMeta(string modFolder) =>
        ReadMetaFile(modFolder) is { Role: null } file ? StoreFormat.ModFromDto(file.Mod, out _) : null;

    private static ModMetaFile? ReadMetaFile(string folder)
    {
        var path = Path.Combine(folder, StoreFormat.ModMetaFileName);
        try
        {
            if (!File.Exists(path) || SafeFolders.IsLink(new FileInfo(path))) return null;
            var bytes = File.ReadAllBytes(path);
            if (StoreFormat.PeekFormat(bytes) is not (>= 1 and <= StoreFormat.Current)) return null;
            return JsonSerializer.Deserialize(bytes, StoreJsonContext.Readable.ModMetaFile);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void WriteMeta(string folder, StoredMod stored)
    {
        var file = new ModMetaFile
        {
            Format = StoreFormat.Current,
            Role = LoaderKind.Of(stored.Package.Id)?.Role,
            Mod = StoreFormat.ToDto(stored),
        };
        var path = Path.Combine(folder, StoreFormat.ModMetaFileName);
        AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(file, StoreJsonContext.Readable.ModMetaFile), null, Retry);
        // Only one generation is wanted inside a mod folder; library.json is the primary record.
        File.Delete(AtomicFile.BackupPath(path));
    }

    private static StoredMod? RebuildFromFiles(string folder, string folderName)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        var files = new List<ModFile>();
        foreach (var info in new DirectoryInfo(folder).EnumerateFiles("*", options))
        {
            var relative = Path.GetRelativePath(folder, info.FullName);
            if (!SafePath.TryNormalize(relative, out var path, out _) || path.Equals(StoreFormat.ModMetaFileName, StringComparison.OrdinalIgnoreCase)) continue;
            files.Add(new ModFile(path, FileKind.Unknown, null, info.Length, true));
        }
        if (files.Count == 0) return null;
        files.Sort((a, b) => string.CompareOrdinal(a.LibraryPath, b.LibraryPath));
        var package = new ModPackage(Guid.NewGuid(), folderName, folderName, null, new ModSource(null, null, null, null, null),
            Directory.GetCreationTimeUtc(folder), files, Tr("记录丢失后按文件夹找回。类型和安装位置未知，请重新导入原压缩包。"));
        return new StoredMod(package, Guid.NewGuid());
    }

    private static List<Profile> ReadProfiles(ProfilesFile? file, List<StoredMod> mods, List<string> warnings, ref bool dirty)
    {
        var modIds = mods.Select(m => m.Package.Id).ToList();
        var profiles = new List<Profile>();
        var stale = 0;
        foreach (var dto in file?.Profiles ?? [])
        {
            if (dto is null || dto.Id == Guid.Empty || profiles.Any(p => p.Id == dto.Id)) { dirty = true; continue; }
            var name = string.IsNullOrWhiteSpace(dto.Name) ? Trf($"方案 {profiles.Count + 1}") : dto.Name.Trim();
            var read = new Profile(dto.Id, name, dto.Order ?? [], (dto.Enabled ?? []).ToHashSet()) { Choices = StoreFormat.ReadChoices(dto.Choices), KeptInRun = dto.KeptInRun };
            var fixedUp = Normalize(read, modIds, out var changed, out var unknown);
            stale += unknown;
            dirty |= changed || name != dto.Name;
            profiles.Add(fixedUp);
        }
        if (stale > 0) warnings.Add(Trf($"配置方案里有 {stale} 处指向已经不在库里的 Mod，已从方案中去掉。"));
        if (profiles.Count == 0)
        {
            profiles.Add(new Profile(Guid.NewGuid(), DefaultProfileName, modIds, new HashSet<Guid>()));
            dirty = true;
        }
        return profiles;
    }

    /// <summary>Order = every known mod exactly once (unknown ones dropped, missing ones appended); Enabled is a subset of it.</summary>
    private static Profile Normalize(Profile profile, IReadOnlyList<Guid> modIds, out bool changed, out int unknown)
    {
        var known = modIds.ToHashSet();
        var seen = new HashSet<Guid>();
        var order = new List<Guid>(modIds.Count);
        unknown = 0;
        var duplicates = 0;
        foreach (var id in profile.Order)
        {
            if (!known.Contains(id)) unknown++;
            else if (!seen.Add(id)) duplicates++;
            else order.Add(id);
        }
        var appended = 0;
        foreach (var id in modIds)
            if (seen.Add(id)) { order.Add(id); appended++; }
        var enabled = profile.Enabled.Where(known.Contains).ToHashSet();
        unknown += profile.Enabled.Count - enabled.Count;
        // An answer for a mod that is gone is no news for the player.
        var choices = profile.Choices.Keys.All(known.Contains) ? profile.Choices : profile.Choices.Where(c => known.Contains(c.Key)).ToDictionary();
        changed = unknown > 0 || duplicates > 0 || appended > 0 || !ReferenceEquals(choices, profile.Choices);
        return changed ? profile with { Order = order, Enabled = enabled, Choices = choices } : profile;
    }

    /// <summary>Removes what a crash left in staging/ and trash/. Nothing outside those two folders is touched.</summary>
    private void CleanLeftovers(List<string> warnings)
    {
        var failed = 0;
        if (Directory.Exists(TrashRoot) && !SafeFolders.IsLink(TrashRoot))
            foreach (var folder in Directory.GetDirectories(TrashRoot))
                if (!TryDeleteChild(folder, TrashRoot)) failed++;

        if (Directory.Exists(StagingRoot) && !SafeFolders.IsLink(StagingRoot))
        {
            foreach (var folder in Directory.GetDirectories(StagingRoot))
            {
                if (OwnerIsAlive(Path.GetFileName(folder))) continue;
                if (!TryDeleteChild(folder, StagingRoot)) failed++;
            }
            foreach (var lockFile in Directory.GetFiles(StagingRoot, "*.lock"))
            {
                if (OwnerIsAlive(Path.GetFileNameWithoutExtension(lockFile))) continue;
                try { File.Delete(lockFile); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        if (failed > 0) warnings.Add(Trf($"有 {failed} 个临时文件夹没能清理（可能被其他程序占用），下次启动时会再试。位置：{_libraryRoot}"));
    }

    /// <summary>
    /// Staging folders are named &lt;instance&gt;-&lt;n&gt; and every running instance holds &lt;instance&gt;.lock open, so a second
    /// window that is extracting an archive right now does not get its folder deleted by this one starting up.
    /// </summary>
    private bool OwnerIsAlive(string folderOrLockName)
    {
        var owner = folderOrLockName.Split('-')[0];
        if (owner == _instance) return true;
        var lockFile = Path.Combine(StagingRoot, owner + ".lock");
        if (!File.Exists(lockFile)) return false;
        try
        {
            using var probe = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    private static bool TryDeleteChild(string path, string root)
    {
        try { SafeFolders.DeleteChild(path, root); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }

    // ---------------------------------------------------------------- saving

    /// <summary>Held for the whole of every operation, so two app instances never interleave their reads and writes.</summary>
    private FileStream AcquireLock()
    {
        Directory.CreateDirectory(_paths.DataRoot);
        var path = DataFile("store.lock");
        for (var attempt = 1; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 60) { Thread.Sleep(50); }
            catch (IOException e) { throw new IOException(Tr("另一个管理器窗口正在读写 Mod 库，这次操作没有执行。请稍后再试，或只保留一个窗口。"), e).ForPlayer(); }
        }
    }

    private FileStream Begin(params string[] files)
    {
        if (!_loaded) throw NotLoaded();
        var storeLock = AcquireLock();
        try
        {
            foreach (var name in files)
            {
                var path = DataFile(name);
                if (FileStamp.Of(path) != _stamps.GetValueOrDefault(path))
                    throw new IOException(Trf($"{name} 被另一个管理器窗口或其他程序改动过。为了不覆盖那边的改动，这次操作没有执行，文件没有变化。请关闭多余的窗口，然后重新启动管理器。")).ForPlayer();
            }
            return storeLock;
        }
        catch
        {
            storeLock.Dispose();
            throw;
        }
    }

    private void WriteData(string name, byte[] content)
    {
        var path = DataFile(name);
        AtomicFile.Write(path, content, Fault, Retry);
        _stamps[path] = FileStamp.Of(path);
    }

    private void WriteLibrary(List<StoredMod> mods) => WriteLibrary(mods, _loaders);

    private void WriteLibrary(List<StoredMod> mods, IReadOnlyDictionary<LoaderKind, StoredMod> loaders)
    {
        var file = new LibraryFile
        {
            Format = StoreFormat.Current,
            Mods = mods.Select(m => (ModDto?)StoreFormat.ToDto(m)).ToList(),
            Loader = Entry(LoaderKind.Ue4ss),
            BankLoader = Entry(LoaderKind.Ronbank),
            ReShade = Entry(LoaderKind.ReShade),
        };
        WriteData(LibraryName, JsonSerializer.SerializeToUtf8Bytes(file, StoreJsonContext.Readable.LibraryFile));

        ModDto? Entry(LoaderKind kind) => loaders.TryGetValue(kind, out var loader) ? StoreFormat.ToDto(loader) : null;
    }

    private void WriteProfiles(List<Profile> profiles)
    {
        var file = new ProfilesFile
        {
            Format = StoreFormat.Current,
            Profiles = profiles.Select(p => (ProfileDto?)new ProfileDto { Id = p.Id, Name = p.Name, Order = [.. p.Order], Enabled = [.. p.Order.Where(p.Enabled.Contains)], Choices = StoreFormat.WriteChoices(p), KeptInRun = p.KeptInRun }).ToList(),
        };
        WriteData(ProfilesName, JsonSerializer.SerializeToUtf8Bytes(file, StoreJsonContext.Readable.ProfilesFile));
    }

    private void WriteSettings(AppSettings settings)
    {
        var file = new SettingsFile
        {
            Format = StoreFormat.Current,
            GameRoot = settings.GameRoot,
            LibraryRoot = settings.LibraryRoot,
            ActiveProfileId = settings.ActiveProfileId,
            LastDeployedBuildId = settings.LastDeployedBuildId,
            EnableAfterImport = settings.EnableAfterImport,
            Language = settings.Language,
            Theme = settings.Theme,
            HighestPriorityFirst = settings.HighestPriorityFirst,
            Window = settings.Window is { } window ? JsonSerializer.SerializeToElement(new WindowDto(window.Width, window.Height, window.Maximized), StoreJsonContext.Readable.WindowDto) : null,
            ColumnWidths = settings.ColumnWidths is { } widths ? new Dictionary<string, double>(widths) : null,
            AutoUpdate = settings.AutoUpdate,
            AutoCheckMods = settings.AutoCheckMods,
            GitHubMirrorMode = settings.GitHubMirrorMode,
            GitHubMirrorUrl = settings.GitHubMirrorUrl,
            LibraryStaysAt = settings.LibraryStaysAt,
            PatchesFollowOrder = settings.PatchesFollowOrder,
            IgnoredVortexRecords = settings.IgnoredVortexRecords,
            MigratedMods = settings.MigratedMods.Count == 0 ? null : [.. settings.MigratedMods],
            RestoreAfterMigration = settings.RestoreAfterMigration,
            AsksForHandPlaced = settings.AsksForHandPlaced,
            DismissedNotices = settings.DismissedNotices is { Count: > 0 } dismissed ? [.. dismissed] : null,
            LibraryId = _libraryId,
            Extra = _settingsExtra,
        };
        WriteData(SettingsName, JsonSerializer.SerializeToUtf8Bytes(file, StoreJsonContext.Readable.SettingsFile));
    }

    /// <summary>A rename; never copies. Waits out a virus scanner that still has a file in the folder open.</summary>
    private void MoveFolder(string from, string to) => Retry.Folder(() =>
    {
        Fault?.Invoke("io:move-folder");
        Directory.Move(from, to);
    });

    private void SetMods(List<StoredMod> mods)
    {
        _mods = mods;
        _modsView = mods.Select(m => m.Package).ToArray();
    }

    // ---------------------------------------------------------------- settings and profiles

    /// <summary>The language in the settings, read before anything else because it decides every text. Null = not chosen or not readable.</summary>
    public static string? ReadLanguage(string dataRoot) => ReadEarly(dataRoot, "language");

    /// <summary>The same for the theme, so that the window does not open in the wrong colours first.</summary>
    public static string? ReadTheme(string dataRoot) => ReadEarly(dataRoot, "theme");

    /// <summary>And for the size of the window.</summary>
    public static WindowSize? ReadWindow(string dataRoot) => ReadEarly(dataRoot, "mainWindow", v => WindowDto.Read(v));

    /// <summary>GitHub download mirror preference before the store is loaded.</summary>
    public static GitHubMirrorOptions ReadGitHubMirror(string dataRoot)
    {
        var mode = GitHubMirrors.ParseMode(ReadEarly(dataRoot, "gitHubMirrorMode"));
        var custom = GitHubMirrors.TryNormalizeMirror(ReadEarly(dataRoot, "gitHubMirrorUrl"), out var normalized, out _) ? normalized : null;
        return new GitHubMirrorOptions(mode, custom);
    }

    private static string? ReadEarly(string dataRoot, string name) => ReadEarly(dataRoot, name, v => v.GetString());

    private static T? ReadEarly<T>(string dataRoot, string name, Func<JsonElement, T?> read) where T : class
    {
        try
        {
            using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dataRoot, SettingsName)));
            return file.RootElement.TryGetProperty(name, out var value) ? read(value) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using var storeLock = Begin(SettingsName);
        if (settings.LibraryRoot is not null && !Path.IsPathFullyQualified(settings.LibraryRoot))
            throw new ArgumentException(Trf($"Mod 库文件夹需要是完整路径：{settings.LibraryRoot}。设置没有保存。"), nameof(settings)).ForPlayer();
        if (_profiles.All(p => p.Id != settings.ActiveProfileId)) settings = settings with { ActiveProfileId = _settings.ActiveProfileId };

        var requested = LibraryLocation.Full(settings.LibraryRoot ?? _paths.DefaultLibraryRoot(settings.GameRoot));
        if (SafeFolders.SamePath(requested, _libraryRoot))
        {
            WriteSettings(settings);
            _settings = settings;
            return;
        }

        var askedFor = settings.LibraryRoot is not null && (_settings.LibraryRoot is null || !SafeFolders.SamePath(settings.LibraryRoot, _settings.LibraryRoot));
        string? resolved = null;
        var marker = default(LibraryMarker);
        string? refusal = null;
        try { resolved = LibraryLocation.Resolve(requested, settings.GameRoot, _paths.GameLocalAppData, _paths.OnlyInside, out marker); }
        catch (InvalidOperationException e) { refusal = e.Message; }

        if (resolved is not null && SafeFolders.SamePath(resolved, _libraryRoot))
        {
            // The player picked the folder that contains the library; it is the same place.
            settings = settings with { LibraryRoot = _libraryRoot };
            WriteSettings(settings);
            _settings = settings;
            return;
        }
        if (refusal is null && !marker.Exists && LibraryContent() is { } content)
            refusal = Trf($"Mod 库文件夹 {_libraryRoot} 里还有{content}，现在改到别的位置会让它们找不到，所以设置没有保存，文件也没有动。" +
                $"要搬家的话：先关闭管理器，把整个文件夹移到新位置，再打开管理器在设置里选择新位置。");
        // Only the game folder changed and the default would move with it. Do not walk away from a library that is
        // in use, or from one that is merely away right now.
        if (!askedFor && (refusal is not null || LibraryProblem is not null))
        {
            settings = settings with { LibraryRoot = _libraryRoot };
            WriteSettings(settings);
            _settings = settings;
            return;
        }
        if (refusal is not null) throw new InvalidOperationException(refusal).ForPlayer();

        Guid? newId;
        try { newId = marker.Exists ? marker.Id : LibraryLocation.CreateWithMarker(resolved!, Retry); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (askedFor) throw new IOException(Trf($"无法在 {resolved} 创建 Mod 库（{e.Message}）。设置没有保存。请检查这个位置是否可写，或选择另一个文件夹。"), e).ForPlayer();
            // The default place for the new game folder cannot be used; the game folder is saved all the same.
            settings = settings with { LibraryRoot = _libraryRoot };
            WriteSettings(settings);
            _settings = settings;
            return;
        }
        if (settings.LibraryRoot is not null || !SafeFolders.SamePath(resolved!, requested)) settings = settings with { LibraryRoot = resolved };

        var previousId = _libraryId;
        _libraryId = newId;
        try { WriteSettings(settings); }
        catch { _libraryId = previousId; throw; }
        Dispose(); // the staging lock belongs to the old library folder
        _libraryRoot = resolved!;
        WritePointer(); // before reading again: otherwise the old place would look like a library lost with the settings
        // Read everything again from the new place: mods that are there are found, the others show as missing.
        LoadLocked();
    }

    /// <summary>What would be orphaned by leaving the current library folder; null when nothing.</summary>
    private string? LibraryContent()
    {
        if (LibraryProblem is not null) return null; // nothing of ours can be reached there
        if (_mods.Any(m => Directory.Exists(ModFolder(m.Package.FolderName)))) return IsEnglish ? " mods" : " mod";
        if (LoaderKind.All.FirstOrDefault(k => Directory.Exists(LoaderFolder(k))) is { } loader) return " " + loader.Name;
        foreach (var (folder, what) in new[] { ("originals", Tr("游戏原文件的备份")), ("set-aside", Tr("从游戏里挪出来保管的文件")) })
        {
            var path = Path.Combine(_libraryRoot, folder);
            if (Directory.Exists(path) && Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }).Any()) return what;
        }
        return null;
    }

    public void SetActiveProfile(Guid id)
    {
        using var storeLock = Begin(SettingsName);
        if (_profiles.All(p => p.Id != id)) throw new ArgumentException(Tr("找不到这个配置方案，可能已经被删除。没有切换。"), nameof(id)).ForPlayer();
        var settings = _settings with { ActiveProfileId = id };
        WriteSettings(settings);
        _settings = settings;
    }

    public Profile CreateProfile(string name, Guid? copyFrom)
    {
        using var storeLock = Begin(ProfilesName);
        name = CheckProfileName(name, except: null);
        var modIds = _mods.Select(m => m.Package.Id).ToList();
        Profile created;
        if (copyFrom is { } sourceId)
        {
            var source = _profiles.FirstOrDefault(p => p.Id == sourceId) ?? throw new ArgumentException(Tr("找不到要复制的配置方案。没有新建。"), nameof(copyFrom)).ForPlayer();
            created = new Profile(Guid.NewGuid(), name, [.. source.Order], source.Enabled.ToHashSet()) { Choices = source.Choices };
        }
        else
        {
            created = new Profile(Guid.NewGuid(), name, modIds, new HashSet<Guid>());
        }
        var profiles = new List<Profile>(_profiles) { created };
        WriteProfiles(profiles);
        _profiles = profiles;
        return created;
    }

    public void SaveProfile(Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        using var storeLock = Begin(ProfilesName);
        var index = _profiles.FindIndex(p => p.Id == profile.Id);
        if (index < 0) throw new ArgumentException(Tr("找不到这个配置方案，可能已经被删除。没有保存。"), nameof(profile)).ForPlayer();
        var name = CheckProfileName(profile.Name, except: profile.Id);
        // A profile edited in the UI while a mod was added or removed is brought in line instead of rejected.
        var saved = Normalize(profile with { Name = name }, _mods.Select(m => m.Package.Id).ToList(), out _, out _);
        var profiles = new List<Profile>(_profiles) { [index] = saved };
        WriteProfiles(profiles);
        _profiles = profiles;
    }

    public void DeleteProfile(Guid id)
    {
        using var storeLock = Begin(ProfilesName);
        if (_profiles.All(p => p.Id != id)) throw new ArgumentException(Tr("找不到这个配置方案，可能已经被删除。"), nameof(id)).ForPlayer();
        if (_profiles.Count == 1) throw new InvalidOperationException(Tr("这是最后一个配置方案，不能删除。至少要保留一个方案。")).ForPlayer();
        if (id == _settings.ActiveProfileId) throw new InvalidOperationException(Tr("这个配置方案正在使用，不能删除。请先切换到别的方案。")).ForPlayer();
        var profiles = _profiles.Where(p => p.Id != id).ToList();
        WriteProfiles(profiles);
        _profiles = profiles;
    }

    private string CheckProfileName(string name, Guid? except)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException(Tr("配置方案需要一个名字。没有保存。"), nameof(name)).ForPlayer();
        name = name.Trim();
        if (_profiles.Any(p => p.Id != except && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(Trf($"已经有一个叫“{name}”的配置方案，请换个名字。没有保存。")).ForPlayer();
        return name;
    }
}
