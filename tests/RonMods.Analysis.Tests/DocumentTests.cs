using RonMods.Contracts;

namespace RonMods.Analysis.Tests;

public class DocumentTests
{
    private static string[] Shown(params string[] paths) =>
        [.. ModDocuments.ToKeep(Support.Analyze(paths).ResolveDefaults()).Select(f => f.LibraryPath)];

    [Theory]
    [InlineData("Readme.txt")]
    [InlineData("My Mod/!!! READ ME FIRST - poses and autosave.txt")]
    [InlineData("Ready Or Not/Re\u0430dMe.txt")] // a Russian letter in the middle
    [InlineData("必读.txt")]
    [InlineData("渲染文件安装事项.txt")]
    [InlineData("LISEZ-MOI.txt")]
    [InlineData("ინსტრუქცია.txt")]
    [InlineData("obrigatorio arquivo worldGan dentro dessa pasta.txt")]
    [InlineData("CONTACT.md")]
    [InlineData("RoN VA v8.0 Changelog README.txt")]
    [InlineData("PATH.txt")]
    [InlineData("files.txt")]
    [InlineData("how to check the md5.txt")]
    [InlineData("0123456789abcdef.txt")] // too short
    [InlineData("0123456789abcdef0123456789abcdef.md")]
    public void Every_text_beside_a_mod_is_a_document(string path) => Assert.Equal([path], Shown("a.pak", path));

    [Theory]
    [InlineData("LICENSE.txt")]
    [InlineData("UE4SS-LICENSE.txt")]
    [InlineData("THIRD_PARTY_NOTICES.md")]
    [InlineData("files/licenses/UE4SS.txt")]
    [InlineData("__MACOSX/._readme.txt")]
    [InlineData("Win64/ue4ss/Docs/lua-api/examples.md")]
    [InlineData("fomod/readme.txt")]
    [InlineData("steam_appid.txt")]
    [InlineData("guide.pdf")]
    [InlineData("install.html")]
    [InlineData("SHA256SUMS.txt")]
    [InlineData("x/sha256.txt")]
    [InlineData("MD5.txt")]
    [InlineData("checksums.md")]
    [InlineData("0123456789abcdef0123456789ABCDEF.txt")]
    [InlineData("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08.txt")]
    public void What_belongs_to_something_else_is_none(string path) => Assert.Empty(Shown("a.pak", path));

    [Fact]
    public void The_readme_of_a_UE4SS_that_comes_along_is_not_the_one_of_the_mod() =>
        Assert.Equal(["Final/readme.txt", "Final/Foo/README.md"], Shown("Final/UE4SS.dll", "Final/dwmapi.dll", "Final/UE4SS-settings.ini", "Final/README.md", "Final/Changelog.md", "Final/readme.txt", "Final/Foo/README.md", "Final/Foo/a.pak"));

    /// <summary>A wrong guess about documents must never cost a mod one of its files.</summary>
    [Theory]
    [InlineData("settings.txt", false)]
    [InlineData("speed.txt", false)]
    [InlineData("PvPCore/MapData/bombs_RoN_Meth_Core.txt", false)]
    [InlineData("enabled.txt", false)]
    [InlineData("Scripts/main.lua", false)]
    [InlineData("README.txt", true)]
    [InlineData("CONFIG.md", true)]
    [InlineData("help_settings.txt", false)]
    public void A_file_in_a_script_folder_is_installed_whether_it_is_shown_or_not(string name, bool shown)
    {
        var path = "Foo/" + name;
        var files = Support.Analyze([.. new[] { "Foo/Scripts/main.lua", "a.pak", path }.Distinct()]).ResolveDefaults();
        var file = files.Single(f => f.LibraryPath == path);
        Assert.True(file.Selected && file.Kind == FileKind.Ue4ssMod && file.Target is not null);
        // Already part of the mod, so it is not kept a second time as something that is not installed.
        Assert.Empty(ModDocuments.ToKeep(files));
        var mod = new ModPackage(Guid.NewGuid(), "x", "x", null, new ModSource(null, null, null, null, null), DateTimeOffset.Now, files, null);
        Assert.Equal(shown ? [path] : [], ModDocuments.Of(mod).Select(f => f.LibraryPath));
        Assert.Contains(path, mod.InstallFiles.Select(f => f.LibraryPath));
    }

