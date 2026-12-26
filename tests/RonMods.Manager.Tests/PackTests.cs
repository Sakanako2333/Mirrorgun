using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class PackTests : TestBase
{
    private string[] Leftovers() => Directory.Exists(W.Store.StagingRoot) ? Directory.GetFileSystemEntries(W.Store.StagingRoot) : [];

    private sealed class Log : IProgress<OperationProgress>
    {
        public List<OperationProgress> All { get; } = [];
        public void Report(OperationProgress value) => All.Add(value);
    }

    [Fact]
    public async Task Preview_compares_content_and_unpacks_only_candidates()
    {
        W.Store.Seed("Mine", true, ("sub/a.pak", "X/a"));
        W.Store.Seed("Other", true, ("b.pak", "X/b"));
        await Start();
        // Same files under other library paths; same size but other content; same name but other files; unknown.
        var path = W.Packs.Add(W.Root, "P", ("Theirs", null, [("a.pak", "X/a"), ("readme.txt", "hello")]), ("OTHER", null, [("b.pak", "X/c")]),
            ("Mine", null, [("a.pak", "X/longer")]), ("New", null, [("n.pak", "X/n")]));
        Assert.True(M.IsPack(path));
        Assert.False(M.IsPack(path + "x"));

        var preview = await M.ReadPackAsync(path, Ct);
        Assert.Equal([PackModStatus.AlreadyInLibrary, PackModStatus.OtherVersionInLibrary, PackModStatus.OtherVersionInLibrary, PackModStatus.New], preview.Mods.Select(m => m.Status));
        Assert.Equal(["Mine", "Other", "Mine", null], preview.Mods.Select(m => m.Existing));
        Assert.Equal([0, 1], W.Packs.Extracted);
        Assert.Empty(Leftovers());
        Assert.Equal(2, W.Store.Mods.Count);

        var damaged = await Assert.ThrowsAsync<ManagerException>(() => M.ReadPackAsync("nope", Ct));
        Assert.Equal("这个分组文件已损坏。", damaged.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Import_adds_new_mods_in_order_reuses_the_rest_and_makes_the_group(bool enable)
    {
        var mine = W.Store.Seed("Mine", false, ("a.pak", "X/a"));
        var grouped = W.Store.Seed("Grouped", false, ("g.pak", "X/g"));
        await Start();
        var profile = await M.CreateProfileAsync("Second", false);
        await M.CreateGroupAsync("P", [grouped.Id]);
        var path = W.Packs.Add(W.Root, "P", ("N1", 5, [("n1.pak", "X/n1")]), ("A", null, [("a.pak", "X/a")]), ("G", null, [("g.pak", "X/g")]), ("N2", null, [("n2.pak", "X/n2")]));
        var preview = await M.ReadPackAsync(path, Ct);
        var events = 0;
        M.StateChanged += (_, _) => events++;
        var log = new Log();

        var result = await M.ImportPackAsync(preview, " P ", enable, false, log, Ct);

        Assert.Equal((2, 2, "P (2)"), (result.Added, result.Reused, result.Group.Name));
        Assert.Equal(["Mine", "Grouped", "N1", "N2"], W.State.Mods.Select(r => r.Mod.Name));
        var n1 = W.State.Mods[2].Mod;
        Assert.Equal((5, "note N1", "2.0"), (n1.Source.NexusModId, n1.Notes, n1.Version));
        Assert.Equal([n1.Id, mine.Id, W.State.Mods[3].Mod.Id], result.Group.ModIds);
        Assert.Contains(result.Warnings, w => w.Contains("“Grouped”") && w.Contains("“P”"));
        Assert.Contains(result.Warnings, w => w.Contains("“P (2)”"));
        Assert.Contains(result.Warnings, w => w.Contains("加载顺序"));
        Assert.Equal(enable, W.State.Mods.All(r => r.Enabled));
        Assert.Equal(!enable, W.State.Mods.All(r => !r.Enabled));
        Assert.Empty(W.State.Profiles.Single(p => p.Id == profile.Id).Enabled);
        Assert.Equal(1, events);
        Assert.Empty(Leftovers());
        Assert.Equal(preview.Contents.TotalSize, log.All[^1].Done);
        Assert.All(log.All, p => Assert.Equal(preview.Contents.TotalSize, p.Total));
    }

    [Fact]
    public async Task Importing_the_same_pack_again_uses_the_existing_group()
    {
        await Start();
        var path = W.Packs.Add(W.Root, "P", ("N", null, [("n.pak", "X/n")]));
        var first = await M.ImportPackAsync(await M.ReadPackAsync(path, Ct), "P", false, false, null, Ct);
        var again = await M.ImportPackAsync(await M.ReadPackAsync(path, Ct), "P", false, false, null, Ct);
        Assert.Equal((first.Group.Id, 0, 1), (again.Group.Id, again.Added, again.Reused));
        Assert.Single(again.Warnings);
        Assert.Single(W.State.Mods);
        Assert.Single(W.State.Groups);
    }

    [Theory]
    [InlineData("packs.Extract")]
    [InlineData("store.AddMod")]
    [InlineData("groups.Create")]
    [InlineData("store.SaveProfile")]
    public async Task A_failed_import_leaves_nothing_behind(string stage)
    {
        var mine = W.Store.Seed("Mine", false, ("a.pak", "X/a"));
        await Start();
        var path = W.Packs.Add(W.Root, "P", ("N1", null, [("n1.pak", "X/n1")]), ("A", null, [("a.pak", "X/a")]), ("N2", null, [("n2.pak", "X/n2")]));
        var preview = await M.ReadPackAsync(path, Ct);
        W.Probe.MakeFailure = () => new IOException("另一个窗口改动了数据。");
        // Not at the first mod, so that there is something to undo.
        W.Packs.OnExtract = i => { if (i == 1) W.Probe.FailAt = stage; };

        await Assert.ThrowsAsync<ManagerException>(() => M.ImportPackAsync(preview, "P", true, false, null, Ct));
        Assert.Equal([mine.Id], W.State.Mods.Select(r => r.Mod.Id));
        Assert.False(W.Row(mine).Enabled);
        Assert.Empty(W.State.Groups);
        Assert.Empty(Leftovers());
        Assert.False(W.Probe.Overlapped);
    }

    [Fact]
    public async Task A_cancelled_import_is_undone_and_what_cannot_be_undone_is_named()
    {
        await Start();
        var path = W.Packs.Add(W.Root, "P", ("N1", null, [("n1.pak", "X/n1")]), ("N2", null, [("n2.pak", "X/n2")]));
        var preview = await M.ReadPackAsync(path, Ct);
        using var cancel = new CancellationTokenSource();
        W.Packs.OnExtract = i => { if (i == 1) cancel.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => M.ImportPackAsync(preview, "P", true, false, null, cancel.Token));
        Assert.Empty(W.State.Mods);

        W.Packs.OnExtract = i => { if (i == 1) throw new ArchiveException("“N2”已损坏。"); W.Probe.FailAt = "store.RemoveMod"; };
        var error = await Assert.ThrowsAsync<ManagerException>(() => M.ImportPackAsync(preview, "P", true, false, null, Ct));
        Assert.Equal("“N2”已损坏。", error.Message);
        Assert.False(Assert.Single(W.State.Mods).Enabled);
        Assert.Contains(W.State.Notices, n => n.Contains("“N1”"));
    }

    [Fact]
    public async Task A_pack_that_changed_since_the_preview_is_refused()
    {
        await Start();
        var path = W.Packs.Add(W.Root, "P", ("N", null, [("n.pak", "X/n")]));
        var preview = await M.ReadPackAsync(path, Ct);
        W.Packs.Add(W.Root, "P", ("N", null, [("other.pak", "X/n")]));
        await Assert.ThrowsAsync<ManagerException>(() => M.ImportPackAsync(preview, "P", true, false, null, Ct));
        await Assert.ThrowsAsync<ManagerException>(() => M.ImportPackAsync(preview, " ", true, false, null, Ct));
        Assert.Empty(W.Store.Mods);
    }

    [Fact]
    public async Task Undoing_an_import_spares_a_mod_that_another_window_updated()
    {
        await Start();
        var path = W.Packs.Add(W.Root, "P", ("N1", null, [("n1.pak", "X/n1")]), ("N2", null, [("n2.pak", "X/n2")]), ("N3", null, [("n3.pak", "X/n3")]));
        var preview = await M.ReadPackAsync(path, Ct);
        W.Packs.OnExtract = i => { if (i == 2) throw new ArchiveException("“N3”已损坏。"); };
        W.Store.BeforeUndo = () =>
        {
            var first = W.Store.Mods.First(m => m.Name == "N1");
            if (first.Version != "3.0") W.Store.UpdateMod(first with { Version = "3.0" });
        };

        await Assert.ThrowsAsync<ManagerException>(() => M.ImportPackAsync(preview, "P", true, false, null, Ct));
        Assert.Equal("3.0", Assert.Single(W.State.Mods).Mod.Version);
        Assert.Contains(W.State.Notices, n => n.Contains("“N1”") && n.Contains("另一个窗口"));
    }

    [Fact]
    public async Task Code_that_was_not_trusted_the_first_time_is_not_enabled_by_importing_again()
    {
        await Start();
        var path = W.Packs.Add(W.Root, "P", ("Code", null, [("Mods/Foo/Scripts/main.lua", "c")]), ("Plain", null, [("p.pak", "X/p")]));
        bool On(string name) => W.State.Mods.Single(r => r.Mod.Name == name).Enabled;

        for (var round = 0; round < 2; round++)
        {
            var preview = await M.ReadPackAsync(path, Ct);
            Assert.Equal([true, false], preview.Mods.Select(m => m.NeedsTrust));
            await M.ImportPackAsync(preview, "P", true, false, null, Ct);
            Assert.Equal((false, true), (On("Code"), On("Plain")));
        }

        await M.ImportPackAsync(await M.ReadPackAsync(path, Ct), "P", true, true, null, Ct);
        Assert.True(On("Code"));
        // Switched on means trusted: nothing to ask, and it stays on.
        var again = await M.ReadPackAsync(path, Ct);
        Assert.All(again.Mods, m => Assert.False(m.NeedsTrust));
        await M.ImportPackAsync(again, "P", true, false, null, Ct);
        Assert.True(On("Code"));
    }
}
