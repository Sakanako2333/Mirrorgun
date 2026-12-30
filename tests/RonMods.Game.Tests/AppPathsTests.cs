namespace RonMods.Game.Tests;

public sealed class AppPathsTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly FakeHost _host = new();

    public AppPathsTests() => _host.LocalData = Path.Combine(_temp.Root, "Local");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Without_variables_the_folders_are_below_the_users_local_data_folder()
    {
        var paths = new AppPaths(_host);

        Assert.Equal(Path.Combine(_temp.Root, "Local", "Mirrorgun"), paths.DataRoot);
        Assert.Equal(Path.Combine(_temp.Root, "Local", "ReadyOrNot"), paths.GameLocalAppData);
        Assert.Equal(Path.Combine(_temp.Root, "Local", "Mirrorgun", "Library"), Path.GetFullPath(paths.DefaultLibraryRoot(null)));
    }

    /// <summary>Its files have the login to Nexus in them. Nobody who only tries something out has to look there.</summary>
    [Fact]
    public void The_folder_of_Vortex_is_not_looked_for_in_a_sandbox_or_a_test_run()
    {
        _host.Windows = true;
        _host.AppData = ["roaming", "programdata"];
        Assert.Equal([Path.Combine("roaming", "Vortex"), Path.Combine("programdata", "Vortex")], new AppPaths(_host).VortexFolders);
        foreach (var name in new[] { "RONMODS_SANDBOX", "RONMODS_DATA", "RONMODS_GAME", "RONMODS_LOCALAPPDATA" })
        {
            _host.Variables[name] = Path.GetTempPath();
            Assert.Empty(new AppPaths(_host).VortexFolders);
            _host.Variables.Remove(name);
        }
        _host.Variables["RONMODS_SANDBOX"] = Path.GetTempPath();
        _host.Variables["RONMODS_VORTEXDATA"] = Path.Combine(Path.GetTempPath(), "made up");
        Assert.Equal([Path.Combine(Path.GetTempPath(), "made up")], new AppPaths(_host).VortexFolders);
    }

    [Fact]
    public void Each_variable_replaces_its_folder()
    {
        _host.Variables[HostSystem.DataVariable] = Path.Combine(_temp.Root, "d");
        _host.Variables[HostSystem.LocalAppDataVariable] = Path.Combine(_temp.Root, "s");
        _host.Variables[HostSystem.LibraryVariable] = Path.Combine(_temp.Root, "l");

        var paths = new AppPaths(_host);

        Assert.Equal(Path.Combine(_temp.Root, "d"), paths.DataRoot);
        Assert.Equal(Path.Combine(_temp.Root, "s"), paths.GameLocalAppData);
        Assert.Equal(Path.Combine(_temp.Root, "l"), paths.DefaultLibraryRoot(null));
        Assert.Equal(Path.Combine(_temp.Root, "l"), paths.DefaultLibraryRoot("/Volumes/Games/Ready Or Not"));
    }

    [Fact]
    public void Variables_are_tidied_quotes_spaces_and_trailing_separators_removed()
    {
        var folder = Path.Combine(_temp.Root, "my data");
        _host.Variables[HostSystem.DataVariable] = $"  \"{folder}{Path.DirectorySeparatorChar}\" ";

        Assert.Equal(folder, new AppPaths(_host).DataRoot);
    }

    [Fact]
    public void A_program_in_a_synchronised_folder_is_told_and_one_beside_it_is_not()
    {
        _host.Variables["OneDrive"] = Path.Combine(_temp.Root, "OneDrive");
        _host.Variables[HostSystem.ProgramVariable] = Path.Combine(_temp.Root, "OneDrive", "Mirrorgun");
        Assert.Contains("自动同步", new AppPaths(_host).ProgramFolderProblem(null));

        _host.Variables[HostSystem.ProgramVariable] = Path.Combine(_temp.Root, "OneDrive-old", "Mirrorgun");
        Assert.Null(new AppPaths(_host).ProgramFolderProblem(null));
    }

    [Fact]
    public void An_empty_variable_counts_as_not_set()
    {
        _host.Variables[HostSystem.DataVariable] = "   ";
        _host.Variables[HostSystem.LocalAppDataVariable] = string.Empty;
        _host.Variables[HostSystem.LibraryVariable] = "\"\"";

        var paths = new AppPaths(_host);

        Assert.Equal(Path.Combine(_temp.Root, "Local", "Mirrorgun"), paths.DataRoot);
        Assert.Equal(Path.Combine(_temp.Root, "Local", "ReadyOrNot"), paths.GameLocalAppData);
        Assert.Equal(Path.Combine(_temp.Root, "Local", "Mirrorgun", "Library"), Path.GetFullPath(paths.DefaultLibraryRoot(null)));
    }

    [Fact]
    public void Variables_are_read_once_so_the_folders_cannot_move_while_the_program_runs()
    {
        _host.Variables[HostSystem.DataVariable] = Path.Combine(_temp.Root, "first");
        var paths = new AppPaths(_host);

        _host.Variables[HostSystem.DataVariable] = Path.Combine(_temp.Root, "second");

        Assert.Equal(Path.Combine(_temp.Root, "first"), paths.DataRoot);
    }

    [Fact]
    public void The_library_sits_beside_the_data_when_the_game_is_on_the_same_volume()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "用的是 Unix 写法的路径；Windows 的规则见 VolumesTests");
        _host.LocalData = "/Users/someone/Library/Application Support";
        _host.Mounts.AddRange(["/System/Volumes/Data", "/Volumes/Games"]);

        var paths = new AppPaths(_host);

        Assert.Equal("/Users/someone/Library/Application Support/Mirrorgun/Library", paths.DefaultLibraryRoot("/Users/someone/Games/Ready Or Not"));
    }

    [Fact]
    public void The_library_goes_to_the_games_volume_when_that_is_a_different_one()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "用的是 Unix 写法的路径；Windows 的规则见 VolumesTests");
        _host.LocalData = "/Users/someone/Library/Application Support";
        _host.Mounts.AddRange(["/System/Volumes/Data", "/Volumes/Games", "/Volumes/Games 2"]);

        var paths = new AppPaths(_host);

        Assert.Equal("/Volumes/Games/Mirrorgun/Library", paths.DefaultLibraryRoot("/Volumes/Games/SteamLibrary/steamapps/common/Ready Or Not"));
        Assert.Equal("/Volumes/Games 2/Mirrorgun/Library", paths.DefaultLibraryRoot("/Volumes/Games 2/Ready Or Not"));
    }

    [Fact]
    public void A_redirected_data_folder_keeps_the_library_inside_it_whatever_volume_the_game_is_on()
    {
        // Otherwise a test run with only RONMODS_DATA set would create a folder at the top of the game's drive.
        var data = Path.Combine(_temp.Root, "data");
        _host.Variables[HostSystem.DataVariable] = data;
        _host.Mounts.Add("/Volumes/Games");

        Assert.Equal(Path.Combine(data, "Library"), new AppPaths(_host).DefaultLibraryRoot("/Volumes/Games/Ready Or Not"));
    }

    [Fact]
    public void A_system_that_cannot_name_the_local_data_folder_still_gets_usable_folders()
    {
        _host.LocalData = string.Empty;
        _host.Profile = Path.Combine(_temp.Root, "home");
        Assert.Equal(Path.Combine(_temp.Root, "home", ".local", "share", "Mirrorgun"), new AppPaths(_host).DataRoot);

        _host.Windows = true;
        Assert.Equal(Path.Combine(_temp.Root, "home", "AppData", "Local", "ReadyOrNot"), new AppPaths(_host).GameLocalAppData);

        _host.Variables["LOCALAPPDATA"] = Path.Combine(_temp.Root, "from-variable");
        Assert.Equal(Path.Combine(_temp.Root, "from-variable", "Mirrorgun"), new AppPaths(_host).DataRoot);

        var lost = new FakeHost();
        Assert.True(Path.IsPathFullyQualified(new AppPaths(lost).DataRoot));
        Assert.EndsWith("Mirrorgun", new AppPaths(lost).DataRoot);
    }
}

