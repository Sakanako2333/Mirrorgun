using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Groups.Tests;

public sealed class ModPackTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly ModPackService _service = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string Pack => _folder.At("分组.ronpack");

    public void Dispose() => _folder.Dispose();

    private string Source(ModPackage mod, ModFile file) => Path.Combine(_folder.At("library"), mod.FolderName, file.LibraryPath);

    private static InstallTarget Game(string path) => InstallTarget.Create(TargetRoot.Game, path);
    private static InstallTarget Save(string name) => InstallTarget.Create(TargetRoot.LocalAppData, $"{GameFolders.SaveGames}/{name}");

    private ModPackage Mod(string name, string folder, params (string Path, FileKind Kind, InstallTarget? Target, int Size, bool Selected)[] files)
    {
        var mod = new ModPackage(Guid.NewGuid(), name, folder, "1.2", new ModSource("C:\\Users\\zhang\\下载\\原包.zip", new string('a', 64), 42, "1.2",
            new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.FromHours(8))) { NexusFileId = 777 }, DateTimeOffset.Now,
            [.. files.Select(f => new ModFile(f.Path, f.Kind, f.Target, f.Size, f.Selected))], "备注\n第二行");
        foreach (var file in mod.Files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Source(mod, file))!);
            File.WriteAllBytes(Source(mod, file), RandomNumberGenerator.GetBytes((int)file.Size));
        }
        return mod;
    }

    private ModPackage PakMod(string name = "枪械", string folder = "guns", int size = 5000) =>
        Mod(name, folder, ("a.pak", FileKind.Pak, Game($"{GameFolders.ManagedPaks}/a.pak"), size, true));

    private Task Export(IReadOnlyList<ModPackage> mods, IProgress<OperationProgress>? progress = null, CancellationToken? ct = null) =>
        _service.ExportAsync("我的分组", mods, Source, "123456", Pack, progress, ct ?? Ct, withNotes: true);

    private void AssertNoLeftovers() => Assert.Empty(Directory.GetFiles(_folder.Root, "*.tmp"));

    [Fact]
    public async Task A_patch_keeps_its_languages()
    {
        var both = Mod("补丁", "patch", ("CN/common.pak", FileKind.Pak, Game($"{GameFolders.ManagedPaks}/common.pak"), 500, true), ("JP/common.pak", FileKind.Pak, Game($"{GameFolders.ManagedPaks}/common.pak"), 600, true));
        // Twice at one place in the game is fine only for two languages.
        var spoken = both with { Files = [both.Files[0] with { Language = new FileLanguage("g1", "zh") }, both.Files[1] with { Language = new FileLanguage("g1", "ja") }] };
        await Export([spoken]);
        Assert.Equal(spoken.Files, (await _service.ReadAsync(Pack, Ct)).Mods[0].Files);
        foreach (var bad in new[] { both, both with { Files = [spoken.Files[0], both.Files[1]] }, both with { Files = [spoken.Files[0], spoken.Files[1] with { Language = new FileLanguage("g1", "zh") }] } })
        {
            File.Delete(Pack);
            await Assert.ThrowsAnyAsync<Exception>(async () => { await Export([bad]); await _service.ReadAsync(Pack, Ct); });
        }
    }

    [Theory]
    [InlineData("ReadyOrNot/Config/Difficulties/Hard.ini", true)]
    [InlineData("ReadyOrNot/Content/Hard.ini", false)]
    [InlineData("ReadyOrNot/Config/Hard.txt", false)]
    public async Task A_setting_of_the_game_only_goes_to_its_folder_and_older_programs_refuse_the_pack(string target, bool fits)
    {
        var mod = Mod("Hard", "hard", ("Hard" + Path.GetExtension(target), FileKind.GameConfig, Game(target), 30, true));
        if (!fits)
        {
            await Assert.ThrowsAsync<ArchiveException>(() => Export([mod]));
            return;
        }
        await Export([mod]);
        Assert.Equal(mod.Files, (await _service.ReadAsync(Pack, Ct)).Mods[0].Files);
        using var zip = ZipFile.OpenRead(Pack);
        using var manifest = zip.GetEntry("manifest.json")!.Open();
        Assert.Equal(4, JsonNode.Parse(manifest)!["formatVersion"]!.GetValue<int>());
    }

    /// <summary>The dll itself is not handed on, only that it is missing. An older program has to say that it is too old, and not install the rest.</summary>
    [Fact]
    public async Task What_keeps_a_mod_out_of_the_game_goes_along_by_name()
    {
        var plain = PakMod();
        await Export([plain]);
        Assert.Equal(1, Version());
        File.Delete(Pack);
        var mod = plain with { Files = [.. plain.Files,
            new ModFile("Win64/version.dll", FileKind.Injector, null, 9, false) { Refused = new(RefusalReason.PlaceUnknown, false) }, new ModFile("Optional/dxgi.dll", FileKind.Injector, null, 9, false) { Refused = new(RefusalReason.ReservedName, true) }] };
        await Export([mod]);
        Assert.Equal(4, Version());
        var read = (await _service.ReadAsync(Pack, Ct)).Mods[0];
        Assert.Equal(plain.Files, read.Files);
        Assert.Equal(mod.Files.Skip(1), read.Refused);
        using (var zip = ZipFile.OpenRead(Pack)) Assert.DoesNotContain(zip.Entries, e => e.FullName.EndsWith(".dll", StringComparison.Ordinal));

        int Version()
        {
            using var zip = ZipFile.OpenRead(Pack);
            using var manifest = zip.GetEntry("manifest.json")!.Open();
            return JsonNode.Parse(manifest)!["formatVersion"]!.GetValue<int>();
        }
    }

    [Fact]
    public async Task Three_mods_come_back_in_order_and_byte_for_byte()
    {
        ModPackage[] mods =
        [
            Mod("写实枪声", "sound", ("音效/Master.bank", FileKind.FmodBank, Game($"{GameFolders.Fmod}/Master.bank"), 3_000_000, true),
                ("说明/读我.txt", FileKind.Document, null, 120, true)),
            Mod("Voices", "voice", ("VO/Judge/hello.ogg", FileKind.VoiceOver, Game($"{GameFolders.VoiceMod}/Judge/hello.ogg"), 77, true),
                ("VO/Judge/sub_hello.csv", FileKind.VoiceOver, Game($"{GameFolders.VoiceMod}/Judge/sub_hello.csv"), 0, true)),
            Mod("地图", "map", ("map.pak", FileKind.Pak, Game($"{GameFolders.ManagedPaks}/地图/map.pak"), 1_048_577, true),
                ("intro.mp4", FileKind.Movie, Game($"{GameFolders.Movies}/intro.mp4"), 1_048_576, true),
                ("x_WorldGen_12.sav", FileKind.WorldGenSave, Save("x_WorldGen_12.sav"), 900, true)),
        ];
        // A patch is still one on the friend's PC.
        mods[1] = mods[1] with { Source = mods[1].Source with { IsPatch = true, PatchOf = mods[2].Id, AlsoPatchOf = [mods[0].Id, Guid.NewGuid()], PatchOfOnly = true } };
        await Export(mods);
        Assert.True(_service.IsPack(Pack));

        var contents = await _service.ReadAsync(Pack, Ct);
        Assert.Equal(("我的分组", "123456"), (contents.GroupName, contents.GameBuildId));
        Assert.Equal(["写实枪声", "Voices", "地图"], contents.Mods.Select(m => m.Name));
        Assert.Equal(mods.Sum(m => m.Files.Sum(f => f.Size)), contents.TotalSize);
        for (var i = 0; i < mods.Length; i++)
        {
            Assert.Equal(mods[i].Files, contents.Mods[i].Files);
            Assert.Equal(("1.2", "备注\n第二行"), (contents.Mods[i].Version, contents.Mods[i].Notes));
            // Ids mean nothing on another PC: the place in the pack does.
            Assert.Equal(mods[i].Source with { OriginalFileName = "原包.zip", PatchOf = null, AlsoPatchOf = [], PatchOfOnly = false }, contents.Mods[i].Source);
            Assert.Equal(i == 1 ? 2 : null, contents.Mods[i].PatchOf);
            Assert.Equal((i == 1 ? 1 : 0, i == 1), (contents.Mods[i].AlsoPatchOf.Count, contents.Mods[i].PatchOfOnly));
            if (i == 1)
            {
                Assert.Equal([0], contents.Mods[i].AlsoPatchOf);
                // In the file they are all in one list, or 1.3.5 would take the first one for the only one.
                using var zip = ZipFile.OpenRead(Pack);
                using var manifest = zip.GetEntry("manifest.json")!.Open();
                var written = JsonNode.Parse(manifest)!["mods"]![i]!.AsObject();
                Assert.False(written.ContainsKey("patchOf"));
                Assert.Equal([2, 0], written["alsoPatchOf"]!.AsArray().Select(p => (int)p!));
            }
            var target = _folder.At($"out{i}");
            await _service.ExtractModAsync(Pack, i, target, null, Ct);
            Assert.Equal(mods[i].Files.Count, Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length);
            foreach (var file in mods[i].Files)
                Assert.Equal(File.ReadAllBytes(Source(mods[i], file)), File.ReadAllBytes(Path.Combine(target, file.LibraryPath)));
        }
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Only_selected_installable_files_and_small_documents_are_exported()
    {
        var mod = Mod("混合", "mix",
            ("a.pak", FileKind.Pak, Game($"{GameFolders.ManagedPaks}/a.pak"), 10, true),
            ("b.pak", FileKind.Pak, Game($"{GameFolders.ManagedPaks}/b.pak"), 10, false),
            ("setup.exe", FileKind.Executable, null, 10, true),
            ("Player.sav", FileKind.PlayerSave, null, 10, true),
            ("readme.txt", FileKind.Document, null, 10, false),
            ("preview.png", FileKind.Document, null, 10, false),
            ("link.url", FileKind.Document, null, 10, true),
            ("big.png", FileKind.Document, null, 6 << 20, true));
        await Export([mod]);
        var pack = await _service.ReadAsync(Pack, Ct);
        Assert.Equal(["a.pak", "readme.txt"], pack.Mods[0].Files.Select(f => f.LibraryPath));
        using var zip = ZipFile.OpenRead(Pack);
        Assert.Equal(["manifest.json", "mods/0/a.pak", "mods/0/readme.txt", "hashes.json"], zip.Entries.Select(e => e.FullName));
        Assert.All(zip.Entries, e => Assert.Equal(e.Length, e.CompressedLength));
    }

    [Fact]
    public async Task Pack_tells_nothing_about_the_exporting_pc()
    {
        await Export([PakMod()]);
        var text = Encoding.UTF8.GetString(File.ReadAllBytes(Pack));
        Assert.DoesNotContain("zhang", text);
        Assert.DoesNotContain("Users", text);
        Assert.DoesNotContain(_folder.Root, text);
        Assert.DoesNotContain("+08:00", text);
        using var zip = ZipFile.OpenRead(Pack);
        Assert.All(zip.Entries, e => Assert.Equal(2000, e.LastWriteTime.Year));
    }

    [Fact]
    public async Task Empty_groups_and_mods_without_files_are_not_exported()
    {
        await Assert.ThrowsAsync<ArchiveException>(() => Export([]));
        await Assert.ThrowsAsync<ArchiveException>(() => Export([PakMod(), Mod("脚本", "ue4ss", ("main.lua", FileKind.Ue4ssMod, null, 5, true))]));
        Assert.False(File.Exists(Pack));
        AssertNoLeftovers();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Missing_or_changed_library_file_stops_the_export_and_keeps_the_old_pack(bool missing)
    {
        File.WriteAllText(Pack, "old");
        PakMod();
        var second = PakMod("二", "two");
        if (missing) File.Delete(Source(second, second.Files[0]));
        else File.AppendAllText(Source(second, second.Files[0]), "x");
        await Assert.ThrowsAsync<ArchiveException>(() => Export([PakMod(), second]));
        Assert.Equal("old", File.ReadAllText(Pack));
        AssertNoLeftovers();
    }

    [Fact]
    public async Task Cancelled_export_keeps_the_old_pack_and_successful_export_replaces_it()
    {
        File.WriteAllText(Pack, "old");
        var mod = PakMod(size: 30 << 20);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Export([mod], new Callback(p => { if (p.Done > 0) cancel.Cancel(); }), cancel.Token));
        Assert.Equal("old", File.ReadAllText(Pack));
        AssertNoLeftovers();
        await Export([mod]);
        Assert.Equal(30 << 20, (await _service.ReadAsync(Pack, Ct)).TotalSize);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelled_extraction_cleans_up(bool folderExisted)
    {
        await Export([PakMod(size: 30 << 20)]);
        var target = _folder.At("out");
        if (folderExisted) Directory.CreateDirectory(target);
        using var cancel = new CancellationTokenSource();
        var last = new OperationProgress("", 0, 0);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ExtractModAsync(Pack, 0, target, new Callback(p => { last = p; cancel.Cancel(); }), cancel.Token));
        Assert.Equal(30 << 20, last.Total);
        Assert.InRange(last.Done, 1, last.Total - 1);
        Assert.Equal(folderExisted, Directory.Exists(target));
        if (folderExisted) Assert.Empty(Directory.EnumerateFileSystemEntries(target));
    }

    [Fact]
    public async Task Extraction_refuses_a_folder_that_is_not_empty()
    {
        await Export([PakMod()]);
        var target = Directory.CreateDirectory(_folder.At("out")).FullName;
        File.WriteAllText(Path.Combine(target, "a.pak"), "mine");
        await Assert.ThrowsAsync<ArchiveException>(() => _service.ExtractModAsync(Pack, 0, target, null, Ct));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(target, "a.pak")));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _service.ExtractModAsync(Pack, 1, _folder.At("other"), null, Ct));
    }

    [Fact]
    public async Task Too_little_disk_space_is_reported_before_writing()
    {
        await Export([PakMod()]);
        var full = new ModPackService(_ => 1000);
        await Assert.ThrowsAsync<ArchiveException>(() => full.ExportAsync("x", [PakMod()], Source, null, _folder.At("b.ronpack"), null, Ct));
        await Assert.ThrowsAsync<ArchiveException>(() => full.ExtractModAsync(Pack, 0, _folder.At("out"), null, Ct));
        Assert.False(File.Exists(_folder.At("b.ronpack")));
        Assert.False(Directory.Exists(_folder.At("out")));
        AssertNoLeftovers();
    }

    [Theory]
    [InlineData("{\"name\":\"other\"}")]
    [InlineData("{\"format\":\"\\uD800\"}")]
    [InlineData("{\"format\":")]
    [InlineData("[]")]
    public async Task Zip_with_a_foreign_manifest_is_not_a_pack(string json)
    {
        var path = _folder.At("mod.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create)) Add(zip, "manifest.json", Encoding.UTF8.GetBytes(json));
        Assert.False(_service.IsPack(path));
        await Assert.ThrowsAsync<ArchiveException>(() => _service.ReadAsync(path, Ct));
    }

    [Fact]
    public async Task Other_files_are_not_packs()
    {
        Assert.False(_service.IsPack(_folder.At("missing.ronpack")));
        await Export([PakMod()]);
        File.Copy(Pack, _folder.At("renamed.zip"));
        Assert.True(_service.IsPack(_folder.At("renamed.zip")));

        File.WriteAllText(_folder.At("text.ronpack"), "not a zip");
        Assert.True(_service.IsPack(_folder.At("text.ronpack")));
        await Assert.ThrowsAsync<ArchiveException>(() => _service.ReadAsync(_folder.At("text.ronpack"), Ct));
    }

    [Fact]
    public async Task Truncated_pack_is_refused()
    {
        await Export([PakMod()]);
        var bytes = File.ReadAllBytes(Pack);
        foreach (var length in new[] { 0, 10, bytes.Length / 2, bytes.Length - 1 })
        {
            File.WriteAllBytes(Pack, bytes[..length]);
            await Assert.ThrowsAsync<ArchiveException>(() => _service.ReadAsync(Pack, Ct));
        }
    }

    [Fact]
    public async Task Changed_file_content_is_noticed_and_cleaned_up()
    {
        var mod = PakMod();
        await Export([mod]);
        var bytes = File.ReadAllBytes(Pack);
        var at = bytes.AsSpan().IndexOf(File.ReadAllBytes(Source(mod, mod.Files[0])).AsSpan(0, 64));
        bytes[at + 100] ^= 1;
        File.WriteAllBytes(Pack, bytes);
        await _service.ReadAsync(Pack, Ct);
        await Assert.ThrowsAsync<ArchiveException>(() => _service.ExtractModAsync(Pack, 0, _folder.At("out"), null, Ct));
        Assert.False(Directory.Exists(_folder.At("out")));
    }

    // ---- packs made by someone who means harm ----

    /// <summary>Builds a valid pack with one file and lets the test change manifest, hashes and entries.</summary>
    private async Task AssertRefused(string because, Action<JsonNode>? manifest = null, Action<ZipArchive>? entries = null,
        string entry = "mods/0/a.pak", CompressionLevel level = CompressionLevel.NoCompression, int attributes = 0, byte[]? content = null)
    {
        content ??= [1, 2, 3];
        var json = JsonNode.Parse("""
            {"format":"ronmods-pack","formatVersion":1,"groupName":"组","createdAt":"2026-12-01T00:00:00+00:00",
             "mods":[{"name":"Mod","files":[{"path":"a.pak","kind":"Pak","targetRoot":"Game","target":"ReadyOrNot/Content/Paks/~mods/a.pak","size":3}]}]}
            """)!;
        json["mods"]![0]!["files"]![0]!["size"] = content.Length;
        manifest?.Invoke(json);
        File.Delete(Pack);
        using (var zip = ZipFile.Open(Pack, ZipArchiveMode.Create))
        {
            Add(zip, "manifest.json", Encoding.UTF8.GetBytes(json.ToJsonString()));
            Add(zip, entry, content, level, attributes);
            entries?.Invoke(zip);
            var files = json["mods"] is JsonArray { Count: > 0 } mods && mods[0]?["files"] is JsonArray list ? list.Count : 1;
            var hash = Convert.ToHexStringLower(SHA256.HashData(content));
            Add(zip, "hashes.json", Encoding.UTF8.GetBytes($"{{\"sha256\":[[{string.Join(',', Enumerable.Repeat($"\"{hash}\"", files))}]]}}"));
        }
        if (because.Length == 0) { await _service.ReadAsync(Pack, Ct); return; }
        var error = await Assert.ThrowsAsync<ArchiveException>(() => _service.ReadAsync(Pack, Ct));
        Assert.Contains(because, error.Message);
    }

    private static void Add(ZipArchive zip, string name, byte[] content, CompressionLevel level = CompressionLevel.NoCompression, int attributes = 0)
    {
        var entry = zip.CreateEntry(name, level);
        if (attributes != 0) entry.ExternalAttributes = attributes;
        using var stream = entry.Open();
        stream.Write(content);
    }

    private static Action<JsonNode> File0(string property, JsonNode? value) => json => json["mods"]![0]!["files"]![0]![property] = value;

    private static Action<JsonNode> Kind(string kind, string? root, string? target, string path = "a.pak") => json =>
    {
        var file = json["mods"]![0]!["files"]![0]!;
        (file["kind"], file["targetRoot"], file["target"], file["path"]) = (kind, root, target, path);
    };

    [Fact]
    public Task The_unchanged_test_pack_is_accepted() => AssertRefused("");

    [Theory]
    [InlineData("Pak", "Game", "ReadyOrNot/Content/Paks/pakchunk0.pak")]
    [InlineData("Pak", "Game", "ReadyOrNot/Content/Paks/~mods2/a.pak")]
    [InlineData("Pak", "Game", "ReadyOrNot/Content/Paks/~mods")]
    [InlineData("Pak", "LocalAppData", "ReadyOrNot/Content/Paks/~mods/a.pak")]
    [InlineData("Pak", "Game", "ReadyOrNot/Content/Paks/~mods/a.dll")]
    [InlineData("FmodBank", "Game", "ReadyOrNot/Binaries/Win64/dxgi.bank")]
    [InlineData("FmodBank", "Game", "ReadyOrNot/Content/Paks/~mods/a.bank")]
    [InlineData("FmodBank", "Game", "ReadyOrNot/Content/FMOD/Desktop/a.exe")]
    [InlineData("Movie", "Game", "ReadyOrNot/Content/FMOD/Desktop/a.mp4")]
    [InlineData("Movie", "Game", "ReadyOrNot/Content/Movies/a.bat")]
    [InlineData("VoiceOver", "Game", "ReadyOrNot/Content/VO_MOD/Judge/a.wav")]
    [InlineData("VoiceOver", "Game", "ReadyOrNot/Content/VO/Judge/a.ogg")]
    [InlineData("WorldGenSave", "LocalAppData", "Saved/SaveGames/Player.sav")]
    [InlineData("WorldGenSave", "LocalAppData", "Saved/SaveGames/sub/x_WorldGen_1.sav")]
    [InlineData("WorldGenSave", "LocalAppData", "Saved/SaveGames/x_WorldGen_1a.sav")]
    [InlineData("WorldGenSave", "LocalAppData", "Saved/SaveGames/x_WorldGen_١.sav")]
    [InlineData("WorldGenSave", "LocalAppData", "Saved/Config/x_WorldGen_1.sav")]
    [InlineData("WorldGenSave", "Game", "Saved/SaveGames/x_WorldGen_1.sav")]
    public async Task Target_outside_the_folder_of_its_kind_is_refused(string kind, string root, string target)
    {
        // The library file has the extension of the target, so that only the target can be the reason.
        var path = "a" + Path.GetExtension(target);
        await AssertRefused("安装位置不对", Kind(kind, root, target, path), entry: $"mods/0/{path}");
    }

    [Fact]
    public async Task Library_file_must_have_the_extension_of_its_target() =>
        await AssertRefused("安装位置不对", File0("path", "a.exe"), entry: "mods/0/a.exe");

    [Theory]
    [InlineData("Executable")]
    [InlineData("PlayerSave")]
    [InlineData("Document")]
    [InlineData("LogicModPak")]
    public async Task Kinds_that_are_not_installable_get_no_target(string kind) =>
        await AssertRefused("不允许安装", File0("kind", kind));

    [Theory]
    [InlineData("Executable", "a.exe")]
    [InlineData("PlayerSave", "a.sav")]
    [InlineData("Document", "readme.exe")]
    [InlineData("Document", "link.lnk")]
    public async Task Unwanted_files_are_refused_without_target_too(string kind, string path) =>
        await AssertRefused("不允许放进", Kind(kind, null, null, path), entry: $"mods/0/{path}");

    [Theory]
    [InlineData("0")]
    [InlineData("pak")]
    [InlineData("Virus")]
    [InlineData(null)]
    public async Task Unknown_kinds_are_refused(string? kind) => await AssertRefused("文件类型无法识别", File0("kind", kind));

    [Theory]
    [InlineData("../a.pak", "跳出目标目录")]
    [InlineData("x/../../a.pak", "跳出目标目录")]
    [InlineData("/a.pak", "不是相对路径")]
    [InlineData("C:/a.pak", "Windows 不允许的字符")]
    [InlineData("a.pak:stream", "Windows 不允许的字符")]
    [InlineData("x\\a.pak", "写法不规范")]
    [InlineData("x//a.pak", "写法不规范")]
    [InlineData("./a.pak", "写法不规范")]
    [InlineData("NUL.pak", "保留名")]
    [InlineData("x /a.pak", "空格结尾")]
    [InlineData("", "路径为空")]
    public async Task Unsafe_paths_are_refused(string path, string because)
    {
        await AssertRefused(because, File0("path", path), entry: "mods/0/" + path);
        await AssertRefused(because, File0("target", path));
    }

    [Fact]
    public async Task Duplicates_ignoring_case_are_refused()
    {
        await AssertRefused("重复的文件", AddFile("A.PAK", "b.pak"), zip => Add(zip, "mods/0/A.PAK", [1, 2, 3]));
        await AssertRefused("同一个位置", AddFile("b.pak", "A.pak"), zip => Add(zip, "mods/0/b.pak", [1, 2, 3]));
        await AssertRefused("同名", AddFile("A.pak/b.pak", "b.pak"), zip => Add(zip, "mods/0/A.pak/b.pak", [1, 2, 3]));
        await AssertRefused("重复的文件", entries: zip => Add(zip, "mods/0/a.pak", [1, 2, 3]));
        await AssertRefused("重复的文件", entries: zip => Add(zip, "MODS/0/a.pak", [1, 2, 3]));

        static Action<JsonNode> AddFile(string path, string target) => json => json["mods"]![0]!["files"]!.AsArray().Add(new JsonObject
        {
            ["path"] = path, ["kind"] = "Pak", ["targetRoot"] = "Game", ["target"] = $"{GameFolders.ManagedPaks}/{target}", ["size"] = 3,
        });
    }

    [Fact]
    public async Task Entries_must_match_the_manifest()
    {
        await AssertRefused("大小与清单不符", File0("size", 2));
        await AssertRefused("大小与清单不符", File0("size", long.MaxValue));
        await AssertRefused("大小不合理", File0("size", -1));
        await AssertRefused("清单上没有", entries: zip => Add(zip, "mods/0/extra.pak", [1]));
        await AssertRefused("清单上没有", entries: zip => Add(zip, "../evil.pak", [1]));
        await AssertRefused("缺少文件", entry: "mods/0/A.pak");
    }

    [Fact]
    public async Task Links_folders_and_compressed_entries_are_refused()
    {
        const string because = "链接、加密或经过压缩";
        await AssertRefused(because, attributes: unchecked((int)0xA1FF0000));
        await AssertRefused(because, attributes: 0x400);
        await AssertRefused(because, entries: zip => zip.CreateEntry("mods/0/folder/"));
        await AssertRefused(because, level: CompressionLevel.Optimal, content: new byte[1 << 20]);
    }

    [Fact]
    public async Task Entry_that_claims_a_wrong_size_is_refused()
    {
        await AssertRefused("");
        var original = File.ReadAllBytes(Pack);
        var name = Encoding.ASCII.GetBytes("mods/0/a.pak");
        var central = original.AsSpan().LastIndexOf(name) - 46;
        Assert.Equal(0x02014b50u, BitConverter.ToUInt32(original, central));

        // Both sizes far beyond the end of the file.
        var bytes = (byte[])original.Clone();
        BitConverter.TryWriteBytes(bytes.AsSpan(central + 20), 500_000_000);
        BitConverter.TryWriteBytes(bytes.AsSpan(central + 24), 500_000_000);
        File.WriteAllBytes(Pack, bytes);
        await Assert.ThrowsAsync<ArchiveException>(() => _service.ReadAsync(Pack, Ct));

        // One byte more than there is: consistent with the file size, so at the latest the extraction has to notice.
        await AssertRefused("大小与清单不符", File0("size", 4));
        bytes = File.ReadAllBytes(Pack);
        BitConverter.TryWriteBytes(bytes.AsSpan(central + 20), 4);
        BitConverter.TryWriteBytes(bytes.AsSpan(central + 24), 4);
        File.WriteAllBytes(Pack, bytes);
        await Assert.ThrowsAsync<ArchiveException>(() => _service.ExtractModAsync(Pack, 0, _folder.At("out"), null, Ct));
        Assert.False(Directory.Exists(_folder.At("out")));
    }

    [Fact]
    public async Task Absurd_counts_and_sizes_are_refused()
    {
        await AssertRefused("Mod 数量过多", json =>
        {
            var mods = json["mods"]!.AsArray();
            for (var i = 0; i < PackFormat.MaxMods; i++) mods.Add(mods[0]!.DeepClone());
        });
        await AssertRefused("文件数量过多", json => json["mods"]![0]!["files"] = new JsonArray([.. Enumerable.Range(0, PackFormat.MaxFiles + 1).Select(_ => (JsonNode?)new JsonObject())]));
        await AssertRefused("清单过大", json => json["mods"]![0]!["notes"] = new string('x', (int)PackFormat.MaxManifestSize));
        await AssertRefused("没有下载完整", entries: zip => { for (var i = 0; i < PackFormat.MaxFiles; i++) zip.CreateEntry($"x{i}", CompressionLevel.NoCompression); });
    }

    [Fact]
    public async Task Incomplete_or_newer_manifest_is_refused()
    {
        await AssertRefused("更新版本", json => { json["formatVersion"] = PackFormat.Version + 1; json["mods"] = "something else"; });
        await AssertRefused("版本信息", json => json["formatVersion"] = "1");
        await AssertRefused("不是本软件", json => json["format"] = "other");
        await AssertRefused("没有 Mod", json => json["mods"] = new JsonArray());
        await AssertRefused("不完整", json => json["mods"]![0] = null);
        await AssertRefused("没有名称", json => json["mods"]![0]!["name"] = " \u202E ");
        await AssertRefused("没有分组名称", json => json["groupName"] = null);
        await AssertRefused("已经损坏", json => json["mods"] = 5);
    }

    // ---- UE4SS ----

    private const string NewMods = "ReadyOrNot/Binaries/Win64/ue4ss/Mods";

    private ModPackage MixedMod() => Mod("混合", "mixed",
        ("Paks/a.pak", FileKind.Pak, Game($"{GameFolders.ManagedPaks}/a.pak"), 40, true),
        ("LogicMods/Menu.pak", FileKind.LogicModPak, Game($"{GameFolders.LogicMods}/Menu.pak"), 50, true),
        ("Foo/Scripts/main.lua", FileKind.Ue4ssMod, Game($"{NewMods}/Foo/Scripts/main.lua"), 60, true),
        ("Foo/dlls/main.dll", FileKind.Ue4ssMod, Game($"{NewMods}/Foo/dlls/main.dll"), 70, true),
        ("Foo/tool.exe", FileKind.Ue4ssMod, Game($"{NewMods}/Foo/tool.exe"), 80, true),
        ("Foo/LICENSE", FileKind.Ue4ssMod, Game($"{NewMods}/Foo/LICENSE"), 5, true),
        ("Mods/shared/mylib/lib.lua", FileKind.Ue4ssMod, Game($"{NewMods}/shared/mylib/lib.lua"), 6, true),
        ("Foo/enabled.txt", FileKind.Ue4ssMod, Game($"{NewMods}/Foo/enabled.txt"), 0, true),
        ("optional/Bar/Scripts/main.lua", FileKind.Ue4ssMod, Game($"{NewMods}/Bar/Scripts/main.lua"), 9, false),
        ("ue4ss/UE4SS.dll", FileKind.Ue4ssCore, null, 90, false));

    private async Task<int> PackVersion()
    {
        using var zip = await ZipFile.OpenReadAsync(Pack, Ct);
        await using var manifest = await zip.GetEntry("manifest.json")!.OpenAsync(Ct);
        return (await JsonNode.ParseAsync(manifest, cancellationToken: Ct))!["formatVersion"]!.GetValue<int>();
    }

    [Fact]
    public async Task Mod_with_paks_and_scripts_round_trips_as_version_2_without_UE4SS_itself()
    {
        var mod = MixedMod();
        mod = mod with { Files = [.. mod.Files.Select(f => f.LibraryPath == "Foo/enabled.txt" ? f with { Generated = true } : f)] };
        await Export([PakMod(), mod]);
        Assert.Equal(2, await PackVersion());

        var contents = await _service.ReadAsync(Pack, Ct);
        Assert.Equal([false, true], contents.Mods.Select(m => m.HasCode));
        Assert.Equal(mod.Files.Take(8).Select(f => (f.LibraryPath, f.Kind, f.Target, f.Size)), contents.Mods[1].Files.Select(f => (f.LibraryPath, f.Kind, f.Target, f.Size)));
        await _service.ExtractModAsync(Pack, 1, _folder.At("out"), null, Ct);
        foreach (var file in contents.Mods[1].Files)
            Assert.Equal(File.ReadAllBytes(Source(mod, file)), File.ReadAllBytes(Path.Combine(_folder.At("out"), file.LibraryPath)));
        Assert.Equal(8, Directory.GetFiles(_folder.At("out"), "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task Presets_and_shaders_round_trip_as_version_3_without_ReShade_itself()
    {
        var mod = Mod("夜战", "night",
            ("夜战.ini", FileKind.ReShadePreset, Game($"{ReShadePaths.Presets}/夜战.ini"), 40, true),
            ("x/Shaders/sub/a.fxh", FileKind.ReShadeShader, Game($"{ReShadePaths.Shaders}/sub/a.fxh"), 30, true),
            ("x/Textures/lut.cube", FileKind.ReShadeShader, Game($"{ReShadePaths.Textures}/lut.cube"), 20, true),
            ("读我.txt", FileKind.Document, null, 5, true),
            // Never handed on, even if the library marks it for installation.
            ("dxgi.dll", FileKind.ReShadeCore, Game(ReShadePaths.Dll), 90, true));
        await Export([PakMod(), mod]);
        Assert.Equal(3, await PackVersion());
        var contents = await _service.ReadAsync(Pack, Ct);
        Assert.Equal(mod.Files.Take(4).Select(f => (f.LibraryPath, f.Kind, f.Target, f.Size)), contents.Mods[1].Files.Select(f => (f.LibraryPath, f.Kind, f.Target, f.Size)));
        await _service.ExtractModAsync(Pack, 1, _folder.At("out"), null, Ct);
        Assert.All(contents.Mods[1].Files, f => Assert.Equal(File.ReadAllBytes(Source(mod, f)), File.ReadAllBytes(Path.Combine(_folder.At("out"), f.LibraryPath))));

        await Assert.ThrowsAsync<ArchiveException>(() => Export([Mod("ReShade", "reshade", ("dxgi.dll", FileKind.ReShadeCore, Game(ReShadePaths.Dll), 90, true))]));
    }

    [Fact]
    public async Task UE4SS_itself_is_left_out_even_when_the_library_marks_it_for_installation()
    {
        var core = ("UE4SS.dll", FileKind.Ue4ssCore, (InstallTarget?)Game("ReadyOrNot/Binaries/Win64/ue4ss/UE4SS.dll"), 9, true);
        await Assert.ThrowsAsync<ArchiveException>(() => Export([Mod("UE4SS", "ue4ss", core)]));
        await Export([Mod("混合", "mix", core, ("a.pak", FileKind.Pak, Game($"{GameFolders.ManagedPaks}/a.pak"), 10, true))]);
        Assert.Equal(["a.pak"], (await _service.ReadAsync(Pack, Ct)).Mods[0].Files.Select(f => f.LibraryPath));
        Assert.Equal(1, await PackVersion());
    }

    [Fact]
    public async Task Mod_whose_scripts_never_reached_the_library_is_not_exported_as_half_a_mod()
    {
        var mod = Mod("旧混合", "old", ("a.pak", FileKind.Pak, Game($"{GameFolders.ManagedPaks}/a.pak"), 10, true), ("Foo/Scripts/main.lua", FileKind.Ue4ssMod, null, 5, false));
        var error = await Assert.ThrowsAsync<ArchiveException>(() => Export([mod]));
        Assert.Contains("重新导入", error.Message);
        Assert.False(File.Exists(Pack));
    }

    [Fact]
    public async Task Settings_for_UE4SS_travel_beside_the_files_and_an_older_program_does_not_stumble_over_them()
    {
        var mod = Mod("脚本", "s", ("ue4ss/Mods/Foo/Scripts/main.lua", FileKind.Ue4ssMod, Game($"{NewMods}/Foo/Scripts/main.lua"), 10, true), ("ue4ss/UE4SS-settings.ini", FileKind.Ue4ssCore, null, 40, false));
        mod = mod with { Files = [mod.Files[0], mod.Files[1] with { SettingsFor = Ue4ssLayout.New }] };
        await Export([mod]);
        var read = Assert.Single((await _service.ReadAsync(Pack, Ct)).Mods);
        Assert.Equal(["ue4ss/Mods/Foo/Scripts/main.lua"], read.Files.Select(f => f.LibraryPath));
        var settings = Assert.Single(read.Settings);
        Assert.Equal(("ue4ss/UE4SS-settings.ini", Ue4ssLayout.New), (settings.Path, settings.Layout));
        Assert.Equal(File.ReadAllBytes(Source(mod, mod.Files[1])), settings.Content);
        await _service.ExtractModAsync(Pack, 0, _folder.At("out"), null, Ct);
        Assert.Equal(settings.Content, File.ReadAllBytes(_folder.At("out/ue4ss/UE4SS-settings.ini")));

        // Version and entries are those of a pack without: programs before 1.3.5 refuse any other entry.
        using (var zip = await ZipFile.OpenReadAsync(Pack, Ct))
        {
            Assert.Equal(["manifest.json", "mods/0/ue4ss/Mods/Foo/Scripts/main.lua", "hashes.json"], zip.Entries.Select(e => e.FullName));
            await using var stream = await zip.Entries[0].OpenAsync(Ct);
            using var manifest = System.Text.Json.JsonDocument.Parse(stream);
            Assert.Equal(2, manifest.RootElement.GetProperty("formatVersion").GetInt32());
        }

        File.Delete(Source(mod, mod.Files[1]));
        await Export([mod]);
        Assert.Empty(Assert.Single((await _service.ReadAsync(Pack, Ct)).Mods).Settings);
    }

    [Theory]
    [InlineData("other.ini", "New", "eA==", "看不懂")]
    [InlineData("../UE4SS-settings.ini", "New", "eA==", "跳出")]
    [InlineData("a.pak/UE4SS-settings.ini", "New", "eA==", "看不懂")]
    [InlineData("UE4SS-settings.ini", "0", "eA==", "不完整")]
    [InlineData("UE4SS-settings.ini", null, "eA==", "不完整")]
    [InlineData("UE4SS-settings.ini", "New", null, "看不懂")]
    [InlineData("UE4SS-settings.ini", "New", "not base64", "损坏")]
    public Task Settings_made_up_by_somebody_are_refused(string path, string? layout, string? content, string because) =>
        AssertRefused(because, json => json["mods"]![0]!["ue4ssSettings"] = new JsonArray(new JsonObject { ["path"] = path, ["layout"] = layout, ["content"] = content }));

    [Fact]
    public async Task Notes_are_in_the_file_only_when_they_were_asked_for()
    {
        await _service.ExportAsync("组", [PakMod()], Source, null, Pack, null, Ct);
        Assert.Null(Assert.Single((await _service.ReadAsync(Pack, Ct)).Mods).Notes);
        await using var zip = await ZipFile.OpenReadAsync(Pack, Ct);
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".json", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(await entry.OpenAsync(Ct));
            Assert.DoesNotContain("第二行", await reader.ReadToEndAsync(Ct));
        }
    }

    /// <summary>The manifest as it was written before scripts could be in a pack; only the time differs between two exports.</summary>
    [Fact]
    public async Task Pack_without_code_is_written_exactly_as_before()
    {
        var mod = PakMod(size: 3);
        await Export([mod]);
        using var zip = await ZipFile.OpenReadAsync(Pack, Ct);
        Assert.Equal(["manifest.json", "mods/0/a.pak", "hashes.json"], zip.Entries.Select(e => e.FullName));
        using var reader = new StreamReader(await zip.Entries[0].OpenAsync(Ct));
        var text = System.Text.RegularExpressions.Regex.Replace(await reader.ReadToEndAsync(Ct), "\"createdAt\":\"[^\"]+\"", "\"createdAt\":\"T\"");
        Assert.Equal("{\"format\":\"ronmods-pack\",\"formatVersion\":1,\"groupName\":\"我的分组\",\"gameBuildId\":\"123456\",\"createdAt\":\"T\"," +
            "\"mods\":[{\"name\":\"枪械\",\"version\":\"1.2\",\"notes\":\"备注\\n第二行\",\"source\":{\"originalFileName\":\"原包.zip\",\"sha256\":\"" + new string('a', 64) +
            "\",\"nexusModId\":42,\"nexusVersion\":\"1.2\",\"nexusUploadedAt\":\"2026-05-01T00:00:00+00:00\",\"nexusFileId\":777}," +
            "\"files\":[{\"path\":\"a.pak\",\"kind\":\"Pak\",\"targetRoot\":\"Game\",\"target\":\"ReadyOrNot/Content/Paks/~mods/a.pak\",\"size\":3}]}]}", text);
    }

    private static Action<JsonNode> Code(string kind, string target, string? path = null, int version = 2) => json =>
    {
        json["formatVersion"] = version;
        Kind(kind, "Game", target, path ?? "a" + Path.GetExtension(target))(json);
    };

    private Task AssertCodeRefused(string because, string kind, string target, int version = 2) =>
        AssertRefused(because, Code(kind, target, version: version), entry: "mods/0/a" + Path.GetExtension(target));

    [Theory]
    [InlineData("Ue4ssMod", NewMods + "/Foo/Scripts/main.lua")]
    [InlineData("Ue4ssMod", NewMods + "/Foo/tool.exe")]
    [InlineData("Ue4ssMod", NewMods + "/shared/mylib/lib.lua")]
    [InlineData("LogicModPak", "ReadyOrNot/Content/Paks/LogicMods/Menu.pak")]
    public async Task Code_is_accepted_in_version_2_only(string kind, string target)
    {
        await AssertCodeRefused("", kind, target);
        await AssertCodeRefused("不允许安装", kind, target, version: 1);
    }

    [Theory]
    [InlineData("Ue4ssMod", "ReadyOrNot/Binaries/Win64/dwmapi.dll")]
    [InlineData("Ue4ssMod", "ReadyOrNot/Binaries/Win64/ue4ss/UE4SS.dll")]
    [InlineData("Ue4ssMod", "ReadyOrNot/Binaries/Win64/ue4ss/UE4SS-settings.ini")]
    [InlineData("Ue4ssMod", NewMods + "/mods.txt")]
    [InlineData("Ue4ssMod", NewMods + "/BPModLoaderMod/Scripts/main.lua")]
    [InlineData("Ue4ssMod", NewMods + "/bpmodloadermod/enabled.txt")]
    [InlineData("Ue4ssMod", NewMods + "/Keybinds/Scripts/main.lua")]
    [InlineData("Ue4ssMod", NewMods + "/BPMODL~1/Scripts/main.lua")]
    [InlineData("Ue4ssMod", NewMods + "/Keybinds.x/Scripts/main.lua")]
    [InlineData("Ue4ssMod", NewMods + "/shared/UEHelpers/UEHelpers.lua")]
    [InlineData("Ue4ssMod", NewMods + "/shared/Types.lua")]
    [InlineData("Ue4ssMod", NewMods + "/shared/UEHELP~1/UEHelpers.lua")]
    [InlineData("Ue4ssMod", "ReadyOrNot/Binaries/Win64/Mods/Foo/Scripts/main.lua")]
    [InlineData("Ue4ssMod", "ReadyOrNot/Binaries/Win64/Mods/shared/mylib/lib.lua")]
    [InlineData("Ue4ssMod", "ReadyOrNot/Content/Paks/LogicMods/a.lua")]
    [InlineData("Ue4ssMod", "ReadyOrNot/Content/Paks/~mods/a.pak")]
    [InlineData("LogicModPak", "ReadyOrNot/Content/Paks/~mods/a.pak")]
    [InlineData("LogicModPak", "ReadyOrNot/Content/Paks/a.pak")]
    [InlineData("LogicModPak", "ReadyOrNot/Content/Paks/LogicMods/a.dll")]
    [InlineData("Pak", "ReadyOrNot/Content/Paks/LogicMods/a.pak")]
    [InlineData("Pak", NewMods + "/Foo/a.pak")]
    public Task Code_outside_its_place_is_refused(string kind, string target) => AssertCodeRefused("安装位置不对", kind, target);

    private const string Win64 = "ReadyOrNot/Binaries/Win64";

    [Theory]
    [InlineData("ReShadePreset", Win64 + "/reshade-presets/a.ini")]
    [InlineData("ReShadeShader", Win64 + "/reshade-shaders/Shaders/sub/a.fxh")]
    [InlineData("ReShadeShader", Win64 + "/reshade-shaders/Textures/a.cube")]
    [InlineData("ReShadeShader", Win64 + "/reshade-shaders/Shaders/a.unheard-of")]
    public async Task Presets_and_shaders_are_accepted_from_version_3_on(string kind, string target)
    {
        await AssertCodeRefused("", kind, target, version: 3);
        await AssertCodeRefused("不允许安装的内容", kind, target, version: 2);
        await AssertCodeRefused("不允许安装的内容", kind, target, version: 1);
    }

    [Theory]
    [InlineData("ReShadePreset", Win64 + "/ReShade.ini")]
    [InlineData("ReShadePreset", Win64 + "/reshade-presets/sub/a.ini")]
    [InlineData("ReShadePreset", Win64 + "/reshade-presets/a.txt")]
    [InlineData("ReShadePreset", Win64 + "/reshade-shaders/Shaders/a.ini")]
    [InlineData("ReShadeShader", Win64 + "/reshade-shaders/a.fx")]
    [InlineData("ReShadeShader", Win64 + "/dxgi.dll")]
    [InlineData("ReShadeShader", Win64 + "/reshade-shaders/Shaders/a.dll")]
    [InlineData("ReShadeShader", Win64 + "/reshade-shaders/Textures/a.LNK")]
    [InlineData("ReShadeShader", Win64 + "/reshade-shaders/Shaders/a.addon64")]
    [InlineData("ReShadeShader", Win64 + "/reshade-shaders/Shaders/a.application")]
    [InlineData("ReShadeShader", Win64 + "/reshade-shaders/Shaders/a.hta")]
    [InlineData("ReShadeShader", Win64 + "/reshade-shaders/Shaders/a.sh")]
    public Task Presets_and_shaders_outside_their_places_are_refused(string kind, string target) => AssertCodeRefused("安装位置不对", kind, target, version: 3);

    [Fact]
    public async Task ReShade_itself_in_a_pack_is_refused()
    {
        await AssertRefused("不允许安装", Code("ReShadeCore", ReShadePaths.Dll, version: 3), entry: "mods/0/a.dll");
        await AssertRefused("不允许放进", json => { json["formatVersion"] = 3; Kind("ReShadeCore", null, null, "a.dll")(json); }, entry: "mods/0/a.dll");
    }

    [Theory]
    [InlineData(NewMods + "/../../dwmapi.dll", "跳出目标目录")]
    [InlineData(NewMods + "/BPModLoaderMod./Scripts/main.lua", "以点或空格结尾")]
    [InlineData(NewMods + "/Foo/main.lua:stream", "Windows 不允许的字符")]
    [InlineData(NewMods + "//Foo/main.lua", "写法不规范")]
    public Task Script_target_that_is_no_plain_path_is_refused(string target, string because) =>
        AssertRefused(because, Code("Ue4ssMod", target, "a.lua"), entry: "mods/0/a.lua");

    [Fact]
    public async Task Scripts_cannot_be_disguised()
    {
        await AssertRefused("安装位置不对", Code("Ue4ssMod", NewMods + "/Foo/main.lua", "readme.txt"), entry: "mods/0/readme.txt");
        await AssertRefused("安装位置不对", json => { Code("Ue4ssMod", NewMods + "/Foo/main.lua")(json); File0("targetRoot", "LocalAppData")(json); }, entry: "mods/0/a.lua");
        await AssertRefused("安装位置无法识别", json => { Code("Ue4ssMod", NewMods + "/Foo/main.lua")(json); File0("targetRoot", null)(json); }, entry: "mods/0/a.lua");
        await AssertRefused("不允许安装", Code("Document", NewMods + "/Foo/enabled.txt"), entry: "mods/0/a.txt");
        await AssertRefused("要装到同一个位置", json =>
        {
            Code("Ue4ssMod", NewMods + "/Foo/x")(json);
            var files = json["mods"]![0]!["files"]!.AsArray();
            files.Add(files[0]!.DeepClone());
            (files[1]!["path"], files[1]!["target"]) = ("b.lua", NewMods + "/foo/X/b.lua");
        }, zip => Add(zip, "mods/0/b.lua", [1, 2, 3]), entry: "mods/0/a");
    }

    [Theory]
    [InlineData(1, "Game", "ReadyOrNot/Binaries/Win64/dwmapi.dll")]
    [InlineData(2, "Game", "ReadyOrNot/Binaries/Win64/dwmapi.dll")]
    [InlineData(2, null, null)]
    public Task UE4SS_itself_refuses_the_whole_pack(int version, string? root, string? target) =>
        AssertRefused("UE4SS 本体", json => { json["formatVersion"] = version; Kind("Ue4ssCore", root, target, "a.dll")(json); }, entry: "mods/0/a.dll");

    [Fact]
    public async Task Fields_that_try_to_switch_a_script_on_have_no_effect()
    {
        await AssertRefused("", json =>
        {
            Code("Ue4ssMod", NewMods + "/Foo/Scripts/main.lua")(json);
            json["trustCode"] = true;
            json["mods"]![0]!["enabled"] = true;
            json["mods"]![0]!["hasCode"] = false;
        }, entry: "mods/0/a.lua");
        Assert.True((await _service.ReadAsync(Pack, Ct)).Mods[0].HasCode);
    }

    [Fact]
    public async Task Entry_over_4_GB_round_trips()
    {
        const long size = (4L << 30) + 12_345;
        if (new DriveInfo(_folder.Root).AvailableFreeSpace < 16L << 30) Assert.Skip("Needs 16 GB of free disk space.");
        var mod = new ModPackage(Guid.NewGuid(), "大文件", "big", null, new ModSource(null, null, null, null, null), DateTimeOffset.Now,
        [
            new ModFile("big.pak", FileKind.Pak, Game($"{GameFolders.ManagedPaks}/big.pak"), size, true),
            new ModFile("after.pak", FileKind.Pak, Game($"{GameFolders.ManagedPaks}/after.pak"), 3, true),
        ], null);
        Directory.CreateDirectory(Path.GetDirectoryName(Source(mod, mod.Files[0]))!);
        await using (var big = File.Create(Source(mod, mod.Files[0])))
        {
            big.SetLength(size);
            big.Position = size - 4;
            big.Write([9, 8, 7, 6]);
        }
        File.WriteAllBytes(Source(mod, mod.Files[1]), [1, 2, 3]);

        await Export([mod]);
        File.Delete(Source(mod, mod.Files[0]));
        Assert.Equal(size + 3, (await _service.ReadAsync(Pack, Ct)).TotalSize);
        var target = _folder.At("out");
        await _service.ExtractModAsync(Pack, 0, target, null, Ct);
        await using var result = File.OpenRead(Path.Combine(target, "big.pak"));
        Assert.Equal(size, result.Length);
        result.Position = size - 4;
        var tail = new byte[4];
        await result.ReadExactlyAsync(tail, Ct);
        Assert.Equal([9, 8, 7, 6], tail);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(target, "after.pak")));
    }

    private sealed class Callback(Action<OperationProgress> action) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => action(value);
    }
}
