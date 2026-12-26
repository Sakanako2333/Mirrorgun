using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

public class UpdateTests
{
    private readonly FakeShell _shell = new();

    private sealed class FakeUpdates : IProgramUpdates
    {
        public string CurrentVersion => "0.6.0";
        public ProgramRelease? Ready { get; set; }
        public ProgramRelease? JustInstalled { get; init; }
        public string? TakenBack { get; init; }
        public string? CannotReplace { get; set; }
        public bool IsCheckDue { get; set; } = true;
        public bool InstallAfterExit { get; set; }
        public Func<ProgramRelease?> Found { get; set; } = () => null;
        public int Checks { get; private set; }
        public Task<ProgramRelease?> CheckAsync(IProgress<OperationProgress>? progress, CancellationToken ct) { Checks++; return Task.FromResult(Ready = Found()); }
        public bool IsPackage(string path) => path.Contains("Mirrorgun");
        public Task<ProgramRelease?> TakePackageAsync(string path, CancellationToken ct) => CheckAsync(null, ct);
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
    public Task A_new_version_is_fetched_quietly_and_offered_in_a_notice() => Headless.Run(async () =>
    {
        var updates = new FakeUpdates { Found = () => new ProgramRelease("0.6.1", "修了几个问题") };
        var (model, _, restarts) = await StartAsync(updates);
        Assert.Empty(_shell.Confirms);
        var notice = model.Notices.Single(n => n.Text.Contains("0.6.1"));
        Assert.False(updates.InstallAfterExit);
        Assert.Single(notice.Links).Command.Execute(null);
        Assert.True(updates.InstallAfterExit);
        Assert.Single(restarts);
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
        Assert.False(updates.InstallAfterExit);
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
        Assert.Contains(done.Notices, n => n.Text == "已经更新到 0.6.0：可以自动更新了" && !n.Serious);
        var (back, _, _) = await StartAsync(new FakeUpdates { IsCheckDue = false, TakenBack = "0.6.1" });
        Assert.Contains(back.Notices, n => n.Text.Contains("0.6.1 没能正常打开") && n.Serious);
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
}
