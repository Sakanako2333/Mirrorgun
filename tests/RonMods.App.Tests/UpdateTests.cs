using Avalonia.Controls;
using Avalonia.VisualTree;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

public class UpdateTests
{
    private readonly FakeShell _shell = new();

    internal sealed class FakeUpdates : IProgramUpdates
    {
        public string CurrentVersion => "0.6.0";
        public ProgramRelease? Ready { get; set; }
        public ProgramRelease? Available { get; set; }
        public ProgramRelease? JustInstalled { get; init; }
        public string? TakenBack { get; init; }
        public string? CannotReplace { get; set; }
        public bool IsCheckDue { get; set; } = true;
        public bool InstallAfterExit { get; set; }
        public Func<ProgramRelease?> Found { get; set; } = () => null;
        public int Checks { get; private set; }
        public int Downloads { get; private set; }
        public Exception? DownloadFailure { get; set; }
        public Task<ProgramRelease?> CheckAsync(CancellationToken ct) { Checks++; return Task.FromResult(Available = Found()); }
        public Task<ProgramRelease> DownloadAsync(IProgress<OperationProgress>? progress, CancellationToken ct)
        {
            Downloads++;
            return DownloadFailure is null ? Task.FromResult(Ready = Available!) : Task.FromException<ProgramRelease>(DownloadFailure);
        }
        public bool IsPackage(string path) => path.Contains("Mirrorgun");
        public Task<ProgramRelease?> TakePackageAsync(string path, CancellationToken ct) => Task.FromResult(Ready = Found());
    }

