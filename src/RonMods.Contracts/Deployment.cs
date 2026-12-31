namespace RonMods.Contracts;

/// <summary>One file that should be in the game folder.</summary>
/// <param name="SourcePath">Absolute path in the mod library.</param>
/// <param name="Target">Final target, load-order folder included.</param>
public sealed record DesiredFile(Guid ModId, string ModName, string SourcePath, InstallTarget Target, FileKind Kind, long Size)
{
    /// <summary>The version of its folder that is in use, when the mod has several, see <see cref="ModVersions"/>. Every version has settings of its own.</summary>
    public string? Version { get; init; }

    /// <summary>
    /// A file in a script folder or of UE4SS. When it was changed after installing, the change is the player's: not
    /// drift, never overwritten or lost. Rules: docs/UE4SS设计.md 3.5.
    /// </summary>
    public bool KeepsPlayerChanges => Kind is FileKind.Ue4ssMod or FileKind.Ue4ssCore or FileKind.BankLoader or FileKind.ReShadePreset or FileKind.ReShadeCore or FileKind.GameConfig
        || (Kind == FileKind.GameDll && !GameDllPaths.IsCode(Target));
}

/// <summary>Turns enabled mods + order into final targets.</summary>
public interface ILoadOrderPlanner
{
    /// <summary>
    /// Mods in load order in, files in load order out. Paks get their ordered folder. When two mods want the same
    /// target only the later one is returned in <see cref="LoadOrderPlan.Files"/>; the losers go to Overridden.
    /// Script files are moved to <paramref name="layout"/>.
    /// A script folder is never mixed: when two mods have one of the same name, all of it comes from the later mod and
    /// every file the earlier one has there goes to Overridden. LogicMods paks keep their name and get no ordered folder.
    /// The files of UE4SS itself are added by the manager, not here.
    /// </summary>
    LoadOrderPlan Plan(IReadOnlyList<ModPackage> enabledInOrder, Func<ModPackage, ModFile, string> sourcePath, Ue4ssLayout layout);

    /// <summary>The same around paks in the game that cannot be renamed.</summary>
    LoadOrderPlan Plan(IReadOnlyList<ModPackage> enabledInOrder, Func<ModPackage, ModFile, string> sourcePath, Ue4ssLayout layout, SlotPins pins) => Plan(enabledInOrder, sourcePath, layout);
}

/// <param name="Slots">The numbers that the paks of these mods have in the game. They keep them, and the others are counted on from there, as long as the order allows it.</param>
/// <param name="Frozen">Those of them that keep their number in any case. No other mod gets the same.</param>
public sealed record SlotPins(IReadOnlyDictionary<Guid, int> Slots, IReadOnlySet<Guid> Frozen)
{
    public static SlotPins None { get; } = new(new Dictionary<Guid, int>(), new HashSet<Guid>());
}

public sealed record LoadOrderPlan(IReadOnlyList<DesiredFile> Files, IReadOnlyList<DesiredFile> Overridden)
{
    /// <summary>Files and Overridden together, still in load order. Input for conflict detection.</summary>
    public required IReadOnlyList<DesiredFile> All { get; init; }

    /// <summary>
    /// Mods with a file that cannot be placed. None of their files is in the lists above; they keep their load-order
    /// number, so that the other mods do not move because of them.
    /// </summary>
    public IReadOnlyList<RefusedMod> Refused { get; init; } = [];

    /// <summary>Paks left out of the game because a patch and its mod have one of the same name. Added by the manager; also in Overridden.</summary>
    public IReadOnlyList<ReplacedPak> ReplacedPaks { get; init; } = [];

    /// <summary>See <see cref="ModRow.Languages"/>. Files in the other languages are in none of the lists.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<string>> Languages { get; init; } = new Dictionary<Guid, IReadOnlyList<string>>();
}

public sealed record ReplacedPak(DesiredFile Old, DesiredFile By)
{
    /// <summary>The old one is that of the patch: its mod has the higher priority.</summary>
    public bool PatchLost { get; init; }
}

/// <param name="Message">Chinese: which file, that nothing of the mod was installed, what to do.</param>
public sealed record RefusedMod(Guid ModId, string Message)
{
    /// <summary>For <see cref="IDeploymentEngine.FindUnreadable"/>: it is a file of this mod that is installed, so nothing has to stay out because of it.</summary>
    public bool IsInstalled { get; init; }
}

