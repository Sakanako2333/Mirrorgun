using System.Text;
using RonMods.Contracts;

namespace RonMods.Game.Tests;

public sealed class GameLogReaderTests : IDisposable
{
    private const string Mods = @"D:\Game\ReadyOrNot\Binaries\Win64\ue4ss\Mods\";
    private static readonly DateTimeOffset At = new(2026, 12, 27, 4, 0, 0, TimeSpan.Zero);

    /// <summary>What a run without any trouble writes, the lines with "error" and "failed" in them included.</summary>
    private static readonly string[] Normal =
    [
        "Console created",
        "UE4SS - v4.0.0 - Git SHA #30afe5ff",
        @"Starting mods (from mods.txt (" + Mods + "mods.txt) load order)...",
        "No specific game configuration found, using default configuration file",
        "[PS] Failed to find ConsoleManagerSingleton: ConsoleManagerSingleton: found 2 unique values [7FF75451BA00, 7FF758B7BE50]",
        "[PS] You can supply your own AOB in 'UE4SS_Signatures/ConsoleManager.lua'",
        "FArchiveState::ArIsError = 0x29",
        "FArchiveState::ArIsCriticalError = 0x29",
        "UWorld::bKismetScriptError = 0x13D",
        "Starting Lua mod 'Keybinds'",
        "Mod 'FaceDirector' has enabled.txt, starting mod.",
        "Mod 'Force Arrest Mod 9898 V6' has enabled.txt, starting mod.",
        "Starting C++ mod 'Syringe'",
        "[Lua] [FaceDirector] loaded, 0 errors",
        "[Lua] Error: none",
        "[Lua] [FaceDirector] main.lua:12: 34 faces found",
        "Still searching for KismetStringLibrary:Conv_NameToString after 40 attempts",
    ];

    private readonly TempFolder _temp = new();
    private GameInstall Game => new(_temp.Folder("Game"), _temp.Folder("Local"), null, null);

    public void Dispose() => _temp.Dispose();

    private static string Stamped(IEnumerable<string> lines) => string.Concat(lines.Select(l => $"[2026-12-27 03:54:50.9610840] {l}\r\n"));

    private static Ue4ssLog Parse(params string[] lines) => GameLogReader.ParseUe4ss(At, Stamped([.. Normal, .. lines]).Split("\r\n"), CancellationToken.None);

