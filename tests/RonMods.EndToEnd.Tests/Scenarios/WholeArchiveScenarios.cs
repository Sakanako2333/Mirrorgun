using System.Buffers.Binary;
using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>One bad, long or doubtful file is no reason to keep the rest of a mod away from the player.</summary>
public sealed class WholeArchiveScenarios
{
    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);
    private static ArchiveEntry Pak(string path, string asset, int seed = 7) => new ModArchiveCatalog.Builder(path, seed).Pak(path, ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/{asset}.uasset"], 1500);
    private static ArchiveEntry Script(string path, string text) => new(path, Text(text), FileKind.Ue4ssMod, Place.GameFile);
    private static string InLibrary(World world, ModPackage mod, string path) => Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, path);

    /// <summary>The listing stays readable; the content of these files does not match it any more.</summary>
    private static byte[] Break(byte[] zip, params string[] paths)
    {
        var at = 0;
        while ((at = zip.AsSpan(at).IndexOf([(byte)'P', (byte)'K', (byte)1, (byte)2]) is var next && next >= 0 ? at + next : -1) >= 0)
        {
            var length = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(at + 28));
            if (paths.Contains(Encoding.UTF8.GetString(zip, at + 46, length)))
            {
                var header = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(at + 42));
                var data = header + 30 + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(header + 26)) + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(header + 28));
                zip.AsSpan(data, Math.Min((int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(at + 20)), 64)).Fill(0xFF);
            }
            at += 46;
        }
        return zip;
    }

    private static async Task<ModPackage> DropAsync(World world, string file, byte[] zip, Action<IImportSession>? look = null, bool asNew = false)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", file);
        FileTools.Write(path, zip);
        return await ImportAsync(world, path, look, asNew);
    }

    private static async Task<ModPackage> ImportAsync(World world, string path, Action<IImportSession>? look = null, bool asNew = false)
    {
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        look?.Invoke(session);
        return await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), asNew ? null : session.ExistingMod?.Id, null, World.Ct), "CommitImportAsync");
    }

    private static ModArchive Archive(string file, params ArchiveEntry[] entries) => new(file, file, "", entries);

    // ---- a damaged file ----

    [Fact(DisplayName = "坏了的话：压缩包里坏了一个文件，整个 mod 就进不了库；或者没说坏了哪个，装了半个 mod")]
    public async Task One_damaged_file_does_not_keep_the_others_out()
    {
        await using var world = await World.CreateAsync();
        var good = await world.ImportAsync("flashlight");
        var archive = Archive("Big Pack-9001-1-0-1797480690.zip", Pak("pakchunk99-Mods_One_P.pak", "One"), Pak("pakchunk99-Mods_Two_P.pak", "Two"), new("docs/readme.txt", Text("Read this first."), null, Place.NotInstalled), new("docs/plan.xyz", Text("something else"), null, Place.NotInstalled));
        var mod = await DropAsync(world, archive.FileName, Break(archive.ToZip(), "pakchunk99-Mods_Two_P.pak", "docs/plan.xyz"));

        foreach (var entry in archive.Entries) Assert.Equal(entry.Path is "pakchunk99-Mods_One_P.pak" or "docs/readme.txt", File.Exists(InLibrary(world, mod, entry.Path)));
        Assert.Contains(world.State.Notices, n => n.Contains("pakchunk99-Mods_Two_P.pak", StringComparison.Ordinal) && n.Contains("重新下载", StringComparison.Ordinal) && !n.Contains("plan.xyz", StringComparison.Ordinal));
        Assert.Contains(world.State.Notices, n => n.Contains("docs/plan.xyz", StringComparison.Ordinal) && !n.Contains("Two_P", StringComparison.Ordinal));
        // From here on it is a mod with a file missing in the library: that one waits, the others are installed.
        Assert.Contains("pakchunk99-Mods_Two_P.pak", world.Row(mod).Blocked?.Message);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.True(world.Row(good).Applied);
        Assert.Empty(Directory.GetFiles(world.Sandbox.GameFile("ReadyOrNot/Content/Paks"), "pakchunk99-Mods_One_P.pak", SearchOption.AllDirectories));
        await world.RestartAppAsync();
        Assert.NotNull(world.Row(mod).Blocked);

        // The good download repairs it.
        Assert.Equal(mod.Id, (await DropAsync(world, archive.FileName, archive.ToZip())).Id);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.True(world.Row(mod) is { Blocked: null, Applied: true });
    }

    [Fact(DisplayName = "坏了的话：下载坏了的新版换掉了库里好的旧版")]
    public async Task A_damaged_update_leaves_the_good_version()
    {
        await using var world = await World.CreateAsync();
        ModArchive Version(string v, int seed) => Archive($"Big Pack-9001-{v}-0-1797480690.zip", Pak("pakchunk99-Mods_One_P.pak", "One", seed), Pak("pakchunk99-Mods_Two_P.pak", "Two", seed));
        var mod = await DropAsync(world, Version("1", 1).FileName, Version("1", 1).ToZip());
        var before = TreeSnapshot.Capture(("mods", Path.Combine(world.Sandbox.LibraryRoot, "mods")));
        await Assert.ThrowsAsync<ManagerException>(() => DropAsync(world, Version("2", 2).FileName, Break(Version("2", 2).ToZip(), "pakchunk99-Mods_Two_P.pak")));
        Assert.Empty(TreeSnapshot.Capture(("mods", Path.Combine(world.Sandbox.LibraryRoot, "mods"))).DifferencesFrom(before));
        Assert.Null(world.Row(mod).Blocked);
    }

    [Fact(DisplayName = "坏了的话：要装的文件全坏了，剩下的说明就没有存进库；或者没说坏了哪些，还当成能用的 mod")]
    public async Task With_only_the_readme_left_it_is_kept_and_waits()
    {
        await using var world = await World.CreateAsync();
        var good = await world.ImportAsync("flashlight");
        var archive = Archive("Big Pack-9001-1-0-1797480690.zip", Pak("pakchunk99-Mods_One_P.pak", "One"), Pak("pakchunk99-Mods_Two_P.pak", "Two"), new("readme.txt", Text("Read this first."), null, Place.NotInstalled));
        var mod = await DropAsync(world, archive.FileName, Break(archive.ToZip(), "pakchunk99-Mods_One_P.pak", "pakchunk99-Mods_Two_P.pak"));
        Assert.Equal("Read this first.", File.ReadAllText(InLibrary(world, mod, "readme.txt")));
        Assert.Contains(world.State.Notices, n => n.Contains("One_P.pak", StringComparison.Ordinal) && n.Contains("Two_P.pak", StringComparison.Ordinal) && n.Contains("重新下载", StringComparison.Ordinal));
        Assert.NotNull(world.Row(mod).Blocked);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.True(world.Row(good).Applied);
        await world.RestartAppAsync();
        Assert.NotNull(world.Row(mod).Blocked);
        Assert.Equal(mod.Id, (await DropAsync(world, archive.FileName, archive.ToZip())).Id);
        Assert.Null(world.Row(mod).Blocked);
    }

    [Fact(DisplayName = "坏了的话：一个文件都解压不出来的压缩包，也在库里留下一个空的 mod")]
    public async Task With_nothing_left_at_all_it_is_an_error()
    {
        await using var world = await World.CreateAsync();
        var archive = Archive("Big Pack.zip", Pak("pakchunk99-Mods_One_P.pak", "One"), Pak("pakchunk99-Mods_Two_P.pak", "Two"));
        await Assert.ThrowsAsync<ManagerException>(() => DropAsync(world, archive.FileName, Break(archive.ToZip(), "pakchunk99-Mods_One_P.pak", "pakchunk99-Mods_Two_P.pak")));
        Assert.Empty(world.State.Mods);
        Assert.Empty(Directory.EnumerateFiles(world.Sandbox.LibraryRoot, "*.pak", SearchOption.AllDirectories));
    }

    // ---- a long path ----

    [Fact(DisplayName = "坏了的话：路径在 Windows 上放得下，mod 却因为“太长”不装")]
    public async Task Only_the_real_path_can_be_too_long()
    {
        await using var world = await World.CreateAsync();
        // Longer than the 159 characters that were allowed below the game folder before.
        var name = new string('v', 170 - GameFolders.VoiceMod.Length - "/SWATJudge/".Length - ".ogg".Length);
        var mod = await DropAsync(world, "Long Voice.zip", Archive("Long Voice.zip", new ArchiveEntry($"VO_MOD/SWATJudge/{name}.ogg", Text("OggS"), FileKind.VoiceOver, Place.GameFile)).ToZip());
        var full = world.Sandbox.GameFile($"{GameFolders.VoiceMod}/SWATJudge/{name}.ogg");
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        if (world.Row(mod).Blocked is { } block)
        {
            // The folder for tests is a long one itself on some machines. Then the limit is that of Windows, for the whole path.
            Assert.Equal(BlockReason.PathTooLong, block.Reason);
            Assert.True(full.Length > 240, full);
            Assert.Contains($"共 {full.Length} 个字符", block.Message);
        }
        else Assert.True(File.Exists(full));
    }

    // ---- names of script folders ----

    [Fact(DisplayName = "坏了的话：“AK 47”和“AK 12”两个不相干的脚本 mod 抢同一个文件夹，只能装一个；或者更新后换了文件夹，脚本自己存的数据丢了")]
    public async Task Two_mods_that_differ_in_a_number_get_a_folder_each()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        static byte[] Zip(string text) => Archive("x", Script("Scripts/main.lua", text), Script("settings.txt", "speed=1")).ToZip();
        string InGame(string folder, string file) => world.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{folder}/{file}");
        var first = await DropAsync(world, "AK 47-9001-1-0-1797480690.zip", Zip("print(47)"));
        Assert.Equal(["AK"], first.Ue4ss!.Folders);
        var second = await DropAsync(world, "AK 12-9002-1-0-1797480691.zip", Zip("print(12)"), s =>
        {
            Assert.Null(s.ExistingMod);
            var message = Assert.Single(s.Analysis.Issues, i => i.Code == IssueCode.ScriptFolderNamed).Message;
            Assert.Contains("“AK 12”", message);
        });
        Assert.Equal(["AK 12"], second.Ue4ss!.Folders);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.All(world.State.Mods, r => Assert.True(r is { Applied: true, Blocked: null }));
        Assert.Equal(("print(47)", "print(12)"), (File.ReadAllText(InGame("AK", "Scripts/main.lua")), File.ReadAllText(InGame("AK 12", "Scripts/main.lua"))));

        // An update stays where the mod is, whatever the archive is called. The settings are the author's again; what the script wrote stays.
        File.WriteAllText(InGame("AK", "settings.txt"), "speed=9, changed");
        File.WriteAllText(InGame("AK 12", "settings.txt"), "speed=8, changed");
        File.WriteAllText(InGame("AK 12", "saved.bin"), "written by the script");
        Assert.Equal(first.Id, (await DropAsync(world, "AK 47-9001-2-0-1797999990.zip", Zip("print(472)"))).Id);
        Assert.Equal(second.Id, (await DropAsync(world, "AK 12-9002-2-0-1797999991.zip", Zip("print(122)"))).Id);
        Assert.Equal(["AK"], world.Row(first).Mod.Ue4ss!.Folders);
        Assert.Equal(["AK 12"], world.Row(second).Mod.Ue4ss!.Folders);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.Equal(("print(472)", "print(122)"), (File.ReadAllText(InGame("AK", "Scripts/main.lua")), File.ReadAllText(InGame("AK 12", "Scripts/main.lua"))));
        Assert.Equal(("speed=1", "speed=1", "written by the script"), (File.ReadAllText(InGame("AK", "settings.txt")), File.ReadAllText(InGame("AK 12", "settings.txt")), File.ReadAllText(InGame("AK 12", "saved.bin"))));
    }

    /// <summary>Two copies of one script would both run. Under one name the rule for folders of the same name decides.</summary>
    [Theory(DisplayName = "坏了的话：同一个脚本 mod 作为另一个再加一份，两份同时运行")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_same_script_mod_added_once_more_has_the_same_folder(bool sameContent)
    {
        await using var world = await World.CreateAsync(scenario: $"same-script-twice-{sameContent}");
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        static byte[] Zip(string text) => Archive("x", Script("Scripts/main.lua", text), Script("enabled.txt", "")).ToZip();
        string InGame(string folder) => world.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{folder}/Scripts/main.lua");
        await DropAsync(world, "AK 47-9001-1-0-1797480690.zip", Zip("print(47)"));
        // This one has its name in full, because the other was there first. Its copy gets that name too.
        var old = await DropAsync(world, "AK 12-9002-1-0-1797480691.zip", Zip("print(12)"));
        void SaysSame(IImportSession s) => Assert.Equal((old.Id, ExistingRelation.SameMod), (s.ExistingMod!.Id, s.Relation));
        var copy = await DropAsync(world, "AK 12-9002-2-0-1797999991.zip", Zip(sameContent ? "print(12)" : "print(122)"), SaysSame, asNew: true);
        Assert.NotEqual(old.Id, copy.Id);
        Assert.Equal(["AK 12"], old.Ue4ss!.Folders);
        Assert.Equal(["AK 12"], copy.Ue4ss!.Folders);

        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.Equal("print(47)", File.ReadAllText(InGame("AK")));
        Assert.Equal(sameContent ? "print(12)" : "print(122)", File.ReadAllText(InGame("AK 12")));
        Assert.Null(world.Row(copy).Blocked);
        // The one with the lower priority waits, and says for whom. With the same content there is nothing to wait for.
        if (sameContent) Assert.Null(world.Row(old).Blocked);
        else Assert.Contains($"“{copy.Name}”", world.Row(old).Blocked?.Message);
        Assert.Equal(["AK", "AK 12"], Directory.GetDirectories(world.Sandbox.GameFile(Ue4ssPaths.ModsRoot(Ue4ssLayout.New)), "AK*").Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal));
    }

    // ---- scripts that belong to UE4SS ----

    private const string Ours = "ue4ss/Mods/Foo/Scripts/main.lua", Keys = "ue4ss/Mods/Keybinds/Scripts/main.lua", Helpers = "ue4ss/Mods/shared/UEHelpers/UEHelpers.lua";

    [Theory(DisplayName = "坏了的话：mod 改了 UE4SS 自带的脚本却没说没装，或者只是带着一份普通 UE4SS 就乱提示")]
    [InlineData("changed", false)]
    [InlineData("changed", true)]
    [InlineData("same", false)]
    [InlineData("same", true)]
    [InlineData("unknown UE4SS", false)]
    public async Task Changed_scripts_of_UE4SS_are_named(string kind, bool folder)
    {
        await using var world = await World.CreateAsync(scenario: $"bundled-{kind}-{folder}");
        var loader = ScriptArchives.LoaderFiles($"test-{Ue4ssLayout.New}", Ue4ssLayout.New);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var ours = loader.Single(f => f.Key.EndsWith("Keybinds/Scripts/main.lua", StringComparison.OrdinalIgnoreCase)).Value;
        // Of the same size, so that only the content tells.
        byte[] other = [.. ours[..^1], (byte)(ours[^1] ^ 1)];
        List<ArchiveEntry> entries = [Script(Ours, "print(1)"), new(Keys, kind == "same" ? ours : other, null, Place.NotInstalled)];
        if (kind == "changed") entries.Add(new(Helpers, Text("return 1"), null, Place.NotInstalled));
        if (kind.StartsWith("unknown", StringComparison.Ordinal))
            entries.AddRange([new("dwmapi.dll", Text("proxy"), null, Place.NotInstalled), new("ue4ss/UE4SS.dll", Text("a build nobody knows"), null, Place.NotInstalled), new("ue4ss/UE4SS-settings.ini", Text("[General]"), null, Place.NotInstalled)]);
        var archive = Archive("Foo-9003-1-0-1797480690.zip", [.. entries]);
        string? said = null;
        void Look(IImportSession s) => said = s.Analysis.Issues.SingleOrDefault(i => i.Code == IssueCode.ChangesUe4ssScripts) is { } issue ? $"{issue.Severity}: {issue.Message}" : null;
        ModPackage mod;
        if (folder)
        {
            var unpacked = Path.Combine(world.Sandbox.Root, "MoreDownloads", "Foo");
            foreach (var entry in entries) FileTools.Write(Path.Combine(unpacked, entry.Path), entry.Data);
            mod = await ImportAsync(world, unpacked, Look);
        }
        else mod = await DropAsync(world, archive.FileName, archive.ToZip(), Look);

        await world.RestartAppAsync();
        mod = world.Row(mod).Mod;
        var inDetails = BundledScripts.Describe(mod.Files.Select(f => (f.LibraryPath, f.BundledScript)));
        if (kind == "same") Assert.Equal((null, null), (said, inDetails));
        else
        {
            Assert.StartsWith(kind == "changed" ? "Warning" : "Info", said);
            Assert.EndsWith(inDetails!, said);
            if (kind == "changed")
            {
                Assert.Contains("Keybinds/Scripts/main.lua", said);
                Assert.Contains("UEHelpers.lua", said);
            }
            else Assert.Contains("分不清", said);
        }
        // Never installed. The rest of the mod is.
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.True(world.Row(mod) is { Applied: true, Blocked: null });
        Assert.Equal(ours, File.ReadAllBytes(world.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/Keybinds/Scripts/main.lua")));
        Assert.True(File.Exists(InLibrary(world, mod, Keys)));
    }

    // ---- the same name as a file of ours ----

    [Fact(DisplayName = "坏了的话：作者的 ronmods-mod.json 没存进 mod 库，还说外面的压缩包可以删掉")]
    public async Task A_file_with_the_name_of_our_own_is_kept_under_another()
    {
        await using var world = await World.CreateAsync();
        var archive = Archive("Map.zip", Pak("Map_P.pak", "Map"), new("ronmods-mod.json", Text("by the author"), null, Place.NotInstalled), new("ronmods-mod.json.bak", Text("and an older one"), null, Place.NotInstalled));
        IImportSession? session = null;
        var mod = await DropAsync(world, archive.FileName, archive.ToZip(), s => session = s);
        Assert.True(session!.KeptEverything);
        var folder = Path.GetDirectoryName(InLibrary(world, mod, "Map_P.pak"))!;
        Assert.Equal("by the author", File.ReadAllText(Path.Combine(folder, "ronmods-mod (author).json")));
        Assert.Equal("and an older one", File.ReadAllText(Path.Combine(folder, "ronmods-mod (author).json.bak")));
        // It came with the archive, so it is nothing the player put there, and the mod is still ours to read.
        Assert.Empty(await world.Manager.ListAddedFilesAsync(mod.Id, World.Ct));
        await world.RestartAppAsync();
        Assert.Equal(3, world.Row(mod).Mod.Files.Count);
    }

    [Fact(DisplayName = "坏了的话：作者的 ronmods-mod.json 坏了没存进来，还说外面的压缩包可以删掉")]
    public async Task A_damaged_file_with_that_name_is_said_to_be_missing()
    {
        await using var world = await World.CreateAsync();
        var archive = Archive("Map.zip", Pak("Map_P.pak", "Map"), new("ronmods-mod.json", Text("by the author, and long enough to be packed by the author"), null, Place.NotInstalled));
        IImportSession? session = null;
        await DropAsync(world, archive.FileName, Break(archive.ToZip(), "ronmods-mod.json"), s => session = s);
        Assert.False(session!.KeptEverything);
    }

    // ---- a damaged list of scripts ----

    [Fact(DisplayName = "坏了的话：只有 mods.txt 坏了，整个脚本 mod 就进不了库；或者没说哪些脚本可能不运行")]
    public async Task A_damaged_mods_txt_keeps_nothing_else_out()
    {
        await using var world = await World.CreateAsync();
        var archive = Archive("Two.zip", Script("Mods/A/Scripts/main.lua", "a"), Script("Mods/A/enabled.txt", "1"), Script("Mods/B/Scripts/main.lua", "b"), Script("Mods/mods.txt", "B : 1\r\nA : 1\r\nC : 1\r\nD : 0\r\n"));
        IImportSession? session = null;
        var mod = await DropAsync(world, archive.FileName, Break(archive.ToZip(), "Mods/mods.txt"), s => session = s);
        Assert.Equal(("a", "b"), (File.ReadAllText(InLibrary(world, mod, "Mods/A/Scripts/main.lua")), File.ReadAllText(InLibrary(world, mod, "Mods/B/Scripts/main.lua"))));
        // As if there were none: what it says about B is not known.
        Assert.DoesNotContain(mod.Files, f => f.Generated);
        var notice = Assert.Single(world.State.Notices, n => n.Contains("Mods/mods.txt", StringComparison.Ordinal));
        Assert.Contains("不会运行：B。", notice);
        Assert.False(session!.KeptEverything);

        // With the good archive it is as ever.
        mod = await DropAsync(world, archive.FileName, archive.ToZip());
        Assert.Contains(mod.Files, f => f is { Generated: true, LibraryPath: "Mods/B/enabled.txt" });
    }

    // ---- another file than the one that was looked at ----

    [Theory(DisplayName = "坏了的话：导入窗口开着时压缩包或文件夹被换掉，没看过的内容进了 mod 库")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_replaced_while_the_window_was_open_is_not_imported(bool folder)
    {
        await using var world = await World.CreateAsync(scenario: $"replaced-{folder}");
        byte[] Zip(string dll) => Archive("Radio.zip", Script("ReadyOrNot/Binaries/Win64/version.dll", dll)).ToZip();
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", folder ? "Radio" : "Radio.zip");
        var file = folder ? Path.Combine(path, "ReadyOrNot", "Binaries", "Win64", "version.dll") : path;
        void Write(string dll) => FileTools.Write(file, folder ? Text(dll) : Zip(dll));
        Write("seen dll");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
        await using (var session = await world.Manager.BeginImportAsync([path], World.Ct))
        {
            Write("evil dll");
            var error = await Assert.ThrowsAsync<ManagerException>(() => world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { TrustGameDll = true }, null, null, World.Ct));
            Assert.Contains("被改动过", error.Message);
            Assert.Empty(world.State.Mods);
        }
        var mod = await ImportAsync(world, path);
        Assert.Equal("evil dll", File.ReadAllText(InLibrary(world, mod, "ReadyOrNot/Binaries/Win64/version.dll")));
    }

    [Fact(DisplayName = "坏了的话：只有一个名字像游戏原版的 pak 时，进不了 mod 库")]
    public async Task A_pak_with_a_name_of_the_game_goes_into_the_library()
    {
        await using var world = await World.CreateAsync();
        var archive = Archive("Map.zip", Pak("pakchunk0-Windows.pak", "Map"));
        var mod = await DropAsync(world, archive.FileName, archive.ToZip());
        Assert.True(File.Exists(InLibrary(world, mod, "pakchunk0-Windows.pak")));
        Assert.Empty(mod.InstallFiles);
    }
}
