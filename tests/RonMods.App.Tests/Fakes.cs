using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.Tests;

/// <summary>The demo manager without delays, plus a hook that can hold up or fail any call.</summary>
internal sealed class HookedManager : IModManager
{
    private readonly DemoManager _inner;

    public HookedManager(DemoOptions? options = null)
    {
        _inner = new DemoManager(options ?? DemoOptions.Instant);
        _inner.StateChanged += (_, state) => StateChanged?.Invoke(this, Adjust(state));
    }

    /// <summary>Runs before a call; the argument is the method name without "Async".</summary>
    public Func<string, CancellationToken, Task>? Before { get; set; }
    public List<string> Calls { get; } = [];

    /// <summary>Changes what the window gets to see, for situations the demo cannot produce.</summary>
    public Func<ManagerState, ManagerState> Adjust { get; set; } = s => s;

    public ManagerState? State => _inner.State is { } state ? Adjust(state) : null;
    public event EventHandler<ManagerState>? StateChanged;
    /// <summary>The reading of paks that is under way.</summary>
    public Task Comparing { get; set; } = Task.CompletedTask;
    public Task ComparingAsync() => Comparing;
    public bool IsGameRunning { get; set; }

    private async Task Enter(string call, CancellationToken ct = default)
    {
        Calls.Add(call);
        if (Before is not null) await Before(call, ct);
    }

