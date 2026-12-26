using System.Diagnostics;
using System.Text.Json;
using RonMods.Contracts;
using RonMods.Library;

namespace RonMods.Library.Tests;

public class LoadAndRepairTests : Sandbox
{
    [Fact]
    public void First_start_has_one_active_profile_and_no_warnings()
    {
        var store = Open();
        Assert.Empty(store.Mods);
        Assert.Empty(store.LoadWarnings);
        var profile = Assert.Single(store.Profiles);
        Assert.Equal(profile, store.ActiveProfile);
        Assert.Equal(Path.GetFullPath(LibraryDir), store.LibraryRoot);
        Assert.True(store.Settings.EnableAfterImport);
    }

    [Fact]
    public void Everything_about_a_mod_survives_a_restart()
    {
        var store = Open();
        var (folder, files) = Stage(store, ("sub/a_P.pak", "12345"), ("readme.txt", "r"));
        files[0] = files[0] with { Language = new FileLanguage("g1", "ja") };
        files[1] = files[1] with { Selected = false };
        var uploaded = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(8));
        var added = store.AddMod(folder, "真实弹道 Realistic", "1.2", new ModSource("Realistic-99-1-2.zip", "abc", 99, "1.2", uploaded) { NexusFileId = 34558, IsPatch = true }, files, enable: true);
        store.UpdateMod(added with { Notes = "备注" });

