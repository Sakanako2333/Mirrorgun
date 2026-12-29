using RonMods.Contracts;
using static RonMods.Analysis.Tests.Support;

namespace RonMods.Analysis.Tests;

/// <summary>Mods with a dll beside the game's exe. The archives are those of the mods on Nexus.</summary>
public class GameDllTests
{
    private const string Win64 = "ReadyOrNot/Binaries/Win64/";

    private static bool IsHeldBack(PackageAnalysis analysis) => analysis.IsHeldBack();

    private static void AssertPlacedWhole(PackageAnalysis analysis, string root = "")
    {
        Assert.False(IsHeldBack(analysis));
        var resolved = analysis.ResolveDefaults();
        foreach (var file in analysis.Files.Where(f => f.SourcePath.StartsWith(root + Win64, StringComparison.Ordinal)))
        {
            Assert.Equal("Game:" + file.SourcePath[root.Length..], file.Target?.ToString());
            Assert.True(resolved.Single(f => f.LibraryPath == file.SourcePath).Selected);
        }
        // One warning that asks for care, and it opens the import window.
        Assert.Contains(analysis.Issues, i => i is { Code: IssueCode.ContainsCode, Severity: IssueSeverity.Warning });
        Assert.False(analysis.Has(IssueCode.ContainsInjector));
    }

    [Fact]
    public void A_dll_with_its_settings_sound_and_script()
    {
        var analysis = Analyze(Win64 + "version.dll", Win64 + "ImmersiveComms.ini", Win64 + "ImmersiveComms_beep.wav", Win64 + "ue4ss/Mods/ImmersiveComms/Scripts/main.lua", Win64 + "ue4ss/Mods/ImmersiveComms/enabled.txt");
        AssertPlacedWhole(analysis);
        Assert.Equal(3, analysis.Files.Count(f => f.Kind == FileKind.GameDll));
        Assert.Equal(2, analysis.Files.Count(f => f.Kind == FileKind.Ue4ssMod));
        Assert.Empty(analysis.VoiceQuestions);
    }

    [Theory]
    [InlineData("hid.dll", "ron-arrestfix.dll", "ron-arrestfix-README.txt")]
    [InlineData("winmm.dll", "plugins/ThatReadyorNotMod.asi", "plugins/licenses/MinHook.txt")]
    [InlineData("version.dll", "NeoAI/NeoAI.dll", "NeoAI/NeoAI.ini", "NeoAI/load.txt", "NeoAI/README.md", "NeoAI/LICENSES/x")]
    public void The_others_on_Nexus(params string[] files)
    {
        foreach (var root in new[] { "", "Some Mod 1.0/" })
        {
            var analysis = Analyze([.. files.Select(f => root + Win64 + f)]);
            AssertPlacedWhole(analysis, root);
            Assert.All(analysis.Files, f => Assert.Equal(FileKind.GameDll, f.Kind));
        }
    }

