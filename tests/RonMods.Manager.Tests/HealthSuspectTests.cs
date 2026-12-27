using RonMods.Contracts;

namespace RonMods.Manager.Tests;

/// <summary>To blame the wrong mod is worse than to say nothing: every rule also has cases in which it must stay silent.</summary>
public class HealthSuspectTests : HealthTestBase
{
    private async Task<HealthSuspect> Only()
    {
        var suspect = Assert.Single((await Check()).Suspects);
        Assert.All(new[] { suspect.Name, suspect.Problem, suspect.Evidence, suspect.Advice }, t => Assert.NotEqual("", t));
        return suspect;
    }

    private async Task Nobody() => Assert.Empty((await Check()).Suspects);

    private static string[] Stack(params string[] inner) => [.. inner, Exe, Exe, "KERNEL32"];

    // ---- scripts ----

    [Theory]
    [InlineData("attempt to index a nil value (global 'x')", "多半是游戏更新后它没有跟上")]
    [InlineData("attempt to call a nil value (field 'Get')", "多半是游戏更新后它没有跟上")]
    [InlineData("[RegisterHook] Tried to register a hook but no UFunction with the specified name was found.", "游戏功能没有找到")]
    [InlineData("module 'socket.core' not found:", "找不到要用的文件“socket.core”")]
    [InlineData("'end' expected near <eof>", "读不懂")]
    [InlineData("unexpected symbol near '}'", "读不懂")]
    [InlineData("bad argument #1 to 'pairs' (table expected, got number)", "运行到一半出错")]
    [InlineData("stack overflow", "内存用完")]
    [InlineData("my own words", "认不出是什么问题")]
    public async Task A_script_error_names_the_mod_and_what_is_wrong(string message, string problem)
    {
        HasUe4ss();
        var foo = Script("Foo");
        Script("Bar");
        Logs(Ue4ss(["Foo", "Bar"], Lua("Foo", message)));
        var suspect = await Only();
        Assert.Equal(((Guid?)foo.Id, "Foo", SuspectConfidence.Likely), (suspect.ModId, suspect.Name, suspect.Confidence));
        Assert.Contains(problem, suspect.Problem);
        Assert.Contains("有 1 种报错写着它的文件", suspect.Evidence);
        Assert.Contains(message, Assert.Single(suspect.Lines));
    }

    [Fact]
    public async Task A_dll_that_was_not_loaded_is_told()
    {
        HasUe4ss();
        var foo = Native("Foo");
        Logs(Ue4ss(["Keybinds"], new Ue4ssError("Foo", @"Failed to load dll <" + Mods + @"Foo\dlls\main.dll> for mod Foo, because: error 126")));
        var suspect = await Only();
        Assert.Equal(foo.Id, suspect.ModId);
        Assert.Contains("和现在的 UE4SS 版本不合", suspect.Problem);
        Assert.Contains("杀毒软件", suspect.Advice);
    }

    [Fact]
    public async Task An_error_of_nobody_in_the_list_or_from_before_the_mod_blames_nobody()
    {
        HasUe4ss();
        Script("Foo", daysAgo: 0);
        var off = Script("Off");
        await Start();
        await M.SetEnabledAsync([off.Id], false);
        Logs(Ue4ss(["Foo"],
            Lua("Foo", "attempt to index a nil value"), Lua("Off", "attempt to index a nil value"), Lua("Stranger", "attempt to index a nil value"), Lua("BPModLoaderMod", "attempt to index a nil value"),
            new Ue4ssError(null, "Fatal Error: PS scan timed out")));
        await Nobody();
    }

    [Fact]
    public async Task A_text_the_mod_printed_itself_is_no_evidence()
    {
        HasUe4ss();
        Script("Foo");
        Logs(Ue4ss(["Foo"], new Ue4ssError("Foo", "[Lua] [Foo] Error: no config file, using defaults")));
        var report = await Check();
        Assert.Empty(report.Suspects);
        One(report, "“Foo”的脚本报了 1 种错误");
    }

