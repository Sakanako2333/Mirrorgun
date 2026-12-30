using RonMods.Contracts;
using RonMods.Library;

namespace RonMods.Library.Tests;

public class LibraryLocationTests : Sandbox
{
    private static string Put(string path, string content = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static string[] Listing(string folder) =>
        Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(folder, p)).Order(StringComparer.Ordinal).ToArray();

    private static string Marker(string root) => Path.Combine(root, LibraryLocation.MarkerFileName);

    /// <summary>A folder of the player's own that happens to use the same sub folder names as a library.</summary>
    private string MakeDocuments()
    {
        var docs = Path.Combine(Root, "Documents");
        Put(Path.Combine(docs, "trash", "holiday-photos", "a.jpg"));
        Put(Path.Combine(docs, "staging", "thesis-draft", "ch1.txt"));
        Put(Path.Combine(docs, "replaced", "Taxes", "2025.pdf"));
        Put(Path.Combine(docs, "replaced", "Letters", "mum.txt"));
        Put(Path.Combine(docs, "mods", "Taxes", "readme.txt"));
        Put(Path.Combine(docs, "mods", "SkyrimMods", "cool.zip"));
        return docs;
    }

    // ---------------------------------------------------------------- choosing a folder

    [Fact]
    public void The_folder_of_the_program_can_be_picked_and_so_can_the_one_above_it()
    {
        var mods = Path.Combine(Root, "Game", "mods");
        Put(Path.Combine(mods, "Mirrorgun", "Mirrorgun.exe"));
        foreach (var picked in new[] { mods, Path.Combine(mods, "Mirrorgun") })
            Assert.Equal(Path.Combine(picked, IAppPaths.LibraryFolderName), LibraryLocation.Resolve(picked, null, Path.Combine(Root, "saves"), null, out _));
    }

    [Fact]
    public void The_first_start_marks_the_new_library_folder()
    {
        var store = Open();
        Assert.True(File.Exists(Marker(LibraryDir)));
        Assert.Contains("\"libraryId\"", File.ReadAllText(Marker(LibraryDir)));
        Assert.Contains("\"libraryId\"", File.ReadAllText(Data("settings.json")));
        Assert.Null(store.Settings.LibraryRoot);
    }

    [Fact]
    public void A_folder_with_the_players_own_files_only_gets_a_sub_folder_and_is_never_cleaned_or_taken_over()
    {
        var docs = MakeDocuments();
        var before = Listing(docs);
        var store = Open();
        store.SaveSettings(store.Settings with { LibraryRoot = docs });

        var real = Path.Combine(docs, IAppPaths.LibraryFolderName);
        Assert.Equal(real, store.LibraryRoot);
        Assert.Equal(real, store.Settings.LibraryRoot);
        Assert.True(File.Exists(Marker(real)));
        Assert.False(File.Exists(Marker(docs)));
        var mod = Add(store, "Mine");
        Assert.StartsWith(real, store.GetSourcePath(mod, mod.Files[0]));
        store.Dispose();

        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(real, again.LibraryRoot);
        Assert.Equal([mod.Id], again.Mods.Select(m => m.Id));
        Assert.Equal(before, Listing(docs).Where(p => !p.StartsWith(IAppPaths.LibraryFolderName, StringComparison.Ordinal)));

        // Picking the outer folder again is the same library, not a move.
        again.SaveSettings(again.Settings with { LibraryRoot = docs });
        Assert.Equal(real, again.Settings.LibraryRoot);
        Assert.True(IsComplete(again, Assert.Single(again.Mods)));
    }

    [Fact]
    public void An_empty_or_new_folder_is_used_as_it_is_and_an_existing_library_is_recognised_by_its_marker()
    {
        var empty = Path.Combine(Root, "empty");
        Directory.CreateDirectory(empty);
        Put(Path.Combine(empty, ".DS_Store"));
        var store = Open();
        store.SaveSettings(store.Settings with { LibraryRoot = empty });
        Assert.Equal(empty, store.LibraryRoot);
        Assert.True(File.Exists(Marker(empty)));
        var mod = Add(store, "Mine");

        var fresh = Path.Combine(Root, "not", "there", "yet");
        Assert.Throws<InvalidOperationException>(() => store.SaveSettings(store.Settings with { LibraryRoot = fresh })); // would orphan Mine
        Assert.False(Directory.Exists(Path.Combine(Root, "not")));
        store.RemoveMod(mod.Id);
        store.SaveSettings(store.Settings with { LibraryRoot = fresh });
        Assert.Equal(fresh, store.LibraryRoot);
        var second = Add(store, "Second");

        // Back to the first one: it has a marker, so it is accepted even though the current library is in use.
        store.SaveSettings(store.Settings with { LibraryRoot = empty });
        Assert.Equal(empty, store.LibraryRoot);
        Assert.Contains(store.LoadWarnings, w => w.Contains("Second") && w.Contains("找不到"));
        Assert.True(File.Exists(Path.Combine(fresh, "mods", second.FolderName, "a.pak")));
    }

