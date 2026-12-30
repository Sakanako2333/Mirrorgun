using RonMods.Contracts;
using RonMods.Dialogs.Order;

namespace RonMods.Dialogs.Tests;

public sealed class SortTests
{
    private static Guid Id(int n) => new(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>Three mods with the same file, 1 lowest; an answer moves the winner right above the loser.</summary>
    internal static OrderProposal Plan(IReadOnlyList<OrderChoice> choices)
    {
        Guid[] before = [Id(1), Id(2), Id(3)];
        var order = before.ToList();
        var unmet = new List<OrderChoice>();
        foreach (var choice in choices.Reverse())
            if (order.IndexOf(choice.Winner) < order.IndexOf(choice.Loser)) { order.Remove(choice.Winner); order.Insert(order.IndexOf(choice.Loser) + 1, choice.Winner); }
        unmet.AddRange(choices.Where(c => order.IndexOf(c.Winner) < order.IndexOf(c.Loser)));
        OrderPair Pair(int a, int b)
        {
            var turned = order.IndexOf(Id(a)) > order.IndexOf(Id(b));
            var (loser, winner) = turned ? (Id(b), Id(a)) : (Id(a), Id(b));
            return new(loser, winner, choices.Contains(new(loser, winner)) ? OrderReason.Chosen : null, 1, 1, turned, ["Weapons.bank"]);
        }
        return new OrderProposal(Id(9), before, order, [Pair(1, 2), Pair(1, 3), Pair(2, 3)]) { Unmet = unmet };
    }

    internal static string Name(Guid id) => id == Id(1) ? "Weapon SFX Remastered in Ready Or Not" : id == Id(2) ? "Immersive Audio" : "Better Taser";

    [Fact]
    public void An_answer_shows_at_once_what_it_means_for_the_other_pairs()
    {
        var model = new SortViewModel(Plan, Name);
        Assert.False(model.ConfirmCommand.CanExecute(null));
        Assert.All(model.Pairs, p => Assert.True(p.FirstWins));
        Assert.Contains("一样", model.Result);

        // 1 above 3 puts it above 2 as well.
        model.Pairs[1].SecondWins = true;
        Assert.Equal([true, true, false], model.Pairs.Select(p => p.SecondWins));
        Assert.Contains("另外 1 对", model.SideEffect);
        Assert.Contains("有 2 对", model.Result);
        Assert.Equal("按你选的。", model.Pairs[1].Reason);
        Assert.Contains("“Better Taser”的 1 个文件，它一共有 1 个", model.Pairs[1].Covered);

        SortDecision? decision = null;
        model.CloseRequested += d => decision = d;
        model.ConfirmCommand.Execute(null);
        Assert.Equal([new OrderChoice(Id(3), Id(1))], decision!.Choices);
        Assert.Equal([Id(2), Id(3), Id(1)], decision.Proposal.Order);
    }

    [Fact(DisplayName = "坏了的话：排序窗口开着时比完了内容，有一对其实相同，再点别的一对窗口就出错")]
    public void A_pair_that_turns_out_to_be_the_same_meanwhile_does_no_harm()
    {
        var compared = false;
        var model = new SortViewModel(choices => Plan(choices) is var plan && compared ? plan with { Pairs = [.. plan.Pairs.Take(2)] } : plan, Name);
        compared = true;
        model.Pairs[0].SecondWins = true;
        model.Pairs[2].SecondWins = true;
        Assert.Equal(3, model.Pairs.Count);
        SortDecision? decision = null;
        model.CloseRequested += d => decision = d;
        model.ConfirmCommand.Execute(null);
        Assert.NotNull(decision);
    }

    [Fact]
    public void Changing_an_answer_back_replaces_it()
    {
        var model = new SortViewModel(Plan, Name);
        var told = 0;
        model.ConfirmCommand.CanExecuteChanged += (_, _) => told++;
        model.Pairs[2].SecondWins = true;
        // Nothing but the pair itself changed, and the button has to hear of it.
        Assert.Empty(model.SideEffect);
        Assert.True(told > 0 && model.ConfirmCommand.CanExecute(null));
        model.Pairs[2].FirstWins = true;
        Assert.Equal([true, true, true], model.Pairs.Select(p => p.FirstWins));
        Assert.False(model.ConfirmCommand.CanExecute(null));
    }

    [Fact]
    public void An_answer_stays_when_another_pair_is_answered()
    {
        var model = new SortViewModel(Plan, Name);
        SortDecision? decision = null;
        model.CloseRequested += d => decision = d;
        model.Pairs[0].SecondWins = true;
        model.Pairs[1].SecondWins = true;
        model.ConfirmCommand.Execute(null);
        Assert.Equal([new OrderChoice(Id(3), Id(1)), new OrderChoice(Id(2), Id(1))], decision!.Choices);
        Assert.Equal(["按你选的。", "按你选的。"], model.Pairs.Take(2).Select(p => p.Reason));
    }

    [Fact]
    public void A_total_that_cannot_be_right_is_not_shown()
    {
        var model = new SortViewModel(choices => Plan(choices) with { Pairs = [.. Plan(choices).Pairs.Select(p => p with { Shared = 7, LoserFiles = 3 })] }, Name);
        Assert.EndsWith("的 7 个文件。", model.Pairs[0].Covered);
    }

    [Fact]
    public void What_only_the_player_can_decide_comes_first_and_patches_last()
    {
        var model = new SortViewModel(SamplesSort.Plan, SamplesSort.Name);
        Assert.Contains("看你喜欢", model.Pairs[0].Reason);
        Assert.Contains("最少", model.Pairs[1].Reason);
        Assert.Contains("等于没装", model.Pairs[2].Reason);
        Assert.Contains("补丁", model.Pairs[3].Reason);
    }

    [Fact]
    public void Cancelling_gives_nothing()
    {
        var model = new SortViewModel(Plan, Name);
        var (closed, decision) = (false, (SortDecision?)new SortDecision(Plan([]), []));
        model.CloseRequested += d => (closed, decision) = (true, d);
        model.CancelCommand.Execute(null);
        Assert.True(closed);
        Assert.Null(decision);
    }
}
