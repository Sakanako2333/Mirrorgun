using System.Reflection;

namespace RonMods.EndToEnd.Tests;

public sealed class LibraryScenarios
{
    [Theory(DisplayName = "坏了的话：升级后 mod 库自动搬到程序旁边，装好的 mod 要重新应用，或原文件放不回去")]
    [InlineData(false), InlineData(true)]
    public async Task The_library_moves_to_the_program_while_mods_are_installed(bool shared)
    {
        await using var world = await World.CreateAsync(scenario: $"move-library-{shared}");
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mods = new[] { await world.ImportAsync("flashlight", InstallScenarios.AllOptions), await world.ImportAsync("gunsounds-a"), await world.ImportAsync("mixed") };
        await world.EnableAsync(mods);
        await world.ApplyAsync();
        var before = world.Snapshot();
        await world.CloseAppAsync();
        if (shared) SharedPaks.Make(world.Sandbox);

        world.ProgramFolder = Path.Combine(world.Sandbox.Root, "Mirrorgun");
        Directory.CreateDirectory(world.ProgramFolder);
        // Not while the game runs: a mod file could be in use.
        await world.OpenAppAsync();
        Assert.True(TestRun.SamePath(Path.Combine(world.ProgramFolder, "Library"), world.State.LibraryRoot), world.State.LibraryRoot);
        Assert.Contains(world.State.Notices, n => n.Contains("已经搬到程序旁边"));
        Assert.Null(world.State.LibraryMove);
        // A pak that 1.2.0 shared with the library waits for its own copy, as it did before the move.
        if (shared) Assert.All(world.State.Preview.Steps, s => Assert.Equal(DeployAction.Update, s.Action));
        else Assert.All(world.State.Mods, m => Assert.True(m.Applied));
        Assert.Equal(shared, world.State.Preview.NeedsApply);
        world.AssertUnchangedSince(before, "moving the library");
        Assert.False(Directory.Exists(world.Sandbox.LibraryRoot));

        // The next start has nothing to say about it, and the originals come back from the new place.
        await world.RestartAppAsync();
        Assert.DoesNotContain(world.State.Notices, n => n.Contains("程序旁边"));
        await world.DisableAsync(mods[0]);
        await world.Manager.ApplyAsync(null, World.Ct);
        Assert.False(world.State.Preview.NeedsApply);
        await world.Manager.RestoreAllAsync(null, World.Ct);
        world.AssertPristine("after restoring with the moved library");
    }

