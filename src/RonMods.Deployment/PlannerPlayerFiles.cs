using System.Globalization;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Deployment;

/// <summary>
/// The part of the plan about files in script folders, of UE4SS, ronbank and ReShade that the player changed or a mod wrote.
/// Such a file is only ever moved: it is in the game, or in player-files, or among the outdated ones there.
/// </summary>
internal sealed partial class Planner
{
    /// <summary>One folder below Mods in one layout. Another version of the mod in the same place is another folder: one leaves, the other arrives.</summary>
    private sealed record ModsFolder(string Name, Ue4ssLayout Layout, bool OfLoader, string? Version = null)
    {
        public string Id => $"{Place}/{Version?.ToUpperInvariant()}";
        public string Place => $"{Layout}/{Name.ToUpperInvariant()}";
        public ModsFolder Elsewhere => this with { Layout = Layout == Ue4ssLayout.New ? Ue4ssLayout.Old : Ue4ssLayout.New };
    }

    /// <summary>A file in one of our script folders that we did not install.</summary>
    private sealed record LooseFile(string Path, InstallTarget Target, PlayerKey Key, long Size, string? Original = null, bool? WasFound = false);

    private sealed class StoredFile(Store store, string path, string fullPath, FileStat stat)
    {
        public Store Store { get; } = store;
        public string Path { get; } = path;
        public string FullPath { get; } = fullPath;
        public FileStat Stat { get; } = stat;
        public string? Original;
        public string? Loader;
        /// <summary>Null: stored by a version that did not note it.</summary>
        public bool? Found;
        public bool Gone;
    }

    private sealed class Store(string folder, string directory)
    {
        public string Folder { get; } = folder;
        public string Directory { get; } = directory;
        public List<StoredFile> Files { get; } = [];
        /// <summary>Changed code of other versions, as far as it is known what it was made from.</summary>
        public List<StoredFile> Outdated { get; } = [];
        public List<StoreIndexFile> Added { get; } = [];
        public bool Changed;
    }

    private readonly string _playerRoot;
    private readonly List<(Slot Slot, Action PutBack)> _afterCarry = [];
    private readonly Dictionary<string, Slot> _leaving = [];
    private readonly Dictionary<string, ModsFolder> _oldFolders = [];
    private readonly Dictionary<string, ModsFolder> _wantedFolders = [];
    private readonly HashSet<string> _entryTargets = [];
    private readonly HashSet<string> _wantedTargets = [];
    private readonly HashSet<string> _found = [];
    private readonly Dictionary<string, List<LooseFile>> _loose = [];
    private readonly HashSet<string> _handledLoose = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Originals that this plan puts back into the game.</summary>
    private readonly List<InstallTarget> _returned = [];
    private readonly List<LooseFile> _droppedSettings = [];
    private readonly Dictionary<string, Store> _stores = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _outdatedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _quietFolders = new(StringComparer.OrdinalIgnoreCase);
    private Slot? _oldLoader;
    private Slot? _newLoader;
    private string? _newLoaderSha;
    // The dlls of ronbank and ReShade, before and after.
    private readonly Dictionary<ProxyLoader, Slot> _oldProxies = [];
    private readonly Dictionary<ProxyLoader, Slot> _newProxies = [];
    private readonly HashSet<Guid> _modsWithPresets = [];
    /// <summary>Where the library has ReShade's settings, before and after.</summary>
    private readonly HashSet<string> _settingsSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _notByPlayer = [];

    private string ModsRoot(Ue4ssLayout layout) => Resolve(InstallTarget.Create(TargetRoot.Game, Ue4ssPaths.ModsRoot(layout)));

    private static InstallTarget InGame(string relative) => InstallTarget.Create(TargetRoot.Game, relative);

    private static ModsFolder? FolderOf(FileKind kind, InstallTarget target, string? version) =>
        PlayerStore.Keeps(kind, target) && Ue4ssPaths.ModFolder(target) is { } name ? new ModsFolder(name, PlayerStore.LayoutOf(target), kind == FileKind.Ue4ssCore, kind == FileKind.Ue4ssMod ? version : null) : null;

    private void PreparePlayerFiles(List<Slot> slots)
    {
        foreach (var file in _manifest.FoundFiles) _found.Add(InstallTarget.Create(file.Root, file.RelativePath).Key);
        foreach (var slot in slots)
        {
            if (slot.Entry is { } entry)
            {
                _entryTargets.Add(slot.Target.Key);
                if (FolderOf(entry.Kind, slot.Target, slot.Version) is { } folder)
                {
                    _oldFolders.TryAdd(folder.Id, folder);
                    _oldPlaces.TryAdd(folder.Place, folder);
                }
                if (PlayerStore.IsLoaderDll(entry.Kind, slot.Target)) _oldLoader = slot;
                if (ProxyLoader.IsDll(entry.Kind, slot.Target)) _oldProxies[ProxyLoader.Of(entry.Kind)!] = slot;
                if (entry.Kind == FileKind.ReShadeCore && ProxyLoader.IsSettings(slot.Target)) _settingsSources.Add(entry.SourcePath);
                if (slot.Key is not null && slot.Desired is null && slot.Reset is null && slot.Status != Status.Unsafe) _leaving.TryAdd(slot.Key.Id, slot);
            }
            if (slot.Desired is { } file)
            {
                _wantedTargets.Add(slot.Target.Key);
                if (FolderOf(file.Kind, slot.Target, file.Version) is { } folder) _wantedFolders.TryAdd(folder.Id, folder);
                if (PlayerStore.IsLoaderDll(file.Kind, slot.Target)) _newLoader = slot;
                if (ProxyLoader.IsDll(file.Kind, slot.Target)) _newProxies[ProxyLoader.Of(file.Kind)!] = slot;
                if (file.Kind == FileKind.ReShadeCore && ProxyLoader.IsSettings(slot.Target)) _settingsSources.Add(file.SourcePath);
                if (file.Kind == FileKind.ReShadePreset) _modsWithPresets.Add(file.ModId);
            }
        }
        // A file the other version made itself lies where this one brings its own.
        foreach (var slot in slots)
            if (slot is { Entry: null, Stat: { IsDirectory: false }, Desired: { } file } && !_found.Contains(slot.Target.Key) && FolderOf(file.Kind, slot.Target, file.Version) is { OfLoader: false } folder
                && _oldPlaces.TryGetValue(folder.Place, out var old) && !old.OfLoader && old.Id != folder.Id && !_oldFolders.ContainsKey(folder.Id))
            {
                var (name, prefix) = PlayerStore.KeysOf(old.Name, false, old.Version);
                (slot.OtherModsKey, slot.Outdated) = (new PlayerKey(name, prefix + Ue4ssPaths.PathInModFolder(slot.Target)), true);
                _handledLoose.Add(slot.Path);
            }
    }

