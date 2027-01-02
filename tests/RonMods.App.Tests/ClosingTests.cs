extern alias ControlPipe;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using ControlPipe::RonMods.Control;

namespace RonMods.App.Tests;

/// <summary>Closing the program while changes are not in the game yet. The demo starts with some.</summary>
public class ClosingTests
{
    private readonly FakeShell _shell = new();

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(Func<ManagerState, ManagerState>? adjust = null)
    {
        var manager = new HookedManager { Adjust = adjust ?? (s => s) };
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        Assert.True(model.HasPending);
        return (model, manager);
    }

    private static ManagerState WithVortex(ManagerState s) =>
        s with { Environment = s.Environment with { Findings = [.. s.Environment.Findings, new(EnvironmentFindingKind.VortexManaged, IssueSeverity.Warning, "", ["vortex.deployment.json"])] } };

    [Fact]
    public Task Changes_can_be_applied_before_closing() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        Assert.False(model.CanCloseNow);
        _shell.Choice = true;
        Assert.True(await model.PrepareCloseAsync());
        Assert.Contains("从 Steam 启动游戏时，这些改动不会生效", Assert.Single(_shell.Choices));
        Assert.Contains("Apply", manager.Calls);
        Assert.False(model.HasPending);
        Assert.True(model.CanCloseNow);
    });

    [Fact]
    public Task The_player_can_also_just_close_or_stay() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        _shell.Choice = null;
        Assert.False(await model.PrepareCloseAsync());
        _shell.Choice = false;
        Assert.True(await model.PrepareCloseAsync());
        Assert.True(model.HasPending);
        Assert.DoesNotContain("Apply", manager.Calls);
    });

    [Fact]
    public Task The_window_stays_when_applying_fails_or_is_cancelled() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        _shell.Choice = true;
        manager.Before = (call, _) => call == "Apply" ? Task.FromException(new ManagerException("硬盘满了。")) : Task.CompletedTask;
        Assert.False(await model.PrepareCloseAsync());
        Assert.Equal("硬盘满了。", Assert.Single(_shell.Errors).Message);
        Assert.Contains("没有关闭程序", model.ResultText);

        manager.Before = (call, ct) => call == "Apply" ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        var close = model.PrepareCloseAsync();
        await Headless.WaitFor(() => model.IsBusy, "applying");
        model.CancelCommand.Execute(null);
        Assert.False(await close);
        Assert.Contains("没有关闭程序", model.ResultText);
    });

    [Fact]
    public Task What_replaces_a_file_of_the_game_is_shown_first_as_with_the_button() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(0, _shell.Previews);
        model.SelectOnly(model.Rows.First(r => r.Name.Contains("主菜单音乐")));
        await model.EnableSelectedCommand.ExecuteAsync(null);
        _shell.Choice = true;
        _shell.ApprovePreview = false;
        Assert.False(await model.PrepareCloseAsync());
        Assert.Equal(1, _shell.Previews);
        Assert.Contains("没有关闭程序", model.ResultText);
        Assert.Single(manager.Calls, c => c == "Apply");
        _shell.ApprovePreview = true;
        Assert.True(await model.PrepareCloseAsync());
        Assert.False(model.HasPending);
    });

    [Fact]
    public Task Where_nothing_can_be_applied_the_reason_is_told_and_applying_is_not_offered() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.IsGameRunning = true;
        _shell.Confirm = false;
        Assert.False(await model.PrepareCloseAsync());
        Assert.Contains("现在不能应用：游戏正在运行", _shell.Confirms[^1]);
        _shell.Confirm = true;
        Assert.True(await model.PrepareCloseAsync());

        (model, manager) = await StartAsync(WithVortex);
        Assert.True(await model.PrepareCloseAsync());
        Assert.Contains("现在不能应用：Vortex", _shell.Confirms[^1]);
        Assert.Empty(_shell.Choices);
        Assert.DoesNotContain("Apply", manager.Calls);
    });

    [Fact]
    public Task Notes_that_cannot_be_saved_do_not_hide_the_question_about_changes() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.Before = (call, _) => call == "SetNotes" ? Task.FromException(new ManagerException("x")) : Task.CompletedTask;
        model.SelectOnly(model.Rows[0]);
        model.Detail!.Notes = "没存上";
        _shell.Choice = true;
        Assert.True(await model.PrepareCloseAsync());
        Assert.Single(_shell.Confirms);
        Assert.Single(_shell.Choices);
        Assert.False(model.HasPending);
    });

    /// <summary>With the real dialogs, whose Enter key is what counts.</summary>
    [Fact]
    public Task Enter_applies_and_closes_the_window() => Headless.Run(async () =>
    {
        var manager = new HookedManager();
        var window = new MainWindow(manager, new RonMods.Dialogs.Dialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");

        window.Close();
        await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "the question");
        window.OwnedWindows[0].KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await Headless.WaitFor(() => window.OwnedWindows.Count == 0, "the answer");
        Assert.False(closed);
        Assert.DoesNotContain("Apply", manager.Calls);

        window.Close();
        await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "the question again");
        window.OwnedWindows[0].KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await Headless.WaitFor(() => closed, "the window closing");
        Assert.Contains("Apply", manager.Calls);
    });

    /// <summary>Nothing is shown as pending then, but that is only because nobody could look.</summary>
    [Fact]
    public Task It_asks_when_the_game_folder_could_not_be_compared() => Headless.Run(async () =>
    {
        var manager = new HookedManager { Adjust = s => s with { Preview = new([], []), ComparisonFailed = true } };
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        Assert.False(model.HasPending || model.CanCloseNow);
        _shell.Confirm = false;
        Assert.False(await model.PrepareCloseAsync());
        Assert.Contains("不知道有没有改动还没应用", Assert.Single(_shell.Confirms));
        _shell.Confirm = true;
        Assert.True(await model.PrepareCloseAsync());
        manager.Adjust = s => s with { Preview = new([], []) };
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(model.CanCloseNow);
    });

    [Fact]
    public Task External_work_blocks_instant_close_asks_cancels_and_waits_before_closing() => Headless.Run(async () =>
    {
        var manager = new HookedManager();
        await manager.StartAsync(TestContext.Current.CancellationToken);
        await manager.ApplyAsync(null, TestContext.Current.CancellationToken);

        var running = true;
        var cancelled = false;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false)
        {
            ExternalWork = new(() => running, () => cancelled = true, () => done.Task),
        };
        await model.StartAsync();
        Assert.False(model.HasPending);
        Assert.False(model.CanCloseNow);

        // Declining to close keeps the in-flight external operation running untouched.
        _shell.Confirm = false;
        Assert.False(await model.PrepareCloseAsync());
        Assert.False(cancelled);
        Assert.Contains("还有操作没有完成", _shell.Confirms[^1]);

        // Confirming close cancels external work and waits until it finishes unwinding.
        _shell.Confirm = true;
        var closeTask = model.PrepareCloseAsync();
        await Headless.WaitFor(() => cancelled, "external work cancel");
        Assert.False(closeTask.IsCompleted);

        running = false;
        done.TrySetResult();
        Assert.True(await closeTask);
        Assert.True(model.CanCloseNow);
    });

    private sealed class TempPipePaths(string root) : IAppPaths
    {
        public string DataRoot => Path.Combine(root, "data");
        public string GameLocalAppData => Path.Combine(root, "local");
        public string OnlyInside => root;
        public string DefaultLibraryRoot(string? gameRoot) => Path.Combine(root, "library");
    }

    private static async Task WaitForPipeReadyAsync(string dataRoot, string requestId, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            var ping = await ControlPipeClient.TrySendAsync(dataRoot, new ControlRequest(requestId, "ping"), 100, TimeSpan.FromSeconds(2), ct);
            if (ping is { Ok: true }) return;
            await Headless.Settle();
            await Task.Delay(50, ct);
        }
        Assert.Fail($"Control pipe for '{dataRoot}' did not become ready in time ({requestId}).");
    }

    [Fact]
    public Task MainWindow_closing_pauses_pipe_waits_for_in_flight_work_and_resumes_when_staying() => Headless.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("ronmods-close-pipe-");
        try
        {
            var paths = new TempPipePaths(temp.FullName);
            Directory.CreateDirectory(paths.DataRoot);

            var manager = new HookedManager();
            var window = new MainWindow(manager, new RonMods.Dialogs.Dialogs(), new DemoPageOpener(), paths: paths) { Width = 1000, Height = 640 };
            var closed = false;
            window.Closed += (_, _) => closed = true;
            window.Show();
            await Headless.WaitFor(() => window.Model.State is not null, "window start");
            await manager.ApplyAsync(null, ct);
            await Headless.WaitFor(() => !window.Model.HasPending, "applied");

            // Wait until the real control pipe is listening.
            await WaitForPipeReadyAsync(paths.DataRoot, "p0", ct);

            // 1. Start a blocking apply through the control pipe.
            var applyEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var applyCancelled = false;
            manager.Before = async (call, token) =>
            {
                if (call != "Apply") return;
                applyEntered.TrySetResult();
                using var _ = token.Register(() => applyCancelled = true);
                await allowFinish.Task.WaitAsync(token);
            };

            var inFlightCall = ControlPipeClient.TrySendAsync(paths.DataRoot, new ControlRequest("a1", "apply"), 2000, TimeSpan.FromSeconds(15), ct);
            await applyEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

            // Attempt to close while pipe apply is in flight: window must NOT close immediately and must pause new pipe clients.
            window.Close();
            await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "close confirmation");
            Assert.False(closed);

            var blockedWhileClosing = await ControlPipeClient.TrySendAsync(paths.DataRoot, new ControlRequest("p1", "ping"), 1000, TimeSpan.FromSeconds(5), ct);
            Assert.NotNull(blockedWhileClosing);
            Assert.False(blockedWhileClosing!.Ok);
            Assert.Equal("ServerClosing", blockedWhileClosing.ErrorKind);

            // Cancel closing (Escape): in-flight work stays uncancelled, finishes normally, and pipe resumes accepting.
            window.OwnedWindows[0].KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            await Headless.WaitFor(() => window.OwnedWindows.Count == 0, "close cancelled");
            Assert.False(closed);
            Assert.False(applyCancelled);

            allowFinish.TrySetResult();
            var firstApplyResp = await inFlightCall.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.NotNull(firstApplyResp);
            Assert.True(firstApplyResp!.Ok, firstApplyResp.Error);

            await WaitForPipeReadyAsync(paths.DataRoot, "p2", ct);

            // 2. Start a second blocking apply that needs cleanup time after cancellation; confirming close must wait for full unwind.
            var apply2Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var apply2CancelObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowCleanupDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            manager.Before = async (call, token) =>
            {
                if (call != "Apply") return;
                apply2Entered.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                catch (OperationCanceledException)
                {
                    apply2CancelObserved.TrySetResult();
                    await allowCleanupDone.Task;
                    throw;
                }
            };

            var secondCall = ControlPipeClient.TrySendAsync(paths.DataRoot, new ControlRequest("a2", "apply"), 2000, TimeSpan.FromSeconds(15), ct);
            await apply2Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

            window.Close();
            await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "second close confirmation");
            window.OwnedWindows[0].KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

            await apply2CancelObserved.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            await Headless.Settle();
            // Window must still stay open until the in-flight pipe operation finishes its cleanup.
            Assert.False(closed);

            allowCleanupDone.TrySetResult();
            var secondResp = await secondCall.WaitAsync(TimeSpan.FromSeconds(10), ct);
            Assert.NotNull(secondResp);
            Assert.False(secondResp!.Ok);
            Assert.Equal(nameof(OperationCanceledException), secondResp.ErrorKind);

            await Headless.WaitFor(() => closed, "window closed after pipe drain");
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    });

    [Fact]
    public Task MainWindow_closing_syncs_pending_manager_state_before_CanCloseNow() => Headless.Run(async () =>
    {
        var ct = TestContext.Current.CancellationToken;
        var manager = new HookedManager();
        var window = new MainWindow(manager, new RonMods.Dialogs.Dialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "window start");
        await manager.ApplyAsync(null, ct);
        await Headless.WaitFor(() => !window.Model.HasPending, "applied");
        Assert.True(window.Model.CanCloseNow);

        // Mutate manager state on a worker thread and synchronously wait on the UI thread so the posted
        // ManagerStateChanged callback has NOT run yet when WM_CLOSE enters OnClosing.
        var targetModId = manager.State!.Mods[0].Mod.Id;
        var nextEnabled = !manager.State.Mods[0].Enabled;
        Task.Run(() => manager.SetEnabledAsync([targetModId], nextEnabled), ct).GetAwaiter().GetResult();

        Assert.True(manager.State.PendingChanges > 0);
        Assert.False(window.Model.HasPending);

        window.Close();
        await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "pending changes confirmation");
        Assert.False(closed);
        Assert.True(window.Model.HasPending);

        // Dismiss dialog (stay) and verify window remains open, then apply and close cleanly.
        window.OwnedWindows[0].KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await Headless.WaitFor(() => window.OwnedWindows.Count == 0, "dialog dismissed");
        Assert.False(closed);

        await manager.ApplyAsync(null, ct);
        await Headless.WaitFor(() => !window.Model.HasPending, "re-applied");
        window.Close();
        await Headless.WaitFor(() => closed, "window closed cleanly");
    });
}
