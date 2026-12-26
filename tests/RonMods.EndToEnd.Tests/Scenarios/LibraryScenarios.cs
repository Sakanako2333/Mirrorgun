namespace RonMods.EndToEnd.Tests;

public sealed class LibraryScenarios
{
    [Theory(DisplayName = "坏了的话：升级后 mod 库自动搬到程序旁边，装好的 mod 要重新应用，或原文件放不回去")]
    [InlineData(false), InlineData(true)]
    public async Task The_library_moves_to_the_program_while_mods_are_installed(bool saveSpace)
    {
        await using var world = await World.CreateAsync(saveSpace: saveSpace, scenario: $"move-library-{saveSpace}");
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mods = new[] { await world.ImportAsync("flashlight", InstallScenarios.AllOptions), await world.ImportAsync("gunsounds-a"), await world.ImportAsync("mixed") };
        await world.EnableAsync(mods);
        await world.ApplyAsync();
        var before = world.Snapshot();
        await world.CloseAppAsync();

        world.ProgramFolder = Path.Combine(world.Sandbox.Root, "Mirrorgun");
        Directory.CreateDirectory(world.ProgramFolder);
        // Not while the game runs: a mod file could be in use.
        await world.OpenAppAsync();
        Assert.True(TestRun.SamePath(Path.Combine(world.ProgramFolder, "Library"), world.State.LibraryRoot), world.State.LibraryRoot);
        Assert.Contains(world.State.Notices, n => n.Contains("已经搬到程序旁边"));
        Assert.Null(world.State.LibraryMove);
        Assert.False(world.State.Preview.NeedsApply, world.DescribeSteps(world.State.Preview));
        Assert.All(world.State.Mods, m => Assert.True(m.Applied));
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