    // ---------- one file ----------

    /// <summary>Null when the file is to be treated like any other: nothing of the player's is involved.</summary>
    private Incoming? DecidePlayerFile(Slot slot, DesiredFile file)
    {
        // Only the library's copy of ronbank's or ReShade's dll ever goes into the game, whatever is among the kept files.
        if (ProxyLoader.IsDll(file.Kind, file.Target)) return null;
        var decided = DecideCurrent(slot, file);
        return decided is null or Incoming.Needed && Revive(slot, file) ? Incoming.Carry : decided;
    }

    /// <summary>
    /// Another version is about to be installed: code that the player once changed in exactly that version comes back.
    /// </summary>
    private bool Revive(Slot slot, DesiredFile file)
    {
        if (PlayerStore.IsEditable(file.Kind, file.Target) || SourceStat(file.SourcePath) is not { IsDirectory: false } source) return false;
        // The same version stays as it is, and a file that is not ours is dealt with first.
        if (slot.Entry is { } entry ? entry.Sha256 is null || (SamePath(entry.SourcePath, file.SourcePath) && entry.Size == source.Size && entry.SourceMtimeTicks == source.MtimeTicks)
            : slot.Stat is not null && !slot.Outdated) return false;
        var kept = StoreOf(slot.Key!.Folder).Outdated.Where(f => !f.Gone && PlayerStore.Same(f.Path, slot.Key.Path)).ToList();
        if (kept.Count == 0) return false;
        var sha = Hash(file.SourcePath);
        if (slot.Entry?.Sha256 == sha || (slot.Stat is not null && SameAsSource(slot, file))) return false;
        if (kept.Where(f => f.Original == sha).MaxBy(f => f.Stat.MtimeTicks) is not { } stored) return false;
        (slot.Stored, slot.CarryFrom) = (stored, stored.FullPath);
        return true;
    }

    private Incoming? DecideCurrent(Slot slot, DesiredFile file)
    {
        if (slot.Reset is not null)
        {
            RequireSource(file);
            return SameAsSource(slot, file) ? null : Incoming.Needed;
        }
        // An original of the game is in the place. What the player had changed earlier still goes over it, also when the mod brings just what the game has.
        if (file.Kind == FileKind.GameConfig && (slot.Entry is null ? slot.Stat is not null : IsOriginalBack(slot)))
        {
            if (IsReset(file) || StoreOf(slot.Key!.Folder).Files.FirstOrDefault(f => !f.Gone && PlayerStore.Same(f.Path, slot.Key.Path)) is not { } changed) return null;
            RequireSource(file);
            (slot.Stored, slot.CarryFrom) = (changed, changed.FullPath);
            return Incoming.Carry;
        }
        if (slot.OtherModsKey is not null)
        {
            RequireSource(file);
            if (StoreOf(slot.Key!.Folder).Files.FirstOrDefault(f => !f.Gone && PlayerStore.Same(f.Path, slot.Key.Path)) is { } own && Fits(file, own.Original, null))
            {
                (slot.Stored, slot.CarryFrom) = (own, own.FullPath);
                return Incoming.Carry;
            }
            return slot.Status == Status.Changed || slot.Entry is null ? Incoming.Needed : null;
        }
        if (slot.Entry is { } entry)
        {
            if (slot.Status != Status.Changed) return null;
            var source = SourceStat(file.SourcePath);
            // Written to while it was shared: the library copy is damaged too, see Incoming.Damaged.
            if (source is { IsDirectory: false } && source.Size == slot.Stat!.Size && _fs.SameFile(slot.Path, file.SourcePath)) return null;
            if (SamePath(entry.SourcePath, file.SourcePath) && entry.Size == file.Size &&
                (source is null || (source.Size == entry.Size && source.MtimeTicks == entry.SourceMtimeTicks))) return Incoming.KeepPlayer;
            RequireSource(file);
            if (SameAsSource(slot, file)) return null;
            if (Fits(file, entry.Sha256, _oldLoader?.Entry!.Sha256))
            {
                slot.NewBase = true;
                return Incoming.KeepPlayer;
            }
            slot.Outdated = true;
            return Incoming.Needed;
        }

        if (slot.Stat is not null && (FolderOf(file.Kind, slot.Target, file.Version) is { } here ? _oldFolders.ContainsKey(here.Id) : ProxyLoader.Of(file.Kind) is { } proxy && _oldProxies.ContainsKey(proxy)))
        {
            // The mod (or the player, beside our ronbank or ReShade) made this file so far, or it was there before us; the new version brings one of the same name.
            if (SameAsSource(slot, file)) return null;
            RequireSource(file);
            // Code that was there before us is backed up like any other file in the way.
            if (_found.Contains(slot.Target.Key) && !Fits(file, null, null)) return null;
            _handledLoose.Add(slot.Path);
            if (Fits(file, null, null))
            {
                slot.NewBase = true;
                return Incoming.KeepPlayer;
            }
            slot.Outdated = true;
            return Incoming.Needed;
        }
        if (slot.Stat is not null && !IsByHand(slot, file) && SameAsSource(slot, file)) return null;

        if (_leaving.TryGetValue(slot.Key!.Id, out var old))
        {
            if (old.Status != Status.Changed || IsItsBackup(old)) return null;
            RequireSource(file);
            if (!Fits(file, old.Entry!.Sha256, _oldLoader?.Entry!.Sha256))
            {
                old.Outdated = true;
                return null;
            }
            old.CarriedAway = true;
            slot.CarryFrom = old.Path;
            return Incoming.Carry;
        }
        if (FolderOf(file.Kind, slot.Target, file.Version) is { } folder && _oldFolders.ContainsKey(folder.Elsewhere.Id))
        {
            var made = LooseFiles(folder.Elsewhere).FirstOrDefault(l => l.Key.Id == slot.Key.Id);
            if (made is null) return null;
            RequireSource(file);
            _handledLoose.Add(made.Path);
            if (Fits(file, null, null))
            {
                slot.CarryFrom = made.Path;
                return Incoming.Carry;
            }
            Retire(made.Path, slot.Key, made.Size, replaced: true, null);
            return null;
        }
        if (StoreOf(slot.Key.Folder).Files.FirstOrDefault(f => !f.Gone && PlayerStore.Same(f.Path, slot.Key.Path)) is not { } stored) return null;
        // Another mod with this script folder uses it as well; for this one the author's settings are the right ones now.
        if (stored.Original is not null && IsReset(file)) return null;
        RequireSource(file);
        if (Fits(file, stored.Original, stored.Loader))
        {
            slot.CarryFrom = stored.FullPath;
            slot.Stored = stored;
            return Incoming.Carry;
        }
        RetireStored(stored, replaced: true);
        return null;
    }

