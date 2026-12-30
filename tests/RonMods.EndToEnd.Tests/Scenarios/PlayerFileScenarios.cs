namespace RonMods.EndToEnd.Tests;

/// <summary>What the player and the mods write into script folders, through everything that takes the folders out and back.</summary>
public sealed class PlayerFileScenarios(ITestOutputHelper output)
{
    private const string Folder = "TacMenu";

    /// <summary>A mixed mod is installed with UE4SS, and has settings, changed code and files written while the game ran.</summary>
    internal static async Task<ModPackage> SetUpAsync(World world, Ue4ssLayout layout = Ue4ssLayout.New, bool loader = true)
    {
        if (loader) await world.ImportAsync(ScriptArchives.Small(layout));
        var mod = await world.ImportAsync("mixed");
        await world.EnableAsync(mod, await world.ImportAsync("gunsounds-a"));
        await world.ApplyAsync();
        EditAll(world);
        var before = world.Snapshot();
        await world.Manager.RefreshAsync(World.Ct);
        Assert.False(world.State.Preview.NeedsApply, "Changes of the player are shown as something to repair. " + world.DescribeSteps(world.State.Preview));
        Assert.Empty(world.State.Preview.Drifted);
        Assert.True(world.Row(mod).Applied);
        await world.ApplyAsync();
        world.AssertUnchangedSince(before, "applying again although nothing is to be done");
        return mod;
    }