    public async Task<ManagerState> StartAsync(CancellationToken ct) { await Enter("Start", ct); return Adjust(await _inner.StartAsync(ct)); }
    public async Task<ManagerState> RefreshAsync(CancellationToken ct) { await Enter("Refresh", ct); return Adjust(await _inner.RefreshAsync(ct)); }
    public async Task<IImportSession> BeginImportAsync(IReadOnlyList<string> paths, CancellationToken ct) { await Enter("BeginImport", ct); return Recognised is null && !LosesFiles ? await _inner.BeginImportAsync(paths, ct) : new LateSession(await _inner.BeginImportAsync(paths, ct), Recognised ?? (_ => null)) { KeptEverything = !LosesFiles }; }
    /// <summary>Something in every archive is damaged and does not get into the library.</summary>
    public bool LosesFiles { get; set; }
    /// <summary>The mod that an archive turns out to be, but only when it is waited for: like the hash of a big file.</summary>
    public Func<string, ModPackage?>? Recognised { get; set; }
    private sealed class LateSession(IImportSession inner, Func<string, ModPackage?> recognised) : IImportSession
    {
        public IReadOnlyList<string> SourcePaths => inner.SourcePaths;
        public PackageAnalysis Analysis => inner.Analysis;
        public ModPackage? ExistingMod { get; private set; }
        public Task<ModPackage?> FindExistingAsync(CancellationToken ct) => Task.FromResult(ExistingMod = recognised(Path.GetFileName(inner.SourcePaths[0])));
        public bool KeptEverything { get; init; } = true;
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
    public async Task<ModPackage> CommitImportAsync(IImportSession session, ImportChoices choices, bool replaceExisting, IProgress<OperationProgress>? progress, CancellationToken ct)
    { await Enter("CommitImport by flag", ct); return await _inner.CommitImportAsync(session, choices, replaceExisting, progress, ct); }
    public Guid? Replaced { get; private set; }
    public List<ImportChoices> Committed { get; } = [];
    public async Task<ModPackage> CommitImportAsync(IImportSession session, ImportChoices choices, Guid? replaceModId, IProgress<OperationProgress>? progress, CancellationToken ct)
    { Replaced = replaceModId; Committed.Add(choices); Agreed.Add(choices.AddedFilesToDelete); await Enter("CommitImport", ct); return await ((IModManager)_inner).CommitImportAsync(session, choices, replaceModId, progress, ct); }
    /// <summary>Comes with every start by itself, so it is not among the <see cref="Calls"/>.</summary>
    public int CatchUps { get; private set; }
    public Task<IReadOnlyList<ModDocument>> ReadDocumentsAsync(Guid modId, CancellationToken ct) => Documents is { } documents ? Task.FromResult(documents) : _inner.ReadDocumentsAsync(modId, ct);
    /// <summary>What every mod has to read; null = as in the demo.</summary>
    public IReadOnlyList<ModDocument>? Documents { get; set; }
    public string? DocumentFile { get; set; }
    public Task<string?> FindDocumentAsync(Guid modId, string path) { Calls.Add("FindDocument " + path); return Task.FromResult(DocumentFile); }
    public Task CatchUpAsync(CancellationToken ct) { CatchUps++; return Task.CompletedTask; }
    public async Task SetEnabledAsync(IReadOnlyCollection<Guid> modIds, bool enabled) { await Enter("SetEnabled"); await _inner.SetEnabledAsync(modIds, enabled); }
    public async Task SettleAsync(IReadOnlyCollection<Guid> modIds, bool placeDlls) { await Enter($"Settle {modIds.Count} {placeDlls}"); await _inner.SettleAsync(modIds, placeDlls); }
    public async Task TrustAsync(IReadOnlyCollection<Guid> modIds) { await Enter("Trust " + modIds.Count); await _inner.TrustAsync(modIds); }
    public async Task SetOrderAsync(IReadOnlyList<Guid> order) { await Enter("SetOrder"); await _inner.SetOrderAsync(order); }
    public OrderProposal PlanOrder(IReadOnlyList<OrderChoice> choices) => _inner.PlanOrder(choices);
    public async Task SortAsync(OrderProposal seen, IReadOnlyList<OrderChoice> choices) { await Enter("Sort"); await _inner.SortAsync(seen, choices); }
    public async Task UndoSortAsync() { await Enter("UndoSort"); await _inner.UndoSortAsync(); }
    public async Task RenameModAsync(Guid modId, string name) { await Enter("RenameMod"); await _inner.RenameModAsync(modId, name); }
    public async Task SetNotesAsync(Guid modId, string? notes) { await Enter("SetNotes"); await _inner.SetNotesAsync(modId, notes); }
    /// <summary>For answers the demo does not know.</summary>
    public Action<string, IReadOnlyCollection<string>>? Choosing { get; set; }
    public async Task ChooseConfigAsync(Guid modId, string choiceId, IReadOnlyCollection<string> optionIds) { await Enter("ChooseConfig"); Choosing?.Invoke(choiceId, optionIds); await _inner.ChooseConfigAsync(modId, choiceId, optionIds); }
    public async Task RemoveModAsync(Guid modId, CancellationToken ct) { await Enter("RemoveMod", ct); await _inner.RemoveModAsync(modId, ct); }
    public Task<IReadOnlyList<ChangedFile>> ListChangedFilesAsync(Guid modId, CancellationToken ct) => _inner.ListChangedFilesAsync(modId, ct);
    /// <summary>What the player put into the folder of a mod in the library, by the name of the mod.</summary>
    public Dictionary<string, IReadOnlyList<string>> Added { get; } = [];
    /// <summary>What was agreed to with every removal and every import.</summary>
    public List<IReadOnlyCollection<string>> Agreed { get; } = [];
    public async Task<IReadOnlyList<string>> ListAddedFilesAsync(Guid modId, CancellationToken ct) { await Enter("ListAddedFiles", ct); return Added.GetValueOrDefault(State!.Mods.First(m => m.Mod.Id == modId).Mod.Name) ?? []; }
    public Task RemoveModAsync(Guid modId, IReadOnlyCollection<string> added, CancellationToken ct) { Agreed.Add(added); return RemoveModAsync(modId, ct); }
    public async Task ApplyAsync(IProgress<OperationProgress>? progress, CancellationToken ct) { await Enter("Apply", ct); await _inner.ApplyAsync(progress, ct); }
    /// <summary>The state handed over with every apply or launch.</summary>
    public List<ManagerState> Seen { get; } = [];
    public Task ApplyAsync(ManagerState seen, IProgress<OperationProgress>? progress, CancellationToken ct) { Seen.Add(seen); return ApplyAsync(progress, ct); }
    public Task ApplyAndLaunchAsync(ManagerState seen, IProgress<OperationProgress>? progress, CancellationToken ct) { Seen.Add(seen); return ApplyAndLaunchAsync(progress, ct); }
    public async Task RestoreAllAsync(IProgress<OperationProgress>? progress, CancellationToken ct) { await Enter("RestoreAll", ct); await _inner.RestoreAllAsync(progress, ct); }
    public async Task LaunchAsync(CancellationToken ct) { await Enter("Launch", ct); await _inner.LaunchAsync(ct); }
    public async Task ApplyAndLaunchAsync(IProgress<OperationProgress>? progress, CancellationToken ct) { await Enter("ApplyAndLaunch", ct); await _inner.ApplyAndLaunchAsync(progress, ct); }
    public async Task SwitchProfileAsync(Guid profileId) { await Enter("SwitchProfile"); await _inner.SwitchProfileAsync(profileId); }
    public async Task<Profile> CreateProfileAsync(string name, bool copyCurrent) { await Enter("CreateProfile"); return await _inner.CreateProfileAsync(name, copyCurrent); }
    public async Task RenameProfileAsync(Guid profileId, string name) { await Enter("RenameProfile"); await _inner.RenameProfileAsync(profileId, name); }
    public async Task DeleteProfileAsync(Guid profileId) { await Enter("DeleteProfile"); await _inner.DeleteProfileAsync(profileId); }
    public async Task SetGameFolderAsync(string folder) { await Enter("SetGameFolder"); await _inner.SetGameFolderAsync(folder); }
    public async Task UpdateSettingsAsync(Func<AppSettings, AppSettings> change) { await Enter("UpdateSettings"); await _inner.UpdateSettingsAsync(change); }
    public async Task<FullResetPlan> PlanFullResetAsync(CancellationToken ct) { await Enter("PlanFullReset", ct); return await _inner.PlanFullResetAsync(ct); }
    public async Task<FullResetResult> FullResetAsync(IReadOnlyList<string> setAside, IProgress<OperationProgress>? progress, CancellationToken ct)
    { await Enter("FullReset", ct); return await _inner.FullResetAsync(setAside, progress, ct); }
    public async Task PutBackAsync(string setAsideId, IProgress<OperationProgress>? progress, CancellationToken ct) { await Enter("PutBack", ct); await _inner.PutBackAsync(setAsideId, progress, ct); }
    public Task MoveLibraryAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => Enter("MoveLibrary", ct);
    public async Task AcceptGameFilesAsync() { await Enter("AcceptGameFiles"); await _inner.AcceptGameFilesAsync(); }
    public async Task<ModGroup> CreateGroupAsync(string name, IReadOnlyList<Guid> modIds) { await Enter("CreateGroup"); return await _inner.CreateGroupAsync(name, modIds); }
    public async Task RenameGroupAsync(Guid groupId, string name) { await Enter("RenameGroup"); await _inner.RenameGroupAsync(groupId, name); }
    public async Task DeleteGroupAsync(Guid groupId) { await Enter("DeleteGroup"); await _inner.DeleteGroupAsync(groupId); }
    public async Task AddToGroupAsync(Guid groupId, IReadOnlyCollection<Guid> modIds) { await Enter("AddToGroup"); await _inner.AddToGroupAsync(groupId, modIds); }
    public async Task RemoveFromGroupAsync(IReadOnlyCollection<Guid> modIds) { await Enter("RemoveFromGroup"); await _inner.RemoveFromGroupAsync(modIds); }
    public async Task SetGroupEnabledAsync(Guid groupId, bool enabled) { await Enter("SetGroupEnabled"); await _inner.SetGroupEnabledAsync(groupId, enabled); }
    public async Task AddTagAsync(IReadOnlyCollection<Guid> modIds, string tag) { await Enter("AddTag"); await _inner.AddTagAsync(modIds, tag); }
    public async Task RemoveTagAsync(IReadOnlyCollection<Guid> modIds, string tag) { await Enter("RemoveTag"); await _inner.RemoveTagAsync(modIds, tag); }
    public async Task RenameTagAsync(string tag, string name) { await Enter("RenameTag"); await _inner.RenameTagAsync(tag, name); }
    public async Task DeleteTagAsync(string tag) { await Enter("DeleteTag"); await _inner.DeleteTagAsync(tag); }
    /// <summary>What the last export was told about notes.</summary>
    public bool? WithNotes { get; private set; }
    public async Task ExportGroupAsync(Guid groupId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct, bool withNotes = false)
    { WithNotes = withNotes; await Enter("ExportGroup " + destination, ct); await _inner.ExportGroupAsync(groupId, destination, progress, ct, withNotes); }
    public IReadOnlyList<string> LeftOut { get; set; } = [];
    public async Task<IReadOnlyList<string>> ExportProfileAsync(Guid profileId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct, bool withNotes = false)
    { WithNotes = withNotes; await Enter("ExportProfile " + destination, ct); await _inner.ExportProfileAsync(profileId, destination, progress, ct, withNotes); return LeftOut; }
    /// <summary>Runs first when a file is checked for being a pack.</summary>
    public Action<string>? PackCheck { get; set; }
    public bool IsPack(string path) { PackCheck?.Invoke(path); return _inner.IsPack(path); }
    public async Task<PackPreview> ReadPackAsync(string path, CancellationToken ct) { await Enter("ReadPack", ct); return await _inner.ReadPackAsync(path, ct); }
    public bool? TrustedCode { get; private set; }
    public async Task<PackImportResult> ImportPackAsync(PackPreview pack, string groupName, bool enable, bool trustCode, IProgress<OperationProgress>? progress, CancellationToken ct)
    { TrustedCode = trustCode; await Enter("ImportPack", ct); return await _inner.ImportPackAsync(pack, groupName, enable, trustCode, progress, ct); }
    public async Task TakeOverUe4ssAsync(IProgress<OperationProgress>? progress, CancellationToken ct) { await Enter("TakeOver", ct); await _inner.TakeOverUe4ssAsync(progress, ct); }
    public async Task<ModPackage> DownloadUe4ssAsync(ToolRelease release, IProgress<OperationProgress>? progress, CancellationToken ct) { await Enter("DownloadUe4ss", ct); return await _inner.DownloadUe4ssAsync(release, progress, ct); }
    /// <summary>What GitHub has now; null = the release that is known.</summary>
    public ToolRelease? Latest { get; set; }
    public async Task<ToolRelease> FindUe4ssAsync(CancellationToken ct, bool online = false) { await Enter("FindUe4ss", ct); return Latest ?? await _inner.FindUe4ssAsync(ct, online); }
    public async Task<ToolRelease> FindRonbankAsync(CancellationToken ct, bool online = false) { await Enter("FindRonbank", ct); return Latest ?? await _inner.FindRonbankAsync(ct, online); }
    public async Task<HealthReport> CheckHealthAsync(CancellationToken ct) { await Enter("CheckHealth", ct); return await _inner.CheckHealthAsync(ct); }
    public async Task<ModPackage> DownloadRonbankAsync(ToolRelease release, IProgress<OperationProgress>? progress, CancellationToken ct) { await Enter("DownloadRonbank", ct); return await _inner.DownloadRonbankAsync(release, progress, ct); }
    public async Task<ModPackage> DownloadReShadeAsync(IProgress<OperationProgress>? progress, CancellationToken ct) { await Enter("DownloadReShade", ct); return await _inner.DownloadReShadeAsync(progress, ct); }
    public async Task DownloadShadersAsync(IProgress<OperationProgress>? progress, CancellationToken ct) { await Enter("DownloadShaders", ct); await _inner.DownloadShadersAsync(progress, ct); }
    public async Task RemoveReShadeAsync() { await Enter("RemoveReShade"); await _inner.RemoveReShadeAsync(); }
    public async Task RemoveRonbankAsync() { await Enter("RemoveRonbank"); await _inner.RemoveRonbankAsync(); }
    public string? ExportProblem { get; set; }
    public ModExportPlan PlanModExport(Guid modId) => ExportProblem is null ? _inner.PlanModExport(modId) : throw new ManagerException(ExportProblem);
    public async Task ExportModAsync(Guid modId, string? language, string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    { await Enter($"ExportMod {language ?? "-"} {destination}", ct); await _inner.ExportModAsync(modId, language, destination, progress, ct); }
    public async Task ExportWholeModAsync(Guid modId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    { await Enter($"ExportWholeMod {destination}", ct); await _inner.ExportWholeModAsync(modId, destination, progress, ct); }
    public async Task RemoveUe4ssAsync() { await Enter("RemoveUe4ss"); await _inner.RemoveUe4ssAsync(); }
    public async Task DeletePlayerFilesAsync(string folder, CancellationToken ct) { await Enter("DeletePlayerFiles " + folder, ct); await _inner.DeletePlayerFilesAsync(folder, ct); }
    public async Task<NexusLookup> LookupNexusAsync(string address, CancellationToken ct) { await Enter("LookupNexus", ct); return await _inner.LookupNexusAsync(address, ct); }
    public async Task LinkNexusAsync(Guid modId, string? address, CancellationToken ct) { await Enter("LinkNexus", ct); await _inner.LinkNexusAsync(modId, address, ct); }
    public async Task CheckUpdatesAsync(CancellationToken ct) { await Enter("CheckUpdates", ct); await _inner.CheckUpdatesAsync(ct); }
    public NxmLink? ParseDownloadLink(string? text) => Nexus.NexusDownloads.Parse(text);
    public async Task<string> DownloadFromNexusAsync(NxmLink link, IProgress<OperationProgress>? progress, CancellationToken ct) { await Enter($"DownloadFromNexus {link}", ct); return $"/downloads/Mod {link.FileId}.zip"; }
    public List<string> Discarded { get; } = [];
    public void DiscardDownload(string path) => Discarded.Add(path);
    public Uri? Page { get; set; }
    public Uri? GetNexusPage(Guid modId) => Page ?? _inner.GetNexusPage(modId);
}

/// <summary>Answers every dialog at once and remembers what was asked.</summary>
internal sealed class FakeShell : IShell
{
    public List<(string Title, string Message)> Errors { get; } = [];
    public List<string> Confirms { get; } = [];
    public bool Confirm { get; set; } = true;
    public bool ApprovePreview { get; set; } = true;
    public int Previews { get; private set; }
    public string? PromptAnswer { get; set; }
    public string? PromptInitial { get; private set; }
    public Func<string, string?>? PromptRule { get; private set; }
    public Func<IImportSession, ImportDecision?> Import { get; set; } = s => new ImportDecision(ImportChoices.Defaults(s.Analysis), null);
    public string? GameFolder { get; set; }
    public Exception? SettingsFailure { get; set; }

    public Task<ImportDecision?> ShowImportAsync(IImportSession session) { ImportWindows++; return Task.FromResult(Import(session)); }
    public Func<PackPreview, string, PackDecision?> Pack { get; set; } = (_, name) => new PackDecision(name, true);
    public Func<NexusLookup, NexusDecision?> Nexus { get; set; } = _ => null;
    public IReadOnlyList<ModPackage> Linkable { get; private set; } = [];
    public string? PackDestination { get; set; }
    public string? SuggestedPackName { get; private set; }
    public string? Clipboard { get; set; }
    public List<Uri> Opened { get; } = [];
    public bool BrowserWorks { get; set; } = true;
    public List<string> OpenedTexts { get; } = [];
    public Task<bool> OpenTextAsync(string file) { OpenedTexts.Add(file); return Task.FromResult(BrowserWorks); }
    public IReadOnlyList<string> Picked { get; set; } = [];

    public Task<PackDecision?> ShowPackImportAsync(PackPreview pack, string groupName, bool enable, Func<string, string?> validateName) => Task.FromResult(Pack(pack, groupName));
    public Task<NexusDecision?> ShowNexusModAsync(NexusLookup lookup, IReadOnlyList<ModPackage> linkable) { Linkable = linkable; return Task.FromResult(Nexus(lookup)); }
    public Task<string?> PickPackDestinationAsync(string suggestedName) { SuggestedPackName = suggestedName; return Task.FromResult(PackDestination); }
    /// <summary>Answer to the export window; null = cancelled.</summary>
    /// <summary>Answer to the sort window; null = cancelled.</summary>
    public Func<Func<IReadOnlyList<OrderChoice>, OrderProposal>, RonMods.Dialogs.SortDecision?> Sort { get; set; } = plan => new(plan([]), []);
    public Task<RonMods.Dialogs.SortDecision?> ShowSortAsync(Func<IReadOnlyList<OrderChoice>, OrderProposal> plan, Func<Guid, string> nameOf) => Task.FromResult(Sort(plan));
    public string? ZipDestination { get; set; }
    public string? SuggestedZipName { get; private set; }
    public Task<string?> PickZipDestinationAsync(string suggestedName) { SuggestedZipName = suggestedName; return Task.FromResult(ZipDestination); }
    public RonMods.Dialogs.AboutInfo? About { get; private set; }
    public bool CheckFromAbout { get; set; }
    public Task<bool> ShowAboutAsync(RonMods.Dialogs.AboutInfo info) { About = info; return Task.FromResult(CheckFromAbout); }
    public Task<string?> GetClipboardTextAsync() => Task.FromResult(Clipboard);
    public Task<bool> OpenPageAsync(Uri page) { Opened.Add(page); return Task.FromResult(BrowserWorks); }
    public Task<bool> ShowApplyPreviewAsync(DeploymentPreview preview) { Previews++; return Task.FromResult(ApprovePreview); }
    public Task ShowSettingsAsync() => SettingsFailure is { } ex ? Task.FromException(ex) : Task.CompletedTask;
    public Func<Task<FullResetResult>> FullReset { get; set; } = () => Task.FromResult(new FullResetResult(0, true, []));
    public int FullResets { get; private set; }
    /// <summary>The player confirms it.</summary>
    public bool ConfirmsReset { get; set; } = true;
    public async Task<FullResetResult?> ShowFullResetAsync() { FullResets++; return ConfirmsReset ? await FullReset() : null; }
    /// <summary>Answer to the window for what was put in by hand; null = cancelled.</summary>
    /// <summary>What the player ticks. By default everything.</summary>
    public Func<VortexDownloads, IReadOnlyList<string>?> Vortex { get; set; } = found => [.. found.Archives.Select(a => a.Path)];
    public List<VortexDownloads> VortexWindows { get; } = [];
    public Task<IReadOnlyList<string>?> ShowVortexAsync(VortexDownloads found, Func<string, Task<VortexDownloads>> look) { VortexWindows.Add(found); return Task.FromResult(Vortex(found)); }
    public Func<TakeOverPlan, IReadOnlyList<TakeOverMod>?> TakeOver { get; set; } = plan => [.. plan.Mods.Select(m => new TakeOverMod(m.Name, [m]))];
    public int TakeOverWindows { get; private set; }
    public Task<IReadOnlyList<TakeOverMod>?> ShowTakeOverAsync(TakeOverPlan plan) { TakeOverWindows++; return Task.FromResult(TakeOver(plan)); }
    /// <summary>What the player says about a folder with archives in it. By default what is ticked.</summary>
    public Func<FolderParts, FolderDecision?> Folder { get; set; } = found => new(false, [.. found.Parts.Where(p => p.IsSuggested)]);
    public List<FolderParts> FolderWindows { get; } = [];
    public Task<FolderDecision?> ShowFolderAsync(FolderParts found) { FolderWindows.Add(found); return Task.FromResult(Folder(found)); }
    /// <summary>The mod picked in the window about space.</summary>
    public Guid? SpacePick { get; set; }
    public Task<Guid?> ShowSpaceAsync() => Task.FromResult(SpacePick);
    public int EnvironmentWindows { get; private set; }
    public Task ShowEnvironmentAsync(EnvironmentReport report) { EnvironmentWindows++; return Task.CompletedTask; }
    /// <summary>The mod picked in the health window.</summary>
    public Guid? HealthPick { get; set; }
    public int HealthWindows { get; private set; }
    public Task<Guid?> ShowHealthAsync() { HealthWindows++; return Task.FromResult(HealthPick); }
    /// <summary>What Enter does in the last question: true = it cancels.</summary>
    public bool? EnterCancels { get; private set; }
    public Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive) { Confirms.Add(message); EnterCancels = destructive; return Task.FromResult(ConfirmIf?.Invoke(message) ?? Confirm); }
    /// <summary>For an answer that depends on the question.</summary>
    public Func<string, bool>? ConfirmIf { get; set; }
    /// <summary>The box in a question that has one.</summary>
    public bool Ticked { get; set; }
    public List<string> Options { get; } = [];
    public string? OptionNote { get; private set; }
    public Task<bool?> ConfirmWithOptionAsync(string title, string message, string confirmText, bool destructive, string option, string note)
    { Confirms.Add(message); Options.Add(option); OptionNote = note; return Task.FromResult<bool?>(Confirm ? Ticked : null); }
    public List<RonMods.Ui.Question> Questions { get; } = [];
    /// <summary>Index of the way that is picked in such a question.</summary>
    public int Way { get; set; }
    /// <summary>Which of the things to tick are ticked, by their text.</summary>
    public Func<string, bool> Picks { get; set; } = _ => false;
    public Task<RonMods.Ui.Answer?> AskAsync(RonMods.Ui.Question question)
    { Questions.Add(question); Confirms.Add(question.Message); return Task.FromResult(Confirm ? new RonMods.Ui.Answer(Ticked, question.Choices.Count == 0 ? -1 : Way) { Items = [.. question.Items.Index().Where(i => Picks(i.Item.Text)).Select(i => i.Index)] } : null); }
    /// <summary>Answer to a choice between two ways; null = cancelled.</summary>
    public bool? Choice { get; set; } = false;
    public Func<string, bool?>? Choose { get; set; }
    public List<string> Choices { get; } = [];
    public Task<bool?> ChooseAsync(string title, string message, string first, string second) { Choices.Add(message); return Task.FromResult(Choose is null ? Choice : Choose(message)); }
    public int ImportWindows { get; private set; }
    public Task<string?> PromptAsync(string title, string label, string initial, string confirmText, Func<string, string?> validate)
    { PromptInitial = initial; PromptRule = validate; return Task.FromResult(PromptAnswer); }
    public Task ShowErrorAsync(string title, string message) { Errors.Add((title, message)); return Task.CompletedTask; }
    public Task<IReadOnlyList<string>> PickImportFilesAsync() => Task.FromResult(Picked);
    public Task<string?> PickGameFolderAsync() => Task.FromResult(GameFolder);
}
