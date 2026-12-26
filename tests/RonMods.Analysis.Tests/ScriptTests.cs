using RonMods.Contracts;
using static RonMods.Analysis.Tests.Support;

namespace RonMods.Analysis.Tests;

public class ScriptFolderTests
{
    private const string New = "Game:ReadyOrNot/Binaries/Win64/ue4ss/Mods/";

    private static string[] Installed(PackageAnalysis analysis, params string[] options) =>
        Analyzer.Resolve(analysis, analysis.Pick(options)).InstalledSources();

    [Fact]
    public void Everything_in_a_script_folder_belongs_to_it_except_paks()
    {
        var analysis = Analyze("Lean/Scripts/main.lua", "Lean/bin/Helper.exe", "Lean/version.dll", "Lean/readme.txt", "Lean/set.ini", "Lean/a.sav", "Lean/x.zip",
            "Lean/v.mp4", "Lean/b.bank", "Lean/inner/Scripts/main.lua", "Lean/pakchunk99-Lean_P.pak");
        Assert.All(analysis.Files.Where(f => !f.SourcePath.EndsWith(".pak", StringComparison.Ordinal)), f =>
        {
            Assert.Equal(FileKind.Ue4ssMod, f.Kind);
            Assert.Equal(New + f.SourcePath, f.Target!.ToString());
        });
        Assert.Equal(FileKind.Pak, analysis.File("Lean/pakchunk99-Lean_P.pak").Kind);
        Assert.Empty(analysis.Variants);
        Assert.Equal(11, Installed(analysis).Length);
        Assert.Equal([IssueCode.ContainsCode, IssueCode.NeedsUe4ss], analysis.Issues.Select(i => i.Code));
        Assert.Equal("这个 mod 含有会在你电脑上运行的代码，请只使用你信任的来源。其中还有独立程序：Helper.exe。", analysis.Issue(IssueCode.ContainsCode).Message);
    }

    [Theory]
    [InlineData("ue4ss/mods/Foo Bar/data.bin", "Foo Bar/data.bin")]
    [InlineData("Win64/Mods/Foo/data.bin", "Foo/data.bin")]
    [InlineData("w/ue4ss/x/ue4ss/Mods/Foo/data.bin", "Foo/data.bin")]
    public void A_folder_in_UE4SS_Mods_needs_no_main_script(string path, string below)
    {
        var analysis = Analyze(path);
        Assert.Equal(FileKind.Ue4ssMod, analysis.File(path).Kind);
        Assert.Equal(New + below, analysis.TargetOf(path));
    }

    [Theory]
    [InlineData("Scripts/main.lua", "Scripts/util.lua", "enabled.txt")]
    [InlineData("dlls/main.dll", "dlls/x.dll", "enabled.txt")]
    [InlineData("ue4ss/Mods/Scripts/main.lua", "ue4ss/Mods/Scripts/util.lua", "ue4ss/Mods/enabled.txt")]
    public void A_script_without_a_folder_of_its_own_gets_the_name_of_the_archive(params string[] paths)
    {
        var analysis = Analyze([.. paths, "Paks/pakchunk99-X_P.pak", "readme.txt"]);
        Assert.Equal("Some Mod", analysis.NamedScriptFolder);
        Assert.All(paths, p => Assert.Equal(New + "Some Mod/" + p.Replace("ue4ss/Mods/", ""), analysis.TargetOf(p)));
        Assert.Equal([.. paths.Append("Paks/pakchunk99-X_P.pak").Order(StringComparer.Ordinal)], Installed(analysis));
        Assert.Equal(IssueSeverity.Info, analysis.Issue(IssueCode.ScriptFolderNamed).Severity);
        Assert.Contains("“Some Mod”", analysis.Issue(IssueCode.ScriptFolderNamed).Message);
    }

