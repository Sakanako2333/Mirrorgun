namespace RonMods.EndToEnd.Tests;

/// <summary>Drives that come and go, a game that moves, and more than one installation.</summary>
public sealed class DriveScenarios(ITestOutputHelper output)
{
    private static readonly SandboxOptions OnDriveE = new() { LibraryFolder = "DriveE/RonLibrary" };

    [Theory(DisplayName = "坏了的话：mod 库的硬盘拔掉再插回，mod 列表空了，或原版文件找不回来")]
    [InlineData("look")]
    [InlineData("apply")]
    [InlineData("restore")]
    public async Task Library_drive_disappears_and_returns(string meanwhile)
    {
        await using var world = await World.CreateAsync(OnDriveE, scenario: "library-drive-" + meanwhile);
        var mods = await LibraryScenarios.InstallMix(world);
        var installed = world.Snapshot();
        var profile = world.State.ActiveProfile;
        await world.CloseAppAsync();
        Unplug(world, "DriveE");

        await world.OpenAppAsync();
        output.WriteLine($"without the drive: {world.WhatThePlayerSees()}; restore warning: {world.State.RestoreWarning}");
        Assert.NotNull(world.State.RestoreWarning);
        Assert.Equal(mods.Length, world.State.Mods.Count);
        world.AssertUnchangedSince(installed, "starting without the library drive");
        switch (meanwhile)
        {
            case "apply":
                try { await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync"); }
                catch (ManagerException e) { output.WriteLine("apply: " + e.Message); }
                world.AssertUnchangedSince(installed, "applying without the library drive");
                break;
            case "restore":
                try { await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync"); }
                catch (ManagerException e) { output.WriteLine("restore: " + e.Message); }
                output.WriteLine($"after restore: {world.WhatThePlayerSees()}");
                var missing = world.Snapshot().DifferencesFrom(world.Baseline).Where(d => d.StartsWith("missing", StringComparison.Ordinal)).ToList();
                Assert.True(missing.Count == 0, "The restore left holes in the game:" + Environment.NewLine + TreeSnapshot.Format(missing));
                break;
        }
        world.AssertPlayerFilesUntouched(meanwhile);
        await world.CloseAppAsync();
        PlugIn(world, "DriveE");

        await world.StartAppAsync();
        Assert.Null(world.State.RestoreWarning);
        Assert.Equal(mods.Length, world.State.Mods.Count);
        if (meanwhile != "restore")
        {
            Assert.Equal(profile.Id, world.State.ActiveProfile.Id);
            Assert.True(world.State is { PendingChanges: 0, Preview.NeedsApply: false }, "The drive is back, but something is pending. " + world.WhatThePlayerSees());
            world.AssertApplied("the drive is back");
        }
        else
        {
            output.WriteLine($"drive back after restore: {world.WhatThePlayerSees()}");
            foreach (var original in world.Baseline.Files.Values.Where(f => f.Bytes.Length > 0)) world.AssertSurvives(original.Bytes, original.Key);
        }
        await world.RestoreAsync();
        await world.Manager.SwitchProfileAsync(profile.Id);
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Theory(DisplayName = "坏了的话：在 Steam 里把游戏移到别的盘后，mod 卸不掉或原版文件换不回来")]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Steam_moves_the_game(bool steamFindsIt, bool shared)
    {
        await using var world = await World.CreateAsync(scenario: $"moved-{steamFindsIt}-{shared}");
        await LibraryScenarios.InstallMix(world);
        await world.CloseAppAsync();
        if (shared) SharedPaks.Make(world.Sandbox);
        world.Sandbox.SteamMovesTheGameTo("SteamLibraryD");
        if (steamFindsIt) world.SteamKnows = [world.Sandbox.GameRoot];
        await world.OpenAppAsync();
        output.WriteLine($"after the move: game {world.State.Game?.RootPath}, unreachable {world.State.UnreachableGameFolder}; {world.WhatThePlayerSees()}");
        if (world.State.Game is null) await world.Manager.SetGameFolderAsync(world.Sandbox.GameRoot);
        Assert.True(TestRun.SamePath(world.State.Game?.RootPath, world.Sandbox.GameRoot));
        // Within one drive the paks are still shared, and get a copy of their own with the next apply.
        if (shared) Assert.All(world.State.Preview.Steps, s => Assert.Equal(DeployAction.Update, s.Action));
        else Assert.True(world.State is { PendingChanges: 0, Preview.NeedsApply: false }, "The mods moved with the game, but something is pending. " + world.WhatThePlayerSees());
        world.AssertApplied("the game was moved");
        await world.RestoreAsync();
        await world.BackToModsAsync();
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：电脑上有两份游戏时，一份的原版文件被还原到另一份里")]
    public async Task Two_installations_keep_their_own_originals()
    {
        await using var world = await World.CreateAsync();
        var second = GameSandbox.Create(Path.Combine(world.Sandbox.Root, "OtherDrive"), new SandboxOptions { WriteArchives = false, Seed = 99, BuildId = "15000000" });
        TreeSnapshot Second() => TreeSnapshot.Capture((Oracle.GameRoot, second.GameRoot));
        var secondBefore = Second();
        await LibraryScenarios.InstallMix(world);
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.SetGameFolderAsync(second.GameRoot));
        await world.RestoreAsync();

        await world.Manager.SetGameFolderAsync(second.GameRoot);
        await world.BackToModsAsync();
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        // Both share the save folder, so only the game folder has to stay as it was.
        var first = TreeSnapshot.Capture((Oracle.GameRoot, world.Sandbox.GameRoot)).DifferencesFrom(world.Baseline.Where(k => k.StartsWith(Oracle.GameRoot + "/", StringComparison.Ordinal)));
        Assert.True(first.Count == 0, "Installing into the second game changed the first:" + Environment.NewLine + TreeSnapshot.Format(first));
        var verdict = Oracle.Check(world.State, WithSaves(secondBefore), WithSaves(Second()));
        Assert.True(verdict.Matches, TreeSnapshot.Format(verdict.Problems.Where(p => !p.Contains("saves/")).ToList()));
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        var left = Second().DifferencesFrom(secondBefore);
        Assert.True(left.Count == 0, "The second game after its restore:" + Environment.NewLine + TreeSnapshot.Format(left));

        await world.Manager.SetGameFolderAsync(world.Sandbox.GameRoot);
        await world.BackToModsAsync();
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertPristine("both games");

        TreeSnapshot WithSaves(TreeSnapshot game) =>
            world.Snapshot().Files.Where(f => f.Key.StartsWith(Oracle.SaveRoot + "/", StringComparison.Ordinal)).Aggregate(game, (tree, f) => tree.With(f.Key, f.Value.Bytes));
    }

    [Fact(DisplayName = "坏了的话：游戏所在的盘没接上时，管理器自作主张换到另一份游戏，第一份里的 mod 再也卸不掉")]
    public async Task Game_drive_missing_while_another_installation_exists()
    {
        await using var world = await World.CreateAsync();
        var second = GameSandbox.Create(Path.Combine(world.Sandbox.Root, "OtherDrive"), new SandboxOptions { WriteArchives = false, Seed = 99, BuildId = "15000000" });
        var secondBefore = TreeSnapshot.Capture((Oracle.GameRoot, second.GameRoot));
        await LibraryScenarios.InstallMix(world);
        var installed = world.Snapshot();
        await world.CloseAppAsync();
        Unplug(world, "SteamLibrary");
        world.SteamKnows = [second.GameRoot];
        await world.OpenAppAsync();
        output.WriteLine($"game drive missing: game {world.State.Game?.RootPath ?? "none"}, unreachable {world.State.UnreachableGameFolder}, notices [{string.Join(" | ", world.State.Notices)}]");
        Assert.Null(world.State.Game);
        Assert.NotNull(world.State.UnreachableGameFolder);

        // The player decides to use the other one for now.
        await world.Manager.SetGameFolderAsync(second.GameRoot);
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        Assert.Empty(TreeSnapshot.Capture((Oracle.GameRoot, second.GameRoot)).DifferencesFrom(secondBefore));
        await world.CloseAppAsync();
        PlugIn(world, "SteamLibrary");
        world.SteamKnows = [];
        await world.OpenAppAsync();
        await world.Manager.SetGameFolderAsync(world.Sandbox.GameRoot);
        world.AssertUnchangedSince(installed, "coming back to the first game");
        await world.RestoreAsync();
    }

    /// <summary>A file in place of the folder: like a missing drive letter, nothing can be read or created below it.</summary>
    private static void Unplug(World world, string drive)
    {
        var path = Path.Combine(world.Sandbox.Root, drive);
        Directory.Move(path, path + "-unplugged");
        File.WriteAllText(path, "");
    }

    private static void PlugIn(World world, string drive)
    {
        var path = Path.Combine(world.Sandbox.Root, drive);
        File.Delete(path);
        Directory.Move(path + "-unplugged", path);
    }
}
