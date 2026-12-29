using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class HealthTests : HealthTestBase
{
    private void Find(EnvironmentFindingKind kind, IssueSeverity severity, string message) => W.Inspector.Findings.Add(new EnvironmentFinding(kind, severity, message, [W.Game.RootPath]));

    // ---- how it runs ----

    [Fact]
    public async Task Nothing_to_complain_about_is_said_for_every_area()
    {
        Pak("A");
        var report = await Check();
        Assert.All(report.Items, i => Assert.True(i.Level is HealthLevel.Good or HealthLevel.Info, i.Message));
        Assert.Empty(report.Suspects);
        Assert.Contains("版本号 100", One(report, "找到了游戏").Message);
        One(report, "装进游戏的 1 个文件都在");
        One(report, "不代表它们一定适合");
        One(report, "没有找到日志");
    }

    [Fact]
    public async Task It_changes_nothing_and_publishes_nothing_even_while_the_game_runs()
    {
        Pak("A");
        await Start();
        var state = M.State;
        W.Locator.Running = true;
        W.Locator.Folders[W.Game.RootPath] = W.Game with { BuildId = "200" };
        var published = 0;
        M.StateChanged += (_, _) => published++;
        W.Probe.Clear();

        var report = await M.CheckHealthAsync(Ct);
        One(report, "游戏正在运行");
        One(report, "版本号 200");
        One(report, "1 处改动还没有写进游戏");
        Assert.Same(state, M.State);
        Assert.Equal(0, published);
        Assert.DoesNotContain(W.Probe.Calls, c => c is "engine.Apply" or "engine.RestoreAll" or "engine.RemoveMod" or "engine.SetAside" or "engine.Recover" || c.StartsWith("store."));
        Assert.Equal("100", M.State!.Game!.BuildId);
    }

    [Fact]
    public async Task Other_work_goes_on_while_the_logs_are_read_and_reading_can_be_stopped()
    {
        var mod = Pak("A");
        await Start();
        using var reading = new ManualResetEventSlim();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        W.Logs.WhileReading = ct => { reading.Set(); ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)); ct.ThrowIfCancellationRequested(); };
        var check = M.CheckHealthAsync(stop.Token);
        Assert.True(reading.Wait(TimeSpan.FromSeconds(20), Ct));
        await M.SetEnabledAsync([mod.Id], false).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.False(check.IsCompleted);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);
    }

    [Fact]
    public async Task Without_a_game_every_area_says_that_it_was_not_checked()
    {
        WithoutGame();
        await Start();
        var report = await M.CheckHealthAsync(Ct);
        Assert.Equal(Enum.GetValues<HealthArea>(), report.Items.Select(i => i.Area).Distinct());
        Assert.Equal(HealthLevel.Problem, One(report, "还没有找到游戏").Level);
        Assert.DoesNotContain(report.Items, i => i.Level == HealthLevel.Good && i.Area is HealthArea.Installed or HealthArea.Tools);
        Assert.Contains("游戏：没有找到", report.ForSharing);
    }

    [Fact]
    public async Task An_interrupted_run_is_not_called_good()
    {
        Pak("A");
        W.Engine.Interrupted = new DeploymentResult(0, 0, 0, 0, []);
        W.Locator.Running = true;
        await Start();
        var report = await M.CheckHealthAsync(Ct);
        Assert.Equal(HealthLevel.Problem, Assert.Single(report.Items, i => i.Area == HealthArea.Installed).Level);
        Assert.Empty(report.Suspects);
        Assert.NotNull(W.Engine.Interrupted);
    }

    // ---- the game ----

    [Fact]
    public async Task What_the_environment_check_found_is_said_once()
    {
        Find(EnvironmentFindingKind.GameUpdated, IssueSeverity.Warning, "游戏更新过了。");
        Find(EnvironmentFindingKind.ForeignPak, IssueSeverity.Info, "有别人的 pak。");
        Find(EnvironmentFindingKind.Ue4ssInstalled, IssueSeverity.Info, "游戏里装了 UE4SS。");
        W.Watch.Changed.Add(GameFolders.Fmod + "/Weapons.bank");
        HasUe4ss();
        var report = await Check();
        Assert.Equal((HealthArea.Game, HealthLevel.Warning), (One(report, "游戏更新过了。").Area, One(report, "游戏更新过了。").Level));
        Assert.Equal(HealthLevel.Info, One(report, "有别人的 pak。").Level);
        Assert.Equal((HealthArea.Tools, HealthLevel.Good), (One(report, "游戏里装了 UE4SS。").Area, One(report, "游戏里装了 UE4SS。").Level));
        One(report, "Weapons.bank");
        None(report, "没有发现游戏原来的文件被改过");
    }

    [Theory]
    [InlineData(StockNotCompared.FirstTime, "第一次看这个游戏")]
    [InlineData(StockNotCompared.GameUpdated, "游戏刚更新过")]
    [InlineData(StockNotCompared.SteamRepairs, "它可能还在修复")]
    [InlineData(StockNotCompared.Unreadable, "读不出来")]
    public async Task Game_files_that_were_not_compared_are_not_called_unchanged(StockNotCompared why, string reason)
    {
        W.Watch.NotCompared = why;
        var report = await Check();
        None(report, "没有发现游戏原来的文件被改过");
        var said = One(report, "这次没有比较游戏原来的文件有没有被改过");
        Assert.Equal((HealthArea.Game, HealthLevel.Info), (said.Area, said.Level));
        Assert.Contains(reason, said.Message);
        Assert.Contains("这次没有比较", report.ForSharing);
    }

    [Fact]
    public async Task Compared_game_files_are_called_unchanged_and_a_failed_look_is_not()
    {
        One(await Check(), "没有发现游戏原来的文件被改过");
        W.Probe.FailAt = "watch.Check";
        var report = await M.CheckHealthAsync(Ct);
        None(report, "没有发现游戏原来的文件被改过");
        One(report, "这次没有比较游戏原来的文件有没有被改过");
    }

    [Fact]
    public async Task Paks_of_one_name_in_several_folders_are_listed()
    {
        Mod("A", 2, ("Gun.pak", "X/a"));
        W.Inspector.ForeignPaks.Add(GameFolders.Paks + "/~mods/old/GUN.pak");
        W.Inspector.ForeignPaks.Add(GameFolders.Paks + "/other.pak");
        var found = One(await Check(), "文件名在几个文件夹里都有");
        Assert.Equal((HealthLevel.Warning, 2), (found.Level, found.Details.Count));
    }

    [Fact]
    public async Task Two_of_our_mods_with_a_pak_of_one_name_are_only_mentioned()
    {
        Mod("A", 2, ("Gun.pak", "X/a"));
        Mod("B", 2, ("Gun.pak", "X/b"));
        Assert.Equal(HealthLevel.Info, One(await Check(), "文件名在几个文件夹里都有").Level);
    }

    [Fact]
    public async Task Dlls_of_other_tools_are_named_without_calling_them_bad()
    {
        foreach (var file in new[] { "version.dll", "dwmapi.dll", "dsound.dll", "steam_api64.dll" }) Put(Win64 + file);
        var tools = One(await Check(), "别的工具放的 dll");
        Assert.Equal(HealthLevel.Info, tools.Level);
        Assert.EndsWith("version.dll", Assert.Single(tools.Details));
    }

    // ---- what is installed ----

    [Fact]
    public async Task Files_that_are_gone_or_changed_in_the_game_are_reported()
    {
        Pak("A");
        await Start();
        await Apply();
        var target = W.Engine.Installed.Keys.Single();
        W.Engine.Drift.Add(new DriftedFile(target, DriftKind.Missing, "A"));
        W.Engine.Drift.Add(new DriftedFile(Target(GameFolders.Fmod + "/Weapons.bank"), DriftKind.Changed, "B"));
        W.Engine.Drift.Add(new DriftedFile(Target(GameFolders.Fmod + "/UI.bank"), DriftKind.BackupMissing, "B") { FixedByApply = false });
        var report = await M.CheckHealthAsync(Ct);
        var gone = One(report, "1 个装进游戏的文件不见了");
        Assert.Equal((HealthLevel.Problem, (Guid?)W.State.Mods[0].Mod.Id), (gone.Level, gone.ModId));
        Assert.Contains("A.pak  (A)", Assert.Single(gone.Details));
        Assert.Equal(HealthLevel.Warning, One(report, "和安装时不一样了").Level);
        One(report, "备份找不到了");
        None(report, "个文件都在");
    }

    [Fact]
    public async Task Files_that_are_gone_from_the_library_are_reported_for_enabled_mods_only()
    {
        // The sound is not needed: another mod brings one of that name.
        var gone = Mod("Gone", 2, ("a.bank", "a"), ("b.pak", "X/b"));
        Mod("Winner", 3, ("a.bank", "winner"));
        var needed = Mod("Needed", 4, ("d.pak", "X/d"));
        var off = W.Store.Seed("Off", false, ("c.pak", "X/c"));
        await Start();
        await Apply();
        File.Delete(W.Store.GetSourcePath(gone, gone.Files[0]));
        File.WriteAllText(W.Store.GetSourcePath(gone, gone.Files[1]), "X/longer than before");
        File.Delete(W.Store.GetSourcePath(off, off.Files[0]));
        File.Delete(W.Store.GetSourcePath(needed, needed.Files[0]));
        var report = await M.CheckHealthAsync(Ct);
        var facts = One(report, "mod 库里“Gone”少了 1 个文件");
        Assert.Equal((HealthLevel.Warning, (Guid?)gone.Id), (facts.Level, facts.ModId));
        Assert.Equal(["a.bank"], facts.Details);
        Assert.Contains("d.pak", One(report, "“Needed”没有装进游戏").Message);
        None(report, "“Off”");
        None(report, "b.pak");
    }

    // ---- the mods ----

    [Fact]
    public async Task A_mod_that_is_not_installed_leads_to_it()
    {
        var script = Script("Foo");
        var report = await Check();
        var blocked = One(report, "“Foo”没有装进游戏");
        Assert.Equal((HealthLevel.Problem, (Guid?)script.Id), (blocked.Level, blocked.ModId));
        Assert.Equal(HealthLevel.Problem, One(report, "1 个启用的 mod 需要 UE4SS").Level);
        None(report, "都装进了游戏");
    }

    [Fact]
    public async Task Conflicts_are_only_counted()
    {
        Mod("A", 2, ("a.pak", "X/same"));
        Mod("B", 2, ("b.pak", "X/same"));
        var report = await Check();
        Assert.Equal(HealthLevel.Info, One(report, "有 1 处冲突").Level);
        Assert.Contains("B 盖过 A：1 个文件，例如 X/same", report.ForSharing);
    }

    [Fact]
    public async Task A_sound_that_replaces_nothing_probably_has_no_effect()
    {
        var old = Mod("Old menu", 2, ("MainMenu.bank", "x"));
        Mod("Guns", 2, ("Weapons.bank", "x"));
        Mod("Mixed", 2, ("Gone.bank", "x"), ("mixed.pak", "X/m"));
        Mod("Ronbank sound", 2, ("ModBanks/New.bank", "x"));
        // Kept by the engine when ours was put in its place.
        W.Engine.Backups.Add(Target(GameFolders.Fmod + "/Weapons.bank"));
        await Start();
        await Apply();
        foreach (var target in W.Engine.Installed.Keys) Put(target.RelativePath);

        var report = await M.CheckHealthAsync(Ct);
        var item = One(report, "“Old menu”替换的声音或视频");
        Assert.Equal((HealthLevel.Warning, (Guid?)old.Id), (item.Level, item.ModId));
        Assert.Equal([GameFolders.Fmod + "/MainMenu.bank"], item.Details);
        Assert.Equal(HealthLevel.Info, One(report, "“Mixed”有 1 个声音或视频").Level);
        None(report, "“Guns”");
        None(report, "“Ronbank sound”替换");

        // ronbank also plays banks the game does not know.
        W.Inspector.RonbankByOthers = RonbankFound.ByHand;
        None(await M.CheckHealthAsync(Ct), "没有对应的原文件");
    }

    [Fact]
    public async Task A_sound_that_is_not_applied_yet_is_compared_with_the_file_of_the_game()
    {
        Mod("Guns", 2, ("Weapons.bank", "x"));
        Mod("Old menu", 2, ("MainMenu.bank", "x"));
        Put(GameFolders.Fmod + "/Weapons.bank");
        var report = await Check(apply: false);
        One(report, "“Old menu”替换");
        None(report, "“Guns”");
    }

    // ---- the tools ----

    [Theory]
    [InlineData(RonbankFound.None, HealthLevel.Warning, "点“下载 ronbank”")]
    [InlineData(RonbankFound.OtherTool, HealthLevel.Warning, "dsound.dll 是别的工具的")]
    [InlineData(RonbankFound.ByHand, HealthLevel.Good, "游戏里有 ronbank")]
    public async Task The_state_of_ronbank_is_told(RonbankFound found, HealthLevel level, string part)
    {
        Mod("Sound", 2, ("ModBanks/New.bank", "x"));
        W.Inspector.RonbankByOthers = found;
        Assert.Equal((HealthArea.Tools, level), (One(await Check(), part).Area, One(await M.CheckHealthAsync(Ct), part).Level));
    }

    [Theory]
    [InlineData(ReShadeFound.None, HealthLevel.Warning, "点“下载 ReShade”")]
    [InlineData(ReShadeFound.OtherTool, HealthLevel.Warning, "dxgi.dll 是别的工具的")]
    [InlineData(ReShadeFound.ByHand, HealthLevel.Good, "游戏里有 ReShade 6.9.1，不是管理器装的")]
    public async Task The_state_of_ReShade_is_told(ReShadeFound found, HealthLevel level, string part)
    {
        Mod("Look", 2, ("Presets/look.ini", "Techniques="));
        W.Inspector.ReShadeByOthers = found;
        if (found == ReShadeFound.ByHand) W.Logs.Value = GameLogs.None with { ReShade = new ReShadeLog(LastRun, "6.9.1", [], []) };
        var report = await Check();
        Assert.Equal((HealthArea.Tools, level), (One(report, part).Area, One(report, part).Level));
        Assert.Contains("画面预设", report.ForSharing);
    }

    [Fact]
    public async Task Effects_that_did_not_compile_are_one_entry_and_no_suspect()
    {
        const string shaders = @"D:\Game\ReadyOrNot\Binaries\Win64\reshade-shaders\Shaders\";
        var pack = Mod("Pack", 2, ("Shaders/Bad.fx", "x"), ("Shaders/sub/Worse.fx", "x"));
        Mod("Fresh", 0, ("Shaders/New.fx", "x"));
        W.Inspector.ReShadeByOthers = ReShadeFound.ByHand;
        W.Logs.Value = GameLogs.None with { ReShade = new ReShadeLog(LastRun, "6.9.1", [(shaders + "bad.fx", "line 1"), (shaders + @"sub\Worse.fx", "line 2"), (shaders + "New.fx", "old")], [("lut.png", "line 3")]) };
        var report = await Check();
        var found = One(report, "没有编译成功");
        Assert.Equal((HealthArea.LastRun, HealthLevel.Warning, pack.Id), (found.Area, found.Level, found.ModId));
        Assert.Contains("有 2 个效果", found.Message);
        Assert.Contains("“Pack”", found.Message);
        Assert.Contains("1 张图片", found.Message);
        Assert.Equal(["line 1", "line 2", "line 3"], found.Details);
        Assert.Equal("Fresh", Assert.Single(One(report, "在那之后才装上").Details));
        Assert.Empty(report.Suspects);

        // One of a stranger: nobody is named as the only one.
        W.Logs.Value = GameLogs.None with { ReShade = new ReShadeLog(LastRun, null, [(shaders + "Hand.fx", "line 1")], []) };
        var strange = One(await M.CheckHealthAsync(Ct), "没有编译成功");
        Assert.Equal((HealthLevel.Info, null), (strange.Level, strange.ModId));
        W.Logs.Value = GameLogs.None with { ReShade = new ReShadeLog(LastRun, null, [], []) { UnknownTechniques = [("Gone@Gone.fx", "line 1"), ("Again@Gone.fx", "line 2"), ("Now@new.fx", "line 3")] } };
        // New.fx came after that run.
        var unknown = One(await M.CheckHealthAsync(Ct), "没有找到：Gone.fx。");
        Assert.Equal((HealthLevel.Info, 2), (unknown.Level, unknown.Details.Count));
        // A log that is only left over says nothing.
        W.Inspector.ReShadeByOthers = ReShadeFound.None;
        None(await M.CheckHealthAsync(Ct), "没有找到：Gone.fx");
    }

    [Fact]
    public async Task Effects_that_lack_a_standard_shader_say_what_to_do_and_later_that_it_is_done()
    {
        const string shaders = @"E:\Ready Or Not\ReadyOrNot\Binaries\Win64\reshade-shaders\Shaders\CX4\";
        var look = Mod("Bodycam", 3, ("Shaders/CX4/One.fx", "x"), ("Shaders/CX4/Two.fx", "x"), ("Shaders/CX4/Three.fx", "x"));
        await M.StartAsync(Ct);
        W.StandardFailure = new ManagerException("现在连不上 GitHub。");
        await Assert.ThrowsAsync<ManagerException>(() => M.DownloadReShadeAsync(null, Ct));
        await M.ApplyAsync(null, Ct);
        GameLogs Log(DateTimeOffset at, params (string Effect, string File)[] lacking) => GameLogs.None with
        {
            ReShade = new ReShadeLog(at, "6.9.1", [.. lacking.Select(l => (shaders + l.Effect, "line of " + l.Effect))], []) { MissingIncludes = lacking.ToDictionary(l => shaders + l.Effect, l => l.File) },
        };
        W.Logs.Value = Log(DateTimeOffset.UtcNow.AddMinutes(1), ("One.fx", "ReShade.fxh"), ("Two.fx", "ReShadeUI.fxh"), ("Three.fx", @"sub\Own.fxh"));
        var found = One(await M.CheckHealthAsync(Ct), "没有编译成功");
        Assert.Equal((HealthLevel.Warning, look.Id), (found.Level, found.ModId));
        Assert.Contains("其中 2 个是因为缺 ReShade 的公共着色器（ReShade.fxh、ReShadeUI.fxh）。请在主界面点“下载 ReShade”补上", found.Message);
        Assert.Contains("另有 1 个缺少要用的文件：Own.fxh。", found.Message);
        Assert.DoesNotContain("有没有更新", found.Message);

        // Everything was fetched after that run.
        W.Logs.Value = Log(DateTimeOffset.UtcNow, ("One.fx", "ReShade.fxh"), ("Two.fx", "ReShadeUI.fxh"));
        await Task.Delay(20, Ct);
        W.StandardFailure = null;
        await M.DownloadReShadeAsync(null, Ct);
        await M.ApplyAsync(null, Ct);
        found = One(await M.CheckHealthAsync(Ct), "没有编译成功");
        Assert.Equal(HealthLevel.Info, found.Level);
        Assert.Contains("已经补上了", found.Message);
    }

    // ---- the last run ----

    [Fact]
    public async Task Scripts_that_did_not_start_are_named()
    {
        HasUe4ss();
        Script("Runs");
        var idle = Script("Idle");
        Script("New", daysAgo: 0);
        Logs(Ue4ss(["runs", "Keybinds"]));
        var report = await Check();
        var item = One(report, "日志里没有“Idle”的脚本启动的记录");
        Assert.Equal((HealthLevel.Warning, (Guid?)idle.Id), (item.Level, item.ModId));
        One(report, "1 个脚本类 mod 都启动了");
        // Installed after the log was written: nothing can be said.
        Assert.Equal(["New"], One(report, "在那之后才装上或更新的").Details);
        None(report, "“New”的脚本");
    }

    [Fact]
    public async Task The_time_a_file_came_into_the_game_counts_too()
    {
        HasUe4ss();
        Script("Foo", daysAgo: 100);
        Logs(Ue4ss(["Keybinds"], Lua("Foo", "attempt to call a nil value")));
        await Start();
        await Apply();
        // Imported long ago, enabled only after the last run.
        foreach (var target in W.Engine.Installed.Keys) Put(target.RelativePath);
        var report = await M.CheckHealthAsync(Ct);
        One(report, "在那之后才装上或更新的");
        None(report, "报了");
        Assert.Empty(report.Suspects);
    }

    [Fact]
    public async Task Errors_are_assigned_to_mods_or_left_open()
    {
        HasUe4ss();
        var foo = Script("Foo");
        Logs(Ue4ss(["Foo"], Lua("Foo", "attempt to index a nil value"), Lua("Stranger", "attempt to index a nil value"), new Ue4ssError(null, "Fatal Error: x")));
        var report = await Check();
        var item = One(report, "“Foo”的脚本报了 1 种错误");
        Assert.Equal((HealthLevel.Warning, (Guid?)foo.Id), (item.Level, item.ModId));
        Assert.Equal(2, One(report, "还有 2 种报错，对不上").Details.Count);
        None(report, "没有认出报错");
    }

    [Fact]
    public async Task How_often_an_error_came_is_told()
    {
        HasUe4ss();
        Script("Foo");
        Logs(Ue4ss(["Foo"], Lua("Foo", "attempt to index a nil value") with { Count = 3 }));
        var report = await Check();
        var item = One(report, "“Foo”的脚本报了 1 种错误");
        Assert.DoesNotContain("拖慢", item.Message);
        Assert.StartsWith("（出现了 3 次）[Lua] Error:", Assert.Single(item.Details));
        Assert.StartsWith("（出现了 3 次）", Assert.Single(Assert.Single(report.Suspects).Lines));
        Assert.Contains("（出现了 3 次）[Lua] Error:", report.ForSharing);

        Logs(Ue4ss(["Foo"], Lua("Foo", "attempt to index a nil value") with { Count = 9000 }));
        Assert.Contains("出现了 9000 次，可能每一帧都在报，会拖慢游戏", One(await M.CheckHealthAsync(Ct), "“Foo”的脚本报了").Message);
    }

    [Fact]
    public async Task Another_version_than_the_host_is_no_fault_of_the_mod()
    {
        HasUe4ss();
        var foo = Script("Syringe");
        Script("Updated", daysAgo: 0);
        const string line = "[Lua] [Syringe] Host runs Syringe v1_4_2, you run v1.5.0.";
        Logs(Ue4ss(["Syringe"]) with { Clashes = [new("Syringe", "1.4.2", "1.5.0", line), new(null, "2.0", "3.0", "x"), new("Updated", "7.0", "8.0", "y")] });
        var report = await Check();
        var item = One(report, "你和房主的“Syringe”版本不同（房主 1.4.2，你 1.5.0）");
        Assert.Equal((HealthArea.LastRun, HealthLevel.Warning, (Guid?)foo.Id), (item.Area, item.Level, item.ModId));
        Assert.Equal([line], item.Details);
        Assert.Null(One(report, "有一个 mod 的版本不同（房主 2.0，你 3.0）").ModId);
        None(report, "房主 7.0");
        Assert.Empty(report.Suspects);
        Assert.Contains("房主 1.4.2，你 1.5.0", report.ForSharing);
    }

    [Fact]
    public async Task Remarks_are_one_note_and_blame_nobody()
    {
        HasUe4ss();
        Script("Foo");
        Script("Updated", daysAgo: 0);
        Logs(Ue4ss(["Foo"]) with { Remarks = [new("Foo", "[Lua] [Foo] ERROR could not find the bone") { Count = 4 }, new(null, "[Lua::Registry::get_function_ref] Ref was not function"), new("Updated", "[Lua] [Updated] failed to load x")] });
        var report = await Check();
        var item = One(report, "有 2 种提示或警告");
        Assert.Equal((HealthLevel.Info, (Guid?)null), (item.Level, item.ModId));
        Assert.Equal(["“Foo”自己写的：（出现了 4 次）[Lua] [Foo] ERROR could not find the bone", "[Lua::Registry::get_function_ref] Ref was not function"], item.Details);
        Assert.DoesNotContain("改了名", item.Message);
        Assert.Empty(report.Suspects);
        Assert.Contains("Ref was not function", report.ForSharing);

        Logs(Ue4ss(["Foo"]) with { Remarks = [new(null, "[RegisterHook] Tried to register a hook but no UFunction with the specified name was found.")] });
        Assert.Contains("多半是游戏更新后改了名", One(await M.CheckHealthAsync(Ct), "有 1 种提示或警告").Message);
    }

    // ---- keeping logs ----

    [Fact]
    public async Task The_log_is_kept_at_the_start_and_before_the_game_starts()
    {
        Pak("A");
        var kept = new SemaphoreSlim(0);
        var before = new List<int>();
        W.Logs.OnKeep = game => { Assert.Equal(W.Game.RootPath, game.RootPath); before.Add(W.Locator.Launched + W.Engine.Applies); kept.Release(); };
        await Start();
        Assert.True(await kept.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        await M.ApplyAndLaunchAsync(null, Ct);
        Assert.Equal([0, 0], before);
        Assert.Equal((1, 1), (W.Locator.Launched, W.Engine.Applies));

        // A check only looks.
        await M.CheckHealthAsync(Ct);
        await M.RefreshAsync(Ct);
        Assert.Equal(2, before.Count);
    }

    [Fact]
    public async Task While_the_game_runs_nothing_is_kept()
    {
        var kept = false;
        W.Logs.OnKeep = _ => kept = true;
        W.Locator.Running = true;
        await Start();
        await Assert.ThrowsAsync<ManagerException>(() => M.ApplyAndLaunchAsync(null, Ct));
        Assert.False(kept);
    }

    [Fact]
    public async Task A_copy_that_hangs_or_fails_holds_nothing_up()
    {
        using var never = new ManualResetEventSlim();
        W.Logs.OnKeep = _ => never.Wait(TimeSpan.FromSeconds(30));
        await Start().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await M.ApplyAndLaunchAsync(null, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(1, W.Locator.Launched);
        never.Set();

        W.Logs.OnKeep = _ => throw new IOException("full");
        await M.ApplyAndLaunchAsync(null, Ct);
        Assert.Equal(2, W.Locator.Launched);
    }

    [Fact]
    public async Task Kept_logs_are_mentioned_with_where_they_are()
    {
        Pak("A");
        W.Logs.Value = new GameLogs(null, null, []) { Earlier = [new Ue4ssLog(LastRun, "4.0.0", [], [])] };
        var report = await Check();
        Assert.Contains("只留在这台电脑上", One(report, "另外存有之前 1 次运行").Message);
        One(report, "游戏上次运行到");
    }

    [Fact]
    public async Task Sounds_that_were_not_loaded_are_named()
    {
        var sound = Mod("Sound", 2, ("ModBanks/New.bank", "x"));
        W.Inspector.RonbankByOthers = RonbankFound.ByHand;
        Logs(ronbank: new RonbankLog(LastRun, [@"ModBanks\Fine.bank"], [(@"ModBanks\New.bank", @"fail ModBanks\New.bank (could not read file)"), ("Other.bank", "skip Other.bank (not a valid RIFF FEV bank)")]));
        var report = await Check();
        Assert.Equal(sound.Id, One(report, "“Sound”有 1 个声音文件没有加载").ModId);
        One(report, "ronbank 加载了 1 个声音文件");
        One(report, "对不上列表里启用的 mod");
    }

    [Fact]
    public async Task A_crash_is_told_with_a_way_to_find_the_reason()
    {
        for (var n = 0; n < 5; n++) Pak("A" + n);
        Logs(crashes: [Crash(1), Crash(5), Crash(9, place: "B")]);
        var report = await Check();
        var crash = One(report, "游戏上次闪退是");
        Assert.Equal(HealthLevel.Warning, crash.Level);
        Assert.Contains("最近 3 次闪退里，有 2 次在同一个地方。闪退不一定和 mod 有关。", crash.Message);
        Assert.Equal(5, One(report, "每次停用一半").Details.Count);
        Assert.Empty(report.Suspects);

        // Played again since then.
        Logs(ue4ss: new Ue4ssLog(Now, "4.0.0", ["Keybinds"], []), crashes: [Crash(1)]);
        report = await M.CheckHealthAsync(Ct);
        Assert.Equal(HealthLevel.Info, One(report, "之后又运行过").Level);
        None(report, "每次停用一半");
    }
}
