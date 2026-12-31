using System.Security.Cryptography;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Deployment;

public sealed class DeploymentEngineFactory : IDeploymentEngineFactory
{
    private readonly string _stateFolder;
    private readonly IFileSystem _fs;

    public DeploymentEngineFactory(string stateFolder) : this(stateFolder, new RealFileSystem())
    {
    }

    internal DeploymentEngineFactory(string stateFolder, IFileSystem fs) => (_stateFolder, _fs) = (stateFolder, fs);

    /// <summary>Windows MAX_PATH; the game itself does not open longer paths.</summary>
    internal int MaxPathLength { get; init; } = OperatingSystem.IsWindows() ? 260 : 1024;

    /// <summary>
    /// How long to wait for the deployment lock. Windows frees the handle of a killed process a moment late; without
    /// the wait the start right after a crash would report another window instead of recovering.
    /// </summary>
    internal int LockWaitMs { get; init; } = 2500;

    /// <summary>Stable name for a game folder: state and originals of two installations never mix.</summary>
    internal static string GameId(string gameRoot)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot)).ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
    }

    public IDeploymentEngine Create(GameInstall game, string libraryRoot)
    {
        var id = GameId(game.RootPath);
        return new DeploymentEngine(_fs, Path.Combine(_stateFolder, id), game, id, libraryRoot, MaxPathLength, PlayerRoot) { LockWaitMs = LockWaitMs, LibraryMove = LastLibraryMove() };
    }

    private string PlayerRoot => Path.Combine(_stateFolder, Path.GetFileName(Ue4ssPaths.PlayerFilesFolder));

    /// <summary>Every run in every game folder takes this lock too, for the player files they share.</summary>
    public IDisposable? HoldGameFolders(CancellationToken ct) => RunLock.Take(_stateFolder, LockWaitMs, ct, PlayerRoot + ".lock");

    public bool LibraryLeft(string libraryRoot) => LibraryMoves.Left(LastLibraryMove(), libraryRoot);

    private string? LastLibraryMove()
    {
        try { return LibraryMoves.Last(_fs, _stateFolder); }
        // Making an engine never fails because of a file; its runs read this one again.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public bool HasInstalledFiles(string gameRoot)
    {
        var folder = Path.Combine(_stateFolder, GameId(gameRoot));
        try
        {
            if (_fs.Stat(Path.Combine(folder, "journal.json")) is not null) return true;
            var (manifest, status) = StateFiles.LoadManifest(_fs, Path.Combine(folder, "manifest.json"));
            // Records that cannot be read right now may well list files.
            return status == LoadStatus.Unreadable || (status == LoadStatus.Ok && manifest.Entries.Count > 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private IEnumerable<string> StateFolders => _fs.Stat(_stateFolder) is null ? [] : _fs.ListChildren(_stateFolder).Where(f => _fs.Stat(f) is { IsDirectory: true });

    public bool HasInterruptedRuns => StateFolders.Any(f => _fs.Stat(Path.Combine(f, "journal.json")) is not null);

    public void FollowMovedLibrary(string oldRoot, string newRoot, bool copied)
    {
        var from = Path.TrimEndingDirectorySeparator(Path.GetFullPath(oldRoot)) + Path.DirectorySeparatorChar;
        var to = Path.TrimEndingDirectorySeparator(Path.GetFullPath(newRoot)) + Path.DirectorySeparatorChar;
        string Follow(string path) => path.StartsWith(from, StringComparison.OrdinalIgnoreCase) ? to + path[from.Length..] : path;
        if (_fs.Stat(_stateFolder) is null) return;
        // First: from here on no other window may work with the old folder any more.
        LibraryMoves.Note(_fs, _stateFolder, oldRoot, newRoot);
        foreach (var folder in StateFolders)
        {
            var path = Path.Combine(folder, "manifest.json");
            var (manifest, status) = StateFiles.LoadManifest(_fs, path);
            if (status != LoadStatus.Ok || !manifest.Entries.Any(e => Follow(e.SourcePath) != e.SourcePath) && !manifest.DamagedSources.Any(d => Follow(d.Path) != d.Path)) continue;
            manifest.Entries = [.. manifest.Entries.Select(e => Follow(e.SourcePath) is var source && source == e.SourcePath ? e : e with { SourcePath = source, Linked = e.Linked && !copied })];
            manifest.DamagedSources = [.. manifest.DamagedSources.Select(d => d with { Path = Follow(d.Path) })];
            _fs.WriteAtomic(path, StateFiles.Serialize(manifest));
        }
    }

    /// <summary>
    /// Strict on purpose: every recorded file must be in the new folder with its size and time (or content). If one is
    /// not, this may be another installation (script files may have been changed, but not all of them); then nothing is taken over, and the next apply still recognises
    /// installed files by content.
    /// </summary>
    public bool TryFollowMovedGame(string oldGameRoot, GameInstall newGame, string libraryRoot)
    {
        var (oldId, newId) = (GameId(oldGameRoot), GameId(newGame.RootPath));
        var (oldFolder, newFolder) = (Path.Combine(_stateFolder, oldId), Path.Combine(_stateFolder, newId));
        if (oldId == newId) return false;
        // Another window may be moving the library, with the originals that get a new name here.
        var seen = LastLibraryMove();
        using var held = HoldGameFolders(CancellationToken.None);
        Manifest manifest;
        try
        {
            LibraryMoves.RequireStillAt(_fs, _stateFolder, libraryRoot, seen);
            if (_fs.Stat(oldGameRoot) is not null || _fs.Stat(newGame.RootPath) is not { IsDirectory: true }) return false;
            if (_fs.Stat(Path.Combine(oldFolder, "journal.json")) is not null || _fs.Stat(Path.Combine(newFolder, "journal.json")) is not null) return false;
            (manifest, var status) = StateFiles.LoadManifest(_fs, Path.Combine(oldFolder, "manifest.json"));
            if (status != LoadStatus.Ok || manifest.Entries.Count == 0) return false;
            var (existing, existingStatus) = StateFiles.LoadManifest(_fs, Path.Combine(newFolder, "manifest.json"));
            // The same records in the new place: an earlier take-over was interrupted just before its last step.
            var takenOver = existingStatus == LoadStatus.Ok && existing.Entries.SequenceEqual(manifest.Entries);
            if (!takenOver && (existingStatus is not (LoadStatus.Missing or LoadStatus.Ok) || existing.Entries.Count > 0)) return false;
            if (_fs.Stat(Path.Combine(libraryRoot, "originals", newId)) is not null && _fs.Stat(Path.Combine(libraryRoot, "originals", oldId)) is not null) return false;
            var unchanged = 0;
            foreach (var entry in manifest.Entries)
            {
                var path = newGame.Resolve(InstallTarget.Create(entry.Root, entry.RelativePath));
                var stat = _fs.Stat(path);
                if (stat is null || stat.IsDirectory || stat.IsLink) return false;
                var same = stat.Size == entry.Size && (stat.MtimeTicks == entry.MtimeTicks || (entry.Sha256 is not null && _fs.Hash(path, CancellationToken.None) == entry.Sha256));
                if (same) unchanged++;
                // Players change script files; that they are there is all that can be asked of them.
                else if (!PlayerStore.Keeps(entry)) return false;
            }
            if (unchanged == 0) return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        try
        {
            // Each step can be repeated: after an interruption the next start finds the old records and does the rest.
            var oldOriginals = Path.Combine(libraryRoot, "originals", oldId);
            if (_fs.Stat(oldOriginals) is not null) _fs.Rename(oldOriginals, Path.Combine(libraryRoot, "originals", newId));
            foreach (var folder in _fs.ListChildren(Path.Combine(libraryRoot, "set-aside")))
            {
                var path = Path.Combine(folder, "manifest.json");
                if (StateFiles.LoadSetAside(_fs, path) is not { } aside || aside.GameId != oldId) continue;
                aside.GameId = newId;
                _fs.WriteAtomic(path, Encoding.UTF8.GetBytes(StateFiles.Serialize(aside)));
            }
            manifest.LastTxId = null;
            if (_fs.Stat(newFolder) is null) _fs.CreateDirectory(newFolder);
            _fs.WriteAtomic(Path.Combine(newFolder, "manifest.json"), StateFiles.Serialize(manifest));
            _fs.Delete(Path.Combine(oldFolder, "manifest.json"));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DeploymentException(Trf($"游戏文件夹换了位置，但接管原来的部署记录时出错：{Messages.Describe(e, null)}。游戏文件没有改动，可以重新打开管理器再试。"), e);
        }
    }
}

/// <summary>
/// One run is: write the journal (every step, up front), run the steps while noting each start in a progress file,
/// write the new manifest carrying the run's id (this rename is the commit), then delete parked files and the journal.
/// Before the commit everything can be undone from journal + progress; after it only cleanup is left.
///
/// On disk, per game folder (id = hash of its path):
///   &lt;state&gt;/&lt;id&gt;/manifest.json, journal.json, journal.progress, lock
///   &lt;state root&gt;/player-files.lock, library-moved.&lt;n&gt;   for all game folders together, see RunLock.cs
///   &lt;library&gt;/originals/&lt;id&gt;/Game|LocalAppData/...   files of the game that one of ours replaced; put back on removal
///   &lt;library&gt;/originals/&lt;id&gt;/_superseded/&lt;run&gt;/... files that are neither ours to delete nor right to put back:
///                                                 a backup older than the game's current file, a file the player
///                                                 copied over one of ours
///   &lt;library&gt;/set-aside/&lt;set id&gt;/manifest.json, files/... what the player asked to move out of the game folder, and
///                                                 files that were there before us and had to leave (id = the run)
///   &lt;state root&gt;/player-files/&lt;script folder&gt;/...  what the player changed or a mod wrote, while it is not in the game;
///                                                 shared by all game folders. index.json, _旧版/&lt;date&gt;/, _日志/;
///                                                 UE4SS, ronbank-loader and reshade-loader hold the files of the loaders
///                                                 themselves, the last one also changed presets
/// A file counts as ours only by size + time, or size + recorded hash. A file that is not ours is never deleted.
/// </summary>
internal sealed partial class DeploymentEngine : IDeploymentEngine
{
    private readonly IFileSystem _fs;
    private readonly string _stateDir;
    private readonly GameInstall _game;
    private readonly string _libraryRoot;
    private readonly int _maxPath;
    private readonly string _gameId;
    private readonly string _playerRoot;
    private Records? _records;

    public int LockWaitMs { get; init; }

    public ModSettings Settings { get; set; } = ModSettings.None;
    public LeaveAlone LeaveAlone { get; set; } = LeaveAlone.Nothing;
    public KeptIn? KeptIn => ReadRecords(fresh: false).Manifest.KeptIn;

    public IReadOnlyList<ChangedFile> ChangedFiles(Guid modId, Func<string, bool> owns)
    {
        var records = ReadRecords(fresh: true);
        return Guarded(() => NewPlanner(records.Manifest, records.Status, "preview", CancellationToken.None).ChangedFiles(modId, owns));
    }

    /// <summary>The last move of the library when this engine was made, see <see cref="LibraryMoves"/>.</summary>
    public string? LibraryMove { get; init; }

    /// <summary>The manifest as last read, with the state of its file then; another window may write a new one at any time.</summary>
    private sealed record Records(FileStat? File, string Version, Manifest Manifest, LoadStatus Status, IReadOnlySet<InstallTarget> Targets, IReadOnlyDictionary<InstallTarget, Guid> Owners);

    public DeploymentEngine(IFileSystem fs, string stateDir, GameInstall game, string gameId, string libraryRoot, int maxPath, string playerRoot) =>
        (_fs, _stateDir, _game, _gameId, _libraryRoot, _maxPath, _playerRoot) = (fs, stateDir, game, gameId, libraryRoot, maxPath, Path.GetFullPath(playerRoot));

    private string ManifestPath => Path.Combine(_stateDir, "manifest.json");
    private string JournalPath => Path.Combine(_stateDir, "journal.json");
    private string ProgressPath => Path.Combine(_stateDir, "journal.progress");
    private string LockPath => Path.Combine(_stateDir, "lock");

    public IReadOnlySet<InstallTarget> ManagedTargets => ReplacedDlls() is { Count: > 0 } lost
        ? ReadRecords(fresh: false).Targets.Where(t => !lost.Contains(t)).ToHashSet() : ReadRecords(fresh: false).Targets;

    public IReadOnlyDictionary<InstallTarget, Guid> ManagedOwners => ReplacedDlls() is { Count: > 0 } lost
        ? ReadRecords(fresh: false).Owners.Where(o => !lost.Contains(o.Key)).ToDictionary() : ReadRecords(fresh: false).Owners;

    /// <summary>
    /// Where another program put its dll in the place of ronbank's or ReShade's, and the settings beside it. The next run drops
    /// the records; until then they must not make the files of the other one look like ours.
    /// </summary>
    private HashSet<InstallTarget> ReplacedDlls()
    {
        var records = ReadRecords(fresh: false);
        var replaced = new HashSet<InstallTarget>();
        foreach (var entry in records.Manifest.Entries.Where(e => ProxyLoader.Of(e.Kind) is not null))
        {
            var target = InstallTarget.Create(entry.Root, entry.RelativePath);
            if (!ProxyLoader.IsDll(entry.Kind, target)) continue;
            try
            {
                if (!IsReplaced(records, entry, target)) continue;
                var withShaders = entry.Kind == FileKind.ReShadeCore && records.Manifest.Entries.Exists(ProxyLoader.IsStandardShader)
                    && NewPlanner(records.Manifest, records.Status, "preview", CancellationToken.None).IsOtherReShade();
                replaced.UnionWith(records.Manifest.Entries.Where(e => e.Kind == entry.Kind || (withShaders && ProxyLoader.IsStandardShader(e))).Select(e => InstallTarget.Create(e.Root, e.RelativePath)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // cannot be read now, so nothing says that it is another file
            }
        }
        return replaced;
    }

    /// <summary>The answer needs the content of the dll, 5 MB for ReShade, and is asked for several times whenever the window is refreshed.</summary>
    private readonly Dictionary<InstallTarget, (Records Records, FileStat? File, bool Replaced)> _knownDlls = [];

    private bool IsReplaced(Records records, ManifestEntry entry, InstallTarget target)
    {
        var file = _fs.Stat(_game.Resolve(target));
        if (_knownDlls.TryGetValue(target, out var known) && ReferenceEquals(known.Records, records) && Equals(known.File, file)) return known.Replaced;
        var replaced = NewPlanner(records.Manifest, records.Status, "preview", CancellationToken.None).IsReplacedDll(entry);
        _knownDlls[target] = (records, file, replaced);
        return replaced;
    }

    public IReadOnlySet<InstallTarget> StayingFiles
    {
        get
        {
            var manifest = ReadRecords(fresh: false).Manifest;
            return manifest.FoundFiles.Select(f => InstallTarget.Create(f.Root, f.RelativePath))
                .Concat(manifest.Entries.Where(e => e.Found && Planner.StaysInGame(e)).Select(e => InstallTarget.Create(e.Root, e.RelativePath))).ToHashSet();
        }
    }

    public string RecordsVersion => ReadRecords(fresh: false).Version;

    public bool HasInterruptedRun => Guarded(() => _fs.Stat(JournalPath) is not null);

    // With nothing wanted, a preview is the preview of "remove all mods", and applying nothing does the same as that.
    public DeploymentPreview Preview(IReadOnlyList<DesiredFile> desired)
    {
        var records = ReadRecords(fresh: true);
        var plan = Guarded(() => NewPlanner(records.Manifest, records.Status, "preview", CancellationToken.None).Build(desired, restoreOrphans: desired.Count == 0, settle: true));
        return new DeploymentPreview(plan.Steps, plan.Drift) { Unrecorded = plan.Unrecorded, PlayerFiles = plan.PlayerFiles, Skipped = plan.Skipped };
    }

    // Needs neither records nor disk.
    public IReadOnlyList<RefusedMod> FindTooLong(IReadOnlyList<DesiredFile> desired) =>
        NewPlanner(new Manifest(), LoadStatus.Missing, "preview", CancellationToken.None).FindTooLong(desired);

    public IReadOnlyList<DesiredFile> FindMissing(IReadOnlyList<DesiredFile> desired)
    {
        try
        {
            var records = ReadRecords(fresh: false);
            return NewPlanner(records.Manifest, records.Status, "preview", CancellationToken.None).FindMissing(desired);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DeploymentException)
        {
            // Whatever keeps this from being worked out keeps the preview from it too, and that one says so.
            return [];
        }
    }

    public IReadOnlyList<RefusedMod> FindUnreadable(IReadOnlyList<DesiredFile> desired)
    {
        try
        {
            var records = ReadRecords(fresh: false);
            return NewPlanner(records.Manifest, records.Status, "preview", CancellationToken.None).FindUnreadable(desired);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DeploymentException)
        {
            return []; // as above
        }
    }

    public IReadOnlyList<DriftedFile> CheckDrift()
    {
        var records = ReadRecords(fresh: true);
        return Guarded(() => NewPlanner(records.Manifest, records.Status, "preview", CancellationToken.None).Drift());
    }

    public Task<DeploymentResult> ApplyAsync(IReadOnlyList<DesiredFile> desired, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() => LockedWithLibrary(() => RunApply(desired, progress, ct), ct));

    public Task<DeploymentResult> ApplyAsync(IReadOnlyList<DesiredFile> desired, string expectedRecords, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() => LockedWithLibrary(() =>
        {
            // Under the lock: nobody can write new records between this look and the run.
            if (ReadRecords(fresh: true).Version != expectedRecords)
                throw new RecordsChangedException(Tr("另一个管理器窗口刚刚改动了游戏里的 Mod，这边看到的状态已经过时。这次没有做任何改动，请刷新后再试。"));
            return RunApply(desired, progress, ct);
        }, ct));

    /// <summary>
    /// Virus scanners like to take a dsound.dll or dxgi.dll away the moment it appears. The sounds are installed without ronbank
    /// too, and presets without ReShade, so that must not keep everything else out of the game: the undone run is made once
    /// more without the one that was taken, at most once for each.
    /// </summary>
    private DeploymentResult RunApply(IReadOnlyList<DesiredFile> desired, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var rest = desired;
        var said = new List<string>();
        var tools = new List<string>();
        while (true)
        {
            try
            {
                var result = Run(planner => planner.Build(rest, restoreOrphans: rest.Count == 0, settle: true), progress, ct);
                return said.Count == 0 ? result : result with { Warnings = [.. said, .. result.Warnings], ToolsLeftOut = tools };
            }
            catch (LoaderTakenException taken)
            {
                rest = rest.Where(f => f.Kind != taken.Loader.Kind).ToList();
                said.AddRange([taken.Message, .. taken.Warnings]);
                tools.Add(taken.Message);
            }
        }
    }

    /// <summary>Everything was rolled back, and nothing but a file of ronbank or ReShade was the reason.</summary>
    /// <param name="message">For the player, once the rest is installed.</param>
    private sealed class LoaderTakenException(ProxyLoader loader, string message, Exception inner, IReadOnlyList<string> warnings) : Exception(message, inner)
    {
        public ProxyLoader Loader { get; } = loader;
        /// <summary>What the undone run had to say apart from its plan.</summary>
        public IReadOnlyList<string> Warnings { get; } = warnings;
    }

    /// <summary>The step puts a file of ronbank or ReShade into the game, and that file (or its source) was taken away or refused.</summary>
    private (ProxyLoader Loader, TakenCause Cause)? TakenLoader(Plan plan, JournalOp? step, Exception error) =>
        PlacedBy(plan, step) is { } entry && ProxyLoader.Of(entry.Kind) is { } loader && CauseOf(step!, error) is { } cause ? (loader, cause) : null;

    /// <summary>The same for a file of any other kind. Whether the rest can do without it is for the manager to say: it knows the mods.</summary>
    private TakenFile? TakenFrom(Plan plan, JournalOp? step, Exception error, IReadOnlyList<string> warnings) =>
        PlacedBy(plan, step) is { } entry ? CauseOf(step!, error) is { } cause ? new TakenFile(entry.ModId, Path.GetFileName(step!.To), cause, _fs.Stat(step.From!) is null, warnings) : null
            // Making room or a folder for one of its files is not allowed.
            : step is not null && error is UnauthorizedAccessException && plan.Owners.TryGetValue(step, out var owner) ? new TakenFile(owner, Path.GetFileName(step.To), TakenCause.Refused, false, warnings) : null;

    /// <summary>
    /// It is not allowed to take an installed file away or to put another one in its place. A scanner that stops the new file of an update
    /// is another matter: the old one could go.
    /// </summary>
    private static TakenFile? StuckAt(Plan plan, JournalOp? step, Exception error, IReadOnlyList<string> warnings) =>
        step is not null && plan.Holders.TryGetValue(step, out var holder) && (error is UnauthorizedAccessException || (step.Kind == OpKind.Move && UnreadableFileException.IsReason(error)))
            ? new TakenFile(holder.Mod, Path.GetFileName(holder.Path), TakenCause.Refused, false, warnings) { Stuck = holder.Path } : null;

    /// <summary>The mods that stay as they are in this run, and those that did in an earlier one and that nobody changed since.</summary>
    private KeptIn? KeptAfter(Manifest before, IReadOnlyList<ManifestEntry> entries, string txId)
    {
        static HashSet<(TargetRoot, string, long, long)> FilesOf(IEnumerable<ManifestEntry> all, Guid mod) => [.. all.Where(e => e.ModId == mod).Select(e => (e.Root, e.RelativePath, e.Size, e.MtimeTicks))];
        var now = LeaveAlone.Mods.Where(m => entries.Any(e => e.ModId == m)).Order().ToList();
        var still = before.KeptIn is { } known ? known.Mods.Where(m => !now.Contains(m) && FilesOf(before.Entries, m) is { Count: > 0 } had && had.SetEquals(FilesOf(entries, m))).ToList() : [];
        static HashSet<string> FoldersOf(IEnumerable<ManifestEntry> all, Guid mod) =>
            [.. all.Where(e => e.ModId == mod && e.RelativePath.StartsWith(GameFolders.ManagedPaks + "/", StringComparison.OrdinalIgnoreCase)).Select(e => e.RelativePath[(GameFolders.ManagedPaks.Length + 1)..].Split('/')[0].ToUpperInvariant())];
        var numbered = before.KeptIn is { } old ? old.Mods.Concat(old.Numbered).Where(m => !now.Contains(m) && !still.Contains(m) && FoldersOf(before.Entries, m) is { Count: > 0 } was && was.Overlaps(FoldersOf(entries, m))).Distinct().ToList() : [];
        if (now.Count + still.Count + numbered.Count == 0) return null;
        return (now.Count > 0 ? new KeptIn(txId, LeaveAlone.Note, [.. now, .. still]) : before.KeptIn! with { Mods = still }) with { Numbered = numbered };
    }

    private static ManifestEntry? PlacedBy(Plan plan, JournalOp? step) => step is null ? null : plan.Placed.Where(p => p.Op == step).Select(p => p.Entry).FirstOrDefault();

    /// <summary>Null for everything else. That another program holds a file is no reason to go on without it: closing that program puts it right.</summary>
    private TakenCause? CauseOf(JournalOp step, Exception error) => error switch
    {
        FileNotFoundException => TakenCause.Scanner,
        UnauthorizedAccessException => TakenCause.Refused,
        UnexpectedStateException => _fs.Stat(step.From!) is null ? TakenCause.Scanner : null,
        IOException when (error.HResult & 0xFFFF) is 225 or 226 => TakenCause.Scanner,
        _ => null,
    };

    public Task<DeploymentResult> RestoreAllAsync(IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() => LockedWithLibrary(() => Run(planner => planner.Build([], restoreOrphans: true), progress, ct), ct));

    public Task<DeploymentResult> RemoveModAsync(Guid modId, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() => LockedWithLibrary(() => Run(planner => planner.BuildRemoval(modId), progress, ct), ct));

    public Task<DeploymentResult?> RecoverAsync(CancellationToken ct) => Task.Run(() => Locked(Recover, ct));

    private string SetAsideRoot => Path.Combine(Path.GetFullPath(_libraryRoot), "set-aside");

    public Task<SetAsideEntry> SetAsideAsync(IReadOnlyList<InstallTarget> targets, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() => LockedWithLibrary(() =>
        {
            var id = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..20];
            SetAsideManifest? made = null;
            var result = Run(planner => { var plan = planner.BuildSetAside(targets, id, DateTimeOffset.Now); made = plan.SetAside; return plan; }, progress, ct);
            return new SetAsideEntry(id, made!.CreatedAt, made.Files, made.TotalSize, Path.Combine(SetAsideRoot, id)) { Warnings = result.Warnings };
        }, ct));

    public string? BackupOf(InstallTarget target)
    {
        var path = Path.Combine(Path.GetFullPath(_libraryRoot), "originals", _gameId, target.Root.ToString(), target.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        return _fs.Stat(path) is { IsDirectory: false, IsLink: false } ? path : null;
    }

    public Task<DeletedFiles> DeleteOthersAsync(IReadOnlyList<AgreedFile> files, IProgress<OperationProgress>? progress, CancellationToken ct) => Task.Run(() => Locked(() =>
    {
        var root = Path.GetFullPath(_game.RootPath);
        var managed = ReadRecords(fresh: true).Targets.Where(t => t.Root == TargetRoot.Game).Select(t => t.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var left = new List<string>();
        var emptied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var (index, agreed) in files.Index())
        {
            var file = agreed.Path;
            ct.ThrowIfCancellationRequested();
            if (index % 50 == 0) progress?.Report(new(Tr("正在删除不属于原版的文件…"), index, files.Count));
            var isLink = file.EndsWith('/');
            if (!SafePath.TryNormalize(file.TrimEnd('/'), out var relative, out var reason))
            {
                left.Add(Trf($"{file}：{reason}"));
                continue;
            }
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (managed.Contains(relative) || LinkAbove(path, root) is not null) { left.Add(Trf($"{relative}：它是管理器装的，或者在一个链接后面，没有动。")); continue; }
                if (_fs.Stat(path) is not { } stat) continue;
                if (stat.IsDirectory != isLink || (isLink && !stat.IsLink)) { left.Add(Trf($"{relative}：它刚刚变过，没有动。")); continue; }
                if (isLink) _fs.RemoveDirectory(path);
                // Opening a link would open what it leads to.
                else if (stat.IsLink || agreed is not { Size: { } size, MtimeTicks: { } time }) _fs.Delete(path);
                // Thousands before it can take minutes, and nobody has seen what others write here meanwhile.
                else if (!_fs.DeleteUnchanged(path, size, time, agreed.Change)) { left.Add(Trf($"{relative}：它刚刚变过，没有动。")); continue; }
                count++;
                for (var above = Path.GetDirectoryName(path)!; above.Length > root.Length; above = Path.GetDirectoryName(above)!) emptied.Add(above);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left.Add(Messages.Describe(ex, relative) + Tr("。")); }
        }
        foreach (var folder in emptied.OrderByDescending(f => f.Length))
            try { if (_fs.Stat(folder) is { IsDirectory: true, IsLink: false } && _fs.IsDirectoryEmpty(folder)) _fs.RemoveDirectory(folder); }
            // An empty folder does no harm.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new DeletedFiles(count, left);
    }, ct), ct);

    private string? LinkAbove(string path, string root)
    {
        for (var above = Path.GetDirectoryName(path)!; above.Length > root.Length; above = Path.GetDirectoryName(above)!)
            if (_fs.Stat(above) is { IsLink: true }) return above;
        return null;
    }

    public IReadOnlyList<SetAsideEntry> SetAside => Guarded(() =>
    {
        var entries = new List<SetAsideEntry>();
        foreach (var folder in _fs.ListChildren(SetAsideRoot))
        {
            if (IsLink(folder) || StateFiles.LoadSetAside(_fs, Path.Combine(folder, "manifest.json")) is not { } manifest || manifest.GameId != _gameId) continue;
            // After a partial put-back only what is still there counts.
            var left = manifest.Files.Select(f => (Name: f, Stat: _fs.Stat(Path.Combine(folder, "files", f.Replace('/', Path.DirectorySeparatorChar)))))
                .Where(f => f.Stat is { IsDirectory: false }).ToList();
            if (left.Count > 0) entries.Add(new SetAsideEntry(manifest.Id, manifest.CreatedAt, left.Select(f => f.Name).ToList(), left.Sum(f => f.Stat!.Size), folder));
        }
        return (IReadOnlyList<SetAsideEntry>)entries.OrderBy(e => e.CreatedAt).ToList();
    });

    public Task<DeploymentResult> PutBackAsync(string setAsideId, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() => LockedWithLibrary(() =>
        {
            var folder = Path.Combine(SetAsideRoot, setAsideId);
            if (SetAsideManifestOf(setAsideId) is not { } manifest)
                throw new DeploymentException(Trf($"找不到这批移走的文件的记录：{folder}。没有做任何改动；文件如果还在那个文件夹里，可以手动复制回游戏文件夹。"));
            var links = new List<string>();
            PlayerStore.Walk(_fs, folder, links: links);
            if (links.Count > 0) throw new DeploymentException(Trf($"{links[0]} 是一个链接，指向别的地方，管理器不会从那里取文件。没有做任何改动。"));
            return Run(planner => planner.BuildPutBack(manifest, folder), progress, ct);
        }, ct));

    public IReadOnlyList<StoredPlayerFiles> StoredPlayerFiles => Guarded(() =>
    {
        var stores = new List<StoredPlayerFiles>();
        if (_fs.Stat(_playerRoot) is not { IsDirectory: true, IsLink: false }) return stores;
        foreach (var folder in _fs.ListChildren(_playerRoot).Order(StringComparer.OrdinalIgnoreCase))
        {
            var index = Path.Combine(folder, PlayerStore.IndexFile);
            var files = PlayerStore.Walk(_fs, folder).Where(f => f.Path != index && f.Path != index + ".tmp" && !StateFiles.IsReserved(f.Path)).ToList();
            if (files.Count == 0) continue;
            stores.Add(new StoredPlayerFiles(Path.GetFileName(folder), folder,
                files.Select(f => Path.GetRelativePath(folder, f.Path).Replace(Path.DirectorySeparatorChar, '/')).ToList(), files.Sum(f => f.Stat.Size)));
        }
        return (IReadOnlyList<StoredPlayerFiles>)stores;
    });

    public Task DeletePlayerFilesAsync(string folder, CancellationToken ct) => DeletePlayerFiles(folder, spareFound: false, null, ct);

    public Task DeletePlayerFilesAsync(string folder, IReadOnlyCollection<string> seen, CancellationToken ct) => DeletePlayerFiles(folder, spareFound: false, seen, ct);

    public Task<IReadOnlyList<string>> DeletePlayerFilesOfModAsync(string folder, CancellationToken ct) => DeletePlayerFiles(folder, spareFound: true, null, ct);

    private Task<IReadOnlyList<string>> DeletePlayerFiles(string folder, bool spareFound, IReadOnlyCollection<string>? seen, CancellationToken ct) => Task.Run(() => Locked<IReadOnlyList<string>>(() =>
    {
        if (!SafePath.TryNormalize(folder, out var name, out _) || name != folder || name.Contains('/'))
            throw new DeploymentException(Trf($"“{folder}”不是一个脚本文件夹的名字。没有删除任何文件。"));
        // An interrupted run may still have to move files out of here.
        Recover();
        try
        {
            var path = Path.Combine(_playerRoot, name);
            var stat = _fs.Stat(path);
            if (stat is null) return [];
            var folders = new List<string>();
            var links = new List<string>();
            if (stat.IsLink || !stat.IsDirectory || _fs.Stat(_playerRoot) is { IsLink: true }) links.Add(path);
            var files = PlayerStore.Walk(_fs, path, folders, links);
            if (links.Count > 0) throw new DeploymentException(Trf($"{links[0]} 是一个链接，或者不是文件夹，管理器不会顺着它删除文件。没有删除任何文件。"));
            var index = Path.Combine(path, PlayerStore.IndexFile);
            string Stored(string file) => Path.GetRelativePath(path, file).Replace(Path.DirectorySeparatorChar, '/');
            // Another window may have switched the mod off since. Logs are not in what the player is shown.
            if (seen is not null && files.Where(f => f.Path != index && f.Path != index + ".tmp" && !StateFiles.IsReserved(f.Path)).Select(f => Stored(f.Path))
                .FirstOrDefault(f => !f.StartsWith(PlayerStore.LogFolder + "/", StringComparison.Ordinal) && !seen.Contains(f, StringComparer.OrdinalIgnoreCase)) is { } unseen)
                throw new DeploymentException(Trf($"刚刚又有别的文件收到这里保管（{unseen}），所以没有清除任何文件。请看一下新的列表，再点一次“清除”。"));
            // A file has the line of its own name, one of another version the line of the place where it lies.
            // One that an older version put here without noting whether it was in the game before the mod goes: the player decided that.
            var notes = spareFound ? PlayerStore.LoadIndex(_fs, index) : new StoreIndex();
            if (notes is null)
                throw new DeploymentException(Trf($"{index} 损坏了，分不清这里哪些文件在装 Mod 之前就已经在游戏里，所以一个都没有删除，都还在 {path}。不需要的话，可以在“设置”里清除。"));
            var found = notes.Files.Where(f => f.Found == true).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var spared = files.Select(f => f.Path).Where(f => f != index && f != index + ".tmp" && Stored(f) is var stored
                && found.Contains(PlayerStore.FromStored(stored) ?? stored)).ToHashSet();
            // The index goes last: until then it describes what is left.
            foreach (var (file, _) in files.Where(f => !spared.Contains(f.Path) && (spared.Count == 0 || f.Path != index)).OrderBy(f => f.Path == index))
            {
                ct.ThrowIfCancellationRequested();
                _fs.Delete(file);
            }
            foreach (var dir in folders.Prepend(path).Reverse())
                if (!spared.Any(f => f.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.Ordinal))) _fs.RemoveDirectory(dir);
            return [.. spared.Select(Stored)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DeploymentException(Trf($"清除 {name} 的保管文件时出错：{Messages.Describe(e, null)}。可能只删除了一部分，剩下的还在 {Path.Combine(_playerRoot, name)}。"), e);
        }
    }, ct), ct);

    private Planner NewPlanner(Manifest manifest, LoadStatus status, string txId, CancellationToken ct) =>
        new(_fs, _game, _gameId, _libraryRoot, manifest, status, txId, _maxPath, _playerRoot, ct) { Settings = Settings, LeaveAlone = LeaveAlone };

    /// <summary>
    /// For reading only: a damaged manifest counts as "we own nothing", so nothing is ever removed because of it. One
    /// that cannot be read at the moment is an error: its content is unknown, not empty.
    /// </summary>
    /// <param name="fresh">False: the last read is good enough as long as the file has the same size and time.</param>
    private Records ReadRecords(bool fresh)
    {
        try
        {
            var file = _fs.Stat(ManifestPath);
            if (!fresh && _records is { } known && Equals(known.File, file)) return known;
            var data = _fs.ReadAll(ManifestPath);
            var (manifest, status) = StateFiles.ParseManifest(data);
            if (status == LoadStatus.Newer) throw NewerVersion();
            var owners = manifest.Entries.ToDictionary(e => InstallTarget.Create(e.Root, e.RelativePath), e => e.ModId);
            return _records = new Records(file, data is null ? "none" : Convert.ToHexString(SHA256.HashData(data)), manifest, status, owners.Keys.ToHashSet(), owners);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw Unreadable(e);
        }
    }

    private DeploymentException Unreadable(Exception? inner) =>
        new(Trf($"暂时读不到管理器的部署记录 {ManifestPath}，它可能正被别的程序占用（另一个管理器窗口、杀毒软件或同步盘）。没有做任何改动，请稍后再试。"), inner);

    private static DeploymentException NewerVersion() =>
        new(Tr("部署记录是更新版本的管理器写的，这个版本读不了。没有做任何改动，请使用最新版的管理器。"));

    private static T Guarded<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DeploymentException(Trf($"检查游戏文件夹时出错：{Messages.Describe(e, null)}。没有做任何改动。"), e);
        }
    }

    /// <summary>For runs that read or fill the library: another window may have moved it since this engine was made, also during the wait for the lock.</summary>
    private T LockedWithLibrary<T>(Func<T> action, CancellationToken ct) => Locked(() =>
    {
        Guarded(() => { LibraryMoves.RequireStillAt(_fs, Path.GetDirectoryName(_stateDir)!, _libraryRoot, LibraryMove); return true; });
        return action();
    }, ct);

    private T Locked<T>(Func<T> action, CancellationToken ct = default)
    {
        // player-files belongs to all game folders together.
        using var held = RunLock.Take(_stateDir, LockWaitMs, ct, _playerRoot + ".lock", LockPath);
        try
        {
            return action();
        }
        finally
        {
            _records = null;
        }
    }

    private DeploymentResult Run(Func<Planner, Plan> build, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var warnings = new List<string>();
        if (Recover() is { } recovered) warnings.AddRange(recovered.Warnings);

        Manifest manifest;
        Plan plan;
        var txId = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24];
        var (hadNoRecords, hadRecords) = (false, false);
        try
        {
            (manifest, var status) = LoadManifestForWriting(warnings);
            (hadNoRecords, hadRecords) = (status == LoadStatus.Missing, status == LoadStatus.Ok);
            ct.ThrowIfCancellationRequested();
            plan = build(NewPlanner(manifest, status, txId, ct));
            foreach (var (folder, needed) in plan.SpaceNeeded)
            {
                var free = _fs.FreeSpace(folder);
                if (free < needed)
                    throw new DeploymentException(
                        Trf($"磁盘空间不够：{folder} 所在的磁盘还差 {Messages.Size(needed - free)}（需要 {Messages.Size(needed)}，只剩 {Messages.Size(free)}）。没有做任何改动。") +
                        Tr("请腾出空间后再试。"));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DeploymentException(Trf($"开始之前检查文件时出错：{Messages.Describe(e, null)}。没有做任何改动。"), e);
        }
        var early = warnings.ToList();
        warnings.AddRange(plan.Warnings);
        var planned = warnings.Count;

        var journal = plan.ToJournal(txId, manifest);
        journal.HadRecords = hadRecords;
        foreach (var (op, entry) in plan.Placed) op.Sha256 = PlacedHash(entry, ct);
        var next = new Manifest { LastTxId = manifest.LastTxId, GameBuildId = _game.BuildId ?? manifest.GameBuildId, CreatedDirs = plan.CreatedDirs, HandedOver = plan.HandedOver, LeftInPlace = plan.LeftInPlace, FoundFiles = plan.FoundFiles, DamagedSources = plan.DamagedSources, SettledSettings = plan.Settles ? plan.SettledSettings : manifest.SettledSettings };
        next.KeptIn = KeptAfter(manifest, [.. plan.Entries, .. plan.Placed.Select(p => p.Entry)], txId);
        var result = new DeploymentResult(
            plan.Steps.Count(s => s.Action == DeployAction.Add),
            plan.Steps.Count(s => s.Action is DeployAction.Replace or DeployAction.Update),
            plan.Steps.Count(s => s.Action == DeployAction.Remove),
            plan.Steps.Count(s => s.Action == DeployAction.RestoreOriginal),
            warnings);

        if (journal.Ops.Count == 0 && journal.Cleanup.Count == 0 && journal.RemoveDirs.Count == 0 && journal.PruneDirs.Count == 0)
        {
            // Nothing on disk changes; only our records may (a drifted file forgotten, a matching file adopted).
            next.Entries = Sorted(plan.Entries);
            try
            {
                // Without records nobody knows what is in the game, and an empty list must not look like knowing it: see Planner.FindPutInByHand.
                if (hadNoRecords && StateFiles.Serialize(next).AsSpan().SequenceEqual(StateFiles.Serialize(new Manifest { LastTxId = next.LastTxId, GameBuildId = next.GameBuildId }))) return result;
                if (!StateFiles.Serialize(next).AsSpan().SequenceEqual(StateFiles.Serialize(manifest))) _fs.WriteAtomic(ManifestPath, StateFiles.Serialize(next));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new DeploymentException(Trf($"保存部署记录时出错：{Messages.Describe(e, ManifestPath)}。游戏文件夹没有改动。"), e);
            }
            return result;
        }

        try
        {
            if (_fs.Stat(ProgressPath) is not null) _fs.Delete(ProgressPath);
            _fs.WriteAtomic(JournalPath, StateFiles.Serialize(journal));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DeploymentException(Trf($"无法写入操作记录：{Messages.Describe(e, JournalPath)}。没有做任何改动。"), e);
        }

        var executor = new Executor(_fs, warnings);
        var started = 0;
        var committing = false;
        JournalOp? current = null;
        try
        {
            var earlier = EarlierUse(journal);
            var marked = 0;
            var results = new Dictionary<JournalOp, string>();
            // Progress counts bytes, so that one 3 GB copy does not look like a hang; a step without a copy counts as little.
            const long stepWeight = 64 << 10;
            var total = journal.Ops.Sum(op => stepWeight + (op.Kind is OpKind.Place or OpKind.Swap ? op.Size : 0));
            long done = 0;
            for (var i = 0; i < journal.Ops.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                current = journal.Ops[i];
                if (i >= marked)
                {
                    // A step that moves or replaces a file, or works on a path an earlier step used, must be known to have
                    // started even after a power failure: left out of the undo, it would leave the wrong file in the place.
                    var durable = current.Kind is OpKind.Move or OpKind.Swap || earlier[i] >= 0;
                    // One flush covers the steps after it as well, see MarkUntil.
                    marked = durable ? MarkUntil(earlier, i) : i + 1;
                    _fs.Append(ProgressPath, $"S {marked - 1}", durable);
                }
                started = i + 1;
                var name = Path.GetFileName(current.To);
                var before = done;
                void Copied(long bytes)
                {
                    done += bytes;
                    progress?.Report(new OperationProgress(name, Math.Min(done, total), total));
                }
                if (executor.Run(current, ct, progress is null ? null : Copied) is { } placed) results[current] = placed;
                // A move across disks wrote bytes the total did not expect.
                done = before + stepWeight + (current.Kind is OpKind.Place or OpKind.Swap ? current.Size : 0);
                progress?.Report(new OperationProgress(name, Math.Min(done, total), total));
            }
            current = null;
            ct.ThrowIfCancellationRequested();
            executor.RequireParkedUnchanged(journal);

            var entries = new List<ManifestEntry>(plan.Entries);
            foreach (var (op, entry) in plan.Placed)
            {
                var stat = _fs.Stat(op.To);
                if (stat is null || stat.Size != entry.Size)
                {
                    current = op;
                    throw new FileNotFoundException(null, op.To);
                }
                entries.Add(entry with { Sha256 = results[op], MtimeTicks = stat.MtimeTicks });
            }
            next.Entries = Sorted(entries);
            next.LastTxId = txId;
            committing = true;
            _fs.WriteAtomic(ManifestPath, StateFiles.Serialize(next));
        }
        catch (Exception e)
        {
            // A failed write of the manifest may still have reached the disk; then the run is committed.
            var commit = committing ? CommitOf(txId).State : Commit.No;
            if (commit == Commit.Unknown)
                throw new DeploymentException(
                    Trf($"保存部署记录时出错（{Messages.Describe(e, ManifestPath)}），而且现在读不出它，无法判断这次的改动有没有生效。管理器没有再动任何文件，操作记录已保留；" +
                    $"请关闭游戏和其他 Mod 工具后重新打开管理器，它会接着处理。"), e);
            if (commit == Commit.No)
            {
                try
                {
                    Undo(journal, started, executor);
                    EndTransaction();
                }
                catch (Exception undoError)
                {
                    throw new DeploymentException(
                        Trf($"{Messages.Describe(e, current?.To)}。撤回改动时又出了问题（{Messages.Describe(undoError, null)}），游戏文件夹现在可能只改了一半。" +
                        $"操作记录已保留，请关闭游戏和其他 Mod 工具后重新打开管理器，它会接着把改动撤回。"), e);
                }
                if (e is OperationCanceledException) throw;
                List<string> said = [.. early, .. warnings.Skip(planned)];
                var stuck = StuckAt(plan, current, e, said);
                if (stuck is null && TakenLoader(plan, current, e) is { } taken)
                    throw new LoaderTakenException(taken.Loader, taken.Loader.LeftOut(Path.GetFileName(current!.To), taken.Cause), e, said);
                throw new DeploymentException(Trf($"{Messages.Describe(e, current?.To)}。这次的改动已全部撤回，游戏文件夹和操作之前一样。"), e)
                {
                    Taken = stuck ?? TakenFrom(plan, current, e, said),
                };
            }
        }

        try
        {
            executor.Cleanup(journal);
            EndTransaction();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warnings.Add(Trf($"改动已经生效，但有临时文件没能删掉（{Messages.Describe(e, null)}）。下次打开管理器时会再清理一次。"));
        }
        return result;
    }

    /// <summary>
    /// Another program or the player may put a file of their own where these go, also after a crash. Undoing deletes only what is
    /// proven to be ours, and the library may be out of reach by then. Null for all other files, and when it cannot be read: then
    /// installing it fails too.
    /// </summary>
    private string? PlacedHash(ManifestEntry entry, CancellationToken ct)
    {
        if (ProxyLoader.Of(entry.Kind) is null && entry.Kind is not (FileKind.ReShadePreset or FileKind.GameDll or FileKind.GameConfig)) return null;
        try
        {
            return _fs.Hash(entry.SourcePath, ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static List<ManifestEntry> Sorted(IEnumerable<ManifestEntry> entries) =>
        entries.OrderBy(e => e.Root).ThenBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();

    private enum Commit { Yes, No, Unknown }

    /// <summary>
    /// Unknown when the manifest cannot be read or understood: undoing a run that is in fact committed would move
    /// restored originals away again, after the files they replaced were already deleted.
    /// </summary>
    private (Commit State, LoadStatus Status) CommitOf(string txId)
    {
        var (manifest, status) = StateFiles.LoadManifest(_fs, ManifestPath);
        return status switch
        {
            LoadStatus.Ok => (manifest.LastTxId == txId ? Commit.Yes : Commit.No, status),
            LoadStatus.Missing => (Commit.No, status),
            _ => (Commit.Unknown, status),
        };
    }

    /// <summary>
    /// For each step: the last earlier one that uses the same path, or -1. Two such steps must be undone in order, and
    /// the markers that say how far the undo got have to be on disk before the earlier step is undone.
    /// </summary>
    private static int[] EarlierUse(Journal journal)
    {
        var last = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new int[journal.Ops.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var op = journal.Ops[i];
            // From of Place and Swap is the library file, which no step changes.
            string[] paths = op.Kind == OpKind.Swap ? [op.To, op.To + StateFiles.Old] : op.Kind == OpKind.Place || op.From is null ? [op.To] : [op.From, op.To];
            result[i] = paths.Max(p => last.GetValueOrDefault(p, -1));
            foreach (var path in paths) last[path] = i;
        }
        return result;
    }

    /// <summary>
    /// How many steps can be noted as started together with step <paramref name="first"/>. After a crash the noted steps
    /// that never ran are undone too. That does nothing as long as their places are as planned, so none of them may
    /// wait for another step of the same group to free or fill a path.
    /// </summary>
    private static int MarkUntil(int[] earlier, int first)
    {
        const int most = 64;
        var end = first + 1;
        while (end < earlier.Length && end - first < most && earlier[end] < first) end++;
        return end;
    }

    private (Manifest Manifest, LoadStatus Status) LoadManifestForWriting(List<string> warnings)
    {
        var (manifest, status) = StateFiles.LoadManifest(_fs, ManifestPath);
        if (status == LoadStatus.Newer) throw NewerVersion();
        // Starting from "we own nothing" would orphan everything that is installed.
        if (status == LoadStatus.Unreadable) throw Unreadable(null);
        if (status != LoadStatus.Damaged) return (manifest, status);
        // Fallback for a manifest we cannot read: keep it for inspection and start with "we own nothing". Nothing
        // is deleted on its account; files that match the library are taken back in without being rewritten.
        var aside = Path.Combine(_stateDir, $"manifest.damaged-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..^24] + ".json");
        _fs.Rename(ManifestPath, aside);
        warnings.Add(Tr("管理器的部署记录损坏了，已另存备查。为了安全，游戏文件夹里现有的文件都当作不是管理器装的，不会被删除；和 Mod 库里内容相同的文件会被重新认领。如果游戏里留有多余的 Mod 文件，可以在 Steam 里“验证游戏文件的完整性”。"));
        return (manifest, status);
    }

    private void Undo(Journal journal, int from, Executor executor, bool withoutLibrary = false)
    {
        var earlier = EarlierUse(journal);
        for (var i = Math.Min(from, journal.Ops.Count) - 1; i >= 0; i--)
        {
            if (withoutLibrary) executor.UndoWithoutLibrary(journal.Ops[i]);
            else executor.Undo(journal.Ops[i], strict: earlier[i] >= 0);
            // Flushed where it matters: if this marker were lost in a power failure after the earlier step on the same
            // path is undone, the next recovery would look at this step again and find that step's file in its place.
            _fs.Append(ProgressPath, $"U {i}", durable: earlier[i] >= 0);
        }
    }

    private void EndTransaction()
    {
        _fs.Delete(JournalPath);
        if (_fs.Stat(ProgressPath) is not null) _fs.Delete(ProgressPath);
    }

    private void SetJournalAside(string why = "damaged")
    {
        _fs.Rename(JournalPath, Path.Combine(_stateDir, $"journal.{why}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..^24] + ".json"));
        if (_fs.Stat(ProgressPath) is not null) _fs.Delete(ProgressPath);
    }

    /// <summary>
    /// The library folder was deleted after the run stopped: what the run had moved there will not come back, and
    /// waiting for it would block the manager for good. Puts back what is still there, deletes nothing, and leaves a
    /// note. Null when this is not the case, also when the drive is merely not connected.
    /// If the folder was only moved elsewhere: its originals are found as unrecorded backups once it is back.
    /// </summary>
    private string? EndWithoutLibrary(Journal journal, List<int> mayHaveRun, int from, Executor executor)
    {
        // Written before the first change. Its presence means this way was chosen, whatever the disk looks like by now.
        var note = Path.Combine(_stateDir, Trf($"恢复说明-{journal.TxId}.txt"));
        var library = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_libraryRoot));
        if (_fs.Stat(note) is null)
        {
            if (_fs.Stat(_game.RootPath) is not { IsDirectory: true }) return null;
            if (executor.FindLoss(mayHaveRun.Select(i => journal.Ops[i]), library) is not { } loss) return null;
            var lines = new List<string>
            {
                $"{DateTime.Now:yyyy-MM-dd HH:mm}",
                Trf($"上次改动 Mod 的操作中途中断了，之后 Mod 库（{library}）或其中的文件夹被删除了。"),
                Tr("管理器把还在的文件放回了原处，没有删除任何文件。"),
                "",
                Tr("请在 Steam 里右键游戏，选“属性 → 已安装文件 → 验证游戏文件的完整性”，让 Steam 补回游戏自己的文件。"),
                Trf($"如果 Mod 库只是被移到了别处，把它放回 {library}，再用“移除所有 Mod”，里面保存的原文件会放回游戏。"),
            };
            if (loss.Missing.Count > 0) lines.AddRange(["", Tr("找不到的文件（原来的位置，和上次操作把它移到的位置）："), .. loss.Missing.Select(m => Trf($"  {m.From}{Environment.NewLine}    移到了 {m.To}"))]);
            if (loss.Left.Count > 0) lines.AddRange(["", Tr("留在游戏里的 Mod 文件："), .. loss.Left.Select(f => $"  {f}")]);
            // With a mark at the start, or older versions of Notepad would not recognise the encoding.
            _fs.WriteAtomic(note, [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(string.Join(Environment.NewLine, lines) + Environment.NewLine)]);
        }
        foreach (var i in mayHaveRun.Where(i => i >= from).OrderDescending()) executor.UndoWithoutLibrary(journal.Ops[i]);
        Undo(journal, from, executor, withoutLibrary: true);
        SetJournalAside("ended");
        return Trf($"上次的操作中途中断了，而 Mod 库（{library}）或其中的文件夹后来被删除了，所以有些文件没法放回。还在的文件已经放回原处，没有删除任何文件。" +
               $"请在 Steam 里“验证游戏文件的完整性”，补回游戏自己的文件。缺了哪些文件、哪些 Mod 文件留在了游戏里，都写在 {note}。");
    }

    /// <summary>Finishes or undoes an interrupted run. Can itself be interrupted and repeated.</summary>
    private DeploymentResult? Recover()
    {
        var warnings = new List<string>();
        DropUnfinishedSettings();
        try
        {
            var (journal, status) = StateFiles.LoadJournal(_fs, JournalPath);
            if (status == LoadStatus.Missing) return null;
            if (status == LoadStatus.Newer) throw NewerVersion();
            if (journal is null)
            {
                // Without a readable journal nothing can be undone safely. Leave the disk alone.
                SetJournalAside();
                warnings.Add(Tr("上次的操作没有完成，但它的操作记录损坏了，无法自动撤回。管理器没有删除任何文件。建议在 Steam 里“验证游戏文件的完整性”，然后重新应用 Mod。"));
                return new DeploymentResult(0, 0, 0, 0, warnings);
            }

            // "S n": step n was started. "U n": step n is undone again, so only the steps below it are left.
            var resumeAt = 0;
            var undone = int.MaxValue;
            foreach (var line in Encoding.ASCII.GetString(_fs.ReadAll(ProgressPath) ?? []).Split('\n'))
            {
                if (line.Length < 3 || !int.TryParse(line.AsSpan(2), out var index)) continue;
                if (line[0] == 'S') resumeAt = Math.Max(resumeAt, index + 1);
                else if (line[0] == 'U') undone = Math.Min(undone, index);
            }

            var executor = new Executor(_fs, warnings);
            // An undo that has begun proves the run was not committed, whatever can be read of the manifest now.
            var (commit, manifestStatus) = undone != int.MaxValue ? (Commit.No, LoadStatus.Ok) : CommitOf(journal.TxId);
            if (manifestStatus == LoadStatus.Missing && journal.HadRecords) commit = Commit.Unknown;
            if (commit == Commit.Yes)
            {
                executor.Cleanup(journal);
                EndTransaction();
                warnings.Insert(0, Tr("上次的改动已经生效，刚才清理了当时留下的临时文件。"));
                return new DeploymentResult(0, 0, 0, 0, warnings);
            }
            if (commit == Commit.Unknown && manifestStatus is LoadStatus.Damaged or LoadStatus.Missing)
            {
                // It will never be known. Neither finishing nor undoing is safe, so the disk is left as it is.
                SetJournalAside();
                warnings.Add(manifestStatus == LoadStatus.Missing
                    ? Tr("上次的操作没有完成，而管理器的部署记录不见了，无法判断那次改动有没有生效，所以没有自动撤回。管理器没有删除任何文件。建议在 Steam 里“验证游戏文件的完整性”，然后重新应用 Mod。")
                    : Tr("上次的操作没有完成，而管理器的部署记录损坏了，无法判断那次改动有没有生效，所以没有自动撤回。管理器没有删除任何文件。建议在 Steam 里“验证游戏文件的完整性”，然后重新应用 Mod。"));
                return new DeploymentResult(0, 0, 0, 0, warnings);
            }
            if (commit == Commit.Unknown)
                throw new DeploymentException(
                    manifestStatus == LoadStatus.Newer
                        ? Tr("上次的操作没有完成，而部署记录是更新版本的管理器写的，这个版本读不了，无法判断那次改动有没有生效。没有改动任何文件，操作记录已保留，请使用最新版的管理器。")
                        : Trf($"上次的操作没有完成，而现在读不到管理器的部署记录 {ManifestPath}（可能正被别的程序占用），无法判断那次改动有没有生效。没有改动任何文件，操作记录已保留；请关闭别的管理器窗口和可能占用它的程序后再试。"));
            // A "U" marker is written after its step is fully undone, so that step must not be looked at again:
            // by now its target may hold the older file that an earlier step moved back.
            // The start markers of new folders and of files placed or written where nothing was are not flushed, so after a power
            // failure such a step may have run without one. Undoing these kinds is harmless when they did not run, as long as only the
            // content says what we placed: somebody else may have put a file there since.
            var earlier = EarlierUse(journal);
            bool MayHaveRun(int i) => i < Math.Min(resumeAt, undone) || (i >= resumeAt && journal.Ops[i].Kind is OpKind.MkDir or OpKind.Place or OpKind.Write && earlier[i] < 0);
            if (EndWithoutLibrary(journal, Enumerable.Range(0, journal.Ops.Count).Where(MayHaveRun).ToList(), Math.Min(resumeAt, undone), executor) is { } said)
                return new DeploymentResult(0, 0, 0, 0, [said, .. warnings]);
            for (var i = journal.Ops.Count - 1; i >= resumeAt; i--)
                if (MayHaveRun(i)) executor.Undo(journal.Ops[i], strict: true);
            Undo(journal, Math.Min(resumeAt, undone), executor);
            EndTransaction();
            warnings.Insert(0, Tr("上次的操作中途中断了，已把当时的改动全部撤回，游戏文件夹和那次操作之前一样。可以重新应用。"));
            return new DeploymentResult(0, 0, 0, 0, warnings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DeploymentException(
                Trf($"上次的操作中途中断了，现在还没能恢复：{Messages.Describe(e, null)}。操作记录已保留，请关闭游戏和其他 Mod 工具后再试。"), e);
        }
    }
}