    [Theory]
    [InlineData("version.dll")]
    [InlineData("Win64/version.dll")]
    [InlineData("Binaries/Win64/version.dll")]
    [InlineData("Copy to the game/version.dll")]
    // The name says nothing: nobody loads such a dll by itself, but only the author knows who does.
    [InlineData("MyPlugin.dll")]
    [InlineData("plugins/x.asi")]
    [InlineData("Tools/repak/oodle.dll")]
    public void Without_the_whole_place_nothing_is_guessed_and_the_player_is_asked(string dll)
    {
        var alone = Analyze(dll);
        Assert.Null(alone.File(dll).Target);
        Assert.False(alone.Has(IssueCode.NothingInstallable));
        Assert.True(IsHeldBack(alone));
        Assert.True(IsHeldBack(Analyze(dll, "Foo/Scripts/main.lua")));
        var withPak = Analyze(dll, "a_P.pak");
        var why = withPak.WhyHeldBack();
        Assert.Equal((IssueCode.ContainsInjector, dll), (why.Code, Assert.Single(why.Paths)));
        var name = dll[(dll.LastIndexOf('/') + 1)..];
        foreach (var part in new[] { name, "没有写明", "会问你", "整个 mod 都不会装" }) Assert.Contains(part, why.Message);
        var files = withPak.ResolveDefaults();
        Assert.Equal(["a_P.pak"], files.InstalledSources());
        Assert.Equal(new FileRefusal(RefusalReason.PlaceUnknown, false), files.Single(f => f.LibraryPath == dll).Refused);
        // The answer, and back again.
        var mod = withPak.AsMod();
        Assert.True(mod is { WaitsForPlace: true, AsksFirst: true });
        Assert.True((mod with { IsSettled = true }).AsksFirst);
        Assert.Contains(name, Assert.Single(Refusals.Remarks(mod)));
        var placed = mod.WithDlls(true);
        Assert.False(placed.WaitsForPlace || (placed with { IsSettled = true }).AsksFirst);
        Assert.Equal([$"Game:{Win64}{name}"], placed.InstallFiles.Where(f => f.Kind == FileKind.GameDll).Select(f => f.Target!.ToString()));
        Assert.Null(Refusals.LeftOut(placed.Files));
        Assert.Equal(mod.Files, placed.WithDlls(false).Files);
    }

    /// <summary>What is known to be something else keeps only itself out, as ever, or is no part of the mod.</summary>
    [Theory]
    [InlineData("UnrealEditor-Foo.dll")]
    [InlineData("UE4Editor-Foo.dll")]
    [InlineData("steam_api64.dll")]
    [InlineData("dsound.dll")]
    [InlineData("Optional/MyPlugin.dll")]
    [InlineData("Foo/Scripts/main.lua", "Foo/dlls/x.dll")]
    [InlineData("ReadyOrNot/Plugins/Foo/Binaries/Win64/foo.dll")]
    [InlineData("Look/preset.ini", "Look/dxgi.dll", "reshade-shaders/Shaders/a.fx")]
    public void These_do_not_keep_the_rest_waiting(params string[] files)
    {
        var mod = Analyze([.. files, "a_P.pak"]).AsMod();
        Assert.False(mod.CanPlaceDlls);
        Assert.Contains("a_P.pak", mod.InstallFiles.Select(f => f.LibraryPath));
    }

    /// <summary>UE4SS that is not complete stays what it was: a wrong download, not a mod with a dll to ask about.</summary>
    [Fact]
    public void A_dll_beside_a_broken_UE4SS_makes_no_mod_of_it()
    {
        var analysis = Analyze("ue4ss/UE4SS-settings.ini", "ue4ss/Mods/mods.txt", "ue4ss/other.dll", "patternsleuth_bind.dll");
        Assert.Contains(analysis.Issues, i => i.Severity == IssueSeverity.Blocking);
    }

    [Theory]
    [InlineData("dwmapi.dll", "UE4SS")]
    [InlineData("dxgi.dll", "ReShade")]
    [InlineData("dsound.dll", "ronbank")]
    public void The_names_of_the_tools_are_not_for_mods(string name, string tool)
    {
        // Only that one stays out. When there is no other dll, what lies beside it is of no use.
        string[] files = [Win64 + name, Win64 + "other.dll", Win64 + "settings.json"];
        Assert.Equal([Win64 + "other.dll", Win64 + "settings.json"], Analyze(files).ResolveDefaults().InstalledSources());
        var alone = Analyze(Win64 + name, Win64 + "settings.json");
        Assert.All(alone.Files, f => Assert.Null(f.Target));
        if (name != "dxgi.dll") Assert.Contains(tool, alone.Issue(IssueCode.NothingInstallable).Message);
        var withScript = Analyze([.. files, "Foo/Scripts/main.lua"]);
        Assert.True(IsHeldBack(withScript));
        Assert.Contains(tool, withScript.WhyHeldBack().Message);
        var withPak = Analyze([.. files, "a_P.pak"]);
        var why = withPak.WhyHeldBack();
        foreach (var part in new[] { name, tool, "其他文件照常安装", "手动安装" }) Assert.Contains(part, why.Message);
        Assert.Contains(tool, Refusals.LeftOut(withPak.ResolveDefaults())!);
    }

