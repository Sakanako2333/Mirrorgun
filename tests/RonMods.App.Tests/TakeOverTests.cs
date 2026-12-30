using RonMods.Contracts;

namespace RonMods.App.Tests;

public sealed class TakeOverTests
{
    private static HandPlacedMod Pak(string name) => new(HandPlacedKind.Pak, name, $"ReadyOrNot/Content/Paks/{name}.pak", [new($"ReadyOrNot/Content/Paks/{name}.pak", 1, 1)]);

    private static Task With(TakeOverPlan plan, TakeOverResult result, Func<RonMods.App.ViewModels.MainViewModel, FakeShell, List<IReadOnlyList<TakeOverMod>>, Task> play) => Headless.Run(async () =>
    {
        var shell = new FakeShell();
        var taken = new List<IReadOnlyList<TakeOverMod>>();
        var manager = new HookedManager { TakeOverPlan = plan, TakeOver = mods => { taken.Add(mods); return result; } };
        using var model = new RonMods.App.ViewModels.MainViewModel(manager, shell);
        await model.StartAsync();
        await play(model, shell, taken);
    });

    [Fact]
    public Task Without_anything_to_take_over_no_window_opens() => With(new([], []), new([], 0, [], []), async (model, shell, taken) =>
    {
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Equal(0, shell.TakeOverWindows);
        Assert.Contains("没有找到", model.ResultText);
        Assert.Empty(taken);
        Assert.Empty(shell.Errors);
    });

    [Fact]
    public Task What_was_found_instead_is_told() => With(new([], ["ReadyOrNot/Binaries/Win64/ue4ss/"]) { Unread = ["ReadyOrNot/Content/Paks/Locked"] }, new([], 0, [], []), async (model, shell, _) =>
    {
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Equal(0, shell.TakeOverWindows);
        Assert.Contains("UE4SS", model.ResultText);
        Assert.Contains(@"Paks\Locked", Assert.Single(shell.Errors).Message);
    });

    [Fact]
    public Task Nothing_to_put_back_is_not_promised() => With(new([Pak("A")], []), new([], 0, [], ["A：被占用"]), async (model, shell, _) =>
    {
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.DoesNotContain("放回", model.ResultText);
        Assert.Single(shell.Errors);
    });

    [Fact]
    public Task Closing_the_window_changes_nothing() => With(new([Pak("A")], []), new([], 0, [], []), async (model, shell, taken) =>
    {
        shell.TakeOver = _ => null;
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Equal(1, shell.TakeOverWindows);
        Assert.Empty(taken);
        Assert.Empty(shell.Errors);
    });

    [Fact]
    public Task What_failed_and_what_is_still_in_the_game_are_told_apart() => With(new([Pak("A"), Pak("B"), Pak("C")], []), new([Guid.NewGuid()], 1, ["B：坏了"], ["C：被占用"]) { CanBePutBack = true }, async (model, shell, taken) =>
    {
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Equal(3, Assert.Single(taken).Count);
        Assert.Contains("已接管 1 个", model.ResultText);
        Assert.Contains("有 1 个和 Mod 库里的内容相同", model.ResultText);
        Assert.Contains("放回游戏", model.ResultText);
        Assert.Collection(shell.Errors,
            e => { Assert.Contains("没有接管", e.Title); Assert.Contains("B：坏了", e.Message); },
            e => { Assert.Contains("没有移走", e.Title); Assert.Contains("C：被占用", e.Message); });
    });

    [Fact]
    public Task Cancelled_it_says_what_is_in_the_library() => With(new([Pak("A")], []), new([Guid.NewGuid()], 0, [], []) { Cancelled = true }, async (model, shell, _) =>
    {
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Contains("都没有移动", model.ResultText);
        Assert.Empty(shell.Errors);
    });
}
