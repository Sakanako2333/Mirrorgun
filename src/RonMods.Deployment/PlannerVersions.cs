using RonMods.Contracts;

namespace RonMods.Deployment;

/// <summary>
/// Which version of a mod the files in the game belong to, see <see cref="ModVersions"/>, and what the update of a mod means for the settings
/// the player changed: as when a mod is copied over the old one by hand, those of the new archive are used.
/// </summary>
internal sealed partial class Planner
{
    public ModSettings Settings { get; init; } = ModSettings.None;

    /// <summary>One for each place, whatever version is there.</summary>
    private readonly Dictionary<string, ModsFolder> _oldPlaces = [];
    private readonly List<(string Mod, string Folder, string Path)> _deleted = [];
    private readonly List<(string Mod, string Folder, string Path)> _putAway = [];
    /// <summary>What this run carries out; empty for a run that only takes mods out of the game.</summary>
    private IReadOnlyList<ResetTask> _resets = [];
    private readonly Dictionary<(Guid, string), string?> _wantedVersions = [];
    private Dictionary<string, string>? _versionBySource;
    private Dictionary<(Guid, string), string>? _versionOfFolder;

    private static bool Has(IEnumerable<string> names, string name) => names.Contains(name, StringComparer.OrdinalIgnoreCase);

    private ResetTask? ResetOf(Guid mod, string? folder) => folder is null || _resets.Count == 0 ? null : _resets.FirstOrDefault(r => r.ModId == mod && Has(r.Folders, folder));

    /// <summary>The first apply after the mod was updated: its settings are the author's, whatever is in the game or kept.</summary>
    private bool IsReset(DesiredFile file) => _resets.Count > 0 && PlayerStore.IsEditable(file.Kind, file.Target)
        && ResetOf(file.ModId, PlayerStore.FolderOf(file.Kind, file.Target, file.SourcePath, _libraryRoot)) is not null;

    private void PrepareResets(IReadOnlyList<DesiredFile> desired)
    {
        // Also those that were done before: they are noted until the library has forgotten them.
        bool WasDone(ResetTask reset) => _manifest.SettledSettings?.Contains(reset.Id) == true;
        var settled = Settings.Resets.Where(r => !r.Waits || WasDone(r)).Select(r => r.Id).ToList();
        (_plan.Settles, _plan.SettledSettings) = (true, settled.Count == 0 ? null : settled);
        _resets = [.. Settings.Resets.Where(r => !r.Waits && !WasDone(r))];
        if (_resets.Count == 0) return;
        foreach (var file in desired)
            if (PlayerStore.FolderOf(file.Kind, file.Target, file.SourcePath, _libraryRoot) is { } folder) _wantedVersions[(file.ModId, folder.ToUpperInvariant())] = file.Version;
    }

    /// <summary>What an older program installed has no version noted. Then the file in the library says it.</summary>
    private string? VersionOf(ManifestEntry entry, InstallTarget target)
    {
        if ((Settings.Files.Count == 0 && _resets.Count == 0) || PlayerStore.FolderOf(entry.Kind, target, entry.SourcePath, _libraryRoot) is not { } folder) return entry.Version;
        var key = (entry.ModId, folder.ToUpperInvariant());
        var version = entry.Version ?? VersionByFile(entry, key);
        // The new archive has no such version. As after copying the new one over it, everything else in the folder is still there, unless the
        // version that comes has something of its own.
        return ResetOf(entry.ModId, folder) is { } reset && !reset.Knows(folder, version) && _wantedVersions.TryGetValue(key, out var wanted) && KeptFor(folder, wanted).Count == 0 ? wanted : version;
    }

    private static bool IsPerMod(string folder) => GameDllPaths.IsStoreFolder(folder) || GameConfigPaths.IsStoreFolder(folder);