    [Theory]
    [InlineData("steam_api64.dll")]
    [InlineData("nvngx_dlss.dll")]
    [InlineData("libxess.dll")]
    public void Libraries_of_the_game_are_not_replaced(string name)
    {
        var analysis = Analyze(Win64 + "version.dll", Win64 + name);
        Assert.Equal([Win64 + "version.dll"], analysis.ResolveDefaults().InstalledSources());
        Assert.Contains(name, analysis.WhyHeldBack().Message);
        var withPak = Analyze(Win64 + "version.dll", Win64 + name, "a_P.pak");
        Assert.Contains(name, withPak.WhyHeldBack().Message);
    }

    [Fact]
    public void With_the_games_program_in_the_archive_the_player_says_what_goes_in()
    {
        var analysis = Analyze(Win64 + "ReadyOrNotSteam-Win64-Shipping.exe", Win64 + "version.dll", Win64 + "tbb.dll", Win64 + "mod.ini", Win64 + "steam_api64.dll", Win64 + "steam_appid.txt", Win64 + "dxgi.dll", "a_P.pak");
        Assert.Equal(["a_P.pak"], analysis.ResolveDefaults().InstalledSources());
        Assert.Contains("整个游戏文件夹", analysis.Issues.Single(i => i.Paths.Contains(Win64 + "version.dll")).Message);
        var mod = analysis.AsMod();
        Assert.True(mod is { AsksFirst: true, PlacesFilesOfTheGame: true });
        Assert.Contains("version.dll", Refusals.LeftOut(mod.Files));
        // Which of the dlls are the game's own nobody can tell, except for those with a name of its libraries.
        Assert.Equal(["mod.ini", "tbb.dll", "version.dll"], mod.WithDlls(true).InstallFiles.Where(f => f.Kind == FileKind.GameDll).Select(f => GameDllPaths.Inside(f.Target!)!).Order(StringComparer.Ordinal));
        foreach (var name in new[] { "steam_api64.dll", "dxgi.dll" }) Assert.Contains(name, Refusals.LeftOut(mod.WithDlls(true).Files));
        Assert.Contains(Win64 + "ReadyOrNotSteam-Win64-Shipping.exe", analysis.Issue(IssueCode.ContainsGameFiles).Paths);
    }

    /// <summary>The game starts none of them. Everything else beside the dll is installed, needed or not.</summary>
    [Fact]
    public void Programs_and_batch_files_stay_in_the_library()
    {
        string[] stay = ["Setup.exe", "tools/Config.EXE", "install.bat", "a.cmd", "tools/run.ps1", "a.vbs", "a.msi", "a.reg", "a.lnk", "a.jar", "a.py"], go = ["version.dll", "readme.txt", "preview.png", "a.sh", "a.com", "a.scr", "tools/data.bin", "batch.ini"];
        var analysis = Analyze([.. stay.Concat(go).Select(f => Win64 + f)]);
        Assert.False(IsHeldBack(analysis));
        Assert.Equal(go.Select(f => Win64 + f).Order(StringComparer.Ordinal), analysis.ResolveDefaults().InstalledSources());
        Assert.All(stay, f => Assert.Equal((FileKind.Executable, null), (analysis.File(Win64 + f).Kind, analysis.File(Win64 + f).Target)));
        // The import window says so.
        Assert.Equal(stay.Select(f => Win64 + f).Order(StringComparer.Ordinal), analysis.Issue(IssueCode.ContainsExecutable).Paths.Order(StringComparer.Ordinal));
        Assert.All(stay, f => Assert.False(GameDllPaths.Fits(InstallTarget.Create(TargetRoot.Game, Win64 + f))));
        // One in a script folder belongs to the script, as before.
        Assert.Contains(Win64 + "ue4ss/Mods/Foo/helper.exe", Analyze(Win64 + "version.dll", Win64 + "ue4ss/Mods/Foo/Scripts/main.lua", Win64 + "ue4ss/Mods/Foo/helper.exe").ResolveDefaults().InstalledSources());
    }