    private string Put(string relative, byte[] content, DateTime? time = null)
    {
        var path = Path.Combine(_temp.Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        if (time is { } written) File.SetLastWriteTimeUtc(path, written);
        return path;
    }

    private GameLogs Read(GameLogReader? reader = null) => (reader ?? new GameLogReader()).Read(Game, TestContext.Current.CancellationToken);

    // ---- UE4SS ----

    [Fact]
    public void A_normal_run_has_no_errors()
    {
        var log = Parse();
        Assert.Equal("4.0.0", log.Version);
        Assert.Equal(["Keybinds", "FaceDirector", "Force Arrest Mod 9898 V6", "Syringe"], log.StartedMods);
        Assert.Empty(log.Errors);
    }

    [Theory]
    [InlineData(@"[Lua] Error: " + Mods + @"Foo\Scripts\main.lua:12: attempt to index a nil value (global 'x')", "Foo")]
    [InlineData(@"[Lua::call_function] lua_pcall returned LUA_ERRRUN => " + Mods + @"Foo Bar\Scripts/main.lua:7: something of its own", "Foo Bar")]
    [InlineData(Mods + @"Foo\Scripts\main.lua:3: module 'socket' not found:", "Foo")]
    [InlineData(@"Error: ...eDirector\Scripts\main.lua:3: attempt to call a nil value (field 'Get')", "FaceDirector")]
    [InlineData(@"Error: ...Mods\FaceDirector\Scripts\main.lua:3: attempt to call a nil value (field 'Get')", "FaceDirector")]
    [InlineData(@"Failed to load dll <" + Mods + @"Syringe\dlls\main.dll> for mod Syringe, because: The specified procedure could not be found.", "Syringe")]
    [InlineData("Failed to load dll for mod Syringe, error code: 126", "Syringe")]
    [InlineData("Failed to load mod 'Syringe'", "Syringe")]
    [InlineData("[Lua] [FaceDirector] Error: no config file", "FaceDirector")]
    [InlineData("Fatal Error: PS scan timed out", null)]
    [InlineData("Error: ...or\\Scripts\\main.lua:3: attempt to call a nil value", null)]
    [InlineData(@"Error: " + Mods + @"shared\UEHelpers\UEHelpers.lua:3: attempt to call a nil value", null)]
    public void A_failure_is_recognised_with_the_mod_it_names(string line, string? folder)
    {
        var error = Assert.Single(Parse(line).Errors);
        Assert.Equal((folder, line), (error.ModFolder, error.Line));
    }

    [Theory]
    [InlineData("[Lua] No error found")]
    [InlineData("[Lua] error handler registered")]
    [InlineData("[Lua] Error: 0")]
    [InlineData("[PS] Error: could not find GNatives")]
    [InlineData(@"[Lua] " + Mods + @"Foo\Scripts\main.lua:12: ready")]
    [InlineData("Registered native property ErrorMessage")]
    public void A_line_that_only_contains_the_word_is_none(string line) => Assert.Empty(Parse(line).Errors);

    [Fact]
    public void The_place_may_be_in_the_lines_below()
    {
        var text = Stamped(Normal) + "[2026-12-27 03:55:00.0000000] Error: attempt to index a nil value (local 'pawn')\r\nstack traceback:\r\n\t[C]: in ?\r\n\t"
            + Mods + "Foo\\Scripts\\main.lua:9: in function 'Tick'\r\n\t" + Mods + "Foo\\Scripts\\main.lua:20: in main chunk\r\n";
        var error = Assert.Single(GameLogReader.ParseUe4ss(At, text.Split("\r\n"), CancellationToken.None).Errors);
        Assert.Equal("Foo", error.ModFolder);
        Assert.Contains("attempt to index a nil value (local 'pawn') | " + Mods + @"Foo\Scripts\main.lua:9:", error.Line);
    }

    [Fact]
    public void The_same_line_counts_once_and_there_is_a_limit()
    {
        var same = Enumerable.Repeat("Error: the same", 1000);
        Assert.Single(Parse([.. same]).Errors);
        Assert.Equal(50, Parse([.. Enumerable.Range(1, 200).Select(n => "Error: number " + n)]).Errors.Count);
        Assert.InRange(Assert.Single(Parse("Error: " + new string('x', 5000)).Errors).Line.Length, 400, 510);
    }

    [Fact]
    public void Only_the_last_run_in_a_log_counts()
    {
        var log = Parse(["Error: from the first run", "UE4SS - v4.0.1 - Git SHA #1", "Starting Lua mod 'Other'"]);
        Assert.Equal(("4.0.1", 0), (log.Version, log.Errors.Count));
        Assert.Equal(["Other"], log.StartedMods);
    }

    [Fact]
    public void The_newer_log_of_the_two_layouts_is_read_while_the_game_writes_it()
    {
        Put("Game/" + Ue4ssPaths.Root(Ue4ssLayout.Old) + "/UE4SS.log", Encoding.UTF8.GetBytes(Stamped(["UE4SS - v3.0.1 - x"])), At.UtcDateTime.AddDays(-1));
        var path = Put("Game/" + Ue4ssPaths.Root(Ue4ssLayout.New) + "/UE4SS.log", Encoding.UTF8.GetBytes(Stamped(Normal)), At.UtcDateTime);
        using (new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            var log = Read().Ue4ss!;
            Assert.Equal(("4.0.0", At), (log.Version, log.At));
        }
        File.SetLastWriteTimeUtc(path, At.UtcDateTime.AddDays(-2));
        Assert.Equal("3.0.1", Read().Ue4ss!.Version);
    }

    [Fact]
    public void Of_a_huge_log_the_start_and_the_end_are_read()
    {
        var middle = Enumerable.Range(0, 3000).Select(n => "Error: in the middle " + n);
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode })
        {
            Put("Game/" + Ue4ssPaths.Root(Ue4ssLayout.New) + "/UE4SS.log", encoding.GetBytes(Stamped([.. Normal, .. Enumerable.Repeat("quiet", 100), .. middle, .. Enumerable.Repeat("quiet", 300), "Error: at the end 音"])));
            var log = Read(new GameLogReader(4001, 8001)).Ue4ss!;
            Assert.Contains("FaceDirector", log.StartedMods);
            Assert.Equal("Error: at the end 音", Assert.Single(log.Errors).Line);
        }
    }

    // ---- ronbank ----

    [Fact]
    public void The_results_of_ronbank_are_read()
    {
        string[] lines =
        [
            "[03:54:00.000] ronbank loader 0.1 attached to ReadyOrNotSteam-Win64-Shipping.exe (hooks: loadBankFile=1 unloadAll=1)",
            @"[03:54:01.000] loaded ModBanks\Old.bank [file] (bnki=0 samples=4)",
            "[03:55:00.000] ronbank loader 0.1 attached to ReadyOrNotSteam-Win64-Shipping.exe (hooks: loadBankFile=1 unloadAll=1)",
            @"[03:55:01.000] scanning custom banks in D:\Game\ReadyOrNot\Content\FMOD\Desktop",
            @"[03:55:01.100] loaded ModBanks\My Gun.bank [file] (bnki=0 samples=12)",
            @"[03:55:01.200] loadBankFile failed for ModBanks\Second.bank (err=70), attempting memory fallback",
            @"[03:55:01.300] loaded ModBanks\Second.bank [memory patched: bnki=1 fsb=2] (new=ab samples=3)",
            @"[03:55:01.400] loadBankFile failed for ModBanks\Third.bank (err=70), attempting memory fallback",
            @"[03:55:01.500] fail ModBanks\Third.bank [memory] (FMOD err=70)",
            "[03:55:01.600] skip Broken.bank (not a valid RIFF FEV bank)",
            @"[03:55:09.000] skip ModBanks\My Gun.bank (GUID/FSB collision outside ModBanks)",
            "[03:55:09.100] fail",
        ];
        var log = GameLogReader.ParseRonbank(At, lines);
        Assert.Equal([@"ModBanks\My Gun.bank", @"ModBanks\Second.bank"], log.Loaded);
        Assert.Equal([(@"ModBanks\Third.bank", @"fail ModBanks\Third.bank [memory] (FMOD err=70)"), ("Broken.bank", "skip Broken.bank (not a valid RIFF FEV bank)")], log.Failed);

        var none = GameLogReader.ParseRonbank(At, ["[03:55:01.100] no custom banks found"]);
        Assert.Empty(none.Loaded);
        Assert.Empty(none.Failed);
    }

    // ---- crashes ----

    private static string Crash(string message = "Unhandled Exception: EXCEPTION_ACCESS_VIOLATION reading address 0x0", string more = "<SecondsSinceStart>635</SecondsSinceStart>", string moduleBase = "0x00007ff63ca30000") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <FGenericCrashContext><RuntimeProperties><CrashType>Crash</CrashType><IsEnsure>false</IsEnsure>
        <ErrorMessage>{message}</ErrorMessage>{more}<UserName>SecretUser</UserName>
        <PCallStack>
        ReadyOrNotSteam-Win64-Shipping  {moduleBase} + 355a6f0         
        ReadyOrNotSteam-Win64-Shipping  {moduleBase} + 4B20fbc         
        main                            0x00007ff879410000 + b513ee          
        KERNEL32                        0x00007ff983820000 + 2dda7</PCallStack>
        <MemoryStats.bIsOOM>0</MemoryStats.bIsOOM></RuntimeProperties></FGenericCrashContext>
        """;

    [Fact]
    public void A_crash_is_read_without_anything_personal()
    {
        var crash = GameLogReader.ParseCrash(At, Crash("a &lt;b&gt;\r\nc"))!;
        Assert.Equal(("a <b> c", 635, false), (crash.Message, crash.AfterSeconds, crash.OutOfMemory));
        Assert.Equal(["ReadyOrNotSteam-Win64-Shipping", "ReadyOrNotSteam-Win64-Shipping", "main", "KERNEL32"], crash.Stack);
        Assert.DoesNotContain("SecretUser", crash.ToString() + string.Join("", crash.Stack));

        // The program lies at another address after every start of Windows.
        Assert.Equal(crash.Signature, GameLogReader.ParseCrash(At, Crash("other", moduleBase: "0x00007ff769310000"))!.Signature);
        Assert.NotEqual(crash.Signature, GameLogReader.ParseCrash(At, Crash().Replace("355a6f0", "355a6f1"))!.Signature);
    }

    [Fact]
    public void Missing_and_odd_fields_are_unknown()
    {
        var empty = GameLogReader.ParseCrash(At, "<ErrorMessage>cut o")!;
        Assert.Equal(("", (int?)null, "", false), (empty.Message, empty.AfterSeconds, empty.Signature, empty.OutOfMemory));
        Assert.Empty(empty.Stack);
        Assert.Equal(0, GameLogReader.ParseCrash(At, Crash(more: "<SecondsSinceStart>0</SecondsSinceStart>"))!.AfterSeconds);
        Assert.True(GameLogReader.ParseCrash(At, Crash().Replace("bIsOOM>0", "bIsOOM>1"))!.OutOfMemory);
        Assert.Equal("GPU crash", GameLogReader.ParseCrash(At, "<CrashType>GPUCrash</CrashType><ErrorMessage></ErrorMessage>")!.Message);
        // The game went on running after these.
        Assert.Null(GameLogReader.ParseCrash(At, Crash().Replace("<IsEnsure>false", "<IsEnsure>true")));
        Assert.Null(GameLogReader.ParseCrash(At, "<CrashType>Stall</CrashType>"));
    }

    [Fact]
    public void The_newest_ten_crashes_are_listed_newest_first()
    {
        for (var n = 1; n <= 14; n++)
        {
            Put($"Local/Saved/Crashes/UECC-Windows-{n:00}_0000/CrashContext.runtime-xml", Encoding.UTF8.GetBytes(Crash("number " + n)));
            Directory.SetLastWriteTimeUtc(Path.Combine(_temp.Root, $"Local/Saved/Crashes/UECC-Windows-{n:00}_0000"), At.UtcDateTime.AddHours(-n));
        }
        _temp.Folder("Local", "Saved", "Crashes", "empty");
        var crashes = Read().Crashes;
        Assert.Equal(Enumerable.Range(1, 10).Select(n => "number " + n), crashes.Select(c => c.Message));
        Assert.Equal(At.AddHours(-1), crashes[0].At);
    }

    [Fact]
    public void Without_logs_there_is_nothing_and_no_error()
    {
        var nothing = new GameLogReader().Read(new GameInstall(Path.Combine(_temp.Root, "no"), Path.Combine(_temp.Root, "neither"), null, null), TestContext.Current.CancellationToken);
        Assert.Null(nothing.Ue4ss);
        Assert.Null(nothing.Ronbank);
        Assert.Empty(nothing.Crashes);

        // A folder in the place of the log, and an empty log.
        _temp.Folder("Game", "ReadyOrNot", "Binaries", "Win64", "ue4ss", "UE4SS.log");
        Put("Game/" + RonbankPaths.Log, []);
        var odd = Read();
        Assert.Null(odd.Ue4ss);
        Assert.Empty(odd.Ronbank!.Loaded);

        if (!TempFolder.CanLock) return;
        _temp.Lock(Path.Combine(_temp.Root, "Game/" + RonbankPaths.Log));
        Assert.Null(Read().Ronbank);
    }

    [Fact]
    public void Reading_can_be_stopped()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => new GameLogReader().Read(Game, stop.Token));
    }
}