    [Fact]
    public async Task The_advice_knows_about_a_new_version()
    {
        HasUe4ss();
        var foo = Script("Foo");
        W.Store.UpdateMod(foo with { Source = foo.Source with { NexusModId = 9028 } });
        Logs(Ue4ss(["Foo"], Lua("Foo", "attempt to index a nil value")));
        Assert.Contains("到它的 Nexus 页面看看有没有新版", (await Only()).Advice);
    }

    // ---- sounds ----

    [Theory]
    [InlineData(@"fail ModBanks\New.bank [memory] (FMOD err=70)", "重复")]
    [InlineData(@"skip ModBanks\New.bank (GUID/FSB collision outside ModBanks)", "重复")]
    [InlineData(@"skip ModBanks\New.bank (not a valid RIFF FEV bank)", "可能坏了")]
    [InlineData(@"fail ModBanks\New.bank (could not read file)", "可能坏了")]
    [InlineData(@"fail ModBanks\New.bank [memory] (FMOD err=700)", "认不出是什么原因")]
    public async Task A_sound_that_was_not_loaded_names_the_mod(string line, string problem)
    {
        var sound = Mod("Sound", 2, ("ModBanks/New.bank", "x"));
        Mod("Other", 2, ("ModBanks/Other.bank", "x"));
        W.Inspector.RonbankByOthers = RonbankFound.ByHand;
        Logs(ronbank: new RonbankLog(LastRun, [], [(@"ModBanks\New.bank", line)]));
        var suspect = await Only();
        Assert.Equal(((Guid?)sound.Id, SuspectConfidence.Likely), (suspect.ModId, suspect.Confidence));
        Assert.Contains(problem, suspect.Problem);
    }

    [Theory]
    [InlineData(@"ModBanks\New.bank", @"fail ModBanks\New.bank (FMOD_Studio_System_LoadBankMemory unavailable)", 2)]
    [InlineData(@"ModBanks\Stranger.bank", @"fail ModBanks\Stranger.bank [memory] (FMOD err=70)", 2)]
    [InlineData(@"ModBanks\New.bank", @"fail ModBanks\New.bank [memory] (FMOD err=70)", 0)]
    public async Task A_sound_that_is_not_the_reason_blames_nobody(string bank, string line, double daysAgo)
    {
        Mod("Sound", daysAgo, ("ModBanks/New.bank", "x"));
        W.Inspector.RonbankByOthers = RonbankFound.ByHand;
        Logs(ronbank: new RonbankLog(LastRun, [], [(bank, line)]));
        await Nobody();
    }

    // ---- crashes: what the game says ----

    [Theory]
    [InlineData("Unrecoverable D3D12 device being lost. (Error: 0x887A0006 - 'HUNG')", "显卡")]
    [InlineData("LowLevelFatalError: D3D device removed", "显卡")]
    [InlineData("DXGI_ERROR_DEVICE_HUNG", "显卡")]
    [InlineData("GPU crash", "显卡")]
    [InlineData("Out of video memory trying to allocate a rendering resource", "显卡")]
    [InlineData("Ran out of memory allocating 65536 bytes", "内存不足")]
    [InlineData("Corrupt data found, please verify your installation.", "游戏或 mod 的文件")]
    [InlineData("IoStore: could not read a block", "游戏或 mod 的文件")]
    public async Task What_the_game_says_itself_is_no_mod(string message, string name)
    {
        Pak("A", daysAgo: 0.1);
        Logs(crashes: [Crash(1, message)]);
        var suspect = await Only();
        Assert.Equal(((Guid?)null, name), (suspect.ModId, suspect.Name));
        Assert.Equal([message], suspect.Lines);
    }

