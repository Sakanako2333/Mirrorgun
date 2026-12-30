namespace RonMods.EndToEnd.Tests;

/// <summary>Paks and scripts that the player put into the game by hand become mods of the library, and nothing of theirs is ever lost.</summary>
public sealed class TakeOverScenarios(ITestOutputHelper output)
{
    private const string Paks = GameFolders.Paks + "/";
    private const string Mods = GameFolders.Binaries + "/ue4ss/Mods/";

    private static byte[] Pak(string name) => ModArchiveCatalog.PakBytes("HAND " + name, ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/Mods/Hand/{Content.Fnv1a(name):x}.uasset"], 8, null);
    private static void Put(World world, string path, byte[] bytes) => FileTools.Write(world.Sandbox.GameFile(path), bytes, new DateTime(2026, 12, 16, 1, 2, 3, DateTimeKind.Utc));
    private static void Put(World world, string path, string text) => Put(world, path, System.Text.Encoding.UTF8.GetBytes(text));
    private static bool InGame(World world, string path) => File.Exists(world.Sandbox.GameFile(path));

    private static async Task<World> StartAsync(string scenario, Action<World> more, bool loader = true)
    {
        var world = await World.CreateAsync(start: false, scenario: "take-over-" + scenario);
        if (loader)
            foreach (var (path, bytes) in ScriptArchives.LoaderFiles("hand 4.0.0", Ue4ssLayout.New)) Put(world, GameFolders.Binaries + "/" + path, bytes);
        more(world);
        world.Rebaseline();
        await world.StartAppAsync();
        return world;
    }

    private static async Task<TakeOverPlan> PlanAsync(World world) => await World.Within(world.Manager.PlanTakeOverAsync(null, World.Ct), "PlanTakeOverAsync");
    private static Task<TakeOverResult> TakeAsync(World world, params TakeOverMod[] mods) => World.Within(world.Manager.TakeOverAsync(mods, null, World.Ct), "TakeOverAsync");
    private static TakeOverMod[] Each(TakeOverPlan plan) => [.. plan.Mods.Select(m => new TakeOverMod(m.Name, [m]))];
    private static HandPlacedMod At(TakeOverPlan plan, string place) => Assert.Single(plan.Mods, m => m.Place == place);
    private static Task Apply(World world) => World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");

    private static async Task PutAllBack(World world)
    {
        foreach (var entry in world.State.SetAside.ToList()) await World.Within(world.Manager.PutBackAsync(entry.Id, null, World.Ct), "PutBackAsync");
    }

    [Fact(DisplayName = "坏了的话：接管手动放的 pak 和脚本时漏掉、弄坏或丢了文件，动了不该动的，或者接管后用不了、放不回去")]
    public async Task The_whole_way()
    {
        await using var world = await StartAsync("whole", w =>
        {
            Put(w, Paks + "pakchunk99-Mods_NoTraps_P.pak", Pak("traps"));
            Put(w, Paks + "~mods/Rifle_P.pak", Pak("rifle"));
            Put(w, Paks + "~mods/Hud/Hud_P.pak", Pak("hud"));
            Put(w, Paks + "Girl_V8/KEEP_INSIDE/Girl_110_P.pak", Pak("girl a"));
            Put(w, Paks + "Girl_V8/KEEP_INSIDE/Girl_111_P.pak", Pak("girl b"));
            Put(w, Paks + "Girl_V8/readme.txt", "read me");
            Put(w, Paks + "LogicMods/Thing.pak", Pak("thing"));
            Put(w, Paks + "pakchunk99-DOSH_P.pak.disabled", Pak("dosh"));
            Put(w, Paks + "pakchunk99-zz_WeaponsFree_Scoring_5_P.pak", Pak("scoring"));
            Put(w, Paks + "mod.io/3791/x/other.pak", Pak("mod.io"));
            // One is switched on by its own file, one by the list, one not at all.
            Put(w, Mods + "WeaponsFree/Scripts/main.lua", "wf");
            Put(w, Mods + "WeaponsFree/Scripts/config.lua", "changed by the player");
            Put(w, Mods + "WeaponsFree/state.txt", "made by the script");
            Put(w, Mods + "WeaponsFree/enabled.txt", "");
            Put(w, Mods + "WeaponsHelper/Scripts/main.lua", "helper");
            Put(w, Mods + "Sleeping/Scripts/main.lua", "sleeping");
            Put(w, Mods + "notes/todo.txt", "no script");
            Put(w, Mods + "mods.txt", "CheatManagerEnablerMod : 1\r\nWeaponsHelper : 1\r\nSleeping : 0\r\n");
            Put(w, GameFolders.Binaries + "/version.dll", "somebody's");
            Put(w, GameFolders.VoiceMod + "/SWATJudge/a.ogg", "voice");
        });
        var plan = await PlanAsync(world);
        output.WriteLine(string.Join('\n', plan.Mods.Select(m => $"{m.Kind} {m.Name} | {m.Place} | {m.Files.Count} | off {m.IsOff}")) + "\nothers: " + string.Join(", ", plan.Others));
        string[] places = ["Girl_V8", "LogicMods/Thing.pak", "pakchunk99-DOSH_P.pak.disabled", "pakchunk99-Mods_NoTraps_P.pak", "pakchunk99-zz_WeaponsFree_Scoring_5_P.pak", "~mods/Hud", "~mods/Rifle_P.pak"];
        string[] scripts = ["Sleeping", "WeaponsFree", "WeaponsHelper"];
        Assert.Equal(places.Select(p => Paks + p).Concat(scripts.Select(n => Mods + n)).Order(StringComparer.Ordinal), plan.Mods.Select(m => m.Place).Order(StringComparer.Ordinal));
        Assert.Equal(scripts, plan.Mods.Where(m => m.Kind == HandPlacedKind.Script).Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["DOSH", "Sleeping"], plan.Mods.Where(m => m.IsOff).Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.Equal(3, At(plan, Paks + "Girl_V8").Files.Count);
        Assert.Contains(GameFolders.VoiceMod + "/SWATJudge/", plan.Others);
        Assert.Contains(plan.Others, o => o.EndsWith("/ue4ss/", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Others, o => o.Contains("NoTraps") || o.Contains("DOSH") || o.Contains("mod.io"));
        Assert.Empty(world.Snapshot().DifferencesFrom(world.Baseline, compareTimes: true));

        var bound = new[] { At(plan, Mods + "WeaponsFree"), At(plan, Mods + "WeaponsHelper"), At(plan, Paks + "pakchunk99-zz_WeaponsFree_Scoring_5_P.pak") };
        var result = await TakeAsync(world, [new("Weapons Free", bound), .. Each(plan).Where(m => !bound.Contains(m.Parts[0]))]);
        Assert.Equal((8, 0, false), (result.Added.Count, result.OnlyMoved, result.Cancelled));
        Assert.Empty(result.Failed);
        Assert.Empty(result.NotMoved);
        Assert.DoesNotContain(world.State.Mods, m => m.Enabled);
        // All of them left, together, and nothing else did.
        var gone = plan.Mods.SelectMany(m => m.Files).Select(f => f.Path).ToHashSet();
        Assert.Equal(gone.Order(StringComparer.Ordinal), Assert.Single(world.State.SetAside).Files.Order(StringComparer.Ordinal));
        Assert.All(gone, f => Assert.False(InGame(world, f), f));
        foreach (var stays in new[] { Mods + "notes/todo.txt", Mods + "mods.txt", GameFolders.Binaries + "/version.dll", GameFolders.VoiceMod + "/SWATJudge/a.ogg", Paks + "mod.io/3791/x/other.pak", GameFolders.Binaries + "/dwmapi.dll" })
            Assert.True(InGame(world, stays), stays);

        await world.EnableAsync([.. world.State.Mods.Select(m => m.Mod)]);
        await Apply(world);
        Assert.All(world.State.Mods, m => Assert.True(m.Applied, $"{m.Mod.Name}: {m.Blocked}"));
        // Every pak is in the game again with its content, also the one that was off, and the logic mod where UE4SS looks for it.
        var paks = Directory.GetFiles(world.Sandbox.GameFile(GameFolders.Paks), "*.pak", SearchOption.AllDirectories).ToLookup(f => Path.GetFileName(f)!);
        foreach (var (name, label) in new[] { ("pakchunk99-Mods_NoTraps_P.pak", "traps"), ("Rifle_P.pak", "rifle"), ("Hud_P.pak", "hud"), ("Girl_110_P.pak", "girl a"), ("Girl_111_P.pak", "girl b"),
            ("Thing.pak", "thing"), ("pakchunk99-DOSH_P.pak", "dosh"), ("pakchunk99-zz_WeaponsFree_Scoring_5_P.pak", "scoring") })
            Assert.Equal(Pak(label), File.ReadAllBytes(Assert.Single(paks[name])));
        Assert.True(InGame(world, Paks + "LogicMods/Thing.pak"));
        // The helper ran because of the list. Bound to one with a file of its own it still has to.
        foreach (var script in scripts)
        {
            Assert.True(InGame(world, $"{Mods}{script}/Scripts/main.lua"), script);
            Assert.True(InGame(world, $"{Mods}{script}/enabled.txt"), script);
        }
        Assert.Equal("changed by the player", File.ReadAllText(world.Sandbox.GameFile(Mods + "WeaponsFree/Scripts/config.lua")));
        Assert.Equal("made by the script", File.ReadAllText(world.Sandbox.GameFile(Mods + "WeaponsFree/state.txt")));

        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        await PutAllBack(world);
        world.AssertPristine("taking over, taking everything out and putting back");
        world.AssertNothingElseWasTouched();
        // And once more: all of it is known now.
        Assert.All((await PlanAsync(world)).Mods.Where(m => !bound.Any(b => b.Place == m.Place)), m => Assert.NotNull(m.SameAs));
    }

    [Fact(DisplayName = "坏了的话：库里已经有的 mod 又存一份，或者只是名字一样就被当成同一个、没有存进库")]
    public async Task What_the_library_has_only_leaves_the_game()
    {
        await using var world = await StartAsync("same", w =>
        {
            Put(w, Paks + "Rifle_P.pak", Pak("rifle"));
            Put(w, Paks + "Hud_P.pak", Pak("hud 2"));
        }, loader: false);
        var known = await world.ImportAsync(new ModArchive("rifle", "Rifle-9100-1-0-1790000000.zip", "", [new("inner/Rifle_P.pak", Pak("rifle"), null, Place.NotInstalled), new("readme.txt", "x"u8.ToArray(), null, Place.NotInstalled)]));
        await world.ImportAsync(new ModArchive("hud", "Hud-9101-1-0-1790000000.zip", "", [new("Hud_P.pak", Pak("hud 1"), null, Place.NotInstalled)]));
        var plan = await PlanAsync(world);
        Assert.Equal(known.Name, At(plan, Paks + "Rifle_P.pak").SameAs);
        Assert.Null(At(plan, Paks + "Hud_P.pak").SameAs);
        var result = await TakeAsync(world, Each(plan));
        Assert.Equal((1, 1), (result.Added.Count, result.OnlyMoved));
        Assert.Equal(3, world.State.Mods.Count);
        Assert.False(InGame(world, Paks + "Rifle_P.pak") || InGame(world, Paks + "Hud_P.pak"));
        Assert.Single(world.State.SetAside);
    }

    [Fact(DisplayName = "坏了的话：一个接管不了就全都停下，或者没存进库的文件也被移走")]
    public async Task One_that_fails_stays_where_it_is()
    {
        await using var world = await StartAsync("fails", w =>
        {
            foreach (var name in new[] { "Good", "Changed", "Gone" }) Put(w, $"{Paks}{name}_P.pak", Pak(name));
            Put(w, Paks + "Folder/In_P.pak", Pak("in"));
            Put(w, Paks + "A/Twin_P.pak", Pak("twin a"));
            Put(w, Paks + "~mods/A/Twin_P.pak", Pak("twin b"));
            // Two folders of one name with different paks are no problem.
            Put(w, Paks + "B/One_P.pak", Pak("one"));
            Put(w, Paks + "~mods/B/Two_P.pak", Pak("two"));
            Put(w, Mods + "Tool/Scripts/main.lua", "tool");
            Put(w, GameFolders.Binaries + "/Mods/Tool/Scripts/main.lua", "old tool");
        });
        var plan = await PlanAsync(world);
        Put(world, Paks + "Changed_P.pak", Pak("another"));
        File.Delete(world.Sandbox.GameFile(Paks + "Gone_P.pak"));
        Put(world, Paks + "Folder/More_P.pak", Pak("more"));
        var result = await TakeAsync(world, [.. Each(plan).Where(m => m.Name is not ("A" or "B" or "Tool")),
            // Bound to each other there is no room for both. Alone there is.
            new("Twins", [At(plan, Paks + "A"), At(plan, Paks + "~mods/A")]), new("Tools", [At(plan, Mods + "Tool"), At(plan, GameFolders.Binaries + "/Mods/Tool")]),
            new("Mixed", [At(plan, Paks + "B"), At(plan, Paks + "~mods/B")])]);
        Assert.Equal(["Good_P", "Mixed"], result.Added.Select(id => world.State.Mods.Single(m => m.Mod.Id == id).Mod.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["Changed_P", "Folder", "Gone_P", "Tools", "Twins"], result.Failed.Select(f => f.Split('：')[0]).Order(StringComparer.Ordinal));
        Assert.Equal(2, world.State.Mods.Count);
        foreach (var stays in new[] { "Changed_P.pak", "Folder/In_P.pak", "Folder/More_P.pak", "A/Twin_P.pak", "~mods/A/Twin_P.pak" }) Assert.True(InGame(world, Paks + stays), stays);
        foreach (var left in new[] { "Good_P.pak", "B/One_P.pak", "~mods/B/Two_P.pak" }) Assert.False(InGame(world, Paks + left), left);
    }

    [Fact(DisplayName = "坏了的话：接管到一半取消，文件已经被移走，或者再来一次会多存一份")]
    public async Task Cancelled_nothing_has_left_the_game()
    {
        await using var world = await StartAsync("cancel", w =>
        {
            foreach (var name in new[] { "One", "Two", "Three" }) Put(w, $"{Paks}{name}_P.pak", Pak(name));
        }, loader: false);
        var plan = await PlanAsync(world);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(World.Ct);
        var result = await World.Within(world.Manager.TakeOverAsync(Each(plan), new Stop("（2/3）", cancel), cancel.Token), "TakeOverAsync");
        Assert.True(result.Cancelled);
        Assert.Single(result.Added);
        Assert.Empty(world.State.SetAside);
        Assert.Empty(world.Snapshot().DifferencesFrom(world.Baseline, compareTimes: true));
        var again = await TakeAsync(world, Each(await PlanAsync(world)));
        Assert.Equal((2, 1), (again.Added.Count, again.OnlyMoved));
        Assert.Equal(3, world.State.Mods.Count);
    }

    [Fact(DisplayName = "坏了的话：游戏开着的时候把它正在用的文件移走")]
    public async Task Not_while_the_game_runs()
    {
        await using var world = await StartAsync("running", w => Put(w, Paks + "Rifle_P.pak", Pak("rifle")), loader: false);
        var plan = await PlanAsync(world);
        world.App.Locator.GameRunning = true;
        Assert.Contains("游戏正在运行", (await Assert.ThrowsAsync<ManagerException>(() => TakeAsync(world, Each(plan)))).Message);
        Assert.Empty(world.State.Mods);
        Assert.Empty(world.Snapshot().DifferencesFrom(world.Baseline, compareTimes: true));
    }

    private sealed class Stop(string at, CancellationTokenSource cancel) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) { if (value.Message.Contains(at, StringComparison.Ordinal)) cancel.Cancel(); }
    }

    [Fact(DisplayName = "坏了的话：把管理器自己装的 mod 当成手动放的，或者漏掉放进它文件夹里的 pak")]
    public async Task What_the_manager_installed_is_not_listed()
    {
        await using var world = await StartAsync("ours", _ => { });
        var (pak, script) = (await world.ImportAsync("flashlight"), await world.ImportAsync("scripts"));
        await world.EnableAsync(pak, script);
        await Apply(world);
        Assert.Empty((await PlanAsync(world)).Mods);
        var folder = Path.GetFileName(Path.GetDirectoryName(Directory.GetFiles(world.Sandbox.GameFile(GameFolders.ManagedPaks), "*.pak", SearchOption.AllDirectories)[0])!);
        Put(world, $"{Paks}~mods/{folder}/Mine_P.pak", Pak("mine"));
        var plan = await PlanAsync(world);
        Assert.Equal($"{Paks}~mods/{folder}/Mine_P.pak", Assert.Single(plan.Mods).Place);
        var result = await TakeAsync(world, Each(plan));
        Assert.Single(result.Added);
        Assert.All(new[] { pak, script }, m => Assert.True(world.Row(m).Applied));
    }

    [Fact(DisplayName = "坏了的话：Vortex 装的 mod 被当成手动放的移走")]
    public async Task Not_while_Vortex_is_there()
    {
        await using var world = await StartAsync("vortex", w =>
        {
            Put(w, Paks + "~mods/Mod_P.pak", Pak("vortex"));
            Put(w, Paks + "~mods/vortex.deployment.json", """{"files":[{"source":"A","relPath":"Mod_P.pak"}]}""");
        }, loader: false);
        Assert.Contains("Vortex", (await Assert.ThrowsAsync<ManagerException>(() => PlanAsync(world))).Message);
        Assert.Empty(world.Snapshot().DifferencesFrom(world.Baseline, compareTimes: true));
    }
}