    /// <summary>May the player's version stand in for this file? Settings always, code only when it was made from the same original.</summary>
    /// <param name="loader">The UE4SS.dll that the player's UE4SS-settings.ini was used with; settings of another version are not.</param>
    private bool Fits(DesiredFile file, string? original, string? loader)
    {
        if (IsReset(file)) return false;
        var settingsOfLoader = file.Kind == FileKind.Ue4ssCore && PlayerStore.Same(PlayerStore.KeyOf(file.Kind, file.Target).Path, PlayerStore.SettingsFile);
        if (PlayerStore.IsEditable(file.Kind, file.Target) && (!settingsOfLoader || loader == NewLoaderSha())) return true;
        return original is not null && original == Hash(file.SourcePath);
    }

    private string? NewLoaderSha()
    {
        if (_newLoader?.Desired is not { } file) return null;
        if (_newLoaderSha is not null) return _newLoaderSha;
        var source = SourceStat(file.SourcePath);
        if (_newLoader.Entry is { Sha256: not null } entry && SamePath(entry.SourcePath, file.SourcePath) && entry.Size == file.Size &&
            (source is null || (source.Size == entry.Size && source.MtimeTicks == entry.SourceMtimeTicks))) return _newLoaderSha = entry.Sha256;
        RequireSource(file);
        return _newLoaderSha = Hash(file.SourcePath);
    }

    /// <summary>The changed file is just what was there before us (another tool put it back): nothing of the player's.</summary>
    private bool IsItsBackup(Slot slot) => slot.Entry is { HasBackup: true } && LinkToBackup(BackupPath(slot.Target)) is null && Identical(slot.Path, BackupPath(slot.Target));

    /// <summary>
    /// A setting of the game that a mod had replaced is what the game brought again: Steam has verified the files. That is dealt with as for
    /// a bank or a movie, and not kept as something the player changed.
    /// </summary>
    private bool IsOriginalBack(Slot slot) => slot is { Status: Status.Changed, Entry.Kind: FileKind.GameConfig } && IsItsBackup(slot);

    private bool IsPlayerCase(Slot slot, string backup, bool hasBackup)
    {
        if (slot.Key is null || IsOriginalBack(slot) || slot.In is Incoming.Damaged or Incoming.Adopt or Incoming.Convert) return false;
        if (slot.Entry is null) return slot.In == Incoming.KeepPlayer || slot.Outdated;
        return slot.Status == Status.Changed && !(slot.Desired is null && hasBackup && IsItsBackup(slot));
    }

    private void EmitPlayerFile(Slot slot, string backup, bool hasBackup)
    {
        var entry = slot.Entry;
        var file = slot.Desired;
        var key = slot.Key!;
        if (entry is { Kind: FileKind.GameConfig, HasBackup: true })
        {
            if (file is null && !hasBackup)
            {
                // Without it the game would lack a file that it had. For the same reason a bank stays.
                _plan.Warnings.Add(Trf($"{slot.Path} 原来的游戏文件的备份找不到了（mod 库可能被移动或删除），所以这个文件连同你的改动留在了原处，免得游戏缺文件。管理器不再管理它；在 Steam 里“验证游戏文件的完整性”可以把它换回原文件。"));
                _plan.LeftInPlace.Add(new DirRef(slot.Target.Root, slot.Target.RelativePath));
                return;
            }
            // An update of the game may have brought a new original. It cannot be told from what the player wrote, and that is never thrown away.
            if (_manifest.GameBuildId is { } before && _game.BuildId is { } now && before != now)
                _plan.Warnings.Add(Trf($"{slot.Path} 和装上时不一样了，而游戏在这之后更新过：可能是你改的，也可能是游戏换的，分不清，所以当作你改的保管。如果不是你改的，请停用 {entry.ModName} 并应用，在设置里清除为它保管的文件，再启用。"));
        }
        if (slot.In == Incoming.KeepPlayer)
        {
            _plan.PlayerFiles.Add(new PlayerFileStep(PlayerFileAction.Keep, key.Folder, key.Path));
            if (!slot.NewBase)
            {
                _plan.Entries.Add(entry! with { ModId = file!.ModId, ModName = file.ModName, Kind = file.Kind });
                return;
            }
            // A newer record of the same mod can wait for the next apply. One that names another mod cannot: this mod
            // could not be removed without it.
            if (entry is not null && entry.ModId != file!.ModId) _plan.Unrecorded++;
            _plan.Entries.Add(EntryOverPlayerFile(slot, file!, slot.Path, slot.Stat!, entry?.HasBackup ?? false));
            if (entry?.Sha256 != Hash(file!.SourcePath)) SayKept(key, file);
            return;
        }

        if (file is not null)
        {
            var isBackedUp = false;
            if (slot.Reset is not null) isBackedUp = DropSettings(slot, backup, hasBackup);
            else if (slot.OtherModsKey is { } other) Keep(slot.Path, other, slot.Stat!.Size, entry?.Sha256, entry is null ? false : entry.FoundNote);
            else Retire(slot.Path, key, slot.Stat!.Size, replaced: true, entry?.Sha256, entry is null ? false : entry.FoundNote);
            // Code in the folder of the other version that nobody installed may have been put there by hand: that is shown before it makes room.
            var asks = isBackedUp || entry is null && slot.OtherModsKey is not null && !PlayerStore.IsEditable(file.Kind, file.Target);
            _plan.Steps.Add(new DeployStep(!asks && (entry is null || entry.ModId == file.ModId) ? DeployAction.Update : DeployAction.Replace, slot.Target, file.ModName, file.Size, asks) { ModId = file.ModId });
            Arrive(slot, isBackedUp || (entry?.HasBackup ?? false));
            return;
        }

        var restore = hasBackup && entry!.HasBackup;
        if (!slot.CarriedAway)
        {
            var folder = FolderOf(entry!.Kind, slot.Target, slot.Version);
            var stillWanted = entry.Kind == FileKind.Ue4ssCore ? _newLoader is not null
                : ProxyLoader.Of(entry.Kind) is { } proxy ? _newProxies.ContainsKey(proxy)
                : entry.Kind == FileKind.ReShadePreset ? _modsWithPresets.Contains(entry.ModId)
                : folder is not null && (_wantedFolders.ContainsKey(folder.Id) || _wantedFolders.ContainsKey(folder.Elsewhere.Id));
            // One with a backup is a setting that may be the game's new one; it must not come back as the player's either.
            if (slot.Reset is not null && (!entry.Found || entry.HasBackup))
            {
                DropSettings(slot, backup, hasBackup);
            }
            else if (slot.Outdated)
            {
                Retire(slot.Path, key, slot.Stat!.Size, replaced: true, entry.Sha256, entry.FoundNote);
            }
            else if (stillWanted && !PlayerStore.IsEditable(entry.Kind, slot.Target))
            {
                Retire(slot.Path, key, slot.Stat!.Size, replaced: false, entry.Sha256, entry.FoundNote);
            }
            else if (stillWanted && ProxyLoader.Of(entry.Kind) is not null && !entry.HasBackup)
            {
                // The new version has no settings file; the player's works with it all the same.
                _plan.PlayerFiles.Add(new PlayerFileStep(PlayerFileAction.Keep, key.Folder, key.Path));
                return;
            }
            else if (stillWanted && folder is not null && !entry.HasBackup)
            {
                // Settings the new version no longer brings: from now on like a file the mod made itself.
                if (_wantedFolders.ContainsKey(folder.Id))
                {
                    // Unless it was there before us: then it goes on being that, and stays when the folder is emptied.
                    if (entry.Found) _plan.FoundFiles.Add(new DirRef(slot.Target.Root, slot.Target.RelativePath));
                    _plan.PlayerFiles.Add(new PlayerFileStep(PlayerFileAction.Keep, key.Folder, key.Path));
                    return;
                }
                _droppedSettings.Add(new LooseFile(slot.Path, slot.Target, key, slot.Stat!.Size, entry.Sha256, entry.FoundNote));
            }
            else
            {
                Keep(slot.Path, key, slot.Stat!.Size, entry.Sha256, entry.FoundNote);
            }
        }
        PruneModFolders(slot.Path);
        if (restore)
        {
            _afterCarry.Add((slot, () => PutBack(slot, backup, entry!.ModName, entry.ModId)));
            return;
        }
        if (entry!.HasBackup)
            _plan.Warnings.Add(Trf($"{slot.Path} 原来的文件的备份找不到了（mod 库可能被移动或删除），所以没有放回去。备份又能读到时，“移除所有 mod”会把它放回。"));
        _plan.Steps.Add(new DeployStep(DeployAction.Remove, slot.Target, entry.ModName, slot.Stat!.Size, false) { ModId = entry.ModId });
    }

