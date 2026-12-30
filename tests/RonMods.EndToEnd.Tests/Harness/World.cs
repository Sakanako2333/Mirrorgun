using System.Runtime.CompilerServices;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// One player's PC for one scenario: a sandbox of its own, the app built from the real classes, and the checks that
/// hold after every step. Scenarios drive the app only through <see cref="IModManager"/>; everything else here looks
/// at the disk from the outside.
/// </summary>
internal sealed class World : IAsyncDisposable
{
    private readonly TreeSnapshot _outsideAtStart;
    private readonly TreeSnapshot _downloadsAtStart;
    private Composed? _app;

    private World(string outer, GameSandbox sandbox)
    {
        Outer = outer;
        Sandbox = sandbox;
        Edits = new PlayerFiles(sandbox);
        Baseline = Snapshot();
        PlayerFiles = Baseline.Where(key => key.StartsWith(Oracle.SaveRoot + "/", StringComparison.Ordinal));
        _outsideAtStart = SnapshotOutside();
        _downloadsAtStart = TreeSnapshot.Capture(("downloads", sandbox.Downloads));
    }

    /// <summary>Parent of the sandbox. Nothing but the sandbox may change in here.</summary>
    public string Outer { get; }
    public GameSandbox Sandbox { get; }

    /// <summary>Game and save folders as the player had them before any mod was installed.</summary>
    public TreeSnapshot Baseline { get; private set; }

    /// <summary>Saves, settings and logs of the player. No sequence of actions may change a byte of them.</summary>
    public TreeSnapshot PlayerFiles { get; }

    /// <summary>What the player changed in script folders, and where it has to be now.</summary>
    public PlayerFiles Edits { get; }

    public Composed App => _app ?? throw new InvalidOperationException("The app is not running in this world.");
    public IModManager Manager => App.Manager;
    public ManagerState State => Manager.State ?? throw new InvalidOperationException("The manager has no state yet.");
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<World> CreateAsync(SandboxOptions? options = null, bool start = true, [CallerMemberName] string scenario = "")
    {
        var outer = TestRun.NewFolder(scenario);
        FileTools.Write(Path.Combine(outer, "neighbour", "not-yours.txt"), "A file next to the sandbox. Nobody may touch it."u8.ToArray());
        var world = new World(outer, GameSandbox.Create(Path.Combine(outer, "sandbox"), options));
        if (start) await world.StartAppAsync();
        return world;
    }

    // ---- the app's life cycle -------------------------------------------------------------------------------------

    /// <summary>Starts the app the way a double click does: new objects, <see cref="IModManager.StartAsync"/>, and the game folder picked by hand if it was not found.</summary>
    public async Task<ManagerState> StartAppAsync()
    {
        var state = await OpenAppAsync();
        if (state.Game is null)
        {
            await Within(Manager.SetGameFolderAsync(Sandbox.GameRoot), "SetGameFolderAsync");
            state = State;
        }
        Assert.True(state.Game is not null, "After picking the game folder the manager still shows no game.");
        Assert.True(TestRun.SamePath(state.Game.RootPath, Sandbox.GameRoot), $"The manager works on {state.Game.RootPath} instead of the sandbox game {Sandbox.GameRoot}.");
        Assert.True(TestRun.SamePath(state.Game.LocalAppDataPath, Sandbox.LocalAppData), $"The manager uses the save folder {state.Game.LocalAppDataPath} instead of {Sandbox.LocalAppData}.");
        Assert.True(Sandbox.Contains(TestRun.Canonical(state.LibraryRoot)), $"The mod library {state.LibraryRoot} is outside the sandbox.");
        return state;
    }

    /// <summary>Starts the app and takes what it finds, for scenarios in which a drive is missing.</summary>
    public async Task<ManagerState> OpenAppAsync()
    {
        if (_app is not null) throw new InvalidOperationException("The app is already running; close it first.");
        _app = Composition.Compose(Sandbox, new SandboxPaths(Sandbox, ProgramFolder, OnlyInside));
        _app.Locator.SteamKnows = SteamKnows;
        return await Within(Manager.StartAsync(Ct), "StartAsync");
    }

    public IReadOnlyList<string> SteamKnows { get; set; } = [];

    /// <summary>Where the published program would be; null as for every development run.</summary>
    public string? ProgramFolder { get; set; }

