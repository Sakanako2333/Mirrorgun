using System.Text;
using System.Text.Json.Nodes;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// Everything that is dropped in goes into the library. What cannot be installed counts when the mod is applied: then the whole mod stays
/// out, or only the optional part, and all others are installed.
/// </summary>
public sealed class KeptOutScenarios
{
    private const string Win64 = "ReadyOrNot/Binaries/Win64/";

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    private static ArchiveEntry Pak(string path) => new ModArchiveCatalog.Builder(path, 11).Pak(path, "../../../ReadyOrNot/Content/", [$"ReadyOrNot/Content/{Path.GetFileNameWithoutExtension(path)}/A.uasset"]);

    private static ModArchive Archive(string name, int id, params object[] files) => new(name, $"{name}-{id}-1-0-1797480690.zip", "",
        [.. files.Select(f => f as ArchiveEntry ?? new ArchiveEntry((string)f, Text("content of " + f), null, Place.NotInstalled))]);

    private static ModArchive Good() => Archive("Good", 1, Pak("good_P.pak"));
    private static ModArchive NeedsDll(string dll = "version.dll") => Archive("Needs Dll", 2, Pak("needs_P.pak"), dll, "readme.txt");

    private static async Task<ModPackage> DropAsync(World world, ModArchive archive, Guid? replace = null)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        var mod = await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replace, null, World.Ct), "CommitImportAsync");
        Assert.True(session.KeptEverything);
        // Whatever becomes of it: every file of the archive is there, at its own place.
        foreach (var entry in archive.Entries) Assert.Equal(entry.Data, File.ReadAllBytes(Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, entry.Path)));
        return mod;
    }

    private static Task ApplyAsync(World world) => World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
    private static bool InGame(World world, string name) => Directory.EnumerateFiles(world.Sandbox.GameRoot, name, SearchOption.AllDirectories).Any();

    private static async Task SettledAsync(World world, Action check)
    {
        check();
        Assert.False(world.State.Preview.NeedsApply);
        Assert.Equal(0, world.State.PendingChanges);
        await world.RestartAppAsync();
        await world.Manager.CatchUpAsync(World.Ct);
        check();
        Assert.False(world.State.Preview.NeedsApply);
    }

    [Theory(DisplayName = "坏了的话：带有不能装的 dll 的 mod 进不了库、整个装不上，或者没问过就启用了")]
    [InlineData(Win64 + "dxgi.dll", "ReShade")]
    [InlineData("dsound.dll", "ronbank")]
    public async Task A_dll_that_cannot_go_in_keeps_only_itself_out(string dll, string reason)
    {
        await using var world = await World.CreateAsync();
        var bad = await DropAsync(world, NeedsDll(dll));
        var good = await DropAsync(world, Good());
        Assert.True(world.Row(bad) is { Enabled: false, Mod.AsksFirst: true });
        Assert.Contains("还没有回答", (await Assert.ThrowsAsync<ManagerException>(() => world.Manager.SetEnabledAsync([bad.Id], true))).Message);
        await world.Manager.SettleAsync([bad.Id], false);
        await world.EnableAsync(bad, good);
        await ApplyAsync(world);
        await SettledAsync(world, () =>
        {
            Assert.True(world.Row(good).Applied && world.Row(bad) is { Applied: true, Blocked: null, Mod.AsksFirst: false });
            Assert.True(InGame(world, "needs_P.pak") && !InGame(world, Path.GetFileName(dll)));
            foreach (var part in new[] { Path.GetFileName(dll), reason, "手动安装" }) Assert.Contains(part, Refusals.LeftOut(world.Row(bad).Mod.Files));
        });
        await world.DisableAsync(bad, good);
        await ApplyAsync(world);
        world.AssertPristine("after all were switched off");
    }

    [Theory(DisplayName = "坏了的话：没选放哪里就装了 pak，选了位置却没放、没问信任，或者改主意后还留着一半")]
    [InlineData(true, "version.dll")]
    [InlineData(false, "version.dll")]
    [InlineData(false, "MyPlugin.dll")]
    [InlineData(false, "x.asi")]
    public async Task The_player_says_where_a_dll_goes(bool alone, string name)
    {
        await using var world = await World.CreateAsync(scenario: "place-" + alone + name);
        ModArchive Loader(string version, string text) => new("Loader", $"Loader-7-{version}-1797480690.zip", "", [.. alone ? [] : new[] { Pak("loader_P.pak") }, new("Copy this/" + name, Text(text), null, Place.GameFile), new("Copy this/plugins/x.ini", Text("x=1"), null, Place.GameFile), new("readme.txt", Text("Read me, please."), null, Place.GameFile)]);
        string? Dll(string path) => File.Exists(world.Sandbox.GameFile(Win64 + path)) ? File.ReadAllText(world.Sandbox.GameFile(Win64 + path)) : null;
        var mod = await DropAsync(world, Loader("1-0", "dll"));
        Assert.True(world.Row(mod) is { Enabled: false, Mod: { AsksFirst: true, WaitsForPlace: true } });
        Assert.Contains("还没有回答", (await Assert.ThrowsAsync<ManagerException>(() => world.Manager.SetEnabledAsync([mod.Id], true))).Message);
        // There is no such answer as the rest without the dll.
        await world.Manager.SettleAsync([mod.Id], false);
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.SetEnabledAsync([mod.Id], true));
        await world.Manager.SettleAsync([mod.Id], true);
        // It runs code now, so the source counts too.
        Assert.Contains("信任", (await Assert.ThrowsAsync<ManagerException>(() => world.Manager.SetEnabledAsync([mod.Id], true))).Message);
        await world.Manager.TrustAsync([mod.Id]);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.Equal(("dll", "x=1", null, true), (Dll(name), Dll("plugins/x.ini"), Dll("readme.txt"), world.Row(mod).Applied)));

        // An update with the same dll goes where the old one was, and nobody asks again.
        Assert.Equal(mod.Id, (await DropAsync(world, Loader("1-1", "newer dll"), mod.Id)).Id);
        await ApplyAsync(world);
        Assert.Equal("newer dll", Dll(name));
        Assert.True(world.Row(mod) is { Applied: true, Enabled: true, Mod: { AsksFirst: false, NeedsTrust: false } });

        // In another profile it is on too. Taking the place back switches it off here, and there it is kept out as a whole.
        var here = world.State.ActiveProfile.Id;
        var other = await world.Manager.CreateProfileAsync("Other", copyCurrent: true);
        await world.Manager.SettleAsync([mod.Id], false);
        Assert.True(world.Row(mod) is { Enabled: false, Mod: { WaitsForPlace: true, AsksFirst: true } });
        await ApplyAsync(world);
        world.AssertPristine("after the place was taken back");
        await world.Manager.SwitchProfileAsync(world.State.ActiveProfile.Id == here ? other.Id : here);
        await ApplyAsync(world);
        await SettledAsync(world, () =>
        {
            Assert.True(world.Row(mod) is { Enabled: true, Applied: false, Blocked.Reason: BlockReason.PlaceNotChosen });
            Assert.Contains(name, world.Row(mod).Blocked!.Message);
        });
        world.AssertPristine("in the other profile");
        await world.Manager.SettleAsync([mod.Id], true);
        await ApplyAsync(world);
        Assert.Equal(("newer dll", true), (Dll(name), world.Row(mod).Applied));
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("after the mod was switched off");
    }

    [Theory(DisplayName = "坏了的话：带着游戏程序的包没问就装了里面的 dll 和 ini，选了装却没装，或者停用后游戏原来的没换回来")]
    [InlineData(Win64)]
    [InlineData("Win64/")]
    public async Task What_came_with_the_games_program_is_for_the_player_to_say(string folder)
    {
        await using var world = await World.CreateAsync(scenario: "whole-" + folder.Length);
        const string config = GameConfigPaths.Root + "/AILevelData.ini";
        FileTools.Write(world.Sandbox.GameFile(Win64 + "tbb.dll"), Text("the game's own tbb"));
        FileTools.Write(world.Sandbox.GameFile(config), Text("the game's own levels"));
        world.Rebaseline();
        var mod = await DropAsync(world, Archive("Whole", 9192, folder + "ReadyOrNotSteam-Win64-Shipping.exe", folder + "tbb.dll", folder + "mod.dll", folder + "RedpointEOS/EOSSDK-Win64-Shipping.dll", folder + "Difficulty.Mine", config).Entries is var entries
            ? new ModArchive("Whole", "Whole-9192-1-0-1797480690.zip", "", [.. entries, Pak("whole_P.pak")]) : throw new InvalidOperationException());
        Assert.True(world.Row(mod) is { Enabled: false, Mod: { AsksFirst: true, PlacesFilesOfTheGame: true } });
        string Read(string path) => File.Exists(world.Sandbox.GameFile(path)) ? File.ReadAllText(world.Sandbox.GameFile(path)) : "";
        await world.Manager.SettleAsync([mod.Id], false);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.Equal(("the game's own tbb", "the game's own levels", false, true), (Read(Win64 + "tbb.dll"), Read(config), InGame(world, "mod.dll"), InGame(world, "whole_P.pak"))));

        await world.Manager.SettleAsync([mod.Id], true);
        // Code runs with it now, so the source counts.
        Assert.True(world.Row(mod).Mod.NeedsTrust);
        await world.Manager.TrustAsync([mod.Id]);
        Assert.Contains(world.State.Preview.Steps, s => s.BacksUpOriginal && s.Target.RelativePath == Win64 + "tbb.dll");
        await ApplyAsync(world);
        await SettledAsync(world, () =>
        {
            Assert.NotEqual("the game's own tbb", Read(Win64 + "tbb.dll"));
            Assert.NotEqual("the game's own levels", Read(config));
            Assert.True(InGame(world, "mod.dll") && InGame(world, "Difficulty.Mine"));
            Assert.False(InGame(world, "EOSSDK-Win64-Shipping.dll"));
            Assert.Contains("EOSSDK-Win64-Shipping.dll", Refusals.LeftOut(world.Row(mod).Mod.Files));
        });
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("after the mod was switched off");
    }

    [Theory(DisplayName = "坏了的话：名字像原版备份的文件没问就装了，或者想装却勾不上")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_looks_like_a_copy_of_the_original_can_be_ticked(bool alone)
    {
        await using var world = await World.CreateAsync(scenario: "original-" + alone);
        const string bank = GameFolders.Fmod + "/Weapons.bank";
        ArchiveEntry Bank(string path, string text) => new(path, Text(text), null, Place.GameFile);
        var mod = await DropAsync(world, new ModArchive("Sounds", "Sounds-10-1-0-1797480690.zip", "", [.. alone ? [] : new[] { Bank("Weapons.bank", "of the mod") }, Bank("Backup/Weapons.bank", "of the backup"), Bank("Backup/Music.bank", "music of the backup")]));
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        await SettledAsync(world, () =>
        {
            Assert.Equal(!alone, File.ReadAllBytes(world.Sandbox.GameFile(bank)).AsSpan().SequenceEqual(Text("of the mod")));
            Assert.Equal(alone ? BlockReason.NothingToInstall : null, world.Row(mod).Blocked?.Reason);
        });
        var choice = Assert.Single(world.Row(mod).Mod.Choices);
        var backup = choice.Options.Single(o => o.Files.Contains("Backup/Weapons.bank"));
        Assert.False(backup.Picked);
        Assert.Contains("一般不用装", Refusals.Remark(world.Row(mod).Mod.Files.Where(f => backup.Files.Contains(f.LibraryPath)).Select(f => (f.BesideRefused, f.LooksOriginal))));
        await World.Within(world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [backup.Id]), "ChooseConfigAsync");
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.True(world.Row(mod) is { Applied: true, Blocked: null } && File.ReadAllBytes(world.Sandbox.GameFile(bank)).AsSpan().SequenceEqual(Text("of the backup"))));
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("after the mod was switched off");
    }

    [Fact(DisplayName = "坏了的话：做地图的工程包没问就启用，或者问过了 ini 还是没装")]
    public async Task A_project_for_maps_asks_first()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Archive("Framework", 1384, "Map/ReadyOrNot.uproject", "Map/ReadyOrNot/Config/DefaultGame.ini"));
        Assert.True(world.Row(mod) is { Enabled: false, Mod.AsksFirst: true });
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.SetEnabledAsync([mod.Id], true));
        await world.Manager.SettleAsync([mod.Id], false);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.True(world.Row(mod).Applied && InGame(world, "DefaultGame.ini")));
    }

    [Theory(DisplayName = "坏了的话：没有东西可装的压缩包进不了库，或者启用后没说为什么没效果")]
    [InlineData("说明", "readme.txt", "preview.png")]
    [InlineData("配置文件", "Engine.ini")]
    [InlineData("工具程序", "Setup.exe")]
    [InlineData("制作素材", "Content/A.uasset", "Content/A.uexp")]
    [InlineData("认不出用途", "a.xyz")]
    [InlineData("另一个压缩包", "inner.zip")]
    [InlineData("看不出", "dxgi.dll")]
    public async Task With_nothing_to_install_it_is_in_the_library_and_says_so(string reason, params string[] files)
    {
        await using var world = await World.CreateAsync();
        var empty = await DropAsync(world, Archive("Empty", 4, [.. files]));
        var good = await DropAsync(world, Good());
        await world.EnableAsync(empty, good);
        await ApplyAsync(world);
        await SettledAsync(world, () =>
        {
            Assert.True(world.Row(good).Applied);
            var block = world.Row(empty).Blocked!;
            Assert.Equal(BlockReason.NothingToInstall, block.Reason);
            Assert.Contains(reason, block.Message);
            // Nor is it taken for a mod whose records were lost.
            Assert.DoesNotContain(world.State.Notices, n => n.Contains("Empty", StringComparison.Ordinal));
        });
        await world.DisableAsync(good);
        await ApplyAsync(world);
        world.AssertPristine("with only the empty one enabled");
        await World.Within(world.Manager.RemoveModAsync(empty.Id, World.Ct), "RemoveModAsync");
        Assert.DoesNotContain(world.State.Mods, m => m.Mod.Id == empty.Id);
    }

    [Fact(DisplayName = "坏了的话：空的压缩包、UE4SS 的错误下载也被当成 mod 收进库")]
    public async Task What_is_no_mod_at_all_is_still_refused()
    {
        await using var world = await World.CreateAsync();
        foreach (var archive in new[] { Archive("Nothing", 5), Archive("UE4SS", 6, "ue4ss/UE4SS.dll", "ue4ss/UE4SS-settings.ini"), Archive("zDEV-UE4SS_v4.0.0", 7, "ue4ss/UE4SS.pdb", "ue4ss/UE4SS.dll", "ue4ss/UE4SS-settings.ini", "dwmapi.dll") })
            await Assert.ThrowsAsync<ManagerException>(() => DropAsync(world, archive));
        Assert.Empty(world.State.Mods);
    }

    private static ModArchive Parts() => Archive("Parts", 8, Pak("Main/main_P.pak"), Pak("Optional/extra_P.pak"), "Optional/" + Win64 + "dxgi.dll", "Optional/" + Win64 + "x.asi");

    [Fact(DisplayName = "坏了的话：可选部分的 dll 不能装，主要部分也跟着装不上；或者和它放在一起的 pak 没问就装了、想装却勾不上")]
    public async Task What_lies_beside_an_optional_dll_is_for_the_player_to_pick()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Parts());
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        void Check(bool extra)
        {
            Assert.True(world.Row(mod) is { Applied: true, Blocked: null });
            Assert.Equal((true, extra), (InGame(world, "main_P.pak"), InGame(world, "extra_P.pak")));
            Assert.False(InGame(world, "dxgi.dll"));
            var left = Refusals.PartLeftOut(world.Row(mod).Mod.Files)!;
            Assert.True(left.Contains("dxgi.dll", StringComparison.Ordinal) && left.Contains("ReShade", StringComparison.Ordinal), left);
        }
        await SettledAsync(world, () => Check(extra: false));

        // Picked later in the main window, and taken back again.
        var choice = Assert.Single(world.Row(mod).Mod.Choices);
        var option = Assert.Single(choice.Options, o => o.Files.Contains("Optional/extra_P.pak"));
        Assert.False(option.Picked);
        await World.Within(world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [option.Id]), "ChooseConfigAsync");
        await ApplyAsync(world);
        await SettledAsync(world, () => Check(extra: true));
        Assert.Equal("dxgi.dll", world.Row(mod).Mod.Files.Single(f => f.LibraryPath == "Optional/extra_P.pak").BesideRefused);

        // A friend gets what is in use, and hears about the dll as well.
        var pack = Path.Combine(world.Sandbox.Root, "mods.ronpack");
        await World.Within(world.Manager.ExportProfileAsync(world.State.ActiveProfile.Id, pack, null, World.Ct), "ExportProfileAsync");
        await using (var friends = await World.CreateAsync(scenario: "friend"))
        {
            await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "Theirs", enable: true, trustCode: true, null, World.Ct);
            await ApplyAsync(friends);
            Assert.True(Assert.Single(friends.State.Mods).Applied && InGame(friends, "main_P.pak") && InGame(friends, "extra_P.pak"));
            Assert.Contains("dxgi.dll", Refusals.PartLeftOut(friends.State.Mods[0].Mod.Files));
        }

        choice = Assert.Single(world.Row(mod).Mod.Choices);
        await World.Within(world.Manager.ChooseConfigAsync(mod.Id, choice.Id, []), "ChooseConfigAsync");
        await ApplyAsync(world);
        await SettledAsync(world, () => Check(extra: false));
    }

    [Fact(DisplayName = "坏了的话：导入时勾上和 dll 放在一起的脚本，却没有装进游戏")]
    public async Task Ticked_on_import_it_is_installed()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", "Parts-9-1-0-1797480690.zip");
        FileTools.Write(path, Archive("Parts", 9, Pak("Main/main_P.pak"), "Optional/Loader/version.dll", "Optional/Loader/Foo/Scripts/main.lua", "Optional/Loader/Foo/enabled.txt").ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        var group = Assert.Single(session.Analysis.Variants);
        var choices = ImportChoices.Defaults(session.Analysis) with { SelectedOptions = new Dictionary<string, IReadOnlySet<string>> { [group.Id] = group.Options.Select(o => o.Id).ToHashSet() } };
        var mod = await World.Within(world.Manager.CommitImportAsync(session, choices, null, null, World.Ct), "CommitImportAsync");
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.True(world.Row(mod).Applied && InGame(world, "main_P.pak") && File.Exists(world.Sandbox.GameFile(Ue4ssPaths.ModsRoot(Ue4ssLayout.New) + "/Foo/Scripts/main.lua")) && !InGame(world, "version.dll")));
    }

    [Fact(DisplayName = "坏了的话：开发版里答过“只装其余的”，升级后还只装了一半")]
    public async Task An_answer_that_is_no_longer_there_counts_as_none()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, NeedsDll());
        await world.CloseAppAsync();
        foreach (var path in new[] { Path.Combine(world.Sandbox.DataRoot, "library.json"), Path.Combine(world.Sandbox.DataRoot, "profiles.json"), Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, "ronmods-mod.json") })
        {
            var json = JsonNode.Parse(File.ReadAllText(path))!;
            (json["mods"]?[0] ?? json["mod"] ?? json)!["settled"] = true;
            if (json["profiles"]?[0]?["enabled"] is JsonArray enabled) enabled.Add(mod.Id.ToString());
            File.WriteAllText(path, json.ToJsonString());
        }
        await world.OpenAppAsync();
        Assert.True(world.Row(mod) is { Enabled: true, Blocked.Reason: BlockReason.PlaceNotChosen, Mod: { IsSettled: true, AsksFirst: true } });
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.False(InGame(world, "needs_P.pak")));
        await world.DisableAsync(mod);
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.SetEnabledAsync([mod.Id], true));
    }

    [Fact(DisplayName = "坏了的话：更新成带有没写明位置的 dll 的新版后，还没问就只装了一半，或者换回原来的版本后仍说缺文件")]
    public async Task An_update_brings_the_reason_and_takes_it_away_again()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Archive("Needs Dll", 2, Pak("needs_P.pak")));
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.True(InGame(world, "needs_P.pak"));
        Assert.Equal(mod.Id, (await DropAsync(world, NeedsDll(), mod.Id)).Id);
        await ApplyAsync(world);
        // With the dll or not at all.
        Assert.True(world.Row(mod) is { Applied: false, Blocked.Reason: BlockReason.PlaceNotChosen, Mod.AsksFirst: true } && !InGame(world, "needs_P.pak"));
        await DropAsync(world, Archive("Needs Dll", 2, Pak("needs_P.pak")), mod.Id);
        await ApplyAsync(world);
        Assert.True(world.Row(mod) is { Applied: true, Blocked: null, Mod.AsksFirst: false } && InGame(world, "needs_P.pak"));
        Assert.Null(Refusals.LeftOut(world.Row(mod).Mod.Files));
    }

    [Fact(DisplayName = "坏了的话：以前版本导入、一直能用的 mod，升级后突然被取出游戏")]
    public async Task What_an_older_version_installed_stays()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, NeedsDll());
        await world.CloseAppAsync();
        // 1.2.0 imported such a mod with a warning and wrote no marks.
        foreach (var path in new[] { Path.Combine(world.Sandbox.DataRoot, "library.json"), Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, "ronmods-mod.json") })
        {
            var text = File.ReadAllText(path);
            Assert.Contains("\"refused\"", text);
            File.WriteAllText(path, string.Join('\n', text.Split('\n').Where(l => !l.Contains("\"refused", StringComparison.Ordinal) && !l.Contains("\"askedPlace", StringComparison.Ordinal) && !l.Contains("\"kindUnplaced", StringComparison.Ordinal) && !l.Contains("\"settled", StringComparison.Ordinal))));
            Assert.NotNull(JsonNode.Parse(File.ReadAllText(path), documentOptions: new() { AllowTrailingCommas = true }));
        }
        await world.OpenAppAsync();
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.True(world.Row(mod) is { Applied: true, Blocked: null } && InGame(world, "needs_P.pak")));
    }

    [Fact(DisplayName = "坏了的话：经过分组文件或 zip 后，没写明位置的 dll 没跟着走，朋友那边没有问、只装了一半")]
    public async Task Through_a_group_file_the_reason_goes_along()
    {
        await using var world = await World.CreateAsync(scenario: "sender");
        var bad = await DropAsync(world, NeedsDll());
        var part = await DropAsync(world, Archive("Parts", 8, Pak("Main/main_P.pak"), "Optional/" + Win64 + "dxgi.dll"));
        var empty = await DropAsync(world, Archive("Empty", 4, "Engine.ini"));
        await world.EnableAsync(part, empty);
        var pack = Path.Combine(world.Sandbox.Root, "mods.ronpack");
        // The profile leaves out what has nothing to hand on, and names it. A group is refused, as with every other mod that cannot be exported.
        Assert.Equal(["Empty"], await World.Within(world.Manager.ExportProfileAsync(world.State.ActiveProfile.Id, pack, null, World.Ct), "ExportProfileAsync"));
        var group = await world.Manager.CreateGroupAsync("All", [bad.Id, empty.Id]);
        var error = await Assert.ThrowsAsync<ManagerException>(() => world.Manager.ExportGroupAsync(group.Id, pack + "2", null, World.Ct));
        Assert.True(error.Message.Contains("Empty", StringComparison.Ordinal) && error.Message.Contains("没有能装进游戏的文件", StringComparison.Ordinal), error.Message);

        // One that waits for a place is handed on with its dll, so that the friend can be asked.
        await world.Manager.ExportGroupAsync((await world.Manager.CreateGroupAsync("Both", [bad.Id, part.Id])).Id, pack, null, World.Ct);
        var zip = Path.Combine(world.Sandbox.Root, "needs.zip");
        await world.Manager.ExportModAsync(bad.Id, null, zip, null, World.Ct);

        await using var friends = await World.CreateAsync(scenario: "friend");
        await using (var session = await friends.Manager.BeginImportAsync([zip], World.Ct))
            Assert.True(session.Analysis.Files.Count(f => f.AskedPlace is not null) == 2 && session.Analysis.Files.Single(f => f.Refused is not null).AskedPlace!.RelativePath == Win64 + "version.dll");
        var result = await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "Theirs", enable: true, trustCode: true, null, World.Ct);
        Assert.Contains(result.Warnings, w => w.Contains("Needs Dll", StringComparison.Ordinal) && w.Contains("启用时会问", StringComparison.Ordinal));
        var theirs = friends.State.Mods.Single(m => m.Mod.Name == bad.Name);
        Assert.True(theirs is { Enabled: false, Mod: { AsksFirst: true, WaitsForPlace: true, Source.Untrusted: false } });
        // Again: it is the same mod.
        Assert.Equal((0, 2), (await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "Again", enable: true, trustCode: true, null, World.Ct)) is var again ? (again.Added, again.Reused) : default);
        await friends.Manager.SettleAsync([theirs.Mod.Id], true);
        await friends.EnableAsync(theirs.Mod);
        await ApplyAsync(friends);
        await SettledAsync(friends, () =>
        {
            var row = friends.State.Mods.Single(m => m.Mod.Name == bad.Name);
            Assert.True(row.Applied && InGame(friends, "needs_P.pak") && File.Exists(friends.Sandbox.GameFile(Win64 + "version.dll")));
            var other = friends.State.Mods.Single(m => m.Mod.Name == part.Name);
            Assert.True(other.Applied && InGame(friends, "main_P.pak"));
            Assert.Contains("dxgi.dll", Refusals.PartLeftOut(other.Mod.Files));
        });
    }

    [Theory(DisplayName = "坏了的话：玩家自己放在 Win64 里的说明被换掉，或者因为它整个 mod 装不上")]
    [InlineData("mine")]
    [InlineData("content of the mod")]
    public async Task A_text_that_the_player_put_there_stays_and_the_mod_is_installed(string mine)
    {
        await using var world = await World.CreateAsync();
        var readme = world.Sandbox.GameFile(Win64 + "README.txt");
        File.WriteAllText(readme, mine);
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", "Comms-9-1-0-1797480690.zip");
        FileTools.Write(path, new ModArchive("Comms", "", "", [new(Win64 + "version.dll", Text("dll"), null, Place.GameFile), new(Win64 + "README.txt", Text("content of the mod"), null, Place.GameFile)]).ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        var mod = await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { TrustGameDll = true }, null, null, World.Ct), "CommitImportAsync");
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        await SettledAsync(world, () =>
        {
            Assert.True(world.Row(mod) is { Applied: true, Blocked: null });
            Assert.Equal((mine, true), (File.ReadAllText(readme), InGame(world, "version.dll")));
            Assert.Contains("README.txt", Assert.Single(world.State.Preview.Skipped).Reason);
        });
        // Once it is gone, there is room for the one of the mod.
        File.Delete(readme);
        await world.Manager.RefreshAsync(World.Ct);
        Assert.True(world.State.Preview.NeedsApply);
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.True(world.Row(mod).Applied && File.ReadAllText(readme) == "content of the mod"));
        File.Delete(readme);
        File.WriteAllText(readme, mine);
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        Assert.False(InGame(world, "version.dll"));
        world.AssertSurvives(Text(mine), "the text of the player");
    }

    [Fact(DisplayName = "坏了的话：更新带来地图工程的 ini，没确认就装进游戏")]
    public async Task Settings_of_a_project_that_an_update_brings_wait_for_the_player()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Archive("Map", 1384, Pak("map_P.pak")));
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        await DropAsync(world, Archive("Map", 1384, Pak("map_P.pak"), "Map/ReadyOrNot.uproject", "Map/ReadyOrNot/Config/DefaultGame.ini"), mod.Id);
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.True(world.Row(mod) is { Applied: false, Blocked.Reason: BlockReason.NotConfirmed } && !InGame(world, "DefaultGame.ini")));
        await world.DisableAsync(mod);
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.SetEnabledAsync([mod.Id], true));
        await world.Manager.SettleAsync([mod.Id], false);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.True(world.Row(mod).Applied && InGame(world, "DefaultGame.ini"));
    }

    [Fact(DisplayName = "坏了的话：地图工程包的可选 ini 后来勾上，没确认就进了游戏")]
    public async Task Optional_settings_of_a_project_do_not_get_in_unasked()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Archive("Map", 81, Pak("Main/map_P.pak"), "Map.uproject", "Optional/ReadyOrNot/Config/DefaultGame.ini"));
        Assert.False(mod.AsksFirst);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        var choice = Assert.Single(world.Row(mod).Mod.Choices);
        await world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [Assert.Single(choice.Options).Id]);
        await ApplyAsync(world);
        Assert.True(world.Row(mod).Blocked?.Reason == BlockReason.NotConfirmed && !InGame(world, "DefaultGame.ini"));
        await world.Manager.SettleAsync([mod.Id], false);
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.True(world.Row(mod).Applied && InGame(world, "DefaultGame.ini")));
    }

    [Fact(DisplayName = "坏了的话：地图工程包经过分组文件后，朋友启用前没有再问")]
    public async Task A_project_from_a_group_file_is_asked_about()
    {
        await using var world = await World.CreateAsync(scenario: "sender");
        await using var friends = await World.CreateAsync(scenario: "friend");
        var mod = await DropAsync(world, Archive("Map", 80, "Map/ReadyOrNot.uproject", "Map/ReadyOrNot/Config/DefaultGame.ini"));
        await world.Manager.SettleAsync([mod.Id], false);
        await world.EnableAsync(mod);
        var pack = Path.Combine(world.Sandbox.Root, "map.ronpack");
        await world.Manager.ExportProfileAsync(world.State.ActiveProfile.Id, pack, null, World.Ct);
        await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "Theirs", enable: true, trustCode: false, null, World.Ct);
        var theirs = Assert.Single(friends.State.Mods);
        Assert.True(theirs is { Enabled: false, Mod: { AsksFirst: true, IsMapProject: true } });
        await friends.Manager.SettleAsync([theirs.Mod.Id], false);
        await friends.EnableAsync(theirs.Mod);
        await ApplyAsync(friends);
        await SettledAsync(friends, () => Assert.True(InGame(friends, "DefaultGame.ini")));
        // And from there to somebody else.
        await friends.Manager.ExportProfileAsync(friends.State.ActiveProfile.Id, pack + "2", null, World.Ct);
        Assert.Contains((await friends.Manager.ReadPackAsync(pack + "2", World.Ct)).Contents.Mods[0].Refused, f => f.LibraryPath == "Map/ReadyOrNot.uproject");
    }

    [Fact(DisplayName = "坏了的话：两个版本的同名 dll 不能选，或者选了装进去的是另一个、两个设置混在一起")]
    public async Task Of_two_versions_of_a_dll_the_picked_one_is_installed()
    {
        await using var world = await World.CreateAsync();
        ArchiveEntry File_(string path, string content) => new(path, Text(content), null, Place.GameFile);
        ModArchive Loader(string version) => Archive("Loader", 7, Pak("loader_P.pak"), File_("v1/version.dll", "one " + version), File_("v1/x.ini", "x=1"), File_("v2/version.dll", "two " + version), File_("v2/x.ini", "x=2"));
        string? Read(string name) => File.Exists(world.Sandbox.GameFile(Win64 + name)) ? File.ReadAllText(world.Sandbox.GameFile(Win64 + name)) : null;
        var mod = await DropAsync(world, Loader("a"));
        var choice = Assert.Single(world.Row(mod).Mod.Choices);
        Assert.Equal(["v1", "v2"], choice.Options.Select(o => o.Title));
        Assert.True(world.Row(mod) is { Enabled: false, Mod.WaitsForPlace: true });
        // Which one can be said before there is a place, too.
        await world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [choice.Options[1].Id]);
        Assert.True(world.Row(mod).Mod.WaitsForPlace);
        await world.Manager.SettleAsync([mod.Id], true);
        await world.Manager.TrustAsync([mod.Id]);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.Equal(("two a", "x=2", true), (Read("version.dll"), Read("x.ini"), InGame(world, "loader_P.pak"))));

        // The settings of each version are its own.
        FileTools.OverwriteInPlace(world.Sandbox.GameFile(Win64 + "x.ini"), Text("x=mine"), DateTime.UtcNow);
        await world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [choice.Options[0].Id]);
        await ApplyAsync(world);
        await SettledAsync(world, () => Assert.Equal(("one a", "x=1"), (Read("version.dll"), Read("x.ini"))));
        await world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [choice.Options[1].Id]);
        await ApplyAsync(world);
        Assert.Equal(("two a", "x=mine"), (Read("version.dll"), Read("x.ini")));

        // An update keeps the place, and no place means nothing of it.
        await DropAsync(world, Loader("b"), mod.Id);
        await ApplyAsync(world);
        Assert.True(world.Row(mod) is { Applied: true, Mod.AsksFirst: false } && Read("version.dll")!.EndsWith(" b", StringComparison.Ordinal));
        await world.Manager.SettleAsync([mod.Id], false);
        await ApplyAsync(world);
        world.AssertPristine("after the place was taken back");
    }

    [Fact(DisplayName = "坏了的话：附带工具自己用的 dll 也来问放哪里，或者被装进游戏")]
    public async Task A_dll_of_a_tool_stays_in_the_library_without_a_question()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Archive("Kit", 9, Pak("kit_P.pak"), "Tools/repak/repak.exe", "Tools/repak/oodle.dll"));
        Assert.True(world.Row(mod) is { Mod.AsksFirst: false });
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        await SettledAsync(world, () =>
        {
            Assert.True(world.Row(mod) is { Applied: true, Blocked: null } && InGame(world, "kit_P.pak") && !InGame(world, "oodle.dll"));
            Assert.Equal(RefusalReason.OfATool, world.Row(mod).Mod.Files.Single(f => f.LibraryPath.EndsWith("oodle.dll", StringComparison.Ordinal)).Refused?.Reason);
            Assert.Empty(Refusals.Remarks(world.Row(mod).Mod));
        });
    }
}
