using RonMods.Contracts;
using RonMods.Dialogs.Health;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Tests;

public class HealthTests
{
    private static async Task<HealthViewModel> CheckedAsync(HealthReport report, Func<string, Task>? copy = null)
    {
        var model = new HealthViewModel(SamplesHealth.Manager(report), copy ?? (_ => Task.CompletedTask));
        await model.CheckCommand.ExecuteAsync(null);
        Assert.True(model.HasReport);
        return model;
    }

    [Fact]
    public async Task The_first_line_counts_what_needs_doing()
    {
        var good = await CheckedAsync(SamplesHealth.Good());
        Assert.Equal(("没有发现要处理的问题。", Tone.Success), (good.Summary, good.SummaryTone));
        Assert.Contains("15:04", good.CheckedAt);
        Assert.Contains("不代表所有 Mod 都兼容", good.CheckedAt);

        var bad = await CheckedAsync(SamplesHealth.Bad());
        Assert.Equal(("发现 2 个要处理的问题，另有 2 处要留意。", Tone.Danger), (bad.Summary, bad.SummaryTone));

        var warned = await CheckedAsync(SamplesHealth.Bad() with { Items = SamplesHealth.Bad().Items.Where(i => i.Level != HealthLevel.Problem).ToList() });
        Assert.Equal(("没有发现要处理的问题，有 2 处要留意。", Tone.Warning), (warned.Summary, warned.SummaryTone));

        // A list of suspects right below must not be contradicted.
        var clues = await CheckedAsync(SamplesHealth.Good() with { Suspects = SamplesHealth.Bad().Suspects });
        Assert.Equal(("文件没有发现问题，日志里有线索。", Tone.Warning), (clues.Summary, clues.SummaryTone));
    }

    [Fact]
    public async Task Sections_follow_the_areas_with_the_worst_first()
    {
        var report = SamplesHealth.Bad();
        var model = await CheckedAsync(report with { Items = report.Items.Reverse().ToList() });
        Assert.Equal(["游戏", "装进游戏的文件", "Mod 的情况", "UE4SS、ronbank 和 ReShade", "上次运行"], model.Sections.Select(s => s.Title));
        Assert.Equal([false, true], model.Sections[0].Rows.Select(r => r.IsGood));
        Assert.Equal("注意：", model.Sections[0].Rows[0].Label);
    }

    [Fact]
    public async Task Details_wait_for_a_click_and_a_long_list_is_cut()
    {
        var many = new HealthItem(HealthArea.Game, HealthLevel.Warning, "很多文件", Enumerable.Range(0, 250).Select(i => $"{i}.pak").ToList());
        var row = Assert.Single((await CheckedAsync(SamplesHealth.Good() with { Items = [many] })).Sections[0].Rows);
        Assert.False(row.IsExpanded);
        Assert.Contains("250", row.PathsLabel);
        Assert.Equal(100, row.PreviewPaths.Count);
        Assert.Contains("150", row.MoreText);
    }

    [Fact]
    public async Task A_named_mod_can_be_picked_only_while_it_is_in_the_list()
    {
        var gone = new HealthItem(HealthArea.Mods, HealthLevel.Problem, "已经移除的 Mod", []) { ModId = Guid.NewGuid() };
        var model = await CheckedAsync(SamplesHealth.Bad() with { Items = [.. SamplesHealth.Bad().Items, gone] });
        var picked = new List<Guid?>();
        model.CloseRequested += picked.Add;

        Assert.False(model.Sections.SelectMany(s => s.Rows).Single(r => r.Message == gone.Message).HasLink);
        model.Sections[1].Rows[0].SelectModCommand.Execute(null);
        model.Suspects[0].SelectModCommand.Execute(null);
        Assert.Equal([SamplesHealth.Gear.Id, SamplesHealth.Script.Id], picked);
        Assert.False(model.Suspects[2].HasLink); // the graphics driver
    }

    [Fact]
    public async Task Suspects_say_how_sure_it_is_and_the_title_does_not_blame_mods_for_a_driver()
    {
        var bad = SamplesHealth.Bad();
        var model = await CheckedAsync(bad);
        Assert.Equal(["很可能", "可能", "可能"], model.Suspects.Select(s => s.Label));
        Assert.Equal([true, false, false], model.Suspects.Select(s => s.IsLikely));
        Assert.Equal("可能出问题的地方", model.SuspectsTitle);
        Assert.Equal("可能有问题的 Mod", (await CheckedAsync(bad with { Suspects = bad.Suspects.Take(2).ToList() })).SuspectsTitle);

        var none = await CheckedAsync(SamplesHealth.Good());
        Assert.False(none.HasSuspects);
        Assert.Equal("可能有问题的 Mod", none.SuspectsTitle);
    }

    [Fact]
    public async Task Only_the_text_for_sharing_is_copied_and_only_on_request()
    {
        var copied = new List<string>();
        var works = true;
        var model = await CheckedAsync(SamplesHealth.Bad(), text => { copied.Add(text); return works ? Task.CompletedTask : Task.FromException(new IOException()); });
        Assert.Empty(copied);
        Assert.Contains("不会自动发送", model.CopyNote);
        await model.CopyCommand.ExecuteAsync(null);
        Assert.Equal(["Mirrorgun report"], copied);
        Assert.StartsWith("已复制", model.CopyNote);
        works = false;
        await model.CopyCommand.ExecuteAsync(null);
        Assert.StartsWith("没能复制", model.CopyNote);
        await model.CheckCommand.ExecuteAsync(null);
        Assert.Contains("不会自动发送", model.CopyNote);
    }

    [Fact]
    public async Task Cancelling_the_first_check_closes_and_a_later_one_keeps_the_last_report()
    {
        var manager = SamplesHealth.Manager(null);
        var model = new HealthViewModel(manager, _ => Task.CompletedTask);
        var closed = 0;
        model.CloseRequested += _ => closed++;
        var first = model.CheckCommand.ExecuteAsync(null);
        Assert.True(model.IsChecking);
        Assert.False(model.CheckCommand.CanExecute(null) || model.CopyCommand.CanExecute(null) || model.HasReport);
        model.CancelCommand.Execute(null);
        await first;
        Assert.Equal(1, closed);

        var hanging = manager.Health;
        manager.Health = _ => Task.FromResult(SamplesHealth.Bad());
        await model.CheckCommand.ExecuteAsync(null);
        // Does not even listen, as a disk that hangs.
        manager.Health = _ => new TaskCompletionSource<HealthReport>().Task;
        var again = model.CheckCommand.ExecuteAsync(null);
        Assert.False(model.HasReport);
        model.CancelCommand.Execute(null);
        await again;
        Assert.True(model.HasReport && model.HasSuspects);
        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task A_failure_is_told_and_can_be_tried_again()
    {
        var manager = SamplesHealth.Manager(SamplesHealth.Good());
        manager.Failure = new ManagerException("现在读不到游戏文件夹。");
        var model = new HealthViewModel(manager, _ => Task.CompletedTask);
        await model.CheckCommand.ExecuteAsync(null);
        Assert.Equal("现在读不到游戏文件夹。", model.Failure);
        Assert.True(model.HasFailure);
        Assert.False(model.HasReport || model.CopyCommand.CanExecute(null));

        manager.Failure = new InvalidOperationException("boom");
        await model.CheckCommand.ExecuteAsync(null);
        Assert.Contains("boom", model.Failure);

        manager.Failure = null;
        await model.CheckCommand.ExecuteAsync(null);
        Assert.True(model.HasReport);
        Assert.False(model.HasFailure);
    }
}
