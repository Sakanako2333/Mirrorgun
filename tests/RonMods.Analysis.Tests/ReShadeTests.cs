using RonMods.Contracts;
using static RonMods.Analysis.Tests.Support;

namespace RonMods.Analysis.Tests;

public class ReShadeTests
{
    private const string Win64 = "ReadyOrNot/Binaries/Win64/";
    private const string Script = "Win64/ue4ss/Mods/Foo/Scripts/main.lua";
    private const string Pak = "pakchunk99-Mods_Guns_P.pak";

    /// <summary>"!" in front: a preset. "=12" behind: the size; 100 without it. "=12=7": the archive also states the checksum 7.</summary>
    private static PackageAnalysis With(string? dll, params string[] files) => Named("Night Ops-1234-1-0-1797480690.zip", dll, files);

    private static PackageAnalysis Named(string sourceName, string? dll, params string[] files)
    {
        var entries = files.Select(f => f.TrimStart('!').Split('=')).Select(p => new PackageEntry(p[0], p.Length > 1 ? long.Parse(p[1]) : 100) { Crc = p.Length > 2 ? uint.Parse(p[2]) : null }).ToList();
        return Analyzer.Analyze(new PackageListing(sourceName, entries, [])
        {
            ReShadeDll = dll,
            ReShadePresets = files.Where(f => f[0] == '!').Select(f => f[1..].Split('=')[0]).ToHashSet(),
        });
    }

    private static PackageAnalysis Files(params string[] files) => With(null, files);

    private static bool IsHeldBack(PackageAnalysis analysis) => analysis.IsHeldBack();

    /// <summary>Where a file of the mod goes, below the folder of the game's exe.</summary>
    private static string? Goes(PackageAnalysis analysis, string path)
    {
        var file = analysis.File(path);
        if (file.Target is not { } target) return null;
        Assert.True(ReShadePaths.FitsMod(file.Kind, target), $"{file.Kind} {target}");
        return target.RelativePath[Win64.Length..];
    }

    private static string[] PresetNames(PackageAnalysis analysis) =>
        analysis.ResolveDefaults().Where(f => f.Kind == FileKind.ReShadePreset && f.Selected).Select(f => f.Target!.FileName()).Order(StringComparer.Ordinal).ToArray();

    // ---- presets ----