/// <param name="Mods">Also <see cref="IModStore.LoaderId"/> and its like.</param>
/// <param name="Note">Comes back in <see cref="KeptIn.Note"/>.</param>
public sealed record LeaveAlone(IReadOnlySet<Guid> Mods, string? Note)
{
    public static LeaveAlone Nothing { get; } = new(new HashSet<Guid>(), null);
}

/// <summary>Written together with the records of the run, so that whoever has to do something about it can do it after a crash, too.</summary>
/// <param name="Run">Another one for every run that left something alone.</param>
public sealed record KeptIn(string Run, string? Note, IReadOnlyList<Guid> Mods)
{
    /// <summary>
    /// Mods that could be changed since, with their paks in the same numbered folder as when they could not. They keep that number: another
    /// one would have to be applied once more, for nothing.
    /// </summary>
    public IReadOnlyList<Guid> Numbered { get; init; } = [];
}

public enum DeployAction { Add, Replace, Update, Remove, RestoreOriginal }

/// <param name="BacksUpOriginal">A file that is not ours is at the target and will be kept in the backup folder.</param>
public sealed record DeployStep(DeployAction Action, InstallTarget Target, string? ModName, long Size, bool BacksUpOriginal)
{
    /// <summary>Owner of the file being added or removed. Names are not unique, ids are.</summary>
    public Guid? ModId { get; init; }
}

public sealed record DeploymentPreview(IReadOnlyList<DeployStep> Steps, IReadOnlyList<DriftedFile> Drifted)
{
    public bool HasChanges => Steps.Count > 0;

    /// <summary>Also true when only the records are out of date (a drifted file and nothing to copy or remove). Use this to offer "apply".</summary>
    public bool NeedsApply => HasChanges || Drifted.Any(d => d.FixedByApply) || Unrecorded > 0 || NextPreset is not null;

    /// <summary>
    /// Files that are already in the game with the right content but missing from our records (lost or damaged records).
    /// Applying only writes the records; until then these files could not be removed again.
    /// </summary>
    public int Unrecorded { get; init; }

    /// <summary>
    /// Added by the manager: applying makes this preset (file name) the current one in ReShade.ini. Null when it stays as it is. When
    /// nothing else is to be done, the order of two presets was changed.
    /// </summary>
    public string? NextPreset { get; init; }

    /// <summary>What applying does with files the player changed or a mod created. Informative: these alone are no reason to apply.</summary>
    public IReadOnlyList<PlayerFileStep> PlayerFiles { get; init; } = [];

    /// <summary>Wanted files that are deliberately not installed, e.g. a map cache the game already has. No reason to apply.</summary>
    public IReadOnlyList<SkippedFile> Skipped { get; init; } = [];
}

/// <param name="Reason">Chinese, complete sentence, shown at the mod.</param>
public sealed record SkippedFile(InstallTarget Target, Guid ModId, string Reason);

/// <summary>Another window changed the installation since the plan was made. Nothing was changed; compute the state again.</summary>
public sealed class RecordsChangedException(string message) : Exception(message);

public enum DriftKind
{
    /// <summary>We installed it, now it is gone.</summary>
    Missing,
    /// <summary>We installed it, now the content is different (Steam verify/update, or the user).</summary>
    Changed,
    /// <summary>An original we backed up is no longer in the backup folder.</summary>
    BackupMissing,
}

public sealed record DriftedFile(InstallTarget Target, DriftKind Kind, string? ModName)
{
    /// <summary>False = applying cannot repair it (a lost backup, or a pak that 1.2.0 or earlier shared with the library, whose copy there was changed with it); it is shown as a warning and does not offer "apply" again and again.</summary>
    public bool FixedByApply { get; init; } = true;
}

public sealed record DeploymentResult(int Added, int Replaced, int Removed, int Restored, IReadOnlyList<string> Warnings)
{
    /// <summary>Those of the warnings that say that ronbank or ReShade could not be installed, why, and what that means.</summary>
    public IReadOnlyList<string> ToolsLeftOut { get; init; } = [];
}

/// <param name="Path">Relative to the game folder. A link to a folder ends with '/': only the link goes.</param>
/// <param name="Size">With the times, as it was when the player agreed. Null for a link.</param>
/// <param name="Change">See <see cref="ChangeTime"/>. Null when the drive has none: then one of the same size and time cannot be told from another.</param>
public sealed record AgreedFile(string Path, long? Size = null, long? MtimeTicks = null, long? Change = null);