    [Fact]
    public void Places_inside_or_around_the_game_and_its_saves_are_refused()
    {
        var game = Path.Combine(Root, "Steam", "steamapps", "common", "Ready Or Not");
        Put(Path.Combine(game, "ReadyOrNot", "Content", "Paks", "pakchunk0.pak"));
        Put(Path.Combine(Paths.GameLocalAppData, "Saved", "SaveGames", "progress.sav"));
        var store = Open();
        store.SaveSettings(store.Settings with { GameRoot = game });
        var gameBefore = Listing(game);
        var savesBefore = Listing(Paths.GameLocalAppData);

        foreach (var bad in new[] { game, Path.Combine(game, "ReadyOrNot", "Content", "Paks", "~mods"), Path.Combine(game, "MyLibrary"), Paths.GameLocalAppData, Path.Combine(Paths.GameLocalAppData, "Saved", "Library") })
        {
            var error = Assert.Throws<InvalidOperationException>(() => store.SaveSettings(store.Settings with { LibraryRoot = bad }));
            Assert.Contains("没有使用这个位置", error.Message);
        }
        Assert.Null(store.Settings.LibraryRoot);
        Assert.Equal(gameBefore, Listing(game));
        Assert.Equal(savesBefore, Listing(Paths.GameLocalAppData));

        // A folder that merely contains the game (the Steam library, a whole drive) gets the sub folder beside it.
        var steam = Path.Combine(Root, "Steam");
        store.SaveSettings(store.Settings with { LibraryRoot = steam });
        Assert.Equal(Path.Combine(steam, IAppPaths.LibraryFolderName), store.LibraryRoot);
        Assert.Equal(gameBefore, Listing(game));
    }

    [Fact]
    public void A_library_whose_own_folder_contains_the_game_or_a_foreign_Mirrorgun_folder_is_refused()
    {
        var holder = Path.Combine(Root, "holder");
        Put(Path.Combine(holder, IAppPaths.LibraryFolderName, "someone-elses.txt"));
        var error = Assert.Throws<InvalidOperationException>(() => LibraryLocation.Resolve(holder, null, Paths.GameLocalAppData, null, out _));
        Assert.Contains(IAppPaths.LibraryFolderName, error.Message);

        // A marked library that has the game inside it (the marker was copied or the game was installed into it).
        var marked = Path.Combine(Root, "marked");
        LibraryLocation.CreateWithMarker(marked, DiskRetry.Default);
        var game = Path.Combine(marked, "Ready Or Not");
        Directory.CreateDirectory(game);
        Assert.Throws<InvalidOperationException>(() => LibraryLocation.Resolve(marked, game, Paths.GameLocalAppData, null, out _));
    }

    [Fact]
    public void A_drive_root_is_never_the_library_itself()
    {
        // Read-only: Resolve only looks, it creates nothing.
        var driveRoot = Path.GetPathRoot(Root)!;
        var resolved = LibraryLocation.Resolve(driveRoot, null, Paths.GameLocalAppData, null, out _); // the player's real library may be there
        Assert.Equal(Path.Combine(driveRoot, "Mirrorgun", IAppPaths.LibraryFolderName), resolved);
        Assert.True(LibraryLocation.IsDriveRoot(driveRoot));
        Assert.False(LibraryLocation.IsDriveRoot(Root));
    }

    // ---------------------------------------------------------------- no marker, no touching

