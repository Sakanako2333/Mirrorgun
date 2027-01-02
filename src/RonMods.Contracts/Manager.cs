namespace RonMods.Contracts;

/// <summary>One row in the main list.</summary>
/// <param name="OverriddenBy">Enabled mods that win a conflict against this one.</param>
/// <param name="Overrides">Enabled mods this one wins against.</param>
/// <param name="Applied">The game folder already matches this row's enabled state, files and order.</param>
public sealed record ModRow(ModPackage Mod, bool Enabled, int Order, bool Applied, IReadOnlyList<string> OverriddenBy, IReadOnlyList<string> Overrides)
{
    /// <summary>Set when the mod is enabled but no file of it is installed because a part cannot be. <see cref="Applied"/> is false then.</summary>
    public ModBlock? Blocked { get; init; }
    /// <summary>
    /// Enabled mods, and paks that are not ours, that have files in common with this one which are the same in both. It makes no difference who wins.
    /// Not those that are in <see cref="OverriddenBy"/> or <see cref="Overrides"/> because of other files.
    /// </summary>
    public IReadOnlyList<string> SameAs { get; init; } = [];
    /// <summary>Enabled patches that replace paks of this mod.</summary>
    public IReadOnlyList<string> PatchedBy { get; init; } = [];
    /// <summary>Enabled mods whose paks this patch replaces.</summary>
    public IReadOnlyList<string> Patches { get; init; } = [];
    /// <summary>
    /// Enabled mods this one is a patch for, but that win against it: they change the same content and have the higher priority. The order is
    /// the player's, so this is only told.
    /// </summary>
    public IReadOnlyList<string> CoveredByPatched { get; init; } = [];
    /// <summary>For an enabled mod that has files in several languages and follows the others: the ones in the game now. Null for every other mod.</summary>
    public IReadOnlyList<string>? Languages { get; init; }
    /// <summary>
    /// For an enabled mod with a preset: effects it switches on whose files (e.g. "SMAA.fx") are in no enabled mod and not in the game.
    /// The rest of the preset works. Empty for every other mod.
    /// </summary>
    public IReadOnlyList<string> MissingShaders { get; init; } = [];

    /// <summary>Those of <see cref="MissingShaders"/> that <see cref="IModManager.DownloadShadersAsync"/> would bring.</summary>
    public IReadOnlyList<string> FetchableShaders { get; init; } = [];

    /// <summary>An older version left out files the mod needs, and the library does not have them: it has to be imported once more.</summary>
    public bool MayBeIncomplete { get; init; }

    /// <summary>Whether the UE4SS settings this mod brings are the ones in use. Null when it has none, is off or is not installed.</summary>
    public Ue4ssSettingsState? Ue4ssSettings { get; init; }
}