    [Theory]
    [InlineData("README.md", true)]
    [InlineData("plugins/ron-arrestfix-ReadMe.txt", true)]
    [InlineData("LICENSE", true)]
    [InlineData("ThirdPartyNotices.html", true)]
    [InlineData("Credits.pdf", true)]
    [InlineData("changelog_v2.TXT", true)]
    [InlineData("安装说明.txt", true)]
    [InlineData("readme.ini", false)]
    [InlineData("license.key", false)]
    [InlineData("config.txt", false)]
    [InlineData("plugins/licenses/MinHook.txt", false)] // only the name counts, not the folder
    [InlineData("readme.dll", false)]
    [InlineData("version.dll", false)]
    public void What_counts_as_a_note(string name, bool isNote) => Assert.Equal(isNote, GameDllPaths.IsNote(InstallTarget.Create(TargetRoot.Game, Win64 + name)));

    [Fact]
    public void The_tools_themselves_stay_what_they_are()
    {
        var ue4ss = Analyze(Win64 + "dwmapi.dll", Win64 + "ue4ss/UE4SS.dll", Win64 + "ue4ss/UE4SS-settings.ini", Win64 + "ue4ss/Mods/Foo/Scripts/main.lua", Win64 + "ue4ss/Mods/mods.txt");
        Assert.DoesNotContain(ue4ss.Files, f => f.Kind == FileKind.GameDll);
        // A dll of the mod beside a UE4SS that came along.
        var both = Analyze(Win64 + "dwmapi.dll", Win64 + "ue4ss/UE4SS.dll", Win64 + "ue4ss/UE4SS-settings.ini", Win64 + "version.dll");
        Assert.Equal([Win64 + "version.dll"], both.ResolveDefaults().InstalledSources());
        // What some shader packs bring for ReShade.
        var shaders = Analyzer.Analyze(new PackageListing("Look.zip", [.. new[] { "dxgi.dll", "d3dcompiler_47.dll", "reshade-shaders/Shaders/a.fx", "Look.ini" }.Select(p => new PackageEntry(Win64 + p, 100))], []) { ReShadeDll = Win64 + "dxgi.dll", ReShadePresets = new HashSet<string> { Win64 + "Look.ini" } });
        Assert.DoesNotContain(shaders.Files, f => f.Kind == FileKind.GameDll);
        // An archive with the whole game folder, and what the editor builds.
        Assert.DoesNotContain(Analyze(Win64 + "ReadyOrNotSteam-Win64-Shipping.exe", Win64 + "version.dll", "a_P.pak").Files, f => f.Kind == FileKind.GameDll);
        Assert.DoesNotContain(Analyze(Win64 + "UnrealEditor-ReadyOrNot.dll", Win64 + "UnrealEditor.modules").Files, f => f.Kind == FileKind.GameDll);
    }

    [Fact]
    public void Two_versions_are_one_question_about_the_whole()
    {
        var analysis = Analyze("Loud/" + Win64 + "version.dll", "Loud/" + Win64 + "loud.ini", "Quiet/" + Win64 + "version.dll", "Quiet/" + Win64 + "quiet.ini");
        Assert.Equal(["Loud", "Quiet"], Assert.Single(analysis.Variants).Options.Select(o => o.Title));
        Assert.Equal(["Quiet/" + Win64 + "quiet.ini", "Quiet/" + Win64 + "version.dll"], Analyzer.Resolve(analysis, analysis.Pick("Quiet")).InstalledSources());
        // The other one can be switched to later; each has its own settings.
        Assert.Single(ModChoices.Plan(analysis, ImportChoices.Defaults(analysis)).Groups);
    }

    [Fact]
    public void Only_the_folder_around_Win64_can_make_a_part_optional()
    {
        AssertPlacedWhole(Analyze(Win64 + "version.dll", Win64 + "Extras/helper.asi", Win64 + "Extras/helper.ini", "a_P.pak"));
    }

