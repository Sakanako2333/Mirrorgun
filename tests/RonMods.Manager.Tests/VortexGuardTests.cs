using RonMods.Contracts;

namespace RonMods.Manager.Tests;

/// <summary>Vortex deployed after the window was drawn, so only the manager can notice before it writes.</summary>
public class VortexGuardTests : TestBase
{
    private string _manifest = string.Empty;

    private void Deploy()
    {
        _manifest = Path.Combine(W.Game.RootPath, GameFolders.Paks, "vortex.deployment.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_manifest)!);
        File.WriteAllText(_manifest, """{"files":[]}""");
        W.Inspector.Findings.Add(new(EnvironmentFindingKind.VortexManaged, IssueSeverity.Warning, "v", [_manifest]));
    }

    private int Writes => new[] { "engine.Apply", "engine.RestoreAll", "engine.RemoveMod", "engine.SetAside", "engine.PutBack" }.Sum(W.Probe.Count);

    private async Task<(ModPackage Installed, string SetAside)> Prepared()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        W.Store.Seed("B", false, ("b.pak", "X/b"));
        await Start();
        await Apply();
        var foreign = GameFolders.Paks + "/old_P.pak";
        Directory.CreateDirectory(Path.Combine(W.Game.RootPath, GameFolders.Paks));
        File.WriteAllText(Path.Combine(W.Game.RootPath, foreign), "x");
        W.Inspector.ForeignPaks.Add(foreign);
        await M.FullResetAsync([foreign], null, Ct);
        const string aside = "one";
        W.Engine.Aside.Add(new SetAsideEntry(aside, DateTimeOffset.UtcNow, [foreign], 1, "/aside"));
        W.Inspector.ForeignPaks.Clear();
        await M.SwitchProfileAsync(W.State.Profiles.First(p => p.Enabled.Contains(a.Id)).Id);
        await Apply();
        await M.SetEnabledAsync([.. W.State.Mods.Select(m => m.Mod.Id)], true);
        return (a, aside);
    }

    [Fact]
    public async Task Nothing_in_the_game_is_changed_while_mods_of_Vortex_are_there()
    {
        var (installed, aside) = await Prepared();
        Deploy();
        var seen = W.State;
        var (writes, launches) = (Writes, W.Probe.Count("locator.Launch"));
        foreach (var (name, action) in new (string, Func<Task>)[]
        {
            ("apply", () => M.ApplyAsync(seen, null, Ct)), ("launch", () => M.ApplyAndLaunchAsync(seen, null, Ct)), ("restore", () => M.RestoreAllAsync(null, Ct)),
            ("reset", () => M.FullResetAsync([], null, Ct)), ("remove", () => M.RemoveModAsync(installed.Id, Ct)), ("put back", () => M.PutBackAsync(aside, null, Ct)),
        })
        {
            var error = await Assert.ThrowsAsync<ManagerException>(action);
            Assert.True(error.Message.Contains("Vortex") && error.Message.Contains("没有被改动"), $"{name}: {error.Message}");
        }
        Assert.Equal((writes, launches), (Writes, W.Probe.Count("locator.Launch")));
        Assert.Equal(2, W.State.Mods.Count);
        // The window learns of it and can cover itself.
        Assert.True(VortexRecords.Lock(VortexRecords.In(W.State.Environment), W.State.Settings));
    }

    [Fact]
    public async Task Left_over_records_that_the_player_unlocked_do_not_count_until_Vortex_deploys_again()
    {
        var (installed, aside) = await Prepared();
        Deploy();
        await M.UpdateSettingsAsync(s => s with { IgnoredVortexRecords = VortexRecords.NameOf([_manifest]) });
        await Apply();
        await M.PutBackAsync(aside, null, Ct);
        await M.RemoveModAsync(installed.Id, Ct);
        await M.RestoreAllAsync(null, Ct);

        File.SetLastWriteTimeUtc(_manifest, DateTime.UtcNow.AddMinutes(5));
        await Assert.ThrowsAsync<ManagerException>(() => M.RestoreAllAsync(null, Ct));
    }

    [Fact]
    public async Task The_game_can_still_be_started_when_there_is_nothing_to_apply_and_a_mod_that_is_not_installed_can_be_removed()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", false, ("b.pak", "X/b"));
        await Start();
        await Apply();
        Deploy();
        await M.ApplyAndLaunchAsync(null, Ct);
        Assert.Equal(1, W.Probe.Count("locator.Launch"));
        await M.RemoveModAsync(b.Id, Ct);
        Assert.Single(W.State.Mods);
    }

    [Fact]
    public async Task An_interrupted_run_is_left_alone_until_the_mods_of_Vortex_are_gone()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        W.Engine.Interrupted = new DeploymentResult(0, 0, 1, 0, []);
        Deploy();

        var state = await Start();
        Assert.True(state.InterruptedRunWaits);
        Assert.True(VortexRecords.Lock(VortexRecords.In(state.Environment), state.Settings));
        Assert.Contains(state.Notices, n => n.Contains("中断") && n.Contains("Vortex"));
        foreach (var action in new Func<Task>[] { () => M.RefreshAsync(Ct), () => Assert.ThrowsAsync<ManagerException>(Apply), () => Assert.ThrowsAsync<ManagerException>(() => M.RestoreAllAsync(null, Ct)) })
            await action();
        Assert.NotNull(W.Engine.Interrupted);
        Assert.Equal((0, 0), (W.Probe.Count("engine.Recover"), Writes));

        File.Delete(_manifest);
        W.Inspector.Findings.Clear();
        state = await M.RefreshAsync(Ct);
        Assert.False(state.InterruptedRunWaits);
        Assert.Null(W.Engine.Interrupted);
        Assert.Contains(state.Notices, n => n.Contains("已经自动处理"));
        await Apply();
        Assert.All(W.State.Mods, m => Assert.True(m.Applied));
    }

    [Fact]
    public async Task Saying_that_Vortex_is_uninstalled_settles_the_interrupted_run()
    {
        W.Engine.Interrupted = new DeploymentResult(0, 0, 1, 0, []);
        Deploy();
        await Start();
        await M.UpdateSettingsAsync(s => s with { IgnoredVortexRecords = VortexRecords.NameOf([_manifest]) });
        Assert.Null(W.Engine.Interrupted);
        Assert.False(W.State.InterruptedRunWaits);
    }
}
