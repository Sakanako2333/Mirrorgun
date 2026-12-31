using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

/// <summary>Game files changed by hand, and a game folder that cannot be read.</summary>
public class SafetyNetTests
{
    private static readonly DemoOptions Changed = DemoOptions.Instant with { GameFilesChanged = true };
    private readonly FakeShell _shell = new();

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(DemoOptions options)
    {
        var manager = new HookedManager(options);
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        await model.AutoCheck;
        return (model, manager);
    }

    private static bool AboutGameFiles(NoticeViewModel notice) => notice.Text.Contains("被改过");

    [Fact]
    public Task Changed_game_files_come_first_with_their_files_and_two_ways_out() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(Changed);
        var notice = model.Notices[0];
        Assert.True(AboutGameFiles(notice));
        Assert.Single(model.Notices, AboutGameFiles);
        Assert.Equal(["查看文件", "还原成原版…", "没问题"], notice.Links.Select(l => l.Text));
        Assert.Equal(@"ReadyOrNot\Content\Paks\pakchunk0-WindowsNoEditor.pak", notice.Files[0]);

        // Something is wrong, so it does not wait behind the button.
        Assert.True(model.ShowNoticesPanel && model.HasSeriousNotice);
        notice.Links[0].Command.Execute(null);
        Assert.True(notice.ShowFiles);
        model.CollapseNoticesCommand.Execute(null);
        Assert.False(notice.ShowFiles);
    });

    [Fact]
    public Task Files_open_and_close_when_it_is_the_only_notice() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(Changed);
        foreach (var other in model.Notices.Skip(1).ToList()) other.DismissCommand.Execute(null);
        var links = Assert.Single(model.Notices).Links;
        links[0].Command.Execute(null);
        // A new state must not close what the player is reading.
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.True(model.NoticesExpanded);
        links[0].Command.Execute(null);
        Assert.False(model.Notices[0].ShowFiles);
        Assert.True(model.NoticesExpanded);
    });

    [Fact]
    public Task Accepting_the_files_ends_the_notice_and_a_failure_keeps_it() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(Changed);
        manager.Before = (call, _) => call == "AcceptGameFiles" ? throw new ManagerException("没有写入。") : Task.CompletedTask;
        await model.AcceptGameFilesCommand.ExecuteAsync(null);
        Assert.Contains(model.Notices, AboutGameFiles);
        Assert.Single(_shell.Errors);

        manager.Before = null;
        await model.AcceptGameFilesCommand.ExecuteAsync(null);
        Assert.DoesNotContain(model.Notices, AboutGameFiles);
        Assert.Contains("不再提示", model.ResultText);
    });

    [Fact]
    public Task A_dismissed_notice_comes_back_when_other_files_change() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(Changed);
        model.Notices[0].DismissCommand.Execute(null);
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(model.Notices, AboutGameFiles);

        manager.Adjust = s => s with
        {
            Environment = s.Environment with
            {
                Findings = s.Environment.Findings.Select(f => f.Kind == EnvironmentFindingKind.GameFilesModified ? f with { Paths = [.. f.Paths, @"C:\x\new.bank"] } : f).ToList(),
            },
        };
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Contains(model.Notices, AboutGameFiles);
    });

    [Fact]
    public Task Nothing_else_runs_while_the_reset_dialog_is_open() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(Changed);
        var gate = new TaskCompletionSource();
        _shell.FullReset = async () =>
        {
            await gate.Task;
            return await manager.FullResetAsync([DemoData.ForeignPak], null, TestContext.Current.CancellationToken);
        };
        var reset = model.FullResetCommand.ExecuteAsync(null);
        Assert.False(model.CanEdit);
        Assert.False(model.ApplyCommand.CanExecute(null));
        gate.SetResult();
        await reset;

        Assert.True(model.CanEdit);
        Assert.False(model.HasPending);
        Assert.Equal(IModManager.VanillaProfileName, model.SelectedProfile!.Name);
        Assert.Empty(model.State!.SetAside);
        Assert.DoesNotContain(model.Notices, AboutGameFiles);
    });

    [Fact]
    public Task Removing_all_mods_says_beforehand_and_afterwards_which_profile_is_used() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoOptions.Instant);
        var before = model.SelectedProfile!;
        await model.RestoreAllCommand.ExecuteAsync(null);
        Assert.Contains("之后会切换到空方案“原版”（名字被占用时叫“原版 2”），原来的方案不变", Assert.Single(_shell.Confirms));
        Assert.Contains("现在用的是方案“原版”", model.ResultText);
        Assert.All(model.Rows, r => Assert.False(r.IsEnabled));

        model.SelectedProfile = before;
        Assert.Equal(22, model.Rows.Count(r => r.IsEnabled));
        Assert.True(model.HasPending);
    });

    [Fact]
    public Task Unreachable_game_keeps_the_list_for_looking_and_can_be_tried_again() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoOptions.Instant with { GameUnreachable = true });
        Assert.True(model.ShowUnreachable);
        Assert.False(model.ShowGameMissing);
        Assert.True(model.ShowList);
        Assert.True(model.CanBrowse);
        Assert.Equal(DemoData.GameRoot, model.UnreachableFolder);
        Assert.False(model.CanEdit);
        Assert.False(model.LaunchCommand.CanExecute(null));
        Assert.False(model.FullResetCommand.CanExecute(null));
        Assert.True(model.PickGameFolderCommand.CanExecute(null));
        // What is in a folder that cannot be read is not claimed.
        Assert.All(model.Rows, r => Assert.False(r.IsApplied || r.IsPending));
        var row = model.Rows.First(r => r.IsEnabled);
        row.IsEnabled = false;
        Assert.True(row.IsEnabled);
        model.SearchText = "glock";
        Assert.Single(model.Rows);
        model.SearchText = "";

        manager.Adjust = s => s with { Game = null, UnreachableGameFolder = DemoData.GameRoot };
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(model.ShowUnreachable);
        Assert.Contains("还是读不到", model.ResultText);

        manager.Adjust = s => s;
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.False(model.ShowUnreachable);
        Assert.True(model.CanEdit);
        Assert.Contains("加载顺序", model.OrderHint);
    });

    [Fact]
    public Task Files_without_a_record_can_be_applied_without_a_question() => Headless.Run(async () =>
    {
        var manager = new HookedManager();
        var open = true;
        manager.Adjust = s => s with { Preview = new DeploymentPreview([], []) { Unrecorded = open ? 7 : 0 } };
        manager.Before = (call, _) => { if (call == "Apply") open = false; return Task.CompletedTask; };
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();

        Assert.True(model.ShowPendingBar);
        Assert.Equal("游戏里有 7 个 Mod 文件还缺少记录", model.PendingText);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(0, _shell.Previews);
        Assert.False(model.HasPending);
        Assert.Contains("没有复制或移除", model.ResultText);
    });
}