    [Fact]
    public void What_the_editor_builds_stays_out_also_beside_a_real_dll()
    {
        var analysis = Analyze(Win64 + "version.dll", Win64 + "UnrealEditor-ReadyOrNot.dll", Win64 + "UE4Editor-Foo.dll");
        Assert.Equal([Win64 + "version.dll"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void An_unknown_dxgi_dll_beside_shaders_is_only_left_out()
    {
        var analysis = Analyze(Win64 + "version.dll", Win64 + "dxgi.dll", Win64 + "settings.ini", "reshade-shaders/Shaders/Look.fx");
        Assert.Equal([Win64 + "settings.ini", Win64 + "version.dll", "reshade-shaders/Shaders/Look.fx"], analysis.ResolveDefaults().InstalledSources());
        Assert.False(IsHeldBack(analysis));
        var shaders = Analyze(Win64 + "dxgi.dll", "reshade-shaders/Shaders/Look.fx");
        Assert.False(IsHeldBack(shaders));
        Assert.Equal(["reshade-shaders/Shaders/Look.fx"], shaders.ResolveDefaults().InstalledSources());
    }

    /// <summary>Only the dll stays out. What the author put with it can be ticked, whatever it is, and is off at first; the rest is installed.</summary>
    [Theory]
    [InlineData("Optional/ReadyOrNot/Binaries/Win64/dxgi.dll", "ReShade", "Optional/extra_P.pak")]
    [InlineData("Mod/Extras/version.dll", "没有写明", "Mod/Extras/extra_P.pak")]
    [InlineData("Optional/Loader/version.dll", "没有写明", "Optional/Loader/Foo/Scripts/main.lua")]
    [InlineData("可选/ReadyOrNot/Binaries/Win64/steam_api64.dll", "游戏自己的文件", "可选/ReadyOrNot/Content/FMOD/Desktop/SFX_Gun.bank")]
    [InlineData("Optional/Loader/version.dll", "没有写明", "Optional/Loader/VO_MOD/SWATJudge/a.ogg")]
    public void Beside_a_dll_in_an_optional_part_everything_else_can_be_ticked(string dll, string reason, string beside)
    {
        var name = dll[(dll.LastIndexOf('/') + 1)..];
        var analysis = Analyze("Mod/a_P.pak", "Optional/Other/b.bank", dll, beside);
        Assert.False(IsHeldBack(analysis));
        var files = analysis.ResolveDefaults();
        Assert.Equal((true, false, null), (files.Single(f => f.LibraryPath == dll).Refused?.OnlyAPart, files.Single(f => f.LibraryPath == dll).Selected, files.Single(f => f.LibraryPath == dll).Target));
        // Off at first, also a sound, which is installed without a question when there is no such dll. That of another part still is.
        Assert.Equal(["Mod/a_P.pak", "Optional/Other/b.bank"], files.InstalledSources());
        var option = Assert.Single(analysis.Variants.SelectMany(v => v.Options), o => o.SourcePaths.Contains(beside));
        Assert.False(option.SelectedByDefault);
        Assert.Equal(new[] { "Mod/a_P.pak", "Optional/Other/b.bank", beside }.Order(StringComparer.Ordinal), Analyzer.Resolve(analysis, analysis.Pick(option.Title)).InstalledSources());
        Assert.Equal([(beside, name)], files.Where(f => f.BesideRefused is not null).Select(f => (f.LibraryPath, f.BesideRefused!)));
        Assert.Contains(name, Refusals.Remark([(name, false)]));

        var told = Assert.Single(analysis.Issues, i => i.Message.Contains("只有它不会装进游戏", StringComparison.Ordinal));
        Assert.Contains("默认不勾", told.Message);
        foreach (var text in new[] { told.Message, Refusals.PartLeftOut(files)! }) Assert.True(text.Contains(name, StringComparison.Ordinal) && text.Contains(reason, StringComparison.Ordinal), text);
        Assert.Equal([dll], told.Paths);
    }

    [Fact]
    public void An_optional_part_with_nothing_but_the_dll_is_no_option()
    {
        var analysis = Analyze("a_P.pak", "Optional/version.dll", "Optional/readme.txt");
        Assert.Empty(analysis.Variants);
        Assert.Equal(["a_P.pak"], analysis.ResolveDefaults().InstalledSources());
        Assert.DoesNotContain(analysis.Issues, i => i.Message.Contains("勾选", StringComparison.Ordinal));
        // The other dlls of that place can go in without it, so they are offered like everything else there.
        var offered = Analyze("a_P.pak", "Optional/" + Win64 + "dxgi.dll", "Optional/" + Win64 + "x.asi");
        Assert.Equal((false, 1), (Assert.Single(Assert.Single(offered.Variants).Options).SelectedByDefault, offered.Files.Count(f => f.BesideRefused == "dxgi.dll")));
    }

    /// <summary>The same place as a file of the main part: one of the two, and at first the main one, with the remark on the other.</summary>
    [Theory]
    [InlineData("Main/a.bank", "Optional/a.bank")]
    [InlineData("Weapons/a.bank", "Extras/a.bank")]
    [InlineData("Zoo/a.bank", "Optional/a.bank")]
    public void Beside_a_dll_and_for_the_place_of_a_main_file_the_main_one_is_used_at_first(string main, string beside)
    {
        var analysis = Analyze(main, beside, beside[..beside.IndexOf('/')] + "/version.dll");
        Assert.Equal([main], analysis.ResolveDefaults().InstalledSources());
        Assert.Equal("version.dll", analysis.File(beside).BesideRefused);
        Assert.Contains(analysis.Variants.SelectMany(v => v.Options), o => o.SourcePaths.SequenceEqual([beside]));
    }

    [Fact]
    public void Several_paks_beside_a_dll_are_picked_one_by_one_and_all_start_off()
    {
        foreach (var (one, other) in new[] { ("Red_P.pak", "Blue_P.pak"), ("Voice_CN_P.pak", "Voice_JP_P.pak"), ("CN/Voice_P.pak", "JP/Voice_P.pak") })
        {
            var analysis = Analyze("Main/a_P.pak", "Optional/Loader/version.dll", "Optional/Loader/" + one, "Optional/Loader/" + other);
            Assert.Equal(["Main/a_P.pak"], analysis.ResolveDefaults().InstalledSources());
            foreach (var path in new[] { one, other })
                Assert.Contains(analysis.Variants.SelectMany(v => v.Options), o => !o.SelectedByDefault && o.SourcePaths.SequenceEqual(["Optional/Loader/" + path]));
            Assert.Equal(2, analysis.Variants.SelectMany(v => v.Options).Where(o => !o.SelectedByDefault).Select(o => o.Title).Distinct().Count());
        }
    }

    [Fact]
    public void When_two_parts_beside_dlls_want_one_place_neither_is_installed_at_first()
    {
        var analysis = Analyze("Main/b.bank", "Optional/a.bank", "Optional/version.dll", "Extras/a.bank", "Extras/winmm.dll");
        Assert.Equal(["Main/b.bank"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void When_all_is_optional_only_what_lies_beside_the_dll_is_a_question()
    {
        var analysis = Analyze("Optional/A/version.dll", "Optional/A/a.bank", "Optional/B/b.bank");
        Assert.Equal(["Optional/B/b.bank"], analysis.ResolveDefaults().InstalledSources());
        Assert.Equal([["Optional/A/a.bank"]], analysis.Variants.SelectMany(v => v.Options).Select(o => o.SourcePaths));
    }

    [Fact]
    public void Without_anything_besides_an_optional_folder_is_the_mod()
    {
        Assert.True(IsHeldBack(Analyze("Optional/version.dll", "Optional/a_P.pak")));
        // The main part needs a dll that cannot go in: the optional one changes nothing about that.
        Assert.True(IsHeldBack(Analyze("version.dll", "a_P.pak", "Optional/dxgi.dll")));
    }

    [Fact]
    public void An_optional_dll_starts_off()
    {
        var analysis = Analyze("a_P.pak", "Optional/" + Win64 + "version.dll", "Optional/" + Win64 + "x.ini");
        Assert.Equal(["a_P.pak"], analysis.ResolveDefaults().InstalledSources());
    }

    /// <summary>By hand one would copy the folder the dll lies in, so what has no other place goes with it.</summary>
    [Fact]
    public void What_lies_in_one_folder_with_such_a_dll_goes_where_it_goes()
    {
        var mod = Analyze("Loader/version.dll", "Loader/plugins/x.asi", "Loader/x.ini", "Loader/readme.txt", "Loader/install.bat", "Loader/nvngx_dlss.dll", "Loader/dxgi.dll", "Loader/a_P.pak", "More/other.asi").AsMod().WithDlls(true);
        // The one in another folder is asked about too.
        Assert.Equal(["other.asi", "plugins/x.asi", "readme.txt", "version.dll", "x.ini"], mod.InstallFiles.Where(f => f.Kind == FileKind.GameDll).Select(f => GameDllPaths.Inside(f.Target!)!).Order(StringComparer.Ordinal));
        Assert.Equal(["a_P.pak"], mod.InstallFiles.Where(f => f.Kind == FileKind.Pak).Select(f => f.LibraryPath[7..]));
        // Those stay out in any case, and it is said.
        Assert.Contains("nvngx_dlss.dll", Refusals.LeftOut(mod.Files));
        Assert.Contains("dxgi.dll", Refusals.LeftOut(mod.Files));
    }

    /// <summary>Two versions of one dll: one is picked like any other version, and then the player is asked where it goes.</summary>
    [Theory]
    [InlineData("v1/version.dll", "v2/version.dll")]
    [InlineData("v1/MyPlugin.dll", "v2/MyPlugin.dll")]
    [InlineData("version.dll", "old/version.dll")]
    [InlineData("A/" + Win64 + "version.dll", "B/" + Win64 + "version.dll", "A/" + Win64 + "ReadyOrNotSteam-Win64-Shipping.exe")]
    public void Of_two_dlls_of_one_name_the_player_picks_one(string one, string other, params string[] more)
    {
        string Ini(string dll) => dll[..(dll.LastIndexOf('/') + 1)] + "x.ini";
        var analysis = Analyze([one, other, Ini(one), Ini(other), "a_P.pak", .. more]);
        var group = Assert.Single(analysis.Variants);
        Assert.Equal((SelectionMode.ExactlyOne, 2), (group.Mode, group.Options.Count));
        foreach (var option in group.Options)
        {
            var choices = ImportChoices.Defaults(analysis) with { SelectedOptions = new Dictionary<string, IReadOnlySet<string>> { [group.Id] = new HashSet<string> { option.Id } } };
            var files = Analyzer.Resolve(analysis, choices);
            var mod = new ModPackage(Guid.NewGuid(), "M", "M", null, analysis.Source, default, files, null) { Choices = ModChoices.Of(ModChoices.Plan(analysis, choices), choices, "i") };
            Assert.True(mod is { AsksFirst: true, CanPlaceDlls: true, HasPlacedDlls: false });
            Assert.Equal(["a_P.pak"], mod.InstallFiles.Select(f => f.LibraryPath));
            var placed = mod.WithDlls(true);
            var picked = option.SourcePaths.Contains(one) ? one : other;
            Assert.Equal([picked], placed.InstallFiles.Where(f => f.LibraryPath.EndsWith(".dll", StringComparison.Ordinal)).Select(f => f.LibraryPath));
            Assert.Contains(Ini(picked), placed.InstallFiles.Select(f => f.LibraryPath));
            Assert.Null(ModChoices.Clash(placed));
            // Later the other one can be picked too, before and after there is a place.
            var choice = Assert.Single(mod.Choices);
            var swap = new Dictionary<string, IReadOnlySet<string>> { [choice.Id] = new HashSet<string> { choice.Options.Single(o => !o.Picked).Id } };
            Assert.Equal([picked == one ? other : one], placed.With(swap).InstallFiles.Where(f => f.LibraryPath.EndsWith(".dll", StringComparison.Ordinal)).Select(f => f.LibraryPath));
            Assert.Equal([picked == one ? other : one], mod.With(swap).WithDlls(true).InstallFiles.Where(f => f.LibraryPath.EndsWith(".dll", StringComparison.Ordinal)).Select(f => f.LibraryPath));
            Assert.Equal(mod.With(swap).WithDlls(true).Files, placed.With(swap).Files);
        }
    }

    [Fact]
    public void What_is_no_version_of_a_dll_is_not_asked_about_like_one()
    {
        // One where the archive says: that one is installed.
        var mod = Analyze(Win64 + "version.dll", "old/version.dll").AsMod();
        Assert.False(mod.CanPlaceDlls);
        Assert.Equal([Win64 + "version.dll"], mod.InstallFiles.Select(f => f.LibraryPath));
        // Copied as a whole both have a place of their own.
        var loader = Analyze("Loader/version.dll", "Loader/x64/a.dll", "Loader/x86/a.dll");
        Assert.Empty(loader.Variants);
        Assert.Equal(["version.dll", "x64/a.dll", "x86/a.dll"], loader.AsMod().WithDlls(true).InstallFiles.Select(f => GameDllPaths.Inside(f.Target!)!).Order(StringComparer.Ordinal));
        // Two different dlls with a readme each.
        var two = Analyze("A/a.dll", "A/readme.txt", "B/b.dll", "B/readme.txt");
        Assert.Empty(two.Variants);
        Assert.Equal(["a.dll", "b.dll", "readme.txt"], two.AsMod().WithDlls(true).InstallFiles.Select(f => GameDllPaths.Inside(f.Target!)!).Order(StringComparer.Ordinal));
    }

    /// <summary>A dll that a tool in the archive uses is nothing for the game: nobody is asked, and the rest is installed.</summary>
    [Theory]
    [InlineData(true, "Tools/repak/repak.exe", "Tools/repak/oodle.dll")]
    [InlineData(true, "Tools/repak/repak.exe", "Tools/repak/lib/x64/oodle.dll")]
    [InlineData(true, "Config.exe", "version.dll")]
    // An installer at the top, or a program beside the mod itself, says nothing about a dll in another folder.
    [InlineData(false, "Setup.exe", "Loader/version.dll")]
    [InlineData(false, "Mod/Setup.exe", "Mod/Loader/version.dll", "Mod/b_P.pak")]
    [InlineData(false, "Tools/repak/repak.exe", "Loader/MyPlugin.dll")]
    [InlineData(false, "Loader/install.bat", "Loader/MyPlugin.dll")]
    public void A_dll_of_a_tool_is_not_asked_about(bool isOfTool, string program, string dll, params string[] more)
    {
        var analysis = Analyze([program, dll, "a_P.pak", .. more]);
        var mod = analysis.AsMod();
        Assert.Equal((!isOfTool, !isOfTool), (mod.AsksFirst, mod.CanPlaceDlls));
        Assert.Contains("a_P.pak", mod.InstallFiles.Select(f => f.LibraryPath));
        if (!isOfTool) return;
        Assert.Contains("工具自己用的", analysis.Issues.Single(i => i.Paths.Contains(dll)).Message);
        // Nothing is missing.
        Assert.Empty(Refusals.Remarks(mod));
        Assert.DoesNotContain(mod.Files, f => f.BesideRefused is not null);
    }

    /// <summary>The import window does not say of a dll that is asked about that it stays out.</summary>
    [Fact]
    public void A_dll_that_is_asked_about_is_not_called_left_out()
    {
        var analysis = Analyze("Loader/version.dll", "Loader/MyPlugin.dll", "Loader/helper.sh", "Map.pak");
        Assert.Contains("Loader/MyPlugin.dll", analysis.AsMod().WithDlls(true).InstallFiles.Select(f => f.LibraryPath));
        Assert.False(analysis.Has(IssueCode.ContainsExecutable));
    }
}