/// <param name="Left">One text each, with the reason.</param>
public sealed record DeletedFiles(int Count, IReadOnlyList<string> Left);

/// <summary>
/// The only component that writes to the game or save folders. Guarantees:
/// it never deletes or overwrites a file it did not install without first keeping a backup;
/// every change is journaled before it happens, so a crash or power loss can be undone or finished on next start;
/// removing everything leaves the game folder as it was found.
/// </summary>
public interface IDeploymentEngine
{
    /// <summary>About mods with versions. Set before anything that plans or runs; counts until it is set again.</summary>
    ModSettings Settings { set { } }

    /// <summary>What the player changed in a mod and what it made itself: in the game, and in the folders of <see cref="StoredPlayerFiles"/> it owns. Only reads.</summary>
    IReadOnlyList<ChangedFile> ChangedFiles(Guid modId, Func<string, bool> owns) => [];

    /// <summary>
    /// Mods of which every installed file stays exactly as it is, recorded as before, whatever is desired: one of them could not be taken
    /// away. No file for one of their places may be desired. Set before anything that plans or runs; counts until it is set again.
    /// </summary>
    LeaveAlone LeaveAlone { set { } }

    /// <summary>What the last run with a <see cref="LeaveAlone"/> left as it was, as long as nothing was changed about these mods since. Null = nothing.</summary>
    KeptIn? KeptIn => null;

    DeploymentPreview Preview(IReadOnlyList<DesiredFile> desired);

    /// <exception cref="DeploymentException">Nothing was changed, or everything was rolled back.</exception>
    Task<DeploymentResult> ApplyAsync(IReadOnlyList<DesiredFile> desired, IProgress<OperationProgress>? progress, CancellationToken ct);

    /// <summary>
    /// Changes whenever the records on disk change, also by another window. Read it before working out what is desired
    /// (<see cref="ManagedTargets"/> included) and hand it to the overload of ApplyAsync below.
    /// </summary>
    string RecordsVersion => "";