    private async Task<(MainViewModel Model, HookedManager Manager, List<string> Restarts)> StartAsync(FakeUpdates updates, Func<ManagerState, ManagerState>? adjust = null)
    {
        var manager = new HookedManager { Adjust = adjust ?? (s => s) };
        var restarts = new List<string>();
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false) { Updates = updates };
        model.RestartRequested += () => restarts.Add("restart");
        await model.StartAsync();
        await model.AutoCheck;
        await model.ProgramCheck;
        return (model, manager, restarts);
    }

    [Fact]
    public Task A_new_version_is_told_quietly_and_fetched_only_after_a_yes() => Headless.Run(async () =>
    {
        var updates = new FakeUpdates { Found = () => new ProgramRelease("0.6.1", "修了几个问题") };
        var (model, _, restarts) = await StartAsync(updates);
        Assert.Empty(_shell.Confirms);
        Assert.Equal(("有新版 0.6.1", "修了几个问题", "更新到 0.6.1"), (model.UpdateBanner!.Title, model.UpdateBanner.Notes, model.UpdateBanner.Button));
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("0.6.1"));
        _shell.Confirm = false;
        await model.InstallUpdateCommand.ExecuteAsync(null);
        Assert.Contains("修了几个问题", Assert.Single(_shell.Confirms));
        Assert.Equal((1, 0, false), (updates.Checks, updates.Downloads, updates.InstallAfterExit));

        _shell.Confirm = true;
        updates.DownloadFailure = new ManagerException("下载到一半断开了。");
        await model.InstallUpdateCommand.ExecuteAsync(null);
        Assert.Contains("断开", Assert.Single(_shell.Errors).Message);
        Assert.False(updates.InstallAfterExit);
        Assert.Empty(restarts);

        updates.DownloadFailure = null;
        await model.InstallUpdateCommand.ExecuteAsync(null);
        Assert.True(updates.InstallAfterExit);
        Assert.Single(restarts);
    });

    [Fact]
    public Task A_version_that_another_window_tried_in_vain_goes_with_the_click() => Headless.Run(async () =>
    {
        var updates = new FakeUpdates { Ready = new ProgramRelease("0.6.1", "") };
        var (model, _, restarts) = await StartAsync(updates);
        Assert.Equal("重启并更新", model.UpdateBanner!.Button);
        updates.Ready = null;
        model.RestartForUpdateCommand.Execute(null);
        Assert.Null(model.UpdateBanner);
        Assert.Empty(restarts);
    });

    [Fact]
    public Task A_version_that_is_already_there_only_needs_the_restart() => Headless.Run(async () =>
    {
        var release = new ProgramRelease("0.6.1", "");
        var updates = new FakeUpdates { IsCheckDue = false, Ready = release, Available = release };
        var (model, _, restarts) = await StartAsync(updates);
        Assert.False(updates.InstallAfterExit);
        Assert.Equal("重启并更新", model.UpdateBanner!.Button);
        model.UpdateBanner.Command.Execute(null);
        Assert.True(updates.InstallAfterExit);
        Assert.Single(restarts);
        Assert.Equal(0, updates.Downloads);
    });

    [Fact]
    public Task Closed_it_stays_away_until_there_is_another_version() => Headless.Run(async () =>
    {
        var updates = new FakeUpdates { IsCheckDue = false, Available = new ProgramRelease("0.6.1", "") };
        var (model, manager, _) = await StartAsync(updates);
        Assert.False(model.UpdateBanner!.HasNotes);
        model.CloseUpdateBannerCommand.Execute(null);
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Null(model.UpdateBanner);
        updates.Available = new ProgramRelease("0.6.2", "");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("更新到 0.6.2", model.UpdateBanner?.Button);
    });

    [Fact]
    public Task The_about_window_can_start_the_same_check() => Headless.Run(async () =>
    {
        var updates = new FakeUpdates { IsCheckDue = false };
        var (model, _, _) = await StartAsync(updates);
        await model.OpenAboutCommand.ExecuteAsync(null);
        Assert.Equal(("0.6.0", true), (_shell.About!.Version, _shell.About.CanCheckUpdates));
        Assert.Equal(0, updates.Checks);
        _shell.CheckFromAbout = true;
        await model.OpenAboutCommand.ExecuteAsync(null);
        Assert.Equal(1, updates.Checks);
        Assert.Contains("已经是最新版", model.ResultText);
    });

    [Fact]
    public Task Quiet_means_quiet() => Headless.Run(async () =>
    {
        var updates = new FakeUpdates { Found = () => throw new ManagerException("现在连不上 GitHub。") };
        var (model, _, _) = await StartAsync(updates);
        Assert.Equal(1, updates.Checks);
        Assert.Empty(_shell.Errors);
        Assert.Equal(string.Empty, model.ResultText);
        foreach (var off in new[] { new FakeUpdates { IsCheckDue = false }, new FakeUpdates { CannotReplace = "不能写入" } })
        {
            await StartAsync(off);
            Assert.Equal(0, off.Checks);
        }
        var unwanted = new FakeUpdates();
        await StartAsync(unwanted, s => s with { Settings = s.Settings with { AutoUpdate = false } });
        Assert.Equal(0, unwanted.Checks);
    });

    [Fact]
    public Task Asked_for_it_always_answers() => Headless.Run(async () =>
    {
        var updates = new FakeUpdates { IsCheckDue = false };
        var (model, _, restarts) = await StartAsync(updates);
        await model.UpdateProgramCommand.ExecuteAsync(null);
        Assert.Contains("0.6.0 已经是最新版", model.ResultText);
        updates.Found = () => throw new ManagerException("现在连不上 GitHub。");
        await model.UpdateProgramCommand.ExecuteAsync(null);
        Assert.Contains("连不上 GitHub", Assert.Single(_shell.Errors).Message);
        updates.Found = () => new ProgramRelease("0.6.1", "");
        _shell.Confirm = false;
        await model.UpdateProgramCommand.ExecuteAsync(null);
        Assert.Empty(restarts);
        Assert.Equal((0, false), (updates.Downloads, updates.InstallAfterExit));
        _shell.Confirm = true;
        // A package dropped on the window is no mod.
        await model.ImportPathsAsync(["/x/Mirrorgun-0.6.1-win-x64.zip"]);
        Assert.Single(restarts);
        Assert.Equal(0, _shell.ImportWindows);
        updates.CannotReplace = "程序所在的文件夹不能写入";
        await model.UpdateProgramCommand.ExecuteAsync(null);
        Assert.Contains("不能写入", _shell.Errors[^1].Message);
    });

    [Fact]
    public Task After_an_update_and_after_a_failed_one() => Headless.Run(async () =>
    {
        var (done, _, _) = await StartAsync(new FakeUpdates { IsCheckDue = false, JustInstalled = new ProgramRelease("0.6.0", "可以自动更新了") });
        Assert.Contains(done.Notices, n => n is { Text: "已经更新到 0.6.0。", Notes: "可以自动更新了", Serious: false });
        var (back, _, _) = await StartAsync(new FakeUpdates { IsCheckDue = false, TakenBack = "0.6.1" });
        Assert.Contains(back.Notices, n => n.Text.Contains("0.6.1 没能正常打开") && n.Serious);
    });

    [Fact]
    public Task The_theme_button_switches_at_once_and_is_remembered() => Headless.Run(async () =>
    {
        string? saved = "light";
        var manager = new HookedManager { Adjust = s => s with { Settings = s.Settings with { Theme = saved } } };
        var shown = new List<string?>();
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false) { ShowTheme = shown.Add };
        await model.StartAsync();
        Assert.Equal(["light"], shown);
        model.IsDark = false;
        await model.ToggleThemeCommand.ExecuteAsync(null);
        Assert.Equal(["light", "dark"], shown);
        Assert.Contains(manager.Calls, c => c.StartsWith("UpdateSettings", StringComparison.Ordinal));
        // Chosen in the settings window meanwhile: follow Windows.
        saved = null;
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Null(shown[^1]);
        Assert.Equal(3, shown.Count);
    });

    [Theory]
    [InlineData(LibraryMoveKind.Ask, true, 1, 1), InlineData(LibraryMoveKind.Ask, false, 1, 0), InlineData(LibraryMoveKind.Possible, true, 0, 0)]
    public Task The_library_is_asked_about_once(LibraryMoveKind kind, bool yes, int questions, int moves) => Headless.Run(async () =>
    {
        _shell.Confirm = yes;
        var (model, manager, _) = await StartAsync(new FakeUpdates { IsCheckDue = false }, s => s with { LibraryMove = new LibraryMoveOffer(kind, "/old/Library", "/new/Library", false, 65L << 30) });
        Assert.Equal(questions, _shell.Confirms.Count);
        Assert.True(model.CanMoveLibrary);
        Assert.Equal(moves, manager.Calls.Count(c => c == "MoveLibrary"));
        Assert.Equal(questions == 1 && !yes, manager.Calls.Any(c => c.StartsWith("UpdateSettings", StringComparison.Ordinal)));
        if (questions == 0)
        {
            await model.MoveLibraryCommand.ExecuteAsync(null);
            Assert.Contains("65", Assert.Single(_shell.Confirms));
        }
    });

    /// <summary>The strip has one line and shows the words; the window and the notice show the layout.</summary>
    [Fact]
    public Task What_is_new_is_shown_with_its_layout() => Headless.Run(async () =>
    {
        const string notes = "## 修复\n- **补丁**能认出来了\n- 更新会先问你";
        var release = new ProgramRelease("9.9.9", notes);
        var window = new MainWindow(new HookedManager(), new DemoDialogs(), new DemoPageOpener(), updates: new FakeUpdates { IsCheckDue = false, Available = release, JustInstalled = new ProgramRelease("9.9.8", notes) });
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        window.Model.NoticesExpanded = true;
        await Headless.Settle();
        Assert.Equal("修复  补丁能认出来了  更新会先问你", window.FindControl<TextBlock>("UpdateLine")!.Text);
        var notice = Assert.Single(window.Model.Notices, n => n.HasNotes);
        Assert.Equal(("已经更新到 9.9.8。", notes), (notice.Text, notice.Notes));
        Assert.Contains(window.GetVisualDescendants().OfType<Reading.MarkdownView>(), v => v is { IsPlain: false, IsEffectivelyVisible: true } && v.Text == notes);

        _ = window.Model.InstallUpdateCommand.ExecuteAsync(null);
        await Headless.WaitFor(() => window.OwnedWindows.Count > 0, "window");
        var shown = Assert.Single(window.OwnedWindows[0].GetVisualDescendants().OfType<Reading.MarkdownView>());
        Assert.Equal(notes, shown.Text);
        Assert.DoesNotContain(window.OwnedWindows[0].GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("**", StringComparison.Ordinal) == true);
        window.OwnedWindows[0].Close();
        window.Close();
    });
}
