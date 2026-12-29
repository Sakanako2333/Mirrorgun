using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

/// <summary>"不再提示" across restarts: each view model here is one run of the program on the same settings.</summary>
public class DismissedNoticeTests
{
    private readonly FakeShell _shell = new();
    private readonly HookedManager _manager = new();
    private EnvironmentFinding[] _findings = [];
    private string _build = "101";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EnvironmentFinding Changed(params string[] files) => new(EnvironmentFindingKind.GameFilesModified, IssueSeverity.Warning, "被改过", files);
    private static EnvironmentFinding Updated(string message) => new(EnvironmentFindingKind.GameUpdated, IssueSeverity.Warning, message, []);

    private async Task<MainViewModel> RunAsync()
    {
        _manager.Adjust = s => s with { Game = s.Game! with { BuildId = _build }, Settings = s.Settings with { LastDeployedBuildId = "100" }, Notices = [], Environment = s.Environment with { Findings = _findings } };
        var model = new MainViewModel(_manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        return model;
    }

    /// <summary>Closing waits for what is still being saved.</summary>
    private async Task CloseAsync(MainViewModel model)
    {
        _shell.Choice = false;
        Assert.True(await model.PrepareCloseAsync());
        model.Dispose();
    }

    private async Task DismissAsync(string part)
    {
        var model = await RunAsync();
        Find(model, part)!.DismissCommand.Execute(null);
        Assert.Null(Find(model, part));
        await CloseAsync(model);
    }

    private static NoticeViewModel? Find(MainViewModel model, string part) => model.Notices.FirstOrDefault(n => n.Text.Contains(part));
    private int Remembered => _manager.State!.Settings.DismissedNotices?.Count ?? 0;

    [Fact]
    public Task It_stays_away_after_a_restart_until_the_situation_changes() => Headless.Run(async () =>
    {
        _findings = [Changed("a.bank")];
        await DismissAsync("被改过");
        Assert.Equal(1, Remembered);
        using (var model = await RunAsync()) Assert.Null(Find(model, "被改过"));

        // Another file as well: that is something else.
        _findings = [Changed("a.bank", "b.bank")];
        await DismissAsync("被改过");
        // The name of the old one is of no use any more.
        Assert.Equal(1, Remembered);
        using (var model = await RunAsync()) Assert.Null(Find(model, "被改过"));
    });

    [Fact]
    public Task What_was_settled_is_news_when_it_happens_again() => Headless.Run(async () =>
    {
        _findings = [Changed("a.bank")];
        await DismissAsync("被改过");
        _findings = [];
        await CloseAsync(await RunAsync());
        Assert.Equal(0, Remembered);
        _findings = [Changed("a.bank")];
        using (var model = await RunAsync()) Assert.NotNull(Find(model, "被改过"));
    });

    [Fact]
    public Task A_game_update_that_was_dismissed_comes_back_only_with_the_next_one() => Headless.Run(async () =>
    {
        _findings = [Updated("游戏更新过了。")];
        await DismissAsync("游戏更新过了");
        // The same in another language.
        _findings = [Updated("The game was updated.")];
        using (var model = await RunAsync()) Assert.Null(Find(model, "updated"));
        _build = "102";
        using (var model = await RunAsync()) Assert.NotNull(Find(model, "updated"));
    });

    [Fact]
    public Task Nothing_is_forgotten_while_the_game_folder_cannot_be_read() => Headless.Run(async () =>
    {
        _findings = [Changed("a.bank")];
        await DismissAsync("被改过");
        using (var model = await RunAsync())
        {
            var adjust = _manager.Adjust;
            _manager.Adjust = s => adjust(s) with { Game = null, UnreachableGameFolder = "E:", Environment = s.Environment with { Findings = [] } };
            await _manager.RefreshAsync(Ct);
            await model.RefreshCommand.ExecuteAsync(null);
            Assert.Null(model.State!.Game);
            await CloseAsync(model);
        }
        Assert.Equal(1, Remembered);
        using (var model = await RunAsync()) Assert.Null(Find(model, "被改过"));
    });

    [Fact]
    public Task Another_changed_mod_file_is_told_although_the_first_was_dismissed() => Headless.Run(async () =>
    {
        var drifted = new List<DriftedFile> { Drift("a.pak") };
        using var model = await RunAsync();
        var adjust = _manager.Adjust;
        _manager.Adjust = s => adjust(s) with { Preview = s.Preview with { Drifted = [.. drifted] } };
        await model.RefreshCommand.ExecuteAsync(null);
        Find(model, "有 1 个已经装进游戏的文件被改动或删除了")!.DismissCommand.Execute(null);
        Assert.Null(Find(model, "已经装进游戏的文件"));
        drifted.Add(Drift("b.pak"));
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.NotNull(Find(model, "有 2 个已经装进游戏的文件被改动或删除了"));

        static DriftedFile Drift(string name) => new(InstallTarget.Create(TargetRoot.Game, GameFolders.ManagedPaks + "/" + name), DriftKind.Missing, "M");
    });
}