    /// <summary>The author packed the inside of the script folder, and a pak with it.</summary>
    [Theory]
    [InlineData("settings.txt")]
    [InlineData("speed.txt")]
    [InlineData("config.ini")]
    [InlineData("options.json")]
    [InlineData("helper.lua")]
    [InlineData("helper.txt")]
    [InlineData("options guide.txt")]
    [InlineData("notes.md")]
    public void What_lies_beside_the_scripts_goes_with_them_also_when_there_is_a_pak(string name)
    {
        foreach (var top in new[] { "", "ue4ss/Mods/" })
        {
            var files = Support.AnalyzeNamed("Fast Run-1234-1-0-1797480690.zip", top + "Scripts/main.lua", top + name, top + "README.txt", top + "LICENSE.txt", "x/pakchunk99-Run_P.pak").ResolveDefaults();
            var file = files.Single(f => f.LibraryPath == top + name);
            Assert.True(file.Selected && file.Target?.RelativePath == $"ReadyOrNot/Binaries/Win64/ue4ss/Mods/Fast Run/{name}", $"{top}{name}: {file.Kind} {file.Target}");
            Assert.Equal([top + "README.txt"], ModDocuments.ToKeep(files).Select(f => f.LibraryPath));
        }
    }

    [Theory]
    [InlineData("Paks/a_P.pak")]
    [InlineData("x.png")]
    public void Another_script_beside_the_nameless_one_stays_a_mod_of_its_own(string other)
    {
        var files = Support.AnalyzeNamed("FastRun.zip", "Scripts/main.lua", "OtherMod/Scripts/main.lua", "OtherMod/settings.txt", "lib/a.lua", other).ResolveDefaults();
        string? Place(string path) => files.Single(f => f.LibraryPath == path).Target?.RelativePath[(Ue4ssPaths.ModsRoot(Ue4ssLayout.New).Length + 1)..];
        Assert.Equal(("FastRun/Scripts/main.lua", "OtherMod/Scripts/main.lua", "OtherMod/settings.txt", "FastRun/lib/a.lua"), (Place("Scripts/main.lua"), Place("OtherMod/Scripts/main.lua"), Place("OtherMod/settings.txt"), Place("lib/a.lua")));
    }

    [Theory]
    [InlineData("settings.txt")]
    [InlineData("my_config.txt")]
    [InlineData("Key Options.txt")]
    [InlineData("suspect-flee-rules.txt")]
    public void Settings_that_belong_to_no_script_folder_are_not_shown_either(string name) => Assert.Empty(Shown("a.pak", "Foo/Scripts/main.lua", "Bar/Scripts/main.lua", name));

    private const string InMods = "ReadyOrNot/Binaries/Win64/ue4ss/Mods/";

    [Theory]
    [InlineData("data.csv")]
    [InlineData("list.dat")]
    [InlineData("conf.toml")]
    [InlineData("conf.yaml")]
    [InlineData("helper.dll")]
    [InlineData("icon.png")]
    [InlineData("sounds/hit.wav")]
    [InlineData("data/deep/table.txt")]
    [InlineData("data/table.lua")]
    public void Everything_beside_the_scripts_goes_with_them_also_when_there_is_a_pak(string name)
    {
        var file = Support.AnalyzeNamed("Fast Run-1234-1-0-1797480690.zip", "Scripts/main.lua", name, "Paks/pakchunk99-Run_P.pak").ResolveDefaults().Single(f => f.LibraryPath == name);
        Assert.Equal(InMods + "Fast Run/" + name, file.Target?.RelativePath);
    }

    [Theory]
    [InlineData("version.dll", FileKind.Injector)]
    [InlineData("Install.exe", FileKind.Executable)]
    [InlineData("setup.bat", FileKind.Executable)]
    [InlineData("Engine.ini", FileKind.Config)]
    [InlineData("other.zip", FileKind.NestedArchive)]
    [InlineData("guide.pdf", FileKind.Document)]
    [InlineData("readme.txt", FileKind.Document)]
    [InlineData("Voices/readme.txt", FileKind.Document)] // the folder has voices in it
    [InlineData("fomod/info.xml", FileKind.Document)]
    public void What_has_another_place_or_none_stays_out_of_the_script_folder(string name, FileKind kind) =>
        Assert.Equal((kind, null), Support.AnalyzeNamed("Fast Run-1234-1-0-1797480690.zip", "Scripts/main.lua", name, "Paks/pakchunk99-Run_P.pak", "Voices/a.ogg").Files.Where(f => f.SourcePath == name).Select(f => (f.Kind, f.Target)).Single());