    private List<StoredFile> KeptFor(string folder, string? version)
    {
        var (name, prefix) = IsPerMod(folder) ? (ModVersions.StoreFolder(folder, version), "") : PlayerStore.KeysOf(folder, false, version);
        return [.. StoreOf(name).Files.Where(f => !f.Gone && f.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))];
    }

    private string? VersionByFile(ManifestEntry entry, (Guid, string) key)
    {
        _versionBySource ??= Settings.Files.DistinctBy(f => f.SourcePath, StringComparer.OrdinalIgnoreCase).ToDictionary(f => f.SourcePath, f => f.Version, StringComparer.OrdinalIgnoreCase);
        // A folder has one version; files that all versions share say nothing.
        _versionOfFolder ??= _manifest.Entries.Where(e => _versionBySource.ContainsKey(e.SourcePath))
            .Select(e => (e.ModId, Folder: PlayerStore.FolderOf(e.Kind, InstallTarget.Create(e.Root, e.RelativePath), e.SourcePath, _libraryRoot)?.ToUpperInvariant() ?? "", Version: _versionBySource[e.SourcePath]))
            .DistinctBy(e => (e.ModId, e.Folder)).ToDictionary(e => (e.ModId, e.Folder), e => e.Version);
        return _versionOfFolder.GetValueOrDefault(key);
    }

    /// <summary>Every record says the version from now on, also of a file that did not have to be touched.</summary>
    private void NoteVersions(Dictionary<string, Slot> byKey)
    {
        ManifestEntry Noted(ManifestEntry entry)
        {
            if (!byKey.TryGetValue(InstallTarget.Create(entry.Root, entry.RelativePath).Key, out var slot)) return entry;
            var version = slot.Desired is { } file ? file.Version : slot.Version;
            return entry.Version == version ? entry : entry with { Version = version };
        }
        for (var i = 0; i < _plan.Entries.Count; i++) _plan.Entries[i] = Noted(_plan.Entries[i]);
        for (var i = 0; i < _plan.Placed.Count; i++) _plan.Placed[i] = (_plan.Placed[i].Op, Noted(_plan.Placed[i].Entry));
    }

    // ---------- after an update ----------

    private void ResetSettings(List<Slot> slots)
    {
        if (_resets.Count == 0) return;
        foreach (var slot in slots)
            if (slot is { Entry: { } entry, Key: not null, Status: Status.Changed } && PlayerStore.IsEditable(entry.Kind, slot.Target) && !IsOriginalBack(slot))
                slot.Reset = ResetOf(entry.ModId, PlayerStore.FolderOf(entry.Kind, slot.Target, entry.SourcePath, _libraryRoot));
        if (_fs.Stat(_playerRoot) is not { IsDirectory: true, IsLink: false }) return;
        var names = _fs.ListChildren(_playerRoot).Select(c => Path.GetFileName(c)!).ToList();
        foreach (var reset in _resets)
            foreach (var folder in reset.Folders)
                foreach (var version in names.Select(n => ModVersions.VersionIn(n, folder)).OfType<string>().Append(null))
                    if (!reset.Spares(ModVersions.StoreFolder(folder, version)))
                        foreach (var stored in KeptFor(folder, version)) ResetKept(reset, folder, version, stored);
    }

    private void ResetKept(ResetTask reset, string folder, string? version, StoredFile stored)
    {
        var key = new PlayerKey(stored.Store.Folder, stored.Path);
        if (!IsSettings(folder, stored.Path, stored.Original))
        {
            // Made by the mod or put there by hand, or changed code. It stays; under the name of a version that is gone nothing takes it back.
            if (!reset.Knows(folder, version)) _putAway.Add((reset.ModName, key.Folder, key.Path));
            return;
        }
        MarkGone(stored);
        if (stored.Found == true || reset.PutsAway) PutAway(stored.FullPath, key, stored.Stat.Size, stored.Original, stored.Found, reset.ModName);
        else DeleteChanged(stored.FullPath, key, reset.ModName);
    }

    /// <summary>A settings file that came with a mod. One without an original was made by the mod itself, or by hand.</summary>
    internal static bool IsSettings(string folder, string path, string? original)
    {
        if (original is null) return false;
        if (GameConfigPaths.IsStoreFolder(folder)) return true;
        if (GameDllPaths.IsStoreFolder(folder)) return GameDllPaths.IsPlayerEditable(InGame($"{GameFolders.Binaries}/{path}"));
        var inside = path.StartsWith(PlayerStore.SameNamePrefix, StringComparison.OrdinalIgnoreCase) ? path[PlayerStore.SameNamePrefix.Length..] : path;
        return Ue4ssPaths.IsPlayerEditable(InGame($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{folder}/{inside}"));
    }

    /// <summary>The changed settings leave the game after an update.</summary>
    /// <returns>True when they were there before the mod and are backed up now, like any file of the game that is replaced.</returns>
    private bool DropSettings(Slot slot, string backup, bool hasBackup)
    {
        var entry = slot.Entry!;
        var key = slot.OtherModsKey ?? slot.Key!;
        var size = slot.Stat!.Size;
        if (slot.Desired is not null && entry is { FoundNote: true, HasBackup: false } && !hasBackup)
        {
            EnsureLibraryDirs(backup);
            AddSpace(slot.Path, backup, size);
            var move = MoveOp(slot.Path, backup, foreign: true);
            move.AsideTo = SupersededPath(slot.Target) + InterruptedSuffix;
            _plan.Vacate.Add(move);
            _plan.FoundFiles.Add(new DirRef(slot.Target.Root, slot.Target.RelativePath));
            return true;
        }
        // Among these is what an update of the game may have brought, see MayBeOfUpdate.
        if (entry.FoundNote == true) PutAway(slot.Path, key, size, entry.Sha256, entry.FoundNote, slot.Reset!.ModName);
        else if (slot.Reset!.Spares(key.Folder)) Keep(slot.Path, key, size, entry.Sha256, entry.FoundNote);
        else DeleteChanged(slot.Path, key, slot.Reset.ModName);
        return false;
    }

    private void PutAway(string path, PlayerKey key, long size, string? original, bool? wasFound, string mod)
    {
        Retire(path, key, size, null, original, wasFound, quiet: true);
        _putAway.Add((mod, key.Folder, key.Path));
    }

    /// <summary>Parked, and deleted once the run is committed.</summary>
    private void DeleteChanged(string path, PlayerKey key, string mod)
    {
        Discard(path);
        _plan.PlayerFiles.Add(new PlayerFileStep(PlayerFileAction.Delete, key.Folder, key.Path));
        _deleted.Add((mod, key.Folder, key.Path));
    }

    private void SayReset()
    {
        const int shown = 10;
        string Names(IEnumerable<string> all) => all.Distinct(StringComparer.OrdinalIgnoreCase).ToList() is var files && files.Count > shown
            ? string.Join(Tr("、"), files.Take(shown)) + Trf($" 等 {files.Count} 个文件") : string.Join(Tr("、"), files);
        foreach (var mod in _deleted.GroupBy(d => d.Mod))
            _plan.Warnings.Add(Trf($"“{mod.Key}”更新后用的是作者新版的设置，你改过的已经删掉：{Names(mod.Select(d => $"{d.Folder}/{d.Path}"))}。"));
        foreach (var mod in _putAway.GroupBy(d => (d.Mod, d.Folder)))
            _plan.Warnings.Add(Trf($"“{mod.Key.Mod}”更新后，这些文件没有删除，收在 {Path.Combine(_playerRoot, mod.Key.Folder)}：{Names(mod.Select(d => d.Path))}。它们可能是你自己放的，也可能是 Mod 生成的；不需要的话，可以在“设置”里清除。"));
    }

    // ---------- for the windows that say what will go ----------

    /// <summary>What the player changed or a mod made, in the game and in the store. Reads only.</summary>
    public List<ChangedFile> ChangedFiles(Guid mod, Func<string, bool> owns)
    {
        var slots = Classify();
        PreparePlayerFiles(slots);
        var files = new List<ChangedFile>();
        var folders = new Dictionary<string, ModsFolder>();
        foreach (var slot in slots)
        {
            if (slot is not { Entry: { } entry, Key: { } key } || entry.ModId != mod) continue;
            if (FolderOf(entry.Kind, slot.Target, slot.Version) is { } folder) folders.TryAdd(folder.Id, folder);
            if (slot.Status == Status.Changed && !IsOriginalBack(slot)) files.Add(new(key.Folder, key.Path, PlayerStore.IsEditable(entry.Kind, slot.Target), entry.FoundNote == true));
        }
        files.AddRange(folders.Values.SelectMany(LooseFiles).Select(l => new ChangedFile(l.Key.Folder, l.Key.Path, false, false)));
        if (_fs.Stat(_playerRoot) is { IsDirectory: true, IsLink: false })
            foreach (var name in _fs.ListChildren(_playerRoot).Select(c => Path.GetFileName(c)!).Where(owns))
            {
                var store = StoreOf(name);
                files.AddRange(store.Files.Select(f => new ChangedFile(name, f.Path, IsSettings(ModVersions.WithoutVersion(name), f.Path, f.Original), f.Found == true)));
                // What was put away earlier lies there too.
                var known = store.Files.Select(f => f.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var (path, _) in PlayerStore.Walk(_fs, store.Directory))
                    if (!known.Contains(path) && !StateFiles.IsReserved(path) && Path.GetRelativePath(store.Directory, path).Replace(Path.DirectorySeparatorChar, '/') is var inside && inside is not (PlayerStore.IndexFile or PlayerStore.IndexFile + ".tmp"))
                        files.Add(new ChangedFile(name, inside, false, store.Outdated.Exists(f => f.FullPath == path && f.Found == true)));
            }
        return [.. files.DistinctBy(f => $"{f.Folder}/{f.Path}".ToUpperInvariant())];
    }
}
