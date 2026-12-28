using RonMods.Contracts;
using RonMods.Dialogs.Reset;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Tests;

public class FullResetViewModelTests
{
    private static async Task<FullResetViewModel> OpenAsync(FakeManager manager)
    {
        var model = new FullResetViewModel(manager);
        await model.LoadAsync();
        return model;
    }

    [Fact]
    public async Task Only_ticked_files_are_moved_and_they_come_back_unchanged()
    {
        var manager = new FakeManager { Plan = Samples.ResetPlan() };
        var model = await OpenAsync(manager);

        Assert.Equal(["plan"], manager.Calls);
        Assert.Equal(4, model.Foreign!.SelectedCount);
        Assert.Contains("37 个文件", model.Steps[0].Text);
        Assert.Contains("不会删除", model.Steps[1].Text);
        Assert.Contains("重新下载", model.Steps[2].Text);
        Assert.Equal(2, model.Remarks.Count);

        model.Foreign.Toggle(model.Foreign.Options[0]);
        model.Foreign.Toggle(model.Foreign.Options[2]);
        await model.ResetCommand.ExecuteAsync(null);
        Assert.Equal("reset ReadyOrNot/Content/Paks/~mods/some folder with a long name/|ReadyOrNot/Binaries/Win64/ue4ss/", manager.Calls[1]);
    }

    [Fact]
    public async Task Progress_is_shown_until_the_reset_is_cancelled()
    {
        IProgress<OperationProgress>? progress = null;
        var manager = new FakeManager { Reset = async (_, reports, ct) => { progress = reports; await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); } };
        var model = await OpenAsync(manager);
        var reset = model.ResetCommand.ExecuteAsync(null);
        async Task ReportAsync(long done, Func<bool> shown)
        {
            progress!.Report(new OperationProgress("正在移除", done, 4));
            for (var i = 0; i < 200 && !shown(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        await ReportAsync(1, () => model.ProgressValue > 0);
        Assert.Equal((25d, false), (model.ProgressValue, model.IsProgressUnknown));
        Assert.Contains("正在移除", model.ProgressText);

        model.CancelCommand.Execute(null);
        await reset;
        // Reports are queued: one that was on its way must not touch the result.
        progress!.Report(new OperationProgress("正在移除", 4, 4));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(25d, model.ProgressValue);
        Assert.Equal(Tone.Warning, model.ResultTone);
    }

    [Fact]
    public async Task Missing_backups_are_mentioned_before_the_reset()
    {
        var manager = new FakeManager();
        manager.State = manager.State! with { RestoreWarning = "备份读不到。" };
        var remark = Assert.Single((await OpenAsync(manager)).Remarks);
        Assert.Equal((Tone.Warning, "备份读不到。"), (remark.Tone, remark.Message));
    }

    [Fact]
    public async Task An_untouched_game_can_still_be_verified()
    {
        var manager = new FakeManager();
        var model = await OpenAsync(manager);
        Assert.False(model.HasForeign);
        Assert.Empty(model.Remarks);
        await model.ResetCommand.ExecuteAsync(null);
        Assert.Equal("reset ", manager.Calls[1]);
        Assert.Equal(Tone.Success, model.ResultTone);
    }

    [Fact]
    public async Task Result_tells_the_manual_way_when_steam_did_not_start_and_keeps_warnings()
    {
        var manager = new FakeManager { Reset = (_, _, _) => Task.FromResult(new FullResetResult(Samples.SetAside()[1], false, ["有 1 个文件正被占用，没有移动。"])) };
        manager.State = manager.State! with { ActiveProfile = manager.State.ActiveProfile with { Name = IModManager.VanillaProfileName } };
        var model = await OpenAsync(manager);
        await model.ResetCommand.ExecuteAsync(null);

        Assert.Equal(Tone.Warning, model.ResultTone);
        Assert.Contains("验证游戏文件的完整性", string.Concat(model.ManualSteps.Select(s => s.Text)));
        Assert.Contains("正被占用", Assert.Single(model.Warnings).Message);
        Assert.Contains("3 个文件没有删除", model.Afterwards);
        Assert.Contains("mod 库、方案和分组都还在", model.Afterwards);
        Assert.Contains("方案“原版”，原来的方案没有变", model.Afterwards);
    }

    [Fact]
    public async Task Working_holds_the_window_and_can_be_cancelled()
    {
        var manager = new FakeManager { Reset = async (_, _, ct) => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); } };
        var model = await OpenAsync(manager);
        var running = model.ResetCommand.ExecuteAsync(null);
        Assert.False(model.CloseCommand.CanExecute(null));
        model.CancelCommand.Execute(null);
        await running;

        Assert.True(model.CanClose);
        Assert.Equal("已取消", model.ResultTitle);
        Assert.Empty(model.ManualSteps);
    }

    [Fact]
    public async Task Failures_before_and_during_the_reset_are_explained()
    {
        var blind = await OpenAsync(new FakeManager { Failure = new ManagerException("游戏文件夹读不到。") });
        Assert.True(blind.IsFinished);
        Assert.Contains("没有改动任何文件", blind.ResultText);

        var manager = new FakeManager { Reset = (_, _, _) => throw new ManagerException("游戏正在运行。") };
        var model = await OpenAsync(manager);
        await model.ResetCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Danger, model.ResultTone);
        Assert.StartsWith("游戏正在运行。", model.ResultText);
    }
}
