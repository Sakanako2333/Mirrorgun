using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class DeployTests : TestBase
{
    [Fact]
    public async Task Writes_are_refused_while_the_game_runs()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        await M.SetEnabledAsync([a.Id], false);
        W.Locator.Running = true;

        foreach (var write in new Func<Task>[] { Apply, () => M.RestoreAllAsync(null, Ct), () => M.ApplyAndLaunchAsync(null, Ct), () => M.RemoveModAsync(a.Id, Ct) })
        {
            var error = await Assert.ThrowsAsync<ManagerException>(write);
            Assert.Contains("游戏正在运行", error.Message);
        }
        Assert.Equal(1, W.Engine.Applies);
        Assert.Equal(0, W.Engine.Restores);
        Assert.Equal(0, W.Locator.Launched);
        Assert.Single(W.Store.Mods);
        Assert.Single(W.Engine.Installed);
        Assert.Equal(1, W.State.PendingChanges);
    }

    [Fact]
    public async Task Apply_and_launch_applies_first_and_reports_a_failed_launch_truthfully()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await M.ApplyAndLaunchAsync(null, Ct);
        Assert.Equal(1, W.Locator.Launched);
        Assert.True(W.Row(a).Applied);
        Assert.True(W.Probe.Calls.ToList().IndexOf("engine.Apply") < W.Probe.Calls.ToList().IndexOf("locator.Launch"));

        await M.SetEnabledAsync([a.Id], false);
        W.Probe.FailAt = "locator.Launch";
        W.Probe.MakeFailure = () => new InvalidOperationException("打不开 Steam");
        var error = await Assert.ThrowsAsync<ManagerException>(() => M.ApplyAndLaunchAsync(null, Ct));
        Assert.Contains("已经应用", error.Message);
        Assert.Contains("打不开 Steam", error.Message);
        Assert.Empty(W.Engine.Installed);
        Assert.Equal(0, W.State.PendingChanges);
    }

    [Fact]
    public async Task Cancelling_the_launch_after_the_changes_are_in_says_so()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        // The engine reports its last step when nothing can be undone any more.
        async Task Launch()
        {
            using var cancel = new CancellationTokenSource();
            await M.ApplyAndLaunchAsync(new Now(cancel.Cancel), cancel.Token);
        }
        await Assert.ThrowsAsync<LaunchCancelledException>(Launch);
        Assert.Equal(0, W.Locator.Launched);
        Assert.Single(W.Engine.Installed);
        Assert.True(W.Row(a).Applied);
        Assert.Equal(0, W.State.PendingChanges);

        // Cancelled before anything was done, it is an ordinary cancellation.
        await M.SetEnabledAsync([a.Id], false);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => M.ApplyAndLaunchAsync(null, new CancellationToken(true)));
        Assert.IsNotType<LaunchCancelledException>(error);
        Assert.Single(W.Engine.Installed);
    }

    private sealed class Now(Action act) : IProgress<OperationProgress> { public void Report(OperationProgress value) => act(); }

    [Fact]
    public async Task Restore_all_empties_the_game_and_keeps_library_and_profile()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();

        await M.RestoreAllAsync(null, Ct);
        Assert.Empty(W.Engine.Installed);
        Assert.False(W.Row(a).Enabled);
        Assert.True(W.Row(a).Applied);
        Assert.Contains(W.State.Profiles, p => p.Enabled.Contains(a.Id));
        Assert.Null(W.Store.Settings.LastDeployedBuildId);
    }

    [Fact]
    public async Task Engine_failure_keeps_its_message_and_the_state_shows_what_is_really_there()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        W.Probe.FailAt = "engine.Apply";
        W.Probe.MakeFailure = () => new DeploymentException("磁盘空间不足，游戏目录没有改动。");
        var events = 0;
        M.StateChanged += (_, _) => events++;

        var error = await Assert.ThrowsAsync<ManagerException>(Apply);
        Assert.Equal("磁盘空间不足，游戏目录没有改动。", error.Message);
        Assert.IsType<DeploymentException>(error.InnerException);
        Assert.Equal(1, events);
        Assert.False(W.Row(a).Applied);
        Assert.Null(W.Store.Settings.LastDeployedBuildId);
    }

    [Fact]
    public async Task Unexpected_failures_keep_the_inner_exception_and_cancellation_passes_through()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        W.Probe.FailAt = "engine.Apply";
        var error = await Assert.ThrowsAsync<ManagerException>(Apply);
        Assert.IsType<InvalidOperationException>(error.InnerException);
        Assert.Contains("没有完成", error.Message);

        W.Probe.FailAt = null;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => M.ApplyAsync(null, cancelled.Token));
        Assert.Equal(0, W.Engine.Applies);

        W.Probe.FailAt = "engine.Apply";
        W.Probe.MakeFailure = () => new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(Apply);
    }

    [Fact]
    public async Task Apply_warnings_are_shown_once()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        W.Engine.Warnings.Add("有一个文件是复制的，不是硬链接");
        await Apply();
        Assert.Contains("有一个文件是复制的，不是硬链接", W.State.Notices);
        Assert.Empty((await M.RefreshAsync(Ct)).Notices);
    }

    [Fact]
    public async Task Drift_without_steps_is_still_applied()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        W.Engine.Drift.Add(new DriftedFile(Target(PakTarget(1, a, "a.pak")), DriftKind.BackupMissing, "A"));
        W.Engine.Warnings.Add("一个旧备份已另外保存");
        await M.RefreshAsync(Ct);
        Assert.Equal(0, W.State.PendingChanges);
        Assert.False(W.Row(a).Applied);

        await Apply();
        Assert.Equal(2, W.Engine.Applies);
        Assert.True(W.Row(a).Applied);
        Assert.Contains("一个旧备份已另外保存", W.State.Notices);
        await Apply();
        Assert.Equal(2, W.Engine.Applies);
    }

    [Fact]
    public async Task A_lost_backup_alone_does_not_make_a_mod_look_pending()
    {
        var a = W.Store.Seed("A", true, ("a.bank", "a"));
        await Start();
        await Apply();
        W.Engine.Drift.Add(new DriftedFile(a.Files[0].Target!, DriftKind.BackupMissing, "A") { FixedByApply = false });
        await M.RefreshAsync(Ct);
        Assert.True(W.Row(a).Applied);
        Assert.False(W.State.Preview.NeedsApply);
        await M.ApplyAsync(W.State, null, Ct);
        Assert.Equal(1, W.Engine.Applies);
    }

    [Fact]
    public async Task A_cancelled_apply_stays_a_cancellation_and_shows_the_rolled_back_game()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        W.Probe.FailAt = "engine.Apply";
        W.Probe.MakeFailure = () => new OperationCanceledException();
        var events = 0;
        M.StateChanged += (_, _) => events++;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(Apply);
        Assert.Equal(1, events);
        Assert.False(W.Row(a).Applied);
        Assert.Equal(1, W.State.PendingChanges);
    }

    // ---- remove ----

    [Fact]
    public async Task Removing_a_mod_that_is_not_installed_does_not_touch_the_game()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        await Start();
        await M.SetEnabledAsync([b.Id], false);
        await Apply();
        W.Locator.Running = true;

        await M.RemoveModAsync(b.Id, Ct);
        Assert.Equal(1, W.Engine.Applies);
        Assert.Equal([a.Id], W.State.Mods.Select(r => r.Mod.Id));
        Assert.False(Directory.Exists(Path.Combine(W.Store.LibraryRoot, "mods", b.FolderName)));
    }

    [Fact]
    public async Task Removing_an_installed_mod_takes_only_that_mod_out_of_the_game()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"), ("Weapons.bank", "bank-b"));
        var c = W.Store.Seed("C", false, ("c.pak", "X/c"));
        var d = W.Store.Seed("D", true, ("d.pak", "X/d"));
        await Start();
        await Apply();
        // Pending, not confirmed by the user: C switched on, D switched off, A moved to the end.
        await M.SetEnabledAsync([c.Id], true);
        await M.SetEnabledAsync([d.Id], false);
        await M.SetOrderAsync([b.Id, c.Id, d.Id, a.Id]);

        await M.RemoveModAsync(b.Id, Ct);

        Assert.Equal(
            new[] { PakTarget(1, a, "a.pak"), PakTarget(3, d, "d.pak") }.Order(),
            W.Engine.Installed.Keys.Select(k => k.RelativePath).Order());
        Assert.DoesNotContain(W.Store.Mods, m => m.Id == b.Id);
        Assert.False(W.Row(c).Applied);
        Assert.False(W.Row(d).Applied);
        Assert.True(W.State.PendingChanges > 0);
    }

    [Fact]
    public async Task Removing_does_not_carry_changes_of_other_mods_along()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        await Start();
        await Apply();
        // B's library copy changed after it was installed; that stays a pending change.
        File.WriteAllText(W.Store.GetSourcePath(b, b.Files[0]), "X/b2");
        W.Engine.RemoveWarnings.Add("有一个原文件没能放回");

        await M.RemoveModAsync(a.Id, Ct);
        Assert.Equal("X/b", Assert.Single(W.Engine.Installed).Value.Content);
        Assert.Equal(1, W.Engine.Applies);
        Assert.False(W.Row(b).Applied);
        Assert.Contains("有一个原文件没能放回", W.State.Notices);
    }

    [Fact]
    public async Task Restore_warnings_reach_the_state()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        W.Engine.RestoreWarnings.Add("有一个备份找不到了");
        await M.RestoreAllAsync(null, Ct);
        Assert.Contains("有一个备份找不到了", W.State.Notices);
    }

    [Fact]
    public async Task Applied_follows_ids_when_two_mods_have_the_same_name()
    {
        var a = W.Store.Seed("Same", true, ("Weapons.bank", "bank-a"));
        var b = W.Store.Seed("Same", false, ("Weapons.bank", "bank-b"));
        await Start();
        await Apply();
        Assert.True(W.Row(a).Applied);
        Assert.True(W.Row(b).Applied);

        // B takes the file over: A's installed copy goes away, B's is not there yet.
        await M.SetEnabledAsync([b.Id], true);
        Assert.False(W.Row(a).Applied);
        Assert.False(W.Row(b).Applied);
    }

    [Fact]
    public async Task Removing_one_of_two_mods_that_share_a_file_finds_out_whose_copy_is_installed()
    {
        var bank = Target(GameFolders.Fmod + "/Weapons.bank");
        var a = W.Store.Seed("A", true, ("Weapons.bank", "bank-a"));
        var b = W.Store.Seed("B", true, ("Weapons.bank", "bank-b"));
        await Start();
        await Apply();
        Assert.Equal("bank-b", W.Engine.Installed[bank].Content);
        // Now A would win, but that is not applied: B's copy is still the one in the game.
        await M.SetOrderAsync([b.Id, a.Id]);

        await M.RemoveModAsync(a.Id, Ct);
        Assert.Equal("bank-b", W.Engine.Installed[bank].Content);
        Assert.Equal(1, W.Engine.Applies);

        var a2 = W.Store.Seed("A2", true, ("Weapons.bank", "bank-a2"));
        await M.RefreshAsync(Ct);
        Assert.False(W.Row(a2).Applied);
        await M.RemoveModAsync(b.Id, Ct);
        Assert.Empty(W.Engine.Installed);
        Assert.Equal([a2.Id], W.State.Mods.Select(r => r.Mod.Id));
        Assert.Equal(1, W.State.PendingChanges);
    }

    [Fact]
    public async Task Failed_removal_from_the_game_keeps_the_mod_in_the_library()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        W.Probe.FailAt = "engine.RemoveMod";
        W.Probe.MakeFailure = () => new DeploymentException("文件被占用，已全部撤销。");

        await Assert.ThrowsAsync<ManagerException>(() => M.RemoveModAsync(a.Id, Ct));
        Assert.Single(W.Store.Mods);
        Assert.Single(W.Engine.Installed);
        Assert.True(W.Row(a).Applied);
    }

    // ---- settings ----

    [Fact]
    public async Task Game_folder_cannot_change_while_mods_are_installed_in_the_old_one()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        var other = W.Game with { RootPath = Path.Combine(W.Root, "other") };
        W.Locator.Folders[other.RootPath] = other;
        await Start();
        await Apply();

        var notGame = await Assert.ThrowsAsync<ManagerException>(() => M.SetGameFolderAsync(Path.Combine(W.Root, "nothing")));
        Assert.Contains("没有找到", notGame.Message);
        var installed = await Assert.ThrowsAsync<ManagerException>(() => M.SetGameFolderAsync(other.RootPath));
        Assert.Contains("移除所有 mod", installed.Message);
        Assert.Equal(W.Game.RootPath, W.Store.Settings.GameRoot);
        Assert.Equal(W.Game, W.State.Game);

        await M.RestoreAllAsync(null, Ct);
        W.Engines.For(other).Interrupted = new DeploymentResult(0, 0, 0, 1, []);
        await M.SetGameFolderAsync(other.RootPath);
        Assert.Equal(other, W.State.Game);
        Assert.Equal(other.RootPath, W.Store.Settings.GameRoot);
        Assert.Contains(W.State.Notices, n => n.Contains("中断"));
        Assert.Equal(0, W.State.PendingChanges);
    }

    [Fact]
    public async Task Settings_saved_at_the_same_time_do_not_take_each_other_back()
    {
        await Start();
        // The second one is asked for while the first is still on its way, as after closing the settings quickly.
        using var writing = new ManualResetEventSlim();
        using var asked = new ManualResetEventSlim();
        W.Probe.OnHit = call =>
        {
            if (call != "store.SaveSettings" || writing.IsSet) return;
            writing.Set();
            Assert.True(asked.Wait(TimeSpan.FromSeconds(30)));
        };
        var first = M.UpdateSettingsAsync(s => s with { EnableAfterImport = false });
        Assert.True(writing.Wait(TimeSpan.FromSeconds(30), Ct));
        Assert.True(W.State.Settings.EnableAfterImport);
        var second = M.UpdateSettingsAsync(s => s with { HighestPriorityFirst = true });
        asked.Set();
        await Task.WhenAll(first, second);
        Assert.False(W.State.Settings.EnableAfterImport);
        Assert.True(W.State.Settings.HighestPriorityFirst);
    }

    [Fact]
    public async Task Settings_update_cannot_change_what_other_operations_own()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        var active = W.Store.Settings.ActiveProfileId;

        await M.UpdateSettingsAsync(_ => new AppSettings { EnableAfterImport = false, GameRoot = "/elsewhere", LastDeployedBuildId = "1" });
        Assert.False(W.State.Settings.EnableAfterImport);
        Assert.Equal(W.Game.RootPath, W.State.Settings.GameRoot);
        Assert.Equal("100", W.State.Settings.LastDeployedBuildId);
        Assert.Equal(active, W.State.Settings.ActiveProfileId);

        var error = await Assert.ThrowsAsync<ManagerException>(() => M.UpdateSettingsAsync(s => s with { LibraryRoot = Path.Combine(W.Root, "lib2") }));
        Assert.Contains("移除所有 mod", error.Message);
        Assert.Null(W.Store.Settings.LibraryRoot);
    }
}