    [Fact]
    public void Everything_in_an_archive_that_is_only_the_inside_of_a_script_folder_stays_together()
    {
        // Nexus 9898.
        var analysis = AnalyzeNamed("Force Arrest Mod 9898 V6 2026-12-23T16-09Z ludXAjz3j.zip", "enabled.txt", "mods.txt", "Scripts/config.lua", "Scripts/main.lua", "data/words.txt", "__MACOSX/._enabled.txt");
        Assert.Equal(["Scripts/config.lua", "Scripts/main.lua", "data/words.txt", "enabled.txt"], Installed(analysis));
        Assert.Equal(New + "Force Arrest Mod/data/words.txt", analysis.TargetOf("data/words.txt"));
        Assert.Empty(analysis.Variants);
        Assert.Equal([IssueCode.ContainsCode, IssueCode.NeedsUe4ss, IssueCode.ScriptFolderNamed], analysis.Issues.Select(i => i.Code));
    }

    [Theory]
    [InlineData("强制逮捕 V2.zip", "强制逮捕")]
    [InlineData("Force_Arrest_v1.2.7z", "Force_Arrest")]
    [InlineData("Better A.I (1).zip", "Better A I")]
    [InlineData("M4A1.zip", "M4A1")]
    [InlineData("Keybinds.zip", "Keybinds mod")]
    [InlineData("shared.zip", "shared mod")]
    public void Name_of_the_script_folder(string archive, string folder)
    {
        var analysis = AnalyzeNamed(archive, "Scripts/main.lua");
        Assert.Equal(New + folder + "/Scripts/main.lua", analysis.TargetOf("Scripts/main.lua"));
        // Could be a new script for another mod.
        Assert.Equal(IssueSeverity.Warning, analysis.Issue(IssueCode.ScriptFolderNamed).Severity);
    }

    [Theory]
    [InlineData("enabled.txt", "Scripts/main.lua", "Scripts/util.lua", "enabled.txt")]
    [InlineData("Some Mod.zip", "Scripts/main.lua", "Win64/Mods/Scripts/main.lua", "enabled.txt")]
    public void A_script_nobody_can_name_is_not_installed(string source, params string[] paths)
    {
        var analysis = AnalyzeNamed(source, paths);
        Assert.All(analysis.Files, f => { Assert.Equal(FileKind.Unknown, f.Kind); Assert.Null(f.Target); });
        Assert.Contains("没有自己的文件夹", analysis.Issue(IssueCode.NothingInstallable).Message);
        Assert.False(analysis.Has(IssueCode.ContainsCode));

        var withPak = AnalyzeNamed(source, [.. paths, "Paks/pakchunk99-X_P.pak"]);
        Assert.Equal(["Paks/pakchunk99-X_P.pak"], Installed(withPak));
        Assert.Equal(IssueSeverity.Warning, withPak.Issue(IssueCode.UnknownFiles).Severity);
        Assert.Equal(3, withPak.Issue(IssueCode.UnknownFiles).Paths.Count);
    }

    [Fact]
    public void Folders_that_come_with_UE4SS_are_not_taken_from_a_mod()
    {
        var analysis = Analyze("Mods/Keybinds/Scripts/main.lua", "Mods/shared/UEHelpers/UEHelpers.lua", "Mods/Shared/mylib/a.lua", "Mods/Foo/Scripts/main.lua");
        Assert.Equal(FileKind.Ue4ssCore, analysis.File("Mods/Keybinds/Scripts/main.lua").Kind);
        Assert.Equal(FileKind.Ue4ssCore, analysis.File("Mods/shared/UEHelpers/UEHelpers.lua").Kind);
        Assert.Equal(FileKind.Ue4ssMod, analysis.File("Mods/Shared/mylib/a.lua").Kind);
        Assert.Equal(["Mods/Foo/Scripts/main.lua", "Mods/Shared/mylib/a.lua"], Installed(analysis));
        Assert.Null(analysis.Loader);
        Assert.True(analysis.Has(IssueCode.BundledUe4ss));

        var only = Analyze("Keybinds/Scripts/main.lua");
        Assert.Contains("UE4SS 自己的", only.Issue(IssueCode.NothingInstallable).Message);
    }

