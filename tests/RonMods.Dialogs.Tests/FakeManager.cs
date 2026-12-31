using RonMods.Contracts;

namespace RonMods.Dialogs.Tests;

/// <summary>In-memory manager with only the parts the settings use; everything else fails loudly.</summary>
internal sealed class FakeManager : IModManager
{
    public const string GameRoot = @"D:\SteamLibrary\steamapps\common\Ready Or Not";

    public FakeManager(bool hasGame = true)
    {
        var profile = new Profile(Guid.NewGuid(), "默认", [], new HashSet<Guid>());
        State = new ManagerState(hasGame ? Game(GameRoot) : null, new AppSettings { GameRoot = hasGame ? GameRoot : null }, @"D:\Mirrorgun\Library",
            [profile], profile, [], new ConflictReport([], []), new EnvironmentReport([], []), new DeploymentPreview([], []), []);
    }

    public ManagerState? State { get; set; }
    public event EventHandler<ManagerState>? StateChanged;
    public List<string> Calls { get; } = [];

    /// <summary>Thrown by the next change.</summary>
    public Exception? Failure { get; set; }

    /// <summary>What detection finds.</summary>
    public string? Detectable { get; set; }

    public Func<IProgress<OperationProgress>?, CancellationToken, Task>? Restore { get; set; }

    /// <summary>What the library folder really becomes when another one is picked.</summary>
    public Func<string, string> UsedLibrary { get; set; } = folder => folder;

    public FullResetPlan Plan { get; set; } = new(0, [], [], []);
    public Func<IReadOnlyList<string>, IProgress<OperationProgress>?, CancellationToken, Task<FullResetResult>>? Reset { get; set; }

    /// <summary>Files that cannot be put back because their place is taken.</summary>
    public int StayAside { get; set; }

    public Task<FullResetPlan> PlanFullResetAsync(CancellationToken ct)
    {
        Record("plan");
        return Task.FromResult(Plan);
    }

    public Func<IReadOnlyList<string>, CancellationToken, Task<CopiedFiles>> Copy { get; set; } = (files, _) => Task.FromResult(new CopiedFiles("/tmp/Mirrorgun-copy", files.Count, []));
    public Task<CopiedFiles> CopyExtraFilesAsync(IReadOnlyList<string> files, IProgress<OperationProgress>? progress, CancellationToken ct) => Copy(files, ct);
    public Task<FullResetResult> FullResetAsync(IReadOnlyList<string> setAside, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        Record("reset " + string.Join("|", setAside));
        return Reset?.Invoke(setAside, progress, ct) ?? Task.FromResult(new FullResetResult(0, true, []));
    }

    public Task PutBackSupersededAsync(string id, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        Record("putback superseded " + id);
        if (StayAside == 0) Update(State! with { Superseded = [.. State.Superseded.Where(e => e.Id != id)] });
        return Task.CompletedTask;
    }

    /// <summary>What the player put into the folders of files that were set aside.</summary>
    public IReadOnlyList<string> Added { get; set; } = [];
    public Task<IReadOnlyList<string>> ListAddedToSetAsideAsync(string setAsideId, CancellationToken ct) => Task.FromResult(Added);

    public Task DeleteSetAsideAsync(string setAsideId, IReadOnlyCollection<string> added, CancellationToken ct)
    {
        Record(string.Join("|", ["delete set aside " + setAsideId, .. added]));
        Update(State! with { SetAside = [.. State.SetAside.Where(e => e.Id != setAsideId)] });
        return Task.CompletedTask;
    }

    /// <summary>What the player puts into the folder of replaced files while the question is on the screen.</summary>
    public string? JustAdded { get; set; }

    public Task DeleteSupersededAsync(string id, IReadOnlyCollection<string> seen, CancellationToken ct)
    {
        if (JustAdded is { } file && !seen.Contains(file))
        {
            Update(State! with { Superseded = [.. State.Superseded.Select(e => e.Id == id ? e with { Files = [.. e.Files, file] } : e)] });
            throw new ManagerException($"another file: {file}");
        }
        Record("delete superseded " + id);
        Update(State! with { Superseded = [.. State.Superseded.Where(e => e.Id != id)] });
        return Task.CompletedTask;
    }

    public Task PutBackAsync(string setAsideId, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        Record("putback " + setAsideId);
        var entry = State!.SetAside.Single(e => e.Id == setAsideId);
        List<SetAsideEntry> left = StayAside == 0 ? [] : [entry with { Files = entry.Files.Take(StayAside).ToList() }];
        Update(State with { SetAside = [.. State.SetAside.Where(e => e.Id != setAsideId), .. left] });
        return Task.CompletedTask;
    }

    public static GameInstall Game(string root) => new(root, @"C:\Users\Player\AppData\Local\ReadyOrNot", "24942528", null);

    private void Record(string call)
    {
        Calls.Add(call);
        if (Failure is not null) throw Failure;
    }

    private void Update(ManagerState state)
    {
        State = state;
        StateChanged?.Invoke(this, state);
    }

    public Task<ManagerState> StartAsync(CancellationToken ct)
    {
        Record("start");
        if (Detectable is not null) Update(State! with { Game = Game(Detectable) });
        return Task.FromResult(State!);
    }

    public Task SetGameFolderAsync(string folder)
    {
        Record("game " + folder);
        Update(State! with { Game = Game(folder), Settings = State.Settings with { GameRoot = folder } });
        return Task.CompletedTask;
    }

    /// <summary>Saving takes until this is done.</summary>
    public Task Saving { get; set; } = Task.CompletedTask;

