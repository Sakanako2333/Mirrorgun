using static RonMods.EndToEnd.Tests.PartScenarios;

namespace RonMods.EndToEnd.Tests;

/// <summary>Several versions of a script, a dll or settings of the game in one archive: switched after the import, each with settings of its own.</summary>
public sealed class VersionScenarios
{
    private const string Foo = "Foo/", Config = "ReadyOrNot/Config/", Dll = "version.dll", Radio = "Radio.ini";

    /// <summary>Every kind of file whose settings are kept, in as many versions as wanted. All have the same places in the game.</summary>
    private static ModArchive Tools(string version, params string[] versions) => Archive("Tools", 77, version, [.. versions.SelectMany(v => Files($"Tools/{v}/", v, version))]);
    private static ModArchive One(string version) => Archive("Tools", 77, version, [.. Files("Tools/", "one", version)]);

    private static IEnumerable<(string, string)> Files(string at, string v, string version) =>
    [
        (at + "Mods/Foo/Scripts/main.lua", $"{v} {version}"), (at + "Mods/Foo/config.lua", $"{v}=default"),
        (at + Win64 + Dll, $"dll {v} {version}"), (at + Win64 + Radio, $"radio {v}=default"),
        (at + Config + "Hard.ini", $"hard {v}=default"),
    ];

    /// <summary>The changed settings of the three kinds, as they are in the game.</summary>
    private static (string?, string?, string?) Settings(World world) => (Read(world, Mods + Foo + "config.lua"), Read(world, Win64 + Radio), Read(world, Config + "Hard.ini"));
    private static (string?, string?, string?) Default(string v) => ($"{v}=default", $"radio {v}=default", $"hard {v}=default");
    private static (string?, string?, string?) Mine(string name) => ($"{name}=mine", $"{name} radio=mine", $"{name} hard=mine");

    private static void Change(World world, string name)
    {
        Write(world, Mods + Foo + "config.lua", $"{name}=mine");
        Write(world, Win64 + Radio, $"{name} radio=mine");
        Write(world, Config + "Hard.ini", $"{name} hard=mine");
        // What the script itself writes belongs to the version as well.
        Write(world, Mods + Foo + "state.txt", $"{name} state");
    }

    private static string? State(World world) => Read(world, Mods + Foo + "state.txt");
    private static string[] Kept(World world) => [.. world.State.StoredPlayerFiles.SelectMany(s => s.Files.Select(f => $"{s.Folder}/{f}")).Order(StringComparer.Ordinal)];

    /// <summary>What the script wrote itself, or somebody put there, is never deleted with a version. This is the rest.</summary>
    private static string[] KeptSettings(World world) => [.. Kept(world).Where(k => !k.EndsWith("state.txt", StringComparison.Ordinal))];

    private static async Task<World> StartAsync([System.Runtime.CompilerServices.CallerMemberName] string scenario = "")
    {
        var world = await World.CreateAsync(scenario: scenario);
        Write(world, Config + "Hard.ini", "the game's own");
        world.Rebaseline();
        await world.Manager.RefreshAsync(World.Ct);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        return world;
    }

    private static async Task<ModPackage> InstallAsync(World world, ModArchive archive, params string[] pick)
    {
        var mod = await DropAsync(world, archive, pick, trust: true);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        return mod;
    }

    [Fact(DisplayName = "坏了的话：换版本后，一个版本里改过的设置跑到另一个版本里，或者换回来时没了")]
    public async Task Every_version_has_settings_of_its_own()
    {
        await using var world = await StartAsync();
        var mod = await InstallAsync(world, Tools("1-0", "V1", "V2"), "V1");
        Assert.Equal(("V1 1-0", "dll V1 1-0", Default("V1")), (Read(world, Mods + Foo + "Scripts/main.lua"), Read(world, Win64 + Dll), Settings(world)));
        Assert.Equal("", Read(world, Mods + Foo + "enabled.txt"));
        Change(world, "first");

        await PickAsync(world, mod, "V2");
        await ApplyAsync(world);
        Assert.Equal(("V2 1-0", "dll V2 1-0", Default("V2")), (Read(world, Mods + Foo + "Scripts/main.lua"), Read(world, Win64 + Dll), Settings(world)));
        Assert.Equal(("", null), (Read(world, Mods + Foo + "enabled.txt"), State(world)));
        Assert.True(world.Row(mod).Applied);
        Assert.False(world.State.Preview.NeedsApply);
        Change(world, "second");

        for (var i = 0; i < 2; i++)
        {
            await PickAsync(world, mod, "V1");
            await ApplyAsync(world);
            Assert.Equal((Mine("first"), "first state", "V1 1-0"), (Settings(world), State(world), Read(world, Mods + Foo + "Scripts/main.lua")));
            await world.RestartAppAsync();
            Assert.False(world.State.Preview.NeedsApply);
            await PickAsync(world, mod, "V2");
            await ApplyAsync(world);
            Assert.Equal((Mine("second"), "second state", "V2 1-0"), (Settings(world), State(world), Read(world, Mods + Foo + "Scripts/main.lua")));
        }

        // Off and on again, and everything out: the other version is not mixed in.
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("after the mod was switched off");
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal((Mine("second"), "second state"), (Settings(world), State(world)));
        Assert.DoesNotContain(world.State.Notices, n => n.Contains("删掉"));
    }

