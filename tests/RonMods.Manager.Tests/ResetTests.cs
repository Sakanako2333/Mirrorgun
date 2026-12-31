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

    // ---- plan ----

    private static readonly string[] Stock =
    [
        "ReadyOrNot.exe", "Manifest_NonUFSFiles_Win64.txt", "Engine/Binaries/ThirdParty/x.dll", Win64 + "ReadyOrNot-Win64-Shipping.exe", Win64 + "tbb.dll", Paks + "pakchunk0-Windows.pak",
        GameFolders.Fmod + "/Weapons.bank", GameFolders.Movies + "/Intro.mp4", "ReadyOrNot/Config/DefaultGame.ini",
    ];

    /// <summary>What players and tools leave in the game, whatever it is.</summary>
    private static readonly string[] Extra =
    [
        Paks + "old_P.pak", Paks + "Off_P.pak.disabled", Paks + "~mods/sub/a.pak", Paks + "~mods/sub/readme.txt", GameFolders.LogicMods + "/L.pak", Paks + "mod.io/1/m.pak",
        Voice + "Swat/1.ogg", GameFolders.Fmod + "/ModBanks/Gun.bank", GameFolders.Fmod + "/NewGun.bank", GameFolders.Movies + "/mine.mp4", "ReadyOrNot/Config/Difficulties/Hard.ini",
        Win64 + "version.dll", Win64 + "Unknown_Steam.dll", Win64 + "Zoom.asi", Win64 + "dwmapi.dll", Win64 + "ue4ss/Mods/m/Scripts/main.lua", Win64 + "reshade-shaders/a.fx", "loose.txt",
    ];

    private async Task Filled()
    {
        await Start();
        foreach (var file in Stock.Concat(Extra)) Put(file);
    }

    [Fact]
    public async Task With_the_list_of_Steam_everything_else_is_extra()
    {
        await Filled();
        W.Locator.Originals = new(Stock, StringComparer.OrdinalIgnoreCase);
        Put("Engine/hidden/deep/tool.dll");
        // Called like one of the game's own, but it is not in the list.
        Put(Paks + "pakchunk999-Windows.pak");
        var plan = await M.PlanFullResetAsync(Ct);
        Assert.True(plan.KnowsOriginals);
        Assert.Equal([.. Extra.Append("Engine/hidden/deep/tool.dll").Append(Paks + "pakchunk999-Windows.pak").Order(StringComparer.Ordinal)], plan.ExtraFiles.Order(StringComparer.Ordinal));
        // In few entries: a folder with nothing else in it is one.
        Assert.Contains(new ExtraEntry(Paks + "~mods/", 2, 2), plan.Entries);
        Assert.Contains(plan.Entries, e => e.Path == Win64 + "reshade-shaders/");
        Assert.DoesNotContain(plan.Entries, e => e.Path == Paks + "~mods/sub/a.pak");
        Assert.Equal(plan.ExtraFiles.Count, plan.Entries.Sum(e => e.Files));
        Assert.Contains("mod.io", Assert.Single(plan.LeftAlone));
        Assert.Equal(0, W.Probe.Count("engine.DeleteOthers") + W.Probe.Count("engine.RestoreAll"));
    }

    /// <summary>Steam brings back what was deleted by mistake, so nothing is kept only because nobody knows it.</summary>
    [Fact]
    public async Task Without_the_list_what_is_not_known_is_extra_too()
    {
        await Filled();
        var plan = await M.PlanFullResetAsync(Ct);
        Assert.False(plan.KnowsOriginals);
        string[] unknown = [Win64 + "tbb.dll", "Manifest_NonUFSFiles_Win64.txt", GameFolders.Fmod + "/Weapons.bank", GameFolders.Movies + "/Intro.mp4", "ReadyOrNot/Config/DefaultGame.ini"];
        Assert.Equal([.. Extra.Concat(unknown).Order(StringComparer.Ordinal)], plan.ExtraFiles.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_copy_that_Steam_does_not_know_keeps_what_may_be_its_own()
    {
        await Filled();
        W.Locator.SteamKnows = false;
        var plan = await M.PlanFullResetAsync(Ct);
        Assert.DoesNotContain(plan.ExtraFiles, f => Stock.Contains(f) || f.EndsWith("version.dll", StringComparison.Ordinal) || f.EndsWith("NewGun.bank", StringComparison.Ordinal));
        Assert.Contains(Paks + "old_P.pak", plan.ExtraFiles);
        Assert.Contains(Win64 + "ue4ss/Mods/m/Scripts/main.lua", plan.ExtraFiles);
        Assert.Contains(plan.LeftAlone, n => n.Contains("不是 Steam 装在这里的"));
    }

    /// <summary>Nobody can bring these back.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_not_the_games_business_is_never_listed(bool listed)
    {
        await Filled();
        if (listed) W.Locator.Originals = new(Stock, StringComparer.OrdinalIgnoreCase);
        foreach (var file in new[] { "ReadyOrNot/Saved/SaveGames/Slot.sav", "Saved/SaveGames/Slot.sav", "ReadyOrNot/Saved/Config/Windows/GameUserSettings.ini" }) Put(file);
        var elsewhere = Path.Combine(Path.GetDirectoryName(W.Game.RootPath)!, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "precious.pak"), "x");
        var links = !OperatingSystem.IsWindows(); // needs a right that players do not have either
        if (links)
        {
            Directory.CreateSymbolicLink(Path.Combine(W.Game.RootPath, Paks + "~mods/linked"), elsewhere);
            Directory.Delete(Path.Combine(W.Game.RootPath, GameFolders.Movies), true);
            Directory.CreateSymbolicLink(Path.Combine(W.Game.RootPath, GameFolders.Movies), elsewhere);
        }
        var plan = await M.PlanFullResetAsync(Ct);
        Assert.DoesNotContain(plan.ExtraFiles, f => f.Contains("precious") || f.Contains("Saved/") || f.StartsWith(GameFolders.Movies, StringComparison.Ordinal) == links && f.StartsWith(GameFolders.Movies, StringComparison.Ordinal));
        if (!links) return;
        // One that a player has made goes, without what it leads to. One in the place of a folder of the game stays and is named.
        Assert.Contains(Paks + "~mods/linked/", plan.ExtraFiles);
        Assert.Contains(plan.LeftAlone, n => n.Contains("Movies") && n.Contains("链接"));
    }

    [Fact]
    public async Task The_library_in_the_game_folder_is_not_touched()
    {
        W.Store.OtherRoot = Path.Combine(W.Game.RootPath, "Library");
        await Filled();
        W.Locator.Originals = new(Stock, StringComparer.OrdinalIgnoreCase);
        Put("Library/mods/A/a.pak");
        Assert.DoesNotContain((await M.PlanFullResetAsync(Ct)).ExtraFiles, f => f.StartsWith("Library", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_our_mods_write_is_not_somebody_elses_but_what_was_there_before_them_is()
    {
        await Start();
        const string mods = Win64 + "ue4ss/Mods/";
        foreach (var file in new[] { "Foo/Scripts/main.lua", "Foo/state.txt", "Foo/made.txt", "shared/Lib/a.lua" }) Put(mods + file);
        foreach (var file in new[] { "Foo/Scripts/main.lua", "shared/Lib/a.lua" }) W.Engine.Installed[Target(mods + file)] = ("x", "M", Guid.NewGuid());
        W.Engine.StayingFiles = new HashSet<InstallTarget> { Target(mods + "Foo/state.txt"), Target(mods + "shared/Lib/a.lua") };
        // A voice of the player that one of ours covers comes back when ours leaves. The game's own does too, and is no mod.
        foreach (var file in new[] { Voice + "Swat/covered.ogg", GameFolders.Fmod + "/Weapons.bank" })
        {
            Put(file);
            W.Engine.Installed[Target(file)] = ("x", "M", Guid.NewGuid());
            W.Engine.Backups.Add(Target(file));
        }
        Assert.Equal(new[] { mods + "Foo/state.txt", mods + "shared/Lib/a.lua", Voice + "Swat/covered.ogg" }.Order(StringComparer.Ordinal), (await M.PlanFullResetAsync(Ct)).ExtraFiles.Order(StringComparer.Ordinal));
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
    public async Task Reset_takes_out_deletes_and_asks_steam_in_this_order()
    {
        var plan = await Prepared();
        W.Engine.RestoreWarnings.Add("一个提醒");
        W.Watch.Changed.Add("ReadyOrNot/x.bank");
        W.Probe.Clear();

        var result = await M.FullResetAsync(plan.ExtraFiles, null, Ct);

        var calls = W.Probe.Calls.ToList();
        Assert.True(calls.IndexOf("engine.RestoreAll") < calls.IndexOf("engine.DeleteOthers"));
        Assert.True(calls.IndexOf("engine.DeleteOthers") < calls.IndexOf("locator.VerifyFiles"));
        Assert.True(result.SteamStarted);
        Assert.Equal(2, result.Deleted);
        Assert.False(File.Exists(Path.Combine(W.Game.RootPath, Paks + "old_P.pak")) || File.Exists(Path.Combine(W.Game.RootPath, Win64 + "ue4ss/x.lua")));
        Assert.Contains("一个提醒", result.Warnings);
        Assert.Contains("一个提醒", W.State.Notices);
        Assert.Empty(W.Engine.Installed);
        Assert.Single(W.State.Mods);
        // For good: nothing is kept anywhere.
        Assert.Empty(W.State.SetAside);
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
    public async Task With_nothing_extra_nothing_is_deleted_and_a_silent_steam_is_no_failure()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        W.Probe.FailAt = "locator.VerifyFiles";
        W.Probe.MakeFailure = () => new InvalidOperationException("没能通过 Steam 验证游戏文件。");
        var result = await M.FullResetAsync([], null, Ct);
        Assert.Equal(0, result.Deleted);
        Assert.False(result.SteamStarted);
        Assert.Contains("没能通过 Steam 验证游戏文件。", result.Warnings);
        Assert.Equal(0, W.Probe.Count("engine.DeleteOthers"));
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
        Assert.Contains($"已切换到方案“原版”，你原来的方案“{mine.Name}”没有变，切回去就能重新启用 Mod。", W.State.Notices);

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
        Assert.Contains("正在运行", (await Assert.ThrowsAsync<ManagerException>(() => M.FullResetAsync(plan.ExtraFiles, null, Ct))).Message);
        W.Locator.Running = false;
        // Something came in after the list was shown: there is no way back, so it has to be seen first.
        Put(Paks + "just now.pak");
        Assert.Contains("什么都没有改动", (await Assert.ThrowsAsync<ManagerException>(() => M.FullResetAsync(plan.ExtraFiles, null, Ct))).Message);
        Assert.True(File.Exists(Path.Combine(W.Game.RootPath, Paks + "old_P.pak")));
        Assert.Equal(0, W.Engine.Restores);
        Assert.Equal(0, W.Locator.Verified);
    }

    [Fact]
    public async Task A_failing_step_stops_the_reset_and_says_what_was_done()
    {
        var plan = await Prepared();
        W.Probe.FailAt = "engine.RestoreAll";
        W.Probe.MakeFailure = () => new DeploymentException("文件被占用。");
        var first = await Assert.ThrowsAsync<ManagerException>(() => M.FullResetAsync(plan.ExtraFiles, null, Ct));
        Assert.Contains("第一步没有完成", first.Message);
        Assert.Contains("文件被占用。", first.Message);
        Assert.Single(W.Engine.Installed);

        W.Probe.FailAt = "engine.DeleteOthers";
        var second = await Assert.ThrowsAsync<ManagerException>(() => M.FullResetAsync(plan.ExtraFiles, null, Ct));
        Assert.Contains("1 个文件已经从游戏里取出来", second.Message);
        Assert.Contains("还没有让 Steam 验证", second.Message);
        Assert.False(W.State.Mods[0].Applied);

        W.Probe.MakeFailure = () => new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => M.FullResetAsync(plan.ExtraFiles, null, Ct));
        Assert.Contains(W.State.Notices, n => n.Contains("已取消") && n.Contains("还没有让 Steam"));
        Assert.Equal(0, W.Locator.Verified);
        Assert.False(W.Watch.Forgotten);
        Assert.Single(W.State.Profiles);
    }

    [Fact]
    public async Task Files_set_aside_can_be_put_back()
    {
        var entry = new SetAsideEntry("one", DateTimeOffset.UtcNow, ["a.pak"], 1, "/aside");
        W.Engine.Aside.Add(entry);
        await Start();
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
        Assert.Contains(W.State.Notices, n => n.Contains(W.Game.RootPath) && n.Contains("还装着 Mod"));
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

    [Theory(DisplayName = "坏了的话：确认以后、取出 mod 的时候才换掉或放进来的文件照样被删，或者留下了却说迁移完成")]
    [InlineData("old_P.pak"), InlineData("new_P.pak")]
    public async Task What_changes_while_our_mods_are_taken_out_stays_and_the_migration_waits(string name)
    {
        var plan = await Prepared();
        W.Store.SaveSettings(W.Store.Settings with { RestoreAfterMigration = true });
        W.Engine.OnRestore = () => Put(Paks + name, "never shown to anybody");
        var result = await M.FullResetAsync(plan.ExtraFiles, null, Ct);
        Assert.Equal("never shown to anybody", File.ReadAllText(Path.Combine(W.Game.RootPath, Paks + name)));
        Assert.Contains(result.Warnings, w => w.Contains(name) && w.Contains("没有删"));
        Assert.True(W.Store.Settings.RestoreAfterMigration);
        // The rest was agreed to.
        Assert.False(File.Exists(Path.Combine(W.Game.RootPath, Win64 + "ue4ss/x.lua")));

        W.Engine.OnRestore = null;
        await M.FullResetAsync((await M.PlanFullResetAsync(Ct)).ExtraFiles, null, Ct);
        Assert.False(File.Exists(Path.Combine(W.Game.RootPath, Paks + name)));
        Assert.False(W.Store.Settings.RestoreAfterMigration);
    }

    [Fact]
    public async Task The_same_warning_twice_belongs_to_the_second_operation_too()
    {
        await Prepared();
        W.Engine.RestoreWarnings.Add("一个提醒");
        for (var n = 0; n < 2; n++)
        {
            await M.RestoreAllAsync(null, Ct);
            Assert.Contains("一个提醒", W.State.OperationNotices);
        }
        await M.RefreshAsync(Ct);
        Assert.DoesNotContain("一个提醒", W.State.OperationNotices);
    }

    [Fact(DisplayName = "坏了的话：撤回迁移时有一个撤不掉，其他的就都留着，也不说是哪个")]
    public async Task One_that_cannot_be_taken_back_does_not_keep_the_others()
    {
        ModPackage[] mods = [.. new[] { "A", "B", "C" }.Select(n => W.Store.Seed(n, false, (n + ".pak", "X/" + n)))];
        await Start();
        W.Store.SaveSettings(W.Store.Settings with { RestoreAfterMigration = true, AsksForHandPlaced = true, MigratedMods = [.. mods.Select(m => m.Id)] });
        var turn = 0;
        W.Store.BeforeUndo = () => { if (++turn == 2) throw new IOException("正被别的程序使用"); };
        Assert.Equal(["B"], await M.UndoMigrationAsync(mods, []));
        Assert.Equal("B", Assert.Single(W.State.Mods).Mod.Name);
        Assert.Equal([mods[1].Id], W.Store.Settings.MigratedMods);
        Assert.True(W.Store.Settings.RestoreAfterMigration);
        Assert.Empty(await M.UndoMigrationAsync([mods[1]], []));
        Assert.True(W.Store.Settings is { RestoreAfterMigration: false, AsksForHandPlaced: false, MigratedMods.Count: 0 });
    }

    [Fact(DisplayName = "坏了的话：从游戏里取出 Mod 的时候才放进库里的文件，没问过就和 Mod 一起删了")]
    public async Task A_file_put_into_the_library_while_the_mod_is_taken_out_is_asked_about()
    {
        var mod = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();
        W.Store.Added = () => W.Engine.Removals > 0 ? ["mine.txt"] : [];
        Assert.Contains("mine.txt", (await Assert.ThrowsAsync<ManagerException>(() => M.RemoveModAsync(mod.Id, Ct))).Message);
        Assert.Single(W.Store.Mods);
        Assert.Empty(W.Engine.Installed);
        await M.RemoveModAsync(mod.Id, ["mine.txt"], Ct);
        Assert.Empty(W.Store.Mods);
    }
}