    /// <summary>For a build to try things with; null as for every other program.</summary>
    public string? OnlyInside { get; set; }

    /// <summary>Closes the app: releases whatever it holds so that another instance (or process) can take over.</summary>
    public async Task CloseAppAsync()
    {
        if (_app is null) return;
        var app = _app;
        _app = null;
        await app.DisposeAsync();
        // A manager without Dispose may still hold files through finalizable handles.
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    /// <summary>What is installed becomes what 1.2.0 with "save space" left behind, and this version starts with that. See <see cref="SharedPaks"/>.</summary>
    public async Task<ManagerState> UpgradeWithSharedPaksAsync()
    {
        await CloseAppAsync();
        Assert.True(SharedPaks.Make(Sandbox) > 0, "No pak is installed, so there is nothing to share.");
        return await StartAppAsync();
    }

    public async Task<ManagerState> RestartAppAsync()
    {
        await CloseAppAsync();
        return await StartAppAsync();
    }

    // ---- what the player does -------------------------------------------------------------------------------------

    public async Task<ModPackage> ImportAsync(string archiveKey, Func<PackageAnalysis, ImportChoices>? choose = null, bool replaceExisting = false)
    {
        var session = await Within(Manager.BeginImportAsync([Sandbox.ArchivePath(archiveKey)], Ct), $"BeginImportAsync({archiveKey})");
        await using (session)
        {
            var choices = choose?.Invoke(session.Analysis) ?? ImportChoices.Defaults(session.Analysis);
            var mod = await Within(Manager.CommitImportAsync(session, choices, replaceExisting, null, Ct), $"CommitImportAsync({archiveKey})");
            if (replaceExisting) Edits.Updated([.. session.ExistingMod?.Ue4ss?.Folders ?? [], .. mod.Ue4ss?.Folders ?? []]);
            if (mod.Id != IModStore.LoaderId) await StateShowsAsync(s => s.Mods.Any(row => row.Mod.Id == mod.Id), $"the imported mod \"{mod.Name}\" in the list");
            AssertPlayerFilesUntouched($"importing {archiveKey}");
            return mod;
        }
    }

    /// <summary>Imports an archive that is not in the catalog. It is written next to the Downloads folder.</summary>
    public async Task<ModPackage> ImportAsync(ModArchive archive, bool replaceExisting = false)
    {
        var path = Path.Combine(Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await Within(Manager.BeginImportAsync([path], Ct), $"BeginImportAsync({archive.Key})");
        var mod = await Within(Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replaceExisting, null, Ct), $"CommitImportAsync({archive.Key})");
        if (replaceExisting) Edits.Updated([.. session.ExistingMod?.Ue4ss?.Folders ?? [], .. mod.Ue4ss?.Folders ?? []]);
        return mod;
    }

    public async Task EnableAsync(params ModPackage[] mods) => await SetEnabledAsync(true, mods);
    public async Task DisableAsync(params ModPackage[] mods) => await SetEnabledAsync(false, mods);

    private async Task SetEnabledAsync(bool enabled, ModPackage[] mods)
    {
        var ids = mods.Select(m => m.Id).ToArray();
        await Within(Manager.SetEnabledAsync(ids, enabled), "SetEnabledAsync");
        await StateShowsAsync(s => ids.All(id => s.Mods.FirstOrDefault(row => row.Mod.Id == id)?.Enabled == enabled), $"the mods as {(enabled ? "enabled" : "disabled")}");
    }

    /// <summary>Puts <paramref name="lastOnes"/> at the end of the list in this order (the last one wins); the other mods keep their relative order before them.</summary>
    public async Task OrderLastAsync(params ModPackage[] lastOnes)
    {
        var moved = lastOnes.Select(m => m.Id).ToList();
        Guid[] order = [.. State.ActiveProfile.Order.Where(id => !moved.Contains(id)), .. moved];
        await Within(Manager.SetOrderAsync(order), "SetOrderAsync");
        await StateShowsAsync(s => s.ActiveProfile.Order.SequenceEqual(order), "the new order");
    }

    /// <summary>Presses "apply" and checks what a player relies on afterwards: nothing pending, the game holds exactly the enabled mods, saves untouched.</summary>
    public async Task ApplyAsync()
    {
        // After a restore the vanilla profile is active. Applying that would check nothing, so a scenario has to say what it wants.
        Assert.True(!OnVanilla || State.ActiveProfile.Enabled.Count > 0,
            "This scenario applies the profile without mods; call BackToModsAsync first.");
        // The window hands over what it showed. When files were changed behind its back, it shows the new state and asks again, once.
        try { await Within(Manager.ApplyAsync(State, null, Ct), "ApplyAsync", 120); }
        catch (PlanChangedException) { await Within(Manager.ApplyAsync(State, null, Ct), "ApplyAsync", 120); }
        await StateShowsAsync(s => s.PendingChanges == 0, "no pending changes after apply", describe: s => DescribeSteps(s.Preview));
        Edits.SettleApplied(ScriptPlan.Of(State, Baseline));
        AssertApplied("right after apply");
        Assert.False(State.Preview.NeedsApply, "Something is still to be applied right after apply. " + DescribeSteps(State.Preview));
        // Which rows may be blocked is up to the oracle, see AssertApplied.
        Assert.True(State.Mods.All(row => row.Applied || row.Blocked is not null), "After apply every row should be marked as applied; not applied: " + string.Join(", ", State.Mods.Where(r => !r.Applied).Select(r => r.Mod.Name)));
        AssertEditsKept("apply");
        AssertPlayerFilesUntouched("apply");
    }

    /// <summary>Presses "restore the original game" and checks that the game and save folders are byte for byte what they were.</summary>
    public async Task RestoreAsync()
    {
        var before = State.ActiveProfile;
        await Within(Manager.RestoreAllAsync(null, Ct), "RestoreAllAsync", 120);
        Edits.Settle(ScriptPlan.Nothing);
        AssertPristine("after restoring the original game");
        AssertEditsKept("restore");
        AssertVanillaProfile(before);
        AssertTruthful("after restore");
    }

    /// <summary>Takes the mod out of the game at once and deletes it from the library.</summary>
    public async Task RemoveAsync(ModPackage mod)
    {
        var folders = Edits.Installed.Owners.Where(o => o.Value == mod.Id).Select(o => o.Key).ToList();
        await Within(Manager.RemoveModAsync(mod.Id, Ct), "RemoveModAsync");
        Edits.SettleWithout(folders);
        // A script folder that another mod has as well keeps its settings.
        Edits.Forget((mod.Ue4ss?.Folders ?? []).Where(f => State.Mods.All(r => r.Mod.Files.All(o => o.Target is null || !f.Equals(Ue4ssPaths.ModFolder(o.Target), StringComparison.OrdinalIgnoreCase)))));
        AssertEditsKept("removing " + mod.Name);
    }

    /// <summary>Every file the player changed or a mod wrote exists exactly once, with its content, where the design says.</summary>
    public void AssertEditsKept(string after)
    {
        var problems = Edits.Problems();
        if (problems.Count > 0)
            Assert.Fail($"The player's versions of script files are not where they should be after {after}:{Environment.NewLine}{TreeSnapshot.Format(problems)}{Environment.NewLine}{WhatThePlayerSees()}");
    }

    /// <summary>No mod is enabled any more, so the next launch installs nothing, and the player's own profile kept its selection.</summary>
    public void AssertVanillaProfile(Profile before)
    {
        // A profile without mods may simply stay active, and one named 原版 in which the player enabled mods is kept beside a new "原版 2".
        if (before.Enabled.Count > 0) Assert.True(OnVanilla && State.ActiveProfile.Id != before.Id, $"After the restore the profile \"{State.ActiveProfile.Name}\" is active.");
        if (!before.Name.StartsWith(IModManager.VanillaProfileName, StringComparison.Ordinal) && before.Enabled.Count > 0 && State.Profiles.Count(p => p.Name.StartsWith(IModManager.VanillaProfileName, StringComparison.Ordinal)) == 1)
            Assert.Equal(IModManager.VanillaProfileName, State.ActiveProfile.Name);
        Assert.Empty(State.ActiveProfile.Enabled);
        Assert.DoesNotContain(State.Mods, row => row.Enabled);
        Assert.Equal(0, State.PendingChanges);
        if (before.Enabled.Count > 0) _modded = before.Id;
        var kept = Assert.Single(State.Profiles, p => p.Id == before.Id);
        Assert.Equal(before.Order, kept.Order);
        Assert.True(before.Enabled.SetEquals(kept.Enabled), "The restore changed which mods the player's profile has enabled.");
    }

    /// <summary>After a restore: switches back to the profile that was active before it.</summary>
    public async Task BackToModsAsync()
    {
        var profile = _modded ?? throw new InvalidOperationException("Nothing was restored yet.");
        await Within(Manager.SwitchProfileAsync(profile), "SwitchProfileAsync");
        await StateShowsAsync(s => s.ActiveProfile.Id == profile, "the profile from before the restore");
    }

    public bool OnVanilla => State.ActiveProfile.Name.StartsWith(IModManager.VanillaProfileName, StringComparison.Ordinal);

    private Guid? _modded;

    // ---- looking at the disk --------------------------------------------------------------------------------------

    public TreeSnapshot Snapshot() => TreeSnapshot.Capture((Oracle.GameRoot, Sandbox.GameRoot), (Oracle.SaveRoot, Sandbox.LocalAppData));

    /// <summary>Call after the player (or Steam) changed files while no mod was installed: this is the new "before".</summary>
    public void Rebaseline() => Baseline = Snapshot();

    /// <summary>One file of the game (or save) folder has a new "before" while mods are installed; null = it is gone.</summary>
    public void RebaselineFile(string key, byte[]? bytes) => Baseline = bytes is null ? Baseline.Without(key) : Baseline.With(key, bytes);

    /// <summary>A file the player or Steam put there may be moved to a backup, but it must still exist somewhere.</summary>
    public void AssertSurvives(byte[] bytes, string what)
    {
        var everything = TreeSnapshot.Capture(("game", Sandbox.GameRoot), ("saves", Sandbox.LocalAppData), ("library", Sandbox.LibraryRoot), ("data", Sandbox.DataRoot));
        Assert.True(everything.WithContent(bytes).Any(), $"{what} (\"{Content.Describe(bytes)}\") no longer exists anywhere: not in the game, not in a backup.");
    }

    /// <summary>Library, settings and state of the manager.</summary>
    public TreeSnapshot SnapshotOwnData() => TreeSnapshot.Capture(("library", Sandbox.LibraryRoot), ("data", Sandbox.DataRoot));

    public ModRow Row(ModPackage mod) => State.Mods.Single(row => row.Mod.Id == mod.Id);

    public void AssertPristine(string when)
    {
        var differences = Snapshot().DifferencesFrom(Baseline);
        if (differences.Count > 0)
            Assert.Fail($"The game and save folders are not what they were before modding ({when}):{Environment.NewLine}{TreeSnapshot.Format(differences)}");
    }

    /// <summary>Every file Steam has installed and not one more, and the saves as they were.</summary>
    public void AssertOriginalGame()
    {
        var now = Snapshot();
        var stock = Sandbox.StockGameFiles().ToDictionary(f => Oracle.KeyOf(TargetRoot.Game, f.Key), f => f.Value);
        static bool IsGame(string key) => key.StartsWith(Oracle.GameRoot + "/", StringComparison.Ordinal);
        var problems = stock.Where(f => now.Find(f.Key) is not { } there || !there.SameBytes(f.Value)).Select(f => $"missing or changed: {f.Key}")
            .Concat(now.Files.Keys.Where(k => IsGame(k) && !stock.ContainsKey(k)).Select(k => $"still there: {k}"))
            .Concat(Baseline.Files.Where(f => !IsGame(f.Key) && (now.Find(f.Key) is not { } there || !there.SameBytes(f.Value.Bytes))).Select(f => $"not as it was: {f.Key}")).ToList();
        if (problems.Count > 0) Assert.Fail($"This is not the original game:{Environment.NewLine}{TreeSnapshot.Format(problems)}{Environment.NewLine}{WhatThePlayerSees()}");
    }

    public void AssertUnchangedSince(TreeSnapshot before, string when)
    {
        var differences = Snapshot().DifferencesFrom(before);
        if (differences.Count > 0)
            Assert.Fail($"Files in the game or save folder changed although nothing should have been written ({when}):{Environment.NewLine}{TreeSnapshot.Format(differences)}");
    }

    /// <summary>The game holds exactly what the enabled mods of the active profile need, and every other file is the original.</summary>
    public void AssertApplied(string when)
    {
        var verdict = Oracle.Check(State, Baseline, Snapshot(), Edits);
        if (!verdict.Matches)
            Assert.Fail($"The game folder does not match the enabled mods ({when}):{Environment.NewLine}{TreeSnapshot.Format(verdict.Problems)}{Environment.NewLine}{WhatThePlayerSees()}");
    }

    /// <summary>When the manager says there is nothing to do, the game folder must really match the list.</summary>
    public void AssertTruthful(string when)
    {
        var state = State;
        if (state.PendingChanges != 0 || state.Preview.Drifted.Count != 0) return;
        // A mod whose files are gone cannot be pending. The list then has to show it as not applied and say why.
        if (state.Mods.Where(r => r is { Applied: false, Blocked: null }).Select(r => r.Mod.Name).ToList() is { Count: > 0 } open)
        {
            Assert.True(open.Any(name => state.Notices.Any(n => n.Contains(name))), $"Rows are marked as not applied, nothing is pending, and nobody says why ({when}). {WhatThePlayerSees()}");
            return;
        }
        var verdict = Oracle.Check(state, Baseline, Snapshot(), Edits);
        if (!verdict.Matches)
            Assert.Fail($"The manager shows no pending changes and no damaged files, but the game folder does not match the list ({when}):{Environment.NewLine}{TreeSnapshot.Format(verdict.Problems)}{Environment.NewLine}{WhatThePlayerSees()}");
    }

    public void AssertPlayerFilesUntouched(string after)
    {
        var now = TreeSnapshot.Capture((Oracle.SaveRoot, Sandbox.LocalAppData));
        var differences = new List<string>();
        foreach (var (key, original) in PlayerFiles.Files)
        {
            var have = now.Find(key);
            if (have is null) differences.Add($"deleted: {key}");
            else if (!have.SameBytes(original.Bytes)) differences.Add($"overwritten: {key} was {original}, is now {have}");
        }
        if (differences.Count > 0)
            Assert.Fail($"The player's own saves or settings were changed by {after}:{Environment.NewLine}{TreeSnapshot.Format(differences)}");
    }

    /// <summary>
    /// Checks one imported mod against the archive it came from: every file the game can use lies where the game looks
    /// for it with the bytes from the archive, and nothing else from the archive is anywhere in the game or save folders.
    /// </summary>
    /// <param name="selected">Which installable entries the player chose; null means all of them.</param>
    public void AssertInstalledWhereTheGameLooks(ModPackage mod, string archiveKey, Func<ArchiveEntry, bool>? selected = null, string? character = null, Ue4ssLayout layout = Ue4ssLayout.New)
    {
        var tree = Snapshot();
        var problems = new List<string>();
        var pakRoot = $"{Oracle.GameRoot}/{GameFolders.ManagedPaks}/";
        foreach (var entry in Sandbox.Archive(archiveKey).Entries)
        {
            var copies = tree.WithContent(entry.Data).ToList();
            // Settings beside a UE4SS go with the mod: exactly to where the UE4SS that is used reads them. The rest of that UE4SS stays out.
            if (entry.FileName == "UE4SS-settings.ini" && Sandbox.Archive(archiveKey).Entries.Any(e => e.Path == entry.Path[..^entry.FileName.Length] + "UE4SS.dll"))
            {
                var place = $"{Oracle.GameRoot}/{Ue4ssPaths.Root(layout)}/UE4SS-settings.ini";
                if (copies.Count != 1 || copies[0].Key != place) problems.Add($"{entry.Path} should be once, at {place}; found at: {string.Join(", ", copies.Select(c => c.Key).DefaultIfEmpty("nowhere"))}");
                continue;
            }
            if (entry.Place == Place.NotInstalled || selected?.Invoke(entry) == false)
            {
                problems.AddRange(copies.Select(copy => $"{entry.Path} must not be installed, but its content is at {copy.Key}"));
                continue;
            }
            if (entry.Place == Place.ManagedPak)
            {
                bool InOwnFolder(FileImage copy)
                {
                    if (!copy.Key.StartsWith(pakRoot, StringComparison.OrdinalIgnoreCase)) return false;
                    var below = copy.Key[pakRoot.Length..];
                    var slash = below.IndexOf('/');
                    return slash > 0 && Oracle.IsOrderedFolderOf(below[..slash], mod.FolderName) && below.EndsWith("/" + entry.FileName, StringComparison.Ordinal);
                }
                if (copies.Count != 1 || !InOwnFolder(copies[0]))
                    problems.Add($"{entry.Path} should be once in {GameFolders.ManagedPaks}/<4 digits>-{mod.FolderName}/ under its own name; found at: {string.Join(", ", copies.Select(c => c.Key).DefaultIfEmpty("nowhere"))}");
                continue;
            }
            var key = Oracle.KeyOf(entry.Place == Place.GameFile ? TargetRoot.Game : TargetRoot.LocalAppData, entry.Target!.Replace("{character}", character ?? "{character}"));
            if (entry.Kind == FileKind.Ue4ssMod) key = key.Replace(Ue4ssPaths.ModsRoot(Ue4ssLayout.New) + "/", Ue4ssPaths.ModsRoot(layout) + "/");
            var have = tree.Find(key);
            if (have is null) problems.Add($"{entry.Path} should be at {key}; found at: {string.Join(", ", copies.Select(c => c.Key).DefaultIfEmpty("nowhere"))}");
            else if (!have.SameBytes(entry.Data)) problems.Add($"{key} should hold {entry.Path} from the archive but holds {have}");
            problems.AddRange(copies.Where(copy => !copy.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Select(copy => $"{entry.Path} was also written to {copy.Key}"));
        }
        if (problems.Count > 0)
            Assert.Fail($"\"{mod.Name}\" ({archiveKey}) is not installed where the game looks for it:{Environment.NewLine}{TreeSnapshot.Format(problems)}");
    }

    /// <summary>The final checks of every scenario.</summary>
    public void AssertNothingElseWasTouched()
    {
        AssertPlayerFilesUntouched("this scenario");
        var outside = SnapshotOutside().DifferencesFrom(_outsideAtStart);
        if (outside.Count > 0)
            Assert.Fail($"Something was written outside the sandbox, into {Outer}:{Environment.NewLine}{TreeSnapshot.Format(outside)}");
        var downloads = TreeSnapshot.Capture(("downloads", Sandbox.Downloads)).DifferencesFrom(_downloadsAtStart);
        if (downloads.Count > 0)
            Assert.Fail($"The player's downloaded archives were changed:{Environment.NewLine}{TreeSnapshot.Format(downloads)}");
    }

    public string WhatThePlayerSees() =>
        $"The manager says: {State.PendingChanges} pending, {State.Preview.Drifted.Count} drifted, not applied: [{string.Join(", ", State.Mods.Where(r => !r.Applied).Select(r => r.Mod.Name))}], " +
        $"notices: [{string.Join(" | ", State.Notices)}], findings: [{string.Join(" | ", State.Environment.Findings.Select(f => f.Message))}]";

    public string DescribeSteps(DeploymentPreview preview) =>
        $"{preview.Steps.Count} pending step(s): " + string.Join("; ", preview.Steps.Take(12).Select(s => $"{s.Action} {s.Target.RelativePath}")) +
        (preview.Drifted.Count > 0 ? $" | drifted: {string.Join("; ", preview.Drifted.Take(12).Select(d => $"{d.Kind} {d.Target.RelativePath}"))}" : "");

    // ---- plumbing -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Waits until the manager's state shows what the last call should have produced. A call normally has updated the
    /// state when it returns; the short grace period only covers a state that is published a moment later.
    /// </summary>
    public async Task StateShowsAsync(Func<ManagerState, bool> expectation, string what, Func<ManagerState, string>? describe = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (true)
        {
            var state = Manager.State;
            if (state is not null && expectation(state)) return;
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"The manager's state does not show {what}." + (state is not null && describe is not null ? " " + describe(state) : ""));
            await Task.Delay(20, Ct);
        }
    }

    public static async Task<T> Within<T>(Task<T> task, string what, int seconds = 60)
    {
        try
        {
            return await task.WaitAsync(TimeSpan.FromSeconds(seconds), Ct);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"{what} did not finish within {seconds} seconds.");
        }
    }

    public static async Task Within(Task task, string what, int seconds = 60)
    {
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(seconds), Ct);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"{what} did not finish within {seconds} seconds.");
        }
    }

    private TreeSnapshot SnapshotOutside() => TreeSnapshot.CaptureWithout(Path.Combine(Outer, Path.GetFileName(Sandbox.Root)), ("outside", Outer));

    public async ValueTask DisposeAsync()
    {
        try
        {
            await CloseAppAsync();
        }
        finally
        {
            if (!TestRun.KeepFiles) FileTools.DeleteTree(Outer);
        }
    }
}