    /// <summary>Puts the player's version where the mod's file would go. The folders are planned by the caller.</summary>
    private void Carry(Slot slot, DesiredFile file, bool hasBackup)
    {
        var from = slot.CarryFrom!;
        var stat = _fs.Stat(from)!;
        AddSpace(from, slot.Path, stat.Size);
        _plan.Arrive.Add(MoveOp(from, slot.Path, foreign: true));
        var entry = EntryOverPlayerFile(slot, file, from, stat, hasBackup);
        _plan.Entries.Add(entry);
        var original = slot.Stored is { } stored ? stored.Original : _leaving.GetValueOrDefault(slot.Key!.Id)?.Entry!.Sha256;
        if (original != entry.Sha256) SayKept(slot.Key!, file);
        if (slot.Stored is not null) TakeOut(slot.Stored);
        else _plan.PlayerFiles.Add(new PlayerFileStep(PlayerFileAction.Keep, slot.Key!.Folder, slot.Key.Path));
    }

    /// <summary>Describes the mod's own version, so that the player's file at the target counts as changed.</summary>
    private ManifestEntry EntryOverPlayerFile(Slot slot, DesiredFile file, string playerFile, FileStat stat, bool hasBackup)
    {
        var source = SourceStat(file.SourcePath)!;
        var sha = Hash(file.SourcePath);
        // Time 0 never matches a real file, so the content decides.
        var time = stat.Size == source.Size && Hash(playerFile) == sha ? stat.MtimeTicks : 0;
        return new ManifestEntry(slot.Target.Root, slot.Target.RelativePath, file.ModId, file.ModName, file.SourcePath, file.Kind,
            false, source.Size, time, source.MtimeTicks, sha, hasBackup, Found: playerFile == slot.Path ? slot.Entry?.Found ?? _found.Contains(slot.Target.Key)
                : slot.Stored is { } kept ? kept.Found != false : (_leaving.TryGetValue(slot.Key!.Id, out var old) && old.CarriedAway && old.Entry!.Found),
            FoundUnclear: playerFile == slot.Path ? slot.Entry?.FoundUnclear == true
                : slot.Stored is { } unnoted ? unnoted.Found is null : (_leaving.TryGetValue(slot.Key!.Id, out var before) && before.CarriedAway && before.Entry!.FoundUnclear));
    }

    // ---------- player-files ----------

    private Store StoreOf(string folder)
    {
        if (_stores.TryGetValue(folder, out var known)) return known;
        var store = new Store(folder, Path.Combine(_playerRoot, folder));
        _stores.Add(folder, store);
        var index = new Lazy<StoreIndex?>(() => PlayerStore.LoadIndex(_fs, Path.Combine(store.Directory, PlayerStore.IndexFile)));
        if (StoreProblem(store.Directory) is not null || _fs.Stat(_playerRoot) is null) return store;
        foreach (var (path, stat) in PlayerStore.Walk(_fs, store.Directory))
        {
            if (StateFiles.IsReserved(path) || !SafePath.TryNormalize(Path.GetRelativePath(store.Directory, path), out var relative, out _)) continue;
            var parts = relative.Split('/', 3);
            if (parts.Length == 3 && PlayerStore.Same(parts[0], PlayerStore.OutdatedFolder))
            {
                if (index.Value?.Files.FirstOrDefault(f => PlayerStore.Same(f.Path, relative)) is { } line)
                    store.Outdated.Add(new StoredFile(store, parts[2], path, stat) { Original = line.Original, Found = line.Found });
                continue;
            }
            if (PlayerStore.FromStored(relative) is not { } name) continue;
            var noted = index.Value?.Files.FirstOrDefault(f => PlayerStore.Same(f.Path, name));
            // From damaged notes nobody can tell which of them were in the game before the mod. The next index would say "nobody noted it".
            store.Files.Add(new StoredFile(store, name, path, stat) { Original = noted?.Original, Loader = noted?.Loader, Found = index.Value is null ? true : noted?.Found });
        }
        return store;
    }

    private string? StoreProblem(string directory) =>
        _fs.Stat(_playerRoot) is { IsLink: true } ? Trf($"{_playerRoot} 是一个链接，指向别的地方") : DirProblem(directory, _playerRoot);

