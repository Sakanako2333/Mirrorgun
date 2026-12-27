using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class TagTests : TestBase
{
    private IReadOnlyList<string> TagsOf(ModPackage mod) => W.State.Mods.Single(m => m.Mod.Id == mod.Id).Mod.Tags;

    [Fact]
    public async Task Tags_are_added_and_removed_without_anything_to_apply()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", false, ("b.pak", "X/b"));
        await Start();
        await Apply();
        var installed = W.Engine.Installed.ToArray();
        var profileSaves = W.Probe.Count("store.SaveProfile");
        var events = 0;
        M.StateChanged += (_, _) => events++;

        await M.AddTagAsync([a.Id, b.Id], "  枪  械 ");
        await M.AddTagAsync([b.Id], "Night");
        Assert.Equal(["枪 械"], TagsOf(a));
        Assert.Equal(["枪 械", "Night"], TagsOf(b));
        Assert.Equal(2, events);
        Assert.False(W.State.Preview.NeedsApply);
        Assert.Equal(0, W.State.PendingChanges);
        Assert.Equal(installed, W.Engine.Installed);
        Assert.Equal(profileSaves, W.Probe.Count("store.SaveProfile"));

        // In another case it is the same tag, and it stays as it was written first.
        await M.AddTagAsync([a.Id, b.Id], "NIGHT");
        Assert.Equal(["枪 械", "Night"], TagsOf(a));
        Assert.Equal(["枪 械", "Night"], TagsOf(b));

        await M.RemoveTagAsync([a.Id], "night");
        await M.RemoveTagAsync([a.Id], "night");
        Assert.Equal(["枪 械"], TagsOf(a));
        Assert.Equal(["枪 械", "Night"], TagsOf(b));
    }

    [Fact]
    public async Task Bad_tags_change_nothing_and_say_why()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        await Start();
        foreach (var bad in new[] { "", " \n ", new string('x', ModTags.MaxLength + 1) })
            Assert.Contains("什么都没有改动", (await Assert.ThrowsAsync<ManagerException>(() => M.AddTagAsync([a.Id], bad))).Message);
        await Assert.ThrowsAsync<ManagerException>(() => M.AddTagAsync([a.Id, Guid.NewGuid()], "ok"));
        Assert.Empty(TagsOf(a));

        for (var i = 0; i < ModTags.MaxPerMod; i++) await M.AddTagAsync([b.Id], $"t{i}");
        var full = await Assert.ThrowsAsync<ManagerException>(() => M.AddTagAsync([a.Id, b.Id], "one more"));
        Assert.Contains("“B”", full.Message);
        Assert.Empty(TagsOf(a));
        // One it has already is no problem.
        await M.AddTagAsync([a.Id, b.Id], "T3");
        Assert.Equal(["t3"], TagsOf(a));
    }

    [Fact]
    public async Task Renaming_reaches_every_mod_and_can_join_two_tags()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        await Start();
        await M.AddTagAsync([a.Id, b.Id], "guns");
        await M.AddTagAsync([b.Id], "Weapons");
        await M.AddTagAsync([b.Id], "last");

        await M.RenameTagAsync("guns", "GUNS");
        Assert.Equal(["GUNS"], TagsOf(a));
        await M.RenameTagAsync("guns", "weapons");
        Assert.Equal(["Weapons"], TagsOf(a));
        Assert.Equal(["Weapons", "last"], TagsOf(b));

        await Assert.ThrowsAsync<ManagerException>(() => M.RenameTagAsync("gone", "x"));
        await Assert.ThrowsAsync<ManagerException>(() => M.RenameTagAsync("last", " "));

        await M.DeleteTagAsync("WEAPONS");
        await M.DeleteTagAsync("WEAPONS");
        Assert.Empty(TagsOf(a));
        Assert.Equal(["last"], TagsOf(b));
        Assert.Equal(2, W.State.Mods.Count);
    }

    [Fact]
    public async Task A_failure_half_way_is_told_and_shown_as_it_is()
    {
        var mods = Enumerable.Range(0, 3).Select(i => W.Store.Seed($"M{i}", true, ($"{i}.pak", $"X/{i}"))).ToArray();
        await Start();
        var saves = 0;
        W.Probe.OnHit = step =>
        {
            if (step == "store.UpdateMod" && ++saves == 2) throw new IOException("磁盘已满");
        };
        var error = await Assert.ThrowsAsync<ManagerException>(() => M.AddTagAsync([.. mods.Select(m => m.Id)], "x"));
        Assert.Contains("只改了前 1 个", error.Message);
        Assert.Contains("磁盘已满", error.Message);
        Assert.Equal([1, 0, 0], mods.Select(m => TagsOf(m).Count));
    }

    [Fact]
    public async Task Tags_stay_through_a_new_name_notes_and_the_report_for_others_leaves_them_out()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await M.AddTagAsync([a.Id], "只给自己看的词");
        await M.RenameModAsync(a.Id, "Neu");
        await M.SetNotesAsync(a.Id, "n");
        Assert.Equal(["只给自己看的词"], TagsOf(a));
        Assert.DoesNotContain("只给自己看的词", (await M.CheckHealthAsync(Ct)).ForSharing);
    }
}
