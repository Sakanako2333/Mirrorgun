using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public sealed class OrderAdvisorTests
{
    private static Guid Id(int n) => new(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    private static OrderChoice Wins(int winner, int loser) => new(Id(loser), Id(winner));

    /// <summary>Mods 1, 2, 3, … in this order.</summary>
    private sealed class List(params int[] sizes)
    {
        private readonly List<ModConflict> _conflicts = [];
        public Dictionary<int, string> Names { get; } = [];
        public Dictionary<int, ModSource> Sources { get; } = [];
        public HashSet<int> Off { get; } = [];

        public List Share(int items, params int[] mods) => Add(ConflictKind.SameAsset, items, false, mods);

        public List Add(ConflictKind kind, int items, bool byName, params int[] mods)
        {
            _conflicts.Add(new ModConflict(kind, [.. mods.Order().Select(m => new ConflictParticipant(Id(m), $"Mod {m}", "x"))],
                [.. Enumerable.Range(0, items).Select(i => $"X/{_conflicts.Count}/{i}.uasset")], byName));
            return this;
        }

        public ManagerState State()
        {
            var ids = Enumerable.Range(1, sizes.Length).ToList();
            var rows = ids.Select(n => new ModRow(new ModPackage(Id(n), Names.GetValueOrDefault(n, $"Mod {n}"), $"M{n}", null, Sources.GetValueOrDefault(n) ?? new ModSource(null, null, null, null, null),
                DateTimeOffset.UnixEpoch, [], null), !Off.Contains(n), n, true, [], [])).ToList();
            var profile = new Profile(Id(999), "P", [.. ids.Select(Id)], ids.Where(n => !Off.Contains(n)).Select(Id).ToHashSet());
            return new ManagerState(null, new AppSettings(), "/lib", [profile], profile, rows,
                new ConflictReport(_conflicts, []) { Contents = ids.Where(n => sizes[n - 1] > 0).ToDictionary(Id, n => sizes[n - 1]) },
                new EnvironmentReport([], []), new DeploymentPreview([], []), []);
        }

        public OrderProposal Propose(params OrderChoice[] choices) => OrderAdvisor.Propose(State(), choices);
    }

    private static int[] Order(OrderProposal proposal) => [.. proposal.Order.Select(id => Enumerable.Range(1, 200).First(n => Id(n) == id))];

    [Fact]
    public void A_small_mod_goes_right_above_the_big_one_that_covers_it_and_nothing_else_moves()
    {
        var proposal = new List(10, 3, 200, 7).Share(10, 1, 3).Propose();
        Assert.Equal([2, 3, 1, 4], Order(proposal));
        var pair = Assert.Single(proposal.Pairs);
        Assert.Equal((Id(3), Id(1), OrderReason.Hidden, 10, 200, true), (pair.Loser, pair.Winner, pair.Reason, pair.Shared, pair.LoserFiles, pair.Turned));
        Assert.Equal(["X/0/0.uasset", "X/0/1.uasset", "X/0/2.uasset", "X/0/3.uasset", "X/0/4.uasset"], pair.Examples);
    }

    [Fact]
    public void A_partial_overlap_covers_the_mod_that_loses_less()
    {
        var pair = Assert.Single(new List(20, 200).Share(5, 1, 2).Propose().Pairs);
        Assert.Equal((Id(1), OrderReason.LessCovered, true), (pair.Winner, pair.Reason, pair.Turned));
    }

    [Fact]
    public void Twice_as_big_is_enough_to_go_below()
    {
        Assert.Equal(Id(1), Assert.Single(new List(10, 20).Share(4, 1, 2).Propose().Pairs).Winner);
        Assert.Null(Assert.Single(new List(10, 19).Share(4, 1, 2).Propose().Pairs).Reason);
    }

    [Theory]
    [InlineData(1, 1)]    // two whole Weapons.bank
    [InlineData(100, 150)]
    [InlineData(0, 40)]   // one could not be read
    public void Mods_that_are_about_equal_stay_as_they_are_until_the_player_says(int first, int second)
    {
        var list = new List(first, second).Share(1, 1, 2);
        var now = Assert.Single(list.Propose().Pairs);
        Assert.Equal((Id(2), null, false), (now.Winner, now.Reason, now.Turned));

        var chosen = Assert.Single(list.Propose(Wins(1, 2)).Pairs);
        Assert.Equal((Id(1), OrderReason.Chosen, true), (chosen.Winner, chosen.Reason, chosen.Turned));
    }

    [Fact]
    public void One_mod_against_several_goes_below_them_so_that_only_one_is_covered()
    {
        var proposal = new List(10, 10, 10, 10).Share(2, 1, 4).Share(3, 2, 4).Share(1, 3, 4).Propose();
        Assert.Equal([4, 1, 2, 3], Order(proposal));
        Assert.All(proposal.Pairs, p => Assert.Equal((Id(4), OrderReason.LessCovered), (p.Loser, p.Reason)));
    }

    [Fact]
    public void A_patch_goes_above_its_mod_even_when_it_is_the_bigger_one()
    {
        var list = new List(300, 20).Share(20, 1, 2);
        list.Names[1] = "Night Raid hotfix";
        list.Names[2] = "Night Raid";
        var pair = Assert.Single(list.Propose().Pairs);
        Assert.Equal((Id(1), OrderReason.Patch), (pair.Winner, pair.Reason));

        // The player said at the import that it is none.
        list.Sources[1] = new ModSource(null, null, null, null, null) { IsPatch = false };
        Assert.Equal((Id(2), OrderReason.Hidden), (list.Propose().Pairs[0].Winner, list.Propose().Pairs[0].Reason));

        // A patch for something else has nothing to say here.
        var other = new List(10, 10).Share(1, 1, 2);
        other.Names[1] = "Forest House patch";
        other.Names[2] = "Night Raid";
        Assert.Null(other.Propose().Pairs[0].Reason);
    }

    [Fact]
    public void What_the_order_does_not_decide_is_not_asked()
    {
        var list = new List(10, 100, 5, 50).Add(ConflictKind.SameAsset, 10, true, 1, 2).Add(ConflictKind.Patch, 3, false, 2, 3).Share(5, 3, 4);
        list.Off.Add(4);
        var proposal = list.Propose();
        Assert.Empty(proposal.Pairs);
        Assert.Equal(proposal.Before, proposal.Order);
    }

    [Fact]
    public void An_answer_beats_every_reason_and_takes_the_others_along()
    {
        // By size 1 is above 2 and 2 above 3. "3 beats 1" cannot be had together with both.
        var list = new List(5, 50, 500).Share(5, 1, 2).Share(50, 2, 3).Share(5, 1, 3);
        Assert.Equal([3, 2, 1], Order(list.Propose()));
        var proposal = list.Propose(Wins(3, 1));
        Assert.Contains(proposal.Pairs, p => (p.Loser, p.Winner, p.Reason) == (Id(1), Id(3), OrderReason.Chosen));
        Assert.Empty(proposal.Unmet);
    }

    [Fact]
    public void Of_answers_in_a_circle_the_last_one_in_the_list_is_dropped()
    {
        var list = new List(10, 10, 10).Share(1, 1, 2, 3);
        var proposal = list.Propose(Wins(1, 2), Wins(2, 3), Wins(3, 1));
        Assert.Equal([Wins(3, 1)], proposal.Unmet);
        Assert.Equal([3, 2, 1], Order(proposal));
        // A mod that was removed meanwhile.
        Assert.Equal([Wins(9, 1)], list.Propose(Wins(9, 1)).Unmet);
    }

    [Fact]
    public void Whatever_the_overlaps_are_the_result_is_an_order_with_the_answers_in_it_and_sorting_again_changes_nothing()
    {
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var count = random.Next(2, 14);
            var list = new List([.. Enumerable.Range(0, count).Select(_ => random.Next(0, 400))]);
            for (var i = random.Next(0, 20); i > 0; i--)
                list.Share(random.Next(1, 30), [.. Enumerable.Range(1, count).OrderBy(_ => random.Next()).Take(random.Next(2, Math.Min(count, 4) + 1))]);
            var pairs = list.Propose().Pairs;
            var choices = pairs.Where(_ => random.Next(3) == 0).Select(p => random.Next(2) == 0 ? new OrderChoice(p.Loser, p.Winner) : new OrderChoice(p.Winner, p.Loser)).ToArray();

            var proposal = list.Propose(choices);
            Assert.Equal(proposal.Before.Order(), proposal.Order.Order());
            var place = proposal.Order.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
            Assert.All(proposal.Pairs, p => Assert.True(place[p.Loser] < place[p.Winner]));
            Assert.All(choices.Except(proposal.Unmet), c => Assert.True(place[c.Loser] < place[c.Winner]));

            // Mods that share nothing keep their order among each other.
            var involved = pairs.SelectMany(p => new[] { p.Loser, p.Winner }).ToHashSet();
            Assert.Equal(proposal.Before.Where(id => !involved.Contains(id)), proposal.Order.Where(id => !involved.Contains(id)));

            var state = list.State();
            var again = OrderAdvisor.Propose(state with { ActiveProfile = state.ActiveProfile with { Order = list.Propose().Order } }, []);
            Assert.Equal(again.Before, again.Order);
        }
    }
}