    [Theory]
    [InlineData("Unhandled Exception: EXCEPTION_ACCESS_VIOLATION reading address 0x00000000000003d0")]
    [InlineData("Heap corruption detected")]
    [InlineData("Assertion failed: Package->IsValid()")]
    [InlineData("Audio device removed")]
    [InlineData("Pakistan level was not found")]
    [InlineData("")]
    public async Task Other_messages_say_nothing(string message)
    {
        Pak("A");
        Logs(crashes: [Crash(1, message)]);
        await Nobody();
    }

    [Fact]
    public async Task The_game_may_say_that_there_was_no_memory_left()
    {
        Logs(crashes: [Crash(1, "Unhandled Exception") with { OutOfMemory = true }]);
        Assert.Equal("内存不足", (await Only()).Name);
    }

    [Fact]
    public async Task A_damaged_pak_that_is_named_leads_to_its_mod()
    {
        var gun = Pak("Gun");
        Pak("Other");
        Logs(crashes: [Crash(1, @"Corrupt data in pak file D:\Game\ReadyOrNot\Content\Paks\~mods\0001-Gun\Gun.pak")]);
        var suspect = await Only();
        Assert.Equal(((Guid?)gun.Id, SuspectConfidence.Likely), (suspect.ModId, suspect.Confidence));
        Assert.Contains("再导入一次", suspect.Advice);
    }

    // ---- crashes: whose code ----

    [Fact]
    public async Task The_dll_in_which_it_crashed_is_named()
    {
        HasUe4ss();
        var syringe = Native("Syringe");
        Script("Other");
        Logs(crashes: [Crash(1, stack: Stack("ntdll", "main", "UE4SS")), Crash(3, place: "B", stack: Stack("main")), Crash(5, place: "C")]);
        var suspect = await Only();
        Assert.Equal(((Guid?)syringe.Id, SuspectConfidence.Likely), (suspect.ModId, suspect.Confidence));
        Assert.Contains("最近 3 次闪退里，有 2 次的记录里有它的 main.dll", suspect.Evidence);
    }

    [Fact]
    public async Task A_dll_further_out_is_only_a_guess_and_is_dropped_after_a_run_without_a_crash()
    {
        HasUe4ss();
        Native("Syringe");
        Logs(crashes: [Crash(1, stack: Stack(Exe, Exe, Exe, Exe, "main"))]);
        var suspect = await Only();
        Assert.Equal(SuspectConfidence.Possible, suspect.Confidence);
        Assert.Contains("只是猜测", suspect.Problem);

        Logs(new Ue4ssLog(Now, "4.0.0", ["Syringe"], []), crashes: [Crash(1, stack: Stack(Exe, Exe, Exe, Exe, "main"))]);
        Assert.Empty((await M.CheckHealthAsync(Ct)).Suspects);
    }

    [Fact]
    public async Task A_dll_name_that_several_have_blames_nobody()
    {
        HasUe4ss();
        Native("One");
        Native("Two");
        Logs(crashes: [Crash(1, stack: Stack("main"))]);
        await Nobody();
    }

    [Fact]
    public async Task A_dll_the_player_put_there_makes_the_name_unclear()
    {
        HasUe4ss();
        Native("One");
        Put(Win64 + "ue4ss/Mods/ByHand/dlls/main.dll");
        Logs(crashes: [Crash(1, stack: Stack("main"))]);
        await Nobody();
    }

    [Fact]
    public async Task One_frame_of_ue4ss_means_nothing()
    {
        // As in two real crashes: UE4SS hangs on every frame of the game.
        HasUe4ss();
        Script("Foo");
        var stack = Enumerable.Repeat(Exe, 16).Append("UE4SS").Concat(Enumerable.Repeat(Exe, 6)).Append("KERNEL32").ToArray();
        Logs(crashes: [Crash(1, stack: stack), Crash(1.3, stack: stack)]);
        await Nobody();
        Logs(crashes: [Crash(1, stack: Stack(Exe, "UE4SS"))]);
        Assert.Empty((await M.CheckHealthAsync(Ct)).Suspects);
    }

