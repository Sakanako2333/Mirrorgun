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
    internal sealed record Taken(List<ModPackage> Added, List<string> Failed, int There);

    /// <summary>Like the program does it: one import after another.</summary>
    internal static async Task<Taken> TakeAsync(World world, params TakeOverMod[] mods)
    {
        var taken = new Taken([], [], 0);
        foreach (var mod in mods)
            try
            {
                await using var session = await World.Within(world.Manager.BeginTakeOverAsync(mod, World.Ct), "BeginTakeOverAsync");
                if (session.SameContent is not null) taken = taken with { There = taken.There + 1 };
                else taken.Added.Add(await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { Name = mod.Name, IsMigration = true, UseBundledLoader = false }, (Guid?)null, null, World.Ct), "CommitImportAsync"));
            }
            catch (ManagerException ex) { taken.Failed.Add($"{mod.Name}：{ex.Message}"); }
        return taken;
    }

    private static async Task<FullResetResult> ResetAsync(World world) =>
        await World.Within(world.Manager.FullResetAsync((await world.Manager.PlanFullResetAsync(World.Ct)).ExtraFiles, null, World.Ct), "FullResetAsync");
    private static TakeOverMod[] Each(TakeOverPlan plan) => [.. plan.Mods.Select(m => new TakeOverMod(m.Name, [m]))];
    private static HandPlacedMod At(TakeOverPlan plan, string place) => Assert.Single(plan.Mods, m => m.Place == place);
    private static Task Apply(World world) => World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");

    [Fact(DisplayName = "坏了的话：接管手动放的 pak 和脚本时漏掉、弄坏或丢了文件，或者还原以后不是原版、接管来的用不了")]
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
        // What will be gone after the restore without having been taken over.
        foreach (var other in new[] { GameFolders.VoiceMod + "/", GameFolders.Binaries + "/version.dll", Paks + "mod.io/" }) Assert.Contains(plan.Others, o => o.Path == other);
        Assert.DoesNotContain(plan.Others, o => o.Path.Contains("NoTraps") || o.Path.Contains("DOSH") || o.Path.Contains("WeaponsFree"));
        Assert.Empty(world.Snapshot().DifferencesFrom(world.Baseline, compareTimes: true));

        var bound = new[] { At(plan, Mods + "WeaponsFree"), At(plan, Mods + "WeaponsHelper"), At(plan, Paks + "pakchunk99-zz_WeaponsFree_Scoring_5_P.pak") };
        var result = await TakeAsync(world, [new("Weapons Free", bound), .. Each(plan).Where(m => !bound.Contains(m.Parts[0]))]);
        Assert.Equal((8, 0), (result.Added.Count, result.Failed.Count));
        Assert.DoesNotContain(world.State.Mods, m => m.Enabled);
        // Nothing has left the game yet, and more could be brought over.
        Assert.Empty(world.Snapshot().DifferencesFrom(world.Baseline, compareTimes: true));
        Assert.True(world.State is { CanMigrate: true, Settings.RestoreAfterMigration: true });

        // The game is the original one again: no copy of anything is kept.
        var profile = world.State.ActiveProfile;
        await ResetAsync(world);
        var stock = world.Sandbox.StockGameFiles();
        Assert.Equal(stock.Keys.Order(StringComparer.Ordinal), Directory.GetFiles(world.Sandbox.GameRoot, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(world.Sandbox.GameRoot, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        Assert.Empty(world.State.SetAside);
        Assert.False(world.State.Settings.RestoreAfterMigration);
        Assert.Equal(profile.Id, world.State.ActiveProfile.Id);
        Assert.Equal(1, world.App.Locator.Verifications);

        // UE4SS was the player's own and is gone as well. With one in the library the scripts run again.
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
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

        // From here on they are mods like any others.
        Assert.False(world.State.CanMigrate);
        Assert.Contains("刚开始用", (await Assert.ThrowsAsync<ManagerException>(() => PlanAsync(world))).Message);
    }

    [Fact(DisplayName = "坏了的话：一个接管不了就全都停下，或者存进库的不完整")]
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
        Assert.Equal(["Good_P", "Mixed"], result.Added.Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["Changed_P", "Folder", "Gone_P", "Tools", "Twins"], result.Failed.Select(f => f.Split('：')[0]).Order(StringComparer.Ordinal));
        Assert.Equal(2, world.State.Mods.Count);
        // One that does not come in leaves nothing behind.
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(world.State.LibraryRoot, "mods")).Length);
    }

    [Fact(DisplayName = "坏了的话：取消迁移以后，已经搬进来的还留在库里")]
    public async Task Undone_the_library_is_empty_again()
    {
        await using var world = await StartAsync("undo", w =>
        {
            foreach (var name in new[] { "One", "Two" }) Put(w, $"{Paks}{name}_P.pak", Pak(name));
        }, loader: false);
        Assert.Equal(2, world.State.HandPlaced);
        var result = await TakeAsync(world, Each(await PlanAsync(world)));
        await World.Within(world.Manager.UndoMigrationAsync([result.Added[0]], []), "UndoMigrationAsync");
        Assert.True(world.State is { Mods.Count: 1, CanMigrate: true, Settings.RestoreAfterMigration: true });
        await World.Within(world.Manager.UndoMigrationAsync([result.Added[1]], []), "UndoMigrationAsync");
        Assert.True(world.State is { Mods.Count: 0, CanMigrate: true, Settings: { RestoreAfterMigration: false, MigratedMods.Count: 0 } });
        Assert.Empty(world.Snapshot().DifferencesFrom(world.Baseline, compareTimes: true));
        Assert.Empty(Directory.GetDirectories(Path.Combine(world.State.LibraryRoot, "mods")));
    }

    [Fact(DisplayName = "坏了的话：已经在用的人还能迁移，和库里的混在一起；或者搬了一半就不能继续")]
    public async Task Only_at_the_beginning()
    {
        await using var world = await StartAsync("beginning", w =>
        {
            foreach (var name in new[] { "One", "Two" }) Put(w, $"{Paks}{name}_P.pak", Pak(name));
        }, loader: false);
        var plan = await PlanAsync(world);
        await TakeAsync(world, new TakeOverMod("One", [At(plan, Paks + "One_P.pak")]));
        // The rest can still come, also after a restart. What is there already is known.
        await world.RestartAppAsync();
        Assert.True(world.State.CanMigrate);
        plan = await PlanAsync(world);
        Assert.Equal("One", At(plan, Paks + "One_P.pak").SameAs);
        Assert.Equal(1, (await TakeAsync(world, Each(plan))).There);
        Assert.Equal(2, world.State.Mods.Count);

        // A mod that was imported like any other ends it, and so does applying.
        var own = await world.ImportAsync("hud-a");
        Assert.False(world.State.CanMigrate);
        await world.Manager.RemoveModAsync(own.Id, World.Ct);
        Assert.True(world.State.CanMigrate);
        await world.EnableAsync(world.State.Mods[0].Mod);
        await Apply(world);
        Assert.True(world.State is { CanMigrate: false, Settings: { RestoreAfterMigration: false, MigratedMods.Count: 0 } });
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.BeginTakeOverAsync(new("Two", [At(plan, Paks + "Two_P.pak")]), World.Ct));
    }

    /// <summary>After the restore the library has the only copy.</summary>
    [Fact(DisplayName = "坏了的话：库里那份已经坏了或者没了，还是把游戏里的删掉")]
    public async Task Nothing_is_deleted_when_the_library_has_lost_it()
    {
        await using var world = await StartAsync("lost", w => Put(w, Paks + "One_P.pak", Pak("one")), loader: false);
        var taken = await TakeAsync(world, Each(await PlanAsync(world)));
        var file = Directory.GetFiles(Path.Combine(world.State.LibraryRoot, "mods"), "*.pak", SearchOption.AllDirectories).Single();
        var bytes = File.ReadAllBytes(file);
        File.WriteAllBytes(file, bytes[..^1]);
        Assert.Contains("找不回来", (await Assert.ThrowsAsync<ManagerException>(() => ResetAsync(world))).Message);
        File.Delete(file);
        await Assert.ThrowsAsync<ManagerException>(() => ResetAsync(world));
        Assert.True(InGame(world, Paks + "One_P.pak"));
        File.WriteAllBytes(file, bytes);
        await ResetAsync(world);
        Assert.False(InGame(world, Paks + "One_P.pak"));
        Assert.Single(taken.Added);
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
        Taken result;
        await using (new FileStream(world.Sandbox.GameFile(Paks + "Held_P.pak"), FileMode.Open, FileAccess.Read, FileShare.None))
            result = await TakeAsync(world, Each(plan));
        Assert.StartsWith("Held_P：", Assert.Single(result.Failed));
        Assert.Equal(3, result.Added.Count);
        Assert.Equal(3, world.State.Mods.Count);
    }

    [Fact(DisplayName = "坏了的话：还原时有个文件删不掉，其他的也不删，或者不说是哪个")]
    public async Task One_that_cannot_be_deleted_is_named()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Only Windows keeps an open file from being deleted."); return; }
        await using var world = await StartAsync("held", w =>
        {
            foreach (var name in new[] { "One", "Held" }) Put(w, $"{Paks}{name}_P.pak", Pak(name));
        }, loader: false);
        await TakeAsync(world, Each(await PlanAsync(world)));
        FullResetResult result;
        await using (new FileStream(world.Sandbox.GameFile(Paks + "Held_P.pak"), FileMode.Open, FileAccess.Read, FileShare.Read)) result = await ResetAsync(world);
        Assert.Equal(1, result.Deleted);
        Assert.Contains(result.Warnings, w => w.Contains("Held_P.pak"));
        Assert.True(InGame(world, Paks + "Held_P.pak"));
        Assert.Equal(1, (await ResetAsync(world)).Deleted);
    }

    [Fact(DisplayName = "坏了的话：库和游戏在两个硬盘上时，接管丢文件")]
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
            Assert.Equal(3, (await TakeAsync(world, Each(await PlanAsync(world)))).Added.Count);
            await ResetAsync(world);
            await world.EnableAsync([.. world.State.Mods.Where(m => m.Mod.Ue4ss is null).Select(m => m.Mod)]);
            await Apply(world);
            var paks = Directory.GetFiles(world.Sandbox.GameFile(GameFolders.ManagedPaks), "*.pak", SearchOption.AllDirectories).ToDictionary(f => Path.GetFileName(f)!, File.ReadAllBytes);
            Assert.Equal(Pak("rifle"), paks["Rifle_P.pak"]);
            Assert.Equal(Pak("girl"), paks["Girl_110_P.pak"]);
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
        await ResetAsync(world);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        await world.EnableAsync([.. world.State.Mods.Select(m => m.Mod)]);
        await Apply(world);
        Assert.All(world.State.Mods, m => Assert.True(m.Applied, $"{m.Mod.Name}: {m.Blocked}"));
        var paks = Directory.GetFiles(world.Sandbox.GameFile(GameFolders.ManagedPaks), "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal);
        Assert.Equal(["Main_P.pak", "Voice_EN_P.pak", "Voice_JP_P.pak", "Voice_Old_P.pak"], paks);
        Assert.False(InGame(world, Mods + "Extra/Scripts/main.lua") || InGame(world, GameFolders.Binaries + "/version.dll"));
        Assert.Equal(Pak("data"), File.ReadAllBytes(world.Sandbox.GameFile(Mods + "Tool/Backups/Data.pak")));
        Assert.Equal(Pak("data off"), File.ReadAllBytes(world.Sandbox.GameFile(Mods + "Tool/Backups/Data.pak.disabled")));
        // The files that do nothing are in the library all the same.
        var library = Directory.GetFiles(Path.Combine(world.State.LibraryRoot, "mods"), "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!).ToList();
        foreach (var name in new[] { "version.dll", "Test_WorldGen_1.sav" }) Assert.Contains(name, library);
    }

    [Fact(DisplayName = "坏了的话：装不回去的 pak 说成已经接管，或者停用的 pak 和它的配套文件被拆散")]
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
        Assert.Equal(2, world.State.Mods.Count);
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

    [Fact(DisplayName = "坏了的话：游戏开着的时候也接管")]
    public async Task Not_while_the_game_runs()
    {
        await using var world = await StartAsync("running", w => Put(w, Paks + "Rifle_P.pak", Pak("rifle")), loader: false);
        var plan = await PlanAsync(world);
        world.App.Locator.GameRunning = true;
        Assert.Contains("游戏正在运行", Assert.Single((await TakeAsync(world, Each(plan))).Failed));
        Assert.Empty(world.State.Mods);
        Assert.Empty(world.Snapshot().DifferencesFrom(world.Baseline, compareTimes: true));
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
