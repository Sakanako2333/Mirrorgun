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

    [Fact(DisplayName = "坏了的话：一个文件读不了，其他的也接管不了")]
    public async Task One_that_another_program_has_open_does_not_stop_the_others()
    {
        await using var world = await StartAsync("in-use", w =>
        {
            foreach (var name in new[] { "One", "Held", "Two" }) Put(w, $"{Paks}{name}_P.pak", Pak(name));
            Put(w, Mods + "Tool/Scripts/main.lua", "tool");
        });
        var plan = await PlanAsync(world);
        TakeOverResult result;
        await using (new FileStream(world.Sandbox.GameFile(Paks + "Held_P.pak"), FileMode.Open, FileAccess.Read, FileShare.None))
            result = await TakeAsync(world, Each(plan));
        Assert.Equal(3, result.Added.Count);
        Assert.StartsWith("Held_P：", Assert.Single(result.Failed));
        Assert.Empty(result.NotMoved);
        Assert.True(InGame(world, Paks + "Held_P.pak"));
        Assert.False(InGame(world, Paks + "One_P.pak") || InGame(world, Paks + "Two_P.pak") || InGame(world, Mods + "Tool/Scripts/main.lua"));
        // Nothing half done is left in the library, and the next time it works.
        Assert.Equal(3, world.State.Mods.Count);
        Assert.Single((await TakeAsync(world, Each(await PlanAsync(world)))).Added);
        Assert.False(InGame(world, Paks + "Held_P.pak"));
    }

    [Fact(DisplayName = "坏了的话：一个文件移不走，其他的也都留在游戏里，或者说不清哪个没移走")]
    public async Task One_that_cannot_be_moved_stays_and_is_named()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Only Windows keeps an open file in its place.");
        await using var world = await StartAsync("cannot-move", w =>
        {
            foreach (var name in new[] { "One", "Held", "Two" }) Put(w, $"{Paks}{name}_P.pak", Pak(name));
        }, loader: false);
        var plan = await PlanAsync(world);
        TakeOverResult result;
        // Can be read, so it gets into the library, but not moved.
        await using (new FileStream(world.Sandbox.GameFile(Paks + "Held_P.pak"), FileMode.Open, FileAccess.Read, FileShare.Read))
            result = await TakeAsync(world, Each(plan));
        Assert.Equal(3, result.Added.Count);
        Assert.Empty(result.Failed);
        Assert.StartsWith("Held_P：", Assert.Single(result.NotMoved));
        Assert.True(InGame(world, Paks + "Held_P.pak"));
        Assert.False(InGame(world, Paks + "One_P.pak") || InGame(world, Paks + "Two_P.pak"));
        // Once it is free it only leaves, and is not stored twice.
        var again = await TakeAsync(world, Each(await PlanAsync(world)));
        Assert.Equal((0, 1), (again.Added.Count, again.OnlyMoved));
        Assert.Equal(3, world.State.Mods.Count);
        Assert.False(InGame(world, Paks + "Held_P.pak"));
        await PutAllBack(world);
        Assert.Empty(world.Snapshot().DifferencesFrom(world.Baseline, compareTimes: true));
    }

    [Fact(DisplayName = "坏了的话：库和游戏在两个硬盘上时，接管丢文件，或者放不回去")]
    public async Task The_library_is_on_another_drive()
    {
        // A folder on another drive than the temporary files, e.g. a virtual one. No such drive can be made up here.
        if (Environment.GetEnvironmentVariable("RONMODS_OTHER_DRIVE") is not { Length: > 0 } other) { Assert.Skip("RONMODS_OTHER_DRIVE names no folder."); return; }
        var library = Path.Combine(other, "mirrorgun-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            await using var world = await StartAsync("other-drive", w =>
            {
                Put(w, Paks + "Rifle_P.pak", Pak("rifle"));
                Put(w, Paks + "Girl_V8/KEEP/Girl_110_P.pak", Pak("girl"));
                Put(w, Mods + "Tool/Scripts/main.lua", "tool");
            });
            await World.Within(world.Manager.UpdateSettingsAsync(s => s with { LibraryRoot = library }), "UpdateSettingsAsync");
            Assert.True(TestRun.SamePath(world.State.LibraryRoot, library), world.State.LibraryRoot);
            var plan = await PlanAsync(world);
            var result = await TakeAsync(world, Each(plan));
            Assert.Equal((3, 0, 0), (result.Added.Count, result.Failed.Count, result.NotMoved.Count));
            Assert.All(plan.Mods.SelectMany(m => m.Files), f => Assert.False(InGame(world, f.Path), f.Path));
            await PutAllBack(world);
            Assert.Empty(world.Snapshot().DifferencesFrom(world.Baseline, compareTimes: true));
        }
        finally
        {
            if (Directory.Exists(library)) FileTools.DeleteTree(library);
        }
    }

    [Fact(DisplayName = "坏了的话：一个文件夹里的几个 pak 接管后只装回一个，或者附带的文件跑到它本来不在的地方去生效")]
    public async Task What_worked_works_again_and_nothing_else()
    {
        await using var world = await StartAsync("as-placed", w =>
        {
            // Two languages and a folder called backup: the game loads all of it.
            Put(w, Paks + "Voices/VoiceJP/Voice_JP_P.pak", Pak("jp"));
            Put(w, Paks + "Voices/VoiceEN/Voice_EN_P.pak", Pak("en"));
            Put(w, Paks + "Voices/Backup/Voice_Old_P.pak", Pak("old"));
            // Of no use where they lie, and they must not come to life.
            Put(w, Paks + "Pack/Main_P.pak", Pak("main"));
            Put(w, Paks + "Pack/Extra/Scripts/main.lua", "never ran");
            Put(w, Paks + "Pack/ReadyOrNot/Binaries/Win64/version.dll", "never loaded");
            Put(w, Paks + "Pack/Test_WorldGen_1.sav", "never read");
            Put(w, Paks + "Pack/desktop.ini", "windows");
            // Names in the folder of a script are the author's.
            Put(w, Mods + "Tool/Scripts/main.lua", "tool");
            Put(w, Mods + "Tool/Backups/Data.pak", Pak("data"));
            Put(w, Mods + "Tool/Backups/Data.pak.disabled", Pak("data off"));
        });
        var plan = await PlanAsync(world);
        var result = await TakeAsync(world, Each(plan));
        Assert.Empty(result.Failed);
        Assert.Equal(3, result.Added.Count);
        await world.EnableAsync([.. world.State.Mods.Select(m => m.Mod)]);
        await Apply(world);
        Assert.All(world.State.Mods, m => Assert.True(m.Applied, $"{m.Mod.Name}: {m.Blocked}"));
        var paks = Directory.GetFiles(world.Sandbox.GameFile(GameFolders.ManagedPaks), "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal);
        Assert.Equal(["Main_P.pak", "Voice_EN_P.pak", "Voice_JP_P.pak", "Voice_Old_P.pak"], paks);
        Assert.False(InGame(world, Mods + "Extra/Scripts/main.lua") || InGame(world, GameFolders.Binaries + "/version.dll"));
        Assert.Equal(Pak("data"), File.ReadAllBytes(world.Sandbox.GameFile(Mods + "Tool/Backups/Data.pak")));
        Assert.Equal(Pak("data off"), File.ReadAllBytes(world.Sandbox.GameFile(Mods + "Tool/Backups/Data.pak.disabled")));
        world.AssertPlayerFilesUntouched("taking over");
        // The files that do nothing are in the library all the same.
        var library = Directory.GetFiles(Path.Combine(world.State.LibraryRoot, "mods"), "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!).ToList();
        foreach (var name in new[] { "version.dll", "Test_WorldGen_1.sav" }) Assert.Contains(name, library);
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        await PutAllBack(world);
        world.AssertPristine("taking over and putting back");
    }

    [Fact(DisplayName = "坏了的话：装不回去的 pak 被移走，或者停用的 pak 和它的配套文件被拆散")]
    public async Task Paks_with_files_of_their_own()
    {
        await using var world = await StartAsync("companions", w =>
        {
            foreach (var end in new[] { "pak", "utoc", "ucas" }) Put(w, Paks + "Io_P." + end, Pak("io " + end));
            Put(w, Paks + "Mixed/Good_P.pak", Pak("good"));
            foreach (var end in new[] { "pak", "utoc", "ucas" }) Put(w, Paks + "Mixed/Io2_P." + end, Pak("io2 " + end));
            Put(w, Paks + "Set/On_P.pak", Pak("on"));
            Put(w, Paks + "Set/Off_P.pak.disabled", Pak("off"));
            Put(w, Paks + "Set/Off_P.sig", Pak("off sig"));
            Put(w, Paks + "Twice/A/Same_P.pak", Pak("a"));
            Put(w, Paks + "Twice/B/Same_P.pak", Pak("b"));
        }, loader: false);
        var plan = await PlanAsync(world);
        Assert.Equal(["Off_P.pak.disabled", "Off_P.sig"], At(plan, Paks + "Set/Off_P.pak.disabled").Files.Select(f => Path.GetFileName(f.Path)).Order(StringComparer.Ordinal));
        Assert.Equal(["On_P.pak"], At(plan, Paks + "Set").Files.Select(f => Path.GetFileName(f.Path)));
        var result = await TakeAsync(world, Each(plan));
        Assert.Equal(["Io_P", "Mixed", "Twice"], result.Failed.Select(f => f.Split('：')[0]).Order(StringComparer.Ordinal));
        Assert.Equal(2, result.Added.Count);
        Assert.All(plan.Mods.Where(m => m.Name is "Io_P" or "Mixed" or "Twice").SelectMany(m => m.Files), f => Assert.True(InGame(world, f.Path), f.Path));
        Assert.Equal(2, world.State.Mods.Count);
    }

    [Theory(DisplayName = "坏了的话：别的窗口删了或改了刚存进库的 mod，或者游戏里的文件刚变过，原件还是被移走")]
    [InlineData("deleted")]
    [InlineData("changed")]
    [InlineData("game")]
    [InlineData("added")]
    public async Task What_changes_at_the_last_moment_stays(string what)
    {
        await using var world = await StartAsync("last-" + what, w =>
        {
            Put(w, Mods + "First/Scripts/main.lua", "first");
            Put(w, Paks + "Second_P.pak", Pak("second"));
        });
        var plan = await PlanAsync(world);
        var mods = Each(plan).OrderBy(m => m.Name, StringComparer.Ordinal).ToArray();
        var done = false;
        void Change()
        {
            var folder = Directory.GetFiles(Path.Combine(world.State.LibraryRoot, "mods"), "main.lua", SearchOption.AllDirectories).Single();
            switch (what)
            {
                case "deleted": File.Delete(folder); break;
                case "changed": File.WriteAllText(folder, "other"); break;
                case "game": Put(world, Mods + "First/Scripts/main.lua", "FIRST, longer"); break;
                case "added": Put(world, Mods + "First/Scripts/new.lua", "new"); break;
            }
        }
        var result = await World.Within(world.Manager.TakeOverAsync(mods, new Immediate(p => { if (!done && p.Message.Contains("移到一边", StringComparison.Ordinal)) { done = true; Change(); } }), World.Ct), "TakeOverAsync");
        Assert.StartsWith("First：", Assert.Single(result.NotMoved));
        Assert.True(InGame(world, Mods + "First/Scripts/main.lua"));
        Assert.False(InGame(world, Paks + "Second_P.pak"));
        Assert.True(result.CanBePutBack);
    }

    [Theory(DisplayName = "坏了的话：移走到一半时有文件被改，改过的也被移走；或者这时点取消，已经移走的不放回来")]
    [InlineData("go on")]
    [InlineData("library")]
    [InlineData("cancel")]
    public async Task What_changes_while_the_others_are_moved_stays(string what)
    {
        await using var world = await StartAsync("while-" + what.Replace(' ', '-'), w =>
        {
            foreach (var name in new[] { "A", "B", "C" }) Put(w, Mods + name + "/Scripts/main.lua", "script " + name);
        });
        var plan = await PlanAsync(world);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(World.Ct);
        bool Gone(string name) => !InGame(world, Mods + name + "/Scripts/main.lua");
        var (changed, alone) = (false, false);
        void Look(OperationProgress p)
        {
            // Together at first. C is saved while A is moved already, so all come back and each is tried alone.
            if (!changed && Gone("A")) { changed = true; Put(world, Mods + "C/Scripts/main.lua", "saved just now"); }
            else if (changed && !alone && Gone("A") && !Gone("B") && world.State is not null && File.ReadAllText(world.Sandbox.GameFile(Mods + "C/Scripts/main.lua")) == "saved just now" && Alone(world))
            {
                alone = true;
                if (what == "cancel") cancel.Cancel();
                if (what == "library") File.Delete(Directory.GetFiles(Path.Combine(world.State.LibraryRoot, "mods"), "main.lua", SearchOption.AllDirectories).Single(f => File.ReadAllText(f) == "script B"));
            }
        }
        var result = await World.Within(world.Manager.TakeOverAsync([.. plan.Mods.OrderBy(m => m.Name, StringComparer.Ordinal).Select(m => new TakeOverMod(m.Name, [m]))], new Immediate(Look), cancel.Token), "TakeOverAsync");
        Assert.True(changed, "nothing was changed on the way");
        Assert.Equal(3, result.Added.Count);
        Assert.Equal("saved just now", File.ReadAllText(world.Sandbox.GameFile(Mods + "C/Scripts/main.lua")));
        Assert.Equal(what == "cancel", result.Cancelled);
        string[] stay = what switch { "cancel" => ["A", "B", "C"], "library" => ["B", "C"], _ => ["C"] };
        Assert.Equal(stay, new[] { "A", "B", "C" }.Where(n => !Gone(n)));
        if (what != "cancel") Assert.Equal((stay.Length, stay.Length), (result.NotMoved.Count, result.StillInGame));
        else Assert.Empty(world.State.SetAside);
    }

    /// <summary>Exactly one of them is aside: they are not moved together any more.</summary>
    private static bool Alone(World world) => Directory.Exists(Path.Combine(world.State.LibraryRoot, "set-aside"))
        && Directory.GetFiles(Path.Combine(world.State.LibraryRoot, "set-aside"), "manifest.json", SearchOption.AllDirectories) is [var only] && !File.ReadAllText(only).Contains("Mods/B/", StringComparison.Ordinal);

    [Fact(DisplayName = "坏了的话：接管来的脚本还停用着，应用别的 Mod 时就把同名脚本以前的设置收走")]
    public async Task What_is_kept_waits_until_the_script_is_installed()
    {
        await using var world = await StartAsync("waits", _ => { });
        var script = await world.ImportAsync("scripts");
        await world.EnableAsync(script);
        await Apply(world);
        var config = script.InstallFiles.First(f => f.Editable).Target!;
        File.WriteAllText(world.Sandbox.GameFile(config.RelativePath), "my own settings");
        await world.DisableAsync(script);
        await Apply(world);
        var folder = Ue4ssPaths.ModFolder(config)!;
        Put(world, $"{Mods}{folder}/Scripts/main.lua", "by hand");
        Put(world, $"{Mods}{folder}/{Ue4ssPaths.PathInModFolder(config)}", "other settings");
        Assert.Single((await TakeAsync(world, Each(await PlanAsync(world)))).Added);
        // Another mod, and then the old script again: it still has its settings.
        await world.EnableAsync(await world.ImportAsync("hud-a"));
        await Apply(world);
        await world.EnableAsync(script);
        await Apply(world);
        Assert.Equal("my own settings", File.ReadAllText(world.Sandbox.GameFile(config.RelativePath)));
    }

    [Fact(DisplayName = "坏了的话：同一个 pak 在两个文件夹里各放了一份，库里也有，接管时一个都移不走")]
    public async Task Two_copies_of_what_the_library_has_both_leave()
    {
        await using var world = await StartAsync("copies", w =>
        {
            Put(w, Paks + "Rifle_P.pak", Pak("rifle"));
            Put(w, Paks + "~mods/Rifle_P.pak", Pak("rifle"));
        }, loader: false);
        await TakeAsync(world, new TakeOverMod("Rifle", [At(await PlanAsync(world), Paks + "Rifle_P.pak")]));
        Put(world, Paks + "Rifle_P.pak", Pak("rifle"));
        var plan = await PlanAsync(world);
        Assert.All(plan.Mods, m => Assert.True(m.SameAsId is not null && !m.IsPartOfSame));
        var result = await TakeAsync(world, Each(plan));
        Assert.Equal((0, 2, 0), (result.Added.Count, result.OnlyMoved, result.Failed.Count));
        Assert.Single(world.State.Mods);
    }

    [Fact(DisplayName = "坏了的话：移走之前点取消，文件还是被移走；绑在一起存好的 mod 再接管时又多存一份")]
    public async Task Cancelled_at_the_end_and_taken_over_again()
    {
        await using var world = await StartAsync("cancel-late", w =>
        {
            Put(w, Mods + "Tool/Scripts/main.lua", "tool");
            Put(w, Paks + "ToolData_P.pak", Pak("tool data"));
            Put(w, Paks + "Other_P.pak", Pak("other"));
        });
        var plan = await PlanAsync(world);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(World.Ct);
        TakeOverMod[] mods = [new("Tool", [At(plan, Mods + "Tool"), At(plan, Paks + "ToolData_P.pak")]), new("Other", [At(plan, Paks + "Other_P.pak")])];
        var result = await World.Within(world.Manager.TakeOverAsync(mods, new Stop("移到一边", cancel), cancel.Token), "TakeOverAsync");
        Assert.True(result.Cancelled);
        Assert.Equal(2, result.Added.Count);
        Assert.Empty(world.State.SetAside);
        Assert.Empty(world.Snapshot().DifferencesFrom(world.Baseline, compareTimes: true));

        plan = await PlanAsync(world);
        var tool = world.State.Mods.Single(m => m.Mod.Name == "Tool").Mod.Id;
        Assert.Equal([tool, tool], plan.Mods.Where(m => m.Name != "Other_P").Select(m => m.SameAsId!.Value));
        Assert.Equal(2, plan.Mods.Count(m => m.IsPartOfSame));
        var again = await TakeAsync(world, new TakeOverMod("Tool", [.. plan.Mods.Where(m => m.SameAsId == tool)]), new TakeOverMod("Other", [At(plan, Paks + "Other_P.pak")]));
        Assert.Equal((0, 2, 0), (again.Added.Count, again.OnlyMoved, again.Failed.Count));
        Assert.Equal(2, world.State.Mods.Count);
        Assert.All(plan.Mods.SelectMany(m => m.Files), f => Assert.False(InGame(world, f.Path), f.Path));
    }

    [Fact(DisplayName = "坏了的话：库里那个 mod 只装其中一部分，却当成一样，原件移走后有的 pak 装不回来")]
    public async Task The_same_only_when_all_of_it_is_installed()
    {
        await using var world = await StartAsync("part", w =>
        {
            Put(w, Paks + "Pack/Red_P.pak", Pak("red"));
            Put(w, Paks + "Pack/Red_1_P.pak", Pak("one"));
        }, loader: false);
        await using (var session = await world.Manager.BeginImportAsync([world.Sandbox.GameFile(Paks + "Pack")], World.Ct))
        {
            var choices = ImportChoices.Defaults(session.Analysis);
            Assert.NotEmpty(session.Analysis.Variants);
            choices = choices with { SelectedOptions = session.Analysis.Variants.ToDictionary(v => v.Id, IReadOnlySet<string> (v) => new HashSet<string> { v.Options[0].Id }) };
            await world.Manager.CommitImportAsync(session, choices, (Guid?)null, null, World.Ct);
        }
        Assert.Single(world.State.Mods.Single().Mod.InstallFiles);
        var plan = await PlanAsync(world);
        Assert.Null(plan.Mods.Single().SameAs);
        var result = await TakeAsync(world, Each(plan));
        Assert.Equal(2, world.State.Mods.Single(m => m.Mod.Id == Assert.Single(result.Added)).Mod.InstallFiles.Count());
    }

    [Fact(DisplayName = "坏了的话：接管失败时，把以前替同名脚本保管的设置删掉")]
    public async Task What_is_kept_for_a_script_of_the_same_name_survives_a_failure()
    {
        await using var world = await StartAsync("kept", _ => { });
        var script = await world.ImportAsync("scripts");
        await world.EnableAsync(script);
        await Apply(world);
        var config = script.InstallFiles.First(f => f.Editable).Target!;
        File.WriteAllText(world.Sandbox.GameFile(config.RelativePath), "my own settings");
        await world.DisableAsync(script);
        await Apply(world);
        var kept = Path.Combine(world.Sandbox.DataRoot, "deploy", "player-files");
        string[] Kept() => [.. Directory.GetFiles(kept, "*", SearchOption.AllDirectories).Where(f => File.ReadAllText(f) == "my own settings")];
        Assert.NotEmpty(Kept());
        // Out of the library behind the back of the manager, so that nobody has a claim on the folder any more.
        var folder = Ue4ssPaths.ModFolder(config)!;
        Put(world, $"{Mods}{folder}/Scripts/main.lua", "by hand");
        Put(world, $"{Mods}{folder}/{Ue4ssPaths.PathInModFolder(config)}", "other settings");
        var plan = await PlanAsync(world);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(World.Ct);
        await World.Within(world.Manager.TakeOverAsync(Each(plan), new Stop("（1/1）", cancel), cancel.Token), "TakeOverAsync");
        Assert.NotEmpty(Kept());

        // Taken over, the settings in the game now are the ones to go on with, not those of long ago.
        var result = await TakeAsync(world, Each(await PlanAsync(world)));
        await world.EnableAsync(world.State.Mods.Single(m => m.Mod.Id == Assert.Single(result.Added)).Mod);
        await Apply(world);
        Assert.Equal("other settings", File.ReadAllText(world.Sandbox.GameFile(config.RelativePath)));
        // Off and on again they are still the same, and the old ones are not lost.
        var mod = world.State.Mods.Single(m => m.Mod.Id == result.Added[0]).Mod;
        await world.DisableAsync(mod);
        await Apply(world);
        await world.EnableAsync(mod);
        await Apply(world);
        Assert.Equal("other settings", File.ReadAllText(world.Sandbox.GameFile(config.RelativePath)));
        Assert.Contains(Directory.GetFiles(world.Sandbox.Root, "*", SearchOption.AllDirectories), f => new FileInfo(f).Length == 15 && File.ReadAllText(f) == "my own settings");
    }

    [Fact(DisplayName = "坏了的话：Paks 是指向别处的链接时，把别处的文件当成手动放的")]
    public async Task What_lies_behind_a_link_is_not_ours_to_take()
    {
        await using var world = await StartAsync("link", w => Put(w, Paks + "Rifle_P.pak", Pak("rifle")), loader: false);
        var paks = world.Sandbox.GameFile(GameFolders.Paks);
        var elsewhere = Path.Combine(world.Sandbox.Root, "elsewhere");
        Directory.Move(paks, elsewhere);
        try { Directory.CreateSymbolicLink(paks, elsewhere); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Directory.Move(elsewhere, paks); Assert.Skip("No links can be made here."); }
        var plan = await PlanAsync(world);
        Assert.Empty(plan.Mods);
        Assert.Contains(GameFolders.Paks, plan.Unread);
        Directory.Delete(paks);
        Directory.Move(elsewhere, paks);
    }

    [Fact(DisplayName = "坏了的话：太深的文件夹只接管一半，还不说")]
    public async Task Half_a_folder_is_not_offered()
    {
        await using var world = await StartAsync("deep", w =>
        {
            Put(w, Paks + "Pack/Top_P.pak", Pak("top"));
            Put(w, Paks + "Pack/" + string.Concat(Enumerable.Repeat("a/", 18)) + "Deep_P.pak", Pak("deep"));
            Put(w, Paks + "Off/Top_P.pak.disabled", Pak("top"));
            Put(w, Paks + "Off/" + string.Concat(Enumerable.Repeat("a/", 18)) + "Deep_P.pak", Pak("deep"));
        }, loader: false);
        var plan = await PlanAsync(world);
        Assert.Empty(plan.Mods);
        Assert.NotEmpty(plan.Unread);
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

    private sealed class Immediate(Action<OperationProgress> action) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => action(value);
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