    [Fact]
    public async Task A_crash_in_the_middle_of_ue4ss_names_no_mod()
    {
        HasUe4ss();
        Script("Foo", daysAgo: 0.1);
        Logs(crashes: [Crash(1, stack: [Exe, .. Enumerable.Repeat("UE4SS", 24)])]);
        var suspect = await Only();
        Assert.Equal(((Guid?)null, SuspectConfidence.Possible), (suspect.ModId, suspect.Confidence));
        Assert.Contains("看不出是哪一个", suspect.Problem);

        // Not in the game any more.
        W.Inspector.ByOthers = Ue4ssState.None;
        Assert.Empty((await M.CheckHealthAsync(Ct)).Suspects);
    }

    [Fact]
    public async Task The_graphics_driver_is_named()
    {
        Pak("A", daysAgo: 0.1);
        Logs(crashes: [Crash(1, stack: Stack("KERNELBASE", "nvwgf2umx"))]);
        var suspect = await Only();
        Assert.Equal((null, "显卡驱动", SuspectConfidence.Possible), (suspect.ModId, suspect.Name, suspect.Confidence));
    }

    [Fact]
    public async Task A_crash_in_a_part_of_the_game_that_no_mod_touches_blames_nobody()
    {
        Pak("A", daysAgo: 0.1);
        Logs(crashes: [Crash(1, stack: Stack("EOSSDK-Win64-Shipping", "EOSSDK-Win64-Shipping"))]);
        await Nobody();
    }

    // ---- crashes: the log of that run ----

    /// <summary>The game crashed 30 hours ago and was played again since then.</summary>
    private void CrashedBefore(double logHoursAgo, GameCrash crash, params Ue4ssError[] errors) => W.Logs.Value = new GameLogs(Ue4ss(["Foo"]), null, [crash])
    {
        Earlier = [new Ue4ssLog(Now.AddHours(-2), "4.0.0", ["Foo"], []), new Ue4ssLog(Now.AddHours(-logHoursAgo), "4.0.0", ["Foo"], errors), new Ue4ssLog(Now.AddHours(-60), "4.0.0", ["Foo"], [Lua("Foo", "stack overflow")])],
    };

    [Fact]
    public async Task The_kept_log_of_the_run_that_crashed_gives_a_guess()
    {
        HasUe4ss();
        var foo = Script("Foo");
        CrashedBefore(30.03, Crash(30), Lua("Foo", "attempt to index a nil value"));
        var suspect = await Only();
        Assert.Equal(((Guid?)foo.Id, SuspectConfidence.Possible), (suspect.ModId, suspect.Confidence));
        Assert.Contains("只是猜测", suspect.Problem);
        Assert.Contains($"游戏在 {HealthCheck.When(Now.AddHours(-30))} 闪退过", suspect.Evidence);
        Assert.Contains("attempt to index", Assert.Single(suspect.Lines));
    }

    public static TheoryData<string, double, GameCrash> NotOfThatCrash => new()
    {
        { "another run", 31, Crash(30) },
        { "the run after it", 29.9, Crash(30) },
        { "the graphics card", 30.03, Crash(30, "GPU crash") },
        { "no memory", 30.03, Crash(30) with { OutOfMemory = true } },
        { "another part", 30.03, Crash(30, stack: Stack("EOSSDK-Win64-Shipping")) },
        { "too long ago", 24 * 20 + 0.03, Crash(24 * 20) },
    };

    [Theory]
    [MemberData(nameof(NotOfThatCrash), DisableDiscoveryEnumeration = true)]
    public async Task A_kept_log_that_does_not_belong_to_the_crash_says_nothing(string why, double logHoursAgo, GameCrash crash)
    {
        Assert.NotEmpty(why);
        HasUe4ss();
        Script("Foo", daysAgo: 100);
        CrashedBefore(logHoursAgo, crash, Lua("Foo", "attempt to index a nil value"));
        await Nobody();
    }

