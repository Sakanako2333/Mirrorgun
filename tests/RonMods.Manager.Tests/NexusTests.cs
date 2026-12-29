using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class NexusTests : TestBase
{
    private static UpdateInfo Newer(Guid mod, long file) => new(mod, UpdateStatus.UpdateAvailable, null,
        new NexusFile(file, 1, "f", "2", NexusFileCategory.Main, DateTimeOffset.UtcNow, 1, null, null), DateTimeOffset.UtcNow);

    private async Task<ModPackage> Linked(string name = "A", string address = "nexus/7")
    {
        var mod = W.Store.Seed(name, true, (name + ".pak", "X/" + name));
        if (M.State is null) await Start(); else await M.RefreshAsync(Ct);
        W.Nexus.AddPage(7);
        W.Nexus.AddPage(8);
        await M.LinkNexusAsync(mod.Id, address, Ct);
        return mod;
    }

    [Fact]
    public async Task Lookup_finds_the_mod_in_the_library_and_explains_bad_addresses()
    {
        var a = await Linked();
        var found = await M.LookupNexusAsync("nexus/7/70", Ct);
        Assert.Equal((a.Id, "https://nexus.test/7/70", "Page 7"), (found.InLibrary!.Id, found.FilePage.ToString(), found.Mod.Name));
        Assert.Null((await M.LookupNexusAsync("nexus/8", Ct)).InLibrary);
        Assert.Contains("地址", (await Assert.ThrowsAsync<ManagerException>(() => M.LookupNexusAsync("https://example.com", Ct))).Message);
        Assert.Contains("没有这个 Mod 页面", (await Assert.ThrowsAsync<ManagerException>(() => M.LookupNexusAsync("nexus/9", Ct))).Message);
        W.Nexus.Failure = new NexusException(NexusError.Offline, "连不上 Nexus。");
        Assert.Equal("连不上 Nexus。", (await Assert.ThrowsAsync<ManagerException>(() => M.LookupNexusAsync("nexus/7", Ct))).Message);
    }

    [Fact]
    public async Task Link_keeps_file_data_on_the_same_page_and_clears_it_for_another()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        W.Store.UpdateMod(a with { Source = new ModSource("a.zip", "sha", 7, "1.2", DateTimeOffset.UnixEpoch) });
        await Start();
        W.Nexus.AddPage(7);
        W.Nexus.AddPage(8);
        W.Nexus.AddPage(9, available: false);

        await M.LinkNexusAsync(a.Id, "nexus/7/70", Ct);
        Assert.Equal(new ModSource("a.zip", "sha", 7, "1.2", DateTimeOffset.UnixEpoch) { NexusFileId = 70 }, W.Row(a).Mod.Source);
        await M.LinkNexusAsync(a.Id, "nexus/8", Ct);
        Assert.Equal(new ModSource("a.zip", "sha", 8, null, null), W.Row(a).Mod.Source);
        await Assert.ThrowsAsync<ManagerException>(() => M.LinkNexusAsync(a.Id, "nexus/9", Ct));
        await Assert.ThrowsAsync<ManagerException>(() => M.LinkNexusAsync(a.Id, "", Ct));
        Assert.Equal(8, W.Row(a).Mod.Source.NexusModId);
        await M.LinkNexusAsync(a.Id, null, Ct);
        Assert.Null(W.Row(a).Mod.Source.NexusModId);
        Assert.Null(M.GetNexusPage(a.Id));
    }

    [Fact]
    public async Task Linking_works_while_Nexus_cannot_be_reached()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        W.Nexus.Failure = new NexusException(NexusError.Offline, "连不上 Nexus。");
        await M.LinkNexusAsync(a.Id, "nexus/7", Ct);
        Assert.Equal(7, W.Row(a).Mod.Source.NexusModId);
        Assert.Contains(M.State!.Notices, n => n.Contains("连不上 Nexus"));

        W.Nexus.Failure = new NexusException(NexusError.NotFound, "没有这个页面。");
        await Assert.ThrowsAsync<ManagerException>(() => M.LinkNexusAsync(a.Id, "nexus/8", Ct));
        Assert.Equal(7, W.Row(a).Mod.Source.NexusModId);
    }

    [Fact]
    public async Task A_slow_link_request_does_not_undo_a_later_one_or_block_the_app()
    {
        var a = await Linked();
        W.Nexus.Hold = new TaskCompletionSource();
        W.Nexus.Asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = M.LinkNexusAsync(a.Id, "nexus/8", Ct);
        await W.Nexus.Asked.Task.WaitAsync(Ct);
        await M.LinkNexusAsync(a.Id, null, Ct);
        W.Nexus.Hold.SetResult();
        await slow;
        Assert.Null(W.Row(a).Mod.Source.NexusModId);
    }

    [Fact]
    public async Task Results_are_kept_by_id_and_do_not_wipe_notices()
    {
        var a = await Linked("A");
        var b = await Linked("B");
        W.Store.Seed("C", false, ("c.pak", "X/c"));
        W.Engine.Warnings.Add("一个提醒");
        await Apply();
        // Another order than asked, and one mod without an answer.
        W.Nexus.Check = mods => { Assert.Equal(2, mods.Count); return [Newer(b.Id, 80)]; };
        await M.CheckUpdatesAsync(Ct);

        Assert.Equal([b.Id], W.State.Updates.Keys);
        Assert.Contains("一个提醒", W.State.Notices);
        Assert.Equal("https://nexus.test/7/80", M.GetNexusPage(b.Id)!.ToString());
        Assert.Equal("https://nexus.test/7/", M.GetNexusPage(a.Id)!.ToString());

        await Start();
        Assert.Single(W.State.Updates);
        W.Nexus.Failure = new NexusException(NexusError.Offline, "连不上 Nexus。");
        Assert.Equal("连不上 Nexus。", (await Assert.ThrowsAsync<ManagerException>(() => M.CheckUpdatesAsync(Ct))).Message);
        Assert.Single(W.State.Updates);
    }

    [Fact]
    public async Task Mods_removed_or_relinked_during_a_check_get_no_result()
    {
        var gone = await Linked("A");
        var moved = await Linked("B");
        var stays = await Linked("C");
        W.Nexus.Asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = W.Nexus.Hold = new TaskCompletionSource();
        W.Nexus.Check = mods => mods.Select(m => Newer(m.Id, 1)).ToArray();
        var check = M.CheckUpdatesAsync(Ct);
        await W.Nexus.Asked.Task.WaitAsync(Ct);
        W.Nexus.Hold = null;
        await M.RemoveModAsync(gone.Id, Ct);
        await M.LinkNexusAsync(moved.Id, "nexus/8", Ct);
        Assert.False(check.IsCompleted);
        hold.SetResult();
        await check;
        Assert.Equal([stays.Id], W.State.Updates.Keys);
    }

    [Fact]
    public async Task Without_links_nothing_is_requested()
    {
        await Assert.ThrowsAsync<ManagerException>(() => M.CheckUpdatesAsync(Ct));
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await M.CheckUpdatesAsync(Ct);
        Assert.Equal(0, W.Nexus.Checks);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(7)]
    public async Task Update_by_import_keeps_the_link_and_drops_the_old_result(int? idInName)
    {
        var a = await Linked("A", "nexus/7/70");
        W.Nexus.Check = mods => [Newer(a.Id, 71)];
        await M.CheckUpdatesAsync(Ct);
        Assert.Single(W.State.Updates);

        W.Analyzer.NexusId = idInName;
        W.Analyzer.NexusVersion = idInName is null ? null : "2.0";
        W.Analyzer.NexusUploadedAt = idInName is null ? null : DateTimeOffset.UnixEpoch;
        await using var session = await M.BeginImportAsync([W.Archive("A.zip", ("A.pak", "X/new"))], Ct);
        await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), true, null, Ct);

        var source = W.Row(a).Mod.Source;
        Assert.Equal((7, null, W.Analyzer.NexusVersion, W.Analyzer.NexusUploadedAt), (source.NexusModId, source.NexusFileId, source.NexusVersion, source.NexusUploadedAt));
        Assert.Empty(W.State.Updates);
    }

    [Fact]
    public async Task Results_are_announced_on_the_callers_context()
    {
        var a = await Linked();
        W.Nexus.Check = _ => [Newer(a.Id, 1)];
        var posted = 0;
        var context = new CountingContext(() => posted++);
        var events = 0;
        M.StateChanged += (_, _) => events++;
        var before = SynchronizationContext.Current;
        Task check;
        SynchronizationContext.SetSynchronizationContext(context);
        try { check = M.CheckUpdatesAsync(Ct); }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
        await check;
        Assert.Equal((1, 1), (posted, events));
    }

    private sealed class CountingContext(Action posted) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { posted(); d(state); }
    }

    [Fact]
    public async Task Start_can_run_again_to_find_the_game()
    {
        WithoutGame();
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        Assert.Null(W.State.Game);
        W.Locator.Detected = W.Game;
        await Start();
        Assert.Equal(W.Game, W.State.Game);
        await Apply();
        await Start();
        Assert.True(W.Row(a).Applied);
        Assert.Equal(1, W.Probe.Count("engines.Create"));

        W.Probe.FailAt = "store.Load";
        W.Probe.MakeFailure = () => new NotSupportedException("数据来自更新的版本。");
        await Assert.ThrowsAsync<ManagerException>(Start);
        Assert.Contains("更新的版本", (await Assert.ThrowsAsync<ManagerException>(Apply)).Message);
        W.Probe.FailAt = null;
        await Start();
        await Apply();
    }
}
