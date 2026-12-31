using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class StartAndStateTests : TestBase
{
    [Fact]
    public async Task Without_a_game_the_library_works_and_applying_is_refused()
    {
        WithoutGame();
        var mod = W.Store.Seed("A", false, ("a.pak", "X/a"));

        var state = await Start();
        Assert.Null(state.Game);
        Assert.Single(state.Mods);
        Assert.Equal(0, state.PendingChanges);

        await M.SetEnabledAsync([mod.Id], true);
        Assert.True(W.Row(mod).Enabled);
        Assert.False(W.Row(mod).Applied);

        var error = await Assert.ThrowsAsync<ManagerException>(Apply);
        Assert.Contains("游戏", error.Message);
        Assert.Equal(0, W.Probe.Count("engines.Create"));
    }

    [Fact]
    public async Task Saved_folder_wins_over_detection_and_detection_is_saved()
    {
        var other = W.Game with { RootPath = Path.Combine(W.Root, "other"), BuildId = "7" };
        W.Locator.Folders[other.RootPath] = other;
        W.Store.SaveSettings(new AppSettings { GameRoot = other.RootPath });

        var state = await Start();
        Assert.Equal(other, state.Game);
        Assert.Equal(0, W.Probe.Count("locator.Detect"));

        var fresh = new World();
        try
        {
            var detected = await fresh.Manager.StartAsync(Ct);
            Assert.Equal(fresh.Game, detected.Game);
            Assert.Equal(fresh.Game.RootPath, fresh.Store.Settings.GameRoot);
            Assert.Equal(fresh.Game.RootPath, detected.Settings.GameRoot);
        }
        finally { fresh.Dispose(); }
    }

    [Fact]
    public async Task Recovery_runs_before_anything_reads_the_game_folder()
    {
        W.Engine.Interrupted = new DeploymentResult(0, 0, 1, 0, ["有一个文件已放回原处"]);
        W.Store.LoadWarnings = ["设置文件损坏，已使用上一个版本"];

        var state = await Start();

        var calls = W.Probe.Calls.ToList();
        var recover = calls.IndexOf("engine.Recover");
        Assert.True(recover > calls.IndexOf("store.Load"));
        foreach (var reader in new[] { "engine.Preview", "engine.ManagedTargets" })
            Assert.True(calls.IndexOf(reader) > recover, reader);
        // One look before it, only for the mods of Vortex. What is shown comes from another one.
        Assert.True(calls.LastIndexOf("inspector.Inspect") > recover);
        Assert.Contains(state.Notices, n => n.Contains("中断"));
        Assert.Contains("有一个文件已放回原处", state.Notices);
        Assert.Contains("设置文件损坏，已使用上一个版本", state.Notices);

        // Shown once.
        Assert.Empty((await M.RefreshAsync(Ct)).Notices);
    }

    [Fact]
    public async Task Failed_recovery_blocks_writes_until_a_refresh_recovers()
    {
        var mod = W.Store.Seed("A", true, ("a.pak", "X/a"));
        W.Probe.FailAt = "engine.Recover";

        var state = await Start();
        Assert.NotNull(state.Game);
        Assert.Contains(state.Notices, n => n.Contains("现在还不能改动游戏目录"));
        Assert.Equal(0, W.Probe.Count("engine.Preview"));
        Assert.Equal(0, W.Probe.Count("inspector.Inspect"));

        await Assert.ThrowsAsync<ManagerException>(Apply);
        await Assert.ThrowsAsync<ManagerException>(() => M.RestoreAllAsync(null, Ct));
        await Assert.ThrowsAsync<ManagerException>(() => M.RemoveModAsync(mod.Id, Ct));
        Assert.Equal(0, W.Engine.Applies + W.Engine.Restores);
        Assert.Single(W.Store.Mods);

        W.Probe.FailAt = null;
        state = await M.RefreshAsync(Ct);
        Assert.Empty(state.Notices);
        Assert.Equal(1, state.PendingChanges);
        await Apply();
        Assert.True(W.Row(mod).Applied);
    }

    [Fact]
    public async Task Operations_before_start_are_refused()
    {
        await Assert.ThrowsAsync<ManagerException>(() => M.RefreshAsync(Ct));
        Assert.Null(M.State);
    }

    [Fact]
    public async Task Start_that_cannot_load_the_store_reports_it_and_has_no_state()
    {
        W.Probe.FailAt = "store.Load";
        var error = await Assert.ThrowsAsync<ManagerException>(Start);
        Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Null(M.State);
    }

    [Fact]
    public async Task Data_from_a_newer_version_stops_the_start_with_the_stores_own_message()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        W.Probe.FailAt = "store.Load";
        W.Probe.MakeFailure = () => new NotSupportedException("这些数据是更新版本的程序保存的，请升级后再打开。");

        var error = await Assert.ThrowsAsync<ManagerException>(Start);
        Assert.Equal("这些数据是更新版本的程序保存的，请升级后再打开。", error.Message);
        Assert.Null(M.State);
        await Assert.ThrowsAsync<ManagerException>(Apply);
        Assert.Equal(0, W.Probe.Count("engines.Create"));
    }

    [Fact]
    public async Task Files_changed_by_another_window_are_read_again_and_the_user_is_asked_to_repeat()
    {
        var a = W.Store.Seed("A", false, ("a.pak", "X/a"));
        await Start();
        var loads = W.Probe.Count("store.Load");
        W.Probe.FailAt = "store.SaveProfile";
        W.Probe.MakeFailure = () => new IOException("另一个窗口改动了数据。");
        var events = 0;
        M.StateChanged += (_, _) => events++;

        var error = await Assert.ThrowsAsync<ManagerException>(() => M.SetEnabledAsync([a.Id], true));
        Assert.StartsWith("另一个窗口改动了数据。", error.Message);
        Assert.Contains("再操作一次", error.Message);
        Assert.Equal(loads + 1, W.Probe.Count("store.Load"));
        Assert.Equal(1, events);

        // If the data cannot be read again, nothing may run on what is left in memory.
        W.Probe.FailAt = "store.UpdateMod";
        var applies = W.Engine.Applies;
        var swap = 0;
        W.Probe.MakeFailure = () =>
        {
            if (swap++ > 0) return new NotSupportedException("这些数据是更新版本的程序保存的。");
            W.Probe.FailAt = "store.Load";
            return new IOException("另一个窗口改动了数据。");
        };
        await Assert.ThrowsAsync<ManagerException>(() => M.SetNotesAsync(a.Id, "y"));
        W.Probe.FailAt = null;
        var refused = await Assert.ThrowsAsync<ManagerException>(Apply);
        Assert.Contains("更新版本", refused.Message);
        Assert.Equal(applies, W.Engine.Applies);
    }

    [Fact]
    public async Task Mods_that_lost_their_file_records_are_named_before_an_apply_removes_them()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        await Start();
        await Apply();
        W.Store.UpdateMod(a with { Files = [new ModFile("a.pak", FileKind.Unknown, null, 3, true)] });

        var state = await M.RefreshAsync(Ct);
        Assert.Contains(state.Notices, n => n.Contains("重新导入") && n.Contains("“A”") && !n.Contains("“B”"));
        Assert.Contains(state.Notices, n => n.Contains("还在游戏里") && n.Contains("“A”"));
        Assert.False(W.Row(a).Applied);
        Assert.True(state.PendingChanges > 0);
        Assert.Equal(2, W.Engine.Installed.Count);
    }

    [Fact]
    public async Task Applied_is_reported_per_mod()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"), ("Weapons.bank", "bank-b"));
        var c = W.Store.Seed("C", false, ("c.pak", "X/c"));
        var state = await Start();

        Assert.Equal(3, state.PendingChanges);
        Assert.False(W.Row(a).Applied);
        Assert.False(W.Row(b).Applied);
        Assert.True(W.Row(c).Applied);
        Assert.Equal([1, 2, 3], state.Mods.Select(r => r.Order));

        await Apply();
        Assert.Equal(0, W.State.PendingChanges);
        Assert.All(W.State.Mods, r => Assert.True(r.Applied));
        Assert.Equal("100", W.Store.Settings.LastDeployedBuildId);

        await M.SetEnabledAsync([b.Id], false);
        Assert.True(W.Row(a).Applied);
        Assert.False(W.Row(b).Applied);
        Assert.True(W.Row(c).Applied);
        Assert.Equal(2, W.State.PendingChanges);

        // Moving A behind B changes both folder numbers; C is not in the game and stays as it is.
        await M.SetEnabledAsync([b.Id], true);
        await M.SetOrderAsync([b.Id, a.Id, c.Id]);
        Assert.False(W.Row(a).Applied);
        Assert.False(W.Row(b).Applied);
        Assert.True(W.Row(c).Applied);
        Assert.Equal([b.Id, a.Id, c.Id], W.State.Mods.Select(r => r.Mod.Id));
    }

    [Fact]
    public async Task A_drifted_file_makes_its_mod_unapplied()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        await Start();
        await Apply();

        W.Engine.Drift.Add(new DriftedFile(Target(PakTarget(2, b, "b.pak")), DriftKind.Changed, "B"));
        await M.RefreshAsync(Ct);
        Assert.True(W.Row(a).Applied);
        Assert.False(W.Row(b).Applied);
    }

    [Fact]
    public async Task Pak_indexes_are_read_once_and_again_when_the_file_changes_or_the_player_refreshes()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        var c = W.Store.Seed("C", false, ("c.bank", "bank"));
        await Start();
        Assert.Equal(2, W.Probe.Count("pak.Read"));

        await M.SetEnabledAsync([c.Id], true);
        await M.SetOrderAsync([b.Id, a.Id, c.Id]);
        Assert.Equal(2, W.Probe.Count("pak.Read"));

        var path = W.Store.GetSourcePath(a, a.Files[0]);
        File.WriteAllText(path, "X/a\nX/more");
        await M.SetEnabledAsync([c.Id], false);
        Assert.Equal(3, W.Probe.Count("pak.Read"));

        // Size and time can be those of the old file, so "look again" does not go by them.
        await M.RefreshAsync(Ct);
        Assert.Equal(5, W.Probe.Count("pak.Read"));
    }

    [Fact]
    public async Task Conflicts_use_the_deployed_path_and_name_each_other_once()
    {
        var a = W.Store.Seed("A", true, ("a1.pak", "X/one\nX/two"), ("a2.pak", "X/three"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/one\nX/two\nX/three"), ("Weapons.bank", "b"));
        var c = W.Store.Seed("C", true, ("Weapons.bank", "c"));
        var foreignPath = Path.Combine(W.Game.RootPath, "ReadyOrNot/Content/Paks/old_P.pak");
        Directory.CreateDirectory(Path.GetDirectoryName(foreignPath)!);
        File.WriteAllText(foreignPath, "X/zero");
        W.Inspector.ForeignPaks.Add("ReadyOrNot/Content/Paks/old_P.pak");
        W.Inspector.ForeignPaks.Add("ReadyOrNot/Content/Paks/gone.pak");
        var d = W.Store.Seed("D", true, ("d.pak", "X/zero"));

        var state = await Start();

        Assert.Contains(W.Detector.LastPaks, p => p.ModId == a.Id && p.GameRelativePath == PakTarget(1, a, "a1.pak") && p.Info.FilePath == W.Store.GetSourcePath(a, a.Files[0]));
        Assert.Contains(W.Detector.LastPaks, p => p.ModId is null && p.GameRelativePath == "ReadyOrNot/Content/Paks/old_P.pak" && p.Info.AssetPaths.Contains("X/zero"));
        Assert.Contains(state.Conflicts.Unreadable, u => u.FilePath.EndsWith("gone.pak", StringComparison.Ordinal));

        Assert.Equal(["B"], W.Row(a).OverriddenBy);
        Assert.Empty(W.Row(a).Overrides);
        Assert.Equal(["A"], W.Row(b).Overrides);
        Assert.Equal(["C"], W.Row(b).OverriddenBy);
        Assert.Equal(["B"], W.Row(c).Overrides);
        // The fake detector lets the last pak in the list win, and paks that are not ours come last.
        Assert.Equal(["old_P.pak"], W.Row(d).OverriddenBy);

        // B's bank loses, so only C's is going to be installed.
        Assert.Single(state.Preview.Steps, s => s.Target == Target(GameFolders.Fmod + "/Weapons.bank"));
    }

    [Fact]
    public async Task Game_update_since_the_last_apply_is_noticed_until_something_was_applied()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", false, ("b.pak", "X/b"));
        await Start();
        await Apply();
        Assert.Empty(W.State.Notices);

        W.Locator.Folders[W.Game.RootPath] = W.Game with { BuildId = "101" };
        var state = await M.RefreshAsync(Ct);
        Assert.Contains(state.Notices, n => n.Contains("更新"));
        Assert.Equal("101", state.Game!.BuildId);

        // Starting the game with the mods as they are does not mean that anybody looked at them.
        await M.ApplyAndLaunchAsync(null, Ct);
        Assert.Equal(1, W.Probe.Count("locator.Launch"));
        Assert.Contains((await M.RefreshAsync(Ct)).Notices, n => n.Contains("更新"));
        Assert.Equal("100", W.Store.Settings.LastDeployedBuildId);

        await M.SetEnabledAsync([b.Id], true);
        await M.ApplyAndLaunchAsync(null, Ct);
        Assert.Empty(W.State.Notices);
        Assert.Equal("101", W.Store.Settings.LastDeployedBuildId);
        Assert.Equal(2, W.Engine.Applies);
    }

    [Fact]
    public async Task A_failing_stage_of_the_state_becomes_a_notice_not_a_broken_state()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        foreach (var stage in new[] { "planner.Plan", "engine.Preview", "engine.ManagedTargets", "inspector.Inspect", "detector.Detect" })
        {
            W.Probe.FailAt = stage;
            var state = await M.RefreshAsync(Ct);
            Assert.Contains(state.Notices, n => n.Contains("boom"));
            Assert.Single(state.Mods);
            Assert.NotNull(state.Preview);
            Assert.NotNull(state.Environment);
            Assert.NotNull(state.Conflicts);
        }
        W.Probe.FailAt = "pak.Read";
        File.AppendAllText(W.Store.GetSourcePath(a, a.Files[0]), "\nX/new");
        Assert.Single((await M.RefreshAsync(Ct)).Conflicts.Unreadable);
    }

    [Fact]
    public async Task A_mod_the_planner_rejects_can_still_be_disabled_or_removed()
    {
        var good = W.Store.Seed("Good", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        var bad = W.Store.Seed("Bad", true, ("b.pak", "X/b"));
        W.Probe.FailAt = "planner.Plan";
        W.Probe.MakeFailure = () => new InvalidOperationException("“Bad”的路径太长，装不进游戏目录。");

        var state = await M.RefreshAsync(Ct);
        Assert.Contains("“Bad”的路径太长，装不进游戏目录。", state.Notices);
        Assert.Equal(2, state.Mods.Count);
        Assert.Equal(0, state.PendingChanges);

        var error = await Assert.ThrowsAsync<ManagerException>(Apply);
        Assert.Equal("“Bad”的路径太长，装不进游戏目录。", error.Message);
        Assert.Equal(1, W.Engine.Applies);

        await M.SetEnabledAsync([bad.Id], false);
        Assert.False(W.Row(bad).Enabled);
        await M.RemoveModAsync(bad.Id, Ct);
        Assert.Equal([good.Id], W.State.Mods.Select(r => r.Mod.Id));
        Assert.Single(W.Engine.Installed);
    }
}