    [Fact(DisplayName = "坏了的话：不同方案选了不同版本，切换方案后设置串了")]
    public async Task Profiles_have_their_own_version_and_share_its_settings()
    {
        await using var world = await StartAsync();
        var mod = await InstallAsync(world, Tools("1-0", "V1", "V2"), "V1");
        Change(world, "first");
        var first = world.State.ActiveProfile.Id;
        var second = await world.Manager.CreateProfileAsync("B", copyCurrent: true);
        await world.Manager.SwitchProfileAsync(second.Id);
        await PickAsync(world, mod, "V2");
        await ApplyAsync(world);
        Assert.Equal(Default("V2"), Settings(world));
        await world.Manager.SwitchProfileAsync(first);
        await ApplyAsync(world);
        Assert.Equal((Mine("first"), "first state"), (Settings(world), State(world)));
        Change(world, "again");
        await world.Manager.SwitchProfileAsync(second.Id);
        await PickAsync(world, mod, "V1");
        await ApplyAsync(world);
        Assert.Equal((Mine("again"), "again state"), (Settings(world), State(world)));
    }

    [Theory(DisplayName = "坏了的话：更新后还在用改过的旧设置，或者还没应用就删了")]
    [InlineData("V1", true)]
    [InlineData("V2", true)]
    [InlineData("V1", false)]
    public async Task An_update_starts_every_version_from_the_author(string inUse, bool enabled)
    {
        await using var world = await StartAsync();
        var mod = await InstallAsync(world, Tools("1-0", "V1", "V2"), "V1");
        Change(world, "first");
        await PickAsync(world, mod, "V2");
        await ApplyAsync(world);
        Change(world, "second");
        if (inUse == "V1") await PickAsync(world, mod, "V1");
        if (!enabled) await world.DisableAsync(mod);
        await ApplyAsync(world);

        // V1 goes on, V2 is gone, V3 is new.
        await DropAsync(world, Tools("2-0", "V1", "V3"), ["V1"], trust: true);
        // Until the next apply nothing is deleted.
        var kept = Kept(world);
        Assert.NotEmpty(kept);
        await world.RestartAppAsync();
        Assert.Equal(kept, Kept(world));
        if (enabled) Assert.Equal(Mine(inUse == "V1" ? "first" : "second"), Settings(world));
        if (!enabled) await world.EnableAsync(mod);
        Assert.Equal(6, world.State.Preview.PlayerFiles.Count(f => f.Action == PlayerFileAction.Delete));
        await ApplyAsync(world);
        // What the script itself wrote is not one of the mod's files, and V1 still has its own.
        Assert.Equal((Default("V1"), "first state", "V1 2-0"), (Settings(world), State(world), Read(world, Mods + Foo + "Scripts/main.lua")));
        Assert.Empty(KeptSettings(world));
        var notice = Assert.Single(world.State.Notices, n => n.Contains("已经删掉"));
        foreach (var name in new[] { "Tools", "config.lua", Radio, "Hard.ini" }) Assert.Contains(name, notice);

        // Later changes are kept by version again.
        Change(world, "new");
        await PickAsync(world, mod, "V3");
        await ApplyAsync(world);
        Assert.Equal(Default("V3"), Settings(world));
        await PickAsync(world, mod, "V1");
        await ApplyAsync(world);
        Assert.Equal((Mine("new"), "new state"), (Settings(world), State(world)));
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("after the mod was switched off");
    }

