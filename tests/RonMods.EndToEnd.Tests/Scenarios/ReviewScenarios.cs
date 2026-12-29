using System.Diagnostics;

namespace RonMods.EndToEnd.Tests;

/// <summary>What an outside review found, played through with the real modules.</summary>
public sealed class ReviewScenarios(ITestOutputHelper output)
{
    [Fact(DisplayName = "坏了的话：解压后进文件夹选 pak 导入，就认不出是 Nexus 上的哪个 mod")]
    public async Task Files_picked_inside_an_unpacked_download_are_recognised_by_the_folder()
    {
        await using var world = await World.CreateAsync();
        var builder = new ModArchiveCatalog.Builder("inside", 4);
        string Put(string folder, string file)
        {
            var path = Path.Combine(world.Sandbox.Root, "unpacked", folder, file);
            FileTools.Write(path, builder.Pak(file, ModArchiveCatalog.RootMount, ["ReadyOrNot/Content/X/" + file.Length + ".uasset"]).Data);
            return path;
        }
        async Task<ModPackage> Import(params string[] paths)
        {
            await using var session = await world.Manager.BeginImportAsync(paths, World.Ct);
            return await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replaceModId: null, null, World.Ct);
        }
        var folder = "No Bleed and Breath Heal 6848 1.5 2026-12-04T15-16Z EFI1bKfFm";
        var heal = await Import(Put(folder, "pakchunk999-BreathRecover_P.pak"));
        Assert.Equal(("No Bleed and Breath Heal", 6848, "1.5"), (heal.Name, heal.Source.NexusModId, heal.Version));
        // An ordinary folder says nothing, and files from two folders have none in common.
        var plain = await Import(Put("武器包", "pakchunk999-CODSPEAR_P.pak"));
        Assert.Equal(("CODSPEAR", null), (plain.Name, plain.Source.NexusModId));
        Assert.Null((await Import(Put(folder, "pakchunk999-Other_P.pak"), Put("武器包", "pakchunk999-Third_P.pak"))).Source.NexusModId);
    }

    [Fact(DisplayName = "坏了的话：旧版导入的 mod 一直带着 Nexus 的长串编号，也查不了更新")]
    public async Task Mods_imported_before_the_new_download_names_were_understood_are_put_right()
    {
        await using var world = await World.CreateAsync();
        var builder = new ModArchiveCatalog.Builder("hud", 3);
        const string raw = "KFC HUD 9600 1 2026-12-07T14-37Z EFI1bKfQz";
        var mod = await world.ImportAsync(new ModArchive("hud", raw + ".zip", "", [builder.Pak("pakchunk999-KFC_HUD_P.pak", ModArchiveCatalog.RootMount, ["ReadyOrNot/Content/HUD/A.uasset"])]));
        Assert.Equal(("KFC HUD", 9600), (mod.Name, mod.Source.NexusModId));

        // As 0.3.0 left it.
        await world.Manager.LinkNexusAsync(mod.Id, null, World.Ct);
        await world.Manager.RenameModAsync(mod.Id, raw);
        await world.CloseAppAsync();
        await world.StartAppAsync();
        var fixedUp = world.Row(mod).Mod;
        Assert.Equal(("KFC HUD", 9600, "1", mod.Source.Sha256), (fixedUp.Name, fixedUp.Source.NexusModId, fixedUp.Version, fixedUp.Source.Sha256));

        // A name and a link the player chose stay as they are.
        await world.Manager.LinkNexusAsync(mod.Id, null, World.Ct);
        await world.Manager.RenameModAsync(mod.Id, "我的 HUD");
        await world.CloseAppAsync();
        await world.StartAppAsync();
        Assert.Equal(("我的 HUD", null), (world.Row(mod).Mod.Name, world.Row(mod).Mod.Source.NexusModId));
    }

    [Fact(DisplayName = "坏了的话：游戏里的文件被换掉后直接点启动，没有给玩家看就把它覆盖了")]
    public async Task Launching_never_does_more_than_was_shown()
    {
        await using var world = await World.CreateAsync();
        var bank = await world.ImportAsync("gunsounds-a");
        await world.EnableAsync(bank);
        await world.ApplyAsync();
        var target = world.State.Mods[0].Mod.InstallFiles.First(f => f.Kind == FileKind.FmodBank).Target!;
        var file = world.Sandbox.GameFile(target.RelativePath);
        var mine = "Put there by the player."u8.ToArray();
        FileTools.Write(file, mine);

        var seen = world.State;
        await Assert.ThrowsAsync<PlanChangedException>(() => World.Within(world.Manager.ApplyAndLaunchAsync(seen, null, World.Ct), "ApplyAndLaunchAsync"));
        Assert.Equal(0, world.App.Locator.Launches);
        Assert.Equal(mine, File.ReadAllBytes(file));
        Assert.True(world.State.Preview.Drifted.Count > 0);

        await World.Within(world.Manager.ApplyAndLaunchAsync(world.State, null, World.Ct), "ApplyAndLaunchAsync");
        await World.Within(world.Manager.ApplyAndLaunchAsync(world.State, null, World.Ct), "ApplyAndLaunchAsync");
        Assert.Equal(2, world.App.Locator.Launches);
        world.AssertApplied("the second try");
        world.AssertSurvives(mine, "The file of the player");
    }

    [Theory(DisplayName = "坏了的话：开着两个管理器，第二个窗口启动游戏时把第一个刚装好的 UE4SS 拆掉")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_other_window_does_not_take_UE4SS_out(bool shown)
    {
        await using var world = await World.CreateAsync(scenario: "two-windows-" + shown);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        await world.EnableAsync(await world.ImportAsync("mixed"));
        await using var second = Composition.Compose(world.Sandbox, new SandboxPaths(world.Sandbox));
        await World.Within(second.Manager.StartAsync(World.Ct), "StartAsync of the second window");
        await world.ApplyAsync();
        var installed = world.Snapshot();

        var asked = 0;
        for (var i = 0; i < 3 && second.Locator.Launches == 0; i++)
        {
            try { await World.Within(shown ? second.Manager.ApplyAndLaunchAsync(second.Manager.State!, null, World.Ct) : second.Manager.ApplyAndLaunchAsync(null, World.Ct), "ApplyAndLaunchAsync of the second window"); }
            catch (PlanChangedException e) { asked++; output.WriteLine(e.Message); }
            world.AssertUnchangedSince(installed, "launching from the second window");
        }
        output.WriteLine($"asked again {asked} time(s)");
        Assert.Equal(1, second.Locator.Launches);
        Assert.True(asked <= 1);
    }

    [Fact(DisplayName = "坏了的话：上次安装被中断，游戏已经开着，打开管理器就改动正在运行的游戏")]
    public async Task An_interrupted_run_waits_until_the_game_is_closed()
    {
        await using var world = await World.CreateAsync();
        var big = await world.ImportAsync(FailureScenarios.BigArchive("running", 300));
        await world.EnableAsync(big);
        var voices = world.Sandbox.GameFile(GameFolders.VoiceMod);
        int Count() => Directory.Exists(voices) ? Directory.EnumerateFiles(voices, "line_*", SearchOption.AllDirectories).Count() : 0;
        await world.CloseAppAsync();
        await using (var child = await ChildProcess.StartAsync(world.Sandbox, "apply"))
        {
            child.Go();
            var clock = Stopwatch.StartNew();
            while (!child.HasExited && clock.Elapsed.TotalSeconds < 20 && Count() < 20) Thread.SpinWait(100);
            await child.KillAsync();
        }
        var crashed = world.Snapshot();
        if (Count() is 0 or >= 300) Assert.Skip("The run was not caught in the middle.");

        await using (var app = Composition.Compose(world.Sandbox, new SandboxPaths(world.Sandbox)))
        {
            app.Locator.GameRunning = true;
            var state = await World.Within(app.Manager.StartAsync(World.Ct), "StartAsync");
            if (state.Game is null)
            {
                await World.Within(app.Manager.SetGameFolderAsync(world.Sandbox.GameRoot), "SetGameFolderAsync");
                state = app.Manager.State!;
            }
            Assert.Contains(state.Notices, n => n.Contains("退出游戏") && n.Contains("刷新"));
            foreach (var write in new Func<Task>[] { () => app.Manager.RefreshAsync(World.Ct), () => app.Manager.ApplyAsync(state, null, World.Ct), () => app.Manager.RestoreAllAsync(null, World.Ct), () => app.Manager.RemoveModAsync(big.Id, World.Ct) })
            {
                try { await World.Within(write(), "a write while the game runs"); }
                catch (ManagerException e) { Assert.Contains("退出游戏", e.Message); }
                world.AssertUnchangedSince(crashed, "the game is running");
            }
            app.Locator.GameRunning = false;
            Assert.DoesNotContain((await World.Within(app.Manager.RefreshAsync(World.Ct), "RefreshAsync")).Notices, n => n.Contains("退出游戏"));
        }
        await world.StartAppAsync();
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：接回库盘后先勾选一个 mod，之后怎么刷新都不能导入")]
    public async Task A_library_drive_that_comes_back_works_again()
    {
        await using var world = await World.CreateAsync(new SandboxOptions { LibraryFolder = "DriveE/RonLibrary" });
        var mod = await world.ImportAsync("flashlight");
        await world.CloseAppAsync();
        var drive = Path.Combine(world.Sandbox.Root, "DriveE");
        Directory.Move(drive, drive + "-unplugged");
        File.WriteAllText(drive, "");
        await world.StartAppAsync();
        Assert.NotNull(world.State.RestoreWarning);
        File.Delete(drive);
        Directory.Move(drive + "-unplugged", drive);

        await world.EnableAsync(mod);
        Assert.Null((await world.Manager.RefreshAsync(World.Ct)).RestoreWarning);
        await world.EnableAsync(await world.ImportAsync("vest"));
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：分组导入取消时，删掉了另一个窗口刚改过的 mod")]
    public async Task Undoing_an_import_spares_what_another_window_changed()
    {
        await using var mine = await World.CreateAsync(scenario: "undo-mine");
        await using var friends = await World.CreateAsync(scenario: "undo-friend");
        ModPackage[] mods = [await mine.ImportAsync("flashlight"), await mine.ImportAsync("vest"), await mine.ImportAsync("menu")];
        foreach (var mod in mods) await mine.Manager.SetNotesAsync(mod.Id, "note");
        var group = await mine.Manager.CreateGroupAsync("P", [.. mods.Select(m => m.Id)]);
        var pack = Path.Combine(friends.Sandbox.Root, "P.ronpack");
        await mine.Manager.ExportGroupAsync(group.Id, pack, null, World.Ct, withNotes: true);

        var preview = await friends.Manager.ReadPackAsync(pack, World.Ct);
        await using var second = Composition.Compose(friends.Sandbox, new SandboxPaths(friends.Sandbox));
        using var cancel = new CancellationTokenSource();
        var third = preview.Contents.Mods.Take(2).Sum(m => m.Files.Sum(f => f.Size));
        var done = false;
        var progress = new Immediate(p =>
        {
            if (done || p.Done < third) return;
            done = true;
            // The other window opens now and sees the two mods that are already in the library.
            Task.Run(async () =>
            {
                var state = await second.Manager.StartAsync(CancellationToken.None);
                await second.Manager.RenameModAsync(state.Mods[0].Mod.Id, "Mine now");
            }).GetAwaiter().GetResult();
            cancel.Cancel();
        });
        await Assert.ThrowsAnyAsync<Exception>(() => World.Within(friends.Manager.ImportPackAsync(preview, "P", true, true, progress, cancel.Token), "ImportPackAsync"));
        Assert.True(done);
        await friends.RestartAppAsync();
        Assert.Equal("Mine now", Assert.Single(friends.State.Mods).Mod.Name);
        await friends.EnableAsync(friends.State.Mods[0].Mod);
        await friends.ApplyAsync();
        await friends.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：换了一块同盘符的硬盘，删除列表里的 mod 时删掉了另一个库里的同名 mod")]
    public async Task Another_library_in_the_same_place_is_left_alone_until_it_is_chosen()
    {
        await using var mine = await World.CreateAsync(scenario: "library-mine");
        await using var other = await World.CreateAsync(scenario: "library-other");
        var mod = await mine.ImportAsync("flashlight");
        await other.ImportAsync("flashlight");
        await other.ImportAsync("vest");
        await other.CloseAppAsync();
        // Windows does not let a folder go in which the app has a file open, so there the swap happens while it is closed.
        if (OperatingSystem.IsWindows()) await mine.CloseAppAsync();
        Directory.Move(mine.Sandbox.LibraryRoot, mine.Sandbox.LibraryRoot + "-unplugged");
        Directory.Move(other.Sandbox.LibraryRoot, mine.Sandbox.LibraryRoot);
        if (OperatingSystem.IsWindows()) await mine.StartAppAsync();
        TreeSnapshot Library() => TreeSnapshot.Capture(("library", mine.Sandbox.LibraryRoot));
        var before = Library();

        await Assert.ThrowsAsync<ManagerException>(() => mine.Manager.RemoveModAsync(mod.Id, World.Ct));
        Assert.True((await mine.Manager.RefreshAsync(World.Ct)).OtherLibraryFound);
        await Assert.ThrowsAsync<ManagerException>(() => mine.Manager.RemoveModAsync(mod.Id, World.Ct));
        Assert.Empty(Library().DifferencesFrom(before));

        await mine.Manager.AdoptLibraryAsync();
        output.WriteLine(mine.WhatThePlayerSees());
        Assert.False(mine.State.OtherLibraryFound);
        Assert.Null(mine.State.RestoreWarning);
        Assert.Equal(2, mine.State.Mods.Count(r => r.Mod.InstallFiles.Any()));
        await mine.EnableAsync([.. mine.State.Mods.Where(r => r.Mod.InstallFiles.Any()).Select(r => r.Mod)]);
        await mine.ApplyAsync();
        await mine.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：游戏已经有这张地图的缓存，管理器没有装 mod 的那份，却显示已应用")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_skipped_map_cache_is_not_shown_as_applied(bool onlyCache)
    {
        await using var world = await World.CreateAsync(scenario: "skipped-cache-" + onlyCache);
        var map = world.Sandbox.Archive("map");
        var cache = map.Entries.First(e => e.Kind == FileKind.WorldGenSave && e.Place == Place.SaveFile);
        var file = world.Sandbox.SaveFile(cache.Target!);
        var own = "The cache the game made."u8.ToArray();
        FileTools.Write(file, own);
        var mod = await world.ImportAsync(onlyCache ? map with { Entries = [cache] } : map);
        await world.EnableAsync(mod);
        for (var i = 0; i < 2; i++) await World.Within(world.Manager.ApplyAndLaunchAsync(world.State, null, World.Ct), "ApplyAndLaunchAsync");
        Assert.Equal(own, File.ReadAllBytes(file));
        Assert.Contains(world.State.Preview.Skipped, s => s.ModId == mod.Id);
        Assert.False(world.State.Preview.NeedsApply);
        Assert.Equal(onlyCache ? BlockReason.NothingToInstall : null, world.Row(mod).Blocked?.Reason);
        Assert.Equal(!onlyCache, world.Row(mod).Applied);
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        Assert.Equal(own, File.ReadAllBytes(file));
    }

    private sealed class Immediate(Action<OperationProgress> action) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => action(value);
    }
}
