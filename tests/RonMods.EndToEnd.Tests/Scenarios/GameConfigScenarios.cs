using System.Text;
using System.Text.Json.Nodes;

namespace RonMods.EndToEnd.Tests;

/// <summary>Mods with settings of the game (ReadyOrNot/Config/*.ini): levels of difficulty, how suspects behave.</summary>
public sealed class GameConfigScenarios
{
    private const string Root = GameConfigPaths.Root + "/", Hard = "Difficulties/HardDifficulty.ini", Mine = "Difficulties/MineDifficulty.ini";

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    private static ModArchive Archive(string name, int id, string version, params (string Path, string Content)[] files) =>
        new(name, $"{name}-{id}-{version}-1797480690.zip", "", [.. files.Select(f => new ArchiveEntry(f.Path, Text(f.Content), null, Place.GameFile))]);

    /// <summary>Replaces one file of the game and brings one that the game does not have, below folders of the author.</summary>
    private static ModArchive Veteran(string version = "1-0", string hard = "veteran=1") => Archive("Veteran", 3169, version, ("Veteran/files/" + Root + Hard, hard), ("Veteran/files/" + Root + Mine, "mine=1"), ("Veteran/readme.txt", "Pick the new level in the menu, please."));
    private static ModArchive Easy() => Archive("Easy", 4000, "1-0", (Root + Hard, "easy=1"));

    private static async Task<World> StartAsync([System.Runtime.CompilerServices.CallerMemberName] string scenario = "")
    {
        var world = await World.CreateAsync(scenario: scenario);
        FileTools.Write(world.Sandbox.GameFile(Root + Hard), Text("the game's own"));
        world.Rebaseline();
        await world.Manager.RefreshAsync(World.Ct);
        return world;
    }

