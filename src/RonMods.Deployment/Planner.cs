using RonMods.Contracts;

namespace RonMods.Deployment;

internal sealed class Plan
{
    // Run order: Vacate (everything that has to leave its place), MkDirs, Arrive.
    public List<JournalOp> Vacate { get; } = [];
    public List<JournalOp> MkDirs { get; } = [];
    public List<JournalOp> Arrive { get; } = [];
    public List<string> Cleanup { get; } = [];
    public List<string> RemoveDirs { get; } = [];
    public List<string> PruneDirs { get; } = [];
    public List<DeployStep> Steps { get; } = [];
    public List<DriftedFile> Drift { get; } = [];
    public List<string> Warnings { get; } = [];
    /// <summary>Entries of the next manifest that are known before running.</summary>
    public List<ManifestEntry> Entries { get; } = [];
    /// <summary>Entries that are completed from the result of their Place step.</summary>
    public List<(JournalOp Op, ManifestEntry Entry)> Placed { get; } = [];
    /// <summary>The mod that a step is for, also one that only makes room or a folder for its file.</summary>
    public Dictionary<JournalOp, Guid> Owners { get; } = [];
    /// <summary>The mod whose installed file a step takes away, moves or replaces, or whose original it puts back, with the place in the game.</summary>
    public Dictionary<JournalOp, (Guid Mod, string Path)> Holders { get; } = [];
    public List<DirRef> CreatedDirs { get; } = [];
    /// <summary>Bytes that will be written, by the folder whose volume receives them.</summary>
    public Dictionary<string, long> SpaceNeeded { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Files with the right content that are not in the manifest yet.</summary>
    public int Unrecorded { get; set; }
    public SetAsideManifest? SetAside { get; set; }
    public List<DirRef> HandedOver { get; } = [];
    public List<DirRef> LeftInPlace { get; } = [];
    public List<DirRef> FoundFiles { get; } = [];
    public List<PlayerFileStep> PlayerFiles { get; } = [];
    /// <summary>Wanted files that are deliberately not installed.</summary>
    public List<SkippedFile> Skipped { get; } = [];
    public List<DamagedSource> DamagedSources { get; } = [];
    /// <summary>False: this run leaves what an update of a mod left to do for the next apply.</summary>
    public bool Settles { get; set; }
    /// <summary>With <see cref="Settles"/>: the next <see cref="Manifest.SettledSettings"/>.</summary>
    public List<string>? SettledSettings { get; set; }

    public Journal ToJournal(string txId, Manifest before) => new()
    {
        Version = Manifest.VersionFor([.. before.Entries, .. Entries, .. Placed.Select(p => p.Entry)]),
        TxId = txId, Ops = [.. Vacate, .. MkDirs, .. Arrive], Cleanup = Cleanup, RemoveDirs = RemoveDirs, PruneDirs = PruneDirs,
    };
}

/// <summary>Compares what should be installed with the manifest and the disk. Reads only.</summary>
internal sealed partial class Planner
{
    private enum Status { None, Ours, Missing, Changed, Unsafe }
    private enum Incoming { None, Keep, Convert, Adopt, Skip, Damaged, Needed, Relocate, Place, KeepPlayer, Carry }

    private sealed class Slot(InstallTarget target, string path)
    {
        public InstallTarget Target { get; } = target;
        public string Path { get; } = path;
        public ManifestEntry? Entry;
        public Status Status;
        /// <summary>Nobody may read it, so nobody knows whether it was changed. It counts as ours, and the step that takes it away finds out.</summary>
        public bool Unreadable;
        public FileStat? Stat;
        public DesiredFile? Desired;
        public Incoming In;
        public Slot? RelocateFrom;
        public bool Claimed;
        /// <summary>For a file recorded as shared: whether it still is.</summary>
        public bool? ActuallyLinked;
        /// <summary>Set for files that may carry changes of the player.</summary>
        public PlayerKey? Key;
        /// <summary>The file in the game belongs to another mod than the one that comes: what the player changed is kept for that one.</summary>
        public PlayerKey? OtherModsKey;
        /// <summary>KeepPlayer: the player's file stays, but the mod's own version of it is another one now.</summary>
        public bool NewBase;
        /// <summary>The player's changed file belongs to an older version and makes room for the new one.</summary>
        public bool Outdated;
        /// <summary>Carry: the player's version that goes to this place; Stored when it comes out of player-files.</summary>
        public string? CarryFrom;
        public StoredFile? Stored;
        /// <summary>The player's version goes from here to the other layout.</summary>
        public bool CarriedAway;
        /// <summary>The version of the mod the file in the game belongs to, see <see cref="ModVersions"/>.</summary>
        public string? Version;
        /// <summary>The player changed these settings, and the mod was updated since: they make room for the author's.</summary>
        public ResetTask? Reset;
    }

    private readonly IFileSystem _fs;
    private readonly GameInstall _game;
    private readonly Manifest _manifest;
    private readonly string _txId;
    private readonly int _maxPath;
    private readonly CancellationToken _ct;
    private readonly string _originals;
    private readonly string _libraryRoot;
    private readonly Plan _plan = new();
    private readonly Dictionary<string, string?> _dirProblems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _hashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FileStat?> _sourceStats = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _knownDirs = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _plannedDirs = new(StringComparer.OrdinalIgnoreCase);

    public Planner(IFileSystem fs, GameInstall game, string gameId, string libraryRoot, Manifest manifest, LoadStatus manifestStatus, string txId, int maxPath, string playerRoot, CancellationToken ct)
    {
        (_fs, _game, _gameId, _manifest, _manifestStatus, _txId, _maxPath, _ct) = (fs, game, gameId, manifest, manifestStatus, txId, maxPath, ct);
        _libraryRoot = Path.GetFullPath(libraryRoot);
        _playerRoot = Path.GetFullPath(playerRoot);
        // One library can serve several game folders; each has its own originals.
        _originals = Path.Combine(_libraryRoot, "originals", gameId);
    }

    private readonly string _gameId;
    private readonly LoadStatus _manifestStatus;
    private bool? _recordsLost;

    /// <summary>
    /// We installed files and no longer know which: the manifest is damaged, or it is gone while originals we backed
    /// up are still in the library. A manifest that is merely missing is a game we never touched.
    /// </summary>
    private bool RecordsLost => _recordsLost ??= _manifestStatus == LoadStatus.Damaged ||
        (_manifestStatus == LoadStatus.Missing && new[] { TargetRoot.Game, TargetRoot.LocalAppData }.Any(root => Backups(root).Any(f => !StateFiles.IsReserved(f))));

    /// <summary>Everything that is backed up. Not what lies behind a link: that is somewhere else on the disk, and nobody's original.</summary>
    private List<string> Backups(TargetRoot root) => [.. PlayerStore.Walk(_fs, Path.Combine(_originals, root.ToString())).Select(f => f.Path)];

    private readonly Dictionary<string, string?> _backupLinks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A link on the way to this place among the backups. We make none in there, so it leads to files that are somebody else's.</summary>
    private string? LinkToBackup(string path)
    {
        if (path.Length <= _originals.Length || !path.StartsWith(_originals, StringComparison.OrdinalIgnoreCase)) return null;
        if (!_backupLinks.TryGetValue(path, out var link))
            _backupLinks[path] = link = _fs.Stat(path) is { IsLink: true } ? path : LinkToBackup(Path.GetDirectoryName(path)!);
        return link;
    }

    private FileStat? BackupStat(string backup) => LinkToBackup(backup) is null ? _fs.Stat(backup) : null;

    private string RootDir(TargetRoot root) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(root == TargetRoot.Game ? _game.RootPath : _game.LocalAppDataPath));

    private string Resolve(InstallTarget target) =>
        Path.Combine(RootDir(target.Root), target.RelativePath.Replace('/', Path.DirectorySeparatorChar));