    /// <exception cref="RecordsChangedException">The records are no longer <paramref name="expectedRecords"/>.</exception>
    Task<DeploymentResult> ApplyAsync(IReadOnlyList<DesiredFile> desired, string expectedRecords, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        ApplyAsync(desired, progress, ct);

    /// <summary>
    /// Mods with a file whose full path in this game folder is too long. The manager leaves these mods out (all of
    /// their files), so that the others can still be installed.
    /// </summary>
    IReadOnlyList<RefusedMod> FindTooLong(IReadOnlyList<DesiredFile> desired) => [];

    /// <summary>
    /// Wanted files that the library no longer has. The manager leaves their mods out, so that the others can still be installed.
    /// Not among them: a file for a place in the save folder where the game has its own.
    /// </summary>
    IReadOnlyList<DesiredFile> FindMissing(IReadOnlyList<DesiredFile> desired) => [];

    /// <summary>
    /// Mods with a file that has to be read before anything can be decided, and that nobody lets us read. The manager leaves them out, so
    /// that the others can still be installed. Not among them: a file that another program holds.
    /// </summary>
    IReadOnlyList<RefusedMod> FindUnreadable(IReadOnlyList<DesiredFile> desired) => [];

    /// <summary>
    /// Makes this preset the current one, see <see cref="ReShadeSettings.WithPreset"/>. Only when the ReShade.ini in the game is
    /// ours; it counts as changed by the player then and is kept like that. After an apply; does nothing when nothing has to change.
    /// </summary>
    /// <param name="preset">File name in <see cref="ReShadePaths.Presets"/>.</param>
    /// <returns>Chinese warning when it could not be written, otherwise null. Never throws for a file problem.</returns>
    string? ChooseReShadePreset(string preset) => null;

    /// <summary>Would <see cref="ChooseReShadePreset"/> write something, with the files that are in the game now? Only reads; false when that fails.</summary>
    bool WouldChooseReShadePreset(string preset) => false;

    /// <summary>An earlier run was interrupted and <see cref="RecoverAsync"/> would write to the game folder. Only looks.</summary>
    bool HasInterruptedRun => false;

    /// <summary>
    /// Removes all managed files and puts the originals back. A file that was in the game before we recorded it is not
    /// deleted but set aside, like in every other run that takes it out (one entry per run, see <see cref="SetAside"/>).
    /// Works without the mod library. A file that merely looks
    /// like one from the library but is not in our records belongs to the player and stays.
    /// </summary>
    Task<DeploymentResult> RestoreAllAsync(IProgress<OperationProgress>? progress, CancellationToken ct);

    /// <summary>Call on start. Finishes or undoes an interrupted run. Returns null when there was none.</summary>
    Task<DeploymentResult?> RecoverAsync(CancellationToken ct);

    IReadOnlyList<DriftedFile> CheckDrift();

    /// <summary>
    /// Moves files that are not ours out of the game folder into &lt;library&gt;/set-aside/&lt;id&gt;/, keeping their relative
    /// paths. Nothing is deleted. Journaled like <see cref="ApplyAsync"/>.
    /// </summary>
    /// <param name="targets">Files or folders below the game folder. Files that ship with the game or are ours are refused.</param>
    Task<SetAsideEntry> SetAsideAsync(IReadOnlyList<InstallTarget> targets, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    IReadOnlyList<SetAsideEntry> SetAside => [];

    /// <summary>Full path of what was in this place before a file of ours, as it comes back when ours leaves. Null when nothing is kept.</summary>
    string? BackupOf(InstallTarget target) => null;

    /// <summary>
    /// Deletes files of others from the game folder for good, and the folders that are empty then. What cannot be deleted stays and is named; that does
    /// not stop the others. Never touches a file of ours, anything behind a link, or one that is not as it was: each is looked at right before.
    /// </summary>
    Task<DeletedFiles> DeleteOthersAsync(IReadOnlyList<AgreedFile> files, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>Moves them back. A place that is taken by now is skipped with a warning and stays set aside.</summary>
    Task<DeploymentResult> PutBackAsync(string setAsideId, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>
    /// What earlier runs found in the place of a file of ours or of the game and neither deleted nor put back: one entry per run. Nothing needs
    /// them any more, and nothing ever deletes them by itself.
    /// </summary>
    IReadOnlyList<SetAsideEntry> Superseded => [];

    /// <summary>As <see cref="PutBackAsync"/>, for <see cref="Superseded"/>. The place of a file follows from where it is kept.</summary>
    Task<DeploymentResult> PutBackSupersededAsync(string id, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>Files in the folder of this entry that no run of ours moved there, relative to it. Mostly the player's own.</summary>
    IReadOnlyList<string> AddedToSetAside(string setAsideId) => [];

    /// <summary>Deletes the files of one entry of <see cref="SetAside"/> for good, only on the player's explicit request.</summary>
    /// <param name="added">Those of <see cref="AddedToSetAside"/> the player agreed to. They go too; when there are others, nothing is deleted.</param>
    Task DeleteSetAsideAsync(string setAsideId, IReadOnlyCollection<string> added, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>The same for one entry of <see cref="Superseded"/>.</summary>
    /// <param name="seen">All files of the entry, as the player was shown them. When there are others by now, nothing is deleted.</param>
    Task DeleteSupersededAsync(string id, IReadOnlyCollection<string> seen, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>Player files that are out of the game now, one entry per script folder. Works without game and library.</summary>
    IReadOnlyList<StoredPlayerFiles> StoredPlayerFiles { get; }

    /// <summary>Deletes them for good, only on the player's explicit request. Files that are in the game are not touched.</summary>
    Task DeletePlayerFilesAsync(string folder, CancellationToken ct);
    /// <param name="seen">What the player was shown, as in <see cref="Contracts.StoredPlayerFiles.Files"/>. When there are others by now, nothing is deleted.</param>
    Task DeletePlayerFilesAsync(string folder, IReadOnlyCollection<string> seen, CancellationToken ct) => DeletePlayerFilesAsync(folder, ct);

    /// <summary>
    /// The same for a mod that is removed: files noted as having been in the game before it are spared. Those that an older version kept
    /// without a note go too, as the player decided.
    /// </summary>
    /// <returns>What was spared, as in <see cref="Contracts.StoredPlayerFiles.Files"/>.</returns>
    async Task<IReadOnlyList<string>> DeletePlayerFilesOfModAsync(string folder, CancellationToken ct) { await DeletePlayerFilesAsync(folder, ct).ConfigureAwait(false); return []; }

    /// <summary>Targets we currently own, for telling our paks from foreign ones.</summary>
    IReadOnlySet<InstallTarget> ManagedTargets { get; }

    /// <summary>
    /// Files in script folders of ours, in Mods/shared and beside our UE4SS that were there before us. They stay in the
    /// game when our mods leave, so a full reset has to list them.
    /// </summary>
    IReadOnlySet<InstallTarget> StayingFiles => new HashSet<InstallTarget>();

    /// <summary>Which mod each managed target belongs to.</summary>
    IReadOnlyDictionary<InstallTarget, Guid> ManagedOwners => throw new NotSupportedException();

    /// <summary>
    /// Takes exactly the files of one mod out of the game and puts the originals they replaced back. Nothing else
    /// changes, whatever other changes are pending. Same guarantees as <see cref="ApplyAsync"/>.
    /// </summary>
    Task<DeploymentResult> RemoveModAsync(Guid modId, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
}

/// <param name="Files">Relative to the game folder. In <see cref="IDeploymentEngine.Superseded"/> relative to <paramref name="Folder"/>: the name of a <see cref="TargetRoot"/>, then the path in it.</param>
/// <param name="Folder">Absolute path, to show in the file manager.</param>
public sealed record SetAsideEntry(string Id, DateTimeOffset CreatedAt, IReadOnlyList<string> Files, long TotalSize, string Folder)
{
    /// <summary>What there is to say about the run that has just moved them.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed class DeploymentException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Everything was rolled back, and nothing but this file was the reason: without its mod the rest can be installed.</summary>
    public TakenFile? Taken { get; init; }
}

public enum TakenCause
{
    /// <summary>It disappeared, or Windows said that a virus scanner stopped it.</summary>
    Scanner,
    /// <summary>No permission to write it: the folder may be read-only, or a virus scanner refused. Nothing tells which.</summary>
    Refused,
}

/// <summary>A file that could not be put into the game or did not stay there.</summary>
/// <param name="ModId">As in <see cref="DesiredFile"/>, so <see cref="IModStore.LoaderId"/> for a file of UE4SS.</param>
/// <param name="FromLibrary">It is gone from the library, not only from the game.</param>
/// <param name="Warnings">What the undone run had to say apart from its plan.</param>
public sealed record TakenFile(Guid ModId, string FileName, TakenCause Cause, bool FromLibrary, IReadOnlyList<string> Warnings)
{
    /// <summary>
    /// Full path of an installed file of the mod that could not be taken away or replaced. Then leaving out what is wanted of the mod does
    /// not help, only <see cref="IDeploymentEngine.LeaveAlone"/>.
    /// </summary>
    public string? Stuck { get; init; }
}

/// <summary>Creates the engine once the game and library folders are known.</summary>
public interface IDeploymentEngineFactory
{
    IDeploymentEngine Create(GameInstall game, string libraryRoot);

    /// <summary>True when our records say that files are installed in this game folder. Works while the folder is unreachable.</summary>
    bool HasInstalledFiles(string gameRoot) => false;

    /// <summary>
    /// The game moved (Steam "move install folder", new drive letter). Takes the records of <paramref name="oldGameRoot"/>
    /// over, but only when the installed files are really found in the new place and the old one is gone. False = this
    /// is another installation; nothing was changed.
    /// </summary>
    bool TryFollowMovedGame(string oldGameRoot, GameInstall newGame, string libraryRoot) => false;

    /// <summary>
    /// Until it is disposed no window changes the files of any game folder, and none puts originals into the library. Waits as long
    /// as every run does. Not to be held while an engine of this window is to run: that needs the same lock.
    /// </summary>
    /// <exception cref="DeploymentException">Another window is at work.</exception>
    IDisposable? HoldGameFolders(CancellationToken ct) => null;

    /// <summary>
    /// The last move of the library, by any window, left this folder. A window that still uses it has to read the settings again,
    /// even when the folder looks complete: its marker may have been in use when the rest was deleted.
    /// </summary>
    bool LibraryLeft(string libraryRoot) => false;

    /// <summary>An interrupted run still needs the library where it is. Its folder must not be moved then.</summary>
    bool HasInterruptedRuns => false;

    /// <summary>The library is in another folder now: the records of every game folder name the files there. Can be repeated.</summary>
    void FollowMovedLibrary(string oldRoot, string newRoot, bool copied) { }
}