    [Fact]
    public void Presets_go_into_one_folder_and_all_of_them_are_installed()
    {
        var analysis = Files("!Looks/Dark.ini", "!Looks/Bright.ini", "Looks/how to install.txt", "Looks/shot.png");
        Assert.Equal("reshade-presets/Dark.ini", Goes(analysis, "Looks/Dark.ini"));
        Assert.Equal(["Bright.ini", "Dark.ini"], PresetNames(analysis));
        Assert.Equal(FileKind.Document, analysis.File("Looks/shot.png").Kind);
        Assert.Empty(analysis.Variants);
        Assert.False(analysis.NeedsUserInput);
        var issue = Assert.Single(analysis.Issues);
        Assert.Equal((IssueSeverity.Info, IssueCode.NeedsReShade), (issue.Severity, issue.Code));
        Assert.Equal(["Looks/Bright.ini", "Looks/Dark.ini"], issue.Paths.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Other_ini_files_stay_settings()
    {
        var analysis = Files("!Dark.ini", "Engine.ini");
        Assert.Equal(FileKind.Config, analysis.File("Engine.ini").Kind);
        Assert.Equal(["Engine.ini"], analysis.Issue(IssueCode.ContainsConfig).Paths);
        // Nobody looked into the files.
        var unknown = Files("Dark.ini", "ReShade.ini");
        Assert.Equal(FileKind.Config, unknown.File("Dark.ini").Kind);
        Assert.Equal(FileKind.Injector, unknown.File("ReShade.ini").Kind);
        Assert.True(IsHeldBack(unknown));
    }

    [Theory]
    [InlineData("ReShadePreset.ini", "Night Ops.ini")]
    [InlineData("ReShade.ini", "Night Ops.ini")]
    [InlineData("reshade preset.INI", "Night Ops.ini")]
    [InlineData("ReShadePreset2.ini", "Night Ops 2.ini")]
    [InlineData("ReShadePreset - Copy.ini", "Night Ops.ini")]
    [InlineData("Preset.ini", "Night Ops.ini")]
    [InlineData("DefaultPreset.ini", "Night Ops.ini")]
    [InlineData("reshade-presets/ReShadePreset.ini", "ReShadePreset.ini")]
    [InlineData("ReShade_new_preset_neutral.ini", "ReShade_new_preset_neutral.ini")]
    [InlineData("My night.ini", "My night.ini")]
    [InlineData("夜视 预设.ini", "夜视 预设.ini")]
    [InlineData("A.B..ini", "A.B..ini")]
    [InlineData(" Look at me .ini", "Look at me.ini")]
    [InlineData("\u3000夜视\u00a0.ini", "夜视.ini")]
    [InlineData(" ReShadePreset .ini", "Night Ops.ini")]
    [InlineData("reshade-presets/ Look .ini", "Look.ini")]
    [InlineData(" .ini", "Night Ops.ini")]
    [InlineData(" CON.ini", "_CON.ini")]
    public void A_name_that_says_nothing_becomes_the_name_of_the_mod(string file, string name) => Assert.Equal([name], PresetNames(Files("!" + file)));

    [Theory]
    [InlineData("Night: Ops / \"2\"?.zip", "Night Ops 2.ini")]
    [InlineData("夜视（白磷）.7z", "夜视（白磷）.ini")]
    [InlineData("CON.zip", "_CON.ini")]
    [InlineData("50% %TEMP% look.zip", "50 TEMP look.ini")]
    [InlineData("???.zip", "ReShadePreset.ini")]
    [InlineData("ReShadePreset.ini", "ReShadePreset.ini")]
    public void The_name_of_the_mod_is_made_fit_for_a_file(string source, string name) => Assert.Equal([name], PresetNames(Named(source, null, "!ReShadePreset.ini")));

    [Fact]
    public void A_long_name_is_cut_between_characters()
    {
        var name = Assert.Single(PresetNames(Named(new string('a', 79) + "😀😀.zip", null, "!ReShadePreset.ini")));
        Assert.Equal(new string('a', 79) + ".ini", name);
    }

    [Fact]
    public void Presets_with_the_same_name_are_told_apart_by_their_folders()
    {
        Assert.Equal(["Look (1080p).ini", "Look (4K).ini"], PresetNames(Files("!Pack/1080p/Look.ini", "!Pack/4K/look.ini")).Select(n => n.Replace("look", "Look")));
        Assert.Equal(["Night Ops (Day).ini", "Night Ops (Night).ini"], PresetNames(Files("!Day/ReShadePreset.ini", "!Night/ReShadePreset.ini")));
        // The one that lies on top, or where the game has it, keeps its name.
        Assert.Equal(["Look (Old).ini", "Look.ini"], PresetNames(Files("!Look.ini", "!Old/Look.ini")));
        Assert.Equal(["Look (Old).ini", "Look.ini"], PresetNames(Files($"!{Win64}Look.ini", "!Old/Look.ini")));
        Assert.Equal(["Night Ops (2).ini", "Night Ops.ini"], PresetNames(Files("!ReShade.ini", "!ReShadePreset.ini")));
        Assert.Equal(["Look (2).ini", "Look.ini"], PresetNames(Files("!Look.ini", "! Look .ini")));
        Assert.Equal(["Night Ops (2).ini", "Night Ops.ini"], PresetNames(Files("!Night Ops.ini", "!ReShadePreset.ini")));
        Assert.Equal(["Look (2).ini", "Look (3).ini", "Look.ini"], PresetNames(Files("!Look.ini", "!Win64/Look.ini", "!Look (2).ini")));
    }

    // ---- shaders and textures ----

    [Theory]
    [InlineData("reshade-shaders/")]
    [InlineData("Night Ops/")]
    [InlineData("Night Ops/Files/reshade-shaders/")]
    [InlineData("ReadyOrNot/Binaries/Win64/reshade-shaders/")]
    [InlineData("")]
    public void The_folders_below_Shaders_and_Textures_stay(string start)
    {
        string[] shaders = ["Shaders/A.fx", "Shaders/Sub/Deep/B.fxh", "Shaders/crt/shaders/C.fxh", "Shaders/Sub/D.hlsl", "Shaders/Sub/E.addonfx", "Shaders/table.txt", "Textures/F.png", "Textures/CX/0.png", "Textures/lut.cube", "Textures/G.dds"];
        var analysis = Files([.. shaders.Select(s => start + s)]);
        foreach (var path in shaders) Assert.Equal("reshade-shaders/" + path, Goes(analysis, start + path));
        Assert.Equal([IssueCode.NeedsReShade], analysis.Issues.Select(i => i.Code));
        Assert.Equal(shaders.Length, analysis.ResolveDefaults().InstalledSources().Length);
    }

    [Fact]
    public void Small_letters_and_mixed_up_places_are_put_right()
    {
        var analysis = Files("Pack/shaders/a.fx", "Pack/shaders/mask.png", "Pack/textures/b.fxh", "Pack/textures/c.png");
        Assert.Equal("reshade-shaders/Shaders/a.fx", Goes(analysis, "Pack/shaders/a.fx"));
        // ReShade looks for textures in Textures and for shaders in Shaders only.
        Assert.Equal("reshade-shaders/Textures/mask.png", Goes(analysis, "Pack/shaders/mask.png"));
        Assert.Equal("reshade-shaders/Shaders/b.fxh", Goes(analysis, "Pack/textures/b.fxh"));

        // Unless that place has a file already.
        var both = Files("Shaders/a.fx", "Shaders/mask.png=5", "Textures/mask.png=6");
        Assert.Equal("reshade-shaders/Shaders/mask.png", Goes(both, "Shaders/mask.png"));
        Assert.Equal("reshade-shaders/Textures/mask.png", Goes(both, "Textures/mask.png"));
        Assert.Empty(both.Variants);
    }

    [Fact]
    public void Straight_in_the_shader_folder_the_kind_of_file_decides()
    {
        var analysis = Files("reshade-shaders/Old.fx", "reshade-shaders/Old.h", "reshade-shaders/Old/inner/area.hlsl", "reshade-shaders/Old/inner/area.png", "reshade-shaders/license agreement.txt", "reshade-shaders/Shaders/New.fx");
        Assert.Equal("reshade-shaders/Shaders/Old.fx", Goes(analysis, "reshade-shaders/Old.fx"));
        Assert.Equal("reshade-shaders/Shaders/Old.h", Goes(analysis, "reshade-shaders/Old.h"));
        Assert.Equal("reshade-shaders/Shaders/Old/inner/area.hlsl", Goes(analysis, "reshade-shaders/Old/inner/area.hlsl"));
        Assert.Equal("reshade-shaders/Textures/Old/inner/area.png", Goes(analysis, "reshade-shaders/Old/inner/area.png"));
        Assert.Equal(FileKind.Document, analysis.File("reshade-shaders/license agreement.txt").Kind);
    }

    [Fact]
    public void What_authors_leave_in_the_shader_folders_is_not_installed()
    {
        string[] left = ["Shaders/LICENSE", "Shaders/Game_Help.txt", "Shaders/FRAMEWORK_LICENSE.txt", "Shaders/README.md", "Textures/a.png.kra", "Textures/a.png~", "Textures/a.xcf", "Textures/dummy", "Textures/temp.txt", "Textures/desktop.ini"];
        var analysis = Files(["Shaders/a.fx", "Textures/a.png", .. left]);
        Assert.All(left, path => Assert.Equal(FileKind.Document, analysis.File(path).Kind));
        Assert.Equal(["Shaders/a.fx", "Textures/a.png"], analysis.ResolveDefaults().InstalledSources());
        Assert.Equal([IssueCode.NeedsReShade], analysis.Issues.Select(i => i.Code));

        // Programs are still pointed out, and a file nobody knows may be one that a shader reads.
        string[] programs = ["Shaders/setup.exe", "Shaders/tool.py", "Textures/run.js", "reshade-shaders/link.lnk", "reshade-shaders/Shaders/page.url", "Shaders/x.reg"];
        var other = Files(["Shaders/a.fx", "Shaders/noise.bin", "Shaders/x.addon64", .. programs]);
        Assert.All(programs, path => Assert.Equal((FileKind.Executable, null), (other.File(path).Kind, other.File(path).Target)));
        Assert.Equal(programs.Order(StringComparer.Ordinal), other.Issue(IssueCode.ContainsExecutable).Paths.Order(StringComparer.Ordinal));
        Assert.Equal(["Shaders/a.fx", "Shaders/noise.bin"], other.ResolveDefaults().InstalledSources());
        Assert.Equal(["Shaders/x.addon64"], other.Issue(IssueCode.ContainsInjector).Paths);
        Assert.Equal("reshade-shaders/Shaders/noise.bin", Goes(other, "Shaders/noise.bin"));
    }

    [Fact]
    public void Shaders_without_a_folder_of_their_own()
    {
        Assert.Equal("reshade-shaders/Shaders/a.fx", Goes(Files("a.fx"), "a.fx"));
        Assert.Equal("reshade-shaders/Shaders/a.fx", Goes(Files("!ReShadePreset.ini", "My body/a.fx", "README.txt"), "My body/a.fx"));

        var top = Files("a.fx", "inc/b.fxh", "inc/c.h", "CX/0.png", "logo.png", "preview.png", "Screenshots/1.png", "readme.txt");
        Assert.Equal("reshade-shaders/Shaders/inc/b.fxh", Goes(top, "inc/b.fxh"));
        Assert.Equal("reshade-shaders/Shaders/inc/c.h", Goes(top, "inc/c.h"));
        Assert.Equal("reshade-shaders/Textures/CX/0.png", Goes(top, "CX/0.png"));
        Assert.Equal("reshade-shaders/Textures/logo.png", Goes(top, "logo.png"));
        Assert.All(["preview.png", "Screenshots/1.png", "readme.txt"], path => Assert.Equal(FileKind.Document, top.File(path).Kind));

        // Only the folders that all shaders share go away.
        var deep = Files("Mod/fx/a.fx", "Mod/fx/sub/b.fxh", "Mod/logos/1.png", "Mod/pic.png");
        Assert.Equal("reshade-shaders/Shaders/sub/b.fxh", Goes(deep, "Mod/fx/sub/b.fxh"));
        Assert.Equal("reshade-shaders/Textures/logos/1.png", Goes(deep, "Mod/logos/1.png"));
        Assert.Equal(FileKind.Document, deep.File("Mod/pic.png").Kind);
        var split = Files("Mod/effects/a.fx", "Mod/include/b.fxh");
        Assert.Equal("reshade-shaders/Shaders/include/b.fxh", Goes(split, "Mod/include/b.fxh"));
    }

    [Theory]
    [InlineData(".hlsl")]
    [InlineData(".hlsli")]
    [InlineData(".h")]
    public void What_a_shader_includes_stays_where_it_is_seen_from_there(string extension)
    {
        // Main.fx has: #include "../include/Common.hlsl"
        var analysis = Files("Pack/fx/Main.fx", "Pack/include/Common" + extension, "Pack/logo.png");
        Assert.Equal("reshade-shaders/Shaders/fx/Main.fx", Goes(analysis, "Pack/fx/Main.fx"));
        Assert.Equal("reshade-shaders/Shaders/include/Common" + extension, Goes(analysis, "Pack/include/Common" + extension));

        // With two versions that share it both stay beside it, in one place.
        var versions = Files("Pack/v1/fx/Main.fx=10", "Pack/v2/fx/Main.fx=20", "Pack/include/Common" + extension);
        Assert.Equal("reshade-shaders/Shaders/v1/fx/Main.fx", Goes(versions, "Pack/v1/fx/Main.fx"));
        Assert.Equal("reshade-shaders/Shaders/v1/fx/Main.fx", Goes(versions, "Pack/v2/fx/Main.fx"));
        Assert.Equal("reshade-shaders/Shaders/include/Common" + extension, Goes(versions, "Pack/include/Common" + extension));
        Assert.Equal(["v1", "v2"], Assert.Single(versions.Variants).Options.Select(o => o.Title));
        Assert.Equal(["Pack/include/Common" + extension, "Pack/v2/fx/Main.fx"], Analyzer.Resolve(versions, versions.Pick("v2")).InstalledSources());
    }

    [Theory]
    [InlineData("Images/lens.png", true)]
    [InlineData("Pictures/lens.png", true)]
    [InlineData("Screen.png", true)]
    [InlineData("Screens/1.png", true)]
    [InlineData("cover.jpg", true)]
    [InlineData("Banner.png", true)]
    [InlineData("After.png", true)]
    [InlineData("LutPreview.png", true)]
    [InlineData("settings.png", true)]
    [InlineData("Preview.png", false)]
    [InlineData("Screenshots/1.png", false)]
    [InlineData("my screen shot 2.jpg", false)]
    [InlineData("thumbnail.png", false)]
    [InlineData("before_after.png", false)]
    [InlineData("comparison.png", false)]
    [InlineData("How to install.png", false)]
    [InlineData("预览图.png", false)]
    [InlineData("20231005123456_1.jpg", false)]
    public void Only_clear_names_make_a_picture_beside_a_shader_a_preview(string path, bool isTexture) =>
        Assert.Equal(isTexture ? "reshade-shaders/Textures/" + path : null, Goes(Files("a.fx", path), path));

    [Fact]
    public void Pictures_that_explain_are_no_textures()
    {
        var analysis = Files("!Look.ini", "Banner.png", "Look.png", "01. Pick it.JPG", "reshade-shaders/Shaders/a.fx", "reshade-shaders/Textures/dirt.png");
        Assert.All(["Banner.png", "Look.png", "01. Pick it.JPG"], path => Assert.Equal(FileKind.Document, analysis.File(path).Kind));
        // A folder for textures is enough when there is a preset, and nobody explains anything with a .cube.
        var textures = Files("!Look.ini", "Textures/lens.png", "extra/warm.cube");
        Assert.Equal("reshade-shaders/Textures/lens.png", Goes(textures, "Textures/lens.png"));
        Assert.Equal("reshade-shaders/Textures/warm.cube", Goes(textures, "extra/warm.cube"));
        // Without anything for ReShade it is a folder like any other.
        var plain = Files(Pak, "Textures/lens.png", "Shaders/notes.txt", "extra/warm.cube");
        Assert.Equal([Pak], plain.ResolveDefaults().InstalledSources());
        Assert.False(plain.Has(IssueCode.NeedsReShade));
    }

    // ---- versions and copies ----

    [Fact]
    public void Folders_with_different_files_for_one_place_are_a_choice()
    {
        var analysis = Files("!Pack (Day)/Day.ini", "Pack (Day)/reshade-shaders/Shaders/cam.fx=10", "Pack (Day)/reshade-shaders/Textures/logo.png=7",
            "!Pack (Night)/Night.ini", "Pack (Night)/reshade-shaders/Shaders/cam.fx=20", "Pack (Night)/reshade-shaders/Textures/logo.png=7");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(["Pack (Day)", "Pack (Night)"], group.Options.Select(o => o.Title));
        // Each version is complete, the logo both have included.
        var night = Analyzer.Resolve(analysis, analysis.Pick("Pack (Night)"));
        Assert.Equal(["Pack (Night)/Night.ini", "Pack (Night)/reshade-shaders/Shaders/cam.fx", "Pack (Night)/reshade-shaders/Textures/logo.png"], night.InstalledSources());
        AssertNoSharedTarget(night);
    }

    [Fact]
    public void Versions_without_a_shader_folder_are_a_choice_too()
    {
        var analysis = Files("v1/cam.fx=10", "v1/cam.fxh=5", "v2/cam.fx=20", "v2/cam.fxh=5");
        Assert.Equal("reshade-shaders/Shaders/cam.fx", Goes(analysis, "v2/cam.fx"));
        Assert.Equal(["v1", "v2"], Assert.Single(analysis.Variants).Options.Select(o => o.Title));
        Assert.Equal(["v1/cam.fx", "v1/cam.fxh"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Of_the_same_shader_one_is_installed_and_nothing_is_asked()
    {
        var analysis = Files("!A/Day.ini", "A/reshade-shaders/Shaders/cam.fx=10=7", "!B/Night.ini", "B/reshade-shaders/Shaders/cam.fx=10=7", "B/reshade-shaders/Shaders/more.fx", "A/reshade-shaders/Textures/void=0", "B/reshade-shaders/Shaders/empty.h=0", "A/reshade-shaders/Shaders/empty.h=0");
        Assert.Empty(analysis.Variants);
        Assert.False(analysis.Has(IssueCode.DuplicateTarget));
        var files = analysis.ResolveDefaults();
        Assert.Equal(["A/Day.ini", "A/reshade-shaders/Shaders/cam.fx", "A/reshade-shaders/Shaders/empty.h", "B/Night.ini", "B/reshade-shaders/Shaders/more.fx"], files.InstalledSources());
        AssertNoSharedTarget(files);
    }

    [Theory]
    [InlineData("=10=7", "=10=8")]
    [InlineData("=10=7", "=10")]
    [InlineData("=10", "=10")]
    [InlineData("=10=7", "=11=7")]
    public void The_same_size_alone_does_not_make_two_shaders_the_same(string first, string second)
    {
        var analysis = Files("A/Shaders/cam.fx" + first, "B/Shaders/cam.fx" + second);
        Assert.Equal(["A", "B"], Assert.Single(analysis.Variants).Options.Select(o => o.Title));
        Assert.Equal(["B/Shaders/cam.fx"], Analyzer.Resolve(analysis, analysis.Pick("B")).InstalledSources());
    }

    [Fact]
    public void Of_three_folders_the_one_that_differs_is_enough_to_ask()
    {
        var analysis = Files("A/Shaders/cam.fx=10=7", "B/Shaders/cam.fx=10=7", "C/Shaders/cam.fx=10=8");
        Assert.Equal(["A", "B", "C"], Assert.Single(analysis.Variants).Options.Select(o => o.Title));
        AssertNoSharedTarget(analysis.ResolveDefaults());
    }

    [Fact]
    public void A_single_shader_beside_the_whole_set_is_not_the_first_choice()
    {
        var analysis = Files("a fix/cam.fx=10", "reshade-shaders/Shaders/cam.fx=20", "reshade-shaders/Shaders/b.fx", "reshade-shaders/Shaders/c.fx");
        Assert.Equal(["reshade-shaders"], Assert.Single(analysis.Variants).Options.Where(o => o.SelectedByDefault).Select(o => o.Title));
        Assert.Equal(3, analysis.ResolveDefaults().InstalledSources().Length);
    }

    // ---- ReShade itself ----

    [Theory]
    [InlineData("ReShade64.dll")]
    [InlineData("dxgi.dll")]
    [InlineData("some folder/d3d11.dll")]
    public void ReShade_alone_is_recognised(string dll)
    {
        var analysis = Named("ReShade_Setup_6.9.1.zip", dll, dll, "ReShade32.dll", "ReShade64.json", "readme.txt");
        Assert.True(analysis.IsReShadeOnly);
        Assert.False(analysis.IsBankLoaderOnly || analysis.IsLoaderOnly);
        Assert.Equal("ReShade", analysis.SuggestedName);
        Assert.Equal(new PlannedFile(dll, 100, FileKind.ReShadeCore, InstallTarget.Create(TargetRoot.Game, ReShadePaths.Dll)), analysis.ReShade!.Dll);
        Assert.Null(analysis.File(dll).Target);
        Assert.Empty(analysis.Issues);
        Assert.False(analysis.NeedsUserInput);
        Assert.DoesNotContain(analysis.ResolveDefaults(), f => f.Selected && f.Kind == FileKind.ReShadeCore);
    }

    [Fact]
    public void The_one_a_mod_brings_is_not_used()
    {
        var analysis = With("Mod/dxgi.dll", "!Mod/Look.ini", "Mod/dxgi.dll", "Mod/ReShade.ini", "Mod/ReShade.log", "Mod/ReShade.log1", "Mod/reshade-shaders/Shaders/a.fx", "Old/dxgi.dll", Script, Pak);
        Assert.False(IsHeldBack(analysis));
        Assert.False(analysis.IsReShadeOnly);
        Assert.NotNull(analysis.ReShade);
        var note = analysis.Issue(IssueCode.BundledReShade);
        Assert.Equal(IssueSeverity.Info, note.Severity);
        Assert.Contains("自带 ReShade", note.Message);
        Assert.Equal(["Mod/ReShade.ini", "Mod/ReShade.log", "Mod/ReShade.log1", "Mod/dxgi.dll", "Old/dxgi.dll"], note.Paths.Order(StringComparer.Ordinal));
        Assert.False(analysis.Has(IssueCode.ContainsInjector) || analysis.Has(IssueCode.ContainsConfig) || analysis.Has(IssueCode.UnknownFiles));
        Assert.Equal(["Mod/Look.ini", "Mod/reshade-shaders/Shaders/a.fx", Script, Pak], analysis.ResolveDefaults().InstalledSources());

        // The author's settings and nothing else.
        var settings = Files("!Look.ini", "ReShade.ini");
        Assert.Equal(FileKind.ReShadeCore, settings.File("ReShade.ini").Kind);
        Assert.DoesNotContain("自带 ReShade", settings.Issue(IssueCode.BundledReShade).Message);
        // Paks need no ReShade; that it is not used is all there is to say.
        Assert.Equal([IssueCode.BundledReShade], With("dxgi.dll", "dxgi.dll", Pak).Issues.Select(i => i.Code));
    }

    [Fact]
    public void A_dll_that_was_not_found_to_be_ReShade_is_left_out_but_stops_no_preset()
    {
        var analysis = Files("!Look.ini", "dxgi.dll", Script);
        Assert.False(IsHeldBack(analysis));
        var warning = analysis.Issue(IssueCode.ContainsInjector);
        Assert.Equal((IssueSeverity.Warning, "dxgi.dll"), (warning.Severity, Assert.Single(warning.Paths)));
        Assert.Contains("会照常安装", warning.Message);
        Assert.Equal(["Look.ini", Script], analysis.ResolveDefaults().InstalledSources());

        // The same without a script: presets never needed it.
        var preset = Files("!Look.ini", "dxgi.dll", Pak);
        Assert.False(IsHeldBack(preset));
        Assert.Contains("会照常安装", preset.Issue(IssueCode.ContainsInjector).Message);
        Assert.Equal(["Look.ini", Pak], preset.ResolveDefaults().InstalledSources());

        // Another tool is still something the mod needs, and without a preset nothing says that the dll is ReShade.
        foreach (var other in new[] { Script, Pak })
        {
            Assert.True(IsHeldBack(Files("!Look.ini", "version.dll", other)));
            Assert.True(IsHeldBack(Files("dxgi.dll", other)));
        }
    }

    [Theory]
    [InlineData("ReShade64.dll")]
    [InlineData("dxgi.dll")]
    public void Nothing_but_an_unknown_dll_is_refused_with_the_way_to_get_ReShade(string dll)
    {
        var analysis = Files(dll, "ReShade.ini");
        Assert.True(IsHeldBack(analysis));
        Assert.Contains(ReShadePaths.DownloadName, analysis.Issue(IssueCode.NothingInstallable).Message);
        Assert.Null(analysis.ReShade);
        // A hint for a file that is not there, or that is no dll, is no hint.
        Assert.Null(With("other.dll", dll).ReShade);
        Assert.Null(With("Look.ini", "Look.ini", dll).ReShade);
    }

    [Fact]
    public void Add_ons_are_not_supported()
    {
        var mod = Files("!Look.ini", "Toggler.addon64", "Toggler.addon32");
        Assert.False(IsHeldBack(mod));
        Assert.Contains("附加组件", mod.Issue(IssueCode.ContainsInjector).Message);
        Assert.Equal(["Look.ini"], mod.ResolveDefaults().InstalledSources());

        // It comes with the other build of ReShade, which must not become the one for all mods.
        var alone = With("dxgi.dll", "dxgi.dll", "Toggler.addon64", "Toggler.ini");
        Assert.False(alone.IsReShadeOnly);
        Assert.Contains("附加组件", alone.Issue(IssueCode.NothingInstallable).Message);
    }

    [Fact]
    public void Beside_the_other_loaders()
    {
        var ronbank = Analyzer.Analyze(new PackageListing("x.zip", [new("dsound.dll", 1), new("dxgi.dll", 2)], []) { RonbankDll = "dsound.dll", ReShadeDll = "dxgi.dll" });
        Assert.True(ronbank.IsBankLoaderOnly);
        Assert.False(ronbank.IsReShadeOnly);
        Assert.Equal([IssueCode.BundledReShade], ronbank.Issues.Select(i => i.Code));
        var ue4ss = With("Win64/dxgi.dll", "Win64/dwmapi.dll", "Win64/ue4ss/UE4SS.dll", "Win64/ue4ss/UE4SS-settings.ini", "Win64/dxgi.dll");
        Assert.True(ue4ss.IsLoaderOnly);
        Assert.False(ue4ss.IsReShadeOnly);
    }

    // ---- with other content ----

    [Fact]
    public void A_script_folder_stays_whole()
    {
        var analysis = With("Mods/Foo/dxgi.dll", "Mods/Foo/Scripts/main.lua", "!Mods/Foo/look.ini", "Mods/Foo/a.fx", "Mods/Foo/dxgi.dll", "Mods/Foo/Textures/a.png");
        Assert.All(analysis.Files, f => Assert.Equal(FileKind.Ue4ssMod, f.Kind));
        Assert.Null(analysis.ReShade);
        Assert.False(analysis.Has(IssueCode.NeedsReShade));
    }

    [Fact]
    public void Beside_a_script_without_a_folder_nothing_moves_into_the_new_one()
    {
        var analysis = With("dxgi.dll", "Scripts/main.lua", "config.txt", "!Look.ini", "dxgi.dll", "ReShade.ini", "reshade-shaders/Shaders/a.fx", "reshade-shaders/Textures/a.png");
        Assert.NotNull(analysis.NamedScriptFolder);
        Assert.Equal("reshade-presets/Look.ini", Goes(analysis, "Look.ini"));
        Assert.Equal("reshade-shaders/Textures/a.png", Goes(analysis, "reshade-shaders/Textures/a.png"));
        Assert.Equal(FileKind.ReShadeCore, analysis.File("ReShade.ini").Kind);
        Assert.Equal(FileKind.Ue4ssMod, analysis.File("config.txt").Kind);
        Assert.NotNull(analysis.ReShade);
    }

    [Fact]
    public void Until_somebody_looked_at_the_ini_files_beside_such_a_script_they_can_be_told_from_its_own()
    {
        string[] files = ["Scripts/main.lua", "Scripts/look.ini", "Look.ini", "extra/Other.ini", "reshade-shaders/Shaders/a.fx"];
        var first = Files(files);
        Assert.NotNull(first.NamedScriptFolder);
        // Nothing says yet that they are presets. The manager looks at those that are not below Scripts or dlls.
        Assert.All(["Look.ini", "extra/Other.ini", "Scripts/look.ini"], path => Assert.Equal(FileKind.Ue4ssMod, first.File(path).Kind));
        Assert.Equal("reshade-shaders/Shaders/a.fx", Goes(first, "reshade-shaders/Shaders/a.fx"));

        var second = Files(["!Look.ini", "!extra/Other.ini", .. files.Except(["Look.ini", "extra/Other.ini"])]);
        Assert.Equal(["Look.ini", "Other.ini"], PresetNames(second));
        Assert.Equal(FileKind.Ue4ssMod, second.File("Scripts/look.ini").Kind);
        Assert.Equal(first.NamedScriptFolder, second.NamedScriptFolder);
        // The same without any shader.
        Assert.Equal(["Look.ini"], PresetNames(Files("Scripts/main.lua", "!Look.ini")));
    }

    [Fact]
    public void An_archive_that_was_exported_comes_back_the_same()
    {
        var first = Files("!Day/ReShadePreset.ini", "!Night/ReShadePreset.ini", "Pack/Shaders/a.fx", "Pack/Shaders/mask.png=5", "Pack/Textures/mask.png=6", "Pack/Textures/CX/0.png", "Pack/Shaders/noise.bin", Pak);
        var installed = first.ResolveDefaults().Where(f => f.Selected && f.Target is not null).ToList();
        var again = Files([.. installed.Select(f => (f.Kind == FileKind.ReShadePreset ? "!" : "") + f.Target!.RelativePath + "=" + f.Size)]);
        Assert.Equal(installed.Select(f => (f.Kind, f.Target!.Key)).Order(), again.ResolveDefaults().Where(f => f.Selected && f.Target is not null).Select(f => (f.Kind, f.Target!.Key)).Order());
    }

    [Fact]
    public void Messages_are_sentences()
    {
        var analysis = With("a/dxgi.dll", "a/dxgi.dll", "!Look.ini", "ReShade.ini", "d3d11.dll", "x.addon64");
        Assert.All(analysis.Issues, i => Assert.EndsWith("。", i.Message));
        Assert.All(analysis.Issues, i => Assert.DoesNotContain('！', i.Message));
    }

    [Fact]
    public void A_thousand_shaders_take_no_time()
    {
        string[] files = [.. Enumerable.Range(0, 4000).Select(i => $"Pack/{(i % 2 == 0 ? "Shaders" : "Textures")}/Sub{i % 40}/{i}.{(i % 2 == 0 ? "fx" : "png")}"), .. Enumerable.Range(0, 100).Select(i => $"!Pack/{i}/Look.ini")];
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var analysis = Files(files);
        Assert.Equal(4100, analysis.ResolveDefaults().InstalledSources().Length);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), watch.Elapsed.ToString());
    }
}

file static class Targets
{
    public static string FileName(this InstallTarget target) => target.RelativePath[(target.RelativePath.LastIndexOf('/') + 1)..];
}
