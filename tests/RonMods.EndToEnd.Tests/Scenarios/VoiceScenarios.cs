using System.Text.Json.Nodes;
using Pack = RonMods.EndToEnd.Tests.ModArchiveCatalog.Builder;

namespace RonMods.EndToEnd.Tests;

/// <summary>Voices whose archive does not say whose they are, imported without an answer and given a character in the details.</summary>
public sealed class VoiceScenarios
{
    private const string Male = "Lines/arrest_001.ogg", Subtitles = "Lines/sub_en.csv", Pakfile = "pakchunk99-Radio_P.pak", Old = "原版备份/hello_001.ogg";

    private static ModArchive Voices(string version, bool withBackup = false)
    {
        var pack = new Pack($"voices-{version}", 11);
        List<ArchiveEntry> entries =
        [
            pack.Voice(Male, "{character}"), pack.Voice(Subtitles, "{character}"),
            pack.Pak(Pakfile, ModArchiveCatalog.RootMount, ["ReadyOrNot/Content/Radio/Radio.uasset"], 1500),
        ];
        if (withBackup) entries.Add(pack.Voice(Old, "{character}"));
        return new($"voices-{version}", $"Radio Lines-8111-{version}-1797480690.zip", "", entries);
    }

    private static async Task<ModPackage> DropAsync(World world, ModArchive archive, Func<ImportChoices, ImportChoices>? answer = null)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        Assert.NotEmpty(session.Analysis.VoiceQuestions);
        var choices = ImportChoices.Defaults(session.Analysis);
        return await World.Within(world.Manager.CommitImportAsync(session, answer?.Invoke(choices) ?? choices, session.ExistingMod?.Id, null, World.Ct), "CommitImportAsync");
    }

    private static async Task ApplyAsync(World world)
    {
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.False(world.State.Preview.NeedsApply, world.DescribeSteps(world.State.Preview));
    }

    private static Task ChooseAsync(World world, ModPackage mod, string? character, string folder = "Lines") =>
        world.Manager.ChooseConfigAsync(mod.Id, world.Row(mod).Mod.Voices.Single(v => v.SourceFolder == folder).Id, character is null ? [] : [character]);

    /// <summary>Below VO_MOD, only what the player did not have there before.</summary>
    private static string[] InGame(World world)
    {
        var root = world.Sandbox.GameFile(GameFolders.VoiceMod);
        return !Directory.Exists(root) ? [] : [.. Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Where(f => f.EndsWith("arrest_001.ogg") || f.EndsWith("sub_en.csv") || f.EndsWith("hello_001.ogg")).Order(StringComparer.Ordinal)];
    }

    private static byte[] Bytes(World world, string voice) => File.ReadAllBytes(world.Sandbox.GameFile($"{GameFolders.VoiceMod}/{voice}"));

    [Fact(DisplayName = "坏了的话：导入时没选角色的语音以后装不上，换角色后旧的还留在游戏里，两个方案的角色混在一起，更新后要重选，或者停用后游戏没有还原")]
    public async Task A_character_is_chosen_later_and_every_profile_has_its_own()
    {
        await using var world = await World.CreateAsync(scenario: "voices-later");
        var archive = Voices("1-0");
        var mod = await DropAsync(world, archive);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        // The rest of the mod is there, and nobody guessed a place for the voices.
        Assert.Empty(InGame(world));
        Assert.Single(Directory.GetFiles(world.Sandbox.GameFile(GameFolders.Paks), Pakfile, SearchOption.AllDirectories));
        foreach (var entry in archive.Entries) Assert.Equal(entry.Data, File.ReadAllBytes(Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, entry.Path)));

        await ChooseAsync(world, mod, "swateli");
        Assert.True(world.State.Preview.NeedsApply);
        await ApplyAsync(world);
        Assert.Equal(["SWATEli/arrest_001.ogg", "SWATEli/sub_en.csv"], InGame(world));
        Assert.Equal(archive.Entries[0].Data, Bytes(world, "SWATEli/arrest_001.ogg"));

        var first = world.State.ActiveProfile.Id;
        await world.Manager.CreateProfileAsync("第二个", copyCurrent: true);
        await world.Manager.SwitchProfileAsync(world.State.Profiles.Single(p => p.Name == "第二个").Id);
        await ChooseAsync(world, mod, "TOC");
        await ApplyAsync(world);
        Assert.Equal(["TOC/arrest_001.ogg", "TOC/sub_en.csv"], InGame(world));
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);

        // A new version keeps the character of each.
        archive = Voices("2-0");
        Assert.Equal(mod.Id, (await DropAsync(world, archive)).Id);
        await ApplyAsync(world);
        Assert.Equal(["TOC/arrest_001.ogg", "TOC/sub_en.csv"], InGame(world));
        Assert.Equal(archive.Entries[0].Data, Bytes(world, "TOC/arrest_001.ogg"));
        await world.Manager.SwitchProfileAsync(first);
        await ApplyAsync(world);
        Assert.Equal(["SWATEli/arrest_001.ogg", "SWATEli/sub_en.csv"], InGame(world));

        await ChooseAsync(world, mod, null);
        await ApplyAsync(world);
        Assert.Empty(InGame(world));
        await ChooseAsync(world, mod, "SWATKing");
        await ApplyAsync(world);
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        Assert.Empty(InGame(world));
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：两个 mod 选了同一个角色的同名语音时，不是优先级高的那个生效，或者停用它以后另一个没有回来")]
    public async Task The_same_place_belongs_to_the_mod_with_the_higher_priority()
    {
        await using var world = await World.CreateAsync(scenario: "voices-same-place");
        var ours = Voices("1-0");
        var pack = new Pack("other-voices", 12);
        var other = new ModArchive("other-voices", "Other Lines.zip", "", [pack.Voice("Theirs/arrest_001.ogg", "{character}")]);
        var low = await DropAsync(world, ours);
        var high = await DropAsync(world, other);
        await world.EnableAsync(low, high);
        await world.OrderLastAsync(high);
        await ChooseAsync(world, low, "TOC");
        await ChooseAsync(world, high, "TOC", "Theirs");
        await ApplyAsync(world);
        Assert.Equal(["TOC/arrest_001.ogg", "TOC/sub_en.csv"], InGame(world));
        Assert.Equal(other.Entries[0].Data, Bytes(world, "TOC/arrest_001.ogg"));
        Assert.Contains(world.State.Conflicts.Conflicts, c => c.Kind == ConflictKind.SameTarget && c.Items.Any(i => i.EndsWith("arrest_001.ogg", StringComparison.OrdinalIgnoreCase)));

        await ChooseAsync(world, high, null, "Theirs");
        await ApplyAsync(world);
        Assert.Equal(ours.Entries[0].Data, Bytes(world, "TOC/arrest_001.ogg"));
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：原版备份里的语音勾上以后没有地方选角色，或者没勾就装进了游戏")]
    public async Task Voices_among_original_files_get_a_character_after_the_tick()
    {
        await using var world = await World.CreateAsync(scenario: "voices-backup");
        var archive = Voices("1-0", withBackup: true);
        var mod = await DropAsync(world, archive);
        await world.EnableAsync(mod);
        await ChooseAsync(world, mod, "TOC", "原版备份");
        await ApplyAsync(world);
        Assert.Empty(InGame(world));

        var choice = Assert.Single(world.Row(mod).Mod.Choices);
        await world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [Assert.Single(choice.Options).Id]);
        await ApplyAsync(world);
        Assert.Equal(["TOC/hello_001.ogg"], InGame(world));
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：分组文件里没有我选的角色，朋友听不到语音，或者他不能换成别的角色")]
    public async Task A_group_file_brings_the_character_and_the_friend_can_change_it()
    {
        await using var mine = await World.CreateAsync(scenario: "voices-mine");
        await using var friends = await World.CreateAsync(scenario: "voices-friend");
        var mod = await DropAsync(mine, Voices("1-0"));
        await mine.EnableAsync(mod);
        await ChooseAsync(mine, mod, "SWATEli");
        var group = await mine.Manager.CreateGroupAsync("语音", [mod.Id]);
        var file = Path.Combine(friends.Sandbox.Root, "voices.ronpack");
        await mine.Manager.ExportGroupAsync(group.Id, file, null, World.Ct);

        await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(file, World.Ct), "语音", enable: true, trustCode: false, null, World.Ct);
        await ApplyAsync(friends);
        Assert.Equal(["SWATEli/arrest_001.ogg", "SWATEli/sub_en.csv"], InGame(friends));
        var theirs = Assert.Single(friends.State.Mods).Mod;
        Assert.Equal("SWATEli", Assert.Single(theirs.Voices).Folder);
        await ChooseAsync(friends, theirs, "TOC");
        await ApplyAsync(friends);
        Assert.Equal(["TOC/arrest_001.ogg", "TOC/sub_en.csv"], InGame(friends));
        await friends.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：以前导入的语音，文件明明在 mod 库里，却要重新导入才能选角色")]
    public async Task Voices_that_are_in_the_library_already_need_no_second_import()
    {
        await using var world = await World.CreateAsync(scenario: "voices-before");
        var mod = await DropAsync(world, Voices("1-0"));
        await world.EnableAsync(mod);
        await world.CloseAppAsync();
        // As an earlier build wrote it: the files are there, the question is not on record.
        foreach (var path in Directory.GetFiles(world.Sandbox.Root, "*.json*", SearchOption.AllDirectories).Where(p => Path.GetFileName(p) is "library.json" or "library.json.bak" or "ronmods-mod.json"))
        {
            var json = JsonNode.Parse(File.ReadAllText(path))!;
            foreach (var entry in json["mods"]?.AsArray().Select(m => m!.AsObject()) ?? [json["mod"]!.AsObject()])
            {
                entry.Remove("voices");
                foreach (var each in entry["files"]!.AsArray()) each!.AsObject().Remove("kept");
            }
            File.WriteAllText(path, json.ToJsonString());
        }
        await world.StartAppAsync();
        await World.Within(world.Manager.CatchUpAsync(World.Ct), "CatchUpAsync");
        await ChooseAsync(world, mod, "TOC");
        await ApplyAsync(world);
        Assert.Equal(["TOC/arrest_001.ogg", "TOC/sub_en.csv"], InGame(world));
        await world.RestoreAsync();
    }
}