    [Fact(DisplayName = "坏了的话：新包里版本的名字带了新的版本号，脚本自己存的数据就跟丢了")]
    public async Task A_version_whose_name_has_another_number_is_still_the_same()
    {
        await using var world = await StartAsync();
        var mod = await InstallAsync(world, Tools("1-0", "Red v1.0", "Blue v1.0"), "Red v1.0");
        Change(world, "red");
        await PickAsync(world, mod, "Blue v1.0");
        await ApplyAsync(world);
        Change(world, "blue");
        foreach (var number in new[] { "v1.1", "v2.0" })
        {
            var file = number[1..].Replace('.', '-');
            Assert.Equal(mod.Id, (await DropAsync(world, Tools(file, "Red " + number, "Blue " + number), ["Blue " + number], trust: true)).Id);
            await ApplyAsync(world);
            Assert.Equal((Default("Blue " + number), "blue state", $"Blue {number} {file}"), (Settings(world), State(world), Read(world, Mods + Foo + "Scripts/main.lua")));
            await PickAsync(world, mod, "Red " + number);
            await ApplyAsync(world);
            Assert.Equal((Default("Red " + number), "red state"), (Settings(world), State(world)));
        }
    }

    [Theory(DisplayName = "坏了的话：几个版本变成一个后，旧设置还在用或者还留着")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task From_several_to_one_everything_starts_from_the_author(bool enabled)
    {
        await using var world = await StartAsync();
        var mod = await InstallAsync(world, Tools("1-0", "V1", "V2"), "V1");
        Change(world, "first");
        await PickAsync(world, mod, "V2");
        await ApplyAsync(world);
        Change(world, "second");
        if (!enabled) { await world.DisableAsync(mod); await ApplyAsync(world); }
        await DropAsync(world, One("2-0"), [], trust: true);
        if (!enabled) await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal((Default("one"), enabled ? "second state" : null, "one 2-0"), (Settings(world), State(world), Read(world, Mods + Foo + "Scripts/main.lua")));
        Assert.Empty(KeptSettings(world));
        Assert.Single(world.State.Notices, n => n.Contains("删掉"));

        // From here on it is a mod like any other.
        Change(world, "one");
        await DropAsync(world, One("3-0"), [], trust: true);
        await ApplyAsync(world);
        Assert.Equal((Default("one"), "one state", "one 3-0"), (Settings(world), State(world), Read(world, Mods + Foo + "Scripts/main.lua")));
        Assert.Single(world.State.Notices, n => n.Contains("删掉"));
    }

    [Theory(DisplayName = "坏了的话：一个版本变成几个后，还在用改过的旧设置")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task From_one_to_several_everything_starts_from_the_author(bool enabled)
    {
        await using var world = await StartAsync();
        var mod = await InstallAsync(world, One("1-0"));
        Change(world, "old");
        if (!enabled) { await world.DisableAsync(mod); await ApplyAsync(world); }
        await DropAsync(world, Tools("2-0", "V1", "V2"), ["V2"], trust: true);
        if (!enabled) await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal((Default("V2"), enabled ? "old state" : null), (Settings(world), State(world)));
        await PickAsync(world, mod, "V1");
        await ApplyAsync(world);
        Assert.Equal((Default("V1"), null), (Settings(world), State(world)));
        Assert.Empty(KeptSettings(world));
    }

    [Theory(DisplayName = "坏了的话：更新后还在用改过的旧设置，或者停用再启用时改过的设置没了")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_mod_with_one_version_gets_the_new_settings_too(bool enabled)
    {
        await using var world = await StartAsync();
        var mod = await InstallAsync(world, One("1-0"));
        Change(world, "old");
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("after the mod was switched off");
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal((Mine("old"), "old state"), (Settings(world), State(world)));
        if (!enabled) { await world.DisableAsync(mod); await ApplyAsync(world); }

        // The import window says what will go.
        var archive = One("2-0");
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using (var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync"))
        {
            Assert.Equal(mod.Id, session.ExistingMod?.Id);
            Assert.Equal(["Hard.ini", Radio, "config.lua"], session.ChangedSettings.Select(f => f[(f.IndexOf('/') + 1)..]).Order(StringComparer.Ordinal));
        }
        Assert.Equal(enabled ? Mine("old") : (null, null, "the game's own"), Settings(world));
        await DropAsync(world, archive, [], trust: true);
        if (!enabled) await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal((Default("one"), "old state", "one 2-0"), (Settings(world), State(world), Read(world, Mods + Foo + "Scripts/main.lua")));
        Assert.Empty(Kept(world));
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("the game's own settings are back");
    }

    [Fact(DisplayName = "坏了的话：没选的版本带 dll，换过去时不问信不信任就装进游戏")]
    public async Task A_version_with_a_dll_needs_a_yes_when_it_is_picked()
    {
        await using var world = await StartAsync();
        var mod = await DropAsync(world, Archive("Mixed", 80, "1-0",
            ("Mixed/Plain/Mods/Foo/Scripts/main.lua", "plain"),
            ("Mixed/WithDll/Mods/Foo/Scripts/main.lua", "with dll"), ("Mixed/WithDll/" + Win64 + Dll, "dll")), ["Plain"]);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.True(world.Row(mod).Applied);
        await Assert.ThrowsAsync<ManagerException>(() => PickAsync(world, mod, "WithDll"));
        Assert.Equal("Plain", Assert.Single(world.Row(mod).Mod.Choices).Options.Single(o => o.Picked).Title);
        await world.Manager.TrustAsync([mod.Id]);
        await PickAsync(world, mod, "WithDll");
        await ApplyAsync(world);
        Assert.Equal(("with dll", "dll"), (Read(world, Mods + Foo + "Scripts/main.lua"), Read(world, Win64 + Dll)));
        await PickAsync(world, mod, "Plain");
        await ApplyAsync(world);
        Assert.Equal(("plain", null), (Read(world, Mods + Foo + "Scripts/main.lua"), Read(world, Win64 + Dll)));
    }

    [Fact(DisplayName = "坏了的话：更新删设置时，把别的 mod 还在用的同名脚本文件夹、UE4SS 自己的设置也删了")]
    public async Task What_others_use_stays()
    {
        await using var world = await StartAsync();
        var plain = await InstallAsync(world, Archive("Plain", 90, "1-0", ("Mods/Foo/Scripts/main.lua", "plain"), ("Mods/Foo/config.lua", "plain=default")));
        Write(world, Mods + Foo + "config.lua", "plain=mine");
        Write(world, Ue4ssPaths.Root(Ue4ssLayout.New) + "/UE4SS-settings.ini", "ue4ss=mine");
        await world.DisableAsync(plain);
        ModArchive Twin(string version, params string[] versions) => Archive("Twin", 91, version, [.. versions.SelectMany(v => Files($"Twin/{v}/", v, version))]);
        var twin = await InstallAsync(world, Twin("1-0", "V1", "V2"), "V2");
        Change(world, "twin");
        await world.DisableAsync(twin);
        var mod = await InstallAsync(world, Tools("1-0", "V1", "V2"), "V2");
        // Two mods with the same folder and the same names for their versions share the settings, as mods with the same folder always did.
        Assert.Equal("twin=mine", Read(world, Mods + Foo + "config.lua"));
        Assert.Equal("radio V2=default", Read(world, Win64 + Radio));
        Write(world, Win64 + Radio, "tools radio");

        await DropAsync(world, One("2-0"), [], trust: true);
        await ApplyAsync(world);
        // This one was updated. What is kept for the others is not touched, and neither are the settings of UE4SS.
        Assert.Equal(("one=default", "radio one=default", "ue4ss=mine"), (Read(world, Mods + Foo + "config.lua"), Read(world, Win64 + Radio), Read(world, Ue4ssPaths.Root(Ue4ssLayout.New) + "/UE4SS-settings.ini")));
        await world.DisableAsync(mod);
        await world.EnableAsync(twin);
        await ApplyAsync(world);
        Assert.Equal((Mine("twin"), "twin state"), (Settings(world), State(world)));
        await world.DisableAsync(twin);
        await world.EnableAsync(plain);
        await ApplyAsync(world);
        Assert.Equal("plain=mine", Read(world, Mods + Foo + "config.lua"));
    }

    [Fact(DisplayName = "坏了的话：移除 mod 后，别的版本的设置还留着")]
    public async Task Removing_takes_the_settings_of_all_versions()
    {
        await using var world = await StartAsync();
        var mod = await InstallAsync(world, Tools("1-0", "V1", "V2"), "V1");
        Change(world, "first");
        await PickAsync(world, mod, "V2");
        await ApplyAsync(world);
        Change(world, "second");
        // V1 is gone in the new one, but nothing was applied yet.
        await DropAsync(world, Tools("2-0", "V2", "V3"), ["V2"], trust: true);
        Assert.Contains(Kept(world), k => k.Contains("V1"));
        Assert.Equal(8, (await world.Manager.ListChangedFilesAsync(mod.Id, World.Ct)).Count);
        await World.Within(world.Manager.RemoveModAsync(mod.Id, World.Ct), "RemoveModAsync");
        // Takes UE4SS out as well.
        await ApplyAsync(world);
        world.AssertPristine("after the mod was removed");
        Assert.Empty(Kept(world));
    }

    [Fact(DisplayName = "坏了的话：更新后还没应用就“移除所有 mod”，旧版本的设置当时就没了")]
    public async Task Taking_everything_out_waits_with_the_settings()
    {
        await using var world = await StartAsync();
        var mod = await InstallAsync(world, Tools("1-0", "V1", "V2"), "V1");
        Change(world, "first");
        await DropAsync(world, One("2-0"), [], trust: true);
        await world.RestoreAsync();
        Assert.Equal(4, Kept(world).Length);
        await world.BackToModsAsync();
        await ApplyAsync(world);
        Assert.Equal((Default("one"), null), (Settings(world), State(world)));
        Assert.Empty(KeptSettings(world));
    }

    [Fact(DisplayName = "坏了的话：应用失败时旧版本的设置已经删了")]
    public async Task A_failed_apply_deletes_nothing()
    {
        await using var world = await StartAsync();
        var mod = await InstallAsync(world, Tools("1-0", "V1", "V2"), "V1");
        Change(world, "first");
        await DropAsync(world, One("2-0"), [], trust: true);
        await world.EnableAsync(await world.ImportAsync("intro"));
        var movie = world.Sandbox.GameFile($"{GameFolders.Movies}/ReadyOrNot_StartupMovie.mp4");
        var before = world.Snapshot();
        var kept = Kept(world);
        await FailureScenarios.WhileInUse(movie, progress => Assert.ThrowsAsync<ManagerException>(() => World.Within(world.Manager.ApplyAsync(progress, World.Ct), "ApplyAsync")));
        world.AssertUnchangedSince(before, "a failed run");
        Assert.Equal((Mine("first"), "first state"), (Settings(world), State(world)));
        Assert.Equal(kept, Kept(world));
        await world.RestartAppAsync();
        await ApplyAsync(world);
        Assert.Equal((Default("one"), "first state"), (Settings(world), State(world)));
        Assert.Contains(world.State.Notices, n => n.Contains("删掉"));
    }

    [Theory(DisplayName = "坏了的话：从 1.2.0 升级程序就删了设置，或者之后更新 mod 还在用旧设置")]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task From_a_program_that_did_not_know_versions(bool enabled, bool several)
    {
        await using var world = await StartAsync();
        var mod = await DropAsync(world, Archive("Old", 95, "1-0", [.. new[] { "V1", "V2" }.SelectMany(v => Files($"Old/{v}/", v, "1-0").Take(2))]), ["V1"]);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Write(world, Mods + Foo + "config.lua", "first=mine");
        Write(world, Mods + Foo + "state.txt", "first state");
        if (!enabled) { await world.DisableAsync(mod); await ApplyAsync(world); }
        await world.CloseAppAsync();
        await ForgetVersionsAsync(world, mod);
        await world.StartAppAsync();
        Assert.Empty(world.Row(mod).Mod.Choices);
        // The program is another one, the mod is not.
        for (var i = 0; i < 2; i++)
        {
            if (!enabled && i == 1) await world.EnableAsync(mod);
            await ApplyAsync(world);
            if (enabled || i == 1) Assert.Equal(("first=mine", "first state"), (Read(world, Mods + Foo + "config.lua"), State(world)));
        }
        if (!enabled) { await world.DisableAsync(mod); await ApplyAsync(world); }

        var v = several ? "V1" : "one";
        await DropAsync(world, several ? Archive("Old", 95, "2-0", [.. new[] { "V1", "V2" }.SelectMany(n => Files($"Old/{n}/", n, "2-0").Take(2))]) : Archive("Old", 95, "2-0", [.. Files("Old/", "one", "2-0").Take(2)]), several ? ["V1"] : []);
        if (!enabled) await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal((v + "=default", v + " 2-0"), (Read(world, Mods + Foo + "config.lua"), Read(world, Mods + Foo + "Scripts/main.lua")));
        Assert.Empty(KeptSettings(world));
        Assert.Contains(world.State.Notices, n => n.Contains("已经删掉"));
        // With one version the kept data of the script comes back; with several nobody says whose it is.
        Assert.Equal(enabled || !several ? "first state" : null, State(world));
        if (!enabled && several) Assert.Contains(Kept(world), k => k.EndsWith("state.txt", StringComparison.Ordinal));
    }

    /// <summary>The records as 1.2.0 leaves them: one version in the library, the others only by name, and nothing about versions.</summary>
    private static async Task ForgetVersionsAsync(World world, ModPackage mod)
    {
        var folder = Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName);
        foreach (var path in Directory.GetFiles(world.Sandbox.DataRoot, "manifest.json", SearchOption.AllDirectories).Concat([Path.Combine(world.Sandbox.DataRoot, "library.json"), Path.Combine(folder, "ronmods-mod.json")]))
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllBytesAsync(path, World.Ct))!;
            foreach (var item in Objects(json).ToList())
            {
                if (item["kept"] is not null) File.Delete(Path.Combine(folder, item["path"]!.GetValue<string>()));
                foreach (var name in new[] { "choices", "versions", "kept" }) item.Remove(name);
                if (item["SourcePath"] is not null) item.Remove("Version");
            }
            await File.WriteAllTextAsync(path, json.ToJsonString(), World.Ct);
        }
        // What was stored lies under the name of the folder alone, and says nothing about where it came from.
        var store = Path.Combine(world.Sandbox.DataRoot, "deploy", "player-files");
        foreach (var named in Directory.Exists(store) ? Directory.GetDirectories(store, "* (版本 *") : [])
        {
            var plain = named[..named.LastIndexOf(" (版本", StringComparison.Ordinal)];
            Directory.Move(named, plain);
            var index = Path.Combine(plain, "index.json");
            await File.WriteAllTextAsync(index, System.Text.RegularExpressions.Regex.Replace(await File.ReadAllTextAsync(index, World.Ct), "\"Found\": (true|false)", "\"Found\": null"), World.Ct);
        }

        static IEnumerable<System.Text.Json.Nodes.JsonObject> Objects(System.Text.Json.Nodes.JsonNode? node) => node switch
        {
            System.Text.Json.Nodes.JsonObject o => [o, .. o.SelectMany(p => Objects(p.Value))],
            System.Text.Json.Nodes.JsonArray a => a.SelectMany(Objects),
            _ => [],
        };
    }

    [Fact(DisplayName = "坏了的话：换了版本，UE4SS 用的还是另一个版本带的设置；或者自己改过的 UE4SS 设置丢了")]
    public async Task Settings_of_UE4SS_follow_the_version()
    {
        await using var world = await StartAsync();
        const string settings = "UE4SS-settings.ini";
        IEnumerable<(string, string)> Version(string v) =>
            [($"Both/{v}/{Win64}ue4ss/Mods/Foo/Scripts/main.lua", v), ($"Both/{v}/{Win64}ue4ss/UE4SS.dll", "x"), ($"Both/{v}/{Win64}dwmapi.dll", "x"), ($"Both/{v}/{Win64}ue4ss/{settings}", $"[General]\nfrom = {v}\n")];
        var mod = await DropAsync(world, Archive("Both", 96, "1-0", [.. new[] { "V1", "V2" }.SelectMany(Version)]), ["V1"]);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        var inGame = Ue4ssPaths.Root(Ue4ssLayout.New) + "/" + settings;
        Assert.Contains("from = V1", Read(world, inGame));
        await PickAsync(world, mod, "V2");
        await ApplyAsync(world);
        Assert.Contains("from = V2", Read(world, inGame));
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);
        Write(world, inGame, "mine");
        await PickAsync(world, mod, "V1");
        await ApplyAsync(world);
        Assert.Equal(("mine", "V1"), (Read(world, inGame), Read(world, Mods + Foo + "Scripts/main.lua")));
    }

