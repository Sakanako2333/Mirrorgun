using RonMods.Contracts;

namespace RonMods.Manager.Tests;

/// <summary>What is written is what the user was shown.</summary>
public class SeenPlanTests : TestBase
{
    /// <summary>The way the window sees it.</summary>
    private IModManager Ui => M;
    private Task ApplySeen() => Ui.ApplyAsync(W.State, null, Ct);
    private Task LaunchSeen() => Ui.ApplyAndLaunchAsync(W.State, null, Ct);

    [Fact]
    public async Task What_was_shown_is_applied_without_asking_again()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        await Start();
        var seen = W.State;
        await M.SetNotesAsync(a.Id, "note");
        await Ui.ApplyAsync(seen, null, Ct);
        await LaunchSeen();
        Assert.Equal((1, 1), (W.Engine.Applies, W.Locator.Launched));

        // Less to do than shown is no surprise.
        await M.SetEnabledAsync([a.Id, b.Id], false);
        W.Engine.Installed.Remove(W.Engine.Installed.Keys.First());
        await ApplySeen();
        Assert.Empty(W.Engine.Installed);
    }

    [Theory]
    [InlineData("steps")]
    [InlineData("drift")]
    [InlineData("blocked")]
    [InlineData("changed code")]
    public async Task Anything_new_is_shown_before_it_happens(string what)
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        if (what == "blocked") W.Store.Seed("Script", true, ("Mods/Foo/Scripts/main.lua", "c"), ("Mods/Foo/enabled.txt", ""));
        W.Inspector.ByOthers = new Ue4ssState(Ue4ssOwner.ByHand, Ue4ssLayout.New, "4.0.0", Ue4ssProblem.None);
        await Start();
        if (what != "blocked") await Apply();
        var target = Target(PakTarget(1, a, "a.pak"));
        switch (what)
        {
            case "steps": W.Engine.Installed[target] = W.Engine.Installed[target] with { Content = "overwritten" }; break;
            case "drift": W.Engine.Drift.Add(new DriftedFile(target, DriftKind.Changed, "A")); break;
            case "blocked": W.Inspector.ByOthers = Ue4ssState.None; break;
            case "changed code": W.Engine.PlayerSteps.Add(new PlayerFileStep(PlayerFileAction.Outdated, "Foo", "Scripts/main.lua")); break;
        }
        var applies = W.Engine.Applies;
        var seen = W.State;

        await Assert.ThrowsAsync<PlanChangedException>(() => Ui.ApplyAsync(seen, null, Ct));
        Assert.NotSame(seen, W.State);
        await Assert.ThrowsAsync<PlanChangedException>(() => Ui.ApplyAndLaunchAsync(seen, null, Ct));
        Assert.Equal((applies, 0), (W.Engine.Applies, W.Locator.Launched));

        // Now it has been shown.
        await LaunchSeen();
        Assert.Equal(1, W.Locator.Launched);
        await LaunchSeen();
        Assert.Equal(2, W.Locator.Launched);
    }

    [Fact]
    public async Task Records_changed_by_another_window_are_never_applied_over()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        var seen = W.State;
        W.Engine.AfterPreview = () => W.Engine.Records++;
        await Assert.ThrowsAsync<PlanChangedException>(() => Ui.ApplyAndLaunchAsync(seen, null, Ct));
        Assert.Equal((0, 0), (W.Engine.Applies, W.Locator.Launched));
        Assert.NotSame(seen, W.State);
        W.Engine.AfterPreview = () => W.Engine.Records++;
        await Assert.ThrowsAsync<PlanChangedException>(Apply);
        await LaunchSeen();
        Assert.Equal((1, 1), (W.Engine.Applies, W.Locator.Launched));
    }

    [Fact]
    public async Task Not_being_able_to_note_the_game_version_does_not_stop_the_launch()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        W.Probe.FailAt = "store.SaveSettings";
        W.Probe.MakeFailure = () => new IOException("settings.json 被另一个管理器窗口改动过。");
        await LaunchSeen();
        Assert.Equal((1, 1), (W.Engine.Applies, W.Locator.Launched));
        Assert.True(W.Row(a).Applied);
        Assert.Contains(W.State.Notices, n => n.Contains("已经应用好"));
    }

    [Fact]
    public async Task An_interrupted_run_is_not_touched_while_the_game_runs()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        W.Engine.Interrupted = new DeploymentResult(0, 0, 0, 0, []);
        W.Locator.Running = true;

        var state = await Start();
        Assert.Contains(state.Notices, n => n.Contains("退出游戏") && n.Contains("刷新"));
        await M.RefreshAsync(Ct);
        await M.UpdateSettingsAsync(s => s with { EnableAfterImport = false });
        await M.SetGameFolderAsync(W.Game.RootPath);
        foreach (var write in new Func<Task>[] { Apply, ApplySeen, LaunchSeen, () => M.RestoreAllAsync(null, Ct), () => M.RemoveModAsync(a.Id, Ct), () => M.FullResetAsync([], null, Ct),
            () => M.PutBackAsync("x", null, Ct), () => M.TakeOverUe4ssAsync(null, Ct), () => M.DeletePlayerFilesAsync("Foo", Ct) })
            Assert.Contains("退出游戏", (await Assert.ThrowsAsync<ManagerException>(write)).Message);
        Assert.Equal(0, W.Probe.Count("engine.Recover"));
        Assert.Equal(0, W.Probe.Count("engine.Preview"));

        W.Locator.Running = false;
        state = await M.RefreshAsync(Ct);
        Assert.Contains(state.Notices, n => n.Contains("已经自动处理"));
        Assert.Equal(1, W.Probe.Count("engine.Recover"));
        await ApplySeen();
        Assert.True(W.Row(a).Applied);
    }

    [Fact]
    public async Task Too_long_paths_block_only_their_mod()
    {
        var deep = W.Store.Seed("Deep", true, ("deep.pak", "X/d"), ("other.pak", "X/o"));
        var good = W.Store.Seed("Good", true, ("g.pak", "X/g"));
        W.Engine.TooLong = "deep";
        await Start();
        Assert.Equal(BlockReason.PathTooLong, W.Row(deep).Blocked?.Reason);
        Assert.Contains("deep.pak", W.Row(deep).Blocked!.Message);
        await LaunchSeen();
        Assert.Equal(good.Id, Assert.Single(W.Engine.Installed).Value.Id);
        Assert.True(W.Row(good).Applied);
        Assert.False(W.Row(deep).Applied);
    }

    /// <summary>
    /// C covers the deep file of B until D takes the dll of C. Then B is blocked for its path, and A must not go on waiting for it.
    /// </summary>
    [Fact]
    public async Task A_mod_that_drops_out_later_holds_no_dll_back()
    {
        const string win64 = GameFolders.Binaries + "/";
        ModPackage Dll(string name, string dll, params (string, string)[] more) => W.Store.Seed(name, true, [(win64 + dll, name), .. more]);
        var a = Dll("A", "version.dll");
        var b = Dll("B", "version.dll", ("Mods/Foo/Scripts/main.lua", "b"), ("Mods/Foo/enabled.txt", ""), ("Mods/Foo/deep.lua", "b"));
        var c = Dll("C", "winmm.dll", ("Mods/Foo/Scripts/main.lua", "c"), ("Mods/Foo/enabled.txt", ""));
        var d = Dll("D", "winmm.dll");
        await Start();
        await using (var session = await M.BeginImportAsync([W.Archive("UE4SS.zip", ScriptModTests.NewLoader)], Ct))
            await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
        W.Engine.TooLong = "deep";
        await M.RefreshAsync(Ct);
        Assert.Equal((null, BlockReason.PathTooLong, BlockReason.Conflict, null), (W.Row(a).Blocked?.Reason, W.Row(b).Blocked?.Reason, W.Row(c).Blocked?.Reason, W.Row(d).Blocked?.Reason));
    }

    [Fact]
    public async Task Too_long_paths_of_UE4SS_block_the_mods_that_need_it()
    {
        var script = W.Store.Seed("Script", true, ("Mods/Foo/Scripts/main.lua", "c"), ("Mods/Foo/enabled.txt", ""));
        var good = W.Store.Seed("Good", true, ("g.pak", "X/g"));
        await Start();
        await using (var session = await M.BeginImportAsync([W.Archive("UE4SS.zip", ScriptModTests.NewLoader)], Ct))
            await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
        W.Engine.TooLong = "Keybinds";
        await M.RefreshAsync(Ct);
        Assert.Contains("Keybinds", W.Row(script).Blocked?.Message);
        await ApplySeen();
        Assert.Equal(good.Id, Assert.Single(W.Engine.Installed).Value.Id);
    }

    /// <summary>One file that nobody may read: of a mod it keeps that mod out, of UE4SS those that need it, and of ronbank nobody.</summary>
    [Theory]
    [InlineData("g.pak")]
    [InlineData("Keybinds")]
    [InlineData("dsound.dll")]
    public async Task A_file_that_cannot_be_read_keeps_out_only_what_needs_it(string file)
    {
        var script = W.Store.Seed("Script", true, ("Mods/Foo/Scripts/main.lua", "c"), ("Mods/Foo/enabled.txt", ""));
        var one = W.Store.Seed("One", true, ("g.pak", "X/g"));
        var other = W.Store.Seed("Other", true, ("o.pak", "X/o"));
        var sound = W.Store.Seed("Sound", true, ("s.pak", "X/s"), ("ModBanks/Sound.bank", "s"));
        await Start();
        foreach (var archive in new[] { W.Archive("UE4SS.zip", ScriptModTests.NewLoader), W.Archive("ronbank.zip", RonbankTests.Loader) })
            await using (var session = await M.BeginImportAsync([archive], Ct))
                await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { TrustBankLoader = true }, false, null, Ct);
        W.Engine.Unreadable = file;
        await M.RefreshAsync(Ct);
        ModPackage[] blocked = file switch { "g.pak" => [one], "Keybinds" => [script], _ => [] };
        foreach (var mod in new[] { script, one, other, sound })
            Assert.Equal(blocked.Contains(mod) ? BlockReason.Unreadable : null, W.Row(mod).Blocked?.Reason);
        Assert.Equal(file == "dsound.dll", W.State.Notices.Any(n => n.Contains("ronbank 有文件读不了")));
        await ApplySeen();
        Assert.Equal(blocked.Length == 0, W.Engine.Installed.Values.Any(m => m.Id == one.Id) && W.Engine.Installed.Values.Any(m => m.Id == script.Id));
        Assert.True(W.Row(other).Applied);
        Assert.Equal(file != "dsound.dll", W.Engine.Installed.Keys.Any(t => t.RelativePath.EndsWith("dsound.dll", StringComparison.Ordinal)));
    }

    /// <summary>The list says so with the reasons in the preview; a skipped file is nothing to apply and no reason to ask again.</summary>
    [Fact]
    public async Task Skipped_files_reach_the_list_and_do_not_hold_up_the_launch()
    {
        var cache = W.Store.Seed("Cache", true, ("Map_WorldGen_1.sav", "c"));
        await Start();
        var seen = W.State;
        W.Engine.Occupied.Add(cache.Files[0].Target!);
        await Ui.ApplyAndLaunchAsync(seen, null, Ct);
        Assert.Equal((0, 1), (W.Engine.Applies, W.Locator.Launched));
        Assert.Equal((cache.Id, cache.Files[0].Target!), (W.State.Preview.Skipped.Single().ModId, W.State.Preview.Skipped.Single().Target));
        Assert.False(W.State.Preview.NeedsApply);
        Assert.Equal(BlockReason.NothingToInstall, W.Row(cache).Blocked?.Reason);
        Assert.Contains("已经有这张地图的缓存", W.Row(cache).Blocked!.Message);
        Assert.False(W.Row(cache).Applied);
    }

    [Fact]
    public async Task A_mod_that_is_damaged_in_the_library_is_not_left_out_silently()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        var seen = W.State;
        W.Engine.Occupied.Add(Target(PakTarget(1, a, "a.pak")));
        await Assert.ThrowsAsync<PlanChangedException>(() => Ui.ApplyAndLaunchAsync(seen, null, Ct));
        Assert.Equal(0, W.Locator.Launched);
        Assert.Equal(BlockReason.ReimportNeeded, W.Row(a).Blocked?.Reason);
        await LaunchSeen();
        await LaunchSeen();
        Assert.Equal(2, W.Locator.Launched);
    }
}