/// <summary>Everything the UI needs, computed together so that it is consistent.</summary>
/// <param name="Game">Null = not found; the UI asks for the folder.</param>
/// <param name="PendingChanges">Number of steps <see cref="IModManager.ApplyAsync"/> would run.</param>
public sealed record ManagerState(
    GameInstall? Game,
    AppSettings Settings,
    string LibraryRoot,
    IReadOnlyList<Profile> Profiles,
    Profile ActiveProfile,
    IReadOnlyList<ModRow> Mods,
    ConflictReport Conflicts,
    EnvironmentReport Environment,
    DeploymentPreview Preview,
    IReadOnlyList<string> Notices)
{
    public int PendingChanges => Preview.Steps.Count;

    public IReadOnlyList<GroupRow> Groups { get; init; } = [];

    /// <summary>The order is still the one the last <see cref="IModManager.SortAsync"/> made in this session.</summary>
    public bool CanUndoSort { get; init; }

    /// <summary>True when pending profile edits made in this session can be cancelled back to the session baseline.</summary>
    public bool CanDiscardPending { get; init; }

    public Ue4ssStatus Ue4ss { get; init; } = Ue4ssStatus.None;

    public RonbankStatus Ronbank { get; init; } = RonbankStatus.None;

    public ReShadeStatus ReShade { get; init; } = ReShadeStatus.None;

    /// <summary>The player's own versions of script files that are out of the game now.</summary>
    public IReadOnlyList<StoredPlayerFiles> StoredPlayerFiles { get; init; } = [];

    /// <summary>Files of others that an earlier full reset moved out of the game.</summary>
    public IReadOnlyList<SetAsideEntry> SetAside { get; init; } = [];

    /// <summary>Old files that something else took the place of, see <see cref="IDeploymentEngine.Superseded"/>. They stay until the player deletes them.</summary>
    public IReadOnlyList<SetAsideEntry> Superseded { get; init; } = [];

    /// <summary>
    /// The saved game folder cannot be read but mods are still installed there (drive not connected?). Game is null
    /// then; the app must not switch to another installation by itself. The user can pick a folder in the settings.
    /// </summary>
    public string? UnreachableGameFolder { get; init; }

    /// <summary>Those of the notices that are about the operation that led to this state, also when an earlier one had said the same.</summary>
    public IReadOnlyList<string> OperationNotices { get; init; } = [];

    /// <summary>The game folder could not be compared with the profile; a notice says why. <see cref="Preview"/> is empty then, which does not mean that nothing is waiting to be applied.</summary>
    public bool ComparisonFailed { get; init; }

    /// <summary>
    /// Set while the library, and with it the backups of the original files, cannot be read. Both ways to restore the
    /// game still work, but this has to be said in the confirmation first. Chinese, complete sentences.
    /// </summary>
    public string? RestoreWarning { get; init; }

    /// <summary>
    /// Only in the state right after an operation: mods, and UE4SS and its like, whose files it was to take out of the game or replace and could
    /// not. They are as they were; a notice for each says why. Such a mod is enabled again.
    /// </summary>
    public IReadOnlyList<Guid> KeptInGame { get; init; } = [];

    /// <summary>
    /// Mods can be brought over from Vortex or from the game folder. Only at the beginning: once the library has mods of its own, or one was applied,
    /// nobody could tell any more what is there twice, and archives and paks can be imported like any others.
    /// </summary>
    public bool CanMigrate => Mods.All(m => Settings.MigratedMods.Contains(m.Mod.Id));

    /// <summary>Paks and scripts in the game that were put there by hand. Only looked for while the library is empty.</summary>
    public int HandPlaced { get; init; }

    /// <summary>True when hand-placed scanning could not read every folder (e.g. unreadable subfolder, reparse point, or unavailable game).</summary>
    public bool HandPlacedIncomplete { get; init; }

    /// <summary>An earlier run was interrupted, and it is settled only once the mods of Vortex are out of the game.</summary>
    public bool InterruptedRunWaits { get; init; }

    /// <summary>A different mod library is at the library folder now; the player can go on with it (<see cref="IModManager.AdoptLibraryAsync"/>).</summary>
    public bool OtherLibraryFound { get; init; }

    /// <summary>The library could lie beside the program.</summary>
    public LibraryMoveOffer? LibraryMove { get; init; }

    /// <summary>Last known result per mod, also from an earlier run. Mods without an entry were never checked.</summary>
    public IReadOnlyDictionary<Guid, UpdateInfo> Updates { get; init; } = new Dictionary<Guid, UpdateInfo>();
}

/// <param name="Path">Relative to the game folder. A folder, or a link to one, ends with '/'.</param>
/// <param name="Files">How many files go with it.</param>
public sealed record ExtraEntry(string Path, int Files, long Size);

/// <param name="ExtraFiles">Everything that does not belong to the original game, relative to its folder; links to folders end with '/'. It is deleted.</param>
/// <param name="ModifiedGameFiles">Known changes to original files; Steam checks all of them anyway.</param>
/// <param name="LeftAlone">Notes about what is not touched, or comes back.</param>
public sealed record FullResetPlan(int OurFiles, IReadOnlyList<string> ExtraFiles, IReadOnlyList<string> ModifiedGameFiles, IReadOnlyList<string> LeftAlone)
{
    /// <summary><see cref="ExtraFiles"/> in as few entries as possible, for the window.</summary>
    public IReadOnlyList<ExtraEntry> Entries { get; init; } = [];
    /// <summary>Steam brings back what is missing. False: nobody does, so what may be original is kept.</summary>
    public bool SteamRepairs { get; init; } = true;
    /// <summary>The profile stays as it is, because no mod is on in it and a migration goes on with it.</summary>
    public bool KeepsProfile { get; init; }
    /// <summary>Steam's list of the original files could be read. Otherwise some of them are among the extra ones, and Steam has to download them again.</summary>
    public bool KnowsOriginals { get; init; }
}

/// <param name="Folder">Full path.</param>
/// <param name="Left">One text for each file that could not be copied, with the reason.</param>
public sealed record CopiedFiles(string Folder, int Count, IReadOnlyList<string> Left);

/// <param name="Deleted">How many files that did not belong to the game are gone.</param>
/// <param name="SteamStarted">False = Steam could not be asked; the UI then explains the steps by hand.</param>
public sealed record FullResetResult(int Deleted, bool SteamStarted, IReadOnlyList<string> Warnings)
{
    /// <summary>How many files that do not belong to the game are known to be still in it. The warnings name them.</summary>
    public int Left { get; init; }
}

/// <summary>What <see cref="IImportSession.ExistingMod"/> is to the files being imported.</summary>
public enum ExistingRelation
{
    /// <summary>The same mod, usually an older version: updating it is right.</summary>
    SameMod,
    /// <summary>The files are a patch for it. Updating would throw away everything the patch does not have.</summary>
    PatchedByThis,
    /// <summary>Another file of the same Nexus page. Updating would replace one mod with a different one.</summary>
    OtherFileOfPage,
}

public sealed record PatchedMod(ModPackage Mod, bool Enabled);

