using RonMods.Contracts;

namespace RonMods.Game.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection
{
    public const string Name = "process environment";
}

/// <summary>
/// The public constructors with the real process environment. Every other test in this project uses a made-up
/// machine, so these are the only ones that change something shared and have to run alone.
/// </summary>
[Collection(ProcessEnvironmentCollection.Name)]
public sealed class RealEnvironmentTests : IDisposable
{
    private static readonly string[] Variables = ["RONMODS_DATA", "RONMODS_LIBRARY", "RONMODS_GAME", "RONMODS_LOCALAPPDATA"];

    private readonly Dictionary<string, string?> _original = Variables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
    private readonly TempFolder _temp = new();

    public RealEnvironmentTests()
    {
        foreach (var name in Variables) Environment.SetEnvironmentVariable(name, null);
    }

    public void Dispose()
    {
        foreach (var (name, value) in _original) Environment.SetEnvironmentVariable(name, value);
        _temp.Dispose();
    }

    [Fact]
    public void The_four_variables_redirect_everything()
    {
        var data = _temp.Folder("data");
        var library = _temp.Folder("library");
        var saves = _temp.Folder("saves");
        var game = SteamTree.CreateGame(_temp.Folder("game"));
        TempFolder.Touch(game, "ReadyOrNot", "Content", "Paks", "~mods", "manual_P.pak");
        Environment.SetEnvironmentVariable("RONMODS_DATA", data);
        Environment.SetEnvironmentVariable("RONMODS_LIBRARY", library);
        Environment.SetEnvironmentVariable("RONMODS_LOCALAPPDATA", saves);
        Environment.SetEnvironmentVariable("RONMODS_GAME", game);

        var paths = new AppPaths();
        var locator = new GameLocator(paths);
        var install = locator.Detect();

        Assert.Equal(data, paths.DataRoot);
        Assert.Equal(saves, paths.GameLocalAppData);
        Assert.Equal(library, paths.DefaultLibraryRoot(game));
        Assert.NotNull(install);
        Assert.Equal(game, install.RootPath);
        Assert.Equal(saves, install.LocalAppDataPath);

        var report = new EnvironmentInspector().Inspect(install, library, new AppSettings(), new HashSet<InstallTarget>());
        Assert.Equal(["ReadyOrNot/Content/Paks/~mods/manual_P.pak"], report.ForeignPaks);

        // Starting the game is refused here, so nothing can be launched by accident from a test or a development run.
        Assert.Throws<InvalidOperationException>(locator.Launch);
    }

    [Fact]
    public void Off_windows_without_variables_the_folders_are_usable_and_no_game_is_found()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "在 Windows 上这会读取真实的注册表和 Steam 目录");

        var paths = new AppPaths();
        var locator = new GameLocator(paths);

        Assert.True(Path.IsPathFullyQualified(paths.DataRoot));
        Assert.Equal("Mirrorgun", Path.GetFileName(paths.DataRoot));
        Assert.Equal("ReadyOrNot", Path.GetFileName(paths.GameLocalAppData));
        Assert.Equal(Path.GetDirectoryName(paths.DataRoot), Path.GetDirectoryName(paths.GameLocalAppData));
        Assert.Equal(Path.Combine(paths.DataRoot, "Library"), paths.DefaultLibraryRoot(null));
        Assert.Null(locator.Detect());
        Assert.False(locator.IsGameRunning());
        Assert.Throws<InvalidOperationException>(locator.Launch);
    }
}
