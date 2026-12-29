using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class GroupTests : TestBase
{
    [Fact]
    public async Task Groups_load_after_the_mods_and_the_switch_follows_the_active_profile()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", false, ("b.pak", "X/b"));
        W.Groups.Disk.Add(new ModGroup(Guid.NewGuid(), "G", [a.Id, Guid.NewGuid(), b.Id]));
        W.Groups.Disk.Add(new ModGroup(Guid.NewGuid(), "Empty", []));
        W.Groups.LoadWarnings = ["分组文件已恢复"];
        await Start();

        Assert.True(W.Groups.LastKnown.SetEquals([a.Id, b.Id]));
        Assert.Contains("分组文件已恢复", W.State.Notices);
        var row = W.State.Groups[0];
        Assert.Equal((GroupSwitch.Partial, 1), (row.Switch, row.EnabledCount));
        Assert.Equal([a.Id, b.Id], row.Group.ModIds);
        Assert.Equal(GroupSwitch.Empty, W.State.Groups[1].Switch);

        var events = 0;
        M.StateChanged += (_, _) => events++;
        await M.SetGroupEnabledAsync(row.Group.Id, true);
        Assert.Equal(1, events);
        Assert.Equal(1, W.Probe.Count("store.SaveProfile"));
        Assert.Equal(GroupSwitch.On, W.State.Groups[0].Switch);
        Assert.Empty(W.Engine.Installed);
        await M.SetGroupEnabledAsync(row.Group.Id, false);
        Assert.Equal(GroupSwitch.Off, W.State.Groups[0].Switch);
    }

    [Fact]
    public async Task Editing_groups_changes_only_groups()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        await Start();
        var one = await M.CreateGroupAsync("One", [a.Id]);
        var two = await M.CreateGroupAsync("Two", [b.Id]);
        await M.AddToGroupAsync(two.Id, [a.Id]);
        Assert.Equal([0, 2], W.State.Groups.Select(g => g.Group.ModIds.Count));
        await M.RemoveFromGroupAsync([b.Id]);
        await M.RenameGroupAsync(two.Id, "Zwei");
        Assert.Equal([a.Id], W.State.Groups.Single(g => g.Group.Name == "Zwei").Group.ModIds);

        var taken = await Assert.ThrowsAsync<ManagerException>(() => M.RenameGroupAsync(two.Id, "One"));
        Assert.Contains("已经有名为", taken.Message);
        await Assert.ThrowsAsync<ManagerException>(() => M.CreateGroupAsync("X", [Guid.NewGuid()]));

        await M.RemoveModAsync(a.Id, Ct);
        Assert.All(W.State.Groups, g => Assert.Empty(g.Group.ModIds));
        Assert.All(W.Groups.Disk, g => Assert.Empty(g.ModIds));

        await M.DeleteGroupAsync(one.Id);
        await M.DeleteGroupAsync(two.Id);
        Assert.Empty(W.State.Groups);
        Assert.True(W.Row(b).Enabled);
        await Assert.ThrowsAsync<ManagerException>(() => M.DeleteGroupAsync(two.Id));
        await Assert.ThrowsAsync<ManagerException>(() => M.SetGroupEnabledAsync(two.Id, true));
    }

    [Fact]
    public async Task Broken_groups_never_stop_start_apply_or_remove()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        W.Probe.FailAt = "groups.Load";
        await Start();
        Assert.Contains(W.State.Notices, n => n.Contains("分组"));
        Assert.Empty(W.State.Groups);
        await Apply();
        Assert.True(W.Row(a).Applied);
        await Assert.ThrowsAsync<ManagerException>(() => M.CreateGroupAsync("G", [a.Id]));

        // Readable again: the next group operation works without a restart.
        W.Probe.FailAt = null;
        await M.CreateGroupAsync("G", [a.Id]);
        Assert.Single(W.State.Groups);

        W.Probe.FailAt = "groups.RemoveMods";
        W.Probe.MakeFailure = () => new NotSupportedException("分组文件由更新版本保存。");
        await M.RemoveModAsync(a.Id, Ct);
        Assert.Empty(W.State.Mods);
        Assert.Empty(W.State.Groups[0].Group.ModIds);
    }

    [Fact]
    public async Task Groups_changed_by_another_window_are_read_again()
    {
        await Start();
        W.Groups.Disk.Add(new ModGroup(Guid.NewGuid(), "Theirs", []));
        W.Probe.FailAt = "groups.Create";
        W.Probe.MakeFailure = () => new IOException("分组已在另一个窗口中修改。");
        var error = await Assert.ThrowsAsync<ManagerException>(() => M.CreateGroupAsync("Mine", []));
        Assert.Contains("再操作一次", error.Message);
        Assert.Equal("Theirs", Assert.Single(W.State.Groups).Group.Name);

        W.Probe.MakeFailure = () => new UnauthorizedAccessException("Access denied");
        error = await Assert.ThrowsAsync<ManagerException>(() => M.CreateGroupAsync("Mine", []));
        Assert.Contains("没有权限", error.Message);
    }

    // ---- export ----

    [Fact]
    public async Task Export_uses_load_order_and_names_mods_without_files_first()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        var doc = W.Store.Seed("Doc", false, ("readme.txt", "hi"));
        await Start();
        await M.SetOrderAsync([b.Id, a.Id, doc.Id]);
        var group = await M.CreateGroupAsync("G", [a.Id, b.Id, doc.Id]);

        var error = await Assert.ThrowsAsync<ManagerException>(() => M.ExportGroupAsync(group.Id, "x.ronpack", null, Ct));
        Assert.Contains("“Doc”", error.Message);
        Assert.DoesNotContain("“A”", error.Message);
        Assert.Equal(0, W.Probe.Count("packs.Export"));

        await M.RemoveFromGroupAsync([doc.Id]);
        await M.ExportGroupAsync(group.Id, "x.ronpack", null, Ct);
        Assert.Equal(("G", "100"), (W.Packs.Exported.Group, W.Packs.Exported.Build));
        Assert.Equal(["B", "A"], W.Packs.Exported.Mods);
        Assert.Equal(["X/b", "X/a"], W.Packs.Exported.Contents);
        Assert.False(W.Packs.WithNotes);
        await M.ExportGroupAsync(group.Id, "x.ronpack", null, Ct, withNotes: true);
        Assert.True(W.Packs.WithNotes);
        await M.ExportProfileAsync(W.State.ActiveProfile.Id, "x.ronpack", null, Ct);
        Assert.False(W.Packs.WithNotes);
        await M.ExportProfileAsync(W.State.ActiveProfile.Id, "x.ronpack", null, Ct, withNotes: true);
        Assert.True(W.Packs.WithNotes);
    }

    [Fact]
    public async Task During_an_export_only_its_mods_are_protected()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        await Start();
        var group = await M.CreateGroupAsync("G", [a.Id]);
        W.Packs.HoldExport = new TaskCompletionSource();
        using var cancel = new CancellationTokenSource();
        var export = M.ExportGroupAsync(group.Id, "x.ronpack", null, cancel.Token);
        await W.Packs.ExportStarted.Task.WaitAsync(Ct);

        var refused = await Assert.ThrowsAsync<ManagerException>(() => M.RemoveModAsync(a.Id, Ct));
        Assert.Contains("正在导出", refused.Message);
        await using (var update = await M.BeginImportAsync([W.Archive("A.zip", ("a.pak", "X/a2"))], Ct))
            await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(update, ImportChoices.Defaults(update.Analysis), true, null, Ct));
        await M.SetEnabledAsync([a.Id], false);
        await Apply();
        await M.RemoveModAsync(b.Id, Ct);
        Assert.False(export.IsCompleted);

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export);
        await M.RemoveModAsync(a.Id, Ct);
        Assert.Empty(W.State.Mods);
    }
}