    /// <summary>The player's file leaves the game and is kept.</summary>
    private void Keep(string from, PlayerKey key, long size, string? original, bool? wasFound = false)
    {
        var store = StoreOf(key.Folder);
        var older = store.Files.FirstOrDefault(f => !f.Gone && PlayerStore.Same(f.Path, key.Path));
        if (older is not null) RetireStored(older, replaced: null);
        var to = Path.Combine(store.Directory, PlayerStore.ToStored(key.Path).Replace('/', Path.DirectorySeparatorChar));
        RefuseLinks(Path.GetDirectoryName(to)!);
        // A folder where the file should be, or the other way round: the dated folders take anything.
        if (StoreProblem(Path.GetDirectoryName(to)!) is not null || (older is null && _fs.Stat(to) is not null))
        {
            Retire(from, key, size, replaced: null, original, wasFound);
            return;
        }
        MoveIntoStore(from, to, size);
        NoteIfOnlyOurs(key, from);
        var loader = PlayerStore.Same(key.Folder, PlayerStore.LoaderFolder) && PlayerStore.Same(key.Path, PlayerStore.SettingsFile) ? _oldLoader?.Entry!.Sha256 : null;
        store.Added.Add(new StoreIndexFile(key.Path, original, loader, wasFound));
        store.Changed = true;
        _plan.PlayerFiles.Add(new PlayerFileStep(PlayerFileAction.Store, key.Folder, key.Path));
    }