    [Theory]
    [InlineData("settings.txt", "Foo/Scripts/main.lua")]
    [InlineData("FooConfig.json", "Foo/Scripts/main.lua")]
    [InlineData("foo.ini", "Foo/Scripts/main.lua")]
    [InlineData("key_options.toml", "Mods/Foo/dlls/main.dll")]
    [InlineData("Wrapper/settings.txt", "Wrapper/Foo/Scripts/main.lua")]
    [InlineData("Wrapper/settings.txt", "Wrapper/ue4ss/Mods/Foo/Scripts/main.lua")]
    public void Settings_outside_the_only_script_folder_go_into_it_and_the_player_is_told(string name, string start)
    {
        var analysis = Support.Analyze(name, start, "a.pak", "ue4ss/Mods/BPModLoaderMod/Scripts/main.lua");
        Assert.Equal(InMods + "Foo/" + name[(name.LastIndexOf('/') + 1)..], analysis.ResolveDefaults().Single(f => f.LibraryPath == name).Target?.RelativePath);
        Assert.Equal([name], analysis.Issue(IssueCode.ScriptSettingsMoved).Paths);
        Assert.Contains("“Foo”", analysis.Issue(IssueCode.ScriptSettingsMoved).Message);
    }

    [Theory]
    [InlineData("settings.txt", "Foo/Scripts/main.lua", "Bar/Scripts/main.lua")] // whose?
    [InlineData("settings.txt", "Foo/Scripts/main.lua", "Foo/settings.txt")] // has its own
    [InlineData("ue4ss/Mods/settings.txt", "ue4ss/Mods/Foo/Scripts/main.lua")] // the author chose this place
    [InlineData("ReadyOrNot/Binaries/Win64/foo.ini", "ReadyOrNot/Binaries/Win64/ue4ss/Mods/Foo/Scripts/main.lua")]
    [InlineData("Easy/settings.txt", "Foo/Scripts/main.lua")] // one of several to choose from
    [InlineData("manifest.json", "Foo/Scripts/main.lua")]
    [InlineData("Engine.ini", "Foo/Scripts/main.lua")]
    [InlineData("README config.txt", "Foo/Scripts/main.lua")]
    [InlineData("settings.txt", "a.pak")]
    public void Otherwise_settings_stay_where_they_are(string name, params string[] others)
    {
        var analysis = Support.Analyze([name, .. others]);
        Assert.Null(analysis.File(name).Target);
        Assert.False(analysis.Has(IssueCode.ScriptSettingsMoved));
    }

    [Theory]
    [InlineData("speed.txt", "1.35", true)]
    [InlineData("eyedist.txt", "# distance per scope\n; do not touch\nELCAN=12.5\nACOG = 9\n\nEOTech: 7", true)]
    [InlineData("officers.txt", "[Red]\nJudge\nRyan_2\n-- more\nHernandez", true)]
    [InlineData("help_settings.txt", "speed=1\njump=2", true)]
    [InlineData("readme.txt", "Version=1.2\nAuthor=Bob", false)] // the name is enough
    [InlineData("CONTACT.md", "Discord: bob", false)]
    [InlineData("notes.txt", "Put the pak into ~mods.\nThen start the game.\nspeed=1 makes it slower.", false)]
    [InlineData("看这里.txt", "把文件放进游戏文件夹", false)]
    [InlineData("link.txt", "https://www.nexusmods.com/readyornot/mods/1", false)]
    public void Numbers_and_settings_are_told_from_sentences(string name, string text, bool isData) => Assert.Equal(isData, ModDocuments.IsData(name, text));

    [Fact]
    public void Empty_and_huge_files_are_left_out_and_there_is_a_limit()
    {
        ModFile Doc(string path, long size) => new(path, FileKind.Document, null, size, true);
        Assert.Empty(ModDocuments.ToKeep([Doc("readme.txt", 0), Doc("readme2.txt", ModDocuments.MaxSize + 1)]));
        var many = Enumerable.Range(0, 200).Select(i => Doc($"a/b/{i:000}.txt", 5)).Append(Doc("a/readme.txt", 5)).ToArray();
        var kept = ModDocuments.ToKeep(many);
        Assert.Equal(ModDocuments.MaxCount, kept.Count);
        Assert.Equal("a/readme.txt", kept[0].LibraryPath);
    }