    [Theory(DisplayName = "坏了的话：压缩包里直接是 Scripts 的脚本 mod 装不上，或者升级后还在用改过的旧设置")]
    [InlineData("")]
    [InlineData("force_arrest")]
    public async Task Script_packed_without_its_folder(string firstPackedIn)
    {
        await using var world = await World.CreateAsync(scenario: $"no-folder-{firstPackedIn}");
        ModArchive Version(int n, string inside)
        {
            var pack = new ModArchiveCatalog.Builder($"arrest-{n}", n);
            var at = inside.Length == 0 ? "" : inside + "/";
            byte[] Text(string path) => pack.Script(path).Data;
            return new($"arrest-{n}", $"Force Arrest Mod 9898 V{n} 2026-12-2{n}T16-09Z ludXAjz3{n}.zip", "",
                [.. new[] { "enabled.txt", "Scripts/config.lua", "Scripts/main.lua" }.Select(p => new ArchiveEntry(at + p, Text(p), FileKind.Ue4ssMod, Place.GameFile))]);
        }
        async Task<ModPackage> Drop(ModArchive archive)
        {
            var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
            FileTools.Write(path, archive.ToZip());
            await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
            Assert.DoesNotContain(session.Analysis.Issues, i => i.Severity == IssueSeverity.Blocking);
            return await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), session.ExistingMod?.Id, null, World.Ct), "CommitImportAsync");
        }
        var folder = firstPackedIn.Length > 0 ? firstPackedIn : "Force Arrest Mod";
        string InGame(string path) => world.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{folder}/{path}");

        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await Drop(Version(6, firstPackedIn));
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        Assert.True(world.Row(mod).Applied);
        Assert.Equal([folder], world.Row(mod).Mod.Ue4ss!.Folders);
        Assert.Equal(["Scripts/config.lua", "Scripts/main.lua", "enabled.txt"], Directory.GetFiles(InGame(""), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(InGame(""), f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        world.Edits.Write(folder, "Scripts/config.lua");

        var next = Version(7, "");
        Assert.Equal(mod.Id, (await Drop(next)).Id);
        world.Edits.Updated([folder]);
        await world.ApplyAsync();
        Assert.Equal([folder], world.Row(mod).Mod.Ue4ss!.Folders);
        Assert.Equal(next.Entries.Single(e => e.Path == "Scripts/config.lua").Data, File.ReadAllBytes(InGame("Scripts/config.lua")));
        Assert.Equal(next.Entries.Single(e => e.Path == "Scripts/main.lua").Data, File.ReadAllBytes(InGame("Scripts/main.lua")));
        await world.RestoreAsync();
    }

    internal static void EditAll(World world)
    {
        foreach (var path in new[] { "Scripts/config.lua", "Scripts/main.lua", "TacMenu.ini", "state.txt", "Logs/run 1.log", "Scripts/generated.lua" }) world.Edits.Write(Folder, path);
        if (world.Edits.Installed.Loader is null) return;
        world.Edits.Write(ScriptPlan.LoaderFolder, "UE4SS-settings.ini");
        var root = Ue4ssPaths.Root(world.Edits.Installed.Layout!.Value);
        FileTools.Write(world.Sandbox.GameFile($"{root}/UE4SS.log"), "log"u8.ToArray());
        FileTools.Write(world.Sandbox.GameFile($"{root}/cache/a/b.bin"), "cache"u8.ToArray());
    }

    public static TheoryData<string, Ue4ssLayout> Ways
    {
        get
        {
            var data = new TheoryData<string, Ue4ssLayout>();
            foreach (var way in new[] { "disable", "update", "restore", "full-reset", "profile", "group", "remove", "restart", "loader-gone" })
                foreach (var layout in Enum.GetValues<Ue4ssLayout>()) data.Add(way, layout);
            return data;
        }
    }

    [Theory(DisplayName = "坏了的话：玩家改过的脚本设置，或 mod 运行时生成的文件，在停用、更新、还原、换方案之后没了")]
    [MemberData(nameof(Ways))]
    public async Task Player_files_come_back(string way, Ue4ssLayout layout)
    {
        await using var world = await World.CreateAsync(scenario: $"player-{way}-{layout}");
        var mod = await SetUpAsync(world, layout);
        var first = world.State.ActiveProfile.Id;
        // UE4SS's own logs stay out when it comes back.
        static TreeSnapshot WithoutLogs(TreeSnapshot tree) => tree.Where(k => !k.Contains("/UE4SS.log", StringComparison.Ordinal) && !k.Contains("/cache", StringComparison.Ordinal));
        var installed = WithoutLogs(world.Snapshot());
        void SameAsBefore()
        {
            var differences = WithoutLogs(world.Snapshot()).DifferencesFrom(installed);
            Assert.True(differences.Count == 0, "The mod came back differently:" + Environment.NewLine + TreeSnapshot.Format(differences));
        }
        switch (way)
        {
            case "disable":
                await world.DisableAsync(mod);
                Assert.Contains(world.State.Preview.PlayerFiles, p => p is { Action: PlayerFileAction.Store, Path: "Scripts/config.lua" });
                await world.ApplyAsync();
                Assert.Equal(6, world.State.StoredPlayerFiles.Single(s => s.Folder == Folder).Files.Count);
                await world.EnableAsync(mod);
                await world.ApplyAsync();
                SameAsBefore();
                Assert.Empty(world.State.StoredPlayerFiles);
                break;
            case "update":
                await world.ImportAsync("mixed-v2", replaceExisting: true);
                await world.ApplyAsync();
                Assert.Contains(world.State.Notices, n => n.Contains("已经删掉") && n.Contains("config.lua"));
                Assert.Contains(world.State.Notices, n => n.Contains("main.lua"));
                // Again: the outdated file of the same day is already there.
                world.Edits.Write(Folder, "Scripts/main.lua");
                var v2 = world.Sandbox.Archive("mixed-v2");
                var newMain = new ModArchiveCatalog.Builder("mixed-v2b", 1).Script(v2.Entry("Scripts/main.lua").Path);
                await world.ImportAsync(v2 with { Entries = [newMain, .. v2.Entries.Where(e => e.Path != newMain.Path)] }, replaceExisting: true);
                await world.ApplyAsync();
                Assert.Equal(2, world.Edits.All.Count(f => f is { Path: "Scripts/main.lua", Where: Whereabouts.Outdated }));
                break;
            case "restore":
                await world.RestoreAsync();
                await world.RestartAppAsync();
                await world.BackToModsAsync();
                await world.ApplyAsync();
                SameAsBefore();
                break;
            case "full-reset":
                var plan = await world.Manager.PlanFullResetAsync(World.Ct);
                Assert.True(plan.ExtraFiles.Count == 0, "Files of our mods are listed as somebody else's: " + string.Join(", ", plan.ExtraFiles));
                await world.Manager.FullResetAsync([], null, World.Ct);
                world.Edits.Settle(ScriptPlan.Nothing);
                world.AssertPristine("a full reset");
                world.AssertEditsKept("a full reset");
                await world.Manager.SwitchProfileAsync(first);
                await world.ApplyAsync();
                SameAsBefore();
                break;
            case "profile":
                var other = await world.Manager.CreateProfileAsync("只听枪声", copyCurrent: true);
                await world.Manager.SwitchProfileAsync(other.Id);
                await world.DisableAsync(mod);
                await world.ApplyAsync();
                await world.Manager.SwitchProfileAsync(first);
                await world.ApplyAsync();
                SameAsBefore();
                break;
            case "group":
                var group = await world.Manager.CreateGroupAsync("脚本", [mod.Id]);
                await world.Manager.SetGroupEnabledAsync(group.Id, false);
                await world.ApplyAsync();
                await world.Manager.SetGroupEnabledAsync(group.Id, true);
                await world.ApplyAsync();
                SameAsBefore();
                break;
            case "remove":
                await world.RemoveAsync(mod);
                await world.ApplyAsync();
                await world.EnableAsync(await world.ImportAsync("mixed"));
                await world.ApplyAsync();
                break;
            case "restart":
                await world.RestartAppAsync();
                Assert.False(world.State.Preview.NeedsApply);
                SameAsBefore();
                break;
            case "loader-gone":
                await world.Manager.RemoveUe4ssAsync();
                await world.ApplyAsync();
                await world.ImportAsync(ScriptArchives.Small(layout));
                await world.ApplyAsync();
                SameAsBefore();
                break;
        }
        output.WriteLine($"{way}: {string.Join("; ", world.Edits.All.Select(f => $"{f.Folder}/{f.Path} {f.Where}"))}; notices [{string.Join(" | ", world.State.Notices)}]");
        EditAll(world);
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Theory(DisplayName = "坏了的话：新版本带来一个脚本文件夹里已经有的文件（旧版运行时生成的，或中间版本去掉过的设置），更新并应用后整个 mod 反而从游戏里消失")]
    [InlineData("written by the mod")]
    [InlineData("settings of an older version")]
    public async Task An_update_brings_a_file_that_is_already_there(string which)
    {
        await using var world = await World.CreateAsync(scenario: "update-brings-" + which.Length);
        await SetUpAsync(world);
        var v2 = world.Sandbox.Archive("mixed-v2");
        ModPackage updated;
        if (which == "written by the mod")
            updated = await world.ImportAsync(v2 with { Entries = [.. v2.Entries, new ModArchiveCatalog.Builder("mixed-v3", 1).Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/TacMenu/state.txt")] }, replaceExisting: true);
        else
        {
            // Version 2 has no TacMenu.ini, so the changed one stays in the folder; version 1 brings the file again.
            await world.ImportAsync("mixed-v2", replaceExisting: true);
            await world.ApplyAsync();
            updated = await world.ImportAsync("mixed", replaceExisting: true);
        }
        output.WriteLine($"after the import: {world.Row(updated).Blocked}; {world.DescribeSteps(world.State.Preview)}");
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        output.WriteLine($"after apply: {world.Row(updated).Blocked}; {world.DescribeSteps(world.State.Preview)}");
        Assert.True(File.Exists(world.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{Folder}/Scripts/main.lua")), "The updated mod is enabled and was applied, but it is not in the game.");
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：改过脚本设置、又有更新没应用时，刚导入的另一个 mod 删不掉，提示说文件没有安装记录")]
    public async Task A_mod_can_be_deleted_while_an_update_is_pending()
    {
        await using var world = await World.CreateAsync();
        await SetUpAsync(world);
        await world.ImportAsync("mixed-v2", replaceExisting: true);
        var second = await world.ImportAsync("flashlight");
        await world.EnableAsync(second);
        var before = world.Snapshot();
        await world.RemoveAsync(second);
        world.AssertUnchangedSince(before, "deleting a mod that was never installed");
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：换了 UE4SS 版本后脚本 mod 留在旧目录里不生效，或玩家的设置没跟过来")]
    [InlineData(true, "3.0.1", "4.0.0")]
    [InlineData(false, "4.0.0", "3.0.1")]
    public async Task Another_version_of_UE4SS_takes_the_mods_along(bool installedMeanwhile, string from, string to)
    {
        await using var world = await World.CreateAsync(scenario: "version-" + to);
        await world.ImportAsync(ScriptArchives.Official(from));
        Assert.Equal(from, world.State.Ue4ss.Loader?.Version);
        var mod = await SetUpAsync(world, loader: false);
        if (!installedMeanwhile)
        {
            await world.DisableAsync(mod);
            await world.ApplyAsync();
        }
        var download = Path.Combine(world.Sandbox.Root, "MoreDownloads", ScriptArchives.Official(to).FileName);
        FileTools.Write(download, ScriptArchives.Official(to).ToZip());
        await using (var session = await world.Manager.BeginImportAsync([download], World.Ct))
        {
            Assert.True(session.Analysis.IsLoaderOnly);
            Assert.Equal(from, session.CurrentLoader?.Version);
        }
        await world.ImportAsync(ScriptArchives.Official(to));
        Assert.Equal(to, world.State.Ue4ss.Loader?.Version);
        if (!installedMeanwhile) await world.EnableAsync(mod);
        await world.ApplyAsync();
        Assert.Equal((Ue4ssOwner.Managed, to), (world.State.Ue4ss.Game.Owner, world.State.Ue4ss.Game.Version));
        Assert.Equal(Whereabouts.InGame, world.Edits.All.Single(f => f.Path == "Scripts/config.lua").Where);
        Assert.Equal(Whereabouts.Outdated, world.Edits.All.Single(f => f.Path == "UE4SS-settings.ini").Where);
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：两个 mod 用同名脚本文件夹时，两份代码混在一起，或玩家的设置丢了")]
    public async Task Two_mods_with_the_same_script_folder()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var a = await world.ImportAsync("scripts");
        var b = await world.ImportAsync("scripts-rival");
        await world.EnableAsync(a, b);
        foreach (var (first, last) in new[] { (a, b), (b, a), (a, b) })
        {
            await world.OrderLastAsync(first, last);
            await world.ApplyAsync();
            var conflict = Assert.Single(world.State.Conflicts.Conflicts);
            Assert.Equal((ConflictKind.NotTogether, last.Id), (conflict.Kind, conflict.Participants[^1].ModId));
            Assert.True(world.Row(last).Applied);
            var block = world.Row(first).Blocked!;
            Assert.True(block.Reason == BlockReason.Conflict && block.Message.Contains(last.Name, StringComparison.Ordinal) && block.Message.Contains("脚本文件夹 WeaponsFree", StringComparison.Ordinal), block.Message);
            Assert.Contains(last.Name, world.Row(first).OverriddenBy);
            foreach (var path in new[] { "Scripts/config.lua", "Scripts/main.lua", "state.txt" }) world.Edits.Write("WeaponsFree", path);
        }
        // Code changed for one of the two is never put into the other. That of the last one came back with its mod.
        Assert.Equal(1, world.Edits.All.Count(f => f.Where == Whereabouts.Outdated));
        await world.RemoveAsync(b);
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：mod 生成的文件恰好和保管处自己用的名字一样，收起来再放回时丢了或被盖掉")]
    public async Task Files_named_like_the_ones_of_the_store()
    {
        await using var world = await World.CreateAsync();
        var mod = await SetUpAsync(world);
        string[] names = ["index.json", "_旧版/2026-12-23/Scripts/main.lua", "_日志/a.log", "_原名/index.json", "Scripts/带空格 的.txt", ".hidden"];
        var bytes = names.ToDictionary(n => n, n => Content.Bytes(n, "odd " + n, 5));
        foreach (var (name, content) in bytes) FileTools.Write(world.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{Folder}/{name}"), content);
        var installed = world.Snapshot();
        for (var round = 0; round < 2; round++)
        {
            await world.DisableAsync(mod);
            await world.ApplyAsync();
            foreach (var (name, content) in bytes) Assert.True(world.Edits.Everywhere().WithContent(content).Count() == 1, $"{name} exists {world.Edits.Everywhere().WithContent(content).Count()} times.");
            await world.EnableAsync(mod);
            // The odd files are compared below; the oracle would take the lua file for a stray one.
            await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
            world.Edits.Settle(ScriptPlan.Of(world.State, world.Baseline));
            var differences = world.Snapshot().DifferencesFrom(installed).Where(d => !d.Contains("UE4SS.log") && !d.Contains("/cache")).ToList();
            Assert.True(differences.Count == 0, TreeSnapshot.Format(differences));
        }
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：脚本文件夹只差大小写、共用库同名、LogicMods 同名的两个 mod 互相覆盖出半新半旧的文件")]
    public async Task Names_that_two_mods_share()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        ModArchive Make(string key, string folder)
        {
            var b = new ModArchiveCatalog.Builder(key, 1);
            return new(key, $"Share {key}-{(key == "a" ? 9101 : 9102)}-1-0-1790000000.zip", "", [
                b.Script($"ue4ss/Mods/{folder}/Scripts/main.lua"), b.Script($"ue4ss/Mods/{folder}/Scripts/only_{key}.lua"), b.Script($"ue4ss/Mods/{folder}/enabled.txt"),
                b.Script("ue4ss/Mods/shared/CommonLib/lib.lua"), b.Script($"ue4ss/Mods/shared/CommonLib/{key}.lua"),
                b.LogicMod("LogicMods/Common.pak", ["ReadyOrNot/Content/Mods/Common/ModActor.uasset"]),
            ]);
        }
        var archives = new[] { Make("a", "SameName"), Make("b", "samename") };
        ModPackage[] mods = [await world.ImportAsync(archives[0]), await world.ImportAsync(archives[1])];
        await world.EnableAsync(mods);
        foreach (var last in new[] { 1, 0, 1 })
        {
            await world.OrderLastAsync(mods[1 - last], mods[last]);
            await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
            Assert.False(world.State.Preview.NeedsApply, world.DescribeSteps(world.State.Preview));
            var tree = world.Snapshot();
            foreach (var entry in archives[last].Entries) Assert.True(tree.Find("game/" + entry.Target)?.SameBytes(entry.Data) == true, $"{entry.Target} should be from the later mod but is {tree.Find("game/" + entry.Target)}");
            var other = archives[1 - last].Entries.Single(e => e.Path.Contains("only_"));
            Assert.Null(tree.Find("game/" + other.Target));
        }
        await world.DisableAsync(mods[1]);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        foreach (var entry in archives[0].Entries) Assert.True(world.Snapshot().Find("game/" + entry.Target)?.SameBytes(entry.Data) == true, entry.Target + " of the mod that is left");
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        world.AssertPristine("restore");
    }

    [Fact(DisplayName = "坏了的话：Steam 把游戏搬了家，改过设置的脚本 mod 就认不出来，玩家的文件丢在原处")]
    public async Task The_game_moves_with_changed_scripts()
    {
        await using var world = await World.CreateAsync();
        await SetUpAsync(world);
        await world.CloseAppAsync();
        world.Sandbox.SteamMovesTheGameTo("SteamLibrary D");
        world.SteamKnows = [world.Sandbox.GameRoot];
        await world.OpenAppAsync();
        Assert.True(TestRun.SamePath(world.State.Game?.RootPath, world.Sandbox.GameRoot));
        Assert.False(world.State.Preview.NeedsApply);
        world.AssertApplied("the game was moved");
        world.AssertEditsKept("moving the game");
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：mod 库所在的盘没接上或库不见了，还原时玩家改过的脚本设置跟着没了")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_without_the_library_keeps_player_files(bool driveMissing)
    {
        await using var world = await World.CreateAsync(scenario: "no-library-" + driveMissing);
        await SetUpAsync(world);
        await world.CloseAppAsync();
        var library = world.Sandbox.LibraryRoot;
        Directory.Move(library, library + "-elsewhere");
        // Like a missing drive letter: nothing can be read or created there.
        if (driveMissing) File.WriteAllText(library, "");
        await world.OpenAppAsync();
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        world.Edits.Settle(ScriptPlan.Nothing);
        world.AssertEditsKept("restoring without the library");
        var left = world.Snapshot().DifferencesFrom(world.Baseline).Where(d => !d.Contains("/Weapons.bank")).ToList();
        Assert.True(left.Count == 0, "Left in the game:" + Environment.NewLine + TreeSnapshot.Format(left));
        if (!driveMissing) return;
        await world.CloseAppAsync();
        File.Delete(library);
        Directory.Move(library + "-elsewhere", library);
        await world.StartAppAsync();
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：安装记录丢了之后，玩家改过的脚本文件被当成垃圾删掉，或脚本留在游戏里")]
    [InlineData("restore", true)]
    [InlineData("apply", true)]
    [InlineData("restore", false)]
    public async Task Lost_records_never_cost_a_player_file(string then, bool edited)
    {
        await using var world = await World.CreateAsync(scenario: $"lost-{then}-{edited}");
        ModPackage mod;
        if (edited) mod = await SetUpAsync(world);
        else
        {
            await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
            mod = await world.ImportAsync("mixed");
            await world.EnableAsync(mod);
            await world.ApplyAsync();
        }
        await world.CloseAppAsync();
        foreach (var file in Directory.GetFiles(Path.Combine(world.Sandbox.DataRoot, "deploy"), "manifest.json*", SearchOption.AllDirectories)) File.Delete(file);
        await world.StartAppAsync();
        output.WriteLine($"after the start: {world.Row(mod).Blocked}; {world.State.Ue4ss.Game}; {world.WhatThePlayerSees()}");
        if (then == "apply") await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        var problems = world.Edits.Problems(onlyOnce: true);
        Assert.True(problems.Count == 0, TreeSnapshot.Format(problems) + Environment.NewLine + world.WhatThePlayerSees());
        var plan = await world.Manager.PlanFullResetAsync(World.Ct);
        output.WriteLine("foreign: " + string.Join(", ", plan.ExtraFiles));
        await world.Manager.FullResetAsync(plan.ExtraFiles, null, World.Ct);
        // Nobody knows any more that a mod of ours has brought these scripts. They are listed like all the others, and then they are gone.
        if (edited) Assert.Contains(plan.ExtraFiles, f => f.EndsWith("TacMenu/state.txt", StringComparison.Ordinal));
        // Without records nobody knows which bank was the original one; Steam repairs that.
        // Nor who made these two folders; empty, they change nothing in the game.
        string[] empty = [$"extra folder: game/{GameFolders.ManagedPaks}", $"extra folder: game/{GameFolders.LogicMods}"];
        var left = world.Snapshot().DifferencesFrom(world.Baseline).Where(d => !d.Contains("/Weapons.bank") && !empty.Contains(d)).ToList();
        Assert.True(left.Count == 0, "Left in the game after a full reset:" + Environment.NewLine + TreeSnapshot.Format(left));
    }

    [Theory(DisplayName = "坏了的话：应用被取消时，玩家的脚本文件停在半路")]
    [InlineData("disable")]
    [InlineData("update")]
    [InlineData("layout")]
    public async Task A_cancelled_run_puts_player_files_back(string change)
    {
        await using var world = await World.CreateAsync(scenario: "cancelled-" + change);
        var mod = await SetUpAsync(world);
        if (change == "disable") await world.DisableAsync(mod);
        else if (change == "update") await world.ImportAsync("mixed-v2", replaceExisting: true);
        else await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.Old));
        var before = world.Snapshot();
        var cancelled = 0;
        for (var at = 1; at <= 40; at += 3)
        {
            using var cancel = new CancellationTokenSource();
            var reports = 0;
            try
            {
                await World.Within(world.Manager.ApplyAsync(new Immediate(() => { if (++reports == at) cancel.Cancel(); }), cancel.Token), "ApplyAsync");
                break;
            }
            catch (Exception e) when (e is OperationCanceledException or ManagerException)
            {
                cancelled++;
                world.AssertUnchangedSince(before, $"a run cancelled at report {at}");
                world.AssertEditsKept($"a run cancelled at report {at}");
            }
        }
        output.WriteLine($"{cancelled} runs cancelled");
        Assert.True(cancelled > 0);
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    private sealed class Immediate(Action action) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => action();
    }

    [Fact(DisplayName = "坏了的话：玩家删掉脚本文件夹里的文件或移走整个文件夹，应用后补不回来")]
    public async Task Deleted_script_files_are_put_back()
    {
        await using var world = await World.CreateAsync();
        await SetUpAsync(world);
        foreach (var path in new[] { "Scripts/config.lua", "enabled.txt", "state.txt" }) world.Edits.Delete(Folder, path);
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Equal(2, world.State.Preview.Drifted.Count(d => d.Kind == DriftKind.Missing));
        await world.ApplyAsync();

        // The whole folder: the player's files go with it, the mod's own files come back.
        foreach (var file in world.Edits.All.Where(f => f.Folder == Folder).ToList()) world.Edits.Delete(Folder, file.Path);
        Directory.Move(world.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{Folder}"), Path.Combine(world.Sandbox.Root, "recycle-bin"));
        await world.Manager.RefreshAsync(World.Ct);
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    public enum Before { Nothing, Another, Same, SameChanged }

    [Theory(DisplayName = "坏了的话：移除 mod 后改过的设置还留着，或者删掉了玩家原来就放在游戏里的文件")]
    [InlineData(Before.Nothing)]
    [InlineData(Before.Another)]
    [InlineData(Before.Same)]
    [InlineData(Before.SameChanged)]
    [InlineData(Before.SameChanged, true)]
    public async Task Removing_takes_the_settings_along(Before before, bool switchedOffFirst = false)
    {
        await using var world = await World.CreateAsync(scenario: $"remove-{before}-{switchedOffFirst}");
        static byte[] Text(string text) => System.Text.Encoding.UTF8.GetBytes(text);
        static ArchiveEntry Entry(string path, string text) => new(path, Text(text), FileKind.Ue4ssMod, Place.GameFile);
        var archive = new ModArchive("regen", "Regen-9528-1-0-1797480690.zip", "", [Entry("Regen/Scripts/main.lua", "print(1)"), Entry("Regen/enabled.txt", ""), Entry("Regen/settings.txt", "speed=1")]);
        var folder = world.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/Regen");
        var settings = Path.Combine(folder, "settings.txt");
        string[] Everywhere(string text) => [.. Directory.EnumerateFiles(world.Outer, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".lock", StringComparison.Ordinal) && File.ReadAllBytes(f).AsSpan().SequenceEqual(Text(text)))];
        if (before != Before.Nothing)
        {
            FileTools.Write(settings, Text(before == Before.Another ? "speed=77, by hand" : "speed=1"));
            FileTools.Write(Path.Combine(folder, "mine.txt"), Text("my own notes"));
        }

        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var download = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(download, archive.ToZip());
        await using (var session = await World.Within(world.Manager.BeginImportAsync([download], World.Ct), "BeginImportAsync"))
            await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), null, null, World.Ct), "CommitImportAsync");
        var mod = world.State.Mods.Single(m => m.Mod.Ue4ss?.Folders.Contains("Regen") == true).Mod;
        async Task Switch(bool on)
        {
            await world.Manager.SetEnabledAsync([mod.Id], on);
            await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        }
        await Switch(true);
        // Whatever the player has there makes room, with a backup.
        Assert.True(world.Row(mod) is { Applied: true, Blocked: null });
        var changed = before is Before.Nothing or Before.SameChanged;
        if (changed) File.WriteAllBytes(settings, Text("speed=9, changed"));
        FileTools.Write(Path.Combine(folder, "made.txt"), Text("made by the mod"));
        if (switchedOffFirst)
        {
            // What was there before is still known after a round trip through the store.
            await Switch(false);
            await Switch(true);
            Assert.Equal("speed=9, changed", File.ReadAllText(settings));
            await Switch(false);
        }

        var listed = (await world.Manager.ListChangedFilesAsync(mod.Id, World.Ct)).Select(f => f.Path).Order(StringComparer.Ordinal);
        Assert.Equal(before == Before.Nothing ? ["made.txt", "settings.txt"] : ["made.txt"], listed);
        await World.Within(world.Manager.RemoveModAsync(mod.Id, World.Ct), "RemoveModAsync");
        Assert.DoesNotContain(world.State.Mods, m => m.Mod.Id == mod.Id);
        Assert.Empty(Everywhere("made by the mod"));
        if (before == Before.Nothing)
        {
            Assert.False(Directory.Exists(folder));
            Assert.Empty(Everywhere("speed=9, changed"));
            Assert.DoesNotContain(world.State.StoredPlayerFiles, s => s.Folder == "Regen");
            // Nothing stayed, so nothing is said about it.
            Assert.DoesNotContain(world.State.Notices, n => n.Contains("Regen", StringComparison.Ordinal));
            return;
        }
        Assert.Equal("my own notes", File.ReadAllText(Path.Combine(folder, "mine.txt")));
        if (before == Before.Another) Assert.Equal("speed=77, by hand", File.ReadAllText(settings));
        // Moved out of the game, where it can be put back from.
        if (before == Before.Same) Assert.Contains(Everywhere("speed=1"), f => f.Contains("set-aside", StringComparison.Ordinal));
        if (before != Before.SameChanged) return;
        Assert.Contains("player-files", Assert.Single(Everywhere("speed=9, changed")), StringComparison.Ordinal);
        var kept = Assert.Single(world.State.StoredPlayerFiles, s => s.Folder == "Regen");
        Assert.Equal(["settings.txt"], kept.Files);
        Assert.Contains(world.State.Notices, n => n.Contains("之前就已经在游戏里", StringComparison.Ordinal) && n.Contains(kept.Location, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "坏了的话：清除一个 mod 的保管文件时，把别的 mod 的也清掉了")]
    public async Task Clearing_kept_files_clears_only_those()
    {
        await using var world = await World.CreateAsync();
        await SetUpAsync(world);
        var scripts = await world.ImportAsync("scripts");
        await world.EnableAsync(scripts);
        await world.ApplyAsync();
        world.Edits.Write("WeaponsFree", "Scripts/config.lua");
        await world.DisableAsync([.. world.State.Mods.Select(r => r.Mod)]);
        await world.ApplyAsync();
        TreeSnapshot Others() => world.SnapshotOwnData().Where(k => k.StartsWith(PlayerFiles.StoreOf("WeaponsFree"), StringComparison.Ordinal) || k.StartsWith(PlayerFiles.StoreOf(ScriptPlan.LoaderFolder), StringComparison.Ordinal));
        var others = Others();
        await world.Manager.DeletePlayerFilesAsync(Folder, World.Ct);
        Assert.DoesNotContain(world.State.StoredPlayerFiles, s => s.Folder == Folder);
        foreach (var file in world.Edits.All.Where(f => f.Folder == Folder)) Assert.Empty(world.Edits.Everywhere().WithContent(file.Bytes));
        Assert.Empty(Others().DifferencesFrom(others));
        world.AssertPristine("clearing kept files");
    }

    [Theory(DisplayName = "坏了的话：手动放的设置还给玩家以后，移除 mod 时又被当成 mod 的一起删掉")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Settings_given_back_to_the_player_do_not_leave_with_the_mod(bool byUpdate)
    {
        const string mine = "speed=77, by hand", settings = "Foo/settings.ini";
        await using var world = await World.CreateAsync(scenario: $"given-back-{byUpdate}");
        PartScenarios.Write(world, PartScenarios.Mods + settings, mine);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = byUpdate
            ? await PartScenarios.DropAsync(world, PartScenarios.Archive("Foo", 1, "1-0", ("Mods/Foo/Scripts/main.lua", "1"), ("Mods/" + settings, "speed=1")))
            : await PartScenarios.DropAsync(world, PartScenarios.Archive("Foo", 1, "1-0", ("Foo/V1/Mods/Foo/Scripts/main.lua", "1"), ("Foo/V1/Mods/" + settings, "speed=1"), ("Foo/V2/Mods/Foo/Scripts/main.lua", "2")), ["V1"]);
        await world.EnableAsync(mod);
        await PartScenarios.ApplyAsync(world);
        // The new version has no settings, so the player's come back while the script folder stays.
        if (byUpdate) await PartScenarios.DropAsync(world, PartScenarios.Archive("Foo", 1, "2-0", ("Mods/Foo/Scripts/main.lua", "2")));
        else await PartScenarios.PickAsync(world, mod, "V2");
        await PartScenarios.ApplyAsync(world);
        Assert.Equal(mine, PartScenarios.Read(world, PartScenarios.Mods + settings));
        await World.Within(world.Manager.RemoveModAsync(mod.Id, World.Ct), "RemoveModAsync");
        Assert.Equal(mine, PartScenarios.Read(world, PartScenarios.Mods + settings));
    }
}
