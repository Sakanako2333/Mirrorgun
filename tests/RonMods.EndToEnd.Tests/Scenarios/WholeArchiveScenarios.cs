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

    /// <summary>
    /// Authors also hand out their mods outside of Nexus: the download has no number then, and the version is part of the name. The first
    /// two are the files a player had. Without a question both versions end up in the library, and one keeps the other out of the game.
    /// </summary>
    [Theory(DisplayName = "坏了的话：不是从 Nexus 下载的新版本不问是不是更新，直接当成新 mod 导入")]
    [InlineData("SpectateDirector v1.1.1 10178 1.1.1 2026-12-26T08-00Z AHhotn62r.zip", "SpectateDirector v1.2.5.zip", true)]
    [InlineData("SpectateDirector v1.1.1 10178 1.1.1 2026-12-26T08-00Z AHhotn62r.zip", "SpectateDirector-v1.2.5-Personal.zip", true)]
    [InlineData("SpectateDirector v1.1.1.zip", "SpectateDirector v1.2.5.zip", true)]
    [InlineData("SpectateDirector v1.1.1.zip", "SpectateDirector-10178-1-2-5-1797999991.zip", true)]
    [InlineData("SpectateDirector-10178-1-1-1-1797480690.zip", "SpectateDirector v1.2.5-10999-1-2-5-1797999991.zip", false)]
    public async Task A_new_version_without_the_number_of_its_page_is_recognised(string had, string dropped, bool same)
    {
        await using var world = await World.CreateAsync(scenario: $"no-number-{had.Length}-{dropped.Length}");
        const string root = "ReadyOrNot/Binaries/Win64/ue4ss/Mods/SpectateDirector";
        string[] scripts = ["main", "sd_camera", "sd_core", "sd_menu", "sd_night", "sd_rig"];
        ArchiveEntry[] Scripts(string text, params string[] more) => [new($"{root}/enabled.txt", [], FileKind.Ue4ssMod, Place.GameFile), .. scripts.Concat(more).Select(n => Script($"{root}/Scripts/{n}.lua", $"-- {n} {text}"))];
        var other = await DropAsync(world, "Quiet Steps v1.1.1.zip", Archive("x", Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/QuietSteps/Scripts/main.lua", "print(1)")).ToZip());
        var old = await DropAsync(world, had, Archive("x", Scripts("1.1.1")).ToZip());
        var zip = Archive("x", [.. Scripts("1.2.5", "sd_bodycam", "sd_ir"), Pak("ReadyOrNot/Content/Paks/pakchunk99-SpectateDirectorLens_176_P.pak", "Lens")]).ToZip();
        var now = await DropAsync(world, dropped, zip, s =>
        {
            Assert.Equal(same ? old.Id : null, s.ExistingMod?.Id);
            if (same) Assert.Equal(ExistingRelation.SameMod, s.Relation);
        });
        Assert.Equal(same, now.Id == old.Id);
        Assert.Equal(same ? 2 : 3, world.State.Mods.Count);
        // What it is linked to does not get lost with an archive that has no number.
        if (had.Contains("10178", StringComparison.Ordinal) && same) Assert.Equal(10178, now.Source.NexusModId);
        Assert.NotEqual(other.Id, now.Id);
    }

    [Theory(DisplayName = "坏了的话：只有一个 pak 的 mod，新版本不问；或者只因为 pak 的名字很普通，就把不相关的当成新版本")]
    [InlineData("Night Kit v1.0.zip", "Night Kit v1.1.zip", true)]
    [InlineData("Night Kit v1.0.zip", "Night-Kit-v1.1-Personal.zip", true)]
    [InlineData("Night Kit v1.0.zip", "Cat Posters v1.1.zip", false)]
    public async Task One_pak_of_the_same_name_needs_a_name_that_fits(string had, string dropped, bool same)
    {
        await using var world = await World.CreateAsync(scenario: $"one-pak-{dropped.Length}");
        var old = await DropAsync(world, had, Archive("x", Pak("pakchunk99-Mods_P.pak", "A", 1)).ToZip());
        await DropAsync(world, dropped, Archive("x", Pak("pakchunk99-Mods_P.pak", "A", 2)).ToZip(), s => Assert.Equal(same ? old.Id : null, s.ExistingMod?.Id));
    }

    /// <summary>ChemlightThrowOverhaul 1.3 left out the big log of 1.2.1. By its files alone it looks like a patch.</summary>
    [Theory(DisplayName = "坏了的话：变小很多的新版本被当成补丁，没有“更新”可选；或者更新以后，完整的 mod 被记成了补丁")]
    [InlineData("Throw Overhaul V1.2.1 9858 1.2.1 2026-12-20T08-00Z AHhotn62r.zip", "Throw Overhaul V1.3 9858 1.3 2026-12-21T08-00Z Si3RLuoZl.zip")]
    [InlineData("Throw Overhaul V1.2.1 9858 1.2.1 2026-12-20T08-00Z AHhotn62r.zip", "Throw Overhaul V1.3.zip")]
    [InlineData("Throw Overhaul V1.2.1.zip", "Throw Overhaul V1.3.zip")]
    public async Task A_new_version_that_became_much_smaller_is_asked_about(string had, string dropped)
    {
        await using var world = await World.CreateAsync(scenario: $"smaller-{had.Length}-{dropped.Length}");
        const string root = "ReadyOrNot/Binaries/Win64/ue4ss/Mods/ThrowOverhaul";
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var old = await DropAsync(world, had, Archive("x", Script($"{root}/Scripts/main.lua", "print(121)"), Script($"{root}/Scripts/config.lua", "x=1"), Script($"{root}/Trace.log", new string('x', 9000))).ToZip());
        var zip = Archive("x", Script($"{root}/Scripts/main.lua", "print(13)"), Script($"{root}/Scripts/config.lua", "x=2"), Script($"{root}/Scripts/replay.lua", "print(1)")).ToZip();
        var now = await DropAsync(world, dropped, zip, s => Assert.Equal((old.Id, ExistingRelation.SameMod), (s.ExistingMod!.Id, s.Relation)));
        Assert.Equal(old.Id, now.Id);
        Assert.NotEqual(true, world.Row(now).Mod.Source.IsPatch);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.Equal("print(13)", File.ReadAllText(world.Sandbox.GameFile($"{root}/Scripts/main.lua")));
        Assert.False(File.Exists(world.Sandbox.GameFile($"{root}/Trace.log")));
    }

    /// <summary>An update deletes the mod it replaces, so the one in the question has to be the right one.</summary>
    [Fact(DisplayName = "坏了的话：库里有同一页面的两个版本时，更新 4K 却让我把 HD 的换掉")]
    public async Task Of_two_files_of_a_page_the_one_with_the_same_name_is_updated()
    {
        await using var world = await World.CreateAsync();
        var big = await DropAsync(world, "Loading Screens 4K V1.3 9085 1.3 2026-12-20T08-00Z AHhotn62r.zip", Archive("x", Pak("pakchunk99-Screens_1.3_P.pak", "A", 1)).ToZip());
        var small = await DropAsync(world, "Loading Screens HD V1.4 9085 1.4 2026-12-21T08-00Z AHhotn62r.zip", Archive("x", Pak("pakchunk99-Screens_1.4_P.pak", "A", 2)).ToZip(), asNew: true);
        await DropAsync(world, "Loading Screens 4K V1.4 9085 1.4 2026-12-21T09-00Z AHhotn62r.zip", Archive("x", Pak("pakchunk99-Screens_1.4_P.pak", "A", 3)).ToZip(), s => Assert.Equal(big.Id, s.ExistingMod?.Id));
        Assert.Equal(new[] { big.Id, small.Id }.Order(), world.State.Mods.Select(m => m.Mod.Id).Order());
    }

    [Theory(DisplayName = "坏了的话：直接拖 pak 和拖压缩包互相认不出是同一个 mod")]
    [InlineData(true, "pakchunk99-Mods_FemaleSuspects_P.pak", true)]
    [InlineData(false, "pakchunk99-Mods_FemaleSuspects_P.pak", true)]
    [InlineData(true, "pakchunk99-Mods_P.pak", false)]
    [InlineData(false, "pakchunk99-Mods_P.pak", false)]
    public async Task A_loose_pak_and_its_archive_are_the_same_mod(bool pakFirst, string pak, bool same)
    {
        await using var world = await World.CreateAsync(scenario: $"loose-{pakFirst}-{same}");
        const string archive = "Ladies Pack 7971 10 2026-12-21T09-00Z AHhotn62r.zip";
        byte[] Bytes(int seed) => Pak(pak, "A", seed).Data;
        byte[] Zip(int seed) => Archive("x", Pak(pak, "A", seed)).ToZip();
        var old = pakFirst ? await DropAsync(world, pak, Bytes(1)) : await DropAsync(world, archive, Zip(1));
        void Look(IImportSession s) => Assert.Equal(same ? old.Id : null, s.ExistingMod?.Id);
        await (pakFirst ? DropAsync(world, archive, Zip(2), Look) : DropAsync(world, pak, Bytes(2), Look));
    }

    [Theory(DisplayName = "坏了的话：补丁的原 mod 明明在库里，却说没有找到")]
    [InlineData("Black Uniform V1.0 9658 1.0 2026-12-20T08-00Z AHhotn62r.zip", "Black Uniform - Patch 9658 1 2026-12-21T08-00Z AHhotn62r.zip", false)]
    [InlineData("Black Uniform V1.0.zip", "Black Uniform Hotfix 2.zip", false)]
    [InlineData("Quiet Steps.zip", "Black Uniform Hotfix 2.zip", true)]
    public async Task A_patch_with_files_of_its_own_finds_its_mod(string had, string dropped, bool missing)
    {
        await using var world = await World.CreateAsync(scenario: $"patch-hint-{had.Length}-{dropped.Length}");
        await DropAsync(world, had, Archive("x", Pak("pakchunk99-Uniform_P.pak", "A", 1)).ToZip());
        await DropAsync(world, dropped, Archive("x", Pak("pakchunk999-Extra_P.pak", "B", 2)).ToZip(), s => Assert.Equal(missing, s.Analysis.Issues.Any(i => i.Code == IssueCode.PatchWithoutMod)), asNew: true);
    }

    /// <summary>35 of 37 patches on Nexus have paks with names of their own. The name says what they are, and the page or the name whose.</summary>
    [Theory(DisplayName = "坏了的话：名字写明是补丁，窗口却预选成另一个 mod，或者找错了是给谁的")]
    [InlineData("Black Uniform Gloves 9658 1.0 2026-12-20T08-00Z AHhotn62r.zip", "Black Uniform Gloves - Darker Patch 9658 1 2026-12-21T08-00Z AHhotn62r.zip", true)]
    [InlineData("Black Uniform Gloves.zip", "Black Uniform Gloves Patch 2.zip", true)]
    [InlineData("Black Uniform Gloves 9658 1.0 2026-12-20T08-00Z AHhotn62r.zip", "Black Uniform Gloves Patch 9700 1 2026-12-21T08-00Z AHhotn62r.zip", true)]
    [InlineData("Black Uniform Gloves 9658 1.0 2026-12-20T08-00Z AHhotn62r.zip", "Loadout Compatibility Fix.zip", false)]
    [InlineData("Black Uniform Gloves 9658 1.0 2026-12-20T08-00Z AHhotn62r.zip", "Red Uniform 9658 1 2026-12-21T08-00Z AHhotn62r.zip", null)]
    public async Task A_patch_with_paks_of_its_own_is_recognised_by_its_name(string had, string dropped, bool? patch)
    {
        await using var world = await World.CreateAsync(scenario: $"named-patch-{had.Length}-{dropped.Length}");
        await DropAsync(world, "Black Uniform.zip", Archive("x", Pak("pakchunk99-Uniform_P.pak", "U", 5)).ToZip());
        var mod = await DropAsync(world, had, Archive("x", Pak("pakchunk99-Gloves_P.pak", "A", 1)).ToZip(), asNew: true);
        await DropAsync(world, dropped, Archive("x", Pak("pakchunk999-Extra_P.pak", "A", 2)).ToZip(), s =>
        {
            Assert.Equal(patch == true, s is { ExistingMod: not null, Relation: ExistingRelation.PatchedByThis });
            if (patch == true) Assert.Equal(mod.Id, s.ExistingMod!.Id);
            // The words that mods of their own use as well only open the choice.
            Assert.Equal(patch is not null, s.MayBePatch);
            Assert.Equal(2, s.Library.Count);
        }, asNew: true);
    }

    [Theory(DisplayName = "坏了的话：更新以后列表里还写着旧版本的名字；或者我自己起的名字被换掉")]
    [InlineData("SpectateDirector v1.1.1 10178 1.1.1 2026-12-26T08-00Z AHhotn62r.zip", null, "SpectateDirector v1.2.5.zip", "SpectateDirector v1.2.5", "1.2.5")]
    // Left behind by an update with 1.3.5.
    [InlineData("SpectateDirector v1.2.5.zip", "SpectateDirector v1.1.1", "SpectateDirector v1.2.5.zip", "SpectateDirector v1.2.5", "1.2.5")]
    [InlineData("SpectateDirector v1.1.1.zip", "观战镜头", "SpectateDirector v1.2.5.zip", "观战镜头", "1.2.5")]
    [InlineData("SpectateDirector v1.1.1.zip", "SpectateDirector", "SpectateDirector v1.2.5.zip", "SpectateDirector", "1.2.5")]
    [InlineData("SpectateDirector v1.1.1.zip", null, "SpectateDirector 10178 1.3 2026-12-26T08-00Z AHhotn62r.zip", "SpectateDirector", "1.3")]
    [InlineData("SpectateDirector v1.1.1.zip", null, "SpectateDirector 5.56.zip", "SpectateDirector 5.56", null)]
    [InlineData("SpectateDirector v1.1.1.zip", null, "pakchunk99-SpectateDirectorLens_P.pak", "SpectateDirector v1.1.1", null)]
    public async Task An_update_brings_its_name_and_version(string had, string? renamed, string dropped, string name, string? version)
    {
        await using var world = await World.CreateAsync(scenario: $"names-{had.Length}-{renamed?.Length}-{dropped.Length}");
        const string pak = "pakchunk99-SpectateDirectorLens_P.pak";
        var old = await DropAsync(world, had, Archive("x", Pak(pak, "A", 1)).ToZip());
        if (renamed is not null) await world.Manager.RenameModAsync(old.Id, renamed);
        var now = await DropAsync(world, dropped, dropped == pak ? Pak(pak, "A", 2).Data : Archive("x", Pak(pak, "A", 2)).ToZip(),
            s => Assert.Equal(name, s.NameAfterUpdate(s.UpdateCandidates.Single())));
        Assert.Equal((old.Id, name, version), (now.Id, now.Name, now.Version));
        Assert.Equal(name, Assert.Single(world.State.Mods).Mod.Name);
        await world.RestartAppAsync();
        Assert.Equal((name, version), (world.Row(now).Mod.Name, world.Row(now).Mod.Version));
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
