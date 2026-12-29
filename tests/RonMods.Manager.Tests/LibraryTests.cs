using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class LibraryTests : TestBase
{
    private string Away => W.Store.LibraryRoot + "-away";
    private void Disconnect() => Directory.Move(W.Store.LibraryRoot, Away);
    private void Connect() => Directory.Move(Away, W.Store.LibraryRoot);
    private Task Choose(string folder) => M.UpdateSettingsAsync(s => s with { LibraryRoot = Path.Combine(W.Root, folder) });

    [Fact]
    public async Task The_store_decides_about_a_library_with_mods_and_its_real_path_is_used()
    {
        var old = W.Store.Seed("Old", true, ("a.pak", "X/a"));
        await Start();
        var found = old with { Id = Guid.NewGuid(), Name = "Found" };
        W.Groups.Disk.Add(new ModGroup(Guid.NewGuid(), "G", [found.Id, old.Id]));
        W.Store.LibraryRefusal = "Mod 库里还有 Mod，设置没有保存。";
        Assert.Equal("Mod 库里还有 Mod，设置没有保存。", (await Assert.ThrowsAsync<ManagerException>(() => Choose("new"))).Message);
        Assert.Null(W.State.Settings.LibraryRoot);

        W.Store.LibraryRefusal = null;
        W.Store.FoundInNewLibrary = [found];
        var engines = W.Probe.Count("engines.Create");
        await Choose("new");
        Assert.Equal(Path.Combine(W.Root, "new", IAppPaths.LibraryFolderName), W.State.LibraryRoot);
        Assert.Equal(W.State.LibraryRoot, W.State.Settings.LibraryRoot);
        Assert.Equal(engines + 1, W.Probe.Count("engines.Create"));
        Assert.Equal(W.State.LibraryRoot, W.Engines.LastLibrary);
        Assert.Equal(["Found"], W.State.Mods.Select(r => r.Mod.Name));
        Assert.Equal([found.Id], W.State.Groups.Single().Group.ModIds);
        Assert.Contains("新的 Mod 库已经读取", W.State.Notices);
        await M.SetNotesAsync(found.Id, "x");
        Assert.DoesNotContain("新的 Mod 库已经读取", W.State.Notices);
    }

    [Fact]
    public async Task Installed_mods_hold_the_library_in_place_only_while_it_can_be_used()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        Assert.Contains("移除所有 Mod", (await Assert.ThrowsAsync<ManagerException>(() => Choose("new"))).Message);
        Disconnect();
        await Choose("new");
        Assert.Equal(Path.Combine(W.Root, "new", IAppPaths.LibraryFolderName), W.State.LibraryRoot);
        Assert.Single(W.Engine.Installed);
    }

    [Fact]
    public async Task While_the_library_is_away_nothing_is_changed_and_nothing_looks_broken()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", false, ("b.pak", "X/b"));
        await Start();
        await Apply();
        var group = await M.CreateGroupAsync("G", [a.Id]);
        var pack = W.Packs.Add(W.Root, "P", ("N", null, [("n.pak", "X/n")]));
        var preview = await M.ReadPackAsync(pack, Ct);
        await using var session = await M.BeginImportAsync([W.Archive("New.zip", ("n.pak", "X/n"))], Ct);
        Disconnect();

        var state = await M.RefreshAsync(Ct);
        Assert.Contains(state.Notices, n => n.Contains(W.Store.LibraryRoot) && n.Contains("接好硬盘"));
        Assert.Single(state.Notices);
        Assert.Equal(0, state.PendingChanges);
        Assert.Empty(state.Conflicts.Unreadable);
        Assert.All(state.Mods, r => Assert.True(r.Applied));
        await M.SetEnabledAsync([a.Id], false);
        Assert.False(W.Row(a).Applied);

        foreach (var write in new Func<Task>[]
        {
            Apply, () => M.ApplyAndLaunchAsync(null, Ct), () => M.RemoveModAsync(a.Id, Ct), () => M.RemoveModAsync(b.Id, Ct),
            () => M.ExportGroupAsync(group.Id, "x.ronpack", null, Ct), () => M.ReadPackAsync(pack, Ct), () => M.ImportPackAsync(preview, "P", true, false, null, Ct),
            () => M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct),
        })
            Assert.Contains("找不到 Mod 库文件夹", (await Assert.ThrowsAsync<ManagerException>(write)).Message);
        Assert.Single(W.Engine.Installed);
        Assert.Equal(1, W.Engine.Applies);
        Assert.Equal(0, W.Locator.Launched);
        Assert.Equal(2, W.Store.Mods.Count);

        Connect();
        var loads = W.Probe.Count("store.Load");
        state = await M.RefreshAsync(Ct);
        Assert.Equal(loads + 1, W.Probe.Count("store.Load"));
        Assert.Empty(state.Notices);
        Assert.Equal(1, state.PendingChanges);
        await Apply();
        Assert.Empty(W.Engine.Installed);
    }

    [Fact]
    public async Task Restoring_works_without_the_library()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        Disconnect();
        await M.RestoreAllAsync(null, Ct);
        Assert.Empty(W.Engine.Installed);
    }

    [Fact]
    public async Task Restore_warning_is_set_only_while_the_library_is_unreadable()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        Assert.Null((await Start()).RestoreWarning);
        Disconnect();
        Assert.Contains("备份", (await M.RefreshAsync(Ct)).RestoreWarning);
        Connect();
        Assert.Null((await M.RefreshAsync(Ct)).RestoreWarning);
    }

    [Fact]
    public async Task A_library_that_is_back_can_be_used_after_a_refresh_whatever_was_done_before()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        Disconnect();
        Assert.Contains((await Start()).Notices, n => n.Contains("接好硬盘"));
        Connect();
        await M.SetEnabledAsync([a.Id], false);
        await M.SetEnabledAsync([a.Id], true);
        Assert.NotNull(W.State.RestoreWarning);
        var state = await M.RefreshAsync(Ct);
        Assert.Empty(state.Notices);
        Assert.Equal((null, 1), (state.RestoreWarning, state.PendingChanges));
        await Import("New.zip");
        await Apply();
        Assert.Equal(2, W.Engine.Installed.Count);
        var loads = W.Probe.Count("store.Load");
        await M.RefreshAsync(Ct);
        Assert.Equal(loads, W.Probe.Count("store.Load"));
    }

    [Fact]
    public async Task A_library_that_another_window_moved_is_read_again_although_the_old_folder_looks_fine()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await M.RefreshAsync(Ct);
        var (loads, made) = (W.Probe.Count("store.Load"), W.Probe.Count("engines.Create"));
        W.Engines.Left = W.Store.LibraryRoot;
        await M.RefreshAsync(Ct);
        // The engine from before the move refuses to work, even if the settings name the same folder again.
        Assert.Equal((loads + 1, made + 1), (W.Probe.Count("store.Load"), W.Probe.Count("engines.Create")));
        await M.SetGameFolderAsync(W.State.Game!.RootPath);
        Assert.Equal(loads + 2, W.Probe.Count("store.Load"));
    }

    [Fact]
    public async Task Only_an_unfinished_move_makes_the_start_wait_for_other_windows()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        (W.Engines.Held, W.Store.MoveUnfinished) = (true, true);
        var loads = W.Probe.Count("store.Load");
        Assert.Contains("另一个管理器窗口", (await Assert.ThrowsAsync<ManagerException>(Start)).Message);
        Assert.Equal(loads, W.Probe.Count("store.Load"));
        W.Engines.Held = false;
        await Start();
        Assert.Equal((2, loads + 1), (W.Probe.Count("engines.Hold"), W.Probe.Count("store.Load")));
        await Start();
        Assert.Equal((2, loads + 2), (W.Probe.Count("engines.Hold"), W.Probe.Count("store.Load")));
    }

    [Fact]
    public async Task Another_library_is_used_only_on_request()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        W.Store.Problem = "这里现在是另一个 Mod 库。";
        W.Store.IsOtherLibrary = true;
        Assert.True((await Start()).OtherLibraryFound);
        Assert.Contains("另一个 Mod 库", (await Assert.ThrowsAsync<ManagerException>(Apply)).Message);
        Assert.True((await M.RefreshAsync(Ct)).OtherLibraryFound);
        Assert.Equal(0, W.Probe.Count("store.AdoptLibrary"));

        var groups = W.Probe.Count("groups.Load");
        await M.AdoptLibraryAsync();
        Assert.False(W.State.OtherLibraryFound);
        Assert.Equal(["已经改用现在的 Mod 库"], W.State.Notices);
        Assert.Equal(groups + 1, W.Probe.Count("groups.Load"));
        await Apply();
        // Nothing to adopt any more.
        await M.AdoptLibraryAsync();
        Assert.Equal(1, W.Probe.Count("store.AdoptLibrary"));
    }

    private async Task Import(string name)
    {
        await using var session = await M.BeginImportAsync([W.Archive(name, ("n.pak", "X/n"))], Ct);
        await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
    }
}