        var again = Open();
        Assert.Empty(again.LoadWarnings);
        var loaded = Assert.Single(again.Mods);
        Assert.Equal(added with { Notes = "备注", Files = loaded.Files }, loaded);
        Assert.Equal(files, loaded.Files);
        Assert.Equal(TargetRoot.Game, loaded.Files[0].Target!.Root);
        Assert.Contains(loaded.Id, again.ActiveProfile.Enabled);
        Assert.Equal("12345", File.ReadAllText(again.GetSourcePath(loaded, loaded.Files[0])));
    }

    [Fact]
    public void A_pak_that_is_in_the_library_as_a_second_download_goes_into_the_game_without_the_mark()
    {
        var store = Open();
        var (folder, files) = Stage(store, ("a_P(1).pak", "1"), ("b_P (1).pak", "2"), ("b_P.pak", "33"));
        store.AddMod(folder, "A", null, new ModSource(null, null, null, null, null), files, enable: true);
        // The entry as 0.5.1 wrote it.
        File.WriteAllText(Data("library.json"), File.ReadAllText(Data("library.json")).Replace("~mods/a_P.pak", "~mods/a_P(1).pak"));

        var again = Open();
        var mod = Assert.Single(again.Mods);
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(["a_P.pak", "b_P (1).pak", "b_P.pak"], mod.Files.Select(f => f.Target!.RelativePath.Split('/')[^1]));
        Assert.Equal("1", File.ReadAllText(again.GetSourcePath(mod, mod.Files.Single(f => f.LibraryPath == "a_P(1).pak"))));
    }

    [Fact]
    public void Files_are_versioned_and_readable_by_a_person()
    {
        var store = Open();
        Add(store, "真实弹道 Realistic");
        var text = File.ReadAllText(Data("library.json"));
        Assert.Contains("\"format\": 1", text);
        Assert.Contains("真实弹道 Realistic", text);
        Assert.Contains("\"kind\": \"Pak\"", text);
        Assert.Contains("\"targetRoot\": \"Game\"", text);
        Assert.Contains("\n", text);
        Assert.Contains("\"format\": 1", File.ReadAllText(Data("profiles.json")));
    }

    public static TheoryData<string> DamagedContents => new()
    {
        "",                                   // zero bytes
        "\0\0\0\0\0\0\0\0",                   // what a power cut can leave on NTFS
        "{\"format\": 1, \"mods\": [ {\"id\":", // truncated
        "{\"format\": 1, \"mods\": 5, \"profiles\": \"x\"}", // wrong types
        "{\"format\": \"1\", \"mods\": [], \"profiles\": []}",
        "{\"mods\": [], \"profiles\": []}",     // no format
        "[]",
        "null",
        "not json at all",
    };

    [Theory]
    [MemberData(nameof(DamagedContents))]
    public void Damaged_library_file_falls_back_to_previous_version_and_no_mod_is_lost(string damaged)
    {
        var store = Open();
        var first = Add(store, "First");
        var second = Add(store, "Second"); // library.json.bak now only knows First
        store.Dispose();
        File.WriteAllText(Data("library.json"), damaged);

        var again = Open();
        Assert.Contains(again.LoadWarnings, w => w.Contains("library.json") && w.Contains("已损坏"));
        // Second is not in the backup but its folder describes itself.
        Assert.Equal([first.Id, second.Id], again.Mods.Select(m => m.Id));
        Assert.All(again.Mods, m => Assert.True(IsComplete(again, m)));
        Assert.Equal(second.Files, again.Mods[1].Files);
        Assert.Contains(first.Id, again.ActiveProfile.Enabled);
        var aside = Assert.Single(Directory.GetFiles(Paths.DataRoot, "library.json.damaged-*"));
        Assert.Equal(damaged, File.ReadAllText(aside));

        // The repair was saved: the next start is clean.
        Assert.Empty(Open().LoadWarnings);
    }

    [Theory]
    [MemberData(nameof(DamagedContents))]
    public void When_library_and_backup_are_both_damaged_it_is_rebuilt_from_the_mod_folders(string damaged)
    {
        var store = Open();
        var first = Add(store, "First");
        var second = Add(store, "Second", enable: false);
        store.Dispose();
        File.WriteAllText(Data("library.json"), damaged);
        File.WriteAllText(Data("library.json.bak"), damaged);

        var again = Open();
        Assert.Contains(again.LoadWarnings, w => w.Contains("mod 库记录和它的备份都已损坏"));
        Assert.Equal(2, Directory.GetFiles(Paths.DataRoot, "library.json*.damaged-*").Length);
        Assert.Equal(new[] { first, second }.OrderBy(m => m.FolderName), again.Mods.OrderBy(m => m.FolderName).Select(m => m with { Files = m.FolderName == first.FolderName ? first.Files : second.Files }));
        Assert.Equal(first.Files, again.Mods.Single(m => m.Id == first.Id).Files);
        // Same ids, so the profile still knows what was enabled.
        Assert.Equal([first.Id], again.ActiveProfile.Enabled);
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void A_folder_without_its_description_is_kept_as_a_mod_that_cannot_be_installed()
    {
        var store = Open();
        var mod = Add(store, "Lonely");
        store.Dispose();
        File.Delete(Data("library.json"));
        File.Delete(Data("library.json.bak"));
        File.Delete(Path.Combine(ModsDir, mod.FolderName, StoreFormat.ModMetaFileName));

        var again = Open();
        var rebuilt = Assert.Single(again.Mods);
        Assert.Equal(mod.FolderName, rebuilt.FolderName);
        Assert.Equal(["a.pak", "docs/readme.txt"], rebuilt.Files.Select(f => f.LibraryPath));
        Assert.All(rebuilt.Files, f => { Assert.Equal(FileKind.Unknown, f.Kind); Assert.Null(f.Target); });
        Assert.Empty(rebuilt.InstallFiles);
        Assert.True(IsComplete(again, rebuilt));
        Assert.Contains(again.LoadWarnings, w => w.Contains("重新导入"));
        Assert.Equal(rebuilt.Id, Assert.Single(Open().Mods).Id);
    }

    [Theory]
    [MemberData(nameof(DamagedContents))]
    public void Damaged_profiles_fall_back_and_when_the_backup_is_gone_too_a_default_profile_is_made(string damaged)
    {
        var store = Open();
        var mod = Add(store, "First");
        store.CreateProfile("第二套", null);   // profiles.json.bak now holds the state before this
        store.Dispose();
        File.WriteAllText(Data("profiles.json"), damaged);

        var again = Open();
        Assert.Contains(again.LoadWarnings, w => w.Contains("profiles.json") && w.Contains("已损坏"));
        Assert.Equal([mod.Id], Assert.Single(again.Profiles).Enabled);
        again.Dispose();

        File.WriteAllText(Data("profiles.json"), damaged);
        File.WriteAllText(Data("profiles.json.bak"), damaged);
        var third = Open();
        Assert.Contains(third.LoadWarnings, w => w.Contains("配置方案文件和它的备份都已损坏"));
        var profile = Assert.Single(third.Profiles);
        Assert.Equal([mod.Id], profile.Order);
        Assert.Empty(profile.Enabled);
        Assert.Equal(profile, third.ActiveProfile);
        Assert.Single(third.Mods);
        Assert.Equal(3, Directory.GetFiles(Paths.DataRoot, "profiles.json*.damaged-*").Length);
    }

    [Fact]
    public void Damaged_settings_fall_back_then_default_and_the_mods_stay()
    {
        var store = Open();
        var mod = Add(store, "First");
        store.SaveSettings(store.Settings with { GameRoot = Game("one") });
        store.SaveSettings(store.Settings with { GameRoot = Game("two") });
        store.Dispose();
        File.WriteAllText(Data("settings.json"), "{\"format\": 1, \"gameRoot\": 12");

        var again = Open();
        Assert.Equal(Game("one"), again.Settings.GameRoot);
        Assert.Contains(again.LoadWarnings, w => w.Contains("settings.json"));
        again.Dispose();

        File.WriteAllBytes(Data("settings.json"), []);
        File.WriteAllText(Data("settings.json.bak"), "{\"format\": 1, \"enableAfterImport\": \"yes\"}");
        var third = Open();
        Assert.Null(third.Settings.GameRoot);
        Assert.Contains(third.LoadWarnings, w => w.Contains("默认设置"));
        Assert.True(IsComplete(third, Assert.Single(third.Mods)));
        Assert.Equal(mod.Id, third.Mods[0].Id);
    }

    [Theory]
    [InlineData("library.json")]
    [InlineData("profiles.json")]
    [InlineData("settings.json")]
    public void A_file_from_a_newer_format_stops_the_load_and_is_never_changed(string name)
    {
        var store = Open();
        Add(store, "First");
        store.SaveSettings(store.Settings with { GameRoot = Game("one") });
        store.Dispose();
        var newer = "{ \"mods\": {\"shape\": \"changed\"}, \"profiles\": 3, \"format\": 2 }";
        File.WriteAllText(Data(name), newer);
        string[] Listing() => Directory.GetFiles(Paths.DataRoot).Where(f => !f.EndsWith("store.lock", StringComparison.Ordinal)).Order().ToArray();
        var before = Listing();

        var again = Open(load: false);
        var error = Assert.Throws<NotSupportedException>(again.Load);
        Assert.Contains("更新版本", error.Message);
        Assert.Equal(newer, File.ReadAllText(Data(name)));
        Assert.Equal(before, Listing());
        // Nothing can be saved through a store that never loaded.
        Assert.Throws<InvalidOperationException>(() => again.SaveSettings(new AppSettings()));
        Assert.Throws<InvalidOperationException>(() => again.CreateProfile("x", null));
        Assert.Equal(newer, File.ReadAllText(Data(name)));
    }

    [Fact]
    public void A_newer_backup_is_not_used_and_not_set_aside_either()
    {
        var store = Open();
        Add(store, "First");
        Add(store, "Second");
        store.Dispose();
        File.WriteAllText(Data("library.json"), "");
        File.WriteAllText(Data("library.json.bak"), "{\"format\": 9}");
        Assert.Throws<NotSupportedException>(Open(load: false).Load);
        Assert.Equal("{\"format\": 9}", File.ReadAllText(Data("library.json.bak")));
    }

    [Fact]
    public void Unknown_settings_fields_from_a_newer_minor_version_survive_saving()
    {
        Directory.CreateDirectory(Paths.DataRoot);
        File.WriteAllText(Data("settings.json"), """
            { "format": 1, "gameRoot": "games-one", "theme": "dark", "window": { "w": 800, "tabs": [1, 2] }, "enableAfterImport": false, }
            """);
        var store = Open();
        Assert.Empty(store.LoadWarnings);
        Assert.False(store.Settings.EnableAfterImport);
        store.SaveSettings(store.Settings with { LastDeployedBuildId = "123" });

        using var saved = JsonDocument.Parse(File.ReadAllText(Data("settings.json")));
        Assert.Equal("dark", saved.RootElement.GetProperty("theme").GetString());
        Assert.Equal(2, saved.RootElement.GetProperty("window").GetProperty("tabs")[1].GetInt32());
        Assert.Equal("123", saved.RootElement.GetProperty("lastDeployedBuildId").GetString());
        Assert.Equal("games-one", Open().Settings.GameRoot);
    }

    [Fact]
    public void Tampered_entries_are_dropped_with_a_warning_instead_of_trusted()
    {
        var store = Open();
        var good = Add(store, "Good");
        var bad = Add(store, "Bad");
        store.Dispose();
        var outside = Path.Combine(Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "x");

        var text = File.ReadAllText(Data("library.json"))
            .Replace($"\"folder\": \"{bad.FolderName}\"", "\"folder\": \"../../outside\"")
            .Replace("\"target\": \"ReadyOrNot/Content/Paks/~mods/a.pak\"", "\"target\": \"../../Windows/System32/a.pak\"");
        File.WriteAllText(Data("library.json"), text);
        // The description inside the folder is no more trustworthy than the library file.
        File.Delete(Path.Combine(ModsDir, bad.FolderName, StoreFormat.ModMetaFileName));

        var again = Open();
        Assert.Contains(again.LoadWarnings, w => w.Contains("不合规"));
        var kept = again.Mods.Single(m => m.Id == good.Id);
        Assert.Equal(["docs/readme.txt"], kept.Files.Select(f => f.LibraryPath));
        Assert.DoesNotContain(again.Mods, m => m.Id == bad.Id);
        Assert.All(again.Mods, m => Assert.True(FolderNames.IsValid(m.FolderName)));
        Assert.All(again.Mods.SelectMany(m => m.Files), f => Assert.DoesNotContain("..", f.Target?.RelativePath ?? ""));
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
        Assert.True(File.Exists(Path.Combine(ModsDir, bad.FolderName, "a.pak")));
    }

    [Theory]
    [InlineData("\"kind\": \"Pak\"", "\"kind\": \"7\"")]
    [InlineData("\"kind\": \"Pak\"", "\"kind\": \"Rootkit\"")]
    [InlineData("\"targetRoot\": \"Game\"", "\"targetRoot\": \"System\"")]
    [InlineData("\"targetRoot\": \"Game\"", "\"targetRoot\": null")]
    [InlineData("\"path\": \"a.pak\"", "\"path\": \"C:/Windows/a.pak\"")]
    [InlineData("\"path\": \"a.pak\"", "\"path\": \"x/../../a.pak\"")]
    [InlineData("\"size\": 8", "\"size\": -1")]
    public void A_file_entry_that_does_not_validate_is_dropped(string find, string replace)
    {
        var store = Open();
        Add(store, "Good");
        store.Dispose();
        var text = File.ReadAllText(Data("library.json"));
        Assert.Contains(find, text);
        File.WriteAllText(Data("library.json"), text.Replace(find, replace));

        var again = Open();
        Assert.Equal(["docs/readme.txt"], Assert.Single(again.Mods).Files.Select(f => f.LibraryPath));
        Assert.Contains(again.LoadWarnings, w => w.Contains("1 个文件"));
    }

    [Fact]
    public void Profiles_are_brought_in_line_with_the_library_on_load()
    {
        var store = Open();
        var a = Add(store, "A");
        var b = Add(store, "B");
        var c = Add(store, "C", enable: false);
        var ghost = Guid.NewGuid();
        store.Dispose();
        var profileId = Guid.NewGuid();
        File.WriteAllText(Data("profiles.json"), $$"""
            { "format": 1, "profiles": [
              { "id": "{{profileId}}", "name": "乱掉的", "order": ["{{b.Id}}", "{{ghost}}", "{{b.Id}}", "{{a.Id}}"], "enabled": ["{{ghost}}", "{{c.Id}}", "{{a.Id}}"] },
              { "id": "{{profileId}}", "name": "重复的", "order": [], "enabled": [] },
              { "id": "{{Guid.Empty}}", "name": "空 id", "order": [], "enabled": [] },
              null
            ] }
            """);
        File.WriteAllText(Data("settings.json"), $$"""{ "format": 1, "activeProfileId": "{{Guid.NewGuid()}}" }""");

        var again = Open();
        var profile = Assert.Single(again.Profiles);
        Assert.Equal([b.Id, a.Id, c.Id], profile.Order);
        Assert.Equal(new HashSet<Guid> { a.Id, c.Id }, profile.Enabled);
        Assert.Equal(profileId, again.ActiveProfile.Id);
        Assert.Equal(profileId, again.Settings.ActiveProfileId);
        Assert.Contains(again.LoadWarnings, w => w.Contains("已从方案中去掉"));
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void A_mod_whose_folder_is_gone_is_reported_and_kept()
    {
        var store = Open();
        var gone = Add(store, "Gone");
        var here = Add(store, "Here");
        store.Dispose();
        Directory.Delete(Path.Combine(ModsDir, gone.FolderName), recursive: true);

        var again = Open();
        Assert.Equal([gone.Id, here.Id], again.Mods.Select(m => m.Id));
        Assert.Contains(gone.Id, again.ActiveProfile.Enabled);
        Assert.Contains(again.LoadWarnings, w => w.Contains("Gone") && w.Contains("找不到") && !w.Contains("Here"));
        // Still reported next time: nothing was silently "fixed".
        Assert.Single(Open().LoadWarnings);
        // And it can be removed normally.
        again.RemoveMod(gone.Id);
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void Leftover_staging_folders_are_removed_but_only_inside_the_staging_root()
    {
        var crashed = Open();
        var leftover = crashed.CreateStagingFolder();
        File.WriteAllText(Path.Combine(leftover, "half.pak"), "x");
        var mod = Add(crashed, "Kept");
        crashed.Dispose(); // the process is gone, its lock with it

        var stagingRoot = Path.Combine(LibraryDir, "staging");
        Directory.CreateDirectory(Path.Combine(stagingRoot, "something-else"));
        var originals = Path.Combine(LibraryDir, "originals", "x");
        Directory.CreateDirectory(originals);
        var outside = Path.Combine(Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "x");
        Directory.CreateSymbolicLink(Path.Combine(stagingRoot, "link"), outside);

        var again = Open();
        Assert.False(Directory.Exists(leftover));
        Assert.False(Directory.Exists(Path.Combine(stagingRoot, "something-else")));
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
        Assert.True(Directory.Exists(originals));
        Assert.True(IsComplete(again, again.Mods.Single(m => m.Id == mod.Id)));
        Assert.Empty(Directory.GetFiles(stagingRoot, "*.lock"));
    }

    [Fact]
    public void A_second_running_window_keeps_its_staging_folder()
    {
        var first = Open();
        var busy = first.CreateStagingFolder();
        File.WriteAllText(Path.Combine(busy, "extracting.pak"), "x");

        var second = Open();
        Assert.True(File.Exists(Path.Combine(busy, "extracting.pak")));
        first.Load(); // reloading does not remove its own folder either
        Assert.True(Directory.Exists(busy));
        Assert.NotEqual(busy, second.CreateStagingFolder());

        first.Dispose();
        second.Load();
        Assert.False(Directory.Exists(busy));
    }

    [Fact]
    public void Foreign_folders_and_links_in_the_mods_folder_are_left_alone()
    {
        var store = Open();
        Add(store, "Mine");
        store.Dispose();
        Directory.CreateDirectory(Path.Combine(ModsDir, "我的收藏"));
        File.WriteAllText(Path.Combine(ModsDir, "我的收藏", "x.pak"), "x");
        var outside = Path.Combine(Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "big.pak"), "x");
        Directory.CreateSymbolicLink(Path.Combine(ModsDir, "Linked"), outside);

        var again = Open();
        Assert.Single(again.Mods);
        Assert.Contains(again.LoadWarnings, w => w.Contains("我的收藏") && w.Contains("Linked") && w.Contains("没有动"));
        Assert.True(File.Exists(Path.Combine(ModsDir, "我的收藏", "x.pak")));
        Assert.Equal(["big.pak"], Directory.GetFiles(outside).Select(Path.GetFileName));
    }

    [Fact]
    public void Five_hundred_mods_with_two_hundred_thousand_files_load_quickly()
    {
        const int modCount = 500, filesPerMod = 400;
        Open().Dispose(); // creates the library folder with its marker
        var mods = new List<StoredMod>();
        for (var m = 0; m < modCount; m++)
        {
            var folder = $"Mod-{m:000}";
            Directory.CreateDirectory(Path.Combine(ModsDir, folder));
            var files = Enumerable.Range(0, filesPerMod)
                .Select(f => new ModFile($"VO_MOD/Judge/line_{f:0000}.ogg", FileKind.VoiceOver, InstallTarget.Create(TargetRoot.Game, $"{GameFolders.VoiceMod}/Judge/m{m}_line_{f:0000}.ogg"), 40_000 + f, true))
                .ToList();
            mods.Add(new StoredMod(new ModPackage(Guid.NewGuid(), $"语音包 {m}", folder, "1.0", NoSource, DateTimeOffset.Now, files, null), Guid.NewGuid()));
            // As after an import: Load compares every folder's own description with the record.
            var meta = new ModMetaFile { Format = 1, Mod = StoreFormat.ToDto(mods[^1]) };
            File.WriteAllBytes(Path.Combine(ModsDir, folder, StoreFormat.ModMetaFileName), JsonSerializer.SerializeToUtf8Bytes(meta, StoreJsonContext.Readable.ModMetaFile));
        }
        Directory.CreateDirectory(Paths.DataRoot);
        var file = new LibraryFile { Format = 1, Mods = mods.Select(m => (ModDto?)StoreFormat.ToDto(m)).ToList() };
        File.WriteAllBytes(Data("library.json"), JsonSerializer.SerializeToUtf8Bytes(file, StoreJsonContext.Readable.LibraryFile));

        var store = Open(load: false);
        var watch = Stopwatch.StartNew();
        store.Load();
        var loadTime = watch.Elapsed;
        Assert.Equal(modCount, store.Mods.Count);
        Assert.Equal(modCount * filesPerMod, store.Mods.Sum(m => m.Files.Count));
        Assert.Equal(modCount, store.ActiveProfile.Order.Count);
        Assert.Empty(store.LoadWarnings);

        watch.Restart();
        store.SaveProfile(store.ActiveProfile with { Enabled = store.Mods.Take(250).Select(m => m.Id).ToHashSet() });
        var toggleTime = watch.Elapsed;
        watch.Restart();
        store.UpdateMod(store.Mods[7] with { Notes = "x" });
        var updateTime = watch.Elapsed;

        Console.WriteLine($"[perf] load {loadTime.TotalMilliseconds:0} ms, profile save {toggleTime.TotalMilliseconds:0} ms, mod update {updateTime.TotalMilliseconds:0} ms, library.json {new FileInfo(Data("library.json")).Length / 1048576.0:0.0} MB");
        Assert.True(loadTime < TimeSpan.FromSeconds(5), $"load took {loadTime}");
        Assert.True(toggleTime < TimeSpan.FromSeconds(1), $"profile save took {toggleTime}");
        Assert.True(updateTime < TimeSpan.FromSeconds(5), $"mod update took {updateTime}");
    }
}