    [Fact]
    public async Task A_mod_that_was_changed_after_the_crash_is_not_blamed_for_it()
    {
        HasUe4ss();
        Script("Foo", daysAgo: 1);
        CrashedBefore(30.03, Crash(30), Lua("Foo", "attempt to index a nil value"));
        await Nobody();
    }

    // ---- crashes: the time ----

    [Fact]
    public async Task A_crash_that_came_with_a_mod_makes_it_a_guess()
    {
        Pak("Old", daysAgo: 30);
        var added = Pak("New", daysAgo: 0.25);
        Logs(crashes: [Crash(1, after: 0), Crash(2, after: 0), Crash(200, place: "B")]);
        var suspect = await Only();
        Assert.Equal(((Guid?)added.Id, SuspectConfidence.Possible), (suspect.ModId, suspect.Confidence));
        Assert.Contains("启动阶段", suspect.Problem);
        Assert.Contains("只是猜测", suspect.Problem);
        Assert.Contains("只是时间吻合", suspect.Evidence);
    }

    public static TheoryData<string, GameCrash[]> NotTheMod => new()
    {
        { "there before the mod", [Crash(1), Crash(30)] },
        { "long after it", [Crash(-0.01)] },
        { "place unknown", [Crash(1, place: "")] },
        { "older ones unknown", [.. Enumerable.Range(1, 10).Select(n => Crash(1 + n / 100.0))] },
    };

    [Theory]
    [MemberData(nameof(NotTheMod), DisableDiscoveryEnumeration = true)]
    public async Task The_time_does_not_fit(string why, GameCrash[] crashes)
    {
        Pak("New", daysAgo: why == "long after it" ? 1.5 : 0.25);
        Logs(crashes: crashes);
        await Nobody();
    }

    [Fact]
    public async Task Many_new_mods_at_once_are_no_trace()
    {
        for (var n = 0; n < 4; n++) Pak("New" + n, daysAgo: 0.25);
        Logs(crashes: [Crash(1)]);
        await Nobody();
    }

    [Fact]
    public async Task A_new_sound_does_not_bring_the_game_down()
    {
        Mod("Sound", 0.25, ("Weapons.bank", "x"));
        Logs(crashes: [Crash(1)]);
        await Nobody();
    }

    [Fact]
    public async Task A_game_update_explains_it_as_well()
    {
        Pak("New", daysAgo: 0.25);
        W.Locator.Detected = W.Locator.Folders[W.Game.RootPath] = W.Game with { LastUpdated = Now.AddHours(-3) };
        Logs(crashes: [Crash(1)]);
        await Nobody();
    }

    [Fact]
    public async Task After_a_run_without_a_crash_or_after_weeks_it_no_longer_counts()
    {
        Pak("New", daysAgo: 0.25);
        Logs(new Ue4ssLog(Now, "4.0.0", ["Keybinds"], []), crashes: [Crash(1)]);
        await Nobody();
        Logs(crashes: [Crash(24 * 20, "GPU crash")]);
        Assert.Empty((await M.CheckHealthAsync(Ct)).Suspects);
    }

    [Fact]
    public async Task Better_evidence_comes_first_and_a_mod_is_listed_once()
    {
        HasUe4ss();
        var script = Script("Script", daysAgo: 0.25);
        var added = Pak("New", daysAgo: 0.25);
        Logs(Ue4ss(["Script"], Lua("Script", "attempt to index a nil value")), crashes: [Crash(1)]);
        var suspects = (await Check()).Suspects;
        Assert.Equal([script.Id, added.Id], suspects.Select(s => s.ModId!.Value));
        Assert.Equal([SuspectConfidence.Likely, SuspectConfidence.Possible], suspects.Select(s => s.Confidence));
    }
}
