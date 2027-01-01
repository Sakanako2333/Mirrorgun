using System.Text;
using RonMods.Contracts;

namespace RonMods.Game.Tests;

public sealed class GameLocatorDetectTests : IDisposable
{
    private const string SteamKey = @"Software\Valve\Steam";
    private const string SteamKeyAllUsers = @"SOFTWARE\WOW6432Node\Valve\Steam";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1144200";

    private readonly TempFolder _temp = new();
    private readonly FakeHost _host = new() { Windows = true };
    private readonly string _steam;
    private readonly string _saves;

    public GameLocatorDetectTests()
    {
        _steam = _temp.Folder("Program Files (x86)", "Steam");
        Directory.CreateDirectory(Path.Combine(_steam, "steamapps"));
        _saves = Path.Combine(_temp.Root, "AppData", "Local", "ReadyOrNot");
        _host.SetRegistry(RegistryRoot.CurrentUser, SteamKey, "SteamPath", _steam);
    }

    public void Dispose() => _temp.Dispose();

    private GameLocator Locator() => new(new FakePaths(Path.Combine(_temp.Root, "data"), _saves), _host);

    [Fact]
    public void Finds_the_game_in_a_second_library_listed_in_the_current_format()
    {
        var library = _temp.Folder("D", "SteamLibrary");
        var game = SteamTree.AddGame(library, buildId: "13311200", lastUpdated: "1795000000");
        SteamTree.WriteLibraryList(_steam, _steam, library);

        var install = Locator().Detect();

        Assert.NotNull(install);
        Assert.Equal(game, install.RootPath);
        Assert.Equal(_saves, install.LocalAppDataPath);
        Assert.Equal("13311200", install.BuildId);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1795000000), install.LastUpdated);
    }

    [Fact]
    public void Finds_the_game_in_a_library_listed_in_the_old_flat_format()
    {
        var library = _temp.Folder("E", "Games", "Steam");
        var game = SteamTree.AddGame(library, buildId: "9000001");
        SteamTree.WriteOldLibraryList(_steam, library);

        var install = Locator().Detect();

        Assert.Equal(game, install?.RootPath);
        Assert.Equal("9000001", install?.BuildId);
    }

    [Fact]
    public void Finds_the_game_in_the_steam_folder_itself_when_there_is_no_library_list()
    {
        var game = SteamTree.AddGame(_steam);

        Assert.Equal(game, Locator().Detect()?.RootPath);
    }

    [Fact]
    public void Library_paths_with_backslashes_and_chinese_names_survive_the_round_trip()
    {
        // On Windows this is a nested folder, elsewhere one folder with a backslash in its name; either way the
        // text in the file has the backslash doubled and must come back as one.
        var library = _temp.Folder("盘", @"游戏库\Steam 库");
        var game = SteamTree.AddGame(library);
        SteamTree.WriteLibraryList(_steam, _steam, library);
        Assert.Contains(@"\\", File.ReadAllText(Path.Combine(_steam, "config", "libraryfolders.vdf")));

        Assert.Equal(game, Locator().Detect()?.RootPath);
    }

    [Fact]
    public void A_library_list_saved_in_the_system_code_page_is_still_understood()
    {
        var library = _temp.Folder("游戏");
        var game = SteamTree.AddGame(library);
        SteamTree.WriteLibraryList(_steam, _steam, library);
        var list = Path.Combine(_steam, "config", "libraryfolders.vdf");
        File.WriteAllBytes(list, CodePagesEncodingProvider.Instance.GetEncoding(936)!.GetBytes(File.ReadAllText(list)));
        _host.CodePage = 936;

        Assert.Equal(game, Locator().Detect()?.RootPath);
    }

    [Fact]
    public void A_game_that_is_listed_but_whose_folder_is_gone_is_skipped_for_the_next_library()
    {
        var first = _temp.Folder("D", "SteamLibrary");
        SteamTree.AddGame(first, buildId: "1", withFolder: false);
        var second = _temp.Folder("E", "SteamLibrary");
        var game = SteamTree.AddGame(second, buildId: "2");
        SteamTree.WriteLibraryList(_steam, _steam, first, second);

        var install = Locator().Detect();

        Assert.Equal(game, install?.RootPath);
        Assert.Equal("2", install?.BuildId);
    }

    [Fact]
    public void A_game_that_is_listed_but_whose_folder_is_gone_everywhere_is_not_installed()
    {
        SteamTree.AddGame(_steam, withFolder: false);

        // An empty folder of the right name is left behind when the files are deleted by hand.
        Directory.CreateDirectory(Path.Combine(_steam, "steamapps", "common", "Ready Or Not"));

        Assert.Null(Locator().Detect());
    }

    [Fact]
    public void Libraries_on_a_drive_that_is_not_connected_are_passed_over()
    {
        var present = _temp.Folder("E", "SteamLibrary");
        var game = SteamTree.AddGame(present);
        var unplugged = Path.Combine(_temp.Root, "no-such-drive", "SteamLibrary");
        SteamTree.WriteLibraryList(_steam, _steam, unplugged, @"Z:\ronmods-no-such-library", "not a path at all", string.Empty, present);

        Assert.Equal(game, Locator().Detect()?.RootPath);
    }

    [Fact]
    public void Nothing_is_found_and_nothing_fails_when_every_library_is_unreachable()
    {
        SteamTree.WriteLibraryList(_steam, Path.Combine(_temp.Root, "gone"), @"Q:\ronmods-no-such-library");
        SteamTree.WriteOldLibraryList(_steam, Path.Combine(_temp.Root, "also-gone"));

        Assert.Null(Locator().Detect());
    }

    [Fact]
    public void A_library_that_may_not_be_read_is_passed_over()
    {
        Assert.SkipUnless(TempFolder.CanLock, "需要能用权限位锁住文件夹的系统");
        var locked = _temp.Folder("D", "SteamLibrary");
        SteamTree.AddGame(locked);
        var open = _temp.Folder("E", "SteamLibrary");
        var game = SteamTree.AddGame(open);
        SteamTree.WriteLibraryList(_steam, _steam, locked, open);
        _temp.Lock(Path.Combine(locked, "steamapps"));

        Assert.Equal(game, Locator().Detect()?.RootPath);
    }

    [Fact]
    public void A_library_list_that_may_not_be_read_does_not_hide_the_game_in_the_steam_folder()
    {
        Assert.SkipUnless(TempFolder.CanLock, "需要能用权限位锁住文件夹的系统");
        var game = SteamTree.AddGame(_steam);
        SteamTree.WriteLibraryList(_steam, _steam);
        _temp.Lock(Path.Combine(_steam, "config", "libraryfolders.vdf"));

        Assert.Equal(game, Locator().Detect()?.RootPath);
    }

    [Fact]
    public void A_damaged_library_list_does_not_hide_the_game_in_the_steam_folder()
    {
        var game = SteamTree.AddGame(_steam);
        var list = Path.Combine(_steam, "config", "libraryfolders.vdf");
        Directory.CreateDirectory(Path.GetDirectoryName(list)!);
        File.WriteAllBytes(list, [0x00, 0xFF, 0x7B, 0x22, 0x00, 0x7D, 0x7D, 0xC3, 0x28]);

        Assert.Equal(game, Locator().Detect()?.RootPath);
    }

    [Fact]
    public void The_folder_name_comes_from_the_manifest()
    {
        var game = SteamTree.AddGame(_steam, installDir: "RoN 测试版", buildId: "77");

        // A folder with the usual name that is not the one Steam uses must not be picked.
        SteamTree.CreateGame(Path.Combine(_steam, "steamapps", "common", "Ready Or Not"));

        var install = Locator().Detect();

        Assert.Equal(game, install?.RootPath);
        Assert.Equal("77", install?.BuildId);
    }

    [Fact]
    public void An_unreadable_manifest_still_marks_the_game_as_installed_with_unknown_build()
    {
        var game = SteamTree.AddGame(_steam);
        File.WriteAllBytes(Path.Combine(_steam, "steamapps", SteamTree.ManifestName), [0x00, 0x01, 0x02, 0xFF, 0xFE]);

        var install = Locator().Detect();

        Assert.Equal(game, install?.RootPath);
        Assert.Null(install?.BuildId);
        Assert.Null(install?.LastUpdated);
    }

    [Theory]
    [InlineData("0", null)]
    [InlineData("", null)]
    [InlineData("  13311200 ", "13311200")]
    public void A_build_id_of_zero_or_nothing_counts_as_unknown(string written, string? expected)
    {
        SteamTree.AddGame(_steam, buildId: written);

        var install = Locator().Detect();

        Assert.NotNull(install);
        Assert.Equal(expected, install.BuildId);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("soon")]
    [InlineData("99999999999999999999")]
    [InlineData(null)]
    public void An_update_time_that_makes_no_sense_counts_as_unknown(string? written)
    {
        SteamTree.AddGame(_steam, lastUpdated: written);

        var install = Locator().Detect();

        Assert.NotNull(install);
        Assert.Null(install.LastUpdated);
    }

    [Fact]
    public void Without_a_manifest_a_leftover_game_folder_does_not_count_as_installed()
    {
        // Steam removes its own files on uninstall, but mods the player added stay behind in Paks.
        var leftovers = Path.Combine(_steam, "steamapps", "common", "Ready Or Not", "ReadyOrNot", "Content", "Paks", "~mods");
        TempFolder.Touch(leftovers, "old-mod_P.pak");

        Assert.Null(Locator().Detect());
    }

    [Fact]
    public void Falls_back_to_the_all_users_registry_entry_and_then_to_the_usual_folder()
    {
        var usual = _temp.Folder("PF86");
        var game = SteamTree.AddGame(Path.Combine(usual, "Steam"));
        var host = new FakeHost { Windows = true };
        host.SetRegistry(RegistryRoot.CurrentUser, SteamKey, "SteamPath", Path.Combine(_temp.Root, "moved-away"));
        var locator = new GameLocator(new FakePaths(_temp.Root, _saves), host);

        host.Variables["ProgramFiles(x86)"] = usual;
        Assert.Equal(game, locator.Detect()?.RootPath);

        host.Variables.Clear();
        Assert.Null(locator.Detect());

        host.SetRegistry(RegistryRoot.LocalMachine, SteamKeyAllUsers, "InstallPath", Path.Combine(usual, "Steam"));
        Assert.Equal(game, locator.Detect()?.RootPath);
    }

    [Fact]
    public void The_windows_uninstall_entry_finds_a_game_that_the_library_list_no_longer_mentions()
    {
        var forgotten = _temp.Folder("F", "SteamLibrary");
        var game = SteamTree.AddGame(forgotten, buildId: "5");
        _host.SetRegistry(RegistryRoot.LocalMachine, UninstallKey, "InstallLocation", game);

        var install = Locator().Detect();

        Assert.Equal(game, install?.RootPath);
        Assert.Equal("5", install?.BuildId);
    }

    [Fact]
    public void A_stale_uninstall_entry_without_a_manifest_is_not_trusted()
    {
        var leftovers = SteamTree.CreateGame(_temp.Folder("F", "SteamLibrary", "steamapps", "common", "Ready Or Not"));
        _host.SetRegistry(RegistryRoot.LocalMachine, UninstallKey, "InstallLocation", leftovers);

        Assert.Null(Locator().Detect());
    }

    [Fact]
    public void The_path_is_returned_as_it_is_spelled_on_disk()
    {
        var game = SteamTree.AddGame(_steam);
        var lower = _steam.ToLowerInvariant();
        Assert.SkipUnless(Directory.Exists(lower) && lower != _steam, "需要不区分大小写的文件系统");

        // The registry holds the Steam folder in lower case with forward slashes.
        _host.SetRegistry(RegistryRoot.CurrentUser, SteamKey, "SteamPath", lower.Replace(Path.DirectorySeparatorChar, '/'));

        Assert.Equal(game, Locator().Detect()?.RootPath);
    }

    [Fact]
    public void No_steam_at_all_means_no_game_and_no_error()
    {
        var locator = new GameLocator(new FakePaths(_temp.Root, _saves), new FakeHost { Windows = true });

        Assert.Null(locator.Detect());
    }

    [Fact]
    public void The_game_variable_wins_over_steam_and_steam_is_not_even_asked()
    {
        SteamTree.AddGame(_steam);
        var forced = SteamTree.CreateGame(_temp.Folder("sandbox", "Game"));
        _host.Variables[HostSystem.GameVariable] = forced + Path.DirectorySeparatorChar;

        var install = Locator().Detect();

        Assert.Equal(forced, install?.RootPath);
        Assert.Equal(_saves, install?.LocalAppDataPath);
        Assert.Null(install?.BuildId);
        Assert.Equal(0, _host.RegistryReads);
    }

    [Fact]
    public void The_game_variable_is_taken_as_given_even_for_an_empty_folder()
    {
        SteamTree.AddGame(_steam);
        var empty = _temp.Folder("sandbox", "empty");
        _host.Variables[HostSystem.GameVariable] = empty;

        Assert.Equal(empty, Locator().Detect()?.RootPath);
        Assert.Equal(0, _host.RegistryReads);
    }

    [Fact]
    public void The_game_variable_does_not_climb_to_a_game_folder_above_it()
    {
        var game = SteamTree.CreateGame(_temp.Folder("sandbox", "Game"));
        var inside = Path.Combine(game, "ReadyOrNot", "Content");
        _host.Variables[HostSystem.GameVariable] = inside;

        Assert.Equal(inside, Locator().Detect()?.RootPath);
    }

    [Fact]
    public void A_game_variable_that_points_nowhere_gives_no_game_rather_than_the_real_one()
    {
        SteamTree.AddGame(_steam);
        _host.Variables[HostSystem.GameVariable] = Path.Combine(_temp.Root, "not-created");

        Assert.Null(Locator().Detect());
        Assert.Equal(0, _host.RegistryReads);
    }

    [Fact]
    public void The_game_variable_is_honoured_when_set_after_the_locator_was_made_and_kept_when_cleared_later()
    {
        SteamTree.AddGame(_steam);
        var first = SteamTree.CreateGame(_temp.Folder("sandbox", "first"));
        var locator = Locator();

        _host.Variables[HostSystem.GameVariable] = first;
        Assert.Equal(first, locator.Detect()?.RootPath);

        var early = Locator();
        _host.Variables.Remove(HostSystem.GameVariable);
        Assert.Equal(first, early.Detect()?.RootPath);
        Assert.Equal(0, _host.RegistryReads);
    }

    [Fact]
    public void The_build_is_read_for_a_forced_folder_that_sits_in_a_steam_library()
    {
        var game = SteamTree.AddGame(_temp.Folder("sandbox", "Library"), buildId: "31");
        _host.Variables[HostSystem.GameVariable] = game;

        Assert.Equal("31", Locator().Detect()?.BuildId);
    }

    [Fact]
    public void Manifest_text_in_utf16_is_understood()
    {
        var game = SteamTree.AddGame(_steam, buildId: "64");
        var manifest = Path.Combine(_steam, "steamapps", SteamTree.ManifestName);
        File.WriteAllText(manifest, File.ReadAllText(manifest), Encoding.Unicode);

        var install = Locator().Detect();

        Assert.Equal(game, install?.RootPath);
        Assert.Equal("64", install?.BuildId);
    }

    [Fact]
    public void A_sandboxed_run_never_scans_steam_or_registry()
    {
        var game = SteamTree.AddGame(_steam);
        _host.SetRegistry(RegistryRoot.LocalMachine, UninstallKey, "InstallLocation", game);
        var sandbox = _temp.Folder("sandbox");
        var locator = new GameLocator(new FakePaths(Path.Combine(sandbox, "data"), Path.Combine(sandbox, "saves"), OnlyInside: sandbox), _host);

        Assert.Null(locator.Detect());
        Assert.Equal(0, _host.RegistryReads);
    }

    [Fact]
    public void A_sandboxed_run_refuses_a_game_variable_outside_its_folder_and_accepts_one_inside()
    {
        var outside = SteamTree.CreateGame(_temp.Folder("outside", "Game"));
        var sandbox = _temp.Folder("sandbox");
        var inside = SteamTree.CreateGame(Path.Combine(sandbox, "Game"));
        var paths = new FakePaths(Path.Combine(sandbox, "data"), Path.Combine(sandbox, "saves"), OnlyInside: sandbox);

        _host.Variables[HostSystem.GameVariable] = outside;
        var blocked = new GameLocator(paths, _host);
        Assert.Null(blocked.Detect());
        Assert.Null(blocked.FromFolder(outside));
        Assert.Equal(0, _host.RegistryReads);

        _host.Variables[HostSystem.GameVariable] = inside;
        var allowed = new GameLocator(paths, _host);
        Assert.Equal(inside, allowed.Detect()?.RootPath);
        Assert.Equal(inside, allowed.FromFolder(inside)?.RootPath);
        Assert.Equal(0, _host.RegistryReads);
    }
}