    [Fact(DisplayName = "坏了的话：几个版本共用的脚本文件、只有一个版本带 enabled.txt 时，换版本后脚本不运行或者换不了")]
    public async Task Files_that_versions_share_and_an_enabled_txt_in_only_one()
    {
        await using var world = await StartAsync();
        var mod = await DropAsync(world, Archive("Shared", 97, "1-0",
            ("Shared/V1/Mods/Foo/config.lua", "V1"), ("Shared/V1/Mods/Foo/Scripts/main.lua", "main"),
            ("Shared/V2/Mods/Foo/config.lua", "V2"), ("Shared/V2/Mods/Foo/Scripts/main.lua", "main"), ("Shared/V2/Mods/Foo/enabled.txt", "own")), ["V1"]);
        await world.EnableAsync(mod);
        foreach (var (version, enabled) in new[] { ("V1", ""), ("V2", "own"), ("V1", ""), ("V2", "own") })
        {
            await PickAsync(world, mod, version);
            await ApplyAsync(world);
            Assert.Equal((version, enabled, "main"), (Read(world, Mods + Foo + "config.lua"), Read(world, Mods + Foo + "enabled.txt"), Read(world, Mods + Foo + "Scripts/main.lua")));
            Assert.True(world.Row(mod).Applied);
            Assert.False(world.State.Preview.NeedsApply);
        }
        Assert.Empty(Kept(world));
    }