/// <summary>An opened import. Dispose removes temporary files when it was not committed.</summary>
public interface IImportSession : IAsyncDisposable
{
    IReadOnlyList<string> SourcePaths { get; }
    PackageAnalysis Analysis { get; }
    /// <summary>After the commit: every file of the archive is in the library, so the player's own copy is not needed any more.</summary>
    bool KeptEverything => true;
    /// <summary>A mod already in the library that this looks like an update of (same Nexus id, or same name).</summary>
    ModPackage? ExistingMod { get; }
    /// <summary>
    /// From <see cref="IModManager.BeginImportAsNewAsync"/>: this never takes the place of a mod in the library, so an update is not offered. Of
    /// the mods it looks like only those it seems to be a patch for are named.
    /// </summary>
    bool AddsOnly => false;
    /// <summary>With <see cref="AddsOnly"/>: a mod in the library with the very same content, so there is nothing to import. Null when there is none.</summary>
    ModPackage? SameContent => null;
    /// <summary>For <see cref="ExistingRelation.SameMod"/> there is no answer to start with: whether to update is for the player to say.</summary>
    ExistingRelation Relation => ExistingRelation.SameMod;
    /// <summary>What an update may replace, the likeliest first. The player can pick another one than <see cref="ExistingMod"/>.</summary>
    IReadOnlyList<ModPackage> UpdateCandidates => ExistingMod is { } one ? [one] : [];
    /// <summary>What this may be a patch for, besides the mods of <see cref="PatchFor"/>.</summary>
    IReadOnlyList<ModPackage> PatchCandidates => UpdateCandidates;
    /// <summary>Every mod there is, for an update or a patch whose mod was not recognised.</summary>
    IReadOnlyList<ModPackage> Library => [];
    /// <summary>The questions with the answers to start with when <paramref name="mod"/> is updated: every mod has its own from last time.</summary>
    IReadOnlyList<VariantGroup> VariantsFor(ModPackage mod) => Analysis.Variants;
    /// <summary>A name that came from the old archive follows the new one; one that the player wrote stays.</summary>
    string NameAfterUpdate(ModPackage mod) => mod.Name;
    /// <summary><see cref="ChangedSettings"/> of another candidate.</summary>
    IReadOnlyList<string> ChangedSettingsOf(ModPackage mod) => mod.Id == ExistingMod?.Id ? ChangedSettings : [];
    /// <summary>Settings of <see cref="ExistingMod"/> the player changed. An update deletes them; the author's new ones take their place.</summary>
    IReadOnlyList<string> ChangedSettings => [];
    /// <summary>
    /// Waits until <see cref="ExistingMod"/> is final. The commit has to wait for the same thing, so asking before it costs no time.
    /// </summary>
    Task<ModPackage?> FindExistingAsync(CancellationToken ct) => Task.FromResult(ExistingMod);
    /// <summary>
    /// When this looks like a patch: per file in the package the mod in the library whose file it covers. Files that
    /// cover nothing are missing. Empty when it is no patch.
    /// </summary>
    IReadOnlyDictionary<string, PatchedMod> PatchFor => new Dictionary<string, PatchedMod>();
    /// <summary>
    /// What takes the place of <see cref="PackageAnalysis.Variants"/> when the player says "a patch" (<see cref="ImportChoices.AsPatch"/>): a
    /// patch keeps every language and follows the voices. The other groups are the same objects. Empty when nothing changes.
    /// </summary>
    IReadOnlyList<VariantGroup> PatchVariants => [];

    /// <summary>The UE4SS already in the library, for "replace 3.0.1 with 4.0.0?".</summary>
    ModPackage? CurrentLoader => null;

    /// <summary>For an archive that is only ronbank: whether this build is known. Null for everything else.</summary>
    RonbankCheck? Ronbank => null;

    /// <summary>The ronbank already in the library.</summary>
    ModPackage? CurrentBankLoader => null;

    /// <summary>For an archive that is only ReShade, or its installer: whether this build is known. Null for everything else.</summary>
    ReShadeCheck? ReShade => null;

    /// <summary>The ReShade already in the library.</summary>
    ModPackage? CurrentReShade => null;

    /// <summary>The bundled UE4SS may be offered: complete, and neither library nor game has one.</summary>
    bool CanUseBundledLoader => false;

    /// <summary>After the commit: the bundled UE4SS, when it was stored together with the mod.</summary>
    ModPackage? KeptLoader => null;
}

/// <summary>
/// The only thing the UI talks to. Methods may be called from the UI thread and do their work in the background.
/// Calls are serialised internally. Every failure the user can act on is a <see cref="ManagerException"/> with a Chinese message.
/// </summary>
public interface IModManager
{
    /// <summary>Name of the profile without mods.</summary>
    static string VanillaProfileName => Language.Tr(Tr("原版"));
    /// <summary>The name in every language: the player may have changed it since the profile was made.</summary>
    static readonly IReadOnlyList<string> VanillaProfileNames = ["原版", "Vanilla"]; // zh only