    /// <summary>Checksums in a script folder are not shown, but they go into the game as before.</summary>
    [Fact]
    public void A_name_that_is_not_shown_changes_nothing_about_what_is_installed()
    {
        var files = Support.Analyze("Foo/Scripts/main.lua", "Foo/README.txt", "Foo/checksums.txt", "Foo/0123456789abcdef0123456789abcdef.txt").ResolveDefaults();
        Assert.All(files, f => Assert.True(f.Selected && f.Target is not null));
        Assert.Equal(["Foo/README.txt"], ModDocuments.Of(Mod(files)).Select(f => f.LibraryPath));
    }

    private static ModPackage Mod(IReadOnlyList<ModFile> files) => new(Guid.NewGuid(), "x", "x", null, new ModSource(null, null, null, null, null), DateTimeOffset.Now, files, null);

    [Fact]
    public void What_a_limit_keeps_out_is_known_from_the_record()
    {
        ModFile Doc(string path, long size = 5, bool selected = false) => new(path, FileKind.Document, null, size, selected);
        ModFile[] many = [.. Enumerable.Range(0, 60).Select(i => Doc($"{i:00}.txt", selected: i < ModDocuments.MaxCount && i != 7))];
        // 07.txt came before the limit and was found to be data; what an answer of the import left out is not a matter of limits.
        var mod = Mod([.. many, Doc("big.txt", ModDocuments.MaxSize + 1), Doc("LICENSE.txt"), Doc("empty.txt", 0), Doc("a.png"),
            new("Foo/readme.txt", FileKind.Ue4ssMod, InstallTarget.Create(TargetRoot.Game, InMods + "Foo/readme.txt"), ModDocuments.MaxSize + 1, true),
            new("Bar/readme.txt", FileKind.Ue4ssMod, InstallTarget.Create(TargetRoot.Game, InMods + "Bar/readme.txt"), ModDocuments.MaxSize + 1, false)]);
        Assert.Equal([.. many.Skip(50).Select(f => (f.LibraryPath, DocumentLimit.TooMany)), ("big.txt", DocumentLimit.TooLarge), ("Foo/readme.txt", DocumentLimit.TooLarge)],
            ModDocuments.BeyondLimits(mod).Select(f => (f.File.LibraryPath, f.Limit)));
        Assert.Empty(ModDocuments.BeyondLimits(Mod([.. many.Take(50)])));
    }

    private const string English = "Copy the files to the folder of the game and you are done. If it does not work, read this again.";
    private const string Chinese = "把文件放进游戏文件夹就可以了。没有生效的话，请重新看一遍这份说明。";
    private const string Japanese = "導入方法\nファイルをゲームのフォルダにコピーしてください。動かない場合はもう一度読んでください。";
    private const string Spanish = "Copia los archivos en la carpeta del juego y listo. Para más ayuda, lee el foro por favor.";

    [Theory]
    [InlineData("README_ZH_CN.txt", "x", "zh")]
    [InlineData("README_JA.txt", "x", "ja")]
    [InlineData("readme.txt", English, "en")]
    [InlineData("readme.txt", Chinese, "zh")]
    [InlineData("readme.txt", Japanese, "ja")]
    [InlineData("LEEME.txt", Spanish, "es")]
    [InlineData("readme.txt", English + "\n" + Chinese, "zh")]
    [InlineData("readme.txt", Japanese + "\n" + Chinese + "\n" + English, "zh")]
    [InlineData("readme.txt", English + " Thanks to 张三!", "en")]
    [InlineData("readme.txt", "v1.2", null)]
    [InlineData("cn/readme.txt", "v1.2", "zh")]
    public void The_language_comes_from_the_name_the_text_or_the_folder(string path, string text, string? language) =>
        Assert.Equal(language, ModDocuments.LanguageOf(path, text));

    [Theory]
    [InlineData("zh", "d/说明.txt", "a_en.txt", "README_JA.txt")]
    [InlineData("en", "a_en.txt", "README_JA.txt", "d/说明.txt")]
    public void The_language_of_the_player_comes_first_then_English_and_change_logs_last(string program, params string[] expected)
    {
        ModDocument[] documents = [new("更新日志.txt", Chinese, "zh"), new("README_JA.txt", Japanese, "ja"), new("a_en.txt", English, "en"), new("d/说明.txt", Chinese, "zh")];
        Assert.Equal([.. expected, "更新日志.txt"], ModDocuments.Sort(documents, program).Select(d => d.Path));
        // Without a text in the language of the player or in English, whatever is there is shown.
        Assert.Equal("README_JA.txt", ModDocuments.Sort([documents[0], documents[1]], program)[0].Path);
    }
}