    [Theory(DisplayName = "坏了的话：导出单个 mod 的 zip 带上了玩家改过的设置")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_exported_zip_has_the_settings_of_the_author(bool versions)
    {
        await using var world = await StartAsync();
        const string settings = "UE4SS-settings.ini";
        IEnumerable<(string, string)> At(string at) => [.. Files(at, "author", "1-0"), (at + Win64 + "ue4ss/UE4SS.dll", "x"), (at + Win64 + "dwmapi.dll", "x"), (at + Win64 + "ue4ss/" + settings, "[General]\nfrom = author\n")];
        var mod = await DropAsync(world, Archive("Export", 98, "1-0", [.. At("Export/V1/"), .. versions ? At("Export/V2/") : []]), versions ? ["V1"] : null, trust: true);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        var inGame = Ue4ssPaths.Root(Ue4ssLayout.New) + "/" + settings;
        Assert.Contains("from = author", Read(world, inGame));
        Change(world, "player");
        Write(world, inGame, "[General]\nfrom = player\n");
        await world.Manager.RefreshAsync(World.Ct);
        await ApplyAsync(world);
        Assert.Equal(Mine("player"), Settings(world));
        foreach (var isOn in new[] { true, false })
        {
            // Also while the changed files are kept outside the game.
            if (!isOn) { await world.DisableAsync(mod); await ApplyAsync(world); }
            var zip = Path.Combine(world.Sandbox.Root, $"export-{isOn}.zip");
            await World.Within(world.Manager.ExportModAsync(mod.Id, null, zip, null, World.Ct), "ExportModAsync");
            var entries = GroupScenarios.ReadZip(zip).Select(e => (e.Name, Text: System.Text.Encoding.UTF8.GetString(e.Data))).ToList();
            Assert.DoesNotContain(entries, e => e.Text.Contains("mine", StringComparison.Ordinal) || e.Text.Contains("from = player", StringComparison.Ordinal) || e.Name.Contains("state.txt", StringComparison.Ordinal));
            foreach (var (name, text) in new[] { ("config.lua", "author=default"), (Radio, "radio author=default"), ("Hard.ini", "hard author=default"), (settings, "[General]\nfrom = author\n") })
                Assert.Equal(text, Assert.Single(entries, e => e.Name.EndsWith("/" + name, StringComparison.Ordinal)).Text);
        }
    }

    [Fact(DisplayName = "坏了的话：两个 mod 冲不冲突按没选的版本算，换了版本低的还装不上")]
    public async Task Conflicts_follow_the_version_that_is_picked()
    {
        await using var world = await StartAsync();
        var low = await InstallAsync(world, Archive("Low", 60, "1-0", ("Mods/Foo/Scripts/main.lua", "low"), ("Low_P.txt", "x")));
        var high = await DropAsync(world, Archive("High", 61, "1-0", ("High/V1/Mods/Tool/Scripts/main.lua", "1"), ("High/V1/Mods/Foo/Scripts/main.lua", "high"), ("High/V1/Mods/Foo/a.lua", "a"),
            ("High/V2/Mods/Bar/Scripts/main.lua", "other"), ("High/V2/Mods/Tool/Scripts/main.lua", "2"), ("High/Optional/Mods/Third/Scripts/main.lua", "third")));
        var other = await InstallAsync(world, Archive("Third", 62, "1-0", ("Mods/Third/Scripts/main.lua", "theirs")));
        await world.EnableAsync(high);
        await world.OrderLastAsync(low, other, high);
        var questions = world.Row(high).Mod.Choices;
        async Task Take(params string[] folders)
        {
            foreach (var question in questions)
            {
                var ids = question.Options.Where(o => folders.Any(f => o.Files.Any(p => p.Contains($"/Mods/{f}/")))).Select(o => o.Id).ToArray();
                await world.Manager.ChooseConfigAsync(high.Id, question.Id, ids);
            }
            await ApplyAsync(world);
        }
        bool Blocked(ModPackage mod) => world.Row(mod).Blocked?.Reason == BlockReason.Conflict;

        Assert.Equal(2, questions.Count);
        await Take("Foo");
        Assert.True(Blocked(low) && !Blocked(other) && !Blocked(high));
        Assert.Equal(("high", "theirs"), (Read(world, Mods + "Foo/Scripts/main.lua"), Read(world, Mods + "Third/Scripts/main.lua")));
        await Take("Bar");
        Assert.True(!Blocked(low) && !Blocked(other));
        Assert.Equal(("low", "other", null), (Read(world, Mods + "Foo/Scripts/main.lua"), Read(world, Mods + "Bar/Scripts/main.lua"), Read(world, Mods + "Foo/a.lua")));
        await Take("Bar", "Third");
        Assert.True(!Blocked(low) && Blocked(other));
        Assert.Equal("third", Read(world, Mods + "Third/Scripts/main.lua"));
        await Take("Bar");
        Assert.True(!Blocked(low) && !Blocked(other));
        Assert.Equal("theirs", Read(world, Mods + "Third/Scripts/main.lua"));
    }

    [Fact(DisplayName = "坏了的话：换版本时，手动放的 dll 和脚本没先列出来，或者停用后没换回来")]
    public async Task Files_put_in_by_hand_are_shown_backed_up_and_come_back()
    {
        await using var world = await StartAsync();
        Write(world, Win64 + Dll, "by hand");
        Write(world, Mods + "Bar/Scripts/main.lua", "by hand");
        world.Rebaseline();
        await world.Manager.RefreshAsync(World.Ct);
        var mod = await DropAsync(world, Archive("Hand", 63, "1-0", ("Hand/V1/Mods/Foo/Scripts/main.lua", "one"), ("Hand/V1/Mods/Foo/config.lua", "one"),
            ("Hand/V2/Mods/Foo/Scripts/main.lua", "two"), ("Hand/V2/Mods/Bar/Scripts/main.lua", "bar"), ("Hand/V2/" + Win64 + Dll, "dll")), ["V1"], trust: true);
        await world.EnableAsync(mod);
        await ApplyAsync(world);
        Assert.Equal("by hand", Read(world, Win64 + Dll));
        for (var i = 0; i < 2; i++)
        {
            await PickAsync(world, mod, "V2");
            Assert.Null(world.Row(mod).Blocked);
            Assert.Equal(2, world.State.Preview.Steps.Count(s => s.BacksUpOriginal));
            await ApplyAsync(world);
            Assert.Equal(("dll", "bar"), (Read(world, Win64 + Dll), Read(world, Mods + "Bar/Scripts/main.lua")));
            await PickAsync(world, mod, "V1");
            await ApplyAsync(world);
            Assert.Equal(("by hand", "by hand"), (Read(world, Win64 + Dll), Read(world, Mods + "Bar/Scripts/main.lua")));
        }
        await PickAsync(world, mod, "V2");
        await ApplyAsync(world);
        await world.DisableAsync(mod);
        await ApplyAsync(world);
        world.AssertPristine("after the mod was switched off");
    }

    [Fact(DisplayName = "坏了的话：新包里几个版本能同时用了，还在用旧设置")]
    public async Task Versions_that_became_parts_start_from_the_author()
    {
        await using var world = await StartAsync();
        ModArchive Two(string version, string second) => Archive("Parts", 64, version, ("Parts/V1/Mods/Foo/Scripts/main.lua", "one " + version), ("Parts/V1/Mods/Foo/config.lua", "V1=default"),
            ($"Parts/{(second == "Foo" ? "" : "Optional/")}V2/Mods/{second}/Scripts/main.lua", "two " + version), ($"Parts/{(second == "Foo" ? "" : "Optional/")}V2/Mods/{second}/config.lua", "V2=default"));
        var mod = await InstallAsync(world, Two("1-0", "Foo"), "V1");
        Write(world, Mods + Foo + "config.lua", "first=mine");
        await PickAsync(world, mod, "V2");
        await ApplyAsync(world);
        Write(world, Mods + Foo + "config.lua", "second=mine");
        // They no longer want the same place, so both can be on.
        await DropAsync(world, Two("2-0", "Bar"), ["V2"], trust: true);
        await ApplyAsync(world);
        Assert.Equal(("one 2-0", "two 2-0"), (Read(world, Mods + Foo + "Scripts/main.lua"), Read(world, Mods + "Bar/Scripts/main.lua")));
        Assert.Equal(("V1=default", "V2=default"), (Read(world, Mods + Foo + "config.lua"), Read(world, Mods + "Bar/config.lua")));
        Assert.Empty(Kept(world));
    }
}