    [Fact]
    public void Same_script_folder_in_two_versions_is_one_choice_with_the_paks_beside_it()
    {
        var analysis = Analyze("Easy/ue4ss/Mods/Foo/Scripts/main.lua", "Easy/ue4ss/Mods/Foo/easy.txt", "Easy/Paks/pakchunk99-E_P.pak",
            "Hard/ue4ss/Mods/Foo/Scripts/main.lua", "Hard/ue4ss/Mods/Foo/hard.txt", "Hard/Paks/pakchunk99-H_P.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.ExactlyOne, group.Mode);
        Assert.Equal(["Easy", "Hard"], group.Options.Select(o => o.Title));
        Assert.Equal(["Hard/Paks/pakchunk99-H_P.pak", "Hard/ue4ss/Mods/Foo/Scripts/main.lua", "Hard/ue4ss/Mods/Foo/hard.txt"], Installed(analysis, "Hard"));
        Assert.True(analysis.Has(IssueCode.DuplicateTarget));
    }

    [Fact]
    public void Same_named_folders_exclude_each_other_without_a_common_file_and_the_startable_one_is_the_default()
    {
        var analysis = Analyze("A patch/Foo/config.lua", "B full/Foo/Scripts/main.lua", "B full/Foo/enabled.txt", "A patch/Mods/Foo/config.lua");
        Assert.Equal(FileKind.Unknown, analysis.File("A patch/Foo/config.lua").Kind);

        analysis = Analyze("A patch/ue4ss/Mods/Foo/config.lua", "B full/ue4ss/Mods/foo/Scripts/main.lua", "B full/ue4ss/Mods/foo/enabled.txt");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.ExactlyOne, group.Mode);
        Assert.Equal(["B full/ue4ss/Mods/foo/Scripts/main.lua", "B full/ue4ss/Mods/foo/enabled.txt"], Installed(analysis));
        Assert.Equal(["A patch/ue4ss/Mods/Foo/config.lua"], Installed(analysis, "A patch"));
    }

    [Fact]
    public void A_choice_between_paks_never_splits_a_script_folder()
    {
        var analysis = Analyze("Foo/Scripts/main.lua", "Foo/paks/Red/pakchunk99-F_P.pak", "Foo/paks/Red/note.txt", "Foo/paks/Blue/pakchunk99-F_P.pak", "Foo/paks/Blue/note.txt");
        var group = Assert.Single(analysis.Variants);
        Assert.All(group.Options.SelectMany(o => o.SourcePaths), p => Assert.EndsWith(".pak", p, StringComparison.Ordinal));
        Assert.Equal(["Foo/Scripts/main.lua", "Foo/paks/Blue/note.txt", "Foo/paks/Red/note.txt", "Foo/paks/Red/pakchunk99-F_P.pak"], Installed(analysis, "Red"));

        // The same pak inside and outside: whichever is taken, the script stays.
        analysis = Analyze("Foo/Scripts/main.lua", "Foo/pakchunk99-F_P.pak", "Paks/pakchunk99-F_P.pak");
        Assert.Equal(["Foo/Scripts/main.lua", "Paks/pakchunk99-F_P.pak"], Installed(analysis, "Paks"));
    }