public sealed class SortTests : TestBase
{
    [Fact]
    public async Task Sorting_saves_the_order_seen_and_can_be_undone_until_it_changes_again()
    {
        var a = W.Store.Seed("A", true, ("Weapons.bank", "a"));
        var b = W.Store.Seed("B", true, ("Weapons.bank", "b"));
        var c = W.Store.Seed("C", true, ("c.pak", "X/c"));
        await Start();
        await Apply();
        Assert.False(W.State.CanUndoSort);
        await Assert.ThrowsAsync<ManagerException>(M.UndoSortAsync);

        OrderChoice[] choices = [new(b.Id, a.Id)];
        await M.SortAsync(M.PlanOrder(choices), choices);
        Assert.Equal([b.Id, a.Id, c.Id], W.Store.ActiveProfile.Order);
        Assert.True(W.State.PendingChanges > 0);
        Assert.True(W.State.CanUndoSort);

        await M.UndoSortAsync();
        Assert.Equal([a.Id, b.Id, c.Id], W.Store.ActiveProfile.Order);
        Assert.False(W.State.CanUndoSort);
        Assert.Equal(0, W.State.PendingChanges);

        await M.SortAsync(M.PlanOrder(choices), choices);
        await M.SetOrderAsync([c.Id, b.Id, a.Id]);
        Assert.False(W.State.CanUndoSort);
        await Assert.ThrowsAsync<ManagerException>(M.UndoSortAsync);
        Assert.Equal([c.Id, b.Id, a.Id], W.Store.ActiveProfile.Order);
    }

    [Fact]
    public async Task What_the_player_did_not_see_is_not_done()
    {
        var a = W.Store.Seed("A", true, ("Weapons.bank", "a"));
        var b = W.Store.Seed("B", true, ("Weapons.bank", "b"));
        await Start();
        OrderChoice[] choices = [new(b.Id, a.Id)];
        var seen = M.PlanOrder(choices);
        await M.SetEnabledAsync([b.Id], false);
        await M.SetOrderAsync([b.Id, a.Id]);
        await Assert.ThrowsAsync<PlanChangedException>(() => M.SortAsync(seen, choices));
        Assert.Equal([b.Id, a.Id], W.Store.ActiveProfile.Order);
        Assert.False(W.State.CanUndoSort);
    }
}