    private string BackupPath(InstallTarget target) =>
        Path.Combine(_originals, target.Root.ToString(), target.RelativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Where a file goes that must not be put back but is not ours to delete: an outdated backup, or a file the player put over one of ours.</summary>
    private string SupersededPath(InstallTarget target) =>
        Path.Combine(_originals, SupersededFolder, _txId, target.Root.ToString(), target.RelativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The same for any path below the game, the save folder or the backups. Null for other places.</summary>
    private string? AsidePath(string path, string suffix)
    {
        foreach (var root in new[] { TargetRoot.Game, TargetRoot.LocalAppData })
            if (path.StartsWith(RootDir(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(_originals, SupersededFolder, _txId, root.ToString(), Path.GetRelativePath(RootDir(root), path)) + suffix;
        return path.StartsWith(_originals + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(_originals, SupersededFolder, _txId, Path.GetRelativePath(_originals, path)) + suffix : null;
    }

    /// <summary>
    /// An earlier run may have left a file under the temporary name this run is about to use, because it was not ours
    /// to delete. It is moved to the kept files first: in the way it would stop the run, and undoing would take it for ours.
    /// </summary>
    private void FreeName(string path, string suffix)
    {
        var name = path + suffix;
        if (_fs.Stat(name) is not { IsDirectory: false } left || AsidePath(path, suffix.Replace(".ronmods-", ".earlier-", StringComparison.Ordinal)) is not { } to) return;
        EnsureLibraryDirs(to);
        AddSpace(name, to, left.Size);
        _plan.Vacate.Add(MoveOp(name, to, foreign: true));
        _plan.Warnings.Add(Trf($"{name} 是以前的操作留下的旧文件，没有删除，移到了 {to}。确认不需要后可以手动删除。"));
    }

    // ---------- drift ----------

    public List<DriftedFile> Drift()
    {
        Classify();
        return _plan.Drift;
    }

    private List<Slot> Classify()
    {
        var slots = new List<Slot>(_manifest.Entries.Count);
        foreach (var entry in _manifest.Entries)
        {
            _ct.ThrowIfCancellationRequested();
            var target = InstallTarget.Create(entry.Root, entry.RelativePath);
            if (IsGivenUp(entry))
            {
                if (!ProxyLoader.IsDll(entry.Kind, target)) continue;
                _givenUp.Add(new DriftedFile(target, DriftKind.Changed, entry.ModName));
                _plan.Warnings.Add(Trf($"{Resolve(target)} 被别的程序换掉了，已经不是管理器装的那一份，所以它和它的设置文件都留在原处没有动，以后也不归管理器管。想用回 Mod 库里的 {entry.ModName}，请先移走这个文件，再点“应用”。"));
                continue;
            }
            var version = VersionOf(entry, target);
            var slot = new Slot(target, Resolve(target)) { Entry = entry, Version = version, Key = PlayerStore.Keeps(entry.Kind, target) ? PlayerStore.KeyOf(entry.Kind, target, entry.SourcePath, _libraryRoot, version) : null };
            slots.Add(slot);
            if (LeaveAlone.Mods.Contains(entry.ModId))
            {
                slot.Status = Status.Unsafe;
                slot.Version = entry.Version;
                continue;
            }
            if (PathProblem(target, slot.Path) is { } problem)
            {
                slot.Status = Status.Unsafe;
                _plan.Warnings.Add(Trf($"{slot.Path} 没有处理：{problem}。"));
                continue;
            }
            slot.Stat = _fs.Stat(slot.Path);
            try { slot.Status = CanBeRead(entry, slot.Path) ? StatusOf(entry, slot.Path, slot.Stat) : throw new UnreadableFileException(slot.Path); }
            catch (UnreadableFileException)
            {
                _unreadable.Add(entry.ModId);
                (slot.Status, slot.Unreadable) = (Status.Ours, true);
            }
            if (slot.Status == Status.Changed && MayBeOfUpdate(entry, target)) slot.Entry = entry with { Found = true };
            if (slot.Status == Status.Missing) _plan.Drift.Add(new DriftedFile(target, DriftKind.Missing, entry.ModName));
            else if (slot.Status == Status.Changed && (slot.Key is null || IsOriginalBack(slot))) _plan.Drift.Add(new DriftedFile(target, DriftKind.Changed, entry.ModName));
            else if (entry.HasBackup && BackupStat(BackupPath(target)) is null) _plan.Drift.Add(new DriftedFile(target, DriftKind.BackupMissing, entry.ModName) { FixedByApply = false });
        }
        return slots;
    }

    /// <summary>
    /// A setting of the game that was changed, and the game was updated since the last run: it may be the game's new file. Noted as one that
    /// is not ours to delete, because the next run no longer sees that there was an update.
    /// </summary>
    private bool MayBeOfUpdate(ManifestEntry entry, InstallTarget target) =>
        entry is { Kind: FileKind.GameConfig, HasBackup: true, Found: false } && _manifest.GameBuildId is { } before && _game.BuildId is { } now && before != now
        && !Identical(Resolve(target), BackupPath(target));

    /// <summary>Mods with a file that cannot be read. As a rule there are more, and waiting for each of them would take minutes.</summary>
    private readonly HashSet<Guid> _unreadable = [];
    private bool CanBeRead(ManifestEntry entry, string path) => !_unreadable.Contains(entry.ModId) || !ContentDecides(entry) || _fs.CanRead(path, patient: false);

    /// <summary>
    /// A file the player may edit is ours only by content: file times have coarse steps on some disks, and an edit
    /// of the same length right after installing keeps both size and time. These files are small.
    /// </summary>
    private static bool ContentDecides(ManifestEntry entry) => entry.Sha256 is not null && (entry.Kind == FileKind.GameDll || PlayerStore.Keeps(entry));

    /// <summary>
    /// Mods for which a file would have to be read that cannot be, in the game or in the library. The others can still be installed without them.
    /// What is installed stays, or the run that has to take it away finds out that it cannot.
    /// </summary>
    public IReadOnlyList<RefusedMod> FindUnreadable(IReadOnlyList<DesiredFile> desired)
    {
        var entries = _manifest.Entries.ToDictionary(e => InstallTarget.Create(e.Root, e.RelativePath).Key);
        var refused = new Dictionary<Guid, RefusedMod>();
        // What the game has in the save folder stays whatever it is.
        foreach (var file in desired.Where(f => f.Target.Root == TargetRoot.Game))
        {
            var path = Resolve(file.Target);
            if ((refused.TryGetValue(file.ModId, out var known) && !known.IsInstalled) || _fs.Stat(path) is not { IsDirectory: false, IsLink: false } stat) continue;
            if (entries.TryGetValue(file.Target.Key, out var entry))
            {
                if (known is null && entry.ModId == file.ModId && ContentDecides(entry) && !_fs.CanRead(path, patient: true))
                    refused[file.ModId] = new RefusedMod(file.ModId, Trf($"{new UnreadableFileException(path).Message}。请先改好它的权限，或者在杀毒软件里允许它。")) { IsInstalled = true };
                continue;
            }
            if (new[] { path, file.SourcePath }.FirstOrDefault(p => !_fs.CanRead(p, patient: true)) is not { } unread) continue;
            // Of UE4SS, ronbank and ReShade the manager knows what that means for whom.
            refused[file.ModId] = new RefusedMod(file.ModId, file.ModId == IModStore.LoaderId || file.ModId == IModStore.BankLoaderId || file.ModId == IModStore.ReShadeId
                ? Trf($"{new UnreadableFileException(unread).Message}。请先改好它的权限，或者在杀毒软件里允许它，再点一次“应用”。")
                : Trf($"{new UnreadableFileException(unread).Message}，所以这个 Mod 整个都没有装进游戏，这个文件留在原处没有动。请先改好它的权限，或者在杀毒软件里允许它，再点一次“应用”。"));
        }
        return [.. refused.Values];
    }

    /// <summary>Is the file at the target still the one we installed?</summary>
    private Status StatusOf(ManifestEntry entry, string path, FileStat? stat)
    {
        if (stat is null) return Status.Missing;
        if (stat.Size == entry.Size && stat.MtimeTicks == entry.MtimeTicks && !ContentDecides(entry)) return Status.Ours;
        // Being the same file as the library copy proves nothing: writing into a shared file changes both.
        // Same size, other time: a tool that copied the game folder without keeping times. Only the content can tell.
        if (stat.Size == entry.Size && entry.Sha256 is not null && Hash(path) == entry.Sha256) return Status.Ours;
        return Status.Changed;
    }

    private readonly Dictionary<ProxyLoader, bool> _replacedProxies = [];
    private readonly List<DriftedFile> _givenUp = [];
    private bool? _otherReShade;

    /// <summary>
    /// The player put another ReShade over ours. It uses the same standard shaders, so they stay with it. Another tool in that place
    /// has no use for them.
    /// </summary>
    public bool IsOtherReShade() => _manifest.Entries.Find(e => e.Kind == FileKind.ReShadeCore && IsReplacedDll(e)) is { } dll
        && Resolve(InstallTarget.Create(dll.Root, dll.RelativePath)) is var path && _fs.Stat(path) is { IsDirectory: false, Size: <= ReShadePaths.MaxDllSize }
        && _fs.ReadAll(path) is { } content && content.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(ReShadePaths.ContentMark)) >= 0;

    /// <summary>
    /// With the dll its settings are somebody else's too: most likely the player installed the program over ours, and it goes on
    /// with this file. One answer for the whole plan.
    /// </summary>
    private bool IsGivenUp(ManifestEntry entry)
    {
        if (ProxyLoader.IsStandardShader(entry)) return _otherReShade ??= IsOtherReShade();
        if (ProxyLoader.Of(entry.Kind) is not { } loader) return false;
        if (!_replacedProxies.TryGetValue(loader, out var replaced)) _replacedProxies[loader] = replaced = _manifest.Entries.Any(e => e.Kind == loader.Kind && IsReplacedDll(e));
        return replaced;
    }

    /// <summary>
    /// The dll of ronbank or ReShade as we installed it is the one the player agreed to. Anything else in its place is somebody
    /// else's: the record ends, and the file stays where it is whatever happens to ronbank or ReShade.
    /// </summary>
    public bool IsReplacedDll(ManifestEntry entry)
    {
        var target = InstallTarget.Create(entry.Root, entry.RelativePath);
        if (!ProxyLoader.IsDll(entry.Kind, target)) return false;
        var path = Resolve(target);
        var stat = _fs.Stat(path);
        try { return stat is not null && (stat.IsLink || stat.IsDirectory || StatusOf(entry, path, stat) == Status.Changed); }
        catch (UnreadableFileException) { return false; } // nothing says that it is another one
    }

    /// <summary>What we have in the game.</summary>
    private IEnumerable<ManifestEntry> Owned => _manifest.Entries.Where(e => !IsGivenUp(e));

    // ---------- plan ----------

    public LeaveAlone LeaveAlone { get; init; } = LeaveAlone.Nothing;

    /// <param name="restoreOrphans">Also put back backups the manifest does not know (after a lost manifest).</param>
    /// <param name="settle">Also carry out <see cref="ModSettings.Resets"/>. Not when the player only wants the mods out of the game.</param>
    public Plan Build(IReadOnlyList<DesiredFile> desired, bool restoreOrphans, bool settle = false)
    {
        if (settle) PrepareResets(desired);
        var slots = Classify();
        ResetSettings(slots);
        // Nothing on disk is to be done for these, but the records are wrong until the next run, and the player has not been told.
        // Not part of Drift(): there it would count as a file that applying puts right.
        _plan.Drift.AddRange(_givenUp);
        var byKey = slots.ToDictionary(s => s.Target.Key);
        var wanted = new HashSet<string>();
        foreach (var loader in ProxyLoader.All) desired = WithoutBlockedProxy(loader, desired, byKey);
        foreach (var file in desired.Select(AsInLibrary))
        {
            _ct.ThrowIfCancellationRequested();
            Validate(file);
            if (!wanted.Add(file.Target.Key)) throw new DeploymentException(Trf($"有两个文件要装到同一个位置：{file.Target.RelativePath}。没有做任何改动。"));
            if (IsPlayersNote(file, byKey))
            {
                _plan.Skipped.Add(new SkippedFile(file.Target, file.ModId, Trf($"游戏的 Win64 文件夹里已经有你自己放的 {GameDllPaths.Inside(file.Target)}，所以没有动它，{file.ModName} 的这份说明没有放进游戏。Mod 不受影响。")));
                continue;
            }
            if (!byKey.TryGetValue(file.Target.Key, out var slot))
            {
                var path = Resolve(file.Target);
                if (PathProblem(file.Target, path) is { } problem)
                    throw new DeploymentException(Trf($"不能写入 {path}：{problem}。没有做任何改动。"));
                slot = new Slot(file.Target, path) { Stat = _fs.Stat(path) };
                slots.Add(slot);
                byKey.Add(file.Target.Key, slot);
            }
            else if (slot.Status == Status.Unsafe)
            {
                throw new DeploymentException(PathProblem(slot.Target, slot.Path) is { } problem ? Trf($"不能写入 {slot.Path}：{problem}。没有做任何改动。")
                    : Trf($"不能写入 {slot.Path}：{slot.Entry!.ModName} 的文件还在那里，这次不能动它。没有做任何改动。"));
            }
            slot.Desired = file;
            if (!file.KeepsPlayerChanges) continue;
            var key = PlayerStore.KeyOf(file.Kind, file.Target, file.SourcePath, _libraryRoot, file.Version);
            if ((PlayerStore.IsPerMod(file.Kind) || slot.Version != file.Version) && slot.Key is { } old && old.Id != key.Id) (slot.OtherModsKey, slot.Key) = (old, key);
            else slot.Key ??= key;
        }
        foreach (var loader in ProxyLoader.All) RefuseTakenDll(loader, slots);
        PreparePlayerFiles(slots);
        FindDamagedSources(slots);
        FindPutInByHand(slots);

        foreach (var slot in slots)
            if (slot.Desired is { } file) slot.In = Decide(slot, file);
        foreach (var slot in slots)
            if (slot.In == Incoming.Needed) ChooseSource(slot, slots);
        foreach (var slot in slots)
            if (slot.Desired is { } file && slot.In is Incoming.Place or Incoming.Convert && _damaged.ContainsKey(file.SourcePath)) RefuseDamaged(slot, file);
        foreach (var slot in slots)
        {
            _ct.ThrowIfCancellationRequested();
            EmitFor(slot, () => Emit(slot));
        }
        foreach (var (slot, putBack) in _afterCarry) EmitFor(slot, putBack);
        NoteVersions(byKey);
        if (restoreOrphans) RestoreOrphans(byKey);
        // In every plan, so that a preview shows exactly what applying does.
        RemoveUnrecorded(byKey, restoreOrphans);
        FinishPlayerFiles(slots);
        CarryLeftInPlace(restoreOrphans);
        SetFoundAside();
        NoteLooseHolders();
        PlanDirectoryRemoval();
        SettleLostBackups();
        return _plan;
    }

    /// <summary>What <paramref name="emit"/> plans is for this file. Who is to blame when a step is refused decides what can be left out for it.</summary>
    private void EmitFor(Slot slot, Action emit)
    {
        var (vacate, folders, arrive) = (_plan.Vacate.Count, _plan.MkDirs.Count, _plan.Arrive.Count);
        emit();
        var steps = _plan.Vacate.Skip(vacate).Concat(_plan.MkDirs.Skip(folders)).Concat(_plan.Arrive.Skip(arrive));
        // A new file in the place of one that is gone, or that made room already, is nothing of what was installed.
        var holder = slot.Entry ?? slot.RelocateFrom?.Entry;
        foreach (var op in steps)
        {
            if ((slot.Desired?.ModId ?? slot.Entry?.ModId) is { } owner) _plan.Owners[op] = owner;
            if (holder is not null && op.Kind is OpKind.Move or OpKind.Swap) _plan.Holders[op] = (holder.ModId, slot.Entry is null ? slot.RelocateFrom!.Path : slot.Path);
        }
    }

    /// <summary>Files that a mod made in its script folder, and what UE4SS, ronbank and ReShade wrote, leave with it. Then it is theirs as well.</summary>
    private void NoteLooseHolders()
    {
        var root = RootDir(TargetRoot.Game) + Path.DirectorySeparatorChar;
        foreach (var op in _plan.Vacate.Concat(_plan.Arrive))
        {
            if (op.Kind != OpKind.Move || _plan.Holders.ContainsKey(op) || !op.From!.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                || !SafePath.TryNormalize(op.From[root.Length..], out var relative, out _)) continue;
            var target = InGame(relative);
            var folder = Ue4ssPaths.ModFolder(target);
            var owner = _manifest.Entries.Find(e => InstallTarget.Create(e.Root, e.RelativePath).Equals(target)) ?? _manifest.Entries.Find(e => InstallTarget.Create(e.Root, e.RelativePath) is var place && (folder is not null
                ? Ue4ssPaths.ModFolder(place) is { } other && PlayerStore.Same(other, folder) && PlayerStore.LayoutOf(place) == PlayerStore.LayoutOf(target)
                : ProxyLoader.Of(e.Kind) is { } proxy ? PlayerStore.Same(relative, proxy.Log) || PlayerStore.Same(relative, proxy.Settings)
                : e.Kind == FileKind.Ue4ssCore && PlayerStore.IsLoaderDll(e.Kind, place) && relative.StartsWith(Ue4ssPaths.Root(PlayerStore.LayoutOf(place)) + "/", StringComparison.OrdinalIgnoreCase)));
            if (owner is not null) _plan.Holders[op] = (owner.ModId, op.From);
        }
    }

    // ---------- library files that are gone or were changed ----------

    /// <summary>Library files with another size than when they were imported. The player may have put them there, so nobody judges them.</summary>
    private readonly HashSet<string> _resized = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What is in the library now is what gets installed, so its size counts everywhere, in the records too.</summary>
    private DesiredFile AsInLibrary(DesiredFile file)
    {
        if (SourceStat(file.SourcePath) is not { IsDirectory: false } source || source.Size == file.Size) return file;
        _resized.Add(file.SourcePath);
        return file with { Size = source.Size };
    }

    /// <summary>Wanted files that the library no longer has. In the save folder a file that is not ours stays, so there ours is not needed.</summary>
    public IReadOnlyList<DesiredFile> FindMissing(IReadOnlyList<DesiredFile> desired)
    {
        var gone = desired.Where(f => SourceStat(f.SourcePath) is not { IsDirectory: false }).ToList();
        if (gone.All(f => f.Target.Root == TargetRoot.Game)) return gone;
        var ours = _manifest.Entries.Where(e => e.Root != TargetRoot.Game).ToDictionary(e => InstallTarget.Create(e.Root, e.RelativePath).Key);
        return gone.Where(f => f.Target.Root == TargetRoot.Game || Resolve(f.Target) is var path && _fs.Stat(path) is var there
            && (there is null || (ours.TryGetValue(f.Target.Key, out var entry) && StatusOf(entry, path, there) == Status.Ours))).ToList();
    }

    /// <summary>
    /// A lost backup cannot be repaired, so it is no reason to apply as long as the record that misses it stays. When
    /// the record goes (the mod is switched off), applying does end it.
    /// </summary>
    private void SettleLostBackups()
    {
        var waiting = _plan.Entries.Concat(_plan.Placed.Select(p => p.Entry)).Where(e => e.HasBackup).Select(e => InstallTarget.Create(e.Root, e.RelativePath).Key).ToHashSet();
        for (var i = 0; i < _plan.Drift.Count; i++)
            if (_plan.Drift[i] is { Kind: DriftKind.BackupMissing } lost) _plan.Drift[i] = lost with { FixedByApply = !waiting.Contains(lost.Target.Key) };
    }

    /// <summary>Takes out the files of one mod. Every other entry is carried over untouched, drifted or not.</summary>
    public Plan BuildRemoval(Guid modId)
    {
        var slots = Classify();
        PreparePlayerFiles(slots);
        foreach (var slot in slots)
        {
            _ct.ThrowIfCancellationRequested();
            if (slot.Entry!.ModId == modId) EmitFor(slot, () => Emit(slot));
            else _plan.Entries.Add(slot.Entry with { Version = slot.Version });
        }
        foreach (var (slot, putBack) in _afterCarry) EmitFor(slot, putBack);
        FinishPlayerFiles(slots);
        _plan.HandedOver.AddRange(_manifest.HandedOver);
        _plan.DamagedSources.AddRange(_manifest.DamagedSources);
        CarryLeftInPlace(restoring: false);
        SetFoundAside();
        NoteLooseHolders();
        PlanDirectoryRemoval();
        return _plan;
    }

    /// <summary>
    /// Files we had to leave because their backup was unreachable (library on a drive that was not there). When the
    /// backup can be read again, "remove all mods" can finish the job, and the player should hear that.
    /// </summary>
    private void CarryLeftInPlace(bool restoring)
    {
        var owned = _plan.Entries.Concat(_plan.Placed.Select(p => p.Entry)).Select(e => InstallTarget.Create(e.Root, e.RelativePath).Key).ToHashSet();
        var added = _plan.LeftInPlace.ToList();
        foreach (var left in _manifest.LeftInPlace)
        {
            var target = InstallTarget.Create(left.Root, left.RelativePath);
            if (owned.Contains(target.Key) || added.Contains(left)) continue;
            var path = Resolve(target);
            if (PathProblem(target, path) is not null || _fs.Stat(path) is null) continue;
            var backupIsBack = BackupStat(BackupPath(target)) is { IsDirectory: false };
            // "Remove all mods" has just dealt with it as far as the backup allowed.
            if (restoring && backupIsBack) continue;
            _plan.LeftInPlace.Add(left);
            if (backupIsBack)
                _plan.Warnings.Add(Trf($"{path} 之前因为读不到原文件的备份而留在了游戏里。现在备份又能读到了，“移除所有 Mod”可以把原文件放回去。"));
        }
    }

    /// <summary>A text about a mod that we did not put there. It is the player's and stays; the mod works without its own.</summary>
    private bool IsPlayersNote(DesiredFile file, Dictionary<string, Slot> byKey) =>
        file.Kind == FileKind.GameDll && GameDllPaths.IsNote(file.Target) && !byKey.ContainsKey(file.Target.Key) && _fs.Stat(Resolve(file.Target)) is { IsDirectory: false };

    private readonly HashSet<Guid> _putInByHand = [];

    /// <summary>
    /// Dlls and scripts in the place of a mod's that we did not install. As long as there are records, they were put in by hand: they are backed
    /// up and come back, also a file that is the very same. Without any, as on the first run, they may just as well be ours from before the
    /// program was installed anew, and if those came "back", the mod could never be switched off. Then only a file with other content shows
    /// that all of them are the player's. Where everything is the mod's own, it is taken over, and set aside when the mod leaves.
    /// </summary>
    private void FindPutInByHand(List<Slot> slots)
    {
        if (RecordsLost) return;
        foreach (var slot in slots)
            if (slot.Desired is { } file && IsUnrecordedCode(slot, file) && Path.GetFileName(slot.Path) is var name && !name.Equals(Ue4ssPaths.EnabledFile, StringComparison.OrdinalIgnoreCase)
                && !GameDllPaths.IsNote(InGame(name)) && SourceStat(file.SourcePath) is not null && !SameAsSource(slot, file))
                _putInByHand.Add(file.ModId);
    }

    private bool IsUnrecordedCode(Slot slot, DesiredFile file) => slot is { Entry: null, Stat.IsDirectory: false } && file.Kind is FileKind.GameDll or FileKind.Ue4ssMod
        && (FolderOf(file.Kind, slot.Target, file.Version) is not { } folder || !_oldFolders.ContainsKey(folder.Id) || _found.Contains(slot.Target.Key));

    // One of ours that had to stay behind has no record either.
    private bool IsByHand(Slot slot, DesiredFile file) => IsUnrecordedCode(slot, file) && !RecordsLost && (_putInByHand.Contains(file.ModId)
        || (_manifestStatus == LoadStatus.Ok && !_manifest.LeftInPlace.Exists(l => InstallTarget.Create(l.Root, l.RelativePath).Key == slot.Target.Key)));

    private void Validate(DesiredFile file)
    {
        var name = file.Target.RelativePath;
        if (file.Kind == FileKind.PlayerSave)
            throw new DeploymentException(Trf($"{name} 是玩家存档，管理器不会安装或覆盖存档。没有做任何改动。"));
        if (!file.Kind.CanDeploy())
            throw new DeploymentException(Trf($"{name} 属于管理器不自动安装的类型（{file.Kind}）。没有做任何改动。"));
        if (file.Kind is FileKind.LogicModPak or FileKind.Ue4ssMod or FileKind.Ue4ssCore && !Ue4ssPaths.Fits(file.Kind, file.Target))
            throw new DeploymentException(Trf($"{name} 不在 UE4SS 或 LogicMods 的文件夹里，管理器不会把这类文件写到别的地方。没有做任何改动。"));
        if (file.Kind == FileKind.GameDll && !GameDllPaths.Fits(file.Target))
            throw new DeploymentException(Trf($"{name} 不在游戏程序旁边，或者是游戏和别的工具专用的名字，管理器不会把这类文件写到那里。没有做任何改动。"));
        if (file.Kind == FileKind.GameConfig && !GameConfigPaths.Fits(file.Target))
            throw new DeploymentException(Trf($"{name} 不是游戏配置文件夹 ReadyOrNot\\Config 里的 ini，管理器不会把这类文件写到别的地方。没有做任何改动。"));
        if (ProxyLoader.Of(file.Kind) is { } loader && !loader.Fits(file.Target)) throw new DeploymentException(loader.WrongPlace(name));
        if (file.Kind is FileKind.ReShadePreset or FileKind.ReShadeShader && !ReShadePaths.FitsMod(file.Kind, file.Target))
            throw new DeploymentException(Trf($"{name} 不在 ReShade 的预设或着色器文件夹里，管理器不会把这类文件写到别的地方。没有做任何改动。"));
        if (StateFiles.IsReserved(name))
            throw new DeploymentException(Trf($"{name} 的名字和管理器的临时文件冲突，不能安装。没有做任何改动。"));
        var fileName = name[(name.LastIndexOf('/') + 1)..];
        var inSaveFolder = file.Target.Root == TargetRoot.LocalAppData &&
                           name.StartsWith(GameFolders.SaveGames + "/", StringComparison.OrdinalIgnoreCase);
        if (file.Kind == FileKind.WorldGenSave)
        {
            if (!inSaveFolder || !fileName.EndsWith(".sav", StringComparison.OrdinalIgnoreCase) || !fileName.Contains("WorldGen", StringComparison.OrdinalIgnoreCase))
                throw new DeploymentException(Trf($"{name} 不像地图缓存文件（应为存档文件夹里的 *WorldGen*.sav），为保护存档没有安装。没有做任何改动。"));
        }
        else if (file.Target.Root != TargetRoot.Game)
        {
            throw new DeploymentException(Trf($"{name} 不是地图缓存，不能写进存档所在的文件夹。没有做任何改动。"));
        }
    }

    /// <summary>Null when the path is fine. Otherwise why we will not write there.</summary>
    public string? PathProblem(InstallTarget target, string path, bool allowDirectory = false)
    {
        var root = RootDir(target.Root);
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return Tr("它不在游戏或存档文件夹里面");
        if (IsTooLong(full))
            return Trf($"完整路径有 {full.Length} 个字符，加上临时文件名会超过 Windows 的 {_maxPath} 字符上限，可以把游戏移到路径更短的文件夹");
        if (DirProblem(Path.GetDirectoryName(full)!, root) is { } problem) return problem;
        var stat = _fs.Stat(full);
        if (stat is { IsLink: true }) return Tr("这个位置是一个链接，指向别的地方");
        if (stat is { IsDirectory: true } && !allowDirectory) return Tr("这个位置是一个文件夹");
        return null;
    }

    /// <summary>Counted as Windows does, in UTF-16 units. While it is written, the file has one of our suffixes.</summary>
    private bool IsTooLong(string fullPath) => fullPath.Length + StateFiles.Temp.Length >= _maxPath;

    /// <summary>One entry per mod, naming its longest path.</summary>
    public IReadOnlyList<RefusedMod> FindTooLong(IReadOnlyList<DesiredFile> desired)
    {
        var refused = new List<RefusedMod>();
        foreach (var mod in desired.Select(f => (File: f, Path: Path.GetFullPath(Resolve(f.Target)))).Where(f => IsTooLong(f.Path)).GroupBy(f => f.File.ModId))
        {
            var (file, path) = mod.MaxBy(f => f.Path.Length);
            var others = mod.Count() > 1 ? Trf($"（这样的文件共有 {mod.Count()} 个，这是最长的）") : "";
            var advice = file.Target.Root == TargetRoot.Game
                ? Tr("可以在 Steam 里把游戏移到路径更短的库文件夹，例如 D:\\SteamLibrary。在管理器里给 Mod 改名没有用，安装用的文件夹名不会跟着变。")
                : Tr("这个文件要放进游戏的存档文件夹，它的位置改不了，所以这个 Mod 在这台电脑上装不了。在管理器里给 Mod 改名没有用。");
            refused.Add(new RefusedMod(mod.Key,
                Trf($"{file.ModName} 有文件的路径太长：{path}，共 {path.Length} 个字符{others}。安装时还要加上临时文件名，最多只能有 {_maxPath - 1 - StateFiles.Temp.Length} 个字符，所以这个 Mod 整个都不会装进游戏。{advice}")));
        }
        return refused;
    }

    private string? DirProblem(string dir, string root)
    {
        if (dir.Length <= root.Length) return null;
        if (_dirProblems.TryGetValue(dir, out var known)) return known;
        var problem = DirProblem(Path.GetDirectoryName(dir)!, root);
        if (problem is null)
        {
            var stat = _fs.Stat(dir);
            // A junction or symlink inside the game folder could send our writes anywhere on the disk.
            if (stat is { IsLink: true }) problem = Trf($"路径中的 {dir} 是一个链接，指向别的地方");
            else if (stat is { IsDirectory: false }) problem = Trf($"路径中的 {dir} 是文件而不是文件夹");
        }
        _dirProblems[dir] = problem;
        return problem;
    }

    private FileStat? SourceStat(string path)
    {
        if (!_sourceStats.TryGetValue(path, out var stat)) _sourceStats[path] = stat = _fs.Stat(path);
        return stat;
    }

    private string Hash(string path)
    {
        if (_hashes.TryGetValue(path, out var hash)) return hash;
        try { return _hashes[path] = _fs.Hash(path, _ct); }
        catch (Exception e) when (UnreadableFileException.IsReason(e)) { throw new UnreadableFileException(path, e); }
    }

    private bool Identical(string a, string b)
    {
        var x = _fs.Stat(a);
        var y = _fs.Stat(b);
        if (x is null || y is null || x.IsDirectory || y.IsDirectory) return false;
        return x.Size == y.Size && (_fs.SameFile(a, b) || Hash(a) == Hash(b));
    }

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private Incoming Decide(Slot slot, DesiredFile file)
    {
        if (slot.Key is not null && DecidePlayerFile(slot, file) is { } decided) return decided;
        if (slot.Status == Status.Ours)
        {
            var entry = slot.Entry!;
            var source = SourceStat(file.SourcePath);
            if (SamePath(entry.SourcePath, file.SourcePath) && entry.Size == file.Size)
            {
                if (source is null)
                {
                    _plan.Warnings.Add(Trf($"Mod 库里的 {file.SourcePath} 不见了。游戏里已经装好的那一份还在，没有改动。"));
                    return Incoming.Keep;
                }
                if (source.Size == entry.Size && source.MtimeTicks == entry.SourceMtimeTicks)
                {
                    if (!entry.Linked) return Incoming.Keep;
                    // The record may be out of date (the game folder was copied to another disk); look at the disk.
                    slot.ActuallyLinked = IsShared(slot, file.SourcePath);
                    return slot.ActuallyLinked == true ? Incoming.Convert : Incoming.Keep;
                }
            }
            if (!SameAsSource(slot, file)) return Incoming.Needed;
            // The right content, but perhaps still shared, also with the file of another mod that has the same.
            return entry.Linked && (IsShared(slot, file.SourcePath) || IsShared(slot, entry.SourcePath)) ? Incoming.Convert : Incoming.Adopt;
        }
        if (slot.Stat is null) return Incoming.Needed;
        var shared = IsShared(slot, file.SourcePath);
        // Our file was written to in place and is shared: the library copy got the same bytes. Installing "the mod" from there would
        // pass the damaged copy off as the mod.
        if (shared && slot.Status == Status.Changed && !_resized.Contains(file.SourcePath)) return Incoming.Damaged;
        // Something that is not ours is there. In the save folder that always wins, whatever it is.
        if (file.Target.Root == TargetRoot.LocalAppData) return Incoming.Skip;
        // Also without a record of it: nothing is lost, the library has the file.
        if (shared) return Incoming.Convert;
        return SameAsSource(slot, file) && !IsByHand(slot, file) ? Incoming.Adopt : Incoming.Needed;
    }

    // ---------- library files damaged through a file that 1.2.0 or earlier shared with the game ----------

    private readonly Dictionary<string, DamagedSource> _damaged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A shared file that was written to in place has changed the library file as well. Seen once, that is remembered
    /// with the size and time of the damaged library file: the file may leave the game (mod switched off, other load
    /// order), and after that nothing else could tell that the library file is not what was imported.
    /// </summary>
    private void FindDamagedSources(List<Slot> slots)
    {
        foreach (var known in _manifest.DamagedSources)
            if (!_resized.Contains(known.Path) && SourceStat(known.Path) is { IsDirectory: false } now && now.Size == known.Size && now.MtimeTicks == known.MtimeTicks) _damaged[known.Path] = known;
        foreach (var slot in slots)
            if (slot is { Status: Status.Changed, Entry: { } entry } && !_resized.Contains(entry.SourcePath) && IsShared(slot, entry.SourcePath))
                _damaged[entry.SourcePath] = new DamagedSource(entry.SourcePath, slot.Stat!.Size, SourceStat(entry.SourcePath)!.MtimeTicks);
        _plan.DamagedSources.AddRange(_damaged.Values.OrderBy(d => d.Path, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The file would be installed from a damaged library file: it is left out, the rest of the plan goes on.</summary>
    private void RefuseDamaged(Slot slot, DesiredFile file)
    {
        var why = Trf($"Mod 库里 {file.ModName} 的 {Path.GetFileName(file.SourcePath)} 被别的程序改写过（以前的版本装的，游戏里和库里可能是同一个文件），已经不是导入时的内容，所以没有安装。请重新导入 {file.ModName}。");
        _plan.Skipped.Add(new SkippedFile(slot.Target, file.ModId, why));
        _plan.Warnings.Add(why);
        // A separate copy that is still as we installed it stays; anything else is treated as not wanted.
        if (slot.Status == Status.Ours) slot.In = Incoming.Keep;
        else (slot.Desired, slot.In) = (null, Incoming.None);
    }

    /// <summary>
    /// The file in the game is the library file itself, under a second name (hard link). 1.2.0 and earlier could install paks like that;
    /// the next apply makes a copy of its own of each.
    /// </summary>
    private bool IsShared(Slot slot, string source) =>
        slot.Stat is { IsDirectory: false } && SourceStat(source) is { IsDirectory: false } stat && stat.Size == slot.Stat.Size
        // Taking "cannot be told now" for "no" would drop the note, and with it the copy that is still to be made.
        && (slot.Entry is { Linked: true } ? IsSameOrRefused(slot.Path, source) : _fs.SameFile(slot.Path, source));

    /// <summary>Where looking is refused, the copy is made all the same: what stays in the way of that is found out then.</summary>
    private bool IsSameOrRefused(string path, string source)
    {
        try { return _fs.IsSameFile(path, source); }
        catch (Exception e) when (UnreadableFileException.IsReason(e)) { return true; }
    }

    /// <summary>The file at the target already has the content we would install.</summary>
    private bool SameAsSource(Slot slot, DesiredFile file) => !slot.Unreadable && Identical(slot.Path, file.SourcePath);

    /// <summary>Is this file, by content, one of the files in the mod library? Then it is a mod file, not an original of the game.</summary>
    private bool IsLibraryFile(string path)
    {
        var stat = _fs.Stat(path);
        return stat is not null && LibraryBySize[stat.Size].Any(candidate => Hash(candidate) == Hash(path));
    }

    private ILookup<long, string> LibraryBySize => _libraryBySize ??= _fs.ListFiles(_libraryRoot)
            .Where(f => !f.StartsWith(Path.Combine(_libraryRoot, "originals") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                        !f.StartsWith(Path.Combine(_libraryRoot, "set-aside") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .Select(f => (Path: f, Stat: _fs.Stat(f))).Where(f => f.Stat is { IsDirectory: false })
            .ToLookup(f => f.Stat!.Size, f => f.Path);

    private ILookup<long, string>? _libraryBySize;

    /// <summary>
    /// A file we already installed from the same library file at another target is renamed instead of copied again;
    /// changing the load order renames the ordered folder of every later mod.
    /// </summary>
    private void ChooseSource(Slot slot, List<Slot> slots)
    {
        var file = slot.Desired!;
        var source = RequireSource(file);

        _moveSources ??= slots
            .Where(s => s.Status == Status.Ours && s.Entry is { HasBackup: false, Found: false } && s.In is not (Incoming.Keep or Incoming.Adopt or Incoming.Convert))
            .ToLookup(s => s.Entry!.SourcePath, StringComparer.OrdinalIgnoreCase);
        var from = _moveSources[file.SourcePath].FirstOrDefault(s =>
            !s.Claimed && s != slot && s.Target.Root == file.Target.Root &&
            s.Entry!.Size == source.Size && s.Entry.SourceMtimeTicks == source.MtimeTicks);
        if (from is null)
        {
            slot.In = Incoming.Place;
            return;
        }
        from.Claimed = true;
        slot.RelocateFrom = from;
        slot.In = Incoming.Relocate;
    }

    private FileStat RequireSource(DesiredFile file)
    {
        var source = SourceStat(file.SourcePath);
        if (source is null || source.IsDirectory)
            throw new DeploymentException(Trf($"Mod 库里找不到 {file.ModName} 的文件：{file.SourcePath}。没有做任何改动，可以重新导入这个 Mod。"));
        return source;
    }

    private ILookup<string, Slot>? _moveSources;

    private void Emit(Slot slot)
    {
        var entry = slot.Entry;
        var file = slot.Desired;
        var target = slot.Target;
        var backup = BackupPath(target);
        var backupStat = entry is { HasBackup: true } || (file is not null && slot.Status != Status.Ours) ? BackupStat(backup) : null;
        var hasBackup = backupStat is { IsDirectory: false };

        if (IsPlayerCase(slot, backup, hasBackup))
        {
            EmitPlayerFile(slot, backup, hasBackup);
            return;
        }

        switch (slot.Status)
        {
            case Status.Unsafe:
                _plan.Entries.Add(entry!);
                return;

            case Status.Ours:
                hasBackup &= entry!.HasBackup;
                if (slot.In == Incoming.Keep)
                {
                    _plan.Entries.Add(entry with { ModId = file!.ModId, ModName = file.ModName, Kind = file.Kind, Linked = slot.ActuallyLinked ?? entry.Linked });
                    return;
                }
                if (slot.In == Incoming.Adopt)
                {
                    _plan.Unrecorded++;
                    _plan.Entries.Add(AdoptedEntry(slot, file!, entry.Sha256, entry.HasBackup, entry.Found) with { FoundUnclear = entry.FoundUnclear });
                    return;
                }
                if (file is not null && !slot.Claimed && !entry.Found && slot.In is Incoming.Convert or Incoming.Place)
                {
                    // Our file gives way to another of ours (new version, other mod, or a copy instead of the shared file): replaced in one step.
                    var action = entry.ModId == file.ModId ? DeployAction.Update : DeployAction.Replace;
                    _plan.Steps.Add(new DeployStep(action, target, file.ModName, file.Size, false) { ModId = file.ModId });
                    EmitSwap(slot, file, entry.HasBackup);
                    return;
                }
                if (file is null && entry.HasBackup && !hasBackup)
                {
                    // The original this file replaced cannot be put back. A game with the mod's file still works; a
                    // game without the file may not start.
                    _plan.Warnings.Add(Trf($"{slot.Path} 原来的游戏文件的备份找不到了（Mod 库可能被移动或删除），所以 {entry.ModName} 的这个文件留在了原处，免得游戏缺文件。管理器不再管理它；在 Steam 里“验证游戏文件的完整性”可以把它换回原文件。"));
                    _plan.LeftInPlace.Add(new DirRef(target.Root, target.RelativePath));
                    return;
                }
                if (file is null && entry.Found && StaysWithoutUs(slot)) return;
                PruneModFolders(slot.Path);
                if (entry.Found)
                {
                    _foundLeaving.Add((slot, entry));
                }
                else if (slot.Claimed)
                {
                    _plan.Vacate.Add(OwnMoveOp(slot, StateFiles.Moving));
                }
                else
                {
                    _plan.Vacate.Add(OwnMoveOp(slot, StateFiles.Old));
                    _plan.Cleanup.Add(slot.Path + StateFiles.Old);
                }
                if (file is null)
                {
                    if (hasBackup) PutBack(slot, backup, entry.ModName, entry.ModId);
                    else _plan.Steps.Add(new DeployStep(DeployAction.Remove, target, entry.ModName, entry.Size, false) { ModId = entry.ModId });
                    return;
                }
                _plan.Steps.Add(new DeployStep(entry.ModId == file.ModId ? DeployAction.Update : DeployAction.Replace, target, file.ModName, file.Size, false) { ModId = file.ModId });
                // The flag stays even when the backup is lost, so that a later removal knows an original belongs here.
                Arrive(slot, entry.HasBackup);
                return;

            case Status.Missing:
                PruneModFolders(slot.Path);
                if (file is not null)
                {
                    _plan.Warnings.Add(Trf($"{slot.Path} 被别的程序删掉了，这次会重新装上。"));
                    _plan.Steps.Add(new DeployStep(DeployAction.Add, target, file.ModName, file.Size, false) { ModId = file.ModId });
                    Arrive(slot, hasBackup || entry!.HasBackup);
                }
                else if (hasBackup && entry!.HasBackup)
                {
                    _plan.Warnings.Add(Trf($"{slot.Path} 被别的程序删掉了，已把备份的原文件放回去。"));
                    PutBack(slot, backup, entry.ModName, entry.ModId);
                }
                else if (entry!.HasBackup)
                {
                    _plan.Warnings.Add(Trf($"{slot.Path} 已经不在了，它原来的游戏文件的备份也找不到了。在 Steam 里“验证游戏文件的完整性”可以把原文件补回来。"));
                }
                else
                {
                    _plan.Warnings.Add(Trf($"{slot.Path} 已经不在了，管理器不再记录它。"));
                }
                return;
        }

        if (slot.In == Incoming.Convert)
        {
            // Changed, or not in our records, but the library file itself.
            _plan.Steps.Add(new DeployStep(DeployAction.Update, target, file!.ModName, file.Size, false) { ModId = file.ModId });
            EmitSwap(slot, file, entry?.HasBackup ?? hasBackup);
            return;
        }

        // Status.Changed or no entry: whatever is at the target is not ours.
        if (slot.In == Incoming.Damaged)
        {
            _plan.Entries.Add(entry!);
            // Only importing the mod again helps, so applying is not offered for it.
            var drift = _plan.Drift.FindIndex(d => d.Kind == DriftKind.Changed && d.Target.Equals(target));
            if (drift >= 0) _plan.Drift[drift] = _plan.Drift[drift] with { FixedByApply = false };
            _plan.Warnings.Add(Trf($"{slot.Path} 被别的程序直接改写了。它是以前的版本装的，和 Mod 库里 {file!.ModName} 的是同一个文件，所以库里那一份也跟着变了，已经不是导入时的内容。管理器没有改动它，也不会把它当作 {file.ModName} 重新安装；请重新导入 {file.ModName}。"));
            return;
        }
        // Beside the game's exe the game has nothing of its own that a mod could replace: what was there before us stays the original.
        var keepsOriginal = slot.Status == Status.Changed && entry is { HasBackup: true, Kind: FileKind.GameDll } && !(hasBackup && Identical(slot.Path, backup));
        if (slot.Status == Status.Changed && (!entry!.HasBackup || keepsOriginal) && target.Root == TargetRoot.Game && slot.In != Incoming.Adopt)
        {
            // The player put a file over one of ours in a place where the game never had a file of its own (our
            // pak folder, a voice folder). It is not an original, so it must not come back on restore, and it is
            // not ours to delete: it is set aside, and our file is installed again if it is still wanted.
            var parked = SupersededPath(target);
            PruneModFolders(slot.Path);
            EnsureLibraryDirs(parked);
            AddSpace(slot.Path, parked, slot.Stat!.Size);
            _plan.Vacate.Add(MoveOp(slot.Path, parked, foreign: true));
            _plan.Warnings.Add(file is null && IsShared(slot, entry.SourcePath)
                ? Trf($"{slot.Path} 是 {entry.ModName} 的文件，但被别的程序直接改写过，Mod 库里那一份也跟着变了。它没有删除，从游戏里移到了 {parked}；要再用 {entry.ModName}，请重新导入。")
                : Trf($"{slot.Path} 是 {entry.ModName} 的文件，但被别的文件直接覆盖了。覆盖进来的文件没有删除，另存到了 {parked}") +
                  (file is null ? Tr("。") : Trf($"；{file.ModName} 的文件已从 Mod 库重新装上。")) + Tr("以后要更新 Mod，把新的压缩包拖进管理器就可以，不需要手动覆盖游戏里的文件。"));
            if (file is null)
            {
                if (keepsOriginal && hasBackup) PutBack(slot, backup, entry.ModName, entry.ModId);
                else _plan.Steps.Add(new DeployStep(DeployAction.Remove, target, entry.ModName, slot.Stat.Size, false) { ModId = entry.ModId });
                return;
            }
            _plan.Steps.Add(new DeployStep(DeployAction.Update, target, file.ModName, file.Size, false) { ModId = file.ModId });
            Arrive(slot, keepsOriginal);
            return;
        }
        var duplicateOfBackup = false;
        // A changed file that already equals what we are about to install (updated by hand) keeps its backup as it is.
        if (slot.Status == Status.Changed && slot.In != Incoming.Adopt)
        {
            if (hasBackup && entry!.HasBackup && Identical(slot.Path, backup))
            {
                duplicateOfBackup = true;
            }
            else if (hasBackup && entry!.HasBackup)
            {
                // The file on disk is newer than our backup (game update): putting the backup back would break the
                // game, and it is not ours to delete either.
                var parked = SupersededPath(target);
                EnsureLibraryDirs(parked);
                _plan.Vacate.Add(MoveOp(backup, parked, foreign: true));
                Prune(backup);
                hasBackup = false;
                _plan.Warnings.Add(Trf($"{slot.Path} 在装上 Mod 之后被换成了别的文件：可能是游戏更新或 Steam 验证了文件，也可能是手动复制进来的。管理器从现在起把现在这个文件当作原文件，原样保留；之前备份的旧原文件移到了 {parked}。如果现在这个其实不是游戏的原文件，用“还原成原版”可以换回真正的原文件。"));
            }
        }

        if (file is null || slot.In == Incoming.Skip)
        {
            var self = new DirRef(target.Root, target.RelativePath);
            if (slot.In == Incoming.Skip)
                _plan.Skipped.Add(new SkippedFile(target, file!.ModId, slot.Status == Status.Changed || _manifest.HandedOver.Contains(self)
                    ? Trf($"游戏已经更新了 {file.ModName} 的地图缓存 {Path.GetFileName(slot.Path)}，现在由游戏自己管理，管理器不再改动它。")
                    : Trf($"游戏已经有自己的地图缓存 {Path.GetFileName(slot.Path)}，管理器不会覆盖存档文件夹里的文件，所以 {file.ModName} 的这个文件没有安装。")));
            if (slot.In == Incoming.Skip && slot.Status == Status.Changed)
            {
                _plan.Warnings.Add(Trf($"游戏已经更新了 {file!.ModName} 的地图缓存（{slot.Path}），现在由游戏自己管理，管理器不再改动它。"));
                _plan.HandedOver.Add(self);
            }
            else if (slot.In == Incoming.Skip && _manifest.HandedOver.Contains(self))
            {
                _plan.HandedOver.Add(self); // said once already
            }
            else if (slot.In == Incoming.Skip)
            {
                _plan.Warnings.Add(Trf($"存档文件夹里已经有 {slot.Path}，管理器不会覆盖存档文件夹里的任何文件，所以 {file!.ModName} 的这个文件没有安装。"));
            }
            if (duplicateOfBackup)
            {
                Discard(backup);
                Prune(backup);
                _plan.Warnings.Add(Trf($"{slot.Path} 已经被换回原文件（多半是 Steam 验证了文件），管理器不再管理它。"));
            }
            else if (slot.Status == Status.Changed && slot.In != Incoming.Skip && !entry!.HasBackup)
            {
                // Only the save folder gets here; changed files elsewhere are set aside or count as the new original.
                _plan.Warnings.Add(Trf($"游戏已经更新了 {entry.ModName} 的地图缓存（{slot.Path}），现在由游戏自己管理，管理器不再改动它。"));
            }
            return;
        }

        if (slot.In == Incoming.Adopt && file.Kind == FileKind.GameConfig)
        {
            AdoptConfig(slot, file, backup, hasBackup);
            return;
        }

        if (slot.In == Incoming.Adopt)
        {
            // Already the right content (installed by hand, or by us before the manifest was lost). A bank or movie
            // usually took the place of a file of the game; without a backup we cannot know, so the entry says "an
            // original belongs here" and a later removal leaves the file instead of leaving a hole.
            _plan.Unrecorded++;
            _plan.Entries.Add(AdoptedEntry(slot, file, null, hasBackup || file.Kind.MayReplaceGameFile(), entry?.Found ?? !(RecordsLost || IsOurPlace(target))) with { FoundUnclear = entry?.FoundUnclear == true });
            return;
        }

        if (slot.Stat is null)
        {
            _plan.Steps.Add(new DeployStep(DeployAction.Add, target, file.ModName, file.Size, false) { ModId = file.ModId });
            Arrive(slot, hasBackup);
            return;
        }

        if (duplicateOfBackup)
        {
            Discard(slot.Path);
        }
        else if (hasBackup && (Identical(slot.Path, backup) || IsLibraryFile(slot.Path)))
        {
            // A backup no entry claims (lost manifest). The file at the target is a copy of that backup or, by
            // content, a mod file from the library: either way nothing is lost by removing it, and the backup stays.
            Discard(slot.Path);
        }
        else
        {
            if (hasBackup)
            {
                // A backup no entry claims, and a file we cannot identify: the file in the game is the current
                // original (the game may have been updated since), so the unclaimed backup must not win against it.
                var parked = SupersededPath(target);
                EnsureLibraryDirs(parked);
                _plan.Vacate.Add(MoveOp(backup, parked, foreign: true));
                _plan.Warnings.Add(Trf($"{backup} 是一份没有记录的旧备份，无法确认它还是不是 {slot.Path} 的原文件，所以没有采用它，把它另存到了 {parked}；这次备份的是游戏里现在的文件。"));
            }
            EnsureLibraryDirs(backup);
            AddSpace(slot.Path, backup, slot.Stat.Size);
            var move = MoveOp(slot.Path, backup, foreign: true);
            move.AsideTo = SupersededPath(target) + InterruptedSuffix;
            _plan.Vacate.Add(move);
        }
        _plan.Steps.Add(new DeployStep(DeployAction.Replace, target, file.ModName, file.Size, true) { ModId = file.ModId });
        Arrive(slot, true);
    }

    /// <summary>
    /// The game (or somebody by hand) has the very same file. It counts as the original, and unlike a bank it is small: a copy goes to
    /// the backups, so that there is something to put back whatever the player changes from now on.
    /// </summary>
    private void AdoptConfig(Slot slot, DesiredFile file, string backup, bool hasBackup)
    {
        // Most likely ours, only the records are gone or older. Had there been an original, its backup would still be there.
        var isOurs = slot.Entry is not null || RecordsLost;
        _plan.Unrecorded++;
        // With lost records it may also be the game's own, and the mod was never installed. Nobody can know, so it is set aside when the mod leaves.
        _plan.Entries.Add(AdoptedEntry(slot, file, null, slot.Entry?.HasBackup ?? (hasBackup || !isOurs), found: slot.Entry is null && RecordsLost && !hasBackup));
        if (isOurs || hasBackup) return;
        var source = SourceStat(file.SourcePath)!;
        EnsureLibraryDirs(backup);
        _plan.SpaceNeeded[_originals] = _plan.SpaceNeeded.GetValueOrDefault(_originals) + source.Size;
        _plan.Arrive.Add(new JournalOp { Kind = OpKind.Place, From = file.SourcePath, To = backup, Size = source.Size, MtimeTicks = source.MtimeTicks, Sha256 = Hash(file.SourcePath) });
    }

    private ManifestEntry AdoptedEntry(Slot slot, DesiredFile file, string? sha, bool hasBackup, bool found)
    {
        sha ??= _hashes.GetValueOrDefault(slot.Path);
        return new ManifestEntry(slot.Target.Root, slot.Target.RelativePath, file.ModId, file.ModName, file.SourcePath, file.Kind,
            false, slot.Stat!.Size, slot.Stat.MtimeTicks, SourceStat(file.SourcePath)!.MtimeTicks,
            // Of a file the player may change, the original content must be known whatever happens to the library.
            slot.Key is not null ? sha ?? Hash(slot.Path) : sha, hasBackup, found);
    }

    private static JournalOp MoveOp(string from, string to, bool foreign) => new() { Kind = OpKind.Move, From = from, To = to, Foreign = foreign };

    /// <summary>One of our unchanged files gets a temporary name.</summary>
    private JournalOp OwnMoveOp(Slot slot, string suffix)
    {
        FreeName(slot.Path, suffix);
        var op = Expecting(MoveOp(slot.Path, slot.Path + suffix, foreign: false), slot);
        op.AsideTo = AsidePath(slot.Path, KeptSuffix);
        return op;
    }

    private const string KeptSuffix = ".changed";

    private static JournalOp Expecting(JournalOp op, Slot slot)
    {
        // For a file the player may edit, the content we installed: see StatusOf.
        if (slot.Key is not null || slot.Entry?.Kind == FileKind.GameDll || slot.Unreadable) op.ExpectedSha256 = slot.Entry?.Sha256;
        return Expecting(op, slot.Stat!);
    }

    /// <summary>
    /// The step deletes the file in the end (or lets it be deleted), so it runs only while the file is still the one
    /// this plan looked at. Steam, the game or the player may replace it between planning and running.
    /// </summary>
    private static JournalOp Expecting(JournalOp op, FileStat seen)
    {
        (op.ExpectedMtimeTicks, op.ExpectedSize) = (seen.MtimeTicks, seen.Size);
        return op;
    }

    /// <summary>A file that is known to exist a second time (or to be a mod file of the library) is parked and deleted after the commit.</summary>
    private void Discard(string path)
    {
        FreeName(path, StateFiles.Old);
        var op = Expecting(MoveOp(path, path + StateFiles.Old, foreign: false), _fs.Stat(path)!);
        op.AsideTo = AsidePath(path, KeptSuffix);
        _plan.Vacate.Add(op);
        _plan.Cleanup.Add(path + StateFiles.Old);
    }

    private void PutBack(Slot slot, string backup, string? modName, Guid? modId)
    {
        _returned.Add(slot.Target);
        var size = _fs.Stat(backup)!.Size;
        EnsureTargetDirs(slot.Target.Root, slot.Path, track: false);
        AddSpace(backup, slot.Path, size);
        _plan.Arrive.Add(MoveOp(backup, slot.Path, foreign: true));
        Prune(backup);
        _plan.Steps.Add(new DeployStep(DeployAction.RestoreOriginal, slot.Target, modName, size, false) { ModId = modId });
    }

    private void Arrive(Slot slot, bool hasBackup)
    {
        var file = slot.Desired!;
        EnsureTargetDirs(slot.Target.Root, slot.Path, track: true);
        if (slot.In == Incoming.Carry)
        {
            Carry(slot, file, hasBackup);
            return;
        }
        if (slot.In == Incoming.Relocate)
        {
            var from = slot.RelocateFrom!;
            _plan.Arrive.Add(MoveOp(from.Path + StateFiles.Moving, slot.Path, foreign: false));
            var moved = from.Entry!;
            if (moved.Linked)
            {
                // It moves in the load order, and is still shared with the library.
                EmitSwap(slot, file, hasBackup);
                return;
            }
            _plan.Entries.Add(from.Entry! with
            {
                Root = slot.Target.Root, RelativePath = slot.Target.RelativePath, ModId = file.ModId, ModName = file.ModName,
                Kind = file.Kind, HasBackup = hasBackup,
            });
            return;
        }
        AddPlacement(OpKind.Place, slot, file, hasBackup);
    }

    private void EmitSwap(Slot slot, DesiredFile file, bool hasBackup)
    {
        FreeName(slot.Path, StateFiles.Old);
        AddPlacement(OpKind.Swap, slot, file, hasBackup);
        _plan.Cleanup.Add(slot.Path + StateFiles.Old);
    }

    private void AddPlacement(OpKind kind, Slot slot, DesiredFile file, bool hasBackup)
    {
        var source = SourceStat(file.SourcePath)!;
        var root = RootDir(slot.Target.Root);
        _plan.SpaceNeeded[root] = _plan.SpaceNeeded.GetValueOrDefault(root) + source.Size;
        var op = new JournalOp { Kind = kind, From = file.SourcePath, To = slot.Path, Size = source.Size, MtimeTicks = source.MtimeTicks };
        if (kind == OpKind.Swap && slot.In != Incoming.Relocate)
        {
            Expecting(op, slot);
            op.AsideTo = AsidePath(slot.Path, KeptSuffix);
        }
        _plan.Arrive.Add(op);
        _plan.Placed.Add((op, new ManifestEntry(slot.Target.Root, slot.Target.RelativePath, file.ModId, file.ModName, file.SourcePath, file.Kind,
            false, source.Size, 0, source.MtimeTicks, null, hasBackup)));
    }

    private void AddSpace(string from, string to, long size)
    {
        if (_fs.SameVolume(from, to)) return;
        var key = to.StartsWith(_originals, StringComparison.OrdinalIgnoreCase) ? _originals : to.StartsWith(_playerRoot, StringComparison.OrdinalIgnoreCase) ? _playerRoot
            : to.StartsWith(_libraryRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? _libraryRoot : Path.GetDirectoryName(to)!;
        _plan.SpaceNeeded[key] = _plan.SpaceNeeded.GetValueOrDefault(key) + size;
    }

    /// <summary>Folders are only ever planned together with a file that goes into them: an empty VO_MOD/&lt;character&gt; mutes that character.</summary>
    private void EnsureTargetDirs(TargetRoot root, string filePath, bool track)
    {
        var rootDir = RootDir(root);
        var missing = new List<string>();
        for (var dir = Path.GetDirectoryName(filePath)!; !_knownDirs.Contains(dir) && !_plannedDirs.Contains(dir); dir = Path.GetDirectoryName(dir)!)
        {
            if (_fs.Stat(dir) is { IsDirectory: true })
            {
                _knownDirs.Add(dir);
                break;
            }
            if (SamePath(dir, rootDir) && root == TargetRoot.Game)
                throw new DeploymentException(Trf($"找不到游戏文件夹：{rootDir}。没有做任何改动，请在设置里重新选择游戏位置。"));
            missing.Add(dir);
            if (SamePath(dir, rootDir)) break;
        }
        for (var i = missing.Count - 1; i >= 0; i--)
        {
            _plannedDirs.Add(missing[i]);
            _plan.MkDirs.Add(new JournalOp { Kind = OpKind.MkDir, To = missing[i] });
            if (!track) continue;
            var relative = SamePath(missing[i], rootDir) ? "" : Path.GetRelativePath(rootDir, missing[i]).Replace(Path.DirectorySeparatorChar, '/');
            _plan.CreatedDirs.Add(new DirRef(root, relative));
        }
    }

    private void EnsureLibraryDirs(string filePath)
    {
        if (LinkToBackup(filePath) is { } link)
            throw new DeploymentException(Trf($"备份原文件的文件夹里，{link} 是一个链接，指向别的地方，管理器不会把文件存到那里。没有做任何改动。请先移走这个链接再试。"));
        var missing = new List<string>();
        for (var dir = Path.GetDirectoryName(filePath); dir is not null && !_knownDirs.Contains(dir) && !_plannedDirs.Contains(dir); dir = Path.GetDirectoryName(dir))
        {
            if (_fs.Stat(dir) is { IsDirectory: true })
            {
                _knownDirs.Add(dir);
                break;
            }
            missing.Add(dir);
        }
        for (var i = missing.Count - 1; i >= 0; i--)
        {
            _plannedDirs.Add(missing[i]);
            _plan.Vacate.Add(new JournalOp { Kind = OpKind.MkDir, To = missing[i] });
        }
    }

    /// <summary>Backup folders that a moved-out backup may leave empty, up to and including "originals".</summary>
    private void Prune(string backupFile)
    {
        for (var dir = Path.GetDirectoryName(backupFile)!; dir.Length > _libraryRoot.Length; dir = Path.GetDirectoryName(dir)!)
            if (!_plan.PruneDirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) _plan.PruneDirs.Add(dir);
    }

    /// <summary>
    /// Backups below originals that no manifest entry claims. Put back only where the target is empty; anything
    /// else would overwrite a file we cannot identify.
    /// </summary>
    private void RestoreOrphans(Dictionary<string, Slot> byKey)
    {
        foreach (var root in new[] { TargetRoot.Game, TargetRoot.LocalAppData })
        {
            var folder = Path.Combine(_originals, root.ToString());
            foreach (var backup in Backups(root).Order(StringComparer.OrdinalIgnoreCase))
            {
                _ct.ThrowIfCancellationRequested();
                if (StateFiles.IsReserved(backup)) continue;
                if (!SafePath.TryNormalize(Path.GetRelativePath(folder, backup), out var relative, out _)) continue;
                var target = InstallTarget.Create(root, relative);
                byKey.TryGetValue(target.Key, out var known);
                if (known is { Entry.HasBackup: true } or { Status: Status.Unsafe }) continue;
                var path = Resolve(target);
                if (PathProblem(target, path) is { } problem)
                {
                    _plan.Warnings.Add(Trf($"原文件备份 {backup} 没有放回：{problem}。"));
                    continue;
                }
                var slot = known ?? new Slot(target, path) { Stat = _fs.Stat(path) };
                var emptyAfterwards = slot.Stat is null || slot.Status == Status.Ours;
                if (emptyAfterwards)
                {
                    PutBack(slot, backup, null, null);
                }
                else if (Identical(path, backup))
                {
                    Discard(backup);
                    Prune(backup);
                }
                // Settings without a record lie beside a dll that is not ours, which uses them.
                else if (!ProxyLoader.IsSettings(target) && IsLibraryFile(path))
                {
                    // Our backup for exactly this place, and by content a mod file: we installed it before the manifest was lost.
                    Discard(path);
                    PutBack(slot, backup, null, null);
                }
                else
                {
                    var parked = SupersededPath(target);
                    EnsureLibraryDirs(parked);
                    _plan.Vacate.Add(MoveOp(backup, parked, foreign: true));
                    Prune(backup);
                    _plan.Warnings.Add(Trf($"发现一份没有记录的旧备份 {backup}。游戏里现在的 {path} 不是 Mod 库里的文件，只能当作当前的原文件原样保留，所以没有把旧备份放回去，把它另存到了 {parked}。如果游戏里这个文件其实是 Mod，可以在 Steam 里“验证游戏文件的完整性”。"));
                }
            }
        }
    }

    /// <summary>
    /// Folders below ~mods, VO_MOD, LogicMods and UE4SS's Mods, and the two folders for ReShade, exist only for mods. When one of our files leaves, its folders are removed if
    /// that leaves them empty, also when the records no longer say we created them: an empty voice folder mutes its
    /// character, an empty numbered folder is clutter.
    /// </summary>
    private void PruneModFolders(string path)
    {
        _modFolders ??= [.. new[] { GameFolders.ManagedPaks, GameFolders.VoiceMod, GameFolders.LogicMods, Ue4ssPaths.ModsRoot(Ue4ssLayout.New), Ue4ssPaths.ModsRoot(Ue4ssLayout.Old) }.Select(f => (Resolve(InGame(f)), false)),
            .. ReShadeFolders.Select(f => (Resolve(InGame(f)), true))];
        var (top, itself) = _modFolders.FirstOrDefault(f => path.StartsWith(f.Path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        if (top is null) return;
        for (var dir = Path.GetDirectoryName(path)!; dir.Length > top.Length || (itself && dir.Length == top.Length); dir = Path.GetDirectoryName(dir)!)
            if (_pruned.Add(dir)) _plan.PruneDirs.Add(dir);
    }

    private static readonly string[] ReShadeFolders = [ReShadePaths.Presets, ReShadePaths.ShaderRoot];
    /// <summary>Itself: the folder goes too, not only those below it.</summary>
    private (string Path, bool Itself)[]? _modFolders;
    private readonly HashSet<string> _pruned = new(StringComparer.OrdinalIgnoreCase);

    // ---------- files that were there before us ----------

    private readonly List<(Slot Slot, ManifestEntry Entry)> _foundLeaving = [];

    /// <summary>Numbered folders below ~mods have names only we give. A file there was installed by us whatever the records say.</summary>
    private static bool IsOurPlace(InstallTarget target)
    {
        if (!target.RelativePath.StartsWith(GameFolders.ManagedPaks + "/", StringComparison.OrdinalIgnoreCase)) return false;
        var folder = target.RelativePath[(GameFolders.ManagedPaks.Length + 1)..].Split('/')[0];
        return folder.Length > 5 && folder[4] == '-' && folder[..4].All(char.IsAsciiDigit);
    }

    /// <summary>
    /// A file of the player that need not leave with our mod: a library in Mods/shared does nothing by itself, and
    /// script mods put in by hand may use it; the same goes for a shader and the player's own presets. Without the mod
    /// library there is no place to set anything aside.
    /// </summary>
    private bool StaysWithoutUs(Slot slot)
    {
        if (StaysInGame(slot.Entry!)) return true;
        if (_fs.Stat(_libraryRoot) is not null) return false;
        _plan.Warnings.Add(Trf($"{slot.Path} 在用管理器安装 {slot.Entry!.ModName} 之前就已经在游戏里，不是管理器放的。现在读不到 Mod 库，没有地方存放它，所以留在了原处。"));
        return true;
    }

    /// <summary>Of a file that was there before us.</summary>
    public static bool StaysInGame(ManifestEntry found) => found.Kind == FileKind.ReShadeShader || Ue4ssPaths.IsShared(InstallTarget.Create(found.Root, found.RelativePath));

    /// <summary>All of them in one entry, moved like what the player sets aside. Runs last, so that the list is complete.</summary>
    private void SetFoundAside()
    {
        if (_foundLeaving.Count == 0) return;
        AddSetAside(_txId, DateTimeOffset.Now, _foundLeaving.Select(f => (f.Slot.Path, f.Slot.Target.RelativePath, f.Slot.Stat!)).ToList(), []);
        var names = string.Join(Tr("、"), _foundLeaving.Take(3).Select(f => f.Slot.Target.RelativePath)) + (_foundLeaving.Count > 3 ? Trf($" 等 {_foundLeaving.Count} 个文件") : "");
        var mods = string.Join(Tr("、"), _foundLeaving.Select(f => f.Entry.ModName).Distinct());
        _plan.Warnings.Add(Trf($"{names} 在用管理器安装 {mods} 之前就已经在游戏里，不是管理器放的，所以没有删除，移到了 {Path.Combine(_libraryRoot, "set-aside", _txId)}。需要时可以在设置的“从游戏里移出来的文件”里放回游戏。"));
    }

    // ---------- set aside / put back ----------

    /// <summary>Moves files that are not ours out of the game folder into &lt;library&gt;/set-aside/&lt;id&gt;/files/, with a manifest next to them.</summary>
    public Plan BuildSetAside(IReadOnlyList<InstallTarget> targets, string id, DateTimeOffset now, IReadOnlyList<HandPlacedFile>? asSeen = null)
    {
        if (targets.Count == 0) throw new DeploymentException(Tr("没有选择要移走的文件。没有做任何改动。"));
        var root = RootDir(TargetRoot.Game);
        var managed = Owned.Select(e => InstallTarget.Create(e.Root, e.RelativePath).Key).ToHashSet();
        var files = new List<(string Path, string Relative, FileStat Seen)>();
        var dirs = new List<(string Path, string Relative)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var expected = asSeen?.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);

        void Collect(string path)
        {
            _ct.ThrowIfCancellationRequested();
            if (!seen.Add(path)) return;
            var stat = _fs.Stat(path)!;
            if (stat.IsLink) throw new DeploymentException(Trf($"不能移走 {path}：它是一个链接，指向别的地方。没有做任何改动。"));
            if (!SafePath.TryNormalize(Path.GetRelativePath(root, path), out var relative, out var reason))
                throw new DeploymentException(Trf($"不能移走 {path}：{reason}。没有做任何改动。"));
            if (stat.IsDirectory)
            {
                dirs.Add((path, relative));
                foreach (var child in _fs.ListChildren(path).Order(StringComparer.OrdinalIgnoreCase)) Collect(child);
                return;
            }
            if (WhyNotSetAside(relative, managed) is { } refusal) throw new DeploymentException(Trf($"不能移走 {path}：{refusal}。没有做任何改动。"));
            if (expected is not null)
            {
                if (!expected.Remove(relative, out var before) || before.Size != stat.Size || before.Written != stat.MtimeTicks)
                    throw new DeploymentException(Trf($"{path} 刚刚变过，或者是新放进去的，所以没有移走。没有做任何改动。"));
                // Nothing goes where it could not come back from.
                if (IsTooLong(path)) throw new DeploymentException(Trf($"{path} 的路径太长（{path.Length} 个字符），移走以后就放不回来了，所以没有移走。没有做任何改动。"));
            }
            files.Add((path, relative, stat));
        }

        foreach (var target in targets)
        {
            var path = Resolve(target);
            if (target.Root != TargetRoot.Game) throw new DeploymentException(Trf($"不能移走 {path}：只能移走游戏文件夹里的文件，存档文件夹不动。没有做任何改动。"));
            if (PathProblem(target, path, allowDirectory: true) is { } problem) throw new DeploymentException(Trf($"不能移走 {path}：{problem}。没有做任何改动。"));
            if (_fs.Stat(path) is null) throw new DeploymentException(Trf($"找不到要移走的文件：{path}。没有做任何改动。"));
            Collect(path);
        }
        if (expected is { Count: > 0 }) throw new DeploymentException(Trf($"找不到要移走的文件：{expected.Values.First().Path}。没有做任何改动。"));

        _plan.SetAside = AddSetAside(id, now, files, dirs.Select(d => d.Relative).ToList());
        foreach (var dir in dirs.OrderByDescending(d => d.Path.Length)) _plan.Arrive.Add(new JournalOp { Kind = OpKind.RmDir, To = dir.Path });

        // What is left empty in the folders that exist only for mods goes too, these folders themselves
        // included: an empty VO_MOD/<character> mutes that character. Removed after the commit, and only if empty then.
        string[] modOnly = [GameFolders.VoiceMod, RonbankPaths.ModBanks, GameFolders.ManagedPaks, GameFolders.LogicMods, .. ReShadeFolders];
        var tops = modOnly.Select(f => Resolve(InstallTarget.Create(TargetRoot.Game, f))).ToArray();
        var emptied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var moved in files.Select(f => f.Path).Concat(dirs.Select(d => d.Path)))
        {
            var top = tops.FirstOrDefault(t => moved.StartsWith(t + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            for (var dir = Path.GetDirectoryName(moved)!; top is not null && dir.Length >= top.Length; dir = Path.GetDirectoryName(dir)!) emptied.Add(dir);
        }
        _plan.PruneDirs.AddRange(emptied.OrderByDescending(d => d.Length));

        KeepRecords();
        return _plan;
    }

    private SetAsideManifest AddSetAside(string id, DateTimeOffset now, List<(string Path, string Relative, FileStat Seen)> files, List<string> dirs)
    {
        var folder = Path.Combine(_libraryRoot, "set-aside", id);
        // We make none: the files would be somewhere else on the disk, and gone from the list together with the link.
        if (_fs.Stat(Path.GetDirectoryName(folder)!) is { IsLink: true })
            throw new DeploymentException(Trf($"{Path.GetDirectoryName(folder)} 是一个链接，指向别的地方，管理器不会把文件存到那里。没有做任何改动。请先移开这个链接。"));
        var manifest = new SetAsideManifest
        {
            Id = id, GameId = _gameId, CreatedAt = now, TotalSize = files.Sum(f => f.Seen.Size), Files = files.Select(f => f.Relative).ToList(), Dirs = dirs,
        };
        var manifestPath = Path.Combine(folder, "manifest.json");
        EnsureLibraryDirs(manifestPath);
        _plan.Vacate.Add(new JournalOp { Kind = OpKind.Write, To = manifestPath, Text = StateFiles.Serialize(manifest) });
        string Destination(string relative) => Path.Combine(folder, "files", relative.Replace('/', Path.DirectorySeparatorChar));
        foreach (var dir in dirs) EnsureLibraryDirs(Path.Combine(Destination(dir), "x"));
        foreach (var file in files)
        {
            var to = Destination(file.Relative);
            EnsureLibraryDirs(to);
            AddSpace(file.Path, to, file.Seen.Size);
            // Moving to another drive takes a while, and somebody may save a file further down the list meanwhile.
            _plan.Vacate.Add(Expecting(MoveOp(file.Path, to, foreign: true), file.Seen));
        }
        return manifest;
    }

    private static string? WhyNotSetAside(string relative, HashSet<string> managed)
    {
        var name = relative[(relative.LastIndexOf('/') + 1)..];
        if (StateFiles.IsReserved(name)) return Tr("它是管理器正在使用的临时文件");
        if (managed.Contains(InstallTarget.Create(TargetRoot.Game, relative).Key)) return Tr("它是管理器装的 Mod 文件，请在管理器里停用对应的 Mod");
        // The same rule that decides what is listed as foreign; a name like the game's in a sub folder is somebody's mod.
        var directlyInPaks = string.Equals(relative, $"{GameFolders.Paks}/{name}", StringComparison.OrdinalIgnoreCase);
        if (directlyInPaks && StockNames.IsStockPak(name)) return Tr("它是游戏自带的文件");
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            (!relative.Contains('/') || name.StartsWith("ReadyOrNot", StringComparison.OrdinalIgnoreCase))) return Tr("它是游戏的程序文件");
        return null;
    }

    /// <summary>Moves set-aside files back. A place that is taken is skipped; then the set-aside folder stays, with what is left.</summary>
    public Plan BuildPutBack(SetAsideManifest manifest, string folder)
    {
        var filesRoot = Path.Combine(folder, "files");
        var prune = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { folder, Path.Combine(_libraryRoot, "set-aside"), filesRoot };
        void PruneUpFrom(string dir)
        {
            for (; dir.Length > filesRoot.Length; dir = Path.GetDirectoryName(dir)!) prune.Add(dir);
        }

        var held = new HeldFolders(Owned);
        foreach (var relative in manifest.Dirs)
        {
            var target = InstallTarget.Create(TargetRoot.Game, relative);
            if (held.Find(InstallTarget.Create(TargetRoot.Game, relative + "/x")) is not null) continue;
            var path = Resolve(target);
            PruneUpFrom(Path.Combine(filesRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (PathProblem(target, path, allowDirectory: true) is null && _fs.Stat(path) is null) EnsureTargetDirs(TargetRoot.Game, Path.Combine(path, "x"), track: false);
        }
        var files = manifest.Files.Select(f => (From: Path.Combine(filesRoot, f.Replace('/', Path.DirectorySeparatorChar)), Target: InstallTarget.Create(TargetRoot.Game, f))).ToList();
        foreach (var file in files) PruneUpFrom(Path.GetDirectoryName(file.From)!);
        if (PutBackFiles(files, filesRoot, held) == 0)
        {
            var manifestPath = Path.Combine(folder, "manifest.json");
            _plan.Vacate.Add(MoveOp(manifestPath, manifestPath + StateFiles.Old, foreign: false));
            _plan.Cleanup.Add(manifestPath + StateFiles.Old);
            _plan.PruneDirs.AddRange(prune.OrderByDescending(d => d.Length));
        }
        KeepRecords();
        return _plan;
    }

    /// <returns>How many stay where they are, because their place is taken or cannot be used. Each has its warning.</returns>
    private int PutBackFiles(IEnumerable<(string From, InstallTarget Target)> files, string filesRoot, HeldFolders held)
    {
        var skipped = 0;
        var heldBack = new HashSet<(string Place, string Mod, string SwitchOff)>();
        var filled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, target) in files)
        {
            _ct.ThrowIfCancellationRequested();
            if (_fs.Stat(from) is not { IsDirectory: false } stat) continue;
            var path = Resolve(target);
            if (held.Find(target) is { } holder)
            {
                skipped++;
                heldBack.Add(holder);
            }
            else if (PathProblem(target, path) is { } problem)
            {
                skipped++;
                _plan.Warnings.Add(Trf($"{path} 没有放回：{problem}。它仍保存在 {from}。"));
            }
            else if (_fs.Stat(path) is not null || !filled.Add(path))
            {
                skipped++;
                _plan.Warnings.Add(Trf($"{path} 这个位置现在已经有别的文件，所以没有放回，免得覆盖它。原来移走的那一份仍保存在 {from}。"));
            }
            else
            {
                EnsureTargetDirs(target.Root, path, track: false);
                AddSpace(from, path, stat.Size);
                _plan.Arrive.Add(MoveOp(from, path, foreign: true));
                _plan.Steps.Add(new DeployStep(DeployAction.RestoreOriginal, target, null, stat.Size, false));
            }
        }
        foreach (var group in heldBack.GroupBy(h => (h.Mod, h.SwitchOff)))
            _plan.Warnings.Add(Trf($"{string.Join(Tr("、"), group.Select(h => h.Place))} 没有放回：管理器现在装着 {group.Key.Mod}，用的是同一个位置，两份混在一起就分不开了。你的那份保留在 {filesRoot}，没有动；先停用 {group.Key.SwitchOff} 并点“应用”，再来放回。"));
        return skipped;
    }

    /// <summary>
    /// Places where files put back would mix with a mod that is installed: whole script folders, what a UE4SS of ours
    /// writes itself, and everything of ronbank and ReShade themselves. From then on they would count as made by that mod, and leave the game with it.
    /// </summary>
    private sealed class HeldFolders
    {
        private readonly Dictionary<string, (string Place, string Mod, string SwitchOff)> _folders = [];
        private readonly List<(string Path, string Mod, string SwitchOff)> _runtime = [];

        public HeldFolders(IEnumerable<ManifestEntry> entries)
        {
            foreach (var entry in entries)
            {
                var target = InstallTarget.Create(entry.Root, entry.RelativePath);
                if (FolderOf(entry.Kind, target, null) is { } folder) _folders.TryAdd(folder.Place, ($"{Ue4ssPaths.ModsRoot(folder.Layout)}/{folder.Name}", entry.ModName, folder.OfLoader ? Tr("需要 UE4SS 的 Mod") : entry.ModName));
                if (PlayerStore.IsLoaderDll(entry.Kind, target)) _runtime.AddRange(Ue4ssPaths.RuntimeFiles(PlayerStore.LayoutOf(target)).Select(p => (p, entry.ModName, Tr("需要 UE4SS 的 Mod"))));
                if (ProxyLoader.IsDll(entry.Kind, target) && ProxyLoader.Of(entry.Kind) is { } loader)
                    foreach (var path in new[] { loader.Dll, loader.Settings, loader.Log }) _runtime.Add((path, entry.ModName, loader.ModsThatNeedIt));
            }
        }

        public (string Place, string Mod, string SwitchOff)? Find(InstallTarget target)
        {
            if (Ue4ssPaths.ModFolder(target) is { } name && _folders.TryGetValue(new ModsFolder(name, PlayerStore.LayoutOf(target), false).Place, out var found)) return found;
            foreach (var (path, mod, switchOff) in _runtime)
                if (path.EndsWith('/') ? target.RelativePath.StartsWith(path, StringComparison.OrdinalIgnoreCase) : PlayerStore.Same(target.RelativePath, path)) return (path.TrimEnd('/'), mod, switchOff);
            return null;
        }
    }

    /// <summary>For runs that move files that are not ours: the manifest stays as it is.</summary>
    private void KeepRecords()
    {
        _plan.Entries.AddRange(Owned.Select(e => InstallTarget.Create(e.Root, e.RelativePath) is var target && MayBeOfUpdate(e, target) && PathProblem(target, Resolve(target)) is null
            && StatusOf(e, Resolve(target), _fs.Stat(Resolve(target))) == Status.Changed ? e with { Found = true } : e));
        _plan.CreatedDirs.AddRange(_manifest.CreatedDirs);
        _plan.HandedOver.AddRange(_manifest.HandedOver);
        _plan.LeftInPlace.AddRange(_manifest.LeftInPlace);
        _plan.FoundFiles.AddRange(_manifest.FoundFiles);
        _plan.DamagedSources.AddRange(_manifest.DamagedSources);
    }

    /// <summary>
    /// Files we installed that the records no longer list. Looked for only when the records are really lost, and only
    /// where the place itself says "ours": a numbered folder below ~mods, named after a mod folder of the library that
    /// holds a file of the same name and content. Content alone proves nothing (the player may have installed the same
    /// mod by hand), so files directly in Paks or ~mods, in LogicMods, VO_MOD, the script folders and those of ReShade always stay.
    /// </summary>
    private void RemoveUnrecorded(Dictionary<string, Slot> byKey, bool restoring)
    {
        if (!restoring && !RecordsLost) return;
        var root = RootDir(TargetRoot.Game);
        var found = new List<(string Path, InstallTarget Target, string Mod, long Size)>();
        var paks = Resolve(InGame(GameFolders.ManagedPaks));
        foreach (var child in _fs.ListChildren(paks).Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(child);
            if (name.Length <= 5 || name[4] != '-' || !name[..4].All(char.IsAsciiDigit) || _fs.Stat(child) is not { IsDirectory: true, IsLink: false }) continue;
            foreach (var (path, stat) in PlayerStore.Walk(_fs, child))
            {
                _ct.ThrowIfCancellationRequested();
                if (StateFiles.IsReserved(path) || !SafePath.TryNormalize(Path.GetRelativePath(root, path), out var relative, out _)) continue;
                var target = InGame(relative);
                if (byKey.ContainsKey(target.Key) || PathProblem(target, path) is not null || !IsLibraryFileOf(name[5..], path, stat.Size)) continue;
                found.Add((path, target, name[5..], stat.Size));
            }
        }

        if (!RecordsLost)
        {
            if (found.Count > 0)
                _plan.Warnings.Add(Trf($"游戏里有 {found.Count} 个文件和 Mod 库里的内容相同（例如 {found[0].Path}），但管理器的记录里没有它们，所以当作是你自己放进去的，没有移除。想交给管理器管理，可以启用对应的 Mod 并应用一次。"));
            return;
        }
        foreach (var (path, target, mod, size) in found)
        {
            Discard(path);
            _plan.Steps.Add(new DeployStep(DeployAction.Remove, target, mod, size, false));
            PruneModFolders(path);
        }
        if (!restoring) return;

        string[] shared = [Resolve(InGame(GameFolders.VoiceMod)), Resolve(InGame(GameFolders.LogicMods)), ModsRoot(Ue4ssLayout.New), ModsRoot(Ue4ssLayout.Old), .. ReShadeFolders.Select(f => Resolve(InGame(f)))];
        var unsure = 0;
        foreach (var place in shared)
        {
            if (!SafePath.TryNormalize(Path.GetRelativePath(root, place), out var inGame, out _) || PathProblem(InGame(inGame), place, allowDirectory: true) is not null) continue;
            foreach (var (path, _) in PlayerStore.Walk(_fs, place))
            {
                _ct.ThrowIfCancellationRequested();
                if (StateFiles.IsReserved(path) || !SafePath.TryNormalize(Path.GetRelativePath(root, path), out var relative, out _)) continue;
                if (!byKey.ContainsKey(InGame(relative).Key) && IsLibraryFile(path)) unsure++;
            }
        }
        if (unsure > 0)
            _plan.Warnings.Add(Trf($"管理器的部署记录丢失了。语音、LogicMods、脚本和 ReShade 的文件夹里有 {unsure} 个文件和 Mod 库里的内容相同，但无法确认它们是管理器装的还是你自己放的，所以都保留了。想移除它们，可以先启用对应的 Mod 并应用一次（管理器会重新认领这些文件），再停用。"));
    }

    /// <summary>The library has a file of this name and content inside a folder called <paramref name="modFolder"/>.</summary>
    private bool IsLibraryFileOf(string modFolder, string path, long size) =>
        LibraryBySize[size].Any(candidate =>
            string.Equals(Path.GetFileName(candidate), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) &&
            Path.GetRelativePath(_libraryRoot, Path.GetDirectoryName(candidate)!).Split(Path.DirectorySeparatorChar).Contains(modFolder, StringComparer.OrdinalIgnoreCase) &&
            Hash(candidate) == Hash(path));

    private void PlanDirectoryRemoval()
    {
        // Every folder that still has one of our files somewhere below it.
        var inUse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _plan.Entries.Concat(_plan.Placed.Select(p => p.Entry)))
        {
            inUse.Add($"{entry.Root}:");
            for (var cut = entry.RelativePath.LastIndexOf('/'); cut > 0; cut = entry.RelativePath.LastIndexOf('/', cut - 1))
                if (!inUse.Add($"{entry.Root}:{entry.RelativePath[..cut]}")) break;
        }
        var kept = new List<DirRef>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in _manifest.CreatedDirs.Concat(_plan.CreatedDirs))
        {
            if (!seen.Add($"{dir.Root}:{dir.RelativePath}")) continue;
            if (inUse.Contains($"{dir.Root}:{dir.RelativePath}")) kept.Add(dir);
            else
            {
                var path = dir.RelativePath.Length == 0 ? RootDir(dir.Root) : Resolve(InstallTarget.Create(dir.Root, dir.RelativePath));
                // In the save path a folder that stays (the game's own saves are in it) is nothing to report.
                // In a script folder the files a mod made itself are expected, and so are other script folders that were reported.
                var list = dir.Root == TargetRoot.LocalAppData || IsQuietFolder(path) ? _plan.PruneDirs : _plan.RemoveDirs;
                if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
            }
        }
        _plan.RemoveDirs.Sort((a, b) => b.Length.CompareTo(a.Length));
        _plan.PruneDirs.Sort((a, b) => b.Length.CompareTo(a.Length));
        _plan.CreatedDirs.Clear();
        _plan.CreatedDirs.AddRange(kept);
    }
}