    private static async Task<ModPackage> DropAsync(World world, ModArchive archive, Guid? replace = null)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        return await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replace, null, World.Ct), "CommitImportAsync");
    }

    private static Task ApplyAsync(World world) => World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
    private static string? Read(World world, string name) => File.Exists(world.Sandbox.GameFile(Root + name)) ? File.ReadAllText(world.Sandbox.GameFile(Root + name)) : null;

    private static async Task ChangeAsync(World world, string name, string text)
    {
        FileTools.OverwriteInPlace(world.Sandbox.GameFile(Root + name), Text(text), DateTime.UtcNow);
        await world.Manager.RefreshAsync(World.Ct);
        Assert.False(world.State.Preview.NeedsApply);
    }

    [Fact(DisplayName = "坏了的话：难度 ini 没装进游戏，停用后原来的没换回来，或者自己调过的丢了")]
    public async Task On_changed_off_on_again_and_updated()
    {
        await using var world = await StartAsync();
        var mod = await DropAsync(world, Veteran());
        await world.EnableAsync(mod);
        // Replacing a file of the game is shown before it is done, as with sounds.
        Assert.Contains(world.State.Preview.Steps, s => s is { Action: DeployAction.Replace, BacksUpOriginal: true });
        await ApplyAsync(world);
        Assert.Equal(("veteran=1", "mine=1", true), (Read(world, Hard), Read(world, Mine), world.Row(mod).Applied));
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);

        await ChangeAsync(world, Hard, "veteran=9");
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("after the mod was switched off");
        Assert.Equal([Hard], Assert.Single(world.State.StoredPlayerFiles).Files);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal(("veteran=9", "mine=1"), (Read(world, Hard), Read(world, Mine)));

        Assert.Equal(mod.Id, (await DropAsync(world, Veteran("1-1", "veteran=2"), mod.Id)).Id);
        await ApplyAsync(world);
        Assert.Equal(("veteran=2", true), (Read(world, Hard), world.Row(mod).Applied));
        Assert.Empty(world.State.StoredPlayerFiles);
        await world.RestoreAsync();
        world.AssertPristine("after everything was taken out");
    }

    [Fact(DisplayName = "坏了的话：两个难度 mod 抢同一个 ini 时没说冲突，或者两个 mod 里调过的设置串了")]
    public async Task Two_mods_with_the_same_file()
    {
        await using var world = await StartAsync();
        var veteran = await DropAsync(world, Veteran());
        var easy = await DropAsync(world, Easy());
        await world.EnableAsync(veteran, easy);
        await world.OrderLastAsync(easy, veteran);
        await ApplyAsync(world);
        Assert.Equal("veteran=1", Read(world, Hard));
        Assert.Equal([veteran.Name], world.Row(easy).OverriddenBy);
        var block = world.Row(easy).Blocked!;
        Assert.True(block.Reason == BlockReason.Conflict && block.Message.Contains(veteran.Name, StringComparison.Ordinal) && block.Message.Contains("HardDifficulty.ini", StringComparison.Ordinal), block.Message);
        var conflict = Assert.Single(world.State.Conflicts.Conflicts);
        Assert.Equal(ConflictKind.NotTogether, conflict.Kind);
        Assert.Contains(conflict.Items, i => i.EndsWith(Hard, StringComparison.Ordinal));
        await ChangeAsync(world, Hard, "veteran=9");
        await world.OrderLastAsync(veteran, easy);
        await ApplyAsync(world);
        // The other mod is out as a whole, also with the file that nobody else has.
        Assert.Equal(("easy=1", null), (Read(world, Hard), Read(world, Mine)));
        await ChangeAsync(world, Hard, "easy=9");
        await world.OrderLastAsync(easy, veteran);
        await ApplyAsync(world);
        Assert.Equal("veteran=9", Read(world, Hard));
        await world.DisableAsync(veteran);
        await ApplyAsync(world);
        Assert.Equal(("easy=9", null), (Read(world, Hard), Read(world, Mine)));
        await world.DisableAsync(easy);
        await ApplyAsync(world);
        world.AssertPristine("after both were switched off");
    }

    [Fact(DisplayName = "坏了的话：移除后调过的难度还留着，或者把别的 mod 的也删了")]
    public async Task Removing_deletes_changed_settings()
    {
        await using var world = await StartAsync();
        var veteran = await DropAsync(world, Veteran());
        var easy = await DropAsync(world, Easy());
        await world.EnableAsync(easy);
        await ApplyAsync(world);
        await ChangeAsync(world, Hard, "easy=9");
        await world.DisableAsync(easy);
        await world.EnableAsync(veteran);
        await ApplyAsync(world);
        await ChangeAsync(world, Hard, "veteran=9");
        await World.Within(world.Manager.RemoveModAsync(veteran.Id, World.Ct), "RemoveModAsync");
        world.AssertPristine("after the mod was removed");
        // The other mod's are its own business.
        Assert.Single(world.State.StoredPlayerFiles);
        await world.EnableAsync(easy);
        await ApplyAsync(world);
        Assert.Equal("easy=9", Read(world, Hard));
    }

    [Fact(DisplayName = "坏了的话：“还原成原版”后难度 ini 还是 mod 的，或者游戏自带的 ini 被当成别人的移走")]
    public async Task Full_reset()
    {
        await using var world = await StartAsync();
        await world.EnableAsync(await DropAsync(world, Veteran()));
        await ApplyAsync(world);
        await ChangeAsync(world, Hard, "veteran=9");
        var plan = await World.Within(world.Manager.PlanFullResetAsync(World.Ct), "PlanFullResetAsync");
        Assert.DoesNotContain(plan.ForeignFiles, f => f.Contains("/Config/", StringComparison.Ordinal));
        await World.Within(world.Manager.FullResetAsync(plan.ForeignFiles, null, World.Ct), "FullResetAsync");
        Assert.Equal(("the game's own", null), (Read(world, Hard), Read(world, Mine)));
        world.AssertSurvives(Text("veteran=9"), "what the player had changed");
        // One that nobody can tell from the game's own is only mentioned.
        plan = await World.Within(world.Manager.PlanFullResetAsync(World.Ct), "PlanFullResetAsync");
        Assert.Contains(plan.LeftAlone, l => l.Contains(@"ReadyOrNot\Config", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "坏了的话：难度 mod 经过分组文件或导出的 zip 后少了 ini，或者装到了别处")]
    public async Task Handed_on_as_a_group_file_and_as_a_zip()
    {
        await using var world = await StartAsync("config-sender");
        var mod = await DropAsync(world, Veteran());
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        // What the player changed stays with them.
        await ChangeAsync(world, Hard, "veteran=9");
        var (pack, zip) = (Path.Combine(world.Sandbox.Root, "mods.ronpack"), Path.Combine(world.Sandbox.Root, "Veteran.zip"));
        await World.Within(world.Manager.ExportProfileAsync(world.State.ActiveProfile.Id, pack, null, World.Ct), "ExportProfileAsync");
        await World.Within(world.Manager.ExportModAsync(mod.Id, null, zip, null, World.Ct), "ExportModAsync");
        foreach (var way in new[] { pack, zip })
        {
            await using var friends = await StartAsync("config-friend" + Path.GetExtension(way));
            if (way == pack) await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "Theirs", enable: true, trustCode: false, null, World.Ct);
            else
            {
                await using var session = await friends.Manager.BeginImportAsync([zip], World.Ct);
                await friends.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), null, null, World.Ct);
            }
            await friends.EnableAsync(friends.State.Mods.Single().Mod);
            await ApplyAsync(friends);
            Assert.Equal(("veteran=1", "mine=1"), (Read(friends, Hard), Read(friends, Mine)));
        }
    }

    [Theory(DisplayName = "坏了的话：以前导入、没装 ini 的难度 mod 没有自动补上；库里没有那个文件的却被标成漏装")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_mod_that_is_in_the_library_already(bool hasFiles)
    {
        await using var world = await StartAsync($"config-old-{hasFiles}");
        var mod = await DropAsync(world, Archive("Old", 5000, "1-0", (Root + Hard, "old=1"), ("Optional/" + Root + Mine, "mine=1")));
        await world.EnableAsync(mod);
        await world.CloseAppAsync();
        var folder = Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName);
        foreach (var path in new[] { Path.Combine(world.Sandbox.DataRoot, "library.json"), Path.Combine(folder, "ronmods-mod.json") })
        {
            var json = JsonNode.Parse(File.ReadAllBytes(path))!;
            foreach (var file in Objects(json).Where(o => o.ContainsKey("gameConfig")).ToList())
            {
                // As every version before this one wrote it, and what 1.2.0 sees today.
                Assert.Equal("Config", (string?)file["kind"]);
                file["selected"] = false;
                foreach (var name in new[] { "gameConfig", "target", "targetRoot" }) file.Remove(name);
            }
            File.WriteAllText(path, json.ToJsonString());
        }
        if (!hasFiles) File.Delete(Path.Combine(folder, Root + Hard));
        await world.OpenAppAsync();
        await World.Within(world.Manager.CatchUpAsync(World.Ct), "CatchUpAsync");
        await ApplyAsync(world);
        // The optional one was never asked about, so it is not switched on by itself.
        Assert.Equal((hasFiles ? "old=1" : "the game's own", null), (Read(world, Hard), Read(world, Mine)));
        Assert.False(world.Row(mod).MayBeIncomplete);
        Assert.Equal(hasFiles ? null : BlockReason.NothingToInstall, world.Row(mod).Blocked?.Reason);

        static IEnumerable<JsonObject> Objects(JsonNode? node) => node switch
        {
            JsonObject o => o.SelectMany(p => Objects(p.Value)).Prepend(o),
            JsonArray a => a.SelectMany(Objects),
            _ => [],
        };
    }

    [Theory(DisplayName = "坏了的话：管理器开着时游戏更新了，更新带来的 ini 随着更新或移除 mod 一起删掉")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_ini_that_an_update_of_the_game_brought_while_the_program_was_open_is_kept(bool removed)
    {
        await using var world = await StartAsync($"brought-{removed}");
        await world.EnableAsync(await DropAsync(world, Veteran()));
        await ApplyAsync(world);
        world.Sandbox.SteamUpdates("99999999");
        FileTools.Write(world.Sandbox.GameFile(Root + Hard), Text("brought by the update"));
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Equal("99999999", world.State.Game!.BuildId);
        if (removed)
        {
            await World.Within(world.Manager.RemoveModAsync(world.State.Mods.Single().Mod.Id, World.Ct), "RemoveModAsync");
            var stored = Assert.Single(PartScenarios.Everywhere(world, "brought by the update"));
            Assert.Contains(world.State.Notices, n => n.Contains("可能是游戏自己的文件") && n.Contains(Path.GetFileName(stored)));
            return;
        }
        await DropAsync(world, Veteran("2-0", "veteran=2"), world.State.Mods.Single().Mod.Id);
        await ApplyAsync(world);
        Assert.Equal("veteran=2", Read(world, Hard));
        var kept = Assert.Single(PartScenarios.Everywhere(world, "brought by the update"));
        Assert.Contains(world.State.Notices, n => n.Contains("没有删除") && n.Contains(Path.GetFileName(kept)));
    }
}
