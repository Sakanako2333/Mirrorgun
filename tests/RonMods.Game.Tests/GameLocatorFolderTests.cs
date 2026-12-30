namespace RonMods.Game.Tests;

public sealed class GameLocatorFolderTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _saves;
    private readonly string _library;
    private readonly string _game;
    private readonly GameLocator _locator;

    public GameLocatorFolderTests()
    {
        _saves = Path.Combine(_temp.Root, "AppData", "Local", "ReadyOrNot");
        _library = _temp.Folder("D", "SteamLibrary");
        _game = SteamTree.AddGame(_library, buildId: "13311200", lastUpdated: "1795000000");
        Directory.CreateDirectory(Path.Combine(_game, "ReadyOrNot", "Content", "Paks", "~mods", "0001-Some Mod"));

        // No registry, no variables: picking a folder by hand must not depend on Steam being found.
        _locator = new GameLocator(new FakePaths(Path.Combine(_temp.Root, "data"), _saves), new FakeHost { Windows = true });
    }

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("")]
    [InlineData("ReadyOrNot")]
    [InlineData("ReadyOrNot/Content")]
    [InlineData("ReadyOrNot/Content/Paks")]
    [InlineData("ReadyOrNot/Content/Paks/~mods/0001-Some Mod")]
    [InlineData("ReadyOrNot/Binaries/Win64")]
    [InlineData("Engine/Binaries")]
    public void The_game_folder_and_every_folder_inside_it_lead_to_the_game_folder(string inside)
    {
        var picked = inside.Length == 0 ? _game : Path.Combine(_game, inside.Replace('/', Path.DirectorySeparatorChar));

        var install = _locator.FromFolder(picked);

        Assert.NotNull(install);
        Assert.Equal(_game, install.RootPath);
        Assert.Equal(_saves, install.LocalAppDataPath);
        Assert.Equal("13311200", install.BuildId);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1795000000), install.LastUpdated);
    }

    [Fact]
    public void A_trailing_separator_makes_no_difference()
    {
        Assert.Equal(_game, _locator.FromFolder(_game + Path.DirectorySeparatorChar)?.RootPath);
        Assert.Equal(_game, _locator.FromFolder(Path.Combine(_game, "ReadyOrNot") + Path.DirectorySeparatorChar)?.RootPath);
    }

    [Fact]
    public void Folders_above_the_game_are_rejected()
    {
        Assert.Null(_locator.FromFolder(Path.Combine(_library, "steamapps", "common")));
        Assert.Null(_locator.FromFolder(Path.Combine(_library, "steamapps")));
        Assert.Null(_locator.FromFolder(_library));
        Assert.Null(_locator.FromFolder(_temp.Root));
    }

    [Fact]
    public void Other_folders_are_rejected()
    {
        var otherGame = _temp.Folder("D", "SteamLibrary", "steamapps", "common", "Other Game");
        Directory.CreateDirectory(Path.Combine(otherGame, "OtherGame", "Content", "Paks"));
        var lookalike = _temp.Folder("Downloads", "ReadyOrNot");
        Directory.CreateDirectory(Path.Combine(lookalike, "Content"));

        Assert.Null(_locator.FromFolder(otherGame));
        Assert.Null(_locator.FromFolder(Path.Combine(otherGame, "OtherGame", "Content", "Paks")));
        Assert.Null(_locator.FromFolder(lookalike));
        Assert.Null(_locator.FromFolder(Path.Combine(lookalike, "Content")));
    }

    [Fact]
    public void An_unpacked_mod_or_the_leftovers_of_an_uninstalled_game_are_not_the_game()
    {
        var unpacked = _temp.Folder("Downloads", "Some Mod");
        TempFolder.Touch(unpacked, "ReadyOrNot", "Content", "Paks", "pakchunk99-Mods_X_P.pak");
        TempFolder.Touch(unpacked, "ReadyOrNot", "Binaries", "Win64", "dwmapi.dll");
        var leftovers = _temp.Folder("E", "steamapps", "common", "Ready Or Not");
        TempFolder.Touch(leftovers, "ReadyOrNot", "Content", "Paks", "~mods", "old_P.pak");

        Assert.Null(_locator.FromFolder(unpacked));
        Assert.Null(_locator.FromFolder(Path.Combine(unpacked, "ReadyOrNot", "Content", "Paks")));
        Assert.Null(_locator.FromFolder(leftovers));
    }

    [Fact]
    public void A_mod_unpacked_inside_the_game_folder_leads_to_the_game_around_it()
    {
        var unpacked = Path.Combine(_game, "Some Mod");
        TempFolder.Touch(unpacked, "ReadyOrNot", "Content", "Paks", "x_P.pak");

        Assert.Equal(_game, _locator.FromFolder(unpacked)?.RootPath);
    }

    [Theory]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk0-Windows.pak")]
    [InlineData("ReadyOrNot.exe")]
    [InlineData("ReadyOrNot/Binaries/Win64/ReadyOrNot-Win64-Shipping.exe")]
    public void One_file_of_the_game_itself_is_enough_outside_steam(string file)
    {
        var copy = _temp.Folder("Games", "copy");
        Directory.CreateDirectory(Path.Combine(copy, "ReadyOrNot", "Content", "Paks"));
        TempFolder.Touch(copy, file.Split('/'));

        Assert.Equal(copy, _locator.FromFolder(copy)?.RootPath);
    }

    [Fact]
    public void A_build_to_try_things_with_takes_no_game_outside_its_folder()
    {
        var sandbox = _temp.Folder("sandbox");
        var fake = SteamTree.AddGame(_temp.Folder("sandbox", "SteamLibrary"), buildId: "1", lastUpdated: "1795000000");
        var host = new FakeHost { Windows = true };
        host.Variables[HostSystem.GameVariable] = fake;
        host.Variables[HostSystem.SandboxVariable] = sandbox;
        var locator = new GameLocator(new AppPaths(host), host);

        Assert.Equal(fake, locator.FromFolder(fake)?.RootPath);
        Assert.Equal(fake, locator.Detect()?.RootPath);
        // Not found by going up either: the folder around the sandbox may be a game.
        SteamTree.AddGame(_temp.Folder("outer"), buildId: "2", lastUpdated: "1795000000");
        var outer = Path.Combine(_temp.Root, "outer", "steamapps", "common", "Ready Or Not");
        var within = new FakeHost { Windows = true };
        within.Variables[HostSystem.SandboxVariable] = _temp.Folder("outer", "steamapps", "common", "Ready Or Not", "try");
        Assert.Null(new GameLocator(new AppPaths(within), within).FromFolder(Path.Combine(outer, "try")));
        // The player picks it, or the settings name it.
        Assert.Null(locator.FromFolder(_game));
        Assert.Null(locator.FromFolder(Path.Combine(_game, "ReadyOrNot")));
        // Every other program takes what the player picks.
        host.Variables.Remove(HostSystem.SandboxVariable);
        Assert.Equal(_game, new GameLocator(new AppPaths(host), host).FromFolder(_game)?.RootPath);
    }

    [Fact]
    public void The_folder_named_by_the_game_variable_is_accepted_when_it_is_given_back()
    {
        var sandbox = _temp.Folder("sandbox", "empty");
        var inside = _temp.Folder("sandbox", "empty", "sub");
        var host = new FakeHost { Windows = true };
        host.Variables[HostSystem.GameVariable] = sandbox;
        var locator = new GameLocator(new FakePaths(_temp.Root, _saves), host);

        Assert.Equal(sandbox, locator.FromFolder(sandbox)?.RootPath);
        Assert.Equal(sandbox, locator.FromFolder(inside)?.RootPath);
        Assert.Null(locator.FromFolder(_temp.Folder("sandbox", "empty2")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ReadyOrNot")]
    [InlineData("./Ready Or Not")]
    [InlineData("bad\0name")]
    public void Text_that_is_not_an_absolute_folder_is_rejected_without_an_error(string picked) =>
        Assert.Null(_locator.FromFolder(picked));

    [Fact]
    public void Things_that_are_not_existing_folders_are_rejected()
    {
        Assert.Null(_locator.FromFolder(null!));
        Assert.Null(_locator.FromFolder(Path.Combine(_game, "ReadyOrNot.exe")));
        Assert.Null(_locator.FromFolder(Path.Combine(_game, "no-such-folder")));
        Assert.Null(_locator.FromFolder(Path.Combine(_temp.Root, "nowhere", "Ready Or Not")));
    }

    [Fact]
    public void A_game_folder_outside_any_steam_library_is_accepted_with_unknown_build()
    {
        var copy = SteamTree.CreateGame(_temp.Folder("Games", "RoN 备份"));

        var install = _locator.FromFolder(Path.Combine(copy, "ReadyOrNot", "Content", "Paks"));

        Assert.Equal(copy, install?.RootPath);
        Assert.Null(install?.BuildId);
        Assert.Null(install?.LastUpdated);
    }

    [Fact]
    public void A_copy_beside_the_steam_folder_does_not_borrow_the_build_of_the_real_one()
    {
        var copy = SteamTree.CreateGame(Path.Combine(_library, "steamapps", "common", "Ready Or Not - 副本"));

        var install = _locator.FromFolder(copy);

        Assert.Equal(copy, install?.RootPath);
        Assert.Null(install?.BuildId);
    }

    [Fact]
    public void A_folder_with_chinese_characters_and_spaces_works()
    {
        var library = _temp.Folder("游戏盘", "我的 Steam 库");
        var game = SteamTree.AddGame(library, buildId: "8");

        var install = _locator.FromFolder(Path.Combine(game, "ReadyOrNot", "Content"));

        Assert.Equal(game, install?.RootPath);
        Assert.Equal("8", install?.BuildId);
    }

    [Fact]
    public void A_folder_that_may_not_be_read_is_rejected_without_an_error()
    {
        Assert.SkipUnless(TempFolder.CanLock, "需要能用权限位锁住文件夹的系统");
        var game = SteamTree.CreateGame(_temp.Folder("Locked", "Ready Or Not"));
        _temp.Lock(Path.Combine(game, "ReadyOrNot"));

        Assert.Null(_locator.FromFolder(game));
        Assert.Null(_locator.FromFolder(Path.Combine(game, "ReadyOrNot", "Content", "Paks")));
    }

    [Fact]
    public void A_manifest_that_may_not_be_read_only_costs_the_build_number()
    {
        Assert.SkipUnless(TempFolder.CanLock, "需要能用权限位锁住文件夹的系统");
        _temp.Lock(Path.Combine(_library, "steamapps", SteamTree.ManifestName));

        var install = _locator.FromFolder(_game);

        Assert.Equal(_game, install?.RootPath);
        Assert.Null(install?.BuildId);
    }

    [Fact]
    public void The_path_is_returned_as_it_is_spelled_on_disk()
    {
        var upper = _game.ToUpperInvariant();
        Assert.SkipUnless(Directory.Exists(upper) && upper != _game, "需要不区分大小写的文件系统");

        Assert.Equal(_game, _locator.FromFolder(upper)?.RootPath);
    }
}