    [Fact]
    public void A_folder_without_marker_named_in_the_settings_is_not_read_cleaned_or_written()
    {
        var docs = MakeDocuments();
        Directory.CreateDirectory(Paths.DataRoot);
        File.WriteAllText(Data("settings.json"), $$"""{ "format": 1, "libraryRoot": {{System.Text.Json.JsonSerializer.Serialize(docs)}} }""");
        var before = Listing(docs);

        var store = Open();
        Assert.Contains(store.LoadWarnings, w => w.Contains("标记文件") && w.Contains("不会在里面读写"));
        Assert.Empty(store.Mods);
        Assert.Equal(before, Listing(docs));
        Assert.Contains("不会在里面读写", Assert.Throws<InvalidOperationException>(() => store.CreateStagingFolder()).Message);
        Assert.Equal(before, Listing(docs));

        // Other settings can still be saved, and another folder can be picked.
        store.SaveSettings(store.Settings with { EnableAfterImport = false });
        store.SaveSettings(store.Settings with { LibraryRoot = Path.Combine(Root, "proper") });
        Add(store, "Works");
        Assert.Equal(before, Listing(docs));
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void A_library_that_lost_its_marker_is_left_exactly_as_it_is()
    {
        var store = Open();
        var mod = Add(store, "Kept");
        var leftover = store.CreateStagingFolder();
        Put(Path.Combine(leftover, "half.pak"));
        store.Dispose();
        Put(Path.Combine(LibraryDir, "trash", "old", "x.pak"));
        Put(Path.Combine(LibraryDir, "replaced", "Other", "y.pak"));
        Put(Path.Combine(ModsDir, "Unregistered", "z.pak"));
        File.Delete(Marker(LibraryDir));
        var before = Listing(LibraryDir);

        var again = Open();
        Assert.Equal(before, Listing(LibraryDir));
        Assert.Equal([mod.Id], again.Mods.Select(m => m.Id));
        Assert.Contains(again.LoadWarnings, w => w.Contains("标记文件"));
        Assert.Throws<InvalidOperationException>(() => again.RemoveMod(mod.Id));
        Assert.Throws<InvalidOperationException>(() => again.ReplaceMod(mod.Id, leftover, null, NoSource, []));
        again.UpdateMod(mod with { Notes = "只改记录" });
        Assert.Equal(before, Listing(LibraryDir));
    }

    [Fact]
    public void Folders_of_the_deployment_engine_are_never_touched_and_keep_the_library_in_place()
    {
        var store = Open();
        store.Dispose();
        Put(Path.Combine(LibraryDir, "originals", "game-1", "ReadyOrNot", "Content", "FMOD", "Desktop", "Weapons.bank"), "stock");
        Put(Path.Combine(LibraryDir, "set-aside", "2026-12-23", "foreign_P.pak"), "theirs");
        Put(Path.Combine(LibraryDir, "trash", "old", "x.pak"));
        var engineFiles = Listing(LibraryDir).Where(p => p.StartsWith("originals", StringComparison.Ordinal) || p.StartsWith("set-aside", StringComparison.Ordinal)).ToArray();

        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Empty(again.Mods);
        Assert.False(Directory.Exists(Path.Combine(LibraryDir, "trash", "old")));
        Assert.Equal(engineFiles, Listing(LibraryDir).Where(p => p.StartsWith("originals", StringComparison.Ordinal) || p.StartsWith("set-aside", StringComparison.Ordinal)));

        Assert.Contains("备份", Assert.Throws<InvalidOperationException>(() => again.SaveSettings(again.Settings with { LibraryRoot = Path.Combine(Root, "new") })).Message);
        Directory.Delete(Path.Combine(LibraryDir, "originals"), recursive: true);
        Assert.Contains("保管", Assert.Throws<InvalidOperationException>(() => again.SaveSettings(again.Settings with { LibraryRoot = Path.Combine(Root, "new") })).Message);
        Assert.False(Directory.Exists(Path.Combine(Root, "new")));
        Directory.Delete(Path.Combine(LibraryDir, "set-aside"), recursive: true);
        again.SaveSettings(again.Settings with { LibraryRoot = Path.Combine(Root, "new") });
        Assert.Equal(Path.Combine(Root, "new"), again.LibraryRoot);
    }

    // ---------------------------------------------------------------- library away, replaced, settings lost

    [Fact]
    public void While_the_library_drive_is_away_nothing_is_created_in_its_place_and_it_is_back_when_the_drive_is()
    {
        Paths.FollowGame = true;
        var drive = Path.Combine(Root, "driveE");
        var library = Path.Combine(drive, "Library");
        var store = Open();
        store.SaveSettings(store.Settings with { LibraryRoot = library });
        var first = Add(store, "First");
        var second = Add(store, "Second", enable: false);
        store.Dispose();
        Directory.Move(drive, drive + "-unplugged");

        var away = Open();
        Assert.Equal([first.Id, second.Id], away.Mods.Select(m => m.Id));
        Assert.Contains(first.Id, away.ActiveProfile.Enabled);
        var warning = Assert.Single(away.LoadWarnings);
        Assert.Contains("找不到 Mod 库文件夹", warning);
        Assert.Equal(library, away.LibraryRoot);
        foreach (var blocked in new Action[] { () => away.CreateStagingFolder(), () => away.RemoveMod(first.Id), () => away.AddMod(Path.Combine(library, "staging", "x"), "n", null, NoSource, [], true) })
            Assert.Contains("没有执行", Assert.Throws<InvalidOperationException>(blocked).Message);
        // Unrelated settings and a new game folder are saved without walking away from the library.
        away.SaveSettings(away.Settings with { LastDeployedBuildId = "42" });
        away.SaveSettings(away.Settings with { GameRoot = Path.Combine(Root, "driveF", "Ready Or Not") });
        away.CreateProfile("新方案", null);
        Assert.Equal(library, away.LibraryRoot);
        Assert.Equal(library, away.Settings.LibraryRoot);
        Assert.False(Directory.Exists(drive));
        Assert.False(Directory.Exists(Path.Combine(Root, "driveF")));
        away.Dispose();
        Assert.Single(Open().LoadWarnings); // and again at the next start, still without creating anything
        Assert.False(Directory.Exists(drive));

        Directory.Move(drive + "-unplugged", drive);
        var back = Open();
        Assert.Empty(back.LoadWarnings);
        Assert.Equal([first.Id, second.Id], back.Mods.Select(m => m.Id));
        Assert.All(back.Mods, m => Assert.True(IsComplete(back, m)));
        Assert.Contains(first.Id, back.ActiveProfile.Enabled);
        Assert.Equal("42", back.Settings.LastDeployedBuildId);
    }

    [Fact]
    public void A_library_given_up_for_lost_can_be_replaced_by_picking_a_new_place()
    {
        var store = Open();
        var mod = Add(store, "Lost");
        store.Dispose();
        Directory.Delete(LibraryDir, recursive: true);

        var again = Open();
        Assert.Contains(again.LoadWarnings, w => w.Contains("找不到 Mod 库文件夹"));
        again.SaveSettings(again.Settings with { LibraryRoot = Path.Combine(Root, "new-place") });
        Assert.Contains(again.LoadWarnings, w => w.Contains("Lost") && w.Contains("找不到"));
        again.RemoveMod(mod.Id);
        Add(again, "Fresh");
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void Another_library_at_the_recorded_path_is_left_alone_and_the_own_one_is_back_when_it_returns()
    {
        var store = Open();
        var mine = Add(store, "Mine");
        store.Dispose();

        // Another disk mounted at the same path, with a library made by another installation.
        Directory.Move(LibraryDir, LibraryDir + "-mine");
        LibraryLocation.CreateWithMarker(LibraryDir, DiskRetry.Default);
        Put(Path.Combine(LibraryDir, "mods", "Theirs", "t.pak"));
        var theirs = Listing(LibraryDir);

        var other = Open();
        Assert.Contains("另一个 Mod 库", Assert.Single(other.LoadWarnings));
        Assert.Equal([mine.Id], other.Mods.Select(m => m.Id));
        Assert.Contains(mine.Id, other.ActiveProfile.Enabled);
        Assert.Equal(theirs, Listing(LibraryDir));
        other.Dispose();

        Directory.Move(LibraryDir, LibraryDir + "-theirs");
        Directory.Move(LibraryDir + "-mine", LibraryDir);
        var back = Open();
        Assert.Empty(back.LoadWarnings);
        Assert.True(IsComplete(back, back.Mods.Single(m => m.Id == mine.Id)));
        Assert.Contains(mine.Id, back.ActiveProfile.Enabled);
    }

    [Fact]
    public void Another_library_at_the_recorded_path_is_simply_used_when_no_mod_is_recorded()
    {
        Open().Dispose();
        Directory.Move(LibraryDir, LibraryDir + "-mine");
        LibraryLocation.CreateWithMarker(LibraryDir, DiskRetry.Default);
        Put(Path.Combine(LibraryDir, "mods", "Theirs", "t.pak"));

        var other = Open();
        Assert.Contains(other.LoadWarnings, w => w.Contains("另一个 Mod 库") && w.Contains("已改用"));
        Assert.Null(((IModStore)other).LibraryProblem);
        Assert.Equal("Theirs", Assert.Single(other.Mods).FolderName);
        Add(other, "New");
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void Losing_the_settings_file_does_not_lose_a_library_in_a_custom_place()
    {
        var custom = Path.Combine(Root, "BigDisk", "RonMods");
        var store = Open();
        store.SaveSettings(store.Settings with { LibraryRoot = custom });
        var mod = Add(store, "Kept");
        store.Dispose();
        File.Delete(Data("settings.json"));
        File.Delete(Data("settings.json.bak"));

        var again = Open();
        Assert.Equal(custom, again.LibraryRoot);
        Assert.Equal(custom, again.Settings.LibraryRoot);
        Assert.Contains(again.LoadWarnings, w => w.Contains("找回"));
        Assert.DoesNotContain(again.LoadWarnings, w => w.Contains("找不到"));
        Assert.True(IsComplete(again, Assert.Single(again.Mods)));
        Assert.Equal(mod.Id, again.Mods[0].Id);
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void With_every_pointer_lost_the_real_library_can_still_be_chosen_again()
    {
        var custom = Path.Combine(Root, "BigDisk", "RonMods");
        var store = Open();
        store.SaveSettings(store.Settings with { LibraryRoot = custom });
        var mod = Add(store, "Kept");
        var second = Add(store, "Second", enable: false);
        store.Dispose();
        foreach (var name in new[] { "settings.json", "settings.json.bak", "library-location.json", "library-location.json.bak" }) File.Delete(Data(name));

        var again = Open();
        Assert.Equal(Path.GetFullPath(LibraryDir), again.LibraryRoot);
        Assert.Contains(again.LoadWarnings, w => w.Contains("找不到"));
        Assert.Equal(2, again.Mods.Count); // listed, not dropped

        again.SaveSettings(again.Settings with { LibraryRoot = custom });
        Assert.Equal(custom, again.LibraryRoot);
        Assert.Empty(again.LoadWarnings);
        Assert.Equal([mod.Id, second.Id], again.Mods.Select(m => m.Id));
        Assert.All(again.Mods, m => Assert.True(IsComplete(again, m)));
        Assert.Equal([mod.Id], again.ActiveProfile.Enabled);
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void The_check_for_new_mods_is_on_until_it_is_switched_off()
    {
        Directory.CreateDirectory(Paths.DataRoot);
        File.WriteAllText(Data("settings.json"), """{ "format": 1, "enableAfterImport": false, "ofANewerVersion": 7 }""");
        var store = Open();
        Assert.True(store.Settings.AutoCheckMods);
        store.SaveSettings(store.Settings with { AutoCheckMods = false });
        Assert.False(Open().Settings.AutoCheckMods);
        Assert.True(Open().Settings.AutoUpdate);
        // What a version does not know it writes back, so 1.2.0 keeps this setting in the same way.
        Assert.Contains("\"ofANewerVersion\": 7", File.ReadAllText(Data("settings.json")));
    }

    /// <summary>1.2.0 had a choice between copies and files shared with the game. It finds its own answer again.</summary>
    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public void The_dropped_setting_of_1_2_0_stays_in_the_file(string value)
    {
        Directory.CreateDirectory(Paths.DataRoot);
        File.WriteAllText(Data("settings.json"), $$"""{ "format": 1, "enableAfterImport": false, "keepSeparateCopies": {{value}} }""");
        var store = Open();
        Assert.False(store.Settings.EnableAfterImport);
        Assert.Empty(store.LoadWarnings);
        store.SaveSettings(store.Settings with { LastDeployedBuildId = "1" });
        Open().SaveSettings(Open().Settings with { LastDeployedBuildId = "2" });
        Assert.Contains($"\"keepSeparateCopies\": {value}", File.ReadAllText(Data("settings.json")));
    }

    // ---------------------------------------------------------------- files held open by a scanner

    private static UnauthorizedAccessException Denied() => new("Access to the path is denied.");
    private static IOException Win32(int code) => new("win32 " + code, unchecked((int)0x80070000) | code);

    [Theory]
    [InlineData(5)]
    [InlineData(32)]
    [InlineData(33)]
    public void A_file_swap_blocked_for_a_moment_is_tried_again_until_it_works(int code)
    {
        var store = Open();
        var waits = new List<int>();
        store.Retry = new DiskRetry(true, waits.Add);
        var failures = 4;
        store.Fault = step => { if (step == "io:swap:settings.json" && failures-- > 0) throw code == 5 ? Denied() : Win32(code); };

        store.SaveSettings(store.Settings with { LastDeployedBuildId = "after-retry" });
        Assert.Equal(4, waits.Count);
        Assert.Equal("after-retry", Open().Settings.LastDeployedBuildId);
    }

    [Fact]
    public void A_file_that_stays_blocked_fails_after_about_two_seconds_and_other_errors_fail_at_once()
    {
        var store = Open();
        var waits = new List<int>();
        store.Retry = new DiskRetry(true, waits.Add);
        store.Fault = step => { if (step.StartsWith("io:swap:", StringComparison.Ordinal)) throw Win32(32); };
        Assert.Throws<IOException>(() => store.SaveSettings(store.Settings with { LastDeployedBuildId = "never" }));
        Assert.InRange(waits.Sum(), 2000, 2500);

        waits.Clear();
        store.Fault = step => { if (step.StartsWith("io:swap:", StringComparison.Ordinal)) throw Win32(112); }; // disk full
        Assert.Throws<IOException>(() => store.SaveSettings(store.Settings with { LastDeployedBuildId = "never" }));
        Assert.Empty(waits);

        // Not on Windows: no waiting at all.
        store.Retry = new DiskRetry(false, waits.Add);
        store.Fault = step => { if (step.StartsWith("io:swap:", StringComparison.Ordinal)) throw Denied(); };
        Assert.Throws<UnauthorizedAccessException>(() => store.SaveSettings(store.Settings with { LastDeployedBuildId = "never" }));
        Assert.Empty(waits);

        store.Fault = null;
        Assert.Null(Open().Settings.LastDeployedBuildId);
    }

    [Fact]
    public void A_freshly_extracted_folder_still_being_scanned_is_moved_once_the_scanner_lets_go()
    {
        var store = Open();
        var waits = new List<int>();
        store.Retry = new DiskRetry(true, waits.Add);
        var (staging, files) = Stage(store, ("a.pak", "1234"));
        var failures = 6;
        store.Fault = step => { if (step == "io:move-folder" && failures-- > 0) throw failures % 2 == 0 ? Win32(5) : Denied(); };

        var mod = store.AddMod(staging, "Scanned", null, NoSource, files, true);
        Assert.Equal(6, waits.Count);
        Assert.True(IsComplete(store, mod));
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void A_folder_that_stays_blocked_fails_after_about_three_seconds_with_staging_and_library_unchanged()
    {
        var store = Open();
        var waits = new List<int>();
        store.Retry = new DiskRetry(true, waits.Add);
        var (staging, files) = Stage(store, ("a.pak", "1234"));
        store.Fault = step => { if (step == "io:move-folder") throw Win32(32); };

        Assert.Throws<IOException>(() => store.AddMod(staging, "Blocked", null, NoSource, files, true));
        Assert.InRange(waits.Sum(), 3000, 3500);
        Assert.Equal(["a.pak"], Directory.GetFileSystemEntries(staging).Select(Path.GetFileName));
        Assert.Empty(store.Mods);
        store.Fault = null;
        Assert.Empty(Open().Mods);
    }

    [Fact]
    public void Only_access_denied_and_sharing_errors_count_as_passing()
    {
        Assert.True(DiskRetry.IsTransient(Denied()));
        Assert.True(DiskRetry.IsTransient(Win32(5)));
        Assert.True(DiskRetry.IsTransient(Win32(32)));
        Assert.True(DiskRetry.IsTransient(Win32(33)));
        Assert.False(DiskRetry.IsTransient(Win32(112)));
        Assert.False(DiskRetry.IsTransient(new FileNotFoundException()));
        Assert.False(DiskRetry.IsTransient(new IOException("no code")));
        Assert.False(DiskRetry.IsTransient(new IOException("posix EBUSY", 16)));
        Assert.False(DiskRetry.IsTransient(new InvalidOperationException()));
    }
}
