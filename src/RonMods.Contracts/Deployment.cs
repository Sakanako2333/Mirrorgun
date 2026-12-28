namespace RonMods.Contracts;

/// <summary>One file that should be in the game folder.</summary>
/// <param name="SourcePath">Absolute path in the mod library.</param>
/// <param name="Target">Final target, load-order folder included.</param>
public sealed record DesiredFile(Guid ModId, string ModName, string SourcePath, InstallTarget Target, FileKind Kind, long Size)
{
    /// <summary>
    /// Copy instead of hard link, also when linking is possible. A file deployed the other way is converted by the next
    /// apply (<see cref="DeployAction.Update"/>).
    /// </summary>
    public bool SeparateCopy { get; init; }

    /// <summary>
    /// A file in a script folder or of UE4SS. When it was changed after installing, the change is the player's: not
    /// drift, never overwritten or lost. Rules: docs/UE4SS设计.md 3.5.
    /// </summary>
    public bool KeepsPlayerChanges => Kind is FileKind.Ue4ssMod or FileKind.Ue4ssCore or FileKind.BankLoader or FileKind.ReShadePreset or FileKind.ReShadeCore;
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

    /// <summary>Paks left out of the game because a patch brings a new one of the same name. Added by the manager; also in Overridden.</summary>
    public IReadOnlyList<ReplacedPak> ReplacedPaks { get; init; } = [];

    /// <summary>See <see cref="ModRow.Languages"/>. Files in the other languages are in none of the lists.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<string>> Languages { get; init; } = new Dictionary<Guid, IReadOnlyList<string>>();
}

public sealed record ReplacedPak(DesiredFile Old, DesiredFile By);

/// <param name="Message">Chinese: which file, that nothing of the mod was installed, what to do.</param>
public sealed record RefusedMod(Guid ModId, string Message);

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
    /// <summary>False = applying cannot repair it (a lost backup, or a pak whose library copy was changed with it through the hard link); it is shown as a warning and does not offer "apply" again and again.</summary>
    public bool FixedByApply { get; init; } = true;
}

public sealed record DeploymentResult(int Added, int Replaced, int Removed, int Restored, IReadOnlyList<string> Warnings);

/// <summary>
/// The only component that writes to the game or save folders. Guarantees:
/// it never deletes or overwrites a file it did not install without first keeping a backup;
/// every change is journaled before it happens, so a crash or power loss can be undone or finished on next start;
/// removing everything leaves the game folder as it was found.
/// </summary>
public interface IDeploymentEngine
{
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

    /// <summary>Moves them back. A place that is taken by now is skipped with a warning and stays set aside.</summary>
    Task<DeploymentResult> PutBackAsync(string setAsideId, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>Player files that are out of the game now, one entry per script folder. Works without game and library.</summary>
    IReadOnlyList<StoredPlayerFiles> StoredPlayerFiles { get; }

    /// <summary>Deletes them for good, only on the player's explicit request. Files that are in the game are not touched.</summary>
    Task DeletePlayerFilesAsync(string folder, CancellationToken ct);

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

/// <param name="Files">Relative to the game folder.</param>
/// <param name="Folder">Absolute path, to show in the file manager.</param>
public sealed record SetAsideEntry(string Id, DateTimeOffset CreatedAt, IReadOnlyList<string> Files, long TotalSize, string Folder);

public sealed class DeploymentException(string message, Exception? inner = null) : Exception(message, inner);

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