    [Fact(DisplayName = "坏了的话：把装着 mod 的真实记录复制进测试包，测试包用不了，或动了真实的游戏和 mod 库")]
    public async Task A_build_to_try_things_with_works_on_copied_records()
    {
        await using var real = await World.CreateAsync(scenario: "real-records");
        var mods = new[] { await real.ImportAsync("flashlight", InstallScenarios.AllOptions), await real.ImportAsync("gunsounds-a") };
        await real.EnableAsync(mods);
        await real.ApplyAsync();
        var before = real.Snapshot();
        await real.CloseAppAsync();

        await using var trying = await World.CreateAsync(start: false, scenario: "copied-records");
        CopyFolder(real.Sandbox.DataRoot, trying.Sandbox.DataRoot);
        CopyFolder(real.Sandbox.LibraryRoot, trying.Sandbox.LibraryRoot);
        var library = Directory.GetFiles(real.Sandbox.LibraryRoot, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
        trying.OnlyInside = trying.Sandbox.Root;
        trying.SteamKnows = [trying.Sandbox.GameRoot];
        await trying.OpenAppAsync();
        Assert.True(TestRun.SamePath(trying.Sandbox.GameRoot, trying.State.Game!.RootPath), trying.State.Game.RootPath);
        Assert.True(TestRun.SamePath(trying.Sandbox.LibraryRoot, trying.State.LibraryRoot), trying.State.LibraryRoot);
        Assert.Equal(mods.Select(m => m.Id).Order(), trying.State.Mods.Select(r => r.Mod.Id).Order());
        Assert.True(trying.State.Preview.NeedsApply);
        await trying.ApplyAsync();
        Assert.All(trying.State.Mods, m => Assert.True(m.Applied));
        await trying.RestoreAsync();

        real.AssertUnchangedSince(before, "trying something with a copy of the records");
        Assert.Equal(library, Directory.GetFiles(real.Sandbox.LibraryRoot, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>One more window, for a program folder on another drive: then the library is copied and the old one deleted.</summary>
    private static Composed Window(World world)
    {
        var window = Composition.Compose(world.Sandbox, new SandboxPaths(world.Sandbox, world.ProgramFolder));
        window.Store.GetType().GetProperty("AlwaysCopy", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window.Store, true);
        return window;
    }

    private sealed class AtFirstReport(Action act) : IProgress<OperationProgress>
    {
        private Action? _act = act;
        public void Report(OperationProgress value) => Interlocked.Exchange(ref _act, null)?.Invoke();
    }

    [Fact(DisplayName = "坏了的话：一个窗口在搬 mod 库，另一个窗口同时点“应用”，游戏原文件的备份跟着旧文件夹一起被删掉")]
    public async Task Nothing_is_applied_in_another_window_while_the_library_moves()
    {
        await using var world = await World.CreateAsync();
        await world.EnableAsync(await world.ImportAsync("flashlight", InstallScenarios.AllOptions), await world.ImportAsync("gunsounds-b"));
        await world.CloseAppAsync();
        world.ProgramFolder = Path.Combine(world.Sandbox.Root, "Mirrorgun");
        Directory.CreateDirectory(world.ProgramFolder);

        await using (var mover = Window(world))
        await using (var other = Window(world))
        {
            await World.Within(mover.Manager.StartAsync(World.Ct), "StartAsync of the window that moves");
            await World.Within(other.Manager.StartAsync(World.Ct), "StartAsync of the other window");
            Exception? refused = null;
            var during = new AtFirstReport(() => refused = Record.ExceptionAsync(() => other.Manager.ApplyAsync(null, World.Ct)).GetAwaiter().GetResult());
            await World.Within(mover.Manager.MoveLibraryAsync(during, World.Ct), "MoveLibraryAsync", 120);
            Assert.Contains("另一个管理器窗口", Assert.IsType<ManagerException>(refused).Message);
            world.AssertPristine("an apply that was refused because the library was moving");
            Assert.True(TestRun.SamePath(Path.Combine(world.ProgramFolder, "Library"), mover.Manager.State!.LibraryRoot), mover.Manager.State.LibraryRoot);
            Assert.False(Directory.Exists(world.Sandbox.LibraryRoot));

            // The other window finds the new place by itself.
            await World.Within(other.Manager.RefreshAsync(World.Ct), "RefreshAsync of the other window");
            Assert.True(TestRun.SamePath(mover.Manager.State.LibraryRoot, other.Manager.State!.LibraryRoot), other.Manager.State.LibraryRoot);
            await World.Within(other.Manager.ApplyAsync(null, World.Ct), "ApplyAsync of the other window", 120);
            Assert.NotEmpty(world.Snapshot().DifferencesFrom(world.Baseline));
            await World.Within(other.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync of the other window", 120);
        }
        world.AssertPristine("applying and restoring after the move");
    }

    [Fact(DisplayName = "坏了的话：mod 库在一个窗口里搬走以后，另一个还开着的窗口点还原，原文件放不回去")]
    public async Task A_window_that_does_not_know_about_the_move_restores_nothing()
    {
        await using var world = await World.CreateAsync();
        await InstallMix(world);
        await world.CloseAppAsync();
        world.ProgramFolder = Path.Combine(world.Sandbox.Root, "Mirrorgun");
        Directory.CreateDirectory(world.ProgramFolder);

        await using (var mover = Window(world))
        await using (var other = Window(world))
        {
            await World.Within(mover.Manager.StartAsync(World.Ct), "StartAsync of the window that moves");
            await World.Within(other.Manager.StartAsync(World.Ct), "StartAsync of the other window");
            await World.Within(mover.Manager.MoveLibraryAsync(null, World.Ct), "MoveLibraryAsync", 120);
            var installed = world.Snapshot();
            var refused = await Assert.ThrowsAsync<ManagerException>(() => World.Within(other.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync before the refresh", 120));
            Assert.Contains("Mod 库搬到了别的位置", refused.Message);
            world.AssertUnchangedSince(installed, "a refused restore");
            await World.Within(other.Manager.RefreshAsync(World.Ct), "RefreshAsync of the other window");
            await World.Within(other.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync after the refresh", 120);
        }
        world.AssertPristine("restoring after the move");
    }

    private sealed class ProgramDied() : Exception("the program died");

    /// <summary>A move to another drive that ends when the copy is complete, but the settings do not name it yet.</summary>
    private static async Task DieWhileMoving(World world)
    {
        await using var mover = Window(world);
        await World.Within(mover.Manager.StartAsync(World.Ct), "StartAsync of the window that moves");
        Action<string> fault = step => { if (step == "move:moved") throw new ProgramDied(); };
        mover.Store.GetType().GetProperty("Fault", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(mover.Store, fault);
        await Assert.ThrowsAsync<ManagerException>(() => World.Within(mover.Manager.MoveLibraryAsync(null, World.Ct), "MoveLibraryAsync", 120));
        Assert.True(File.Exists(Path.Combine(world.ProgramFolder!, "Library", "ronmods-library.json")));
        Assert.True(File.Exists(Path.Combine(world.Sandbox.DataRoot, "library-move.json")));
    }

    [Fact(DisplayName = "坏了的话：搬 mod 库时程序意外退出，另一个窗口随后备份的游戏原文件在下次打开时被删掉")]
    public async Task Originals_from_after_an_interrupted_move_are_kept()
    {
        await using var world = await World.CreateAsync();
        await world.EnableAsync(await world.ImportAsync("gunsounds-b"));
        await world.CloseAppAsync();
        world.ProgramFolder = Path.Combine(world.Sandbox.Root, "Mirrorgun");
        Directory.CreateDirectory(world.ProgramFolder);
        var beside = Path.Combine(world.ProgramFolder, "Library");

        await using (var other = Window(world))
        {
            await World.Within(other.Manager.StartAsync(World.Ct), "StartAsync of the other window");
            await DieWhileMoving(world);
            await World.Within(other.Manager.ApplyAsync(null, World.Ct), "ApplyAsync of the other window", 120);
            Assert.NotEmpty(world.Snapshot().DifferencesFrom(world.Baseline));
        }
        var installed = world.Snapshot();

        await using (var next = Window(world))
        {
            await World.Within(next.Manager.StartAsync(World.Ct), "StartAsync after the crash");
            Assert.True(TestRun.SamePath(world.Sandbox.LibraryRoot, next.Manager.State!.LibraryRoot), next.Manager.State.LibraryRoot);
            Assert.False(Directory.Exists(beside));
            Assert.False(next.Manager.State.Preview.NeedsApply, world.DescribeSteps(next.Manager.State.Preview));
            world.AssertUnchangedSince(installed, "the start after an interrupted move");
            await World.Within(next.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync after the crash", 120);
            world.AssertPristine("restoring after an interrupted move");

            await World.Within(next.Manager.MoveLibraryAsync(null, World.Ct), "MoveLibraryAsync once more", 120);
            Assert.True(TestRun.SamePath(beside, next.Manager.State.LibraryRoot), next.Manager.State.LibraryRoot);
            Assert.False(Directory.Exists(world.Sandbox.LibraryRoot));
            Assert.Single(next.Manager.State.Mods);
        }
    }

    [Fact(DisplayName = "坏了的话：上次搬 mod 库没有完成，另一个窗口正在改动游戏时打开管理器，记录和备份被同时改乱")]
    public async Task An_interrupted_move_is_not_settled_while_another_window_is_at_work()
    {
        await using var world = await World.CreateAsync();
        await InstallMix(world);
        await world.CloseAppAsync();
        world.ProgramFolder = Path.Combine(world.Sandbox.Root, "Mirrorgun");
        Directory.CreateDirectory(world.ProgramFolder);
        await DieWhileMoving(world);
        TreeSnapshot Own() => TreeSnapshot.Capture(("library", world.Sandbox.LibraryRoot), ("data", world.Sandbox.DataRoot), ("program", world.ProgramFolder));

        await using (var other = Window(world))
        await using (var next = Window(world))
        {
            var (own, installed) = (Own(), world.Snapshot());
            using (other.Engines.HoldGameFolders(World.Ct))
            {
                var refused = await Assert.ThrowsAsync<ManagerException>(() => World.Within(next.Manager.StartAsync(World.Ct), "StartAsync while another window is at work"));
                Assert.Contains("另一个管理器窗口", refused.Message);
                Assert.Empty(Own().DifferencesFrom(own));
                world.AssertUnchangedSince(installed, "a refused start");
            }
            await World.Within(next.Manager.StartAsync(World.Ct), "StartAsync once more");
            Assert.True(TestRun.SamePath(world.Sandbox.LibraryRoot, next.Manager.State!.LibraryRoot), next.Manager.State.LibraryRoot);
            Assert.False(Directory.Exists(Path.Combine(world.ProgramFolder, "Library")));
            await World.Within(next.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync", 120);
        }
        world.AssertPristine("restoring after an interrupted move");
    }

    [Fact(DisplayName = "坏了的话：搬走 mod 库后旧文件夹没删干净，另一个窗口点了“刷新”还是不能用")]
    public async Task A_refresh_finds_the_moved_library_although_the_old_folder_is_still_marked()
    {
        await using var world = await World.CreateAsync();
        await world.EnableAsync(await world.ImportAsync("flashlight", InstallScenarios.AllOptions), await world.ImportAsync("gunsounds-b"));
        await world.CloseAppAsync();
        world.ProgramFolder = Path.Combine(world.Sandbox.Root, "Mirrorgun");
        Directory.CreateDirectory(world.ProgramFolder);

        await using (var mover = Window(world))
        await using (var other = Window(world))
        {
            await World.Within(mover.Manager.StartAsync(World.Ct), "StartAsync of the window that moves");
            await World.Within(other.Manager.StartAsync(World.Ct), "StartAsync of the other window");
            await World.Within(mover.Manager.MoveLibraryAsync(null, World.Ct), "MoveLibraryAsync", 120);
            // As if something had held it while the rest was deleted.
            Directory.CreateDirectory(world.Sandbox.LibraryRoot);
            File.Copy(Path.Combine(mover.Manager.State!.LibraryRoot, "ronmods-library.json"), Path.Combine(world.Sandbox.LibraryRoot, "ronmods-library.json"));

            var refused = await Assert.ThrowsAsync<ManagerException>(() => World.Within(other.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync before the refresh", 120));
            Assert.Contains("请点“刷新”", refused.Message);
            await World.Within(other.Manager.RefreshAsync(World.Ct), "RefreshAsync of the other window");
            Assert.True(TestRun.SamePath(mover.Manager.State.LibraryRoot, other.Manager.State!.LibraryRoot), other.Manager.State.LibraryRoot);
            await World.Within(other.Manager.ApplyAsync(null, World.Ct), "ApplyAsync of the other window", 120);
            Assert.NotEmpty(world.Snapshot().DifferencesFrom(world.Baseline));
            await World.Within(other.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync of the other window", 120);
        }
        world.AssertPristine("applying and restoring after the refresh");
        Assert.Single(Directory.GetFileSystemEntries(world.Sandbox.LibraryRoot));
    }

    [Fact(DisplayName = "坏了的话：打开管理器时另一个窗口正在改动游戏，mod 库自动搬家就报错，或者以后不再搬")]
    public async Task Moving_by_itself_waits_quietly_for_the_next_start()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync("flashlight");
        await world.CloseAppAsync();
        world.ProgramFolder = Path.Combine(world.Sandbox.Root, "Mirrorgun");
        Directory.CreateDirectory(world.ProgramFolder);
        // Without a game nothing else at the start needs the lock.
        var away = world.Sandbox.GameRoot + "-away";
        Directory.Move(world.Sandbox.GameRoot, away);

        await using (var other = Composition.Compose(world.Sandbox, new SandboxPaths(world.Sandbox)))
        using (other.Engines.HoldGameFolders(World.Ct))
        {
            await world.OpenAppAsync();
            Assert.Null(world.State.Game);
            Assert.True(TestRun.SamePath(world.Sandbox.LibraryRoot, world.State.LibraryRoot), world.State.LibraryRoot);
            Assert.Single(world.State.Mods);
            Assert.DoesNotContain(world.State.Notices, n => n.Contains("窗口") || n.Contains("Mod 库"));
            await world.CloseAppAsync();
        }
        Directory.Move(away, world.Sandbox.GameRoot);
        await world.StartAppAsync();
        Assert.True(TestRun.SamePath(Path.Combine(world.ProgramFolder, "Library"), world.State.LibraryRoot), world.State.LibraryRoot);
    }

    [Fact(DisplayName = "坏了的话：更新了 mod，游戏里还是旧版本，或旧文件残留")]
    public async Task Update_while_installed()
    {
        await using var world = await World.CreateAsync();
        var other = await world.ImportAsync("gunsounds-a");
        var old = await world.ImportAsync("flashlight", InstallScenarios.AllOptions);
        await world.EnableAsync(old, other);
        await world.ApplyAsync();

        await using (var session = await world.Manager.BeginImportAsync([world.Sandbox.ArchivePath("flashlight-v2")], World.Ct))
            Assert.Equal(old.Id, session.ExistingMod?.Id);
        var updated = await world.ImportAsync("flashlight-v2", InstallScenarios.AllOptions, replaceExisting: true);
        Assert.Equal(old.Id, updated.Id);
        Assert.Equal(2, world.State.Mods.Count);
        Assert.True(world.Row(updated).Enabled);
        // Same name, same size, other bytes: this must not be mistaken for "nothing to do".
        Assert.True(world.State.PendingChanges > 0, "The mod was updated but the manager shows nothing to apply.");
        await world.ApplyAsync();
        world.AssertInstalledWhereTheGameLooks(updated, "flashlight-v2");
        Assert.Empty(world.Snapshot().WithContent(world.Sandbox.Archive("flashlight").Entry("Extras_P.pak").Data));
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：删掉一个 mod，别的 mod 也跟着变了，或它的文件还留在游戏里")]
    public async Task Remove_while_other_changes_are_pending()
    {
        await using var world = await World.CreateAsync();
        var voice = await world.ImportAsync("voice-judge");
        var flashlight = await world.ImportAsync("flashlight", InstallScenarios.AllOptions);
        var a = await world.ImportAsync("gunsounds-a");
        var b = await world.ImportAsync("gunsounds-b");
        await world.EnableAsync(voice, flashlight, a, b);
        await world.OrderLastAsync(a, b);
        await world.ApplyAsync();
        var menu = await world.ImportAsync("menu");
        await world.EnableAsync(menu);
        await world.DisableAsync(voice);
        var before = world.Snapshot();

        await world.Manager.RemoveModAsync(b.Id, World.Ct);
        await world.StateShowsAsync(s => s.Mods.All(r => r.Mod.Id != b.Id), "the list without the removed mod");
        var expected = before;
        foreach (var bank in new[] { "Weapons.bank", "SWAT.bank" })
        {
            var key = Oracle.KeyOf(TargetRoot.Game, $"{GameFolders.Fmod}/{bank}");
            expected = expected.With(key, world.Baseline.Find(key)!.Bytes);
        }
        world.AssertUnchangedSince(expected, "removing one mod; only its two banks should have gone back to the originals");
        Assert.True(world.State.PendingChanges > 0, "The other changes are no longer pending.");
        Assert.Empty(world.SnapshotOwnData().WithContent(world.Sandbox.Archive("gunsounds-b").Entry("SWAT.bank").Data));

        await world.Manager.RemoveModAsync(flashlight.Id, World.Ct);
        Assert.Empty(world.Snapshot().WithContent(world.Sandbox.Archive("flashlight").Entry("Flashlight_P.pak").Data));
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：玩家删了 mod 库里的文件，就再也没法还原游戏")]
    public async Task Restore_works_after_the_mod_files_were_deleted()
    {
        await using var world = await World.CreateAsync();
        await InstallMix(world);
        Directory.Delete(Path.Combine(world.Sandbox.LibraryRoot, "mods"), recursive: true);
        await world.RestartAppAsync();
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：一个 mod 的文件丢了，其他 mod 也都用不了，还说不清是哪个")]
    public async Task One_mod_without_files_does_not_block_the_others()
    {
        await using var world = await World.CreateAsync();
        var broken = await world.ImportAsync("gunsounds-b");
        var pak = await world.ImportAsync("flashlight", InstallScenarios.AllOptions);
        await world.EnableAsync(broken, pak);
        Directory.Delete(Path.Combine(world.Sandbox.LibraryRoot, "mods", broken.FolderName), recursive: true);
        await world.RestartAppAsync();
        try
        {
            await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        }
        catch (ManagerException e)
        {
            Assert.Contains(broken.Name, e.Message);
            world.AssertPristine("a refused apply");
        }
        await world.DisableAsync(broken);
        await world.ApplyAsync();
        await world.Manager.RemoveModAsync(broken.Id, World.Ct);
        await world.EnableAsync(await world.ImportAsync("gunsounds-b"));
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：整个库文件夹（含原版备份）被删后，还原声称成功，游戏却少了文件")]
    public async Task Restore_after_the_whole_library_was_deleted_is_honest()
    {
        await using var world = await World.CreateAsync();
        await InstallMix(world);
        await world.CloseAppAsync();
        Directory.Delete(world.Sandbox.LibraryRoot, recursive: true);
        await world.StartAppAsync();
        var told = "";
        var warnedBefore = world.State.Preview.Drifted.Any(d => d.Kind == DriftKind.BackupMissing) || world.State.Notices.Any(n => n.Contains("备份"));
        try
        {
            await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        }
        catch (ManagerException e)
        {
            told += e.Message;
        }
        told += string.Join("\n", world.State.Notices);

        // The backups are gone, so the replaced files cannot come back. Everything else must, and none may be missing.
        var differences = world.Snapshot().DifferencesFrom(world.Baseline);
        var replaced = new[] { "Weapons.bank", "SWAT.bank", "MainMenu.bank", "SinsMoviescreen.mp4" };
        var unexpected = differences.Where(d => !(d.StartsWith("content changed", StringComparison.Ordinal) && replaced.Any(r => d.Contains("/" + r)))).ToList();
        Assert.True(unexpected.Count == 0, "After restoring without the backups:" + Environment.NewLine + TreeSnapshot.Format(unexpected) + $"{Environment.NewLine}Warned about the missing backups before pressing restore: {warnedBefore}. What the player was told: {told}{Environment.NewLine}{world.WhatThePlayerSees()}");
        Assert.True(differences.Count == 0 || told.Contains("Steam", StringComparison.OrdinalIgnoreCase) || told.Contains("备份"),
            $"{differences.Count} original files could not be restored, but the player is not told. Notices: {told}");
        world.AssertPlayerFilesUntouched("restoring without the library");
    }

    [Fact(DisplayName = "坏了的话：换游戏文件夹后，旧文件夹里的 mod 再也卸不掉")]
    public async Task Game_folder_cannot_change_while_mods_are_installed()
    {
        await using var world = await World.CreateAsync();
        await InstallMix(world);
        var second = GameSandbox.Create(Path.Combine(world.Sandbox.Root, "OtherDrive"), new SandboxOptions { WriteArchives = false });
        var before = world.Snapshot();
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.SetGameFolderAsync(second.GameRoot));
        Assert.True(TestRun.SamePath(world.State.Game?.RootPath, world.Sandbox.GameRoot));
        world.AssertUnchangedSince(before, "a refused change of the game folder");
        await world.RestoreAsync();
        await world.Manager.SetGameFolderAsync(second.GameRoot);
        Assert.True(TestRun.SamePath(world.State.Game?.RootPath, second.GameRoot));
    }

    internal static async Task<ModPackage[]> InstallMix(World world)
    {
        ModPackage[] mods =
        [
            await world.ImportAsync("gunsounds-b"), await world.ImportAsync("menu"), await world.ImportAsync("voice-judge"),
            await world.ImportAsync("map"), await world.ImportAsync("flashlight", InstallScenarios.AllOptions),
        ];
        await world.EnableAsync(mods);
        await world.ApplyAsync();
        return mods;
    }
}
