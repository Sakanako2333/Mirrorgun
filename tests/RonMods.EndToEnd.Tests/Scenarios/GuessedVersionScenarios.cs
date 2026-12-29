using System.Text.Json.Nodes;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// Paks that look like versions of one thing by their names, as in the real mod 9442: "_1", "_2" and one without a number, which are most likely
/// one set. One is ticked to start with, and the player can have all of them.
/// </summary>
public sealed class GuessedVersionScenarios
{
    private static ModArchive Archive(string version = "4", string look = "GFL2_Char", params string[] endings) => new($"gfl-{version}", $"GFL2 Char-9442-{version}-1796340468.zip", "",
        [.. (endings.Length > 0 ? endings : ["", "_1", "_2"]).Select(e => new ModArchiveCatalog.Builder($"gfl-{version}", 7).Pak($"pakchunk99-Mods_{look}{e}_P.pak", ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/Char/Part{e}.uasset"], 1500))]);

    private static async Task<ModPackage> DropAsync(World world, ModArchive archive, Action<VariantGroup>? look = null, params string[] tick)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        var group = Assert.Single(session.Analysis.Variants);
        look?.Invoke(group);
        var choices = ImportChoices.Defaults(session.Analysis);
        if (tick.Length > 0) choices = choices with { SelectedOptions = new Dictionary<string, IReadOnlySet<string>> { [group.Id] = group.Options.Where(o => tick.Contains(o.Title)).Select(o => o.Id).ToHashSet() } };
        return await World.Within(world.Manager.CommitImportAsync(session, choices, session.ExistingMod?.Id, null, World.Ct), "CommitImportAsync");
    }

    private static string[] Picked(World world, ModPackage mod) => [.. Assert.Single(world.Row(mod).Mod.Choices).Options.Where(o => o.Picked).Select(o => o.Title)];

    private static Task PickAsync(World world, ModPackage mod, params string[] titles)
    {
        var choice = Assert.Single(world.Row(mod).Mod.Choices);
        return world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [.. choice.Options.Where(o => titles.Contains(o.Title)).Select(o => o.Id)]);
    }

    private static int InGame(World world) => Directory.GetFiles(world.Sandbox.GameFile("ReadyOrNot/Content/Paks"), "pakchunk99-Mods_GFL2*.pak", SearchOption.AllDirectories).Length;

    private static async Task ApplyAsync(World world)
    {
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.False(world.State.Preview.NeedsApply, world.DescribeSteps(world.State.Preview));
    }

    private const string Plain = "标准版";

    [Fact(DisplayName = "坏了的话：名字像几个版本、其实是一整套的 pak，只能装上一个；或者各个方案的选择串了")]
    public async Task All_of_them_can_be_installed_and_every_profile_has_its_own()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Archive(), g => Assert.Equal((SelectionMode.AnyNumber, true, 1), (g.Mode, g.LooksExclusive, g.Options.Count(o => o.SelectedByDefault))));
        Assert.True(Assert.Single(mod.Choices).LooksExclusive);
        await ApplyAsync(world);
        Assert.Equal([Plain], Picked(world, mod));
        Assert.Equal(1, InGame(world));

        var first = world.State.ActiveProfile;
        var second = await world.Manager.CreateProfileAsync("一整套", copyCurrent: true);
        await world.Manager.SwitchProfileAsync(second.Id);
        await PickAsync(world, mod, Plain, "1", "2");
        await ApplyAsync(world);
        Assert.Equal(3, InGame(world));
        await world.Manager.SwitchProfileAsync(first.Id);
        await ApplyAsync(world);
        Assert.Equal([Plain], Picked(world, mod));
        Assert.Equal(1, InGame(world));
        await PickAsync(world, mod, "1", "2");
        await world.RestartAppAsync();
        Assert.Equal(["1", "2"], Picked(world, mod));
        Assert.True(Assert.Single(world.Row(mod).Mod.Choices).LooksExclusive);

        // The next version has one more. Nobody asked for that one, and what was ticked stays, in both profiles.
        await DropAsync(world, Archive("5", endings: ["", "_1", "_2", "_3"]), g => Assert.Equal(["1", "2"], g.Options.Where(o => o.SelectedByDefault).Select(o => o.Title)));
        Assert.Equal(["1", "2"], Picked(world, mod));
        await world.Manager.SwitchProfileAsync(second.Id);
        Assert.Equal(["1", "2", Plain], Picked(world, mod).Order(StringComparer.Ordinal));
        await ApplyAsync(world);
        Assert.Equal(3, InGame(world));
        await world.Manager.RestoreAllAsync(null, World.Ct);
        world.AssertPristine("after restoring");
    }