    /// <param name="replaced">True: a new version takes its place. False: the new version has no such file. Null: neither.</param>
    /// <param name="original">What the file was made from: with that version installed again it comes back, see <see cref="Revive"/>.</param>
    private void Retire(string from, PlayerKey key, long size, bool? replaced, string? original, bool? wasFound = false, bool quiet = false)
    {
        var date = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var top = Path.Combine(_playerRoot, key.Folder, PlayerStore.OutdatedFolder);
        RefuseLinks(top);
        string to;
        for (var n = 1; ; n++)
        {
            to = Path.Combine(top, n == 1 ? date : $"{date} ({n})", key.Path.Replace('/', Path.DirectorySeparatorChar));
            RefuseLinks(Path.GetDirectoryName(to)!);
            if (StoreProblem(Path.GetDirectoryName(to)!) is null && _fs.Stat(to) is null && _outdatedPaths.Add(to)) break;
        }
        MoveIntoStore(from, to, size);
        var store = StoreOf(key.Folder);
        store.Added.Add(new StoreIndexFile(Path.GetRelativePath(store.Directory, to).Replace(Path.DirectorySeparatorChar, '/'), original, null, wasFound));
        store.Changed = true;
        _plan.PlayerFiles.Add(new PlayerFileStep(quiet ? PlayerFileAction.Store : PlayerFileAction.Outdated, key.Folder, key.Path));
        if (quiet) return;
        // Settings are never taken back by themselves, see Revive.
        var back = original is null || !PlayerStore.IsPreset(key) && Ue4ssPaths.IsPlayerEditable(InGame($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{key.Folder}/{key.Path}")) ? "" : Tr("以后装回原来那个版本时会自动放回。");
        _plan.Warnings.Add(replaced switch
        {
            true => Trf($"你改过的 {key.Folder}/{key.Path} 换成了新版，旧的在 {to}，需要的话请重新改一遍。") + back,
            false => Trf($"新版不再包含 {key.Folder}/{key.Path}，你改过的那份移到了 {to}。") + back,
            null => Trf($"{key.Folder}/{key.Path} 有不止一份，较早的那份没有删除，移到了 {to}。"),
        });
    }

    private void RetireStored(StoredFile stored, bool? replaced)
    {
        Retire(stored.FullPath, new PlayerKey(stored.Store.Folder, stored.Path), stored.Stat.Size, replaced, stored.Original, stored.Found);
        MarkGone(stored);
    }

    private void TakeOut(StoredFile stored)
    {
        MarkGone(stored);
        NoteIfOnlyOurs(new PlayerKey(stored.Store.Folder, stored.Path), stored.FullPath);
        _plan.PlayerFiles.Add(new PlayerFileStep(PlayerFileAction.PutBack, stored.Store.Folder, stored.Path));
    }

    private void MarkGone(StoredFile stored)
    {
        stored.Gone = true;
        stored.Store.Changed = true;
        PruneStore(Path.GetDirectoryName(stored.FullPath)!);
    }

    private void MoveIntoStore(string from, string to, long size)
    {
        EnsureLibraryDirs(to);
        AddSpace(from, to, size);
        _plan.Vacate.Add(MoveOp(from, to, foreign: true));
    }

    private void RefuseLinks(string directory)
    {
        for (var dir = directory; dir.Length >= _playerRoot.Length; dir = Path.GetDirectoryName(dir)!)
            if (_fs.Stat(dir) is { IsLink: true })
                throw new DeploymentException(Trf($"不能把你改过的文件收进 {directory}：{dir} 是一个链接，指向别的地方。没有做任何改动，请先移走这个链接。"));
    }

    private void PruneStore(string directory)
    {
        for (var dir = directory; dir.Length >= _playerRoot.Length; dir = Path.GetDirectoryName(dir)!)
            if (_pruned.Add(dir)) _plan.PruneDirs.Add(dir);
    }

    private void WriteIndexes()
    {
        foreach (var store in _stores.Values.Where(s => s.Changed))
        {
            var path = Path.Combine(store.Directory, PlayerStore.IndexFile);
            if (_fs.Stat(path) is not null)
            {
                _plan.Arrive.Add(MoveOp(path, path + StateFiles.Old, foreign: false));
                _plan.Cleanup.Add(path + StateFiles.Old);
            }
            var lines = store.Files.Where(f => !f.Gone).Select(f => new StoreIndexFile(f.Path, f.Original, f.Loader, f.Found))
                .Concat(store.Outdated.Where(f => !f.Gone).Select(f => new StoreIndexFile(Path.GetRelativePath(store.Directory, f.FullPath).Replace(Path.DirectorySeparatorChar, '/'), f.Original, null, f.Found)))
                .Concat(store.Added)
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
            if (lines.Count > 0)
            {
                EnsureLibraryDirs(path);
                _plan.Arrive.Add(new JournalOp { Kind = OpKind.Write, To = path, Text = StateFiles.Serialize(new StoreIndex { Files = lines }) });
            }
            PruneStore(store.Directory);
        }
    }

    // ---------- whole folders ----------

    private List<LooseFile> LooseFiles(ModsFolder folder)
    {
        if (_loose.TryGetValue(folder.Id, out var known)) return known;
        var files = new List<LooseFile>();
        _loose.Add(folder.Id, files);
        var top = InGame($"{Ue4ssPaths.ModsRoot(folder.Layout)}/{folder.Name}");
        var topPath = Resolve(top);
        if (PathProblem(top, topPath, allowDirectory: true) is not null) return files;
        var (store, prefix) = PlayerStore.KeysOf(folder.Name, folder.OfLoader, folder.Version);
        foreach (var (path, stat) in PlayerStore.Walk(_fs, topPath))
        {
            if (StateFiles.IsReserved(path) || !SafePath.TryNormalize(Path.GetRelativePath(topPath, path), out var relative, out _)) continue;
            var target = InGame($"{top.RelativePath}/{relative}");
            if (!_entryTargets.Contains(target.Key) && !_found.Contains(target.Key)) files.Add(new LooseFile(path, target, new PlayerKey(store, prefix + relative), stat.Size));
        }
        return files;
    }

    /// <summary>Runs last, when it is known which files stay and which places the other steps use.</summary>
    private void FinishPlayerFiles(List<Slot> slots)
    {
        var next = _plan.Entries.Concat(_plan.Placed.Select(p => p.Entry)).Where(PlayerStore.Keeps)
            .Select(e => (Entry: e, Target: InstallTarget.Create(e.Root, e.RelativePath))).ToList();
        var inUse = new Dictionary<string, ModsFolder>();
        foreach (var (entry, target) in next)
            if (FolderOf(entry.Kind, target, entry.Version) is { } folder) inUse.TryAdd(folder.Id, folder);
        var loaderNow = next.Where(e => PlayerStore.IsLoaderDll(e.Entry.Kind, e.Target)).Select(e => e.Target).FirstOrDefault();
        var busy = _plan.Vacate.Concat(_plan.Arrive).SelectMany(op => op.From is null ? [op.To] : new[] { op.From, op.To }).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var folder in _oldFolders.Values)
            // Without a UE4SS of ours its folders are somebody else's; we only added a file to one.
            if (!inUse.ContainsKey(folder.Id) && (!folder.OfLoader || _oldLoader is not null)) EmptyFolder(folder, inUse.ContainsKey(folder.Elsewhere.Id), busy);
        foreach (var dropped in _droppedSettings) MoveOrKeep(dropped, elsewhere: true);

        var loaderArrives = loaderNow is not null && _oldLoader is null;
        foreach (var folder in inUse.Values)
        {
            RememberFound(folder, slots, busy, next.Where(e => !e.Entry.HasBackup).Select(e => e.Target.Key).ToHashSet());
            if (!_oldFolders.ContainsKey(folder.Id) && !_oldFolders.ContainsKey(folder.Elsewhere.Id) && (!folder.OfLoader || loaderArrives)) RefillFolder(folder);
        }
        if (loaderArrives)
        {
            foreach (var stored in StoreOf(PlayerStore.LoaderFolder).Files)
                if (!stored.Gone && stored.Original is not null && !stored.Path.StartsWith(PlayerStore.SameNamePrefix, StringComparison.OrdinalIgnoreCase)) RetireStored(stored, replaced: false);
        }
        FinishLoader(loaderNow, slots, inUse);
        var recorded = next.Select(e => e.Target).ToHashSet();
        foreach (var proxy in ProxyLoader.All) FinishProxyLoader(proxy, recorded, next.Any(e => e.Entry.Kind == proxy.Kind && ProxyLoader.IsDll(e.Entry.Kind, e.Target)));
        WriteIndexes();
        SaySummary();
    }

    /// <summary>Our last file left this folder: what the mod made there goes along.</summary>
    private void EmptyFolder(ModsFolder folder, bool elsewhere, HashSet<string> busy)
    {
        foreach (var file in LooseFiles(folder))
            if (!_handledLoose.Contains(file.Path) && !busy.Contains(file.Path)) MoveOrKeep(file, elsewhere);

        var top = InGame($"{Ue4ssPaths.ModsRoot(folder.Layout)}/{folder.Name}");
        var path = Resolve(top);
        if (PathProblem(top, path, allowDirectory: true) is not null) return;
        var folders = new List<string>();
        var links = new List<string>();
        PlayerStore.Walk(_fs, path, folders, links);
        foreach (var link in links) _plan.Warnings.Add(Trf($"{link} 是一个链接，指向别的地方，所以留在了原处，管理器没有动它。"));
        var others = _manifest.FoundFiles.Any(f => IsIn(folder, InstallTarget.Create(f.Root, f.RelativePath)));
        if (!others)
            foreach (var dir in folders.Prepend(path))
                if (_pruned.Add(dir)) _plan.PruneDirs.Add(dir);
    }

    private static bool IsIn(ModsFolder folder, InstallTarget target) =>
        Ue4ssPaths.ModFolder(target) is { } name && PlayerStore.Same(name, folder.Name) && PlayerStore.LayoutOf(target) == folder.Layout;

    private void MoveOrKeep(LooseFile file, bool elsewhere)
    {
        PruneModFolders(file.Path);
        if (elsewhere && MoveIntoGame(file.Path, OtherLayout(file.Target), file.Size))
            _plan.PlayerFiles.Add(new PlayerFileStep(PlayerFileAction.Keep, file.Key.Folder, file.Key.Path));
        else
            Keep(file.Path, file.Key, file.Size, file.Original, file.WasFound);
    }

    private static InstallTarget OtherLayout(InstallTarget target) =>
        Ue4ssPaths.ToLayout(target, PlayerStore.LayoutOf(target) == Ue4ssLayout.New ? Ue4ssLayout.Old : Ue4ssLayout.New);

    /// <summary>For files no record describes. False when the place is taken or must not be written to.</summary>
    private bool MoveIntoGame(string from, InstallTarget target, long size)
    {
        var path = Resolve(target);
        // The other version may just have had a file of that name.
        if (_wantedTargets.Contains(target.Key) || PathProblem(target, path) is not null || (_fs.Stat(path) is not null && !_plan.Vacate.Exists(op => SamePath(op.From ?? "", path)))) return false;
        EnsureTargetDirs(TargetRoot.Game, path, track: false);
        AddSpace(from, path, size);
        _plan.Arrive.Add(MoveOp(from, path, foreign: true));
        return true;
    }

    /// <summary>A script folder comes back: what the mod made there earlier comes too.</summary>
    private void RefillFolder(ModsFolder folder)
    {
        var (name, prefix) = PlayerStore.KeysOf(folder.Name, folder.OfLoader, folder.Version);
        foreach (var stored in StoreOf(name).Files)
        {
            if (stored.Gone || !stored.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            // The script folder of another mod called UE4SS shares the store with UE4SS itself.
            var target = InGame($"{Ue4ssPaths.ModsRoot(folder.Layout)}/{folder.Name}/{stored.Path[prefix.Length..]}");
            if (_wantedTargets.Contains(target.Key)) continue;
            if (stored.Original is not null && !Ue4ssPaths.IsPlayerEditable(target)) RetireStored(stored, replaced: false);
            else Refill(stored, target);
        }
    }

    private void Refill(StoredFile stored, InstallTarget target)
    {
        if (MoveIntoGame(stored.FullPath, target, stored.Stat.Size))
        {
            // It goes on being what was there before the mod. The record of the folder was made before this file came back.
            if (stored.Found == true) _plan.FoundFiles.Add(new DirRef(target.Root, target.RelativePath));
            TakeOut(stored);
        }
        else _plan.Warnings.Add(Trf($"{Resolve(target)} 这个位置不能放，或者已经有别的文件，所以之前收好的那份没有放回，仍保存在 {stored.FullPath}。"));
    }

    /// <param name="recorded">Files with an entry of their own from now on; it says what becomes of them.</param>
    private void RememberFound(ModsFolder folder, List<Slot> slots, HashSet<string> busy, HashSet<string> recorded)
    {
        _plan.FoundFiles.AddRange(_manifest.FoundFiles.Where(f => InstallTarget.Create(f.Root, f.RelativePath) is var target && IsIn(folder, target) && !recorded.Contains(target.Key)));
        // What we give back while the folder stays was there before us as well.
        _plan.FoundFiles.AddRange(_returned.Where(t => IsIn(folder, t)).Select(t => new DirRef(t.Root, t.RelativePath)));
        if (_oldPlaces.ContainsKey(folder.Place)) return;
        var arrived = slots.Where(s => s.Entry is null && s.Stat is not null && IsIn(folder, s.Target)).ToList();
        // Our own files after lost records: then the extra files are most likely made by the mod.
        if (RecordsLost && arrived.Any(s => s.In == Incoming.Adopt) && arrived.All(s => s.In == Incoming.Adopt)) return;
        foreach (var file in LooseFiles(folder))
            if (!_wantedTargets.Contains(file.Target.Key) && !busy.Contains(file.Path)) _plan.FoundFiles.Add(new DirRef(file.Target.Root, file.Target.RelativePath));
    }

    // ---------- UE4SS, ronbank and ReShade themselves ----------

    private List<(string Path, InstallTarget Target, long Size)> RuntimeFiles(IReadOnlyList<string> names, List<string> folders)
    {
        var files = new List<(string, InstallTarget, long)>();
        foreach (var name in names)
        {
            var target = InGame(name.TrimEnd('/'));
            var path = Resolve(target);
            if (PathProblem(target, path, allowDirectory: true) is not null || _fs.Stat(path) is not { } stat) continue;
            if (stat.IsDirectory != name.EndsWith('/')) continue;
            if (!stat.IsDirectory)
            {
                files.Add((path, target, stat.Size));
                continue;
            }
            var inside = new List<string>();
            foreach (var (file, fileStat) in PlayerStore.Walk(_fs, path, inside))
                if (SafePath.TryNormalize(Path.GetRelativePath(path, file), out var relative, out _)) files.Add((file, InGame($"{target.RelativePath}/{relative}"), fileStat.Size));
            folders.Add(path);
            folders.AddRange(inside);
        }
        return files;
    }

    private void FinishLoader(InstallTarget? now, List<Slot> slots, Dictionary<string, ModsFolder> inUse)
    {
        var stays = now is not null && _oldLoader is not null && _oldLoader.Target.Equals(now);
        if (now is not null)
        {
            var layout = PlayerStore.LayoutOf(now);
            var runtime = RuntimeFiles(Ue4ssPaths.RuntimeFiles(layout), []).Select(f => f.Target).ToList();
            if (stays) _plan.FoundFiles.AddRange(_manifest.FoundFiles.Where(f => runtime.Contains(InstallTarget.Create(f.Root, f.RelativePath))));
            else if (slots.First(s => s.Target.Equals(now)).In != Incoming.Adopt) _plan.FoundFiles.AddRange(runtime.Select(t => new DirRef(t.Root, t.RelativePath)));
        }
        if (_oldLoader is null || stays) return;

        var oldLayout = PlayerStore.LayoutOf(_oldLoader.Target);
        var folders = new List<string>();
        var left = RuntimeFiles(Ue4ssPaths.RuntimeFiles(oldLayout), folders).Where(f => !_found.Contains(f.Target.Key) && !_entryTargets.Contains(f.Target.Key)).ToList();
        StoreLogs(left, PlayerStore.LoaderFolder, Ue4ssPaths.Root(oldLayout));
        if (left.Count > 0) _plan.PruneDirs.AddRange(folders);

        var mods = ModsRoot(oldLayout);
        if (_fs.Stat(mods) is not { IsDirectory: true, IsLink: false }) return;
        var others = _fs.ListChildren(mods).Where(c => _fs.Stat(c) is { IsDirectory: true }).Select(c => Path.GetFileName(c)!)
            .Where(n => !PlayerStore.Same(n, PlayerStore.SharedFolder) && new ModsFolder(n, oldLayout, false).Place is var place && !_oldPlaces.ContainsKey(place) && inUse.Values.All(f => f.Place != place))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (others.Count == 0) return;
        _plan.Warnings.Add(Trf($"{mods} 里还有不是管理器装的脚本 mod：{string.Join(Tr("、"), others)}。它们留在原处，但没有 UE4SS 时不会运行。"));
        _quietFolders.Add(mods);
        _quietFolders.Add(Path.GetDirectoryName(mods)!);
    }

    /// <summary>What a loader wrote leaves with it. Only the files of its last stay are kept.</summary>
    /// <param name="root">The folder in the game the files are in.</param>
    private void StoreLogs(List<(string Path, InstallTarget Target, long Size)> files, string loader, string root)
    {
        if (files.Count == 0) return;
        var logs = Path.Combine(_playerRoot, loader, PlayerStore.LogFolder);
        RefuseLinks(logs);
        var oldFolders = new List<string>();
        foreach (var (path, _) in PlayerStore.Walk(_fs, logs, oldFolders))
        {
            _plan.Vacate.Add(MoveOp(path, path + StateFiles.Old, foreign: false));
            _plan.Cleanup.Add(path + StateFiles.Old);
        }
        foreach (var dir in oldFolders) PruneStore(dir);
        foreach (var (path, target, size) in files)
            MoveIntoStore(path, Path.Combine(logs, target.RelativePath[(root.Length + 1)..].Replace('/', Path.DirectorySeparatorChar)), size);
    }

    private void SkipProxyLoader(DesiredFile file, string reason)
    {
        _plan.Skipped.Add(new SkippedFile(file.Target, file.ModId, reason));
        // That another program replaced it was said already.
        if (!_replacedProxies.GetValueOrDefault(ProxyLoader.Of(file.Kind)!)) _plan.Warnings.Add(reason);
    }

    /// <summary>
    /// The same rule as in <see cref="WithoutBlockedProxy"/>, for the state of the disk the plan is made from: a dll that
    /// came in between must not be taken for ours or for an original of the game.
    /// </summary>
    private void RefuseTakenDll(ProxyLoader loader, List<Slot> slots)
    {
        if (slots.Find(s => s is { Entry: null, Stat: not null, Desired: { } file } && file.Kind == loader.Kind && ProxyLoader.IsDll(file.Kind, file.Target)) is not { } dll) return;
        SkipProxyLoader(dll.Desired!, loader.PlaceIsTaken(dll.Path, dll.Desired!.ModName));
        foreach (var slot in slots.Where(s => s.Desired?.Kind == loader.Kind))
        {
            slot.Desired = null;
            if (slot.Entry is null) slot.Key = null;
        }
    }

    /// <summary>
    /// The dll of ronbank or ReShade is only ever put into an empty place: a dsound.dll or dxgi.dll we did not install belongs to
    /// somebody else, also when it is the same program, and is neither replaced nor taken into the records. Then the settings are
    /// left out too, so that they do not change how the other one works. What the mods bring for it is installed all the same.
    /// </summary>
    private IReadOnlyList<DesiredFile> WithoutBlockedProxy(ProxyLoader loader, IReadOnlyList<DesiredFile> desired, Dictionary<string, Slot> byKey)
    {
        var files = desired.Where(f => f.Kind == loader.Kind).ToList();
        if (files.Count == 0) return desired;
        foreach (var file in files) Validate(file);
        var dll = files.Find(f => ProxyLoader.IsDll(f.Kind, f.Target)) ?? files[0] with { Target = InGame(loader.Dll) };
        var path = Resolve(dll.Target);
        var reason = !byKey.ContainsKey(dll.Target.Key) && _fs.Stat(path) is not null ? loader.PlaceIsTaken(path, dll.ModName)
            : PathProblem(dll.Target, path) is { } problem ? Trf($"不能写入 {path}：{problem}。所以 {dll.ModName} 没有装进游戏，其他 mod 不受影响。")
            : null;
        if (reason is not null)
        {
            SkipProxyLoader(dll, reason);
            return desired.Where(f => f.Kind != loader.Kind).ToList();
        }
        // Both work without their settings file.
        if (files.Find(f => !f.Target.Equals(dll.Target)) is not { } settings || PathProblem(settings.Target, Resolve(settings.Target)) is not { } why) return desired;
        SkipProxyLoader(settings, Trf($"不能写入 {Resolve(settings.Target)}：{why}。所以 {settings.ModName} 的设置文件没有装进游戏，其他文件不受影响。"));
        return desired.Where(f => f != settings).ToList();
    }

    /// <param name="recorded">Targets with an entry from now on.</param>
    /// <param name="stays">Our dll is in the game after this run.</param>
    private void FinishProxyLoader(ProxyLoader loader, HashSet<InstallTarget> recorded, bool stays)
    {
        // Also when another program replaced our dll: what lies beside it goes with that one now.
        var wasThere = _oldProxies.ContainsKey(loader);
        if (!stays && !wasThere) return;
        var settings = InGame(loader.Settings);
        var settingsKey = PlayerStore.KeyOf(loader.Kind, settings);
        // The log, and settings the player wrote beside a ronbank that came without any.
        var loose = RuntimeFiles([loader.Log, loader.Settings], []).Where(f => !_entryTargets.Contains(f.Target.Key) && !recorded.Contains(f.Target)).ToList();
        if (stays && wasThere)
        {
            _plan.FoundFiles.AddRange(_manifest.FoundFiles.Where(f => loose.Any(l => l.Target.Equals(InstallTarget.Create(f.Root, f.RelativePath)))));
        }
        else if (stays)
        {
            _plan.FoundFiles.AddRange(loose.Select(f => new DirRef(f.Target.Root, f.Target.RelativePath)));
            if (!recorded.Contains(settings) && StoreOf(loader.Folder).Files.FirstOrDefault(f => !f.Gone && PlayerStore.Same(f.Path, settingsKey.Path)) is { } stored) Refill(stored, settings);
        }
        else
        {
            var made = loose.Where(f => !_found.Contains(f.Target.Key)).ToList();
            foreach (var file in made.Where(f => f.Target.Equals(settings))) Keep(file.Path, settingsKey, file.Size, null);
            StoreLogs(made.Where(f => !f.Target.Equals(settings)).ToList(), loader.Folder, GameFolders.Binaries);
        }
    }

    private bool IsQuietFolder(string path) =>
        _quietFolders.Contains(path) ||
        new[] { ModsRoot(Ue4ssLayout.New), ModsRoot(Ue4ssLayout.Old) }.Any(m => path.StartsWith(m + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    // ---------- what the player is told ----------

    private void SayKept(PlayerKey key, DesiredFile file) =>
        _plan.Warnings.Add(PlayerStore.Same(key.Folder, PlayerStore.LoaderFolder) && PlayerStore.Same(key.Path, PlayerStore.SettingsFile)
            // Not only a new version: a mod can bring settings too, or the one that did is off now.
            ? Trf($"保留了你改过的 {key.Folder}/{key.Path}，UE4SS 用的是你这份。没有用上的那份在 mod 库里：{file.SourcePath}。")
            : Trf($"保留了你改过的 {key.Folder}/{key.Path}。新版自带的那份在 mod 库里：{file.SourcePath}。"));

    /// <summary>ReShade.ini in which only we chose a preset is kept like any other, but the player must not hear that they changed it.</summary>
    private void NoteIfOnlyOurs(PlayerKey key, string path)
    {
        if (key.Folder != ProxyLoader.ReShade.Folder || !PlayerStore.Same(key.Path, ReShadePaths.SettingsName)) return;
        try
        {
            if (_fs.ReadAll(path) is not { } data) return;
            var text = Encoding.UTF8.GetString(data);
            // The library's copy may be gone already; it is made from the default settings.
            if (ReShadeSettings.OnlyPresetChosen(text, ReShadePaths.DefaultSettings) ||
                _settingsSources.Any(s => _fs.ReadAll(s) is { } original && ReShadeSettings.OnlyPresetChosen(text, Encoding.UTF8.GetString(original)))) _notByPlayer.Add(key.Id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only a message depends on it.
        }
    }

    private void SaySummary()
    {
        SayReset();
        foreach (var group in _plan.PlayerFiles.Where(f => f.Action is PlayerFileAction.Store or PlayerFileAction.PutBack && !_notByPlayer.Contains(new PlayerKey(f.Folder, f.Path).Id) && !_putAway.Exists(p => (p.Folder, p.Path) == (f.Folder, f.Path))).GroupBy(f => (f.Action, f.Folder)))
        {
            var names = string.Join(Tr("、"), group.Take(3).Select(f => f.Path)) + (group.Count() > 3 ? Trf($" 等 {group.Count()} 个文件") : "");
            _plan.Warnings.Add(group.Key.Action == PlayerFileAction.Store
                ? Trf($"{group.Key.Folder} 里你改过的或 mod 自己生成的文件（{names}）已经收好，放在 {Path.Combine(_playerRoot, group.Key.Folder)}。再次启用时会放回。")
                : Trf($"之前收好的 {group.Key.Folder} 的文件（{names}）已经放回游戏。"));
        }
    }
}
