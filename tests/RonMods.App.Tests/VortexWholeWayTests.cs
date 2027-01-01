using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.EndToEnd.Tests;
using RonMods.Library;
using RonMods.Paks;

namespace RonMods.App.Tests;

/// <summary>
/// From a game that Vortex manages to one that Mirrorgun manages, with the real program and real files: migrate, purge in
/// Vortex, enable, apply. The game has to play exactly what it played before.
/// </summary>
public sealed class VortexWholeWayTests : IDisposable
{
    private sealed class Paths(GameSandbox sandbox) : IAppPaths
    {
        public string DataRoot => sandbox.DataRoot;
        public string GameLocalAppData => sandbox.LocalAppData;
        public string OnlyInside => sandbox.Root;
        public string DefaultLibraryRoot(string? gameRoot) => sandbox.LibraryRoot;
    }

    private const string Sounds = "Tactical Audio Overhaul-4477-1-2-1792500000";
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory();
    private readonly GameSandbox _sandbox;
    private readonly string _staging, _vortex;
    private readonly List<ModStore> _open = [];

    public VortexWholeWayTests()
    {
        var root = OperatingSystem.IsMacOS() ? "/private" + _temp.FullName : _temp.FullName;
        _sandbox = GameSandbox.Create(Path.Combine(root, "sandbox"), new SandboxOptions { WriteArchives = false });
        _vortex = Path.Combine(root, "vortex");
        _staging = Path.Combine(_vortex, "readyornot", "mods");
        // The player's own, not from Vortex: without it script mods are not installed.
        foreach (var (path, bytes) in ScriptArchives.LoaderFiles("test", Ue4ssLayout.New)) FileTools.Write(_sandbox.GameFile(ScriptArchives.Win64 + path), bytes);
    }

    public void Dispose()
    {
        CloseStores();
        FileTools.DeleteTree(_temp.FullName);
    }

    /// <summary>The library stays locked for as long as the program is open, and Windows deletes no file that is open.</summary>
    private void CloseStores()
    {
        foreach (var store in _open) store.Dispose();
        _open.Clear();
    }

    public static TheoryData<string> Methods => [.. VortexDeployer.Methods];

