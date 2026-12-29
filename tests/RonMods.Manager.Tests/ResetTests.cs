using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class ResetTests : TestBase
{
    private const string Win64 = GameFolders.Binaries + "/";
    private const string Voice = GameFolders.VoiceMod + "/";
    private const string Paks = GameFolders.Paks + "/";

    private string Put(string relative, string content = "x")
    {
        var path = Path.Combine(W.Game.RootPath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private void Find(EnvironmentFindingKind kind, params string[] paths) =>
        W.Inspector.Findings.Add(new EnvironmentFinding(kind, IssueSeverity.Info, "…", paths.Select(p => Path.Combine(W.Game.RootPath, p)).ToArray()));

    private void ForeignPak(string relative)
    {
        Put(relative);
        W.Inspector.ForeignPaks.Add(relative);
    }

    /// <summary>With the product name where the version information of a dll has it.</summary>
    private void PutDll(string name, string product)
    {
        Put(Win64 + name);
        File.WriteAllBytes(Path.Combine(W.Game.RootPath, Win64 + name), [.. "MZ.."u8, .. System.Text.Encoding.Unicode.GetBytes($"FileVersion\0\06.1\0ProductName\0\0{product}\0")]);
    }

    // ---- plan ----

    [Fact]
    public async Task A_dll_that_any_tool_may_have_put_there_is_named_and_not_listed()
    {
        await Start();
        foreach (var file in new[] { "UE4SS.dll", "version.dll", "winmm.dll", "Unknown_Steam.dll", "Unknown_Steam.json", "ReShade.ini", "reshade-shaders/a.fx" }) Put(Win64 + file);
        PutDll("winhttp.dll", "Some Game Trainer");

        var plan = await M.PlanFullResetAsync(Ct);
        // The unknown dll may be a renamed ReShade, so its parts stay together with it.
        Assert.Equal([Win64 + "UE4SS.dll"], plan.ForeignFiles);
        Assert.Contains(plan.LeftAlone, n => n.Contains("version.dll、winhttp.dll、winmm.dll 不确定是什么程序放的，没有动"));
        Assert.Contains(plan.LeftAlone, n => n.Contains("Unknown_Steam.dll 可能是游戏自带的"));
        Assert.Equal(2, plan.LeftAlone.Count);

        // One that says it is ReShade goes with its parts; the unknown ones still stay.
        PutDll("d3d11.dll", "ReShade");
        plan = await M.PlanFullResetAsync(Ct);
        Assert.Equal([Win64 + "ReShade.ini", Win64 + "UE4SS.dll", Win64 + "d3d11.dll", Win64 + "reshade-shaders/"], plan.ForeignFiles.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(plan.LeftAlone, n => n.Contains("d3d11"));

        await M.FullResetAsync(plan.ForeignFiles, null, Ct);
        await Assert.ThrowsAsync<ManagerException>(() => M.FullResetAsync([Win64 + "version.dll"], null, Ct));
    }

    [Theory]
    [InlineData(58_368, true)]
    [InlineData(279_552, true)]
    [InlineData(279_551, false)]
    public async Task A_proxy_with_the_size_of_an_official_ue4ss_is_known(int size, bool listed)
    {
        await Start();
        Put(Win64 + "version.dll");
        File.WriteAllBytes(Path.Combine(W.Game.RootPath, Win64 + "version.dll"), new byte[size]);
        var plan = await M.PlanFullResetAsync(Ct);
        Assert.Equal(listed ? [Win64 + "version.dll"] : [], plan.ForeignFiles);
        Assert.Equal(listed ? 0 : 1, plan.LeftAlone.Count);
    }

    [Fact]
    public async Task A_dwmapi_of_another_tool_stays()
    {
        await Start();
        Put(Win64 + "dwmapi.dll");
        W.Inspector.ByOthers = new Ue4ssState(Ue4ssOwner.ByHand, null, null, Ue4ssProblem.ProxyOfOtherTool);
        var plan = await M.PlanFullResetAsync(Ct);
        Assert.Empty(plan.ForeignFiles);
        Assert.Contains("dwmapi.dll", Assert.Single(plan.LeftAlone));
    }

    [Fact]
    public async Task Files_that_were_in_our_script_folder_before_us_are_listed()
    {
        await Start();
        const string mods = Win64 + "ue4ss/Mods/";
        foreach (var file in new[] { "Foo/Scripts/main.lua", "Foo/state.txt", "Foo/made.txt", "shared/Lib/a.lua" }) Put(mods + file);
        foreach (var file in new[] { "Foo/Scripts/main.lua", "shared/Lib/a.lua" }) W.Engine.Installed[Target(mods + file)] = ("x", "M", Guid.NewGuid());
        W.Engine.StayingFiles = new HashSet<InstallTarget> { Target(mods + "Foo/state.txt"), Target(mods + "shared/Lib/a.lua") };
        Assert.Equal([mods + "Foo/state.txt", mods + "shared/Lib/a.lua"], (await M.PlanFullResetAsync(Ct)).ForeignFiles.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Plan_lists_foreign_files_and_changes_nothing()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        ForeignPak(Paks + "old_P.pak");
        Put(Paks + "old_P.utoc");
        ForeignPak(GameFolders.LogicMods + "/L.pak");
        Put(Voice + "Swat/1.ogg");
        Put(Voice + "Swat/sub/2.csv");
        Put(Voice + "loose.ogg");
        foreach (var file in new[] { "dwmapi.dll", "UE4SS.dll", "UE4SS-settings.ini", "ue4ss/Mods/m/main.lua", "Mods/mods.txt", "ReShade.ini", "reshade-shaders/a.fx" }) Put(Win64 + file);
        PutDll("DXGI.dll", "ReShade");
        Put(Win64 + "ReadyOrNot-Win64-Shipping.exe");
        Put(Win64 + "steam_api64.dll");
        W.Watch.Changed.Add(GameFolders.Fmod + "/Weapons.bank");
        var calls = W.Probe.Count("engine.Apply") + W.Probe.Count("engine.RestoreAll");

        var plan = await M.PlanFullResetAsync(Ct);

        Assert.Equal(1, plan.OurFiles);
        Assert.Equal(new[]
        {
            Paks + "old_P.pak", Paks + "old_P.utoc", GameFolders.LogicMods + "/L.pak", Voice + "Swat/", Voice + "loose.ogg",
            Win64 + "dwmapi.dll", Win64 + "UE4SS.dll", Win64 + "UE4SS-settings.ini", Win64 + "ue4ss/", Win64 + "Mods/",
            Win64 + "DXGI.dll", Win64 + "ReShade.ini", Win64 + "reshade-shaders/",
        }.Order(StringComparer.Ordinal), plan.ForeignFiles.Order(StringComparer.Ordinal));
        Assert.Equal([GameFolders.Fmod + "/Weapons.bank"], plan.ModifiedGameFiles);
        Assert.Empty(plan.LeftAlone);
        Assert.Equal(calls, W.Probe.Count("engine.Apply") + W.Probe.Count("engine.RestoreAll"));
        Assert.Equal(0, W.Probe.Count("engine.SetAside"));
    }

    [Fact]
    public async Task What_can_only_come_from_a_mod_is_listed()
    {
        await Start();
        foreach (var file in new[] { "ModBanks/Gun.bank", "ModBanks/more/Other.bank" }) Put(GameFolders.Fmod + "/" + file);
        foreach (var file in new[] { "Zoom.asi", "plugins/Fov.asi", "plugins/Fov.ini", "hid.dll" }) Put(Win64 + file);
        PutDll("ReShade64.dll", "ReShade");
        foreach (var file in new[] { "Old_P.pak.disabled", "~mods/sub/Off.pak.DISABLED", "~mods/readme.disabled" }) Put(Paks + file);

        var plan = await M.PlanFullResetAsync(Ct);
        Assert.Equal(new[]
        {
            GameFolders.Fmod + "/ModBanks/Gun.bank", GameFolders.Fmod + "/ModBanks/more/", Win64 + "Zoom.asi", Win64 + "plugins/Fov.asi", Win64 + "hid.dll", Win64 + "ReShade64.dll",
            Paks + "Old_P.pak.disabled", Paks + "~mods/sub/Off.pak.DISABLED",
        }.Order(StringComparer.Ordinal), plan.ForeignFiles.Order(StringComparer.Ordinal));
        Assert.Empty(plan.LeftAlone);

        var result = await M.FullResetAsync(plan.ForeignFiles, null, Ct);
        Assert.Equal(plan.ForeignFiles.Count, result.SetAside!.Files.Count);
    }

    [Fact]
    public async Task What_may_be_the_games_own_is_only_named()
    {
        await Start();
        foreach (var file in new[] { "Weapons.bank", "NewGun.bank" }) Put(GameFolders.Fmod + "/" + file);
        foreach (var file in new[] { "ReadyOrNot_StartupMovie.mp4", "mine.mp4" }) Put(GameFolders.Movies + "/" + file);
        foreach (var file in new[] { "steam_api64.dll", "nvngx_dlss.dll", "tbb.dll", "trainer.dll", "D3D12/D3D12Core.dll" }) Put(Win64 + file);
        // As big as the dwmapi.dll of UE4SS by chance: under any other name that says nothing.
        File.WriteAllBytes(Path.Combine(W.Game.RootPath, Win64 + "tbb.dll"), new byte[Ue4ssPaths.KnownReleases[0].ProxySize]);
        Put(Paks + "pakchunk0-Windows.pak.disabled");
        foreach (var file in new[] { "Saved/Config/Windows/Engine.ini", "Saved/SaveGames/Slot.sav" })
        {
            var path = Path.Combine(W.Game.LocalAppDataPath, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }

        var plan = await M.PlanFullResetAsync(Ct);
        Assert.Empty(plan.ForeignFiles);
        Assert.Equal(4, plan.LeftAlone.Count);
        Assert.Contains(plan.LeftAlone, n => n.Contains("tbb.dll、trainer.dll 可能是游戏自带的"));
        Assert.Contains(plan.LeftAlone, n => n.Contains("pakchunk0-Windows.pak.disabled 是游戏自带的文件"));
        Assert.Contains(plan.LeftAlone, n => n.Contains("Movies"));
        Assert.Contains(plan.LeftAlone, n => n.Contains("存档和设置文件（ini）不会动"));
        await Assert.ThrowsAsync<ManagerException>(() => M.FullResetAsync([GameFolders.Fmod + "/NewGun.bank"], null, Ct));
    }

    [Fact]
    public async Task Sounds_and_plugins_of_our_mods_and_of_Vortex_are_not_offered()
    {
        await Start();
        const string banks = GameFolders.Fmod + "/ModBanks/";
        foreach (var file in new[] { banks + "ours.bank", banks + "covered.bank", banks + "vortex.bank", Win64 + "ours.asi" }) Put(file);
        foreach (var file in new[] { banks + "ours.bank", banks + "covered.bank", Win64 + "ours.asi" }) W.Engine.Installed[Target(file)] = ("x", "M", Guid.NewGuid());
        // The player's own, which comes back when our mod leaves.
        W.Engine.Backups.Add(Target(banks + "covered.bank"));
        Put(banks + "vortex.deployment.json", """{"files":[{"relPath":"vortex.bank"}]}""");
        Find(EnvironmentFindingKind.VortexManaged, banks + "vortex.deployment.json");
        Assert.Equal([banks + "covered.bank"], (await M.PlanFullResetAsync(Ct)).ForeignFiles);
    }

    [Fact]
    public async Task A_mods_folder_without_a_loader_is_not_touched()
    {
        await Start();
        Put(Win64 + "Mods/something.txt");
        Assert.Empty((await M.PlanFullResetAsync(Ct)).ForeignFiles);
    }

    [Fact]
    public async Task Our_files_split_a_folder_and_covered_foreign_files_are_offered()
    {
        await Start();
        Put(Voice + "Swat/ours.ogg");
        Put(Voice + "Swat/covered.ogg");
        Put(Voice + "Swat/theirs.ogg");
        foreach (var name in new[] { "ours", "covered" }) W.Engine.Installed[Target(Voice + $"Swat/{name}.ogg")] = ("x", "M", Guid.NewGuid());
        W.Engine.Backups.Add(Target(Voice + "Swat/covered.ogg"));
        // Steam puts this one right, it is nobody's mod file.
        W.Engine.Backups.Add(Target(GameFolders.Fmod + "/Weapons.bank"));

        var plan = await M.PlanFullResetAsync(Ct);
        Assert.Equal([Voice + "Swat/theirs.ogg", Voice + "Swat/covered.ogg"], plan.ForeignFiles);
    }

    [Fact]
    public async Task Files_of_vortex_and_mod_io_are_left_alone_with_a_note()
    {
        await Start();
        ForeignPak(Paks + "mod.io/1/m.pak");
        ForeignPak(Paks + "~mods/AAA-v/v.pak");
        ForeignPak(Paks + "~mods/hand.pak");
        Put(Voice + "Swat/vortex.ogg");
        Put(Voice + "Swat/hand.ogg");
        Put(Paks + "~mods/vortex.deployment.json", """{"files":[{"relPath":"AAA-v\\v.pak"}]}""");
        Put(Voice + "vortex.deployment.voice.json", """{"files":[{"relPath":"vortex.ogg","target":"Swat"}]}""");
        Find(EnvironmentFindingKind.ModIoFolder, Paks + "mod.io");
        Find(EnvironmentFindingKind.VortexManaged, Paks + "~mods/vortex.deployment.json", Voice + "vortex.deployment.voice.json");

        var plan = await M.PlanFullResetAsync(Ct);
        Assert.Equal([Paks + "~mods/hand.pak", Voice + "Swat/hand.ogg"], plan.ForeignFiles);
        Assert.Contains(plan.LeftAlone, n => n.Contains("mod.io"));
        Assert.Contains(plan.LeftAlone, n => n.Contains("Vortex") && n.Contains("2 个"));

        // Not readable: nobody knows what is Vortex's, so nothing below that folder is offered.
        Put(Paks + "~mods/vortex.deployment.json", "{ broken");
        plan = await M.PlanFullResetAsync(Ct);
        Assert.Equal([Voice + "Swat/hand.ogg"], plan.ForeignFiles);
        Assert.Contains(plan.LeftAlone, n => n.Contains("读不出来"));
    }

    // ---- reset ----

    private async Task<FullResetPlan> Prepared()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        ForeignPak(Paks + "old_P.pak");
        Put(Win64 + "ue4ss/x.lua");
        return await M.PlanFullResetAsync(Ct);
    }

    [Fact]
    public async Task Reset_takes_out_sets_aside_and_asks_steam_in_this_order()
    {
        var plan = await Prepared();
        W.Engine.RestoreWarnings.Add("一个提醒");
        W.Watch.Changed.Add("ReadyOrNot/x.bank");
        W.Probe.Clear();

        var result = await M.FullResetAsync(plan.ForeignFiles, null, Ct);

        var calls = W.Probe.Calls.ToList();
        Assert.True(calls.IndexOf("engine.RestoreAll") < calls.IndexOf("engine.SetAside"));
        Assert.True(calls.IndexOf("engine.SetAside") < calls.IndexOf("locator.VerifyFiles"));
        Assert.True(result.SteamStarted);
        Assert.Equal([Paks + "old_P.pak", Win64 + "ue4ss"], result.SetAside!.Files);
        Assert.Contains("一个提醒", result.Warnings);
        Assert.Contains("一个提醒", W.State.Notices);
        Assert.Empty(W.Engine.Installed);
        Assert.Single(W.State.Mods);
        Assert.Equal(result.SetAside.Id, Assert.Single(W.State.SetAside).Id);
        Assert.Null(W.Store.Settings.LastDeployedBuildId);

        // Steam is still at work: no comparison until the next refresh, and that one takes what is there as good.
        W.Watch.Changed.Add("ReadyOrNot/y.bank");
        await M.SetEnabledAsync([W.State.Mods[0].Mod.Id], false);
        Assert.DoesNotContain(W.State.Environment.Findings, f => f.Kind == EnvironmentFindingKind.GameFilesModified);
        Assert.True(W.Watch.Forgotten);
        await M.RefreshAsync(Ct);
        Assert.DoesNotContain(W.State.Environment.Findings, f => f.Kind == EnvironmentFindingKind.GameFilesModified);
        W.Watch.Changed.Add("ReadyOrNot/z.bank");
        await M.RefreshAsync(Ct);
        Assert.Contains(W.State.Environment.Findings, f => f.Kind == EnvironmentFindingKind.GameFilesModified);
    }

    [Fact]
    public async Task Without_a_selection_nothing_is_set_aside_and_a_silent_steam_is_no_failure()
    {
        await Prepared();
        W.Probe.FailAt = "locator.VerifyFiles";
        W.Probe.MakeFailure = () => new InvalidOperationException("没能通过 Steam 验证游戏文件。");
        var result = await M.FullResetAsync([], null, Ct);
        Assert.Null(result.SetAside);
        Assert.False(result.SteamStarted);
        Assert.Contains("没能通过 Steam 验证游戏文件。", result.Warnings);
        Assert.Equal(0, W.Probe.Count("engine.SetAside"));
        Assert.Empty(W.Engine.Installed);
        Assert.Equal(IModManager.VanillaProfileName, W.State.ActiveProfile.Name);
        await M.ApplyAndLaunchAsync(null, Ct);
        Assert.Empty(W.Engine.Installed);
    }

    // ---- the profile without mods ----

    [Fact]
    public async Task Restoring_switches_to_a_profile_without_mods_and_keeps_the_old_one()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        var mine = W.State.ActiveProfile;

        await M.RestoreAllAsync(null, Ct);
        var vanilla = W.State.ActiveProfile;
        Assert.Equal((IModManager.VanillaProfileName, 0, 0), (vanilla.Name, vanilla.Enabled.Count, W.State.PendingChanges));
        Assert.Contains($"已切换到方案“原版”，你原来的方案“{mine.Name}”没有变，切回去就能重新启用 mod。", W.State.Notices);

        // Nothing enabled: no switch and nothing to say.
        await M.RestoreAllAsync(null, Ct);
        Assert.Empty(W.State.Notices);
        Assert.Equal(2, W.State.Profiles.Count);

        // Empty again, it is used again.
        await M.SwitchProfileAsync(mine.Id);
        await M.RestoreAllAsync(null, Ct);
        Assert.Equal((vanilla.Id, 2), (W.State.ActiveProfile.Id, W.State.Profiles.Count));

        // Mods switched on in "原版" are a selection of the user, whether it is active or not.
        await M.SetEnabledAsync([a.Id], true);
        await M.SwitchProfileAsync(mine.Id);
        await M.RestoreAllAsync(null, Ct);
        Assert.Equal(("原版 2", 0), (W.State.ActiveProfile.Name, W.State.ActiveProfile.Enabled.Count));
        Assert.Contains(a.Id, W.State.Profiles.Single(p => p.Id == mine.Id).Enabled);
        Assert.Contains(a.Id, W.State.Profiles.Single(p => p.Id == vanilla.Id).Enabled);

        // Both hold a selection now.
        await M.SetEnabledAsync([a.Id], true);
        await M.SwitchProfileAsync(vanilla.Id);
        await M.RestoreAllAsync(null, Ct);
        Assert.Equal("原版 3", W.State.ActiveProfile.Name);
        Assert.Contains(a.Id, W.State.Profiles.Single(p => p.Name == "原版 2").Enabled);
    }

    [Fact]
    public async Task Restoring_from_an_empty_profile_ends_in_the_one_without_mods_too()
    {
        W.Store.Seed("A", false, ("a.pak", "X/a"));
        await Start();
        await M.RestoreAllAsync(null, Ct);
        Assert.Equal(("原版", 2), (W.State.ActiveProfile.Name, W.State.Profiles.Count));
        // There is nothing in the old one that could be switched on again.
        Assert.DoesNotContain(W.State.Notices, n => n.Contains("重新启用"));
    }

    [Fact]
    public async Task A_failed_profile_switch_does_not_make_the_restore_look_failed()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        W.Probe.FailAt = "store.CreateProfile";
        W.Probe.MakeFailure = () => new IOException("另一个窗口改动了数据。");
        await M.RestoreAllAsync(null, Ct);
        Assert.Empty(W.Engine.Installed);
        Assert.Contains(W.State.Notices, n => n.Contains("重新装上") && n.Contains("另一个窗口"));
        Assert.Equal(3, W.Probe.Count("store.Load"));
    }

    [Fact]
    public async Task Reset_is_refused_while_the_game_runs_or_when_the_list_is_out_of_date()
    {
        var plan = await Prepared();
        W.Locator.Running = true;
        Assert.Contains("正在运行", (await Assert.ThrowsAsync<ManagerException>(() => M.FullResetAsync(plan.ForeignFiles, null, Ct))).Message);
        W.Locator.Running = false;
        foreach (var bad in new[] { Paks + "pakchunk0-Windows.pak", "../outside.txt" })
            Assert.Contains("什么都没有改动", (await Assert.ThrowsAsync<ManagerException>(() => M.FullResetAsync([.. plan.ForeignFiles, bad], null, Ct))).Message);
        Assert.Equal(0, W.Engine.Restores);
        Assert.Equal(0, W.Locator.Verified);
    }

    [Fact]
    public async Task A_failing_step_stops_the_reset_and_says_what_was_done()
    {
        var plan = await Prepared();
        W.Probe.FailAt = "engine.RestoreAll";
        W.Probe.MakeFailure = () => new DeploymentException("文件被占用。");
        var first = await Assert.ThrowsAsync<ManagerException>(() => M.FullResetAsync(plan.ForeignFiles, null, Ct));
        Assert.Contains("第一步没有完成", first.Message);
        Assert.Contains("文件被占用。", first.Message);
        Assert.Single(W.Engine.Installed);

        W.Probe.FailAt = "engine.SetAside";
        var second = await Assert.ThrowsAsync<ManagerException>(() => M.FullResetAsync(plan.ForeignFiles, null, Ct));
        Assert.Contains("1 个文件已经从游戏里取出来", second.Message);
        Assert.Contains("还没有让 Steam 验证", second.Message);
        Assert.False(W.State.Mods[0].Applied);

        W.Probe.MakeFailure = () => new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => M.FullResetAsync(plan.ForeignFiles, null, Ct));
        Assert.Contains(W.State.Notices, n => n.Contains("已取消") && n.Contains("没有移动"));
        Assert.Equal(0, W.Locator.Verified);
        Assert.False(W.Watch.Forgotten);
        Assert.Single(W.State.Profiles);
    }

    [Fact]
    public async Task Files_set_aside_can_be_put_back()
    {
        var plan = await Prepared();
        var entry = (await M.FullResetAsync(plan.ForeignFiles, null, Ct)).SetAside!;
        W.Locator.Running = true;
        await Assert.ThrowsAsync<ManagerException>(() => M.PutBackAsync(entry.Id, null, Ct));
        W.Locator.Running = false;
        await M.PutBackAsync(entry.Id, null, Ct);
        Assert.Empty(W.State.SetAside);
        Assert.Contains("有一个位置已经被占用", W.State.Notices);
        await Assert.ThrowsAsync<ManagerException>(() => M.PutBackAsync(entry.Id, null, Ct));
    }

    [Fact]
    public async Task Old_files_are_deleted_even_while_the_game_runs_but_not_put_back()
    {
        W.Engine.Aside.Add(new SetAsideEntry("one", DateTimeOffset.UtcNow, ["a.pak"], 1, "/aside"));
        // Both kinds can have the id of the same run.
        W.Engine.Replaced.AddRange([new SetAsideEntry("one", DateTimeOffset.UtcNow, ["Game/b.pak"], 2, "/old"), new SetAsideEntry("two", DateTimeOffset.UtcNow, ["Game/c.pak"], 3, "/old")]);
        await Start();
        Assert.Equal((1, 2), (W.State.SetAside.Count, W.State.Superseded.Count));

        W.Locator.Running = true;
        await Assert.ThrowsAsync<ManagerException>(() => M.PutBackSupersededAsync("two", null, Ct));
        Assert.Equal(0, W.Probe.Count("engine.PutBackSuperseded"));
        await M.DeleteSupersededAsync("one", ["Game/b.pak"], Ct);
        Assert.Equal(1, W.Probe.Count("engine.DeleteSuperseded Game/b.pak"));
        Assert.Equal((1, "two"), (W.State.SetAside.Count, Assert.Single(W.State.Superseded).Id));
        var added = await M.ListAddedToSetAsideAsync("one", Ct);
        await M.DeleteSetAsideAsync("one", added, Ct);
        Assert.Equal(1, W.Probe.Count("engine.DeleteSetAside mine.txt"));
        Assert.Empty(W.State.SetAside);
        await Assert.ThrowsAsync<ManagerException>(() => M.DeleteSetAsideAsync("one", [], Ct));

        W.Locator.Running = false;
        await M.PutBackSupersededAsync("two", null, Ct);
        Assert.Empty(W.State.Superseded);
        Assert.Contains("一个旧文件没有放回", W.State.Notices);
    }

    // ---- changed game files, missing backups, records ----

    [Fact]
    public async Task Changed_game_files_are_a_finding_until_accepted()
    {
        var a = W.Store.Seed("A", true, ("Weapons.bank", "bank-a"));
        await Start();
        await Apply();
        Assert.Contains(Target(GameFolders.Fmod + "/Weapons.bank"), W.Watch.LastManaged);
        W.Watch.Changed.Add(GameFolders.Movies + "/Intro.mp4");
        await M.RefreshAsync(Ct);
        var finding = Assert.Single(W.State.Environment.Findings, f => f.Kind == EnvironmentFindingKind.GameFilesModified);
        Assert.Equal([Path.Combine(W.Game.RootPath, GameFolders.Movies.Replace('/', Path.DirectorySeparatorChar), "Intro.mp4")], finding.Paths);
        foreach (var part in new[] { "Intro.mp4", "游戏版本没变", "还原成原版", "没问题" }) Assert.Contains(part, finding.Message);

        await M.AcceptGameFilesAsync();
        Assert.Empty(W.State.Environment.Findings);

        W.Probe.FailAt = "watch.Check";
        await M.RefreshAsync(Ct);
        Assert.Contains(W.State.Notices, n => n.Contains("boom"));
        Assert.True(W.Row(a).Enabled);
    }

    [Fact]
    public async Task A_missing_backup_points_to_the_full_reset()
    {
        var bank = Target(GameFolders.Fmod + "/Weapons.bank");
        var a = W.Store.Seed("A", true, ("Weapons.bank", "bank-a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/b"));
        await Start();
        await Apply();
        W.Engine.Drift.Add(new DriftedFile(bank, DriftKind.BackupMissing, "A"));
        await M.RemoveModAsync(b.Id, Ct);
        Assert.DoesNotContain(W.State.Notices, n => n.Contains("还原成原版"));
        await M.RemoveModAsync(a.Id, Ct);
        Assert.Contains(W.State.Notices, n => n.Contains("1 个") && n.Contains("还原成原版"));

        W.Store.Seed("C", true, ("Weapons.bank", "bank-c"));
        await Apply();
        W.Engine.Drift.Add(new DriftedFile(bank, DriftKind.BackupMissing, "C"));
        await M.RestoreAllAsync(null, Ct);
        Assert.Contains(W.State.Notices, n => n.Contains("还原成原版"));
    }

    [Fact]
    public async Task Unrecorded_files_are_applied_and_protect_their_mod_from_removal()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        W.Engine.Unrecorded = 1;
        Assert.Contains("没有安装记录", (await Assert.ThrowsAsync<ManagerException>(() => M.RemoveModAsync(a.Id, Ct))).Message);
        await Apply();
        W.Engine.Unrecorded = 2;
        await Apply();
        Assert.Equal(2, W.Engine.Applies);
        W.Engine.Unrecorded = 2;
        await M.RestoreAllAsync(null, Ct);
        Assert.Contains(W.State.Notices, n => n.Contains("没有安装记录"));

        // Only out of date records, which the restore itself puts in order: nothing is left behind.
        await M.SwitchProfileAsync(W.State.Profiles[0].Id);
        W.Engine.Unrecorded = 1;
        W.Engine.OnRestore = () => W.Engine.Unrecorded = 0;
        await M.RestoreAllAsync(null, Ct);
        Assert.DoesNotContain(W.State.Notices, n => n.Contains("没有安装记录"));
    }

    // ---- game folder ----

    private GameInstall Second()
    {
        var other = W.Game with { RootPath = Path.Combine(W.Root, "second") };
        W.Locator.Folders[other.RootPath] = other;
        return other;
    }

    [Fact]
    public async Task A_second_installation_does_not_replace_a_disconnected_one()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        // The drive with the game is gone, Steam knows another copy.
        W.Locator.Folders.Remove(W.Game.RootPath);
        var second = W.Locator.Detected = Second();

        foreach (var look in new Func<Task<ManagerState>>[] { () => M.RefreshAsync(Ct), Start })
        {
            var state = await look();
            Assert.Null(state.Game);
            Assert.Equal(W.Game.RootPath, state.UnreachableGameFolder);
            Assert.Contains(state.Notices, n => n.Contains(W.Game.RootPath) && n.Contains("接好硬盘"));
            Assert.Equal(W.Game.RootPath, state.Settings.GameRoot);
        }
        foreach (var write in new Func<Task>[] { Apply, () => M.RemoveModAsync(a.Id, Ct), () => M.RestoreAllAsync(null, Ct), () => M.PlanFullResetAsync(Ct) })
            Assert.Contains(W.Game.RootPath, (await Assert.ThrowsAsync<ManagerException>(write)).Message);
        Assert.Single(W.Store.Mods);

        // Connected again.
        W.Locator.Folders[W.Game.RootPath] = W.Game;
        await M.RefreshAsync(Ct);
        Assert.Null(W.State.UnreachableGameFolder);
        Assert.True(W.Row(a).Applied);

        // Or the user decides for the other copy.
        W.Locator.Folders.Remove(W.Game.RootPath);
        await M.RefreshAsync(Ct);
        await M.SetGameFolderAsync(second.RootPath);
        Assert.Equal(second, W.State.Game);
        Assert.Null(W.State.UnreachableGameFolder);
        Assert.Contains(W.State.Notices, n => n.Contains(W.Game.RootPath) && n.Contains("还装着 mod"));
        Assert.Single(W.Engine.Installed);
    }

    [Fact]
    public async Task A_moved_game_is_not_picked_while_another_window_is_at_work()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        W.Locator.Folders.Remove(W.Game.RootPath);
        var moved = Second();
        W.Locator.Folders[moved.RootPath] = moved;
        W.Engines.Moves[W.Game.RootPath] = moved.RootPath;
        W.Probe.FailAt = "engines.TryFollow";
        W.Probe.MakeFailure = () => new DeploymentException("另一个管理器窗口正在改动游戏文件。");
        Assert.Contains("另一个管理器窗口", (await Assert.ThrowsAsync<ManagerException>(() => M.SetGameFolderAsync(moved.RootPath))).Message);
        // Otherwise the mods in the moved game would belong to nobody from here on.
        Assert.Equal(W.Game.RootPath, W.Store.Settings.GameRoot);

        W.Probe.FailAt = null;
        await M.SetGameFolderAsync(moved.RootPath);
        Assert.Equal(moved, W.State.Game);
        Assert.True(W.Row(a).Applied);
    }

    [Fact]
    public async Task A_moved_game_is_followed()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        W.Locator.Folders.Remove(W.Game.RootPath);
        var moved = W.Locator.Detected = Second();
        W.Engines.Moves[W.Game.RootPath] = moved.RootPath;

        var state = await Start();
        Assert.Equal(moved, state.Game);
        Assert.Equal(moved.RootPath, state.Settings.GameRoot);
        Assert.Contains(state.Notices, n => n.Contains("移到了"));
        Assert.True(W.Row(a).Applied);
    }

    [Fact]
    public async Task An_unreachable_folder_without_our_files_is_no_reason_to_wait()
    {
        await Start();
        W.Locator.Folders.Remove(W.Game.RootPath);
        var second = W.Locator.Detected = Second();
        Assert.Equal(second, (await Start()).Game);

        W.Locator.Folders.Remove(second.RootPath);
        W.Locator.Folders[W.Game.RootPath] = W.Locator.Detected = W.Game;
        W.Probe.FailAt = "engines.HasInstalledFiles";
        Assert.Equal(second.RootPath, (await Start()).UnreachableGameFolder);
    }

    [Fact]
    public async Task Nothing_is_written_when_the_drive_goes_away_while_the_app_is_open()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        W.Locator.Folders.Remove(W.Game.RootPath);
        foreach (var write in new Func<Task>[] { Apply, () => M.RemoveModAsync(a.Id, Ct), () => M.RestoreAllAsync(null, Ct), () => M.FullResetAsync([], null, Ct) })
            Assert.Contains("读不到游戏文件夹", (await Assert.ThrowsAsync<ManagerException>(write)).Message);
        Assert.Single(W.Engine.Installed);
        Assert.Single(W.Store.Mods);
    }
}
