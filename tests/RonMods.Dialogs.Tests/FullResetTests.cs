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
    public async Task All_that_is_deleted_is_listed_and_said_to_be_gone_for_good()
    {
        var manager = new FakeManager { Plan = Samples.ResetPlan() };
        var model = await OpenAsync(manager);

        Assert.Equal(["plan"], manager.Calls);
        Assert.Contains("37 个文件", model.Steps[0].Text);
        Assert.Contains("**不会备份**", model.Steps[1].Text);
        Assert.Contains("66 个文件", model.AlarmTitle);
        Assert.Contains("永久删除", model.AlarmTitle);
        Assert.Contains("**再也找不回来**", model.AlarmText);
        Assert.Contains("version.dll", model.AlarmText);
        // The button says what it does, too.
        Assert.Contains("永久删除 66 个文件", model.ResetText);
        Assert.Contains("重新下载", model.Steps[2].Text);
        Assert.Contains("66 个文件", model.ExtraTitle);
        Assert.Equal(4, model.Extra.Count);
        Assert.Contains("3 个文件", model.Extra[1].Detail);
        // Steam's list could not be read: more is deleted, and that is said.
        Assert.Contains("原版文件清单", model.AlarmNote);
        Assert.Contains("认不出的也会删**", model.AlarmNote);
        Assert.Equal("", (await OpenAsync(new FakeManager { Plan = Samples.ResetPlan() with { KnowsOriginals = true } })).AlarmNote);

        // Every single file can be looked at, too.
        Assert.True(model.CanShowAll);
        model.ShowsAll = true;
        Assert.Equal(Samples.ResetPlan().ExtraFiles.Count, model.Extra.Count);
        Assert.Null(model.Result);
        await model.ResetCommand.ExecuteAsync(null);
        Assert.NotNull(model.Result);
        // Exactly what was shown.
        Assert.Equal("reset " + string.Join('|', Samples.ResetPlan().ExtraFiles), manager.Calls[1]);
    }

    [Fact]
    public async Task A_copy_is_made_only_when_asked_for_and_the_question_stays()
    {
        var asked = new List<IReadOnlyList<string>>();
        var manager = new FakeManager { Plan = Samples.ResetPlan(), Copy = (files, _) => { asked.Add(files); return Task.FromResult(new CopiedFiles("/tmp/copy", 65, ["a.pak：被占用"])); } };
        var model = await OpenAsync(manager);
        Assert.False(model.HasCopy);
        await model.CopyCommand.ExecuteAsync(null);
        Assert.Equal(Samples.ResetPlan().ExtraFiles, Assert.Single(asked));
        Assert.True(model.IsAsking && model.HasCopy);
        Assert.Contains("65 个文件", model.CopyText);
        Assert.Contains("**系统可能会自动清理**", model.CopyText);
        Assert.Contains("a.pak：被占用", model.CopyText);
        var opened = new List<string>();
        model.OpenFolder = folder => { opened.Add(folder); return Task.CompletedTask; };
        await model.OpenCopyCommand.ExecuteAsync(null);
        Assert.Equal(["/tmp/copy"], opened);
        Assert.Equal(["plan"], manager.Calls);
        await model.ResetCommand.ExecuteAsync(null);
        Assert.Contains("/tmp/copy", model.Afterwards);
        Assert.Single(asked);
    }

    [Fact]
    public async Task A_copy_that_fails_or_is_stopped_deletes_nothing_and_can_be_tried_again()
    {
        var manager = new FakeManager { Plan = Samples.ResetPlan(), Copy = (_, _) => throw new ManagerException("空间不够。") };
        var model = await OpenAsync(manager);
        await model.CopyCommand.ExecuteAsync(null);
        Assert.True(model.IsAsking && !model.HasCopy);
        Assert.Contains("空间不够", model.CopyText);
        manager.Copy = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); };
        var copying = model.CopyCommand.ExecuteAsync(null);
        Assert.False(model.CanClose || model.ResetCommand.CanExecute(null));
        model.CancelCommand.Execute(null);
        await copying;
        Assert.True(model.IsAsking && !model.HasCopy);
        Assert.Contains("已取消", model.CopyText);
        Assert.Equal(["plan"], manager.Calls);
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

        // Where something is deleted it stands with the alarm, and not a second time below the list.
        manager.Plan = Samples.ResetPlan() with { KnowsOriginals = true };
        var model = await OpenAsync(manager);
        Assert.Equal("备份读不到。", model.AlarmNote);
        Assert.DoesNotContain(model.Remarks, r => r.Tone == Tone.Warning);
    }

    [Fact]
    public async Task An_untouched_game_can_still_be_verified()
    {
        var manager = new FakeManager();
        var model = await OpenAsync(manager);
        Assert.False(model.HasExtra);
        Assert.Equal(("", "还原成原版"), (model.AlarmTitle, model.ResetText));
        Assert.Empty(model.Remarks);
        await model.ResetCommand.ExecuteAsync(null);
        Assert.Equal("reset ", manager.Calls[1]);
        Assert.Equal(Tone.Success, model.ResultTone);
    }

    [Fact]
    public async Task Result_tells_the_manual_way_when_steam_did_not_start_and_keeps_warnings()
    {
        var manager = new FakeManager { Reset = (_, _, _) => Task.FromResult(new FullResetResult(66, false, ["有 1 个文件正被占用，没有删掉。"])) };
        manager.State = manager.State! with { ActiveProfile = manager.State.ActiveProfile with { Name = IModManager.VanillaProfileName } };
        var model = await OpenAsync(manager);
        await model.ResetCommand.ExecuteAsync(null);

        Assert.Equal(Tone.Warning, model.ResultTone);
        Assert.Contains("验证游戏文件的完整性", string.Concat(model.ManualSteps.Select(s => s.Text)));
        Assert.Contains("正被占用", Assert.Single(model.Warnings).Message);
        Assert.Contains("已经删掉 66 个文件", model.Afterwards);
        Assert.Contains("Mod 库、方案和分组都还在", model.Afterwards);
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

    [Theory(DisplayName = "坏了的话：文件夹里只有一个文件时，永久删除之前看不到它叫什么")]
    [InlineData("a/b.pak", true), InlineData("a/", false)]
    public async Task The_only_file_of_a_folder_can_be_looked_at(string file, bool canShow)
    {
        // The second is a link to a folder: nothing else is deleted.
        var model = await OpenAsync(new FakeManager { Plan = Samples.ResetPlan() with { ExtraFiles = [file], Entries = [new("a/", 1, 5)] } });
        Assert.Equal(canShow, model.CanShowAll);
        model.ShowsAll = true;
        Assert.EndsWith(canShow ? "b.pak" : "a", Assert.Single(model.Extra).Path.TrimEnd('\\', '/'));
    }

    [Fact]
    public async Task With_files_left_it_does_not_look_finished()
    {
        var manager = new FakeManager { Reset = (_, _, _) => Task.FromResult(new FullResetResult(65, true, ["有 1 个文件没有删掉，还在游戏里："]) { Left = 1 }) };
        var model = await OpenAsync(manager);
        await model.ResetCommand.ExecuteAsync(null);
        Assert.Equal((Tone.Warning, 1), (model.ResultTone, model.Result!.Left));
    }
}