    [Fact(DisplayName = "坏了的话：以前导入时只能选一个的 mod，升级后还是只能选一个，或者选的变了、更新后没有沿用")]
    public async Task What_was_a_choice_of_one_still_works_and_carries_over()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Archive(), null, "2");
        await world.CloseAppAsync();
        // As 1.2.0 wrote it.
        foreach (var path in new[] { Path.Combine(world.Sandbox.DataRoot, "library.json"), Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, "ronmods-mod.json") })
        {
            var json = JsonNode.Parse(File.ReadAllText(path))!;
            var choice = (json["mods"]?[0] ?? json["mod"])!["choices"]![0]!.AsObject();
            Assert.True((json["mods"]?[0] ?? json["mod"])!.AsObject().Remove("looksExclusive"));
            choice["many"] = false;
            File.WriteAllText(path, json.ToJsonString());
        }
        await world.OpenAppAsync();
        Assert.Equal((SelectionMode.ExactlyOne, false), Assert.Single(world.Row(mod).Mod.Choices) is var old ? (old.Mode, old.LooksExclusive) : default);
        Assert.Equal(["2"], Picked(world, mod));
        await PickAsync(world, mod, "1");
        await Assert.ThrowsAsync<ManagerException>(() => PickAsync(world, mod, "1", "2"));
        var first = world.State.ActiveProfile;
        var other = await world.Manager.CreateProfileAsync("另一个", copyCurrent: true);
        await world.Manager.SwitchProfileAsync(other.Id);
        await PickAsync(world, mod, "2");

        // The window does this once it is open. Nothing that is picked changes, in either profile.
        await World.Within(world.Manager.CatchUpAsync(World.Ct), "CatchUpAsync");
        Assert.Equal((SelectionMode.AnyNumber, true), Assert.Single(world.Row(mod).Mod.Choices) is var now ? (now.Mode, now.LooksExclusive) : default);
        Assert.Equal(["2"], Picked(world, mod));
        await world.Manager.SwitchProfileAsync(first.Id);
        Assert.Equal(["1"], Picked(world, mod));
        await PickAsync(world, mod, "1", "2");
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal(2, InGame(world));
        await world.RestartAppAsync();
        Assert.Equal(["1", "2"], Picked(world, mod));
        await PickAsync(world, mod, "1");
        await world.Manager.SwitchProfileAsync(other.Id);

        await DropAsync(world, Archive("5"), g => Assert.Equal(["2"], g.Options.Where(o => o.SelectedByDefault).Select(o => o.Title)));
        Assert.Equal(["2"], Picked(world, mod));
        await PickAsync(world, mod, "1", "2");
        await world.Manager.SwitchProfileAsync(world.State.Profiles.First(p => p.Id != other.Id && p.Name != "原版").Id);
        Assert.Equal(["1"], Picked(world, mod));
    }

    [Fact(DisplayName = "坏了的话：真的抢同一个位置的几个版本，升级后可以一起勾，装进游戏互相盖掉")]
    public async Task Versions_for_the_same_place_still_exclude_each_other()
    {
        await using var world = await World.CreateAsync();
        const string pak = "pakchunk99-Mods_Vest_P.pak";
        ArchiveEntry Vest(string version) => new ModArchiveCatalog.Builder("vest" + version, 7).Pak($"Vest/{version}/{pak}", ModArchiveCatalog.RootMount, ["ReadyOrNot/Content/Vest/Vest.uasset"], 1500);
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", "Vest.zip");
        FileTools.Write(path, new ModArchive("vest", "Vest.zip", "", [Vest("Red"), Vest("Blue")]).ToZip());
        await using var session = await world.Manager.BeginImportAsync([path], World.Ct);
        var choices = ImportChoices.Defaults(session.Analysis);
        var group = Assert.Single(session.Analysis.Variants);
        choices = choices with { SelectedOptions = new Dictionary<string, IReadOnlySet<string>> { [group.Id] = new HashSet<string> { group.Options[0].Id } } };
        var mod = await world.Manager.CommitImportAsync(session, choices, null, null, World.Ct);
        await World.Within(world.Manager.CatchUpAsync(World.Ct), "CatchUpAsync");
        Assert.Equal((SelectionMode.ExactlyOne, false), Assert.Single(world.Row(mod).Mod.Choices) is var now ? (now.Mode, now.LooksExclusive) : default);
    }

    [Fact(DisplayName = "坏了的话：多勾的几个 pak 经过分组文件后，朋友那边少了几个")]
    public async Task A_friend_gets_all_that_are_ticked()
    {
        await using var mine = await World.CreateAsync(scenario: "guessed-mine");
        await using var friends = await World.CreateAsync(scenario: "guessed-friend");
        var mod = await DropAsync(mine, Archive(), null, Plain, "1", "2");
        var group = await mine.Manager.CreateGroupAsync("G", [mod.Id]);
        var pack = Path.Combine(friends.Sandbox.Root, "g.ronpack");
        await mine.Manager.ExportGroupAsync(group.Id, pack, null, World.Ct);
        await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "G", enable: true, trustCode: false, null, World.Ct);
        await ApplyAsync(friends);
        Assert.Equal(3, InGame(friends));
    }
}