    public async Task UpdateSettingsAsync(Func<AppSettings, AppSettings> change)
    {
        Record("settings");
        await Saving;
        var settings = change(State!.Settings);
        Update(State! with { Settings = settings, LibraryRoot = settings.LibraryRoot is { } folder && folder != State.Settings.LibraryRoot ? UsedLibrary(folder) : State.LibraryRoot });
    }

    public Func<CancellationToken, Task<HealthReport>>? Health { get; set; }

    /// <summary>Null = the library cannot be read.</summary>
    public SpaceUse? Space { get; set; }
    public Task<SpaceUse> MeasureSpaceAsync(CancellationToken ct) => Space is { } use ? Task.FromResult(use) : Task.FromException<SpaceUse>(new ManagerException("读不到 Mod 库。"));

    public Task<HealthReport> CheckHealthAsync(CancellationToken ct)
    {
        Record("health");
        return Health?.Invoke(ct) ?? throw new NotSupportedException();
    }

    public Exception? DownloadFailure { get; set; }

    /// <summary>Downloading UE4SS takes until this is done.</summary>
    public Task Downloading { get; set; } = Task.CompletedTask;

    /// <summary>What GitHub has now; null = the release that is known.</summary>
    public ToolRelease? Latest { get; set; }

    public Task<ToolRelease> FindUe4ssAsync(CancellationToken ct, bool online = false)
    {
        Record(online ? "check ue4ss" : "find ue4ss");
        if (online && DownloadFailure is not null) throw DownloadFailure;
        return Task.FromResult(Latest ?? new("UE4SS", "4.0.0", Ue4ssPaths.KnownFileName, Ue4ssPaths.KnownFileUrl, "", 1, IsKnown: true));
    }

    public Task<ToolRelease> FindRonbankAsync(CancellationToken ct, bool online = false)
    {
        Record(online ? "check ronbank" : "find ronbank");
        if (online && DownloadFailure is not null) throw DownloadFailure;
        return Task.FromResult(Latest ?? new("ronbank", "0.1.0", RonbankPaths.KnownFileName, RonbankPaths.KnownFileUrl, "", 1, IsKnown: true));
    }

    public async Task<ModPackage> DownloadUe4ssAsync(ToolRelease release, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        Record("download ue4ss");
        await Downloading;
        if (DownloadFailure is not null) throw DownloadFailure;
        var loader = SamplesUe4ss.Installed(release.Version);
        Update(State! with { Ue4ss = State.Ue4ss with { Loader = loader } });
        return loader;
    }

    public Task RemoveUe4ssAsync()
    {
        Record("remove ue4ss");
        Update(State! with { Ue4ss = State.Ue4ss with { Loader = null } });
        return Task.CompletedTask;
    }

    public Task<ModPackage> DownloadRonbankAsync(ToolRelease release, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        Record("download ronbank");
        if (DownloadFailure is not null) throw DownloadFailure;
        var loader = SamplesRonbank.Installed(release.Version);
        Update(State! with { Ronbank = State.Ronbank with { Loader = loader } });
        return Task.FromResult(loader);
    }

    public Task RemoveRonbankAsync()
    {
        Record("remove ronbank");
        Update(State! with { Ronbank = State.Ronbank with { Loader = null } });
        return Task.CompletedTask;
    }

    public Task<ModPackage> DownloadReShadeAsync(IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        Record("download reshade");
        if (DownloadFailure is not null) throw DownloadFailure;
        var core = SamplesReShade.Installed();
        Update(State! with { ReShade = State.ReShade with { Core = core } });
        return Task.FromResult(core);
    }

    public Task RemoveReShadeAsync()
    {
        Record("remove reshade");
        Update(State! with { ReShade = State.ReShade with { Core = null } });
        return Task.CompletedTask;
    }

    public Task DeletePlayerFilesAsync(string folder, CancellationToken ct)
    {
        Record("delete " + folder);
        Update(State! with { StoredPlayerFiles = State.StoredPlayerFiles.Where(s => s.Folder != folder).ToList() });
        return Task.CompletedTask;
    }

    public Task RestoreAllAsync(IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        Record("restore");
        return Restore?.Invoke(progress, ct) ?? Task.CompletedTask;
    }

    public Task<ManagerState> RefreshAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task<IImportSession> BeginImportAsync(IReadOnlyList<string> paths, CancellationToken ct) => throw new NotSupportedException();
    public Task<ModPackage> CommitImportAsync(IImportSession session, ImportChoices choices, bool replaceExisting, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    public Task SetEnabledAsync(IReadOnlyCollection<Guid> modIds, bool enabled) => throw new NotSupportedException();
    public Task SetOrderAsync(IReadOnlyList<Guid> order) => throw new NotSupportedException();
    public Task RenameModAsync(Guid modId, string name) => throw new NotSupportedException();
    public Task SetNotesAsync(Guid modId, string? notes) => throw new NotSupportedException();
    public Task RemoveModAsync(Guid modId, CancellationToken ct) => throw new NotSupportedException();
    public Task ApplyAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    public Task ApplyAndLaunchAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    public Task SwitchProfileAsync(Guid profileId) => throw new NotSupportedException();
    public Task<Profile> CreateProfileAsync(string name, bool copyCurrent) => throw new NotSupportedException();
    public Task RenameProfileAsync(Guid profileId, string name) => throw new NotSupportedException();
    public Task DeleteProfileAsync(Guid profileId) => throw new NotSupportedException();
}
