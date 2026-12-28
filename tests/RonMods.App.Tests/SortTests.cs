using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Dialogs;

namespace RonMods.App.Tests;

public sealed class SortTests
{
    private static async Task<(MainViewModel Model, HookedManager Manager, FakeShell Shell)> StartAsync()
    {
        var manager = new HookedManager();
        var shell = new FakeShell();
        var model = new MainViewModel(manager, shell);
        await model.StartAsync();
        return (model, manager, shell);
    }

    [Fact]
    public Task Sorting_moves_the_chosen_mod_and_undo_moves_it_back() => Headless.Run(async () =>
    {
        var (model, manager, shell) = await StartAsync();
        var before = model.Rows.Select(r => r.Id).ToList();
        Assert.False(model.UndoSortCommand.CanExecute(null));
        OrderChoice? turned = null;
        shell.Sort = plan =>
        {
            var pair = plan([]).Pairs[0];
            turned = new OrderChoice(pair.Winner, pair.Loser);
            return new SortDecision(plan([turned]), [turned]);
        };

        await model.SortCommand.ExecuteAsync(null);
        var after = model.Rows.Select(r => r.Id).ToList();
        Assert.True(after.IndexOf(turned!.Winner) > after.IndexOf(turned.Loser));
        Assert.Contains("点“应用”", model.ResultText);

        Assert.True(model.UndoSortCommand.CanExecute(null));
        await model.UndoSortCommand.ExecuteAsync(null);
        Assert.Equal(before, model.Rows.Select(r => r.Id));
        Assert.False(model.UndoSortCommand.CanExecute(null));
        Assert.Empty(shell.Errors);
        Assert.Equal(["Sort", "UndoSort"], manager.Calls.Where(c => c.Contains("Sort")));
    });

    [Fact]
    public Task Cancelling_changes_nothing_and_without_overlaps_nothing_is_asked() => Headless.Run(async () =>
    {
        var (model, manager, shell) = await StartAsync();
        shell.Sort = _ => null;
        await model.SortCommand.ExecuteAsync(null);
        Assert.DoesNotContain("Sort", manager.Calls);

        await manager.SetEnabledAsync([.. model.Rows.Select(r => r.Id)], false);
        shell.Sort = _ => throw new InvalidOperationException("must not ask");
        await model.SortCommand.ExecuteAsync(null);
        Assert.Contains("不用排序", model.ResultText);

        model.SearchText = "a";
        Assert.False(model.SortCommand.CanExecute(null));
    });
}
