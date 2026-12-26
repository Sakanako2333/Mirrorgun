using RonMods.Contracts;

namespace RonMods.Groups.Tests;

public sealed class GroupStoreTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly Guid _a = Guid.NewGuid(), _b = Guid.NewGuid(), _c = Guid.NewGuid();
    private string MainFile => Path.Combine(_folder.DataRoot, "groups.json");

    public void Dispose() => _folder.Dispose();

    private GroupStore Open(params Guid[] known)
    {
        var store = new GroupStore(_folder);
        store.Load((known.Length == 0 ? [_a, _b, _c] : known).ToHashSet());
        return store;
    }

    private string[] DamagedFiles() => Directory.GetFiles(_folder.DataRoot, "*.damaged-*");

    [Fact]
    public void Groups_survive_a_restart_with_order_and_chinese_name()
    {
        var created = Open().Create("  写实 音效  ", [_c, _a, _b]);
        var store = Open();
        var group = Assert.Single(store.Groups);
        Assert.Equal((created.Id, "写实 音效"), (group.Id, group.Name));
        Assert.Equal([_c, _a, _b], group.ModIds);
        Assert.Empty(store.LoadWarnings);
    }

    [Fact]
    public void Names_must_be_filled_and_unique_ignoring_case()
    {
        var store = Open();
        var first = store.Create("Guns", []);
        var second = store.Create("Maps", []);
        Assert.Throws<ArgumentException>(() => store.Create(" \t ", []));
        Assert.Throws<ArgumentException>(() => store.Create(" gUNS ", []));
        Assert.Throws<ArgumentException>(() => store.Rename(second.Id, "GUNS"));
        store.Rename(first.Id, "GUNS");
        Assert.Equal(["GUNS", "Maps"], Open().Groups.Select(g => g.Name));
    }

    [Fact]
    public void A_mod_is_in_one_group_only()
    {
        var store = Open();
        var one = store.Create("一", [_a, _b, _a]);
        Assert.Equal([_a, _b], one.ModIds);
        var two = store.Create("二", [_b]);
        store.AddMods(two.Id, [_c, _b]);
        Assert.Equal([_a], store.Groups[0].ModIds);
        Assert.Equal([_b, _c], store.Groups[1].ModIds);
        store.AddMods(one.Id, [_c]);
        store.RemoveMods([_a]);
        store.Delete(two.Id);
        Assert.Equal([_c], Assert.Single(Open().Groups).ModIds);
        Assert.Throws<KeyNotFoundException>(() => store.Rename(two.Id, "三"));
    }

    [Fact]
    public void Unknown_mods_are_hidden_but_stay_on_disk_until_the_next_save()
    {
        Open().Create("组", [_a, _b]);
        Assert.Equal([_a], Assert.Single(Open(_a).Groups).ModIds);
        var store = Open();
        Assert.Equal([_a, _b], Assert.Single(store.Groups).ModIds);

        store = Open(_a);
        store.Rename(store.Groups[0].Id, "新名");
        Assert.Equal([_a], Assert.Single(Open().Groups).ModIds);
    }

    [Fact]
    public void Damaged_file_is_set_aside_and_the_previous_version_is_used()
    {
        var store = Open();
        store.Create("第一", [_a]);
        store.Create("第二", [_b]);
        File.WriteAllText(MainFile, "{\"version\":1,\"gro");

        store = Open();
        Assert.Equal("第一", Assert.Single(store.Groups).Name);
        Assert.Single(store.LoadWarnings);
        Assert.Equal("{\"version\":1,\"gro", File.ReadAllText(Assert.Single(DamagedFiles())));
        store.Create("第三", []);
        store = Open();
        Assert.Equal(["第一", "第三"], store.Groups.Select(g => g.Name));
        Assert.Empty(store.LoadWarnings);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"version\":1}")]
    [InlineData("{\"version\":\"1\",\"groups\":[]}")]
    [InlineData("{\"version\":1,\"groups\":[{\"id\":\"x\"}]}")]
    public void Damaged_file_without_backup_gives_an_empty_usable_store(string content)
    {
        Directory.CreateDirectory(_folder.DataRoot);
        File.WriteAllText(MainFile, content);
        var store = Open();
        Assert.Empty(store.Groups);
        Assert.Single(store.LoadWarnings);
        Assert.Equal(content, File.ReadAllText(Assert.Single(DamagedFiles())));
        store.Create("新", []);
        Assert.Single(Open().Groups);
    }

    [Fact]
    public void Both_files_damaged_are_both_kept()
    {
        var store = Open();
        store.Create("一", []);
        store.Create("二", []);
        File.WriteAllText(MainFile, "x");
        File.WriteAllText(MainFile + ".bak", "y");
        Assert.Empty(Open().Groups);
        Assert.Equal(["x", "y"], DamagedFiles().Select(File.ReadAllText).Order());
    }

    [Fact]
    public void Newer_format_is_never_overwritten()
    {
        Directory.CreateDirectory(_folder.DataRoot);
        const string newer = "{\"version\":2,\"groups\":{\"other\":\"shape\"}}";
        File.WriteAllText(MainFile, newer);
        var store = Open();
        Assert.Empty(store.Groups);
        Assert.Single(store.LoadWarnings);
        Assert.Throws<NotSupportedException>(() => store.Create("新", []));
        Assert.Equal(newer, File.ReadAllText(MainFile));
        Assert.Empty(DamagedFiles());
    }

    [Fact]
    public void Rules_broken_by_hand_editing_are_repaired()
    {
        Directory.CreateDirectory(_folder.DataRoot);
        var id = Guid.NewGuid();
        File.WriteAllText(MainFile, $$"""{"version":1,"groups":[null,{"id":"{{id}}","name":"A","mods":["{{_a}}"]},{"id":"{{id}}","name":"a","mods":["{{_a}}","{{_b}}"]},{"id":"{{Guid.Empty}}","name":" "}]}""");
        var groups = Open().Groups;
        Assert.Equal(["A", "a (2)", "未命名分组"], groups.Select(g => g.Name));
        Assert.Equal([_b], groups[1].ModIds);
        Assert.Equal(3, groups.Select(g => g.Id).Distinct().Count());
    }

    [Fact]
    public void Second_window_cannot_overwrite_the_first()
    {
        var first = Open();
        first.Create("原有", [_a]);
        var second = Open();
        first.Create("来自一号窗口", [_b]);

        Assert.Throws<IOException>(() => second.Create("来自二号窗口", [_c]));
        Assert.Equal("原有", Assert.Single(second.Groups).Name);
        second.Load(new HashSet<Guid> { _a, _b, _c });
        second.Create("来自二号窗口", [_c]);
        Assert.Equal(["原有", "来自一号窗口", "来自二号窗口"], Open().Groups.Select(g => g.Name));
    }

    [Fact]
    public void Two_windows_that_both_started_empty_do_not_lose_a_group()
    {
        var first = Open();
        var second = Open();
        first.Create("一", []);
        Assert.Throws<IOException>(() => second.Create("二", []));
        Assert.Equal("一", Assert.Single(Open().Groups).Name);
    }

    [Fact]
    public async Task Parallel_windows_never_lose_a_confirmed_change()
    {
        var saved = await Task.WhenAll(Enumerable.Range(0, 4).Select(w => Task.Run(() =>
        {
            var count = 0;
            for (var i = 0; i < 15; i++)
            {
                try { Open().Create($"{w}-{i}", []); count++; }
                catch (IOException) { }
            }
            return count;
        }, TestContext.Current.CancellationToken)));
        Assert.Equal(saved.Sum(), Open().Groups.Count);
    }

    [Fact]
    public void Failed_save_changes_nothing_and_leaves_no_temporary_files()
    {
        var store = Open();
        store.Create("一", [_a]);
        store.Create("二", []);
        var before = File.ReadAllText(MainFile);
        // A folder in the place of the backup makes the rename fail.
        File.Delete(MainFile + ".bak");
        Directory.CreateDirectory(MainFile + ".bak");
        var error = Record.Exception(() => store.Create("三", [_a]));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.Equal(before, File.ReadAllText(MainFile));
        Assert.Equal([_a], store.Groups[0].ModIds);
        Assert.Empty(Directory.GetFiles(_folder.DataRoot, "*.tmp"));
    }

    [Fact]
    public void A_save_blocked_for_a_moment_by_a_virus_scanner_is_tried_again()
    {
        var store = Open();
        store.Create("first", [_a]);
        var failures = 3;
        var waits = new List<int>();
        store.RetryWhenFileIsBusy = true;
        store.Wait = waits.Add;
        store.BeforeMove = () => { if (failures-- > 0) throw new UnauthorizedAccessException("Access to the path is denied."); };

        store.Create("second", [_b]);
        Assert.Equal(3, waits.Count);
        store.BeforeMove = null;
        Assert.Equal(["first", "second"], Open().Groups.Select(g => g.Name));
    }

    [Fact]
    public void A_file_that_stays_blocked_or_fails_for_another_reason_is_reported_and_nothing_is_lost()
    {
        var store = Open();
        store.Create("first", [_a]);
        var waits = new List<int>();
        store.RetryWhenFileIsBusy = true;
        store.Wait = waits.Add;

        store.BeforeMove = () => throw new IOException("sharing violation", unchecked((int)0x80070020));
        Assert.Throws<IOException>(() => store.Create("second", [_b]));
        Assert.InRange(waits.Sum(), 2000, 2500);

        waits.Clear();
        store.BeforeMove = () => throw new IOException("disk full", unchecked((int)0x80070070));
        Assert.Throws<IOException>(() => store.Create("third", [_c]));
        Assert.Empty(waits);

        // Off Windows a failure is final at once.
        store.RetryWhenFileIsBusy = false;
        store.BeforeMove = () => throw new UnauthorizedAccessException();
        Assert.Throws<UnauthorizedAccessException>(() => store.Create("fourth", [_c]));
        Assert.Empty(waits);

        store.BeforeMove = null;
        Assert.Equal(["first"], store.Groups.Select(g => g.Name));
        Assert.Equal(["first"], Open().Groups.Select(g => g.Name));
        Assert.Empty(Directory.GetFiles(_folder.DataRoot, "*.tmp"));
    }
}
