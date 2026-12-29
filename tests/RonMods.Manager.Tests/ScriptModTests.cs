using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class ScriptModTests : TestBase
{
    private const string New = GameFolders.Binaries + "/ue4ss/Mods/";
    private const string Old = GameFolders.Binaries + "/Mods/";
    private const string SwitchOn = "BPModLoaderMod/enabled.txt";

    internal static readonly (string, string)[] NewLoader =
        [("UE4SS/dwmapi.dll", "p"), ("UE4SS/ue4ss/UE4SS.dll", "d"), ("UE4SS/ue4ss/UE4SS-settings.ini", "s"), ("UE4SS/ue4ss/Mods/BPModLoaderMod/Scripts/main.lua", "b"), ("UE4SS/ue4ss/Mods/Keybinds/Scripts/main.lua", "k")];
    private static readonly (string, string)[] OldLoader = [("UE4SS/dwmapi.dll", "p3"), ("UE4SS/UE4SS.dll", "d3"), ("UE4SS/UE4SS-settings.ini", "s3")];

    private async Task ImportLoader((string, string)[] files)
    {
        await using var session = await M.BeginImportAsync([W.Archive("UE4SS_v4.0.0.zip", files)], Ct);
        Assert.Equal(IModStore.LoaderId, (await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct)).Id);
    }

    [Fact]
    public async Task Ue4ss_is_downloaded_on_request_kept_like_a_dropped_one_and_leaves_no_temporary_file()
    {
        var mod = Mixed();
        await Start();
        Assert.Null(W.DownloadFolder); // never by itself
        Assert.Equal(BlockReason.Ue4ssMissing, W.Row(mod).Blocked!.Reason);

        W.DownloadFailure = new ManagerException("现在连不上 GitHub。");
        await Assert.ThrowsAsync<ManagerException>(async () => await M.DownloadUe4ssAsync(await M.FindUe4ssAsync(Ct), null, Ct));
        Assert.Null(W.State.Ue4ss.Loader);
        Assert.False(Directory.Exists(W.DownloadFolder));

        W.DownloadFailure = null;
        Assert.Equal(IModStore.LoaderId, (await M.DownloadUe4ssAsync(await M.FindUe4ssAsync(Ct), null, Ct)).Id);
        Assert.False(Directory.Exists(W.DownloadFolder));
        Assert.Null(W.Row(mod).Blocked);
        await M.ApplyAsync(null, Ct);
        Assert.Contains(GameFolders.Binaries + "/dwmapi.dll", Installed());
    }

    [Fact]
    public async Task A_release_nobody_knows_is_kept_with_the_version_of_its_tag()
    {
        await Start();
        W.Latest = known => known with { Version = "4.1.0", FileName = "UE4SS_v4.1.0.zip", IsKnown = false };
        var release = await M.FindUe4ssAsync(Ct);
        Assert.Null(W.Fetched); // looking downloads nothing: the player is asked first
        Assert.Equal("4.1.0", (await M.DownloadUe4ssAsync(release, null, Ct)).Version);
        Assert.Equal((release, "4.1.0"), (W.Fetched, W.Store.Loader!.Version));
        Assert.Equal("UE4SS_v4.1.0.zip", W.State.Ue4ss.Loader!.Source.OriginalFileName);
    }

    [Fact]
    public async Task A_release_packed_in_a_new_way_does_not_become_a_mod()
    {
        await Start();
        W.Latest = known => known with { Version = "5.0.0", IsKnown = false };
        W.DownloadedUe4ss = [("a.pak", "X/a"), ("readme.txt", "new layout")];
        Assert.Contains("5.0.0", (await Assert.ThrowsAsync<ManagerException>(async () => await M.DownloadUe4ssAsync(await M.FindUe4ssAsync(Ct), null, Ct))).Message);
        Assert.Null(W.Store.Loader);
        Assert.Empty(W.State.Mods);
        Assert.False(Directory.Exists(W.DownloadFolder));
    }

    [Fact]
    public async Task Of_several_mods_with_settings_the_last_one_that_is_installed_wins()
    {
        ModPackage Tuned(string name, string settings) => W.Store.Seed(name, true, ($"Mods/{name}/Scripts/main.lua", name), ($"Mods/{name}/enabled.txt", ""), ("UE4SS/ue4ss/UE4SS.dll", "d"), ("UE4SS/ue4ss/UE4SS-settings.ini", settings));
        var (a, b, c) = (Tuned("A", "of a"), Tuned("B", "of b"), Tuned("C", "of c"));
        var pak = W.Store.Seed("Pak", true, ("p.pak", "X/p"), ("UE4SS/ue4ss/UE4SS.dll", "d"), ("UE4SS/ue4ss/UE4SS-settings.ini", "of pak"));
        await Start();
        await M.CatchUpAsync(Ct);
        await ImportLoader(NewLoader);
        string Used() => W.Engine.Installed[Ue4ssSettings.Target(Ue4ssLayout.New)].Content;
        async Task ApplyAll() { await M.ApplyAsync(null, Ct); Assert.All(W.State.Mods.Where(r => r.Enabled && r.Blocked is null), r => Assert.True(r.Applied)); }

        // Also one that needs no UE4SS itself: it brings settings, and UE4SS is there.
        await ApplyAll();
        Assert.Equal("of pak", Used());
        await M.SetEnabledAsync([pak.Id], false);
        await ApplyAll();
        Assert.Equal("of c", Used());
        Assert.Equal(("C", Ue4ssSettingsUse.Covered), (W.Row(a).Ue4ssSettings!.Winner, W.Row(a).Ue4ssSettings!.Use));
        // C cannot be installed, so its settings do not count either.
        File.Delete(W.Store.GetSourcePath(c, c.Files[0]));
        await M.RefreshAsync(Ct);
        Assert.NotNull(W.Row(c).Blocked);
        Assert.Null(W.Row(c).Ue4ssSettings);
        await ApplyAll();
        Assert.Equal("of b", Used());
        await M.SetOrderAsync([b.Id, a.Id, c.Id, pak.Id]);
        Assert.True(W.State.Preview.NeedsApply);
        await ApplyAll();
        Assert.Equal("of a", Used());
        await M.SetEnabledAsync([a.Id, b.Id, c.Id], false);
        await M.SetEnabledAsync([pak.Id], true);
        await ApplyAll();
        // Nothing needs UE4SS, so there are no settings to put anywhere.
        Assert.False(W.Engine.Installed.ContainsKey(Ue4ssSettings.Target(Ue4ssLayout.New)));
        Assert.Equal(Ue4ssSettingsUse.NoUe4ss, W.Row(pak).Ue4ssSettings!.Use);
    }

    private ModPackage Mixed(string name = "Mixed", string folder = "Foo", bool enabled = true) =>
        W.Store.Seed(name, enabled, ("a.pak", "X/" + name), ($"Mods/{folder}/Scripts/main.lua", "code " + name), ($"Mods/{folder}/enabled.txt", ""));

    private string[] Installed(ModPackage? mod = null) => W.Engine.Installed.Where(i => mod is null || i.Value.Id == mod.Id).Select(i => i.Key.RelativePath).Order(StringComparer.Ordinal).ToArray();

    private void InGame(string relative, string content)
    {
        var path = Path.Combine(W.Game.RootPath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static Ue4ssState ByHand(Ue4ssLayout layout, BpModLoaderState bp = BpModLoaderState.On) => new(Ue4ssOwner.ByHand, layout, "3.0.1", Ue4ssProblem.None) { BpModLoader = bp };

    private void Blocked(ModPackage mod, BlockReason reason)
    {
        var row = W.Row(mod);
        Assert.True(row.Enabled);
        Assert.False(row.Applied);
        Assert.Equal(reason, row.Blocked?.Reason);
        Assert.Contains("整个 mod 都没有装进游戏", row.Blocked!.Message);
    }

    [Fact]
    public async Task Without_UE4SS_nothing_of_a_mixed_mod_is_installed_and_others_are()
    {
        var mixed = Mixed();
        var plain = W.Store.Seed("Plain", true, ("p.pak", "X/p"));
        await Start();
        Blocked(mixed, BlockReason.Ue4ssMissing);
        Assert.Equal(1, W.State.PendingChanges);
        Assert.Equal(1, W.State.Ue4ss.NeededBy);
        Assert.DoesNotContain(W.Detector.LastPaks, p => p.ModId == mixed.Id);

        await M.ApplyAndLaunchAsync(null, Ct);
        Assert.Equal(1, W.Locator.Launched);
        Assert.Equal([PakTarget(1, plain, "p.pak")], Installed());
        Assert.True(W.Row(plain).Applied);
        Assert.Equal(0, W.State.PendingChanges);
        Blocked(mixed, BlockReason.Ue4ssMissing);
    }

    [Fact]
    public async Task UE4SS_comes_and_goes_with_the_mods_that_need_it()
    {
        var one = Mixed("One", "Foo");
        var two = Mixed("Two", "Bar");
        await Start();
        await ImportLoader(NewLoader);
        Assert.Null(W.Row(one).Blocked);
        Assert.All(W.State.Preview.Steps, s => Assert.NotNull(s.ModId));
        Assert.Contains(W.State.Preview.Steps, s => s.ModId == IModStore.LoaderId && s.ModName == "UE4SS");
        await Apply();
        Assert.Equal(3, Installed(one).Length);
        Assert.Contains(New + "Foo/Scripts/main.lua", Installed(one));
        Assert.Contains(Ue4ssPaths.Proxy, Installed());
        Assert.Contains(New + "mods.txt", Installed());
        Assert.Equal(0, W.State.PendingChanges);
        Assert.True(W.Row(one).Applied && W.Row(two).Applied);

        await M.SetEnabledAsync([one.Id], false);
        await Apply();
        Assert.Contains(Ue4ssPaths.Proxy, Installed());
        await M.SetEnabledAsync([two.Id], false);
        await Apply();
        Assert.Empty(Installed());
    }

    [Fact]
    public async Task Removing_UE4SS_from_the_library_takes_the_mod_out_with_the_next_apply()
    {
        var mod = Mixed();
        await Start();
        await ImportLoader(NewLoader);
        await Apply();
        await M.RemoveUe4ssAsync();
        Assert.Null(W.State.Ue4ss.Loader);
        Blocked(mod, BlockReason.Ue4ssMissing);
        Assert.True(W.State.PendingChanges > 0);
        await Apply();
        Assert.Empty(Installed());
    }

    [Fact]
    public async Task Another_version_moves_the_scripts_to_its_layout()
    {
        var mod = Mixed();
        await Start();
        await ImportLoader(OldLoader);
        await Apply();
        Assert.Contains(Old + "Foo/Scripts/main.lua", Installed(mod));
        await ImportLoader(NewLoader);
        await Apply();
        Assert.Contains(New + "Foo/Scripts/main.lua", Installed(mod));
        Assert.DoesNotContain(Installed(), p => p.StartsWith(Old));
        Assert.Equal(0, W.State.PendingChanges);
    }

    [Fact]
    public async Task The_vanilla_profile_and_plain_mods_bring_no_UE4SS()
    {
        W.Store.Seed("Plain", true, ("p.pak", "X/p"));
        Mixed();
        await Start();
        await ImportLoader(NewLoader);
        await Apply();
        await M.RestoreAllAsync(null, Ct);
        Assert.Equal("原版", W.State.ActiveProfile.Name);
        Assert.Equal(0, W.State.PendingChanges);
    }

    [Theory]
    [InlineData(Ue4ssLayout.New, New)]
    [InlineData(Ue4ssLayout.Old, Old)]
    public async Task One_put_in_by_hand_is_used_and_not_touched(Ue4ssLayout layout, string mods)
    {
        W.Inspector.ByOthers = ByHand(layout);
        var mod = Mixed();
        await Start();
        await ImportLoader(NewLoader);
        await Apply();
        Assert.Equal([mods + "Foo/Scripts/main.lua", mods + "Foo/enabled.txt", PakTarget(1, mod, "a.pak")], Installed().Order(StringComparer.Ordinal).ToArray());
        Assert.True(W.Row(mod).Applied);
    }

    [Fact]
    public async Task BPModLoaderMod_that_is_off_is_switched_on_with_one_file_that_stays_while_needed()
    {
        W.Inspector.ByOthers = ByHand(Ue4ssLayout.Old, BpModLoaderState.Off);
        var mod = W.Store.Seed("Logic", true, ("LogicMods/L.pak", "X/l"));
        await Start();
        await Apply();
        string[] both = [Old + SwitchOn, GameFolders.LogicMods + "/L.pak"];
        Assert.Equal(both, Installed());
        // It counts as on now, because of our file. A second apply must not take that away.
        Assert.Equal(0, W.State.PendingChanges);
        await Apply();
        Assert.Equal(both, Installed());
        await M.SetEnabledAsync([mod.Id], false);
        await Apply();
        Assert.Empty(Installed());
    }

    [Fact]
    public async Task BPModLoaderMod_that_is_missing_blocks_only_LogicMods()
    {
        W.Inspector.ByOthers = ByHand(Ue4ssLayout.New, BpModLoaderState.Missing);
        var logic = W.Store.Seed("Logic", true, ("LogicMods/L.pak", "X/l"));
        var script = Mixed();
        await Start();
        Blocked(logic, BlockReason.BpModLoaderMissing);
        Assert.Null(W.Row(script).Blocked);
    }

    [Fact]
    public async Task LogicMods_take_part_in_conflicts()
    {
        W.Inspector.ByOthers = ByHand(Ue4ssLayout.New);
        W.Store.Seed("Logic", true, ("LogicMods/L.pak", "X/same"));
        var pak = W.Store.Seed("Pak", true, ("p.pak", "X/same"));
        await Start();
        Assert.Equal(["Logic"], W.Row(pak).Overrides);
    }

    [Fact]
    public async Task A_broken_one_by_hand_blocks_until_it_is_taken_over()
    {
        W.Inspector.ByOthers = new Ue4ssState(Ue4ssOwner.ByHand, null, null, Ue4ssProblem.BothLayouts) { Files = [Ue4ssPaths.Proxy, GameFolders.Binaries + "/ue4ss/", GameFolders.Binaries + "/UE4SS.dll"] };
        InGame(New + "Theirs/Scripts/main.lua", "t");
        InGame(New + "Keybinds/Scripts/main.lua", "k");
        InGame(Old + "NotMoved/Scripts/main.lua", "n");
        var mod = Mixed();
        await Start();
        Blocked(mod, BlockReason.Ue4ssBroken);
        // Taking it away without a replacement would leave the player with nothing.
        Assert.Contains(Ue4ssPaths.DownloadName, (await Assert.ThrowsAsync<ManagerException>(() => M.TakeOverUe4ssAsync(null, Ct))).Message);
        await ImportLoader(NewLoader);
        Blocked(mod, BlockReason.Ue4ssBroken);
        await Apply();
        Assert.Empty(Installed());

        W.Locator.Running = true;
        await Assert.ThrowsAsync<ManagerException>(() => M.TakeOverUe4ssAsync(null, Ct));
        W.Locator.Running = false;
        Assert.Empty(W.Engine.Aside);

        var broken = W.Inspector.ByOthers;
        await M.TakeOverUe4ssAsync(null, Ct);
        Assert.Equal(broken.Files.Select(f => f.TrimEnd('/')), W.Engine.Aside.Single().Files);
        var notice = Assert.Single(W.State.Notices, n => n.Contains("Theirs"));
        Assert.DoesNotContain("Keybinds", notice);
        Assert.DoesNotContain("NotMoved", notice);

        W.Inspector.ByOthers = Ue4ssState.None;
        await Apply();
        Assert.True(W.Row(mod).Applied);
        await Assert.ThrowsAsync<ManagerException>(() => M.TakeOverUe4ssAsync(null, Ct));
    }

    [Fact]
    public async Task What_Vortex_deployed_is_not_taken_over()
    {
        var manifest = Path.Combine(W.Game.RootPath, GameFolders.Binaries, "vortex.deployment.x.json");
        InGame(GameFolders.Binaries + "/vortex.deployment.x.json", """{"files":[{"relPath":"ue4ss\\Mods\\Theirs\\Scripts\\main.lua"}]}""");
        W.Inspector.Findings.Add(new EnvironmentFinding(EnvironmentFindingKind.VortexManaged, IssueSeverity.Info, "v", [manifest]));
        W.Inspector.ByOthers = new Ue4ssState(Ue4ssOwner.ByHand, null, null, Ue4ssProblem.Incomplete) { Files = [GameFolders.Binaries + "/ue4ss/"] };
        await Start();
        await ImportLoader(NewLoader);
        Assert.Contains("Vortex", (await Assert.ThrowsAsync<ManagerException>(() => M.TakeOverUe4ssAsync(null, Ct))).Message);
        Assert.Empty(W.Engine.Aside);
    }

    /// <summary>The engine backs files up and puts them back. Only a folder where a file goes keeps the mod out.</summary>
    [Fact]
    public async Task A_folder_of_the_same_name_makes_room_unless_a_folder_is_in_the_place_of_a_file()
    {
        W.Inspector.ByOthers = ByHand(Ue4ssLayout.Old);
        InGame(Old + "Foo/Scripts/main.lua", "something else");
        InGame(Old + "Bar/Scripts/main.lua/x.txt", "a folder");
        var taken = Mixed("Taken", "Foo");
        var blocked = Mixed("Blocked", "Bar");
        await Start();
        Assert.Null(W.Row(taken).Blocked);
        Blocked(blocked, BlockReason.FolderTaken);
        Assert.Contains(@"Bar\Scripts\main.lua", W.Row(blocked).Blocked!.Message);
        await Apply();
        Assert.True(W.Row(taken).Applied);
        // The player changes our file later: still ours.
        InGame(Old + "Foo/Scripts/main.lua", "changed by the player");
        await M.RefreshAsync(Ct);
        Assert.Null(W.Row(taken).Blocked);
    }

    [Fact]
    public async Task What_a_mod_wrote_into_its_own_folder_does_not_block_its_update()
    {
        W.Inspector.ByOthers = ByHand(Ue4ssLayout.New);
        await Start();
        await using (var first = await M.BeginImportAsync([W.Archive("Foo.zip", ("Mods/Foo/Scripts/main.lua", "1"))], Ct))
            await M.CommitImportAsync(first, ImportChoices.Defaults(first.Analysis), false, null, Ct);
        await Apply();
        InGame(New + "Foo/state.txt", "written by the mod");
        await using var session = await M.BeginImportAsync([W.Archive("v2/Foo.zip", ("Mods/Foo/Scripts/main.lua", "2"), ("Mods/Foo/state.txt", "default"))], Ct);
        var updated = await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), true, null, Ct);
        Assert.Null(W.Row(updated).Blocked);
        Assert.DoesNotContain(W.State.Preview.Steps, s => s.Action == DeployAction.Remove && s.Target.RelativePath.Contains("/Foo/Scripts"));
    }

    [Fact]
    public async Task Mods_without_their_script_files_have_to_be_imported_again()
    {
        W.Inspector.ByOthers = ByHand(Ue4ssLayout.New);
        var hollow = W.Store.Seed("Hollow", true, ("a.pak", "X/h"), ("Lost/Foo/main.lua", "x"));
        var robbed = Mixed("Robbed", "Bar");
        File.Delete(W.Store.GetSourcePath(robbed, robbed.Files[1]));
        await Start();
        Blocked(hollow, BlockReason.ReimportNeeded);
        Blocked(robbed, BlockReason.ReimportNeeded);
        await Apply();
        Assert.Empty(Installed());

        var group = await M.CreateGroupAsync("G", [hollow.Id]);
        await Assert.ThrowsAsync<ManagerException>(() => M.ExportGroupAsync(group.Id, "g.ronpack", null, Ct));
    }

    [Fact]
    public async Task A_mod_the_planner_refuses_blocks_only_itself()
    {
        var script = Mixed("Script");
        var pak = W.Store.Seed("Pak", true, ("b.pak", "X/b"));
        await Start();
        await ImportLoader(NewLoader);
        W.Planner.Refuse = "Script";
        await M.RefreshAsync(Ct);
        Blocked(script, BlockReason.ReimportNeeded);
        // It was the only one that needed UE4SS.
        await M.ApplyAndLaunchAsync(null, Ct);
        Assert.Equal([PakTarget(2, pak, "b.pak")], Installed());
        Assert.True(W.Row(pak).Applied);

        W.Planner.Refuse = "Pak";
        await M.RefreshAsync(Ct);
        Blocked(pak, BlockReason.ReimportNeeded);
        Assert.Null(W.Row(script).Blocked);
        Assert.Empty(W.State.Notices);
    }

    [Fact]
    public async Task Not_being_able_to_look_at_the_game_changes_nothing_in_it()
    {
        var mod = Mixed();
        await Start();
        await ImportLoader(NewLoader);
        await Apply();
        var before = Installed();
        W.Probe.FailAt = "inspector.Inspect";
        await M.RefreshAsync(Ct);
        Assert.Equal(0, W.State.PendingChanges);
        Assert.Null(W.Row(mod).Blocked);
        await Assert.ThrowsAsync<ManagerException>(Apply);
        Assert.Equal(before, Installed());
    }

    [Fact]
    public async Task A_dll_that_disappeared_is_explained()
    {
        Mixed();
        await Start();
        await ImportLoader(NewLoader);
        await Apply();
        W.Engine.Drift.Add(new DriftedFile(Target(Ue4ssPaths.Proxy), DriftKind.Missing, "UE4SS"));
        await M.RefreshAsync(Ct);
        Assert.Contains(W.State.Notices, n => n.Contains("dwmapi.dll") && n.Contains("杀毒软件"));
    }

    [Fact]
    public async Task Files_our_mods_and_UE4SS_wrote_are_not_offered_as_foreign()
    {
        Mixed();
        await Start();
        await ImportLoader(NewLoader);
        await Apply();
        foreach (var path in Installed()) InGame(path, "x");
        InGame(New + "Foo/state.txt", "mine");
        InGame(GameFolders.Binaries + "/ue4ss/UE4SS.log", "log");
        InGame(GameFolders.Binaries + "/ue4ss/cache/a.bin", "c");
        InGame(New + "Theirs/Scripts/main.lua", "t");
        Assert.Equal([New + "Theirs/Scripts/main.lua"], (await M.PlanFullResetAsync(Ct)).ForeignFiles);

        await M.RestoreAllAsync(null, Ct);
        Assert.Contains(W.State.Notices, n => n.Contains("Theirs"));
    }

    [Theory]
    [InlineData("d", true)]
    [InlineData("another version", false)]
    public async Task A_UE4SS_without_records_is_mentioned_after_restoring(string dll, bool mentioned)
    {
        await Start();
        await ImportLoader(NewLoader);
        InGame(GameFolders.Binaries + "/ue4ss/UE4SS.dll", dll);
        W.Inspector.ByOthers = ByHand(Ue4ssLayout.New);
        await M.RestoreAllAsync(null, Ct);
        Assert.Equal(mentioned, W.State.Notices.Any(n => n.Contains("UE4SS 还在游戏里") && n.Contains("还原成原版")));
    }

    [Fact]
    public async Task Logs_of_UE4SS_do_not_count_as_player_files()
    {
        W.Engine.Stored.Add(new StoredPlayerFiles("UE4SS", W.Root, ["_日志/UE4SS.log"], 9));
        W.Engine.Stored.Add(new StoredPlayerFiles("Foo", W.Root, ["config.lua"], 1));
        await Start();
        Assert.Equal("Foo", Assert.Single(W.State.StoredPlayerFiles).Folder);
    }

    [Fact]
    public async Task Kept_settings_go_with_the_mod()
    {
        var mod = W.Store.Seed("A", true, ("Mods/Foo/Scripts/main.lua", "x"));
        W.Engine.Stored.Add(new StoredPlayerFiles("foo", "/data/player-files/foo", ["settings.txt"], 1));
        W.Engine.Stored.Add(new StoredPlayerFiles("Bar", "/data/player-files/Bar", ["settings.txt"], 1));
        W.Engine.RemoveWarnings.Add("Foo 里你改过的文件已经收好，放在 /data/player-files/foo。");
        W.Engine.RemoveWarnings.Add("something else");
        await Start();
        await ImportLoader(NewLoader);
        await Apply();
        await M.RemoveModAsync(mod.Id, Ct);
        Assert.Empty(W.State.Mods);
        Assert.Equal(["Bar"], W.State.StoredPlayerFiles.Select(s => s.Folder));
        Assert.Equal(1, W.Probe.Count("engine.DeletePlayerFiles"));
        // Nobody is sent to files that are gone.
        Assert.DoesNotContain(W.State.Notices, n => n.Contains("/data/player-files/foo"));
        Assert.Contains("something else", W.State.Notices);
    }

    [Theory]
    [InlineData("Foo", true)]
    [InlineData("UE4SS", false)]
    public async Task Kept_settings_that_others_use_as_well_stay(string folder, bool secondMod)
    {
        var mod = W.Store.Seed("A", false, ($"Mods/{folder}/Scripts/main.lua", "x"));
        var other = secondMod ? W.Store.Seed("B", false, ($"Mods/{folder}/Scripts/main.lua", "y")) : null;
        W.Engine.Stored.Add(new StoredPlayerFiles(folder, "/x", ["settings.txt"], 1));
        await Start();
        await M.RemoveModAsync(mod.Id, Ct);
        Assert.Single(W.State.StoredPlayerFiles);
        Assert.Contains(W.State.Notices, n => n.Contains("没有删除"));
        if (other is null) return;
        // The last one takes them along.
        await M.RemoveModAsync(other.Id, Ct);
        Assert.Empty(W.State.StoredPlayerFiles);
    }

    [Fact]
    public async Task A_mod_is_removed_even_when_its_settings_cannot_be_deleted()
    {
        var mod = W.Store.Seed("A", false, ("Mods/Foo/Scripts/main.lua", "x"));
        W.Engine.Stored.Add(new StoredPlayerFiles("Foo", "/x", ["settings.txt"], 1));
        await Start();
        (W.Probe.FailAt, W.Probe.MakeFailure) = ("engine.DeletePlayerFiles", () => new DeploymentException("另一个程序正在用它。"));
        await M.RemoveModAsync(mod.Id, Ct);
        Assert.Empty(W.State.Mods);
        Assert.Contains(W.State.Notices, n => n.Contains("没有删除成功") && n.Contains("另一个程序"));
    }

    [Fact]
    public async Task Stored_player_files_are_shown_and_deleted_on_request()
    {
        W.Engine.Stored.Add(new StoredPlayerFiles("Foo", "/x", ["config.lua"], 1));
        await Start();
        Assert.Single(W.State.StoredPlayerFiles);
        await M.DeletePlayerFilesAsync("Foo", Ct);
        Assert.Empty(W.State.StoredPlayerFiles);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    public async Task New_code_from_a_pack_is_enabled_only_when_trusted(bool enable, bool trust, bool codeOn)
    {
        var known = Mixed("Known", "Known", enabled: false);
        await Start();
        var path = W.Packs.Add(W.Root, "P", ("Code", null, [("Mods/Foo/Scripts/main.lua", "c")]), ("Plain", null, [("p.pak", "X/p")]),
            ("Known", null, [("a.pak", "X/Known"), ("Mods/Known/Scripts/main.lua", "code Known"), ("Mods/Known/enabled.txt", "")]));
        var preview = await M.ReadPackAsync(path, Ct);
        Assert.Equal(PackModStatus.AlreadyInLibrary, preview.Mods[2].Status);
        var result = await M.ImportPackAsync(preview, "P", enable, trust, null, Ct);
        Assert.Equal((2, 1), (result.Added, result.Reused));
        bool On(string name) => W.State.Mods.Single(r => r.Mod.Name == name).Enabled;
        // The one that was in the library but off needs the same trust.
        Assert.Equal((codeOn, enable, codeOn), (On("Code"), On("Plain"), On("Known")));
        Assert.Equal(known.Id, W.State.Mods.Single(r => r.Mod.Name == "Known").Mod.Id);
    }
}