    [Fact]
    public void Optional_scripts_are_off_and_stay_with_what_lies_beside_them()
    {
        var analysis = Analyze("pakchunk99-Main_P.pak", "Optional/Loud/Foo/Scripts/main.lua", "Optional/Loud/Foo/enabled.txt", "Optional/Loud/pakchunk99-Loud_P.pak",
            "Optional/Bar/Scripts/main.lua", "Optional/LogicMods/Menu.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.AnyNumber, group.Mode);
        Assert.Equal(["Bar", "Loud", "Menu"], group.Options.Select(o => o.Title).Order(StringComparer.Ordinal));
        Assert.All(group.Options, o => Assert.False(o.SelectedByDefault));
        Assert.Equal(["pakchunk99-Main_P.pak"], Installed(analysis));
        Assert.Equal(["Optional/Loud/Foo/Scripts/main.lua", "Optional/Loud/Foo/enabled.txt", "Optional/Loud/pakchunk99-Loud_P.pak", "pakchunk99-Main_P.pak"], Installed(analysis, "Loud"));
        Assert.All(Analyzer.Resolve(analysis, ImportChoices.Defaults(analysis)), f => Assert.NotNull(f.Target));
    }

    [Fact]
    public void Optional_part_packed_like_the_game_folder_is_one_tick()
    {
        var analysis = Analyze("Main/ReadyOrNot/Binaries/Win64/ue4ss/Mods/Foo/Scripts/main.lua",
            "Optional/ReadyOrNot/Binaries/Win64/ue4ss/Mods/Bar/Scripts/main.lua", "Optional/ReadyOrNot/Content/Paks/pakchunk99-Bar_P.pak");
        var option = Assert.Single(Assert.Single(analysis.Variants).Options);
        Assert.Equal(("Bar", 2, false), (option.Title, option.SourcePaths.Count, option.SelectedByDefault));
        Assert.Single(Installed(analysis));
    }

    [Fact]
    public void An_optional_folder_around_everything_means_nothing()
    {
        var analysis = Analyze("Optional files/Foo/Scripts/main.lua", "Optional files/Foo/enabled.txt");
        Assert.Empty(analysis.Variants);
        Assert.Equal(2, Installed(analysis).Length);
        // Nor does one inside a script folder.
        Assert.Empty(Analyze("Foo/Scripts/main.lua", "Foo/optional/x.lua", "pakchunk99-A_P.pak").Variants);
    }

    [Fact]
    public void Warnings_about_dlls_names_and_start_order()
    {
        var analysis = Analyze("Mods/Foo 1.2/dlls/main.dll", "Mods/Bar/Scripts/main.lua", "Mods/mods.txt");
        Assert.Equal(["Mods/Foo 1.2/dlls/main.dll"], analysis.Issue(IssueCode.MayNeedExactUe4ss).Paths);
        Assert.Contains("Foo 1.2", analysis.Issue(IssueCode.DotInScriptFolder).Message);
        Assert.Equal(["Mods/mods.txt"], analysis.Issue(IssueCode.MayNeedScriptOrder).Paths);
        Assert.Equal("Mods/mods.txt", analysis.ModsTxtPath);
        Assert.False(analysis.Has(IssueCode.BundledUe4ss));
        Assert.DoesNotContain("Mods/mods.txt", Installed(analysis));

        // A loose one that an installer copies counts too; one inside a script folder is that mod's own file.
        Assert.Equal("payload/mods.txt", Analyze("payload/mods.txt", "payload/Mods/Foo/Scripts/main.lua").ModsTxtPath);
        Assert.Null(Analyze("Mods/Foo/Scripts/main.lua", "Mods/Foo/mods.txt").ModsTxtPath);
    }

    [Theory]
    [InlineData("Win64/version.dll", true)]
    [InlineData("dsound.dll", true)]
    [InlineData("Optional/dxgi.dll", false)]
    [InlineData("ReShade/dxgi.dll", false)]
    [InlineData("Win64/ue4ss/Mods/Foo/dlls/version.dll", false)]
    [InlineData("Win64/other.dll", false)]
    public void A_dll_beside_the_game_program_stops_a_script_mod(string path, bool blocked)
    {
        var analysis = Analyze("Win64/ue4ss/Mods/Foo/Scripts/main.lua", path);
        Assert.Equal(blocked, analysis.Issues.Any(i => i.Severity == IssueSeverity.Blocking));
        if (blocked) Assert.Contains(path[(path.LastIndexOf('/') + 1)..], analysis.Issue(IssueCode.ContainsInjector).Message);
        // Without a script there is nothing that would be left half done.
        Assert.Equal(IssueSeverity.Warning, Analyze("pakchunk99-X_P.pak", "Win64/version.dll").Issue(IssueCode.ContainsInjector).Severity);
    }

    [Fact]
    public void Files_of_the_game_itself_are_ignored_and_do_not_stop_the_import()
    {
        var analysis = Analyze("Win64/ReadyOrNotSteam-Win64-Shipping.exe", "Win64/D3D12/D3D12Core.dll", "Win64/dbghelp.dll", "Win64/dxgi.dll", "Win64/ue4ss/Mods/Foo/Scripts/main.lua");
        Assert.Equal(3, analysis.Issue(IssueCode.ContainsGameFiles).Paths.Count);
        Assert.Equal(FileKind.Injector, analysis.File("Win64/dxgi.dll").Kind);
        Assert.DoesNotContain(analysis.Issues, i => i.Severity == IssueSeverity.Blocking);
        Assert.False(analysis.Has(IssueCode.ContainsExecutable));
        Assert.Equal(["Win64/ue4ss/Mods/Foo/Scripts/main.lua"], Installed(analysis));
    }

    [Fact]
    public void LogicMods_pak_that_needs_utoc_files_is_not_installed()
    {
        var analysis = Analyze("LogicMods/A.pak", "LogicMods/A.utoc", "LogicMods/A.ucas");
        Assert.All(analysis.Files, f => Assert.Null(f.Target));
        Assert.True(analysis.Has(IssueCode.ContainsIoStore));
    }
}

public class LoaderTests
{
    private const long Dll400 = 20_713_984, Proxy400 = 279_552, Dll301 = 16_263_680, Proxy301 = 58_368;