    ManagerState? State { get; }
    event EventHandler<ManagerState>? StateChanged;

    /// <summary>Asks Windows at that moment. While the game runs its files are not changed.</summary>
    bool IsGameRunning => false;

    /// <summary>Loads data, recovers an interrupted run, finds the game, computes the first state.</summary>
    Task<ManagerState> StartAsync(CancellationToken ct);
    Task<ManagerState> RefreshAsync(CancellationToken ct);
    /// <summary>
    /// After a start: adds to the mods in the library what this version recognises and the one that imported them did not, out of the
    /// archives in the library. Nothing is removed or replaced, and nothing goes into the game before the next apply.
    /// </summary>
    Task CatchUpAsync(CancellationToken ct) => Task.CompletedTask;

    Task<IImportSession> BeginImportAsync(IReadOnlyList<string> paths, CancellationToken ct);
    /// <summary>Which paks and script folders were put into the game by hand, and which of them the library has already. Changes nothing.</summary>
    Task<TakeOverPlan> PlanTakeOverAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => Task.FromResult(new TakeOverPlan([], []));
    /// <summary>
    /// For an archive or a folder of another manager: whatever it looks like, it does not update a mod in the library.
    /// See <see cref="IImportSession.AddsOnly"/> and <see cref="IImportSession.SameContent"/>.
    /// </summary>
    /// <summary>The same for what was put into the game by hand: it is installed where it worked, and nothing about it is guessed or asked.</summary>
    Task<IImportSession> BeginTakeOverAsync(TakeOverMod mod, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>Removes what a migration has just added; the player stopped it.</summary>
    /// <param name="tools">UE4SS and its like that were not there before.</param>
    /// <returns>The names of those that stay, because they were changed since.</returns>
    Task<IReadOnlyList<string>> UndoMigrationAsync(IReadOnlyList<ModPackage> added, IReadOnlyList<ModPackage> tools) => throw new NotSupportedException();

    Task<IImportSession> BeginImportAsNewAsync(string path, CancellationToken ct) => BeginImportAsync([path], ct);
    /// <param name="replaceExisting">Update <see cref="IImportSession.ExistingMod"/> instead of adding a second mod.</param>
    /// <returns>The mod, or <see cref="IModStore.Loader"/> for an archive that is only UE4SS, <see cref="IModStore.BankLoader"/> for one that is only ronbank, <see cref="IModStore.ReShade"/> for ReShade.</returns>
    Task<ModPackage> CommitImportAsync(IImportSession session, ImportChoices choices, bool replaceExisting, IProgress<OperationProgress>? progress, CancellationToken ct);

    /// <summary>
    /// The one the UI uses. <see cref="IImportSession.ExistingMod"/> can change while the dialog is open (the hash of a
    /// big archive arrives late), so the UI hands over the mod the user really saw and confirmed.
    /// </summary>
    /// <param name="replaceModId">Null adds a new mod. Only this mod is ever replaced.</param>
    Task<ModPackage> CommitImportAsync(IImportSession session, ImportChoices choices, Guid? replaceModId, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        CommitImportAsync(session, choices, replaceModId is not null, progress, ct);

    /// <summary>Refuses to enable a mod with <see cref="ModPackage.NeedsTrust"/>, and so does <see cref="SetGroupEnabledAsync"/>.</summary>
    Task SetEnabledAsync(IReadOnlyCollection<Guid> modIds, bool enabled);
    /// <summary>The player said that they trust the source of these mods. Nobody is asked about them again.</summary>
    Task TrustAsync(IReadOnlyCollection<Guid> modIds) => throw new NotSupportedException();

    /// <summary>
    /// Notes the player's answer for mods with <see cref="ModPackage.AsksFirst"/>, or another one later. Without an answer
    /// <see cref="SetEnabledAsync"/> and <see cref="SetGroupEnabledAsync"/> refuse them.
    /// </summary>
    /// <param name="placeDlls">For mods with <see cref="ModPackage.CanPlaceDlls"/>: put those dlls beside the game's exe, or leave them out. A mod that is nothing without them (<see cref="ModPackage.WaitsForPlace"/>) is switched off then, and asked about again. The answer counts in every profile.</param>
    Task SettleAsync(IReadOnlyCollection<Guid> modIds, bool placeDlls) => throw new NotSupportedException();
    /// <param name="order">All mods, lowest priority first.</param>
    Task SetOrderAsync(IReadOnlyList<Guid> order);

    /// <summary>What sorting would do to the active profile with these answers of the player. Quick, and changes nothing.</summary>
    /// <param name="choices">When they contradict each other the first ones count.</param>
    OrderProposal PlanOrder(IReadOnlyList<OrderChoice> choices) => throw new NotSupportedException();
    /// <summary>Sorts as <paramref name="seen"/> says. Like any order it takes effect on apply.</summary>
    /// <param name="choices">Those that <paramref name="seen"/> was made with.</param>
    /// <exception cref="PlanChangedException">The mods changed meanwhile, so that the result would be another one. The order is as it was.</exception>
    Task SortAsync(OrderProposal seen, IReadOnlyList<OrderChoice> choices) => throw new NotSupportedException();
    /// <summary>Needs <see cref="ManagerState.CanUndoSort"/>.</summary>
    Task UndoSortAsync() => throw new NotSupportedException();
    /// <summary>Reverts unapplied profile edits made in this session (enabled state, order, choices, or profile switch). Never touches the game folder or deletes mods.</summary>
    Task<DiscardPendingResult> DiscardPendingAsync() => Task.FromResult(new DiscardPendingResult(false));
    Task RenameModAsync(Guid modId, string name);
    Task SetNotesAsync(Guid modId, string? notes);

    /// <summary>
    /// The documents of a mod that are in the library, the one to show first at the front, see <see cref="ModDocuments"/>. Empty when there are none
    /// or they cannot be read; never an error, and never held up by another operation. At the end come those that are not shown, see <see cref="ModDocument.Limit"/>.
    /// </summary>
    /// <summary>
    /// Done when the contents of the paks in <see cref="State"/> are compared. A state shows conflicts at once, as if everything were different, and
    /// another one follows. See <see cref="ConflictReport.Comparing"/>.
    /// </summary>
    Task ComparingAsync() => Task.CompletedTask;

    Task<IReadOnlyList<ModDocument>> ReadDocumentsAsync(Guid modId, CancellationToken ct) => Task.FromResult<IReadOnlyList<ModDocument>>([]);
    /// <summary>The file of one of these documents, for another program to open. Null when it is none of them, is gone, or a link leads out of the folder of the mod.</summary>
    /// <param name="path"><see cref="ModDocument.Path"/>.</param>
    Task<string?> FindDocumentAsync(Guid modId, string path) => Task.FromResult<string?>(null);
    /// <summary>
    /// Answers one of <see cref="ModPackage.Choices"/> or <see cref="ModPackage.Voices"/> again, for the active profile only. Like any switch, it takes effect on apply.
    /// Refuses an answer that gives the mod a dll it did not have as long as it is not trusted, see <see cref="ModPackage.NeedsTrust"/>.
    /// </summary>
    /// <param name="optionIds">All options that are picked from now on; exactly one for <see cref="SelectionMode.ExactlyOne"/>. For voices the folder of the character, or nothing to leave them out.</param>
    /// <exception cref="ManagerException">Nothing of the mod would be left, two files would get one place, or files are missing in the library.</exception>
    Task ChooseConfigAsync(Guid modId, string choiceId, IReadOnlyCollection<string> optionIds) => throw new NotSupportedException();
    /// <summary>
    /// Takes the mod out of the game first, then out of the library. With it goes what the player changed in it and what it wrote itself, in all
    /// its versions, also what older programs kept without noting where it came from. What is known to have been in the game before the mod is
    /// not among that, and a folder that another mod in the library has as well is left alone, with a notice.
    /// </summary>
    Task RemoveModAsync(Guid modId, CancellationToken ct);
    /// <param name="added">Those of <see cref="ListAddedFilesAsync"/> the player agreed to lose. When there are others, nothing is changed.</param>
    Task RemoveModAsync(Guid modId, IReadOnlyCollection<string> added, CancellationToken ct) => RemoveModAsync(modId, ct);
    /// <summary>What <see cref="RemoveModAsync(Guid, CancellationToken)"/> will delete for good beside the files of the mod itself.</summary>
    Task<IReadOnlyList<ChangedFile>> ListChangedFilesAsync(Guid modId, CancellationToken ct) => Task.FromResult<IReadOnlyList<ChangedFile>>([]);
    /// <summary>
    /// What the player put into the folder of a mod in the library: it is in no archive, and goes when the mod is removed or updated. See
    /// <see cref="IModStore.AddedFiles"/> and <see cref="ImportChoices.AddedFilesToDelete"/>.
    /// </summary>
    Task<IReadOnlyList<string>> ListAddedFilesAsync(Guid modId, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

    Task ApplyAsync(IProgress<OperationProgress>? progress, CancellationToken ct);
    /// <summary>
    /// Back to the unmodded game. Library and profiles stay. Afterwards the profile <see cref="VanillaProfileName"/> with
    /// no enabled mods is active (created when missing; "原版 2" when one of that name has enabled mods), because otherwise the next launch would install everything
    /// again. The same goes for <see cref="FullResetAsync"/>.
    /// </summary>
    Task RestoreAllAsync(IProgress<OperationProgress>? progress, CancellationToken ct);
    /// <summary>Applies pending changes, then starts the game.</summary>
    /// <exception cref="LaunchCancelledException"/>
    /// <exception cref="ModsLeftOutException"/>
    Task ApplyAndLaunchAsync(IProgress<OperationProgress>? progress, CancellationToken ct);

    /// <summary>
    /// The ones the UI uses. When the new plan would do something the user could not see in <paramref name="seen"/>
    /// (a file overwritten, a mod blocked, other steps), nothing is changed.
    /// </summary>
    /// <exception cref="PlanChangedException"/>
    Task ApplyAsync(ManagerState seen, IProgress<OperationProgress>? progress, CancellationToken ct) => ApplyAsync(progress, ct);
    /// <exception cref="PlanChangedException"/>
    /// <exception cref="LaunchCancelledException"/>
    /// <exception cref="ModsLeftOutException"/>
    Task ApplyAndLaunchAsync(ManagerState seen, IProgress<OperationProgress>? progress, CancellationToken ct) => ApplyAndLaunchAsync(progress, ct);

    /// <summary>Starts the game as it is now. After <see cref="ModsLeftOutException"/>, when the player wants to play all the same.</summary>
    Task LaunchAsync(CancellationToken ct) => throw new NotSupportedException();

    Task SwitchProfileAsync(Guid profileId);
    Task<Profile> CreateProfileAsync(string name, bool copyCurrent);
    Task RenameProfileAsync(Guid profileId, string name);
    Task DeleteProfileAsync(Guid profileId);

    /// <exception cref="ManagerException">Not a Ready or Not folder, or mods are still installed in the old one.</exception>
    Task SetGameFolderAsync(string folder);
    /// <param name="change">
    /// Gets the settings as they are when its turn comes, off the UI thread. A copy taken earlier would take back what
    /// was still being saved then.
    /// </param>
    Task UpdateSettingsAsync(Func<AppSettings, AppSettings> change);

    /// <summary>Goes on with the library that is at the library folder now. Only after the player confirmed it.</summary>
    Task AdoptLibraryAsync() => throw new NotSupportedException();

    /// <summary>Moves the library beside the program, see <see cref="ManagerState.LibraryMove"/>. Installed mods stay installed.</summary>
    Task MoveLibraryAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    // ---- back to the original game, also when files were overwritten by hand ----
    /// <summary>What a full reset would do, for the confirmation. Changes nothing.</summary>
    Task<FullResetPlan> PlanFullResetAsync(CancellationToken ct) => throw new NotSupportedException();
    /// <summary>
    /// Copies what a full reset would delete into a new folder among the temporary files, with the folders it has in the game. Only when the player asks
    /// for it. The game is not changed. A folder that is only linked to stays where it is, so it is not copied.
    /// </summary>
    Task<CopiedFiles> CopyExtraFilesAsync(IReadOnlyList<string> files, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>
    /// Takes our mods out, deletes everything that does not belong to the game, for good, and then asks Steam to verify the game files. Library,
    /// profiles and groups stay.
    /// </summary>
    /// <param name="shown"><see cref="FullResetPlan.ExtraFiles"/> as the player saw them. Nothing else is deleted.</param>
    Task<FullResetResult> FullResetAsync(IReadOnlyList<string> shown, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    Task PutBackAsync(string setAsideId, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>The same for one of <see cref="ManagerState.Superseded"/>. A file whose place is taken stays, with a notice.</summary>
    Task PutBackSupersededAsync(string id, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>See <see cref="IDeploymentEngine.AddedToSetAside"/>; asked right before the question, because anybody can put files there at any time.</summary>
    Task<IReadOnlyList<string>> ListAddedToSetAsideAsync(string setAsideId, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>Deletes one of <see cref="ManagerState.SetAside"/> for good; the UI asks first.</summary>
    /// <param name="added">The files of <see cref="ListAddedToSetAsideAsync"/> that the player was shown. With any other one in the folder nothing is deleted.</param>
    Task DeleteSetAsideAsync(string setAsideId, IReadOnlyCollection<string> added, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>The same for one of <see cref="ManagerState.Superseded"/>.</summary>
    /// <param name="seen">All files of the entry, as the player was shown them. There is no list of what we moved there, so with any other one nothing is deleted.</param>
    Task DeleteSupersededAsync(string id, IReadOnlyCollection<string> seen, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>"These changed game files are fine", e.g. after the user verified them in Steam.</summary>
    Task AcceptGameFilesAsync() => throw new NotSupportedException();

    // ---- groups ----
    Task<ModGroup> CreateGroupAsync(string name, IReadOnlyList<Guid> modIds) => throw new NotSupportedException();
    Task RenameGroupAsync(Guid groupId, string name) => throw new NotSupportedException();
    /// <summary>The mods stay, in the state they are in.</summary>
    Task DeleteGroupAsync(Guid groupId) => throw new NotSupportedException();
    /// <summary>Takes the mods out of any other group.</summary>
    Task AddToGroupAsync(Guid groupId, IReadOnlyCollection<Guid> modIds) => throw new NotSupportedException();
    Task RemoveFromGroupAsync(IReadOnlyCollection<Guid> modIds) => throw new NotSupportedException();
    /// <summary>Enables or disables every member in the active profile. Like any switch, it takes effect on apply.</summary>
    Task SetGroupEnabledAsync(Guid groupId, bool enabled) => throw new NotSupportedException();
    /// <param name="withNotes">Puts what the player wrote about the mods into the file. Personal, so only when they say so.</param>
    Task ExportGroupAsync(Guid groupId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct, bool withNotes = false) => throw new NotSupportedException();

    /// <summary>
    /// The enabled mods of a profile, in its order, as the same kind of file that <see cref="ExportGroupAsync"/> writes: whoever imports
    /// it gets a group with the name of the profile. Mods whose files are not complete in the library are left out.
    /// </summary>
    /// <returns>Names of those that were left out.</returns>
    /// <exception cref="ManagerException">Nothing is enabled, or none of it can be exported.</exception>
    Task<IReadOnlyList<string>> ExportProfileAsync(Guid profileId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct, bool withNotes = false) => throw new NotSupportedException();

    // ---- tags ----
    /// <summary>Adds the tag to these mods. A tag that exists in another case is used as it is written there.</summary>
    /// <exception cref="ManagerException">Empty, longer than <see cref="ModTags.MaxLength"/>, or a mod has <see cref="ModTags.MaxPerMod"/> already.</exception>
    Task AddTagAsync(IReadOnlyCollection<Guid> modIds, string tag) => throw new NotSupportedException();
    Task RemoveTagAsync(IReadOnlyCollection<Guid> modIds, string tag) => throw new NotSupportedException();
    /// <summary>For every mod that has it. A name that another tag has already joins the two.</summary>
    Task RenameTagAsync(string tag, string name) => throw new NotSupportedException();
    /// <summary>Takes it off every mod. The mods stay.</summary>
    Task DeleteTagAsync(string tag) => throw new NotSupportedException();

    bool IsPack(string path) => false;
    Task<PackPreview> ReadPackAsync(string path, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>
    /// All or nothing: when it fails or is cancelled, mods already added by this import are removed again. Mods with <see cref="PackMod.HasCode"/> that are new to the library are
    /// enabled only when <paramref name="trustCode"/> is set too. The same goes for a mod with code that the library already
    /// has but that is switched off now (<see cref="PackModPreview.NeedsTrust"/>): being in the library is not being trusted.
    /// A mod with a dll that was not trusted here is asked about again when it is enabled, <see cref="ModPackage.NeedsTrust"/>.
    /// </summary>
    Task<PackImportResult> ImportPackAsync(PackPreview pack, string groupName, bool enable, bool trustCode, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    // ---- UE4SS ----
    /// <summary>The newest official UE4SS on GitHub. When it is not <see cref="ToolRelease.IsKnown"/>, the player is asked before it is downloaded.</summary>
    /// <exception cref="ManagerException">GitHub did not say what the newest one is. No other version is offered instead.</exception>
    /// <param name="online">As for <see cref="IUe4ssDownload.FindAsync"/>.</param>
    Task<ToolRelease> FindUe4ssAsync(CancellationToken ct, bool online = false) => throw new NotSupportedException();
    /// <summary>
    /// Downloads this UE4SS and keeps it in the library, as if the player had dropped it in. It reaches the game
    /// with the next apply, when a mod needs it. Only on the player's request.
    /// </summary>
    /// <param name="release">From <see cref="FindUe4ssAsync"/>.</param>
    Task<ModPackage> DownloadUe4ssAsync(ToolRelease release, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>
    /// Sets a broken UE4SS that was put in by hand aside, Mods folder included (it can be put back), so that ours is
    /// installed by the next apply. Needs <see cref="Ue4ssStatus.CanTakeOver"/> and a copy in the library.
    /// </summary>
    Task TakeOverUe4ssAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>Removes our copy from the library. It and the mods that need it leave the game with the next apply.</summary>
    Task RemoveUe4ssAsync();
    /// <param name="folder"><see cref="StoredPlayerFiles.Folder"/>. Deletes for good; the UI asks first.</param>
    Task DeletePlayerFilesAsync(string folder, CancellationToken ct);

    // ---- ronbank ----
    /// <summary>As <see cref="FindUe4ssAsync"/>, for ronbank.</summary>
    Task<ToolRelease> FindRonbankAsync(CancellationToken ct, bool online = false) => throw new NotSupportedException();
    /// <summary>As <see cref="DownloadUe4ssAsync"/>, for ronbank.</summary>
    Task<ModPackage> DownloadRonbankAsync(ToolRelease release, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>Removes our copy from the library. It leaves the game with the next apply; the sounds that need it stay installed but silent.</summary>
    Task RemoveRonbankAsync() => throw new NotSupportedException();

    // ---- ReShade ----
    /// <summary>As <see cref="DownloadUe4ssAsync"/>, for ReShade, together with <see cref="ReShadeStatus.Fetchable"/>.</summary>
    Task<ModPackage> DownloadReShadeAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>
    /// Downloads <see cref="ReShadeStatus.Fetchable"/> from the authors' repositories and keeps them with our copy of ReShade, which is
    /// fetched as well when there is none. They go into the game with the presets that need them.
    /// </summary>
    /// <exception cref="ManagerException">Some could not be fetched; the others are kept.</exception>
    Task DownloadShadersAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>Removes our copy from the library. It leaves the game with the next apply; presets and shaders stay installed but do nothing.</summary>
    Task RemoveReShadeAsync() => throw new NotSupportedException();

    // ---- health check ----
    /// <summary>Looks at the game folder, the library and the logs. Changes nothing, in the game or in the state.</summary>
    Task<HealthReport> CheckHealthAsync(CancellationToken ct) => throw new NotSupportedException();

    /// <summary>How much space the mods take, in the library and in the game. Looks at every file; changes nothing and publishes nothing.</summary>
    Task<SpaceUse> MeasureSpaceAsync(CancellationToken ct) => throw new NotSupportedException();

    // ---- one mod as an ordinary zip ----
    /// <summary>For the confirmation before an export. Changes nothing.</summary>
    /// <exception cref="ManagerException">The mod has no files in the library that could be exported.</exception>
    ModExportPlan PlanModExport(Guid modId) => throw new NotSupportedException();
    /// <summary>Writes one mod as a zip that also works without this program, see <see cref="IModPackService.ExportZipAsync"/>.</summary>
    /// <param name="language">One of <see cref="ModExportPlan.Languages"/>; null when there are none.</param>
    Task ExportModAsync(Guid modId, string? language, string destination, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>Writes all that the library has of the mod's archive, with every language and version, see <see cref="ModExportPlan.Whole"/>.</summary>
    Task ExportWholeModAsync(Guid modId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    // ---- Nexus: public data only; the user downloads in the browser ----
    /// <exception cref="ManagerException">Not a Ready or Not mod address, page not found, or offline.</exception>
    Task<NexusLookup> LookupNexusAsync(string address, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>
    /// Works without a connection too: when Nexus cannot be asked, the link is kept unchecked and a notice says so. Only
    /// a page that Nexus says is missing or hidden is refused.
    /// </summary>
    /// <param name="address">Null removes the link.</param>
    Task LinkNexusAsync(Guid modId, string? address, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>Checks all linked mods. Runs beside other operations, so a slow connection never blocks the app.</summary>
    Task CheckUpdatesAsync(CancellationToken ct) => throw new NotSupportedException();
    // ---- "Mod Manager Download" on a Nexus page ----
    /// <summary>Null for links of other games and of anything but one file.</summary>
    NxmLink? ParseDownloadLink(string? text) => null;
    /// <summary>
    /// Runs beside other operations. Imported from the path it returns, the mod is linked to its page and file. The file stays
    /// until <see cref="DiscardDownload"/>, or for a week.
    /// </summary>
    Task<string> DownloadFromNexusAsync(NxmLink link, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>The download is in the library now.</summary>
    void DiscardDownload(string path) { }
    /// <summary>Files page of a linked mod, on the update when one is known. Null when the mod is not linked.</summary>
    Uri? GetNexusPage(Guid modId) => throw new NotSupportedException();
}

/// <summary>The situation changed since the user looked. <see cref="IModManager.State"/> is up to date again; show it and ask again.</summary>
public sealed class PlanChangedException(string message) : Exception(message);

/// <summary>Cancelled too late to undo anything: the changes are in the game, only the game was not started.</summary>
public sealed class LaunchCancelledException : OperationCanceledException;

/// <summary>
/// The changes are in the game, but some mods could not be installed (a virus scanner took a file, say), or ronbank or ReShade, which
/// mods need for their sounds or effects, is not there. The game was not started: ask, then <see cref="IModManager.LaunchAsync"/>.
/// </summary>
/// <param name="mods">Chinese: one message per file, with the mods that are out, why, and what to do. Also among the notices.</param>
/// <param name="tools">The same for ronbank and ReShade: which one, what will be missing in the game, and why.</param>
public sealed class ModsLeftOutException(IReadOnlyList<string> mods, IReadOnlyList<string> tools) : Exception
{
    public IReadOnlyList<string> Mods { get; } = mods;
    public IReadOnlyList<string> Tools { get; } = tools;
    /// <summary>The same for mods that could not be switched off or updated: they are in the game as before. See <see cref="ManagerState.KeptInGame"/>.</summary>
    public IReadOnlyList<string> Kept { get; init; } = [];
}

public sealed class ManagerException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Outcome of <see cref="IModManager.DiscardPendingAsync"/>.</summary>
/// <param name="Reverted">True when the active profile or its pending edits were reverted.</param>
/// <param name="SwitchedBackTo">Name of the baseline profile when cancelling switched profiles back.</param>
/// <param name="StillPending">True when non-profile pending items (such as game drift or updated archives) remain.</param>
public sealed record DiscardPendingResult(bool Reverted, string? SwitchedBackTo = null, bool StillPending = false);
