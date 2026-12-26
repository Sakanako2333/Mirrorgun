using System.ComponentModel;

namespace RonMods.Game.Tests;

public class GameLocatorRunTests
{
    private readonly FakeHost _host = new() { Windows = true };

    private GameLocator Locator() => new(new FakePaths("data", "saves"), _host);

    [Theory]
    [InlineData("ReadyOrNot")]
    [InlineData("ReadyOrNot-Win64-Shipping")]
    [InlineData("ReadyOrNotSteam-Win64-Shipping")]
    [InlineData("readyornot-win64-shipping")]
    [InlineData("ReadyOrNot-WinGDK-Shipping")]
    public void The_game_counts_as_running_under_any_of_its_executable_names(string processName)
    {
        _host.Processes.AddRange(["explorer", "steam", processName, "steamwebhelper"]);

        Assert.True(Locator().IsGameRunning());
    }

    [Fact]
    public void Other_programs_do_not_count_as_the_game()
    {
        _host.Processes.AddRange(["steam", "ReadyOrModManager", "NotReadyOrNot", "Ready Or Not", "RonMods.App", "Ready"]);

        Assert.False(Locator().IsGameRunning());
    }

    [Fact]
    public void No_processes_at_all_means_not_running()
    {
        Assert.False(Locator().IsGameRunning());
    }

    [Fact]
    public void Launch_opens_the_steam_link_for_the_game()
    {
        Locator().Launch();

        Assert.Equal(["steam://rungameid/1144200"], _host.Started);
    }

    [Fact]
    public void Launch_starts_nothing_off_windows_and_says_so()
    {
        _host.Windows = false;

        var error = Assert.Throws<InvalidOperationException>(() => Locator().Launch());

        Assert.Empty(_host.Started);
        Assert.Contains("Windows", error.Message);
    }

    [Theory]
    [InlineData(HostSystem.GameVariable)]
    [InlineData(HostSystem.LocalAppDataVariable)]
    public void Launch_starts_nothing_while_the_game_folders_are_redirected(string variable)
    {
        // Steam would start its own copy, not the folder the test or developer is working in.
        _host.Variables[variable] = Path.GetTempPath();

        var error = Assert.Throws<InvalidOperationException>(() => Locator().Launch());

        Assert.Empty(_host.Started);
        Assert.Contains(variable, error.Message);
    }

    [Fact]
    public void Redirecting_only_the_data_or_library_folder_does_not_block_launching()
    {
        _host.Variables[HostSystem.DataVariable] = Path.GetTempPath();
        _host.Variables[HostSystem.LibraryVariable] = Path.GetTempPath();

        Locator().Launch();

        Assert.Single(_host.Started);
    }

    [Fact]
    public void A_shell_that_cannot_open_steam_links_becomes_a_readable_error()
    {
        _host.StartFailure = new Win32Exception(1155);

        var error = Assert.Throws<InvalidOperationException>(() => Locator().Launch());

        Assert.Same(_host.StartFailure, error.InnerException);
        Assert.Contains("Steam", error.Message);
        Assert.DoesNotContain("!", error.Message);
        Assert.DoesNotContain("！", error.Message);
    }

    [Fact]
    public void A_replaced_opener_receives_the_link_and_the_built_in_one_is_not_used()
    {
        _host.Windows = false;
        var opened = new List<string>();

        new GameLocator(new FakePaths("data", "saves"), _host) { ShellOpen = opened.Add }.Launch();

        Assert.Equal(["steam://rungameid/1144200"], opened);
        Assert.Empty(_host.Started);
    }

    [Fact]
    public void Verifying_opens_the_steam_link_for_the_game_and_can_be_replaced()
    {
        Locator().VerifyFiles();
        Assert.Equal(["steam://validate/1144200"], _host.Started);

        var opened = new List<string>();
        new GameLocator(new FakePaths("data", "saves"), _host) { ShellOpen = opened.Add }.VerifyFiles();
        Assert.Equal(["steam://validate/1144200"], opened);
        Assert.Single(_host.Started);
    }

    [Theory]
    [InlineData(HostSystem.GameVariable)]
    [InlineData(HostSystem.LocalAppDataVariable)]
    public void Verifying_is_refused_while_the_game_folders_are_redirected(string variable)
    {
        _host.Variables[variable] = Path.GetTempPath();

        var error = Assert.Throws<InvalidOperationException>(() => Locator().VerifyFiles());

        Assert.Empty(_host.Started);
        Assert.Contains("验证游戏文件", error.Message);
        Assert.Contains(variable, error.Message);
    }
}
