using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;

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
}