    private static PackageAnalysis Sized(string source, params (string Path, long Size)[] files) =>
        Analyzer.Analyze(new PackageListing(source, files.Select(f => new PackageEntry(f.Path, f.Size)).ToList(), []));

    [Theory]
    [InlineData("", Ue4ssLayout.New)]
    [InlineData("Copy these/Win64/", Ue4ssLayout.New)]
    [InlineData("", Ue4ssLayout.Old)]
    [InlineData("ue4ss/", Ue4ssLayout.Old)]
    public void Official_release(string wrapper, Ue4ssLayout layout)
    {
        var isNew = layout == Ue4ssLayout.New;
        var root = wrapper + (isNew ? "ue4ss/" : "");
        var analysis = Sized("UE4SS.zip", (wrapper + "dwmapi.dll", isNew ? Proxy400 : Proxy301), (root + "UE4SS.dll", isNew ? Dll400 : Dll301), (root + "UE4SS-settings.ini", 9), (root + "LICENSE", 9),
            (root + "README.md", 9), (root + "UE4SS.log", 9), (root + "Mods/mods.txt", 9), (root + "Mods/mods.json", 9), (root + "mods/BPModLoaderMod/load_order.txt", 9), (root + "UE4SS_Signatures/A.lua", 9),
            (root + "Mods/shared/Types.lua", 9));
        var loader = analysis.Loader!;
        Assert.Equal((layout, isNew ? "4.0.0" : "3.0.1", true), (loader.Layout, loader.Version, loader.Complete));
        var target = isNew ? "ReadyOrNot/Binaries/Win64/ue4ss/" : "ReadyOrNot/Binaries/Win64/";
        Assert.Equal(new[] { "ReadyOrNot/Binaries/Win64/dwmapi.dll", target + "UE4SS.dll", target + "UE4SS-settings.ini", target + "Mods/BPModLoaderMod/load_order.txt", target + "UE4SS_Signatures/A.lua", target + "Mods/shared/Types.lua" }.Order(StringComparer.Ordinal),
            loader.Files.Select(f => f.Target!.RelativePath).Order(StringComparer.Ordinal));
        Assert.True(analysis.IsLoaderOnly);
        Assert.Empty(analysis.Issues);
        Assert.Equal(root + "Mods/mods.txt", analysis.ModsTxtPath);
        Assert.All(loader.Files, f => Assert.Null(analysis.File(f.SourcePath).Target));
        Assert.All(analysis.ResolveDefaults().Where(f => f.Kind == FileKind.Ue4ssCore), f => Assert.False(f.Selected));
    }