public class VolumesTests
{
    private const string Data = @"C:\Users\Player\AppData\Local\Mirrorgun";

    [Theory]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common\Ready Or Not", @"C:\")]
    [InlineData(@"d:\SteamLibrary", @"D:\")]
    [InlineData("e:/games/steam", @"E:\")]
    [InlineData(@"\\?\F:\Very\Long\Path", @"F:\")]
    [InlineData(@"\\nas\games\SteamLibrary", @"\\nas\games\")]
    [InlineData(@"\\nas\games", @"\\nas\games\")]
    [InlineData(@"\\?\UNC\nas\games\SteamLibrary", @"\\nas\games\")]
    [InlineData(@"\\nas", null)]
    [InlineData(@"SteamLibrary\steamapps", null)]
    [InlineData(@"\Games", null)]
    [InlineData("/Volumes/Games", null)]
    [InlineData("", null)]
    public void Windows_volume_of_a_path(string path, string? expected) => Assert.Equal(expected, Volumes.WindowsRoot(path));

    [Theory]
    [InlineData(@"C:\Games\Ready Or Not", @"c:\users\player", true)]
    [InlineData(@"C:\Games\Ready Or Not", @"D:\Mirrorgun\Library", false)]
    [InlineData(@"\\NAS\Games\Ready Or Not", @"\\nas\games\Mirrorgun", true)]
    [InlineData(@"\\nas\games\Ready Or Not", @"\\nas\other\Mirrorgun", false)]
    [InlineData(@"\\nas\games\Ready Or Not", @"C:\Mirrorgun", false)]
    [InlineData(@"relative\folder", @"D:\Mirrorgun", true)]
    public void Windows_folders_share_a_volume_only_with_the_same_drive_or_share(string first, string second, bool same) =>
        Assert.Equal(same, Volumes.Same(first, second, windows: true, []));

    [Theory]
    [InlineData("/Users/me/Games", "/")]
    [InlineData("/Volumes/Games/SteamLibrary", "/Volumes/Games")]
    [InlineData("/Volumes/Games", "/Volumes/Games")]
    [InlineData("/Volumes/Games 2/SteamLibrary", "/Volumes/Games 2")]
    [InlineData("/Volumes/GamesAndMore/x", "/")]
    [InlineData("/Volumes/Games/Inner/Deep/x", "/Volumes/Games/Inner")]
    [InlineData("relative/folder", "/")]
    public void Unix_volume_is_the_longest_mount_point_that_contains_the_path(string path, string expected) =>
        Assert.Equal(expected, Volumes.UnixRoot(path, ["/", "/Volumes/Games", "/Volumes/Games 2/", "/Volumes/Games/Inner", "/dev"]));

    [Fact]
    public void Unix_folders_count_as_one_volume_when_the_mount_points_are_unknown()
    {
        Assert.True(Volumes.Same("/Volumes/Games/x", "/Users/me", windows: false, []));
        Assert.False(Volumes.Same("/Volumes/Games/x", "/Users/me", windows: false, ["/", "/Volumes/Games"]));
    }

    [Theory]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common\Ready Or Not", Data + @"\Library")]
    [InlineData(@"c:\games\Ready Or Not", Data + @"\Library")]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Ready Or Not", @"D:\Mirrorgun\Library")]
    [InlineData(@"e:\SteamLibrary\steamapps\common\Ready Or Not", @"E:\Mirrorgun\Library")]
    [InlineData("D:/SteamLibrary/steamapps/common/Ready Or Not", @"D:\Mirrorgun\Library")]
    [InlineData(@"\\nas\games\steamapps\common\Ready Or Not", @"\\nas\games\Mirrorgun\Library")]
    [InlineData(@"steamapps\common\Ready Or Not", Data + @"\Library")]
    [InlineData("", Data + @"\Library")]
    [InlineData(null, Data + @"\Library")]
    public void Windows_library_rule(string? gameRoot, string expected) =>
        Assert.Equal(expected, Volumes.DefaultLibraryRoot(Data, gameRoot, windows: true, []));

    [Fact]
    public void Windows_library_rule_follows_the_data_folder_when_the_profile_is_not_on_drive_c()
    {
        // Hard links need the library on the game's drive; a profile moved to D: must not put it there for a game on C:.
        const string movedProfile = @"D:\Users\Player\AppData\Local\Mirrorgun";

        Assert.Equal(@"C:\Mirrorgun\Library", Volumes.DefaultLibraryRoot(movedProfile, @"C:\Games\Ready Or Not", windows: true, []));
        Assert.Equal(movedProfile + @"\Library", Volumes.DefaultLibraryRoot(movedProfile, @"D:\Games\Ready Or Not", windows: true, []));
    }
}
