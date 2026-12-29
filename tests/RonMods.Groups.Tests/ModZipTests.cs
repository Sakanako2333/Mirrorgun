using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Groups.Tests;

public sealed class ModZipTests : IDisposable
{
    private const string Guide = "安装说明.txt";
    private const string Scripts = "ReadyOrNot/Binaries/Win64/ue4ss/Mods";
    private readonly TestFolder _folder = new();
    private readonly ModPackService _service = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string Zip => _folder.At("写实枪声.zip");

    public void Dispose() => _folder.Dispose();

    private string Source(ModFile file) => Path.Combine(_folder.At("library"), file.LibraryPath);

    private static InstallTarget Game(string path) => InstallTarget.Create(TargetRoot.Game, path);
    private static ModFile Pak(string path, int size = 10, string? target = null) => new(path, FileKind.Pak, Game($"{GameFolders.ManagedPaks}/{target ?? Path.GetFileName(path)}"), size, true);
    private static ModFile Bank(string target, int size = 10) => new("banks/" + Path.GetFileName(target), FileKind.FmodBank, Game(target), size, true);
    private static ModFile Document(string path, int size = 10) => new(path, FileKind.Document, null, size, true);

    private ModPackage Mod(params ModFile[] files)
    {
        foreach (var file in files.Where(f => f.Selected))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Source(file))!);
            File.WriteAllBytes(Source(file), RandomNumberGenerator.GetBytes((int)file.Size));
        }
        return new ModPackage(Guid.NewGuid(), "写实枪声", "sound", "1.2", new ModSource("C:\\Users\\zhang\\原包.zip", new string('a', 64), 42, "1.2", null), DateTimeOffset.Now, files, "我的备注");
    }

    private Task Export(ModPackage mod, string? language = null, IProgress<OperationProgress>? progress = null, CancellationToken? ct = null) =>
        _service.ExportZipAsync(mod, language, Source, Zip, progress, ct ?? Ct);

    private Dictionary<string, byte[]> Entries()
    {
        using var zip = ZipFile.OpenRead(Zip);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var stream = e.Open();
            var content = new MemoryStream();
            stream.CopyTo(content);
            return content.ToArray();
        });
    }

    private string GuideText() => Encoding.UTF8.GetString(Entries()[Guide]);

    private async Task<string> GuideOf(ModPackage mod, string? language = null)
    {
        await Export(mod, language);
        return GuideText();
    }

    private async Task AssertNothingWritten(string because, ModPackage mod, string? language = null)
    {
        File.WriteAllText(Zip, "old");
        var error = await Assert.ThrowsAsync<ArchiveException>(() => Export(mod, language));
        Assert.Contains(because, error.Message);
        Assert.Equal("old", File.ReadAllText(Zip));
        AssertNoLeftovers();
    }

    private void AssertNoLeftovers() => Assert.Empty(Directory.GetFiles(_folder.Root, "*.tmp"));

    /// <summary>Every kind that can be exported, with the name it must have in the zip.</summary>
    private static (ModFile File, string Entry)[] EveryKind() =>
    [
        (Pak("主要/枪.pak", 3000, "子文件夹/枪.pak"), "ReadyOrNot/Content/Paks/~mods/子文件夹/枪.pak"),
        (Bank("ReadyOrNot/Content/FMOD/Desktop/Weapons.bank"), "ReadyOrNot/Content/FMOD/Desktop/Weapons.bank"),
        (Bank("ReadyOrNot/Content/FMOD/Desktop/ModBanks/gun.bank"), "ReadyOrNot/Content/FMOD/Desktop/ModBanks/gun.bank"),
        (new("vo/hello.ogg", FileKind.VoiceOver, Game($"{GameFolders.VoiceMod}/Judge/hello.ogg"), 77, true), "ReadyOrNot/Content/VO_MOD/Judge/hello.ogg"),
        (new("intro.mp4", FileKind.Movie, Game($"{GameFolders.Movies}/intro.mp4"), 1_048_577, true), "ReadyOrNot/Content/Movies/intro.mp4"),
        (new("x_WorldGen_12.sav", FileKind.WorldGenSave, InstallTarget.Create(TargetRoot.LocalAppData, $"{GameFolders.SaveGames}/x_WorldGen_12.sav"), 90, true), "SaveGames/x_WorldGen_12.sav"),
        (new("Menu.pak", FileKind.LogicModPak, Game($"{GameFolders.LogicMods}/Menu.pak"), 50, true), "ReadyOrNot/Content/Paks/LogicMods/Menu.pak"),
        (new("Foo/Scripts/main.lua", FileKind.Ue4ssMod, Game($"{Scripts}/Foo/Scripts/main.lua"), 60, true), $"{Scripts}/Foo/Scripts/main.lua"),
        (new("Foo/enabled.txt", FileKind.Ue4ssMod, Game($"{Scripts}/Foo/enabled.txt"), 0, true) { Generated = true }, $"{Scripts}/Foo/enabled.txt"),
        (new("夜战/夜战.ini", FileKind.ReShadePreset, Game($"{ReShadePaths.Presets}/夜战.ini"), 40, true), "ReadyOrNot/Binaries/Win64/reshade-presets/夜战.ini"),
        (new("夜战/Shaders/sub/a.fxh", FileKind.ReShadeShader, Game($"{ReShadePaths.Shaders}/sub/a.fxh"), 30, true), "ReadyOrNot/Binaries/Win64/reshade-shaders/Shaders/sub/a.fxh"),
        (new("夜战/lut.png", FileKind.ReShadeShader, Game($"{ReShadePaths.Textures}/lut.png"), 20, true), "ReadyOrNot/Binaries/Win64/reshade-shaders/Textures/lut.png"),
        (Document("读我.txt"), "说明文件/读我.txt"),
    ];

    [Fact]
    public async Task Every_kind_lies_where_it_belongs_in_the_game_folder()
    {
        var files = EveryKind();
        await Export(Mod([.. files.Select(f => f.File)]));
        var entries = Entries();
        Assert.Equal([Guide, .. files.Select(f => f.Entry)], entries.Keys);
        Assert.All(files, f => Assert.Equal(File.ReadAllBytes(Source(f.File)), entries[f.Entry]));
        using var zip = ZipFile.OpenRead(Zip);
        Assert.All(zip.Entries, e => Assert.Equal((e.Length, 2000), (e.CompressedLength, e.LastWriteTime.Year)));
        Assert.False(_service.IsPack(Zip));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Only_what_can_be_installed_and_plain_documents_are_exported()
    {
        await Export(Mod(Pak("a.pak"), Pak("left-out.pak") with { Selected = false },
            new("setup.exe", FileKind.Executable, null, 10, true), new("Player.sav", FileKind.PlayerSave, null, 10, true), Document("link.url"),
            // No loader may get out, even if the library marks it for installation.
            new("UE4SS.dll", FileKind.Ue4ssCore, Game("ReadyOrNot/Binaries/Win64/ue4ss/UE4SS.dll"), 10, true),
            new("dsound.dll", FileKind.BankLoader, Game(RonbankPaths.Dll), 10, true),
            new("dxgi.dll", FileKind.ReShadeCore, Game(ReShadePaths.Dll), 10, true)));
        Assert.Equal([Guide, "ReadyOrNot/Content/Paks/~mods/a.pak"], Entries().Keys);
    }

    [Fact]
    public async Task Ronbank_itself_gets_into_no_group_file_either()
    {
        var loader = new ModFile("dsound.dll", FileKind.BankLoader, Game(RonbankPaths.Dll), 10, true);
        var pack = _folder.At("a.ronpack");
        await _service.ExportAsync("组", [Mod(Pak("a.pak"), loader)], (_, f) => Source(f), null, pack, null, Ct);
        Assert.Equal(["a.pak"], (await _service.ReadAsync(pack, Ct)).Mods[0].Files.Select(f => f.LibraryPath));
        await Assert.ThrowsAsync<ArchiveException>(() => _service.ExportAsync("组", [Mod(loader)], (_, f) => Source(f), null, pack, null, Ct));

        FileDto dto = new("dsound.dll", "BankLoader", "Game", RonbankPaths.Dll, 10);
        foreach (var file in new[] { dto, dto with { TargetRoot = null, Target = null } })
            Assert.Throws<PackRuleException>(() => PackFormat.Validate(new ManifestDto(PackFormat.FormatName, 2, "组", null, default, [new ModDto("mod", null, null, null, [new("a.pak", "Pak", "Game", $"{GameFolders.ManagedPaks}/a.pak", 1), file])])));
    }

    [Fact]
    public async Task Documents_with_one_name_all_get_in_and_a_lost_one_is_left_out()
    {
        var mod = Mod(Pak("a.pak"), Document("readme.txt"), Document("cn/README.txt"), Document("jp/readme.txt"), Document("LICENSE"), Document("x/LICENSE"), Document("lost.txt"));
        File.Delete(Source(mod.Files[^1]));
        await Export(mod);
        Assert.Equal(["说明文件/readme.txt", "说明文件/README (2).txt", "说明文件/readme (3).txt", "说明文件/LICENSE", "说明文件/LICENSE (2)"], Entries().Keys.Skip(2));
    }

    [Fact]
    public async Task Guides_do_not_pile_up_when_an_exported_zip_is_imported_and_exported_again()
    {
        var mod = Mod(Pak("a.pak"));
        await Export(mod);
        var old = Entries()[Guide];
        mod = Mod(Pak("a.pak"), Document(Guide, old.Length), Document($"作者/{Guide}"));
        File.WriteAllBytes(Source(mod.Files[1]), old);
        await Export(mod);
        // The author's own file of that name stays.
        Assert.Equal([Guide, "ReadyOrNot/Content/Paks/~mods/a.pak", $"说明文件/{Guide}"], Entries().Keys);
        Assert.Equal(File.ReadAllBytes(Source(mod.Files[2])), Entries()[$"说明文件/{Guide}"]);
    }

    [Fact]
    public async Task Only_the_chosen_language_is_exported()
    {
        var mod = Mod(Pak("CN/voice.pak", 20) with { Language = new("g", "zh") }, Pak("JP/voice.pak", 30) with { Language = new("g", "ja") }, Pak("common.pak"));
        var guide = await GuideOf(mod, "ja");
        var entries = Entries();
        Assert.Equal([Guide, "ReadyOrNot/Content/Paks/~mods/voice.pak", "ReadyOrNot/Content/Paks/~mods/common.pak"], entries.Keys);
        Assert.Equal(File.ReadAllBytes(Source(mod.Files[1])), entries["ReadyOrNot/Content/Paks/~mods/voice.pak"]);
        Assert.Contains("只有日文", guide);
        Assert.Contains("Japanese only", guide);

        await AssertNothingWritten("先选一种语言", mod);
        await AssertNothingWritten("没有这种语言", mod, "ko");
    }

    [Fact]
    public async Task A_single_language_needs_no_choice()
    {
        Assert.DoesNotContain("Language:", await GuideOf(Mod(Pak("CN/voice.pak") with { Language = new("g", "zh") })));
        Assert.Equal(2, Entries().Count);
        await Export(Mod(Pak("a.pak")), "zh");
        Assert.Equal(2, Entries().Count);
    }

    [Fact]
    public async Task Two_files_for_one_place_are_refused()
    {
        await AssertNothingWritten("同一个位置", Mod(Pak("a/x.pak"), Pak("b/x.pak", target: "X.pak")));
        await AssertNothingWritten("同一个位置", Mod(Pak("a/x.pak") with { Language = new("g", "zh") }, Pak("b/x.pak")), "zh");
    }

    [Fact]
    public async Task Guide_is_readable_in_notepad_and_says_only_what_applies()
    {
        var plain = await GuideOf(Mod(Pak("a.pak")));
        Assert.Equal('\uFEFF', plain[0]);
        Assert.DoesNotContain('\n', plain.Replace("\r\n", ""));
        foreach (var text in new[] { "写实枪声", "版本：1.2", "Version: 1.2", "“Ready Or Not”", "\"Ready Or Not\"" }) Assert.Contains(text, plain);
        foreach (var text in new[] { "UE4SS", "ronbank", "ReShade", "SaveGames", "补丁", "patch", "注意", "note", "null" }) Assert.DoesNotContain(text, plain);

        var all = await GuideOf(Mod([.. EveryKind().Select(f => f.File)]));
        foreach (var text in new[] { "UE4SS（GitHub 最新版）", "the latest version on GitHub", Ue4ssPaths.DownloadPage, RonbankPaths.DownloadPage, "%LocalAppData%\\ReadyOrNot\\Saved\\SaveGames", "备份", "back up" }) Assert.Contains(text, all);

        foreach (var heading in new[] { "\r\n注意\r\n", "\r\nPlease note\r\n" }) Assert.Contains(heading, all);

        // A bank that ronbank adds replaces nothing; one of the game's own does not need ronbank.
        var added = await GuideOf(Mod(Bank($"{RonbankPaths.ModBanks}/gun.bank")));
        Assert.Contains("ronbank", added);
        Assert.DoesNotContain("备份", added);
        Assert.DoesNotContain("ronbank", await GuideOf(Mod(Bank($"{GameFolders.Fmod}/Weapons.bank"))));

        var preset = await GuideOf(Mod(new ModFile("a.ini", FileKind.ReShadePreset, Game($"{ReShadePaths.Presets}/a.ini"), 10, true)));
        foreach (var text in new[] { ReShadePaths.DownloadPage, "按 Home", "press Home", @"ReadyOrNot\Binaries\Win64\reshade-presets" }) Assert.Contains(text, preset);
        var shaders = await GuideOf(Mod(new ModFile("a.fx", FileKind.ReShadeShader, Game($"{ReShadePaths.Shaders}/a.fx"), 10, true)));
        Assert.Contains(ReShadePaths.DownloadPage, shaders);
        Assert.DoesNotContain("Home", shaders);

        var saves = await GuideOf(Mod(EveryKind()[5].File));
        Assert.Contains("2. 把 zip 里 SaveGames", saves);
        Assert.DoesNotContain("“Ready Or Not”", saves);
    }

    [Fact]
    public async Task Patch_says_that_it_needs_its_mod()
    {
        var mod = Mod(Pak("a.pak"));
        var guide = await GuideOf(mod with { Source = mod.Source with { IsPatch = true }, Version = null });
        Assert.Contains("原 mod 一起安装", guide);
        Assert.Contains("This is a patch", guide);
        Assert.DoesNotContain("Version", guide);
        Assert.DoesNotContain("patch", await GuideOf(mod with { Source = mod.Source with { IsPatch = false } }));
    }

    [Fact]
    public async Task Zip_tells_nothing_about_the_exporting_pc()
    {
        await Export(Mod(Pak("a.pak"), Document("readme.txt")));
        var text = Encoding.UTF8.GetString(File.ReadAllBytes(Zip));
        foreach (var secret in new[] { "zhang", "Users", _folder.Root, "我的备注", "原包", new string('a', 64) }) Assert.DoesNotContain(secret, text);
    }

    [Fact]
    public async Task Mods_that_would_be_useless_are_not_exported()
    {
        await AssertNothingWritten("没有可以导出的文件", Mod(Document("readme.txt")));
        await AssertNothingWritten("没有可以导出的文件", Mod(new ModFile("dsound.dll", FileKind.BankLoader, Game(RonbankPaths.Dll), 10, true)));
        await AssertNothingWritten("重新导入", Mod(Pak("a.pak"), new ModFile("Foo/Scripts/main.lua", FileKind.Ue4ssMod, null, 5, false)));
        await AssertNothingWritten("安装位置不对", Mod(new ModFile("a.pak", FileKind.Pak, Game("ReadyOrNot/Content/Paks/a.pak"), 10, true)));
    }

    [Theory]
    [InlineData("missing", "找不到")]
    [InlineData("longer", "大小与导入时不一致")]
    [InlineData("shorter", "大小与导入时不一致")]
    public async Task Changed_library_file_stops_the_export_and_keeps_the_old_file(string change, string because)
    {
        var mod = Mod(Pak("a.pak"), Pak("b.pak"));
        var path = Source(mod.Files[1]);
        if (change == "missing") File.Delete(path);
        else File.WriteAllBytes(path, new byte[change == "longer" ? 11 : 9]);
        await AssertNothingWritten(because, mod);
    }

    [Fact]
    public async Task Cancelled_export_keeps_the_old_file_and_a_finished_one_replaces_it()
    {
        File.WriteAllText(Zip, "old");
        var mod = Mod(Pak("a.pak", 30 << 20));
        using var cancel = new CancellationTokenSource();
        var last = new OperationProgress("", 0, 0);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Export(mod, null, new Callback(p => { last = p; cancel.Cancel(); }), cancel.Token));
        Assert.Contains("写实枪声", last.Message);
        Assert.Equal(30 << 20, last.Total);
        Assert.InRange(last.Done, 1, last.Total - 1);
        Assert.Equal("old", File.ReadAllText(Zip));
        AssertNoLeftovers();

        await Export(mod, null, new Callback(p => last = p));
        Assert.Equal(last.Total, last.Done);
        Assert.Equal(2, Entries().Count);
    }

    [Fact]
    public async Task Too_little_space_or_no_folder_is_reported()
    {
        var mod = Mod(Pak("a.pak"));
        var error = await Assert.ThrowsAsync<ArchiveException>(() => new ModPackService(_ => 1000).ExportZipAsync(mod, null, Source, Zip, null, Ct));
        Assert.Contains("磁盘空间不足", error.Message);
        await Assert.ThrowsAsync<ArchiveException>(() => _service.ExportZipAsync(mod, null, Source, _folder.At("missing/a.zip"), null, Ct));
        Assert.False(File.Exists(Zip));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task The_unzip_of_the_system_restores_files_with_Chinese_names()
    {
        const string unzip = "/usr/bin/unzip";
        if (!File.Exists(unzip)) Assert.Skip("No unzip here.");
        var files = EveryKind();
        await Export(Mod([.. files.Select(f => f.File)]));
        var target = _folder.At("out");
        using var process = Process.Start(new ProcessStartInfo(unzip, ["-q", Zip, "-d", target]) { RedirectStandardError = true, RedirectStandardOutput = true })!;
        var output = process.StandardOutput.ReadToEndAsync(Ct);
        var error = await process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.True(process.ExitCode == 0, await output + error);
        var found = Directory.GetFiles(target, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(target, f).Replace('\\', '/').Normalize());
        Assert.Equal([.. files.Select(f => f.Entry).Append(Guide).Order(StringComparer.Ordinal)], found.Order(StringComparer.Ordinal));
        Assert.All(files, f => Assert.Equal(File.ReadAllBytes(Source(f.File)), File.ReadAllBytes(Path.Combine(target, f.Entry))));
    }

    private sealed class Callback(Action<OperationProgress> action) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => action(value);
    }

    [Fact]
    public async Task The_guide_says_to_tick_all_paks_only_when_there_are_several()
    {
        Assert.DoesNotContain("全部勾上", await GuideOf(Mod(Pak("a.pak"))));
        var several = await GuideOf(Mod(Pak("a.pak"), Pak("b.pak")));
        Assert.Contains("全部勾上", several);
        Assert.Contains("tick all of them", several);
    }

    [Fact]
    public async Task A_script_that_was_changed_in_the_library_is_not_handed_on()
    {
        var script = new ModFile("Foo/Scripts/main.lua", FileKind.Ue4ssMod, Game("ReadyOrNot/Binaries/Win64/ue4ss/Mods/Foo/Scripts/main.lua"), 10, true);
        var mod = Mod(script);
        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Source(script))));
        mod = mod with { Files = [script with { Sha256 = hash }] };
        await Export(mod);
        File.WriteAllBytes(Source(script), new byte[10]);
        File.WriteAllText(Zip, "old");
        Assert.Contains("可能被改过", (await Assert.ThrowsAsync<ArchiveException>(() => Export(mod))).Message);
        Assert.Equal("old", File.ReadAllText(Zip));
    }
}