    [Fact]
    public void Loader_with_a_mod_is_reported_and_kept_apart()
    {
        var analysis = Sized("m.zip", ("dwmapi.dll", Proxy301), ("UE4SS.dll", Dll301), ("UE4SS-settings.ini", 1), ("Mods/Foo/Scripts/main.lua", 1), ("UE4SS.pdb", 1));
        Assert.False(analysis.IsLoaderOnly);
        Assert.False(analysis.Has(IssueCode.WrongUe4ssPackage));
        Assert.Contains("3.0.1", analysis.Issue(IssueCode.BundledUe4ss).Message);
        Assert.Equal(["Mods/Foo/Scripts/main.lua"], analysis.ResolveDefaults().InstalledSources());
        Assert.True(ImportChoices.Defaults(analysis).UseBundledLoader);
    }

    [Fact]
    public void Incomplete_UE4SS_alone_says_what_is_missing()
    {
        var analysis = Sized("u.zip", ("ue4ss/UE4SS.dll", Dll400), ("ue4ss/UE4SS-settings.ini", 1));
        Assert.Equal((Ue4ssLayout.New, false), (analysis.Loader!.Layout, analysis.Loader.Complete));
        Assert.False(analysis.IsLoaderOnly);
        Assert.Contains("缺少 dwmapi.dll", analysis.Issue(IssueCode.NothingInstallable).Message);

        analysis = Sized("u.zip", ("dwmapi.dll", Proxy400), ("ue4ss/UE4SS-settings.ini", 1), ("ue4ss/Mods/Foo/Scripts/main.lua", 1));
        Assert.Contains("缺少 UE4SS.dll", analysis.Issue(IssueCode.BundledUe4ss).Message);
        Assert.False(analysis.Has(IssueCode.NothingInstallable));
        Assert.False(ImportChoices.Defaults(analysis).UseBundledLoader);
    }

    [Fact]
    public void Old_proxy_with_the_new_layout_can_not_work()
    {
        var analysis = Sized("u.zip", ("dwmapi.dll", Proxy301), ("ue4ss/UE4SS.dll", Dll400), ("ue4ss/UE4SS-settings.ini", 1));
        Assert.False(analysis.Loader!.Complete);
        Assert.Contains("不是同一个版本", analysis.Issue(IssueCode.NothingInstallable).Message);
    }

    [Fact]
    public void Of_two_loaders_one_complete_one_is_offered()
    {
        var analysis = Sized("u.zip", ("3.0.1/dwmapi.dll", Proxy301), ("3.0.1/UE4SS.dll", Dll301), ("3.0.1/UE4SS-settings.ini", 1),
            ("4.0.0/dwmapi.dll", Proxy400), ("4.0.0/ue4ss/UE4SS.dll", Dll400), ("4.0.0/ue4ss/UE4SS-settings.ini", 1));
        Assert.Equal("4.0.0", analysis.Loader!.Version);
        Assert.Equal(3, analysis.Loader.Files.Count);
    }

    [Theory]
    [InlineData("UE4SS.zip", "dwmapi.dll", "ue4ss/UE4SS.dll", "ue4ss/UE4SS-settings.ini", "ue4ss/UE4SS.pdb")]
    [InlineData("zCustomGameConfigs.zip", "Readme.md", "Avowed/UE4SS_Signatures/GMalloc.lua")]
    [InlineData("configs.zip", "Avowed/UE4SS-settings.ini", "Wukong/VTableLayout.ini")]
    [InlineData("zMapGenBP.zip", "Readme.md", "Content/MapGen/MapCreator.uasset")]
    [InlineData("map.zip", "Content/MapGen/MapSpawnStruct.uasset")]
    public void Downloads_for_mod_authors_are_refused(string source, params string[] paths)
    {
        var analysis = AnalyzeNamed(source, paths);
        var issue = analysis.Issue(IssueCode.WrongUe4ssPackage);
        Assert.Equal(IssueSeverity.Blocking, issue.Severity);
        Assert.Contains("UE4SS_v4.0.0.zip", issue.Message);
        Assert.Null(analysis.Loader);
        Assert.False(analysis.IsLoaderOnly);
        Assert.False(analysis.Has(IssueCode.NothingInstallable));
        Assert.Empty(analysis.ResolveDefaults().InstalledSources());
    }
}
