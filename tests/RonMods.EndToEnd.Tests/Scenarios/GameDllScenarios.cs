using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>Mods with a dll beside the game's exe: all of one or nothing, never over a file that is not ours, and out again completely.</summary>
public sealed class GameDllScenarios
{
    private const string Win64 = "ReadyOrNot/Binaries/Win64/";

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    private static ModArchive Archive(string name, int id, string version, params (string Path, string Content)[] files) =>
        new(name, $"{name}-{id}-{version}-1797480690.zip", "", [.. files.Select(f => new ArchiveEntry(Win64 + f.Path, Text(f.Content), FileKind.GameDll, Place.GameFile))]);

    private static ModArchive Comms(string version = "1-0", string dll = "comms dll") => Archive("Comms", 9165, version, ("version.dll", dll), ("Comms.ini", "volume=1"), ("Comms_beep.wav", "beep"));
    private static ModArchive Brain() => Archive("Brain", 10260, "1-0", ("version.dll", "brain loader"), ("Brain/Brain.dll", "brain"), ("Brain/Brain.ini", "smart=1"), ("Brain/README.md", "# Brain"));
    private static ModArchive Arrest() => Archive("Arrest", 9592, "1-0", ("hid.dll", "hid"), ("arrest.dll", "arrest"));

    private static async Task<ModPackage> DropAsync(World world, ModArchive archive, bool trust = true)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        return await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { TrustGameDll = trust }, session.ExistingMod?.Id, null, World.Ct), "CommitImportAsync");
    }

    private static Task ApplyAsync(World world) => World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
    private static string InGame(World world, string path) => world.Sandbox.GameFile(Win64 + path);
    private static string? Read(World world, string path) => File.Exists(InGame(world, path)) ? File.ReadAllText(InGame(world, path)) : null;

    [Fact(DisplayName = "坏了的话：没有勾选信任，带 dll 的 mod 进不了库，或者没问过就启用、装进了游戏")]
    public async Task Without_the_tick_it_is_kept_and_stays_off()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Comms(), trust: false);
        foreach (var entry in Comms().Entries) Assert.Equal(entry.Data, File.ReadAllBytes(Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, entry.Path)));
        Assert.True(world.State.Settings.EnableAfterImport);
        Assert.True(world.Row(mod) is { Enabled: false, Mod.NeedsTrust: true });
        await ApplyAsync(world);
        Assert.Null(Read(world, "version.dll"));
        await world.RestartAppAsync();
        Assert.Contains("信任", (await Assert.ThrowsAsync<ManagerException>(() => world.Manager.SetEnabledAsync([mod.Id], true))).Message);
        await world.Manager.TrustAsync([mod.Id]);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal("comms dll", Read(world, "version.dll"));
    }

    [Fact(DisplayName = "坏了的话：更新时没有勾选信任，新的 dll 没问过就装进了游戏，或者旧的留在里面")]
    public async Task An_update_without_the_tick_goes_off_until_there_is_a_yes()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Comms());
        var first = world.State.ActiveProfile;
        await world.EnableAsync(mod);
        var second = await world.Manager.CreateProfileAsync("第二个", copyCurrent: true);
        await ApplyAsync(world);
        Assert.Equal(mod.Id, (await DropAsync(world, Comms("2-0", "new dll"), trust: false)).Id);
        Assert.True(world.Row(mod) is { Enabled: false, Mod.NeedsTrust: true });
        await ApplyAsync(world);
        Assert.Null(Read(world, "version.dll"));
        // Ticked in the other profile, and blocked there all the same.
        await world.Manager.SwitchProfileAsync(second.Id);
        Assert.True(world.Row(mod) is { Enabled: true, Blocked.Reason: BlockReason.NotTrusted });
        await ApplyAsync(world);
        Assert.Null(Read(world, "version.dll"));
        await world.Manager.TrustAsync([mod.Id]);
        await ApplyAsync(world);
        Assert.Equal("new dll", Read(world, "version.dll"));
        await world.Manager.SwitchProfileAsync(first.Id);
        Assert.False(world.Row(mod).Enabled);
    }

    [Fact(DisplayName = "坏了的话：带 dll 的 mod 没有整套装上，或者停用后有文件留在游戏里")]
    public async Task In_and_out_as_a_whole()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Brain());
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.True(world.Row(mod).Applied);
        Assert.Equal(("brain loader", "brain", "smart=1", "# Brain"), (Read(world, "version.dll"), Read(world, "Brain/Brain.dll"), Read(world, "Brain/Brain.ini"), Read(world, "Brain/README.md")));
        await world.RestartAppAsync();
        Assert.True(world.Row(mod).Applied);
        Assert.False(world.State.Preview.NeedsApply);
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("after the mod was switched off");
    }

    [Fact(DisplayName = "坏了的话：玩家改过的 ini 停用后丢了，或者更新后没换成新版的")]
    public async Task Changed_settings_are_kept_and_come_back()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Comms());
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        File.WriteAllText(InGame(world, "Comms.ini"), "volume=9");
        await world.Manager.RefreshAsync(World.Ct);
        Assert.False(world.State.Preview.NeedsApply);

        Assert.Equal(mod.Id, (await DropAsync(world, Comms("1-1", "newer dll"))).Id);
        await ApplyAsync(world);
        Assert.Equal(("newer dll", "volume=1"), (Read(world, "version.dll"), Read(world, "Comms.ini")));
        Assert.Contains(world.State.Notices, n => n.Contains("已经删掉") && n.Contains("Comms.ini"));
        Assert.Empty(world.State.StoredPlayerFiles);
        File.WriteAllText(InGame(world, "Comms.ini"), "volume=9");

        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("after the mod was switched off");
        Assert.Equal(["Comms.ini"], Assert.Single(world.State.StoredPlayerFiles).Files);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal("volume=9", Read(world, "Comms.ini"));
    }

    [Fact(DisplayName = "坏了的话：移除时改过的设置还留着，或者把别的 mod 的也删了")]
    public async Task Removing_deletes_its_own_settings_and_no_others()
    {
        await using var world = await World.CreateAsync();
        var comms = await DropAsync(world, Comms());
        var other = await DropAsync(world, Archive("Other", 1, "1-0", ("winmm.dll", "asi loader"), ("plugins/other.asi", "asi"), ("plugins/other.ini", "x=1")));
        await world.EnableAsync(comms, other);
        await ApplyAsync(world);
        File.WriteAllText(InGame(world, "Comms.ini"), "volume=9");
        File.WriteAllText(InGame(world, "plugins/other.ini"), "x=2");
        await world.DisableAsync(other);
        await ApplyAsync(world);
        await World.Within(world.Manager.RemoveModAsync(comms.Id, World.Ct), "RemoveModAsync");
        world.AssertPristine("after both mods left");
        Assert.Equal(["plugins/other.ini"], world.State.StoredPlayerFiles.SelectMany(s => s.Files).Order(StringComparer.Ordinal));
        await world.EnableAsync(other);
        await ApplyAsync(world);
        Assert.Equal("x=2", Read(world, "plugins/other.ini"));
    }

    [Fact(DisplayName = "坏了的话：两个 mod 抢同一个 dll 时混着装，或者没说和谁冲突")]
    public async Task The_mod_with_the_higher_priority_gets_the_dll_whole()
    {
        await using var world = await World.CreateAsync();
        var comms = await DropAsync(world, Comms());
        var brain = await DropAsync(world, Brain());
        var arrest = await DropAsync(world, Arrest());
        await world.EnableAsync(comms, brain, arrest);
        await world.OrderLastAsync(comms, brain);
        await ApplyAsync(world);
        Assert.Equal(("brain loader", null, null, "hid"), (Read(world, "version.dll"), Read(world, "Comms.ini"), Read(world, "Comms_beep.wav"), Read(world, "hid.dll")));
        Assert.True(world.Row(brain).Applied && world.Row(arrest).Applied && !world.Row(comms).Applied);
        var block = world.Row(comms).Blocked!;
        Assert.Equal(BlockReason.Conflict, block.Reason);
        Assert.Contains("Brain", block.Message);
        Assert.Contains("version.dll", block.Message);

        await world.OrderLastAsync(brain, comms);
        await ApplyAsync(world);
        Assert.Equal(("comms dll", "volume=1", null), (Read(world, "version.dll"), Read(world, "Comms.ini"), Read(world, "Brain/Brain.dll")));
        Assert.Contains("Comms", world.Row(brain).Blocked!.Message);
        Assert.False(Directory.Exists(InGame(world, "Brain")));

        // Without the winner the other one goes in.
        await world.DisableAsync(comms);
        await ApplyAsync(world);
        Assert.Null(world.Row(brain).Blocked);
        Assert.Equal("brain loader", Read(world, "version.dll"));
        await world.DisableAsync(brain, arrest);
        await ApplyAsync(world);
        world.AssertPristine("after all mods were switched off");
    }

    [Theory(DisplayName = "坏了的话：dll 不同、配套文件同名的两个 mod 混着装，一个少了自己的设置")]
    [InlineData("a=1", "b=1")]
    [InlineData("same", "same")]
    public async Task Two_mods_with_another_dll_but_one_file_of_the_same_name(string first, string second)
    {
        await using var world = await World.CreateAsync();
        var low = await DropAsync(world, Archive("Low", 1, "1-0", ("version.dll", "low"), ("plugins/config.ini", first)));
        var high = await DropAsync(world, Archive("High", 2, "1-0", ("winmm.dll", "high"), ("plugins/config.ini", second)));
        await world.EnableAsync(low, high);
        await world.OrderLastAsync(low, high);
        await ApplyAsync(world);
        Assert.Equal(("high", second, first == second ? "low" : null), (Read(world, "winmm.dll"), Read(world, "plugins/config.ini"), Read(world, "version.dll")));
        if (first == second) Assert.Null(world.Row(low).Blocked);
        else Assert.Contains("config.ini", world.Row(low).Blocked!.Message);
    }

    [Theory(DisplayName = "坏了的话：两个 mod 只是说明文件同名，就有一个装不上，或者一直提示要应用")]
    [InlineData("README.md")]
    [InlineData("plugins/LICENSE")]
    [InlineData("安装说明.txt")]
    public async Task Two_mods_that_share_only_the_name_of_a_text(string note)
    {
        await using var world = await World.CreateAsync();
        var low = await DropAsync(world, Archive("Low", 1, "1-0", ("version.dll", "low"), (note, "about low")));
        var high = await DropAsync(world, Archive("High", 2, "1-0", ("winmm.dll", "high"), (note, "about high, longer")));
        async Task Check(string text, string when)
        {
            await ApplyAsync(world);
            Assert.Equal(("low", "high", text), (Read(world, "version.dll"), Read(world, "winmm.dll"), Read(world, note)));
            foreach (var again in new[] { false, true })
            {
                if (again) await world.RestartAppAsync();
                Assert.All(new[] { low, high }, m => Assert.True(world.Row(m) is { Applied: true, Blocked: null, OverriddenBy.Count: 0, Overrides.Count: 0 }, $"{m.Name} {when}, restarted: {again}"));
                Assert.False(world.State.Preview.NeedsApply, when);
                Assert.Equal(0, world.State.PendingChanges);
                Assert.Empty(world.State.Preview.Drifted);
                Assert.Empty(world.State.Conflicts.Conflicts);
            }
        }
        await world.EnableAsync(low, high);
        await world.OrderLastAsync(low, high);
        await Check("about high, longer", "first");
        await world.OrderLastAsync(high, low);
        await Check("about low", "the other way round");
        await world.OrderLastAsync(low, high);
        await Check("about high, longer", "and back");

        // Without the one whose text is there the other text takes its place.
        await world.DisableAsync(high);
        await ApplyAsync(world);
        Assert.Equal(("low", null, "about low"), (Read(world, "version.dll"), Read(world, "winmm.dll"), Read(world, note)));
        Assert.True(world.Row(low).Applied && world.Row(high).Applied);
        await world.EnableAsync(high);
        await Check("about high, longer", "on again");
        await World.Within(world.Manager.RemoveModAsync(high.Id, World.Ct), "RemoveModAsync");
        await ApplyAsync(world);
        Assert.Equal(("low", null, "about low"), (Read(world, "version.dll"), Read(world, "winmm.dll"), Read(world, note)));
        Assert.Empty(world.State.StoredPlayerFiles);
        await world.DisableAsync(low);
        await ApplyAsync(world);
        world.AssertPristine("after both were gone");
    }

    [Fact(DisplayName = "坏了的话：和 dll 放在一起的 .exe、.bat 也进了游戏，或者没有存进 mod 库")]
    public async Task Programs_beside_the_dll_stay_in_the_library()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Archive("Tool", 3, "1-0", ("version.dll", "dll"), ("Setup.exe", "exe"), ("plugins/install.bat", "bat"), ("readme.txt", "Read me first, please."), ("preview.png", "png")));
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.True(world.Row(mod).Applied);
        Assert.Equal(("dll", "Read me first, please.", "png", null, null), (Read(world, "version.dll"), Read(world, "readme.txt"), Read(world, "preview.png"), Read(world, "Setup.exe"), Read(world, "plugins/install.bat")));
        Assert.Equal(["exe", "bat"], new[] { "Setup.exe", "plugins/install.bat" }.Select(f => File.ReadAllText(Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, Win64 + f))));
    }

    [Fact(DisplayName = "坏了的话：库里的记录坏了，dll 没装上，配套文件却照样进了游戏")]
    public async Task With_a_damaged_record_nothing_of_it_is_installed()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Comms());
        await world.EnableAsync(mod);
        await world.CloseAppAsync();
        var library = Path.Combine(world.Sandbox.DataRoot, "library.json");
        File.WriteAllText(library, File.ReadAllText(library).Replace("Win64/version.dll\",\r\n", "Win64/version.dll\",\n").Replace("\"target\": \"" + Win64 + "version.dll\"", "\"target\": \"" + Win64 + "dxgi.dll\""));
        await world.OpenAppAsync();
        await ApplyAsync(world);
        Assert.Equal(BlockReason.ReimportNeeded, world.Row(mod).Blocked?.Reason);
        Assert.Null(Read(world, "Comms.ini"));
        Assert.Null(Read(world, "dxgi.dll"));
    }

    [Theory(DisplayName = "坏了的话：盖掉了玩家自己放在游戏里的同名文件，没说也没备份，或者停用后没换回来")]
    [InlineData("version.dll", "somebody else's", true)]
    [InlineData("version.dll", "comms dll", false)]
    [InlineData("Comms.ini", "volume=5", true)]
    public async Task A_file_that_is_not_ours_makes_room_and_comes_back(string name, string content, bool isOther)
    {
        await using var world = await World.CreateAsync();
        var comms = await DropAsync(world, Comms());
        var arrest = await DropAsync(world, Arrest());
        File.WriteAllText(InGame(world, name), content);
        world.Rebaseline();
        await world.EnableAsync(comms, arrest);
        // The window shows it before anything is done.
        Assert.Equal(isOther ? [name] : [], world.State.Preview.Steps.Where(s => s.BacksUpOriginal).Select(s => Path.GetFileName(s.Target.RelativePath)));
        await ApplyAsync(world);
        Assert.True(world.Row(comms) is { Applied: true, Blocked: null } && world.Row(arrest).Applied);
        Assert.Equal(("comms dll", "volume=1", "beep"), (Read(world, "version.dll"), Read(world, "Comms.ini"), Read(world, "Comms_beep.wav")));
        await world.DisableAsync(comms, arrest);
        await ApplyAsync(world);
        // The very same file may just as well be ours from before the records were lost: it is set aside, from where it can be put back.
        if (!isOther) await World.Within(world.Manager.PutBackAsync(Assert.Single(world.State.SetAside).Id, null, World.Ct), "PutBackAsync");
        world.AssertPristine("after the mods were switched off");
    }

    [Fact(DisplayName = "坏了的话：三个 mod 抢来抢去时结果每次不一样，或者没被抢的那个也装不上")]
    public async Task Of_three_mods_the_one_that_lost_is_in_nobodys_way()
    {
        await using var world = await World.CreateAsync();
        var low = await DropAsync(world, Archive("Low", 1, "1-0", ("winmm.dll", "low")));
        var middle = await DropAsync(world, Archive("Middle", 2, "1-0", ("version.dll", "middle"), ("winmm.dll", "middle too")));
        var high = await DropAsync(world, Archive("High", 3, "1-0", ("version.dll", "high")));
        await world.EnableAsync(low, middle, high);
        await world.OrderLastAsync(low, middle, high);
        for (var round = 0; round < 3; round++)
        {
            await ApplyAsync(world);
            Assert.Equal(("high", "low"), (Read(world, "version.dll"), Read(world, "winmm.dll")));
            Assert.Equal((null, BlockReason.Conflict, null), (world.Row(low).Blocked?.Reason, world.Row(middle).Blocked?.Reason, world.Row(high).Blocked?.Reason));
            Assert.False(world.State.Preview.NeedsApply);
            await world.RestartAppAsync();
        }
        Assert.Contains("“High”", world.Row(middle).Blocked!.Message);
        Assert.DoesNotContain("“Low”", world.Row(middle).Blocked!.Message);
        await World.Within(world.Manager.RemoveModAsync(high.Id, World.Ct), "RemoveModAsync");
        await ApplyAsync(world);
        Assert.Equal(("middle", "middle too"), (Read(world, "version.dll"), Read(world, "winmm.dll")));
        Assert.Equal(BlockReason.Conflict, world.Row(low).Blocked?.Reason);
    }

    [Fact(DisplayName = "坏了的话：别的程序换掉了 dll，管理器把它删了或当成自己的")]
    public async Task A_dll_that_was_replaced_is_set_aside_and_ours_comes_back()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Comms());
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        File.WriteAllText(InGame(world, "version.dll"), "put over it by hand");
        await world.Manager.RefreshAsync(World.Ct);
        await ApplyAsync(world);
        Assert.Equal("comms dll", Read(world, "version.dll"));
        world.AssertSurvives(Text("put over it by hand"), "the dll that was put over ours");
    }

    [Fact(DisplayName = "坏了的话：和 UE4SS、脚本 mod 一起用时互相顶掉")]
    public async Task Beside_scripts_and_their_loader()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var script = await world.ImportAsync("mixed");
        var comms = await DropAsync(world, Comms());
        await world.EnableAsync(script, comms);
        await ApplyAsync(world);
        Assert.True(world.Row(script).Applied && world.Row(comms).Applied);
        Assert.True(File.Exists(InGame(world, "dwmapi.dll")));
        Assert.Equal("comms dll", Read(world, "version.dll"));
        await world.DisableAsync(script);
        await ApplyAsync(world);
        Assert.False(File.Exists(InGame(world, "dwmapi.dll")));
        Assert.Equal("comms dll", Read(world, "version.dll"));
    }

    [Theory(DisplayName = "坏了的话：从分组文件导入的 dll mod 不问信任就启用，或者导入后少文件")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Through_a_group_file(bool trust)
    {
        await using var world = await World.CreateAsync(scenario: "sender" + trust);
        var mod = await DropAsync(world, Brain());
        await world.EnableAsync(mod);
        var pack = Path.Combine(world.Sandbox.Root, "mods.ronpack");
        await World.Within(world.Manager.ExportProfileAsync(world.State.ActiveProfile.Id, pack, null, World.Ct), "ExportProfileAsync");

        await using var friends = await World.CreateAsync(scenario: "friend" + trust);
        var preview = await friends.Manager.ReadPackAsync(pack, World.Ct);
        Assert.True(Assert.Single(preview.Mods).NeedsTrust);
        await friends.Manager.ImportPackAsync(preview, "Theirs", enable: true, trustCode: trust, null, World.Ct);
        var row = Assert.Single(friends.State.Mods);
        Assert.Equal(trust, row.Enabled);
        Assert.Equal(!trust, row.Mod.NeedsTrust);
        if (!trust)
        {
            // Being in the library is no yes, neither for the mod nor for its group, and also not after a restart.
            await friends.RestartAppAsync();
            Assert.Contains("信任", (await Assert.ThrowsAsync<ManagerException>(() => friends.Manager.SetEnabledAsync([row.Mod.Id], true))).Message);
            Assert.Contains("信任", (await Assert.ThrowsAsync<ManagerException>(() => friends.Manager.SetGroupEnabledAsync(friends.State.Groups.Single().Group.Id, true))).Message);
            Assert.False(friends.Row(row.Mod).Enabled);
            await friends.Manager.TrustAsync([row.Mod.Id]);
            Assert.False(friends.Row(row.Mod).Enabled || friends.Row(row.Mod).Mod.NeedsTrust);
        }
        await friends.EnableAsync(row.Mod);
        await ApplyAsync(friends);
        Assert.Equal(("brain loader", "brain", "smart=1"), (Read(friends, "version.dll"), Read(friends, "Brain/Brain.dll"), Read(friends, "Brain/Brain.ini")));
    }

    [Fact(DisplayName = "坏了的话：再导入一次分组并勾选信任后还在问，或者用别的办法启用的没信任的 dll 进了游戏")]
    public async Task Trust_given_later_counts_and_without_it_nothing_gets_in()
    {
        await using var world = await World.CreateAsync(scenario: "sender");
        await world.EnableAsync(await DropAsync(world, Brain()));
        var pack = Path.Combine(world.Sandbox.Root, "mods.ronpack");
        await World.Within(world.Manager.ExportProfileAsync(world.State.ActiveProfile.Id, pack, null, World.Ct), "ExportProfileAsync");
        await using var friends = await World.CreateAsync(scenario: "friend");
        await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "Theirs", enable: true, trustCode: false, null, World.Ct);
        await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "Theirs", enable: true, trustCode: true, null, World.Ct);
        var row = Assert.Single(friends.State.Mods);
        Assert.True(row is { Enabled: true, Mod.NeedsTrust: false });

        // As if an older program, which knows nothing of this, had enabled it.
        await friends.CloseAppAsync();
        var library = Path.Combine(friends.Sandbox.DataRoot, "library.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(library))!;
        json["mods"]![0]!["untrusted"] = true;
        File.WriteAllText(library, json.ToJsonString());
        await friends.OpenAppAsync();
        await ApplyAsync(friends);
        Assert.Equal(BlockReason.NotTrusted, friends.Row(row.Mod).Blocked?.Reason);
        Assert.Null(Read(friends, "version.dll"));
    }
}