    /// <summary>What the game reads: every file but paks at its place, and the paks from the weakest to the strongest.</summary>
    private static (SortedDictionary<string, string> Files, string[] Paks) Played(TreeSnapshot tree, TreeSnapshot vanilla)
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var paks = new List<MountedPak>();
        foreach (var (key, file) in tree.Files)
        {
            var name = key[(key.LastIndexOf('/') + 1)..];
            if (vanilla.Files.TryGetValue(key, out var stock) && stock.SameBytes(file.Bytes)) continue;
            if (name.Contains("vortex", StringComparison.OrdinalIgnoreCase)) continue;
            // Vortex deploys whatever is in the package; the game does not read these.
            if (file.Label.EndsWith("(must not be installed)", StringComparison.Ordinal)) continue;
            if (name.EndsWith(".pak", StringComparison.Ordinal) && !key.Contains("/LogicMods/", StringComparison.Ordinal))
                paks.Add(new(null, file.Label, key.StartsWith("game/", StringComparison.Ordinal) ? key[5..] : "ReadyOrNot/" + key[5..], new PakInfo(key, PakReadStatus.Ok, 11, "", [], null)));
            else files[key] = file.Label;
        }
        return (files, [.. new PakPriority().Sort(paks).Select(p => p.DisplayName)]);
    }

    private TreeSnapshot Look() => TreeSnapshot.Capture(("game", _sandbox.GameRoot), ("save", _sandbox.LocalAppData));
    private TreeSnapshot LookAtVortex() => TreeSnapshot.Capture(("staging", _staging));

    /// <summary>The way Vortex unpacks a download: into a folder with its name.</summary>
    private (string, string) Stage(string key, string prefix, Func<ArchiveEntry, string?> place)
    {
        var archive = ModArchiveCatalog.Build(_sandbox.Seed, _sandbox.Root).Single(a => a.Key == key);
        var name = Path.GetFileNameWithoutExtension(archive.FileName);
        FileTools.Write(Path.Combine(_vortex, "downloads", "readyornot", archive.FileName), archive.ToZip());
        foreach (var entry in archive.Entries)
            if (place(entry) is { } path) FileTools.Write(Path.Combine(_staging, name, path), entry.Data, new DateTime(2026, 11, 2, 9, 30, 0, 700, DateTimeKind.Utc));
        return (name, prefix.Length > 0 ? prefix + "-" + name : "");
    }

    private VortexDeployer Vortex(string method)
    {
        static string? Paks(ArchiveEntry e) => e.Kind == FileKind.Pak ? e.FileName : null;
        static string? InGame(ArchiveEntry e) => e.Place == Place.GameFile ? e.Target : null;
        return new(method, _staging,
        [
            // The prefixes are the load order, and not the order of the names. The third has no _P: weakest of these in the game.
            new("ue4-sortable-modtype", _sandbox.GameFile(GameFolders.ManagedPaks),
                Stage("hud-b", "AAC", Paks), Stage("flashlight", "AAB", Paks), Stage("hud-c", "AAD", Paks), Stage("hud-a", "AAA", Paks)),
            new("", _sandbox.GameRoot,
                Stage("gunsounds-a", "", InGame), Stage("gunsounds-b", "", InGame), Stage("intro", "", InGame)),
            new("ron-voice", _sandbox.GameFile(GameFolders.VoiceMod), Stage("voice-judge", "", e => e.Path.StartsWith("VO_MOD/", StringComparison.Ordinal) ? e.Path[7..] : null)),
            new("ron-scripts", _sandbox.GameFile(Ue4ssPaths.ModsRoot(Ue4ssLayout.New)), Stage("scripts", "", e => e.Path)),
            // The game reads these before all others, so they lose against every other pak.
            new("ron-saved", _sandbox.SaveFile("Saved/Paks"), Stage("nightvision", "ZZZ", Paks)),
        ]);
    }

    private async Task<(MainViewModel Model, IModManager Manager, FakeShell Shell)> OpenAsync()
    {
        var paths = new Paths(_sandbox);
        using (var store = new ModStore(paths))
        {
            store.Load();
            store.SaveSettings(store.Settings with { GameRoot = _sandbox.GameRoot });
        }
        var shell = new FakeShell();
        CloseStores();
        _open.Add(new ModStore(paths));
        var manager = Composition.CreateManager(paths, store: _open[^1]);
        var model = new MainViewModel(manager, shell) { VortexFolders = [_vortex] };
        await model.StartAsync();
        Assert.Equal(_sandbox.GameRoot, model.State!.Game!.RootPath, ignoreCase: OperatingSystem.IsWindows());
        return (model, manager, shell);
    }

    [Theory]
    [MemberData(nameof(Methods))]
    public Task The_game_plays_the_same_after_the_move(string method) => Headless.Run(async () =>
    {
        var vanilla = Look();
        var vortex = Vortex(method);
        var staged = LookAtVortex();
        vortex.Deploy();
        var deployed = Look();
        var before = Played(deployed, vanilla);
        Assert.Equal(6, before.Paks.Length);
        Assert.Contains("game/ReadyOrNot/Content/FMOD/Desktop/Weapons.bank", before.Files.Keys);

        var (model, manager, shell) = await OpenAsync();
        using var _ = model;
        shell.Vortex = InUse;
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        // The first sound mod is covered completely by the second and was never in the game.
        Assert.Equal(9, model.State!.Mods.Count);
        Assert.DoesNotContain(model.State.Mods, m => m.Enabled);
        Assert.Empty(Look().DifferencesFrom(deployed, compareTimes: true));

        vortex.Purge();
        Assert.Equal([], Look().DifferencesFrom(vanilla, compareFolders: false));
        Assert.Equal([], LookAtVortex().Where(IsMod).DifferencesFrom(staged));

        Assert.True(model.IsVortexLocked);
        await model.LookForPurgeAsync();
        Assert.False(model.IsVortexLocked);
        Assert.DoesNotContain(model.State.Environment.Findings, f => f.Kind == EnvironmentFindingKind.VortexManaged);
        await Arrange(manager);
        await Enable(manager, model);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        var after = Played(Look(), vanilla);
        Assert.Equal([], before.Files.Except(after.Files).Select(f => $"missing {f.Key}: {f.Value}"));
        Assert.Equal([], after.Files.Except(before.Files).Select(f => $"extra {f.Key}: {f.Value}"));
        Assert.Equal(string.Join('\n', before.Paks), string.Join('\n', after.Paks));

        await model.RestoreAllCommand.ExecuteAsync(null);
        Assert.Equal([], Look().DifferencesFrom(vanilla, compareFolders: false));
    });

    /// <summary>Against the advice. Neither the folder of Vortex nor what is kept of the original game may suffer from it.</summary>
    [Theory]
    [MemberData(nameof(Methods))]
    public Task Applying_before_the_purge_does_no_lasting_harm(string method) => Headless.Run(async () =>
    {
        var vanilla = Look();
        var vortex = Vortex(method);
        var staged = LookAtVortex();
        vortex.Deploy();
        var deployed = Look();
        var stagedThen = LookAtVortex();
        var (model, manager, shell) = await OpenAsync();
        using var _ = model;
        shell.Vortex = InUse;
        await model.MigrateVortexCommand.ExecuteAsync(null);
        await Enable(manager, model);
        // Locked, whatever way is tried.
        Assert.True(model.HasPending || method.StartsWith("symlink", StringComparison.Ordinal));
        Assert.False(model.ApplyCommand.CanExecute(null));
        Assert.False(model.ReviewPendingCommand.CanExecute(null));
        if (model.HasPending)
        {
            await model.LaunchCommand.ExecuteAsync(null);
            Assert.Contains("Vortex", Assert.Single(shell.Errors).Message);
            shell.Errors.Clear();
        }
        await model.LookForPurgeAsync();
        Assert.True(model.IsVortexLocked);
        Assert.Equal([], Look().DifferencesFrom(deployed));

        await model.IgnoreVortexCommand.ExecuteAsync(null);
        Assert.False(model.IsVortexLocked);
        // Nothing is written through a link.
        var links = method.StartsWith("symlink", StringComparison.Ordinal);
        // The files of Vortex stayed, and nobody knows them any more: they are asked about like those put in by hand.
        Assert.Equal(!links, model.AsksForHandPlaced);
        if (!links)
        {
            Assert.False(model.ApplyCommand.CanExecute(null));
            shell.ConfirmsReset = false;
            await model.DeclineHandPlacedCommand.ExecuteAsync(null);
            Assert.False(model.IsLocked);
        }
        Assert.Equal(!links, model.ApplyCommand.CanExecute(null));
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        if (links) Assert.Equal([], Look().DifferencesFrom(deployed));
        Assert.Equal([], LookAtVortex().DifferencesFrom(stagedThen));

        vortex.Purge();
        Assert.Equal([], LookAtVortex().Where(IsMod).DifferencesFrom(staged));
        await model.RefreshCommand.ExecuteAsync(null);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.All(model.State!.Mods, m => Assert.True(m.Applied, m.Mod.Name));
        Assert.False(model.State.Preview.NeedsApply);

        await model.RestoreAllCommand.ExecuteAsync(null);
        Assert.Equal([], Look().DifferencesFrom(vanilla, compareFolders: false));
    });

    [Fact]
    public Task The_lock_stays_open_until_Vortex_deploys_again() => Headless.Run(async () =>
    {
        var vortex = Vortex("hardlink_activator");
        vortex.Deploy();
        var (model, _, shell) = await OpenAsync();
        using (model)
        {
            Assert.True(model.IsVortexLocked);
            Assert.DoesNotContain(model.Notices, n => n.Text.Contains("Vortex", StringComparison.Ordinal));
            shell.Confirm = false;
            await model.IgnoreVortexCommand.ExecuteAsync(null);
            Assert.True(model.IsVortexLocked);
            shell.Confirm = true;
            await model.IgnoreVortexCommand.ExecuteAsync(null);
            Assert.False(model.IsVortexLocked);
            Assert.Contains(model.Notices, n => n.Text.Contains("Vortex", StringComparison.Ordinal));
        }
        (model, _, _) = await OpenAsync();
        using (model)
        {
            Assert.False(model.IsVortexLocked);
            vortex.Purge();
            vortex.Deploy();
            await model.RefreshCommand.ExecuteAsync(null);
            Assert.True(model.IsVortexLocked);
        }
    });

    /// <summary>What tools/try-out/步骤.txt says about the scene with Vortex, looked at like Mirrorgun-sandbox.exe does.</summary>
    [Fact]
    public Task The_scene_to_try_it_by_hand_shows_what_its_steps_say() => Headless.Run(async () =>
    {
        var scenes = Path.Combine(_sandbox.Root, "scenes");
        Assert.Equal(0, TryOut.Run([TryOut.Switch, scenes]));
        var scene = Path.Combine(scenes, "2-Vortex和手动放的");
        var sandbox = GameSandbox.Open(scene);
        var paths = new Paths(sandbox);
        using (var store = new ModStore(paths))
        {
            store.Load();
            store.SaveSettings(store.Settings with { GameRoot = sandbox.GameRoot });
        }
        CloseStores();
        _open.Add(new ModStore(paths));
        var (manager, shell) = (Composition.CreateManager(paths, store: _open[^1]), new FakeShell { Vortex = InUse });
        using var model = new MainViewModel(manager, shell) { VortexFolders = [Path.Combine(scene, "AppData", "Vortex")], VortexOnlyInside = scene };
        await model.StartAsync();
        Assert.Equal(sandbox.GameRoot, model.State!.Game!.RootPath, ignoreCase: OperatingSystem.IsWindows());
        Assert.True(model.IsVortexLocked);
        await model.MigrateVortexCommand.ExecuteAsync(null);
        var found = Assert.Single(shell.VortexWindows);
        Assert.Equal(Path.GetFullPath(Path.Combine(scene, "D盘", "Vortex下载", "readyornot")), found.Folder);
        Assert.Equal((4, 3), (found.Archives.Count, found.Archives.Count(a => a.InUse)));
        Assert.Empty(found.WithoutArchive);
        Assert.Empty(shell.Errors);
        Assert.Equal(3, model.State.Mods.Count);
        shell.Vortex = all => [.. all.Archives.Select(a => a.Path)];
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(4, model.State.Mods.Count);
        Assert.Contains("3 个没有导入", Assert.Single(shell.Errors).Title);
    });

    private static IReadOnlyList<string> InUse(VortexDownloads found) => [.. found.Archives.Where(a => a.InUse).Select(a => a.Path)];

    /// <summary>The order is the player's to set. Here as it was: the last one wins, and "_P" and the folder count before the prefix.</summary>
    private static async Task Arrange(IModManager manager)
    {
        string[] order = ["Minimal HUD", "NVG Rework", "Tactical HUD", "Better Flashlight", "Clean HUD"];
        var mods = manager.State!.Mods.Select(m => m.Mod).ToList();
        Assert.All(order, n => Assert.Contains(mods, m => m.Name == n));
        await manager.SetOrderAsync([.. mods.OrderBy(m => Array.IndexOf(order, m.Name)).Select(m => m.Id)]);
    }

    private static bool IsMod(string key) => !key.EndsWith("__vortex_staging_folder", StringComparison.Ordinal) && !key.Contains("vortex.deployment", StringComparison.Ordinal);

    private static async Task Enable(IModManager manager, MainViewModel model)
    {
        await manager.SetEnabledAsync([.. manager.State!.Mods.Select(m => m.Mod.Id)], true);
        await Headless.WaitFor(() => model.State!.Mods.All(m => m.Enabled), "the enabled mods");
    }
}
