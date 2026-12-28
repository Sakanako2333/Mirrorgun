namespace RonMods.EndToEnd.Tests;

public sealed class OrderScenarios
{
    private const string WeaponsBank = $"{GameFolders.Fmod}/Weapons.bank";
    private static string WeaponsKey => Oracle.KeyOf(TargetRoot.Game, WeaponsBank);

    [Fact(DisplayName = "坏了的话：两个枪声 mod 换了顺序，听到的还是旧的那个，或原版枪声找不回来")]
    public async Task Two_mods_replace_the_same_bank()
    {
        await using var world = await World.CreateAsync();
        var a = await world.ImportAsync("gunsounds-a");
        var b = await world.ImportAsync("gunsounds-b");
        var bankA = world.Sandbox.Archive("gunsounds-a").Entry("Weapons.bank").Data;
        var bankB = world.Sandbox.Archive("gunsounds-b").Entry("Weapons.bank").Data;
        await world.EnableAsync(a, b);
        await world.OrderLastAsync(a, b);
        await world.ApplyAsync();
        Assert.True(world.Snapshot().Find(WeaponsKey)!.SameBytes(bankB));
        var conflict = Assert.Single(world.State.Conflicts.Conflicts, c => c.Kind == ConflictKind.SameTarget);
        Assert.Equal(b.Id, conflict.Participants[^1].ModId);
        Assert.Contains(b.Name, world.Row(a).OverriddenBy);
        Assert.Contains(a.Name, world.Row(b).Overrides);

        await world.OrderLastAsync(b, a);
        Assert.True(world.State.PendingChanges > 0, "The order changed but nothing is pending.");
        await world.ApplyAsync();
        Assert.True(world.Snapshot().Find(WeaponsKey)!.SameBytes(bankA));

        await world.DisableAsync(a);
        await world.ApplyAsync();
        Assert.True(world.Snapshot().Find(WeaponsKey)!.SameBytes(bankB));
        Assert.Empty(world.State.Conflicts.Conflicts);

        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：冲突提示说 A 生效，游戏里却是 B")]
    public async Task Same_asset_winner_follows_the_order_unless_the_name_decides()
    {
        await using var world = await World.CreateAsync();
        var a = await world.ImportAsync("hud-a");
        var b = await world.ImportAsync("hud-b");
        var plain = await world.ImportAsync("hud-c");
        await world.DisableAsync(plain);
        await world.EnableAsync(a, b);

        ModConflict Hud() => Assert.Single(world.State.Conflicts.Conflicts, c => c.Kind == ConflictKind.SameAsset && c.Items.Contains(ModArchiveCatalog.HudAsset));
        foreach (var (first, last) in new[] { (a, b), (b, a) })
        {
            await world.OrderLastAsync(first, last);
            Assert.Equal([first.Id, last.Id], Hud().Participants.Select(p => p.ModId!.Value));
            Assert.False(Hud().DecidedByFileName);
            await world.ApplyAsync();
            Assert.Equal(last.Id, Hud().Participants[^1].ModId);
        }

        // Without _P the pak loses against both, wherever it is in the list.
        await world.DisableAsync(b);
        await world.EnableAsync(plain);
        foreach (var order in new[] { new[] { a, plain }, [plain, a] })
        {
            await world.OrderLastAsync(order);
            Assert.Equal(a.Id, Hud().Participants[^1].ModId);
            Assert.True(Hud().DecidedByFileName);
            Assert.Contains(a.Name, world.Row(plain).OverriddenBy);
            await world.ApplyAsync();
        }
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：切换配置方案后，游戏里还留着另一套方案的 mod")]
    public async Task Switching_profiles_switches_the_game()
    {
        await using var world = await World.CreateAsync();
        var bank = await world.ImportAsync("gunsounds-b");
        var menu = await world.ImportAsync("menu");
        var voice = await world.ImportAsync("voice-judge");
        await world.EnableAsync(bank, menu, voice);
        var first = world.State.ActiveProfile;
        await world.ApplyAsync();
        var modded = world.Snapshot();

        var empty = await world.Manager.CreateProfileAsync("干净", copyCurrent: false);
        await world.Manager.SwitchProfileAsync(empty.Id);
        await world.StateShowsAsync(s => s.ActiveProfile.Id == empty.Id, "the new profile");
        world.AssertUnchangedSince(modded, "switching the profile without applying");
        await world.ApplyAsync();
        world.AssertPristine("an empty profile");

        await world.EnableAsync(menu);
        await world.ApplyAsync();
        await world.Manager.SwitchProfileAsync(first.Id);
        await world.ApplyAsync();
        world.AssertUnchangedSince(modded, "back to the first profile");

        await world.Manager.DeleteProfileAsync(empty.Id);
        await world.RestartAppAsync();
        Assert.Equal(first.Id, world.State.ActiveProfile.Id);
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：点了启动，游戏却是用旧的 mod 开的")]
    public async Task Launch_applies_first()
    {
        await using var world = await World.CreateAsync();
        var mod = await world.ImportAsync("menu");
        await world.EnableAsync(mod);
        await world.Manager.ApplyAndLaunchAsync(null, World.Ct);
        Assert.Equal(1, world.App.Locator.Launches);
        world.AssertApplied("after apply and launch");
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：自动排序里选了 A，应用后游戏里还是 B，或撤销后回不去")]
    public async Task Sorting_brings_the_chosen_bank_into_the_game()
    {
        await using var world = await World.CreateAsync();
        var a = await world.ImportAsync("gunsounds-a");
        var b = await world.ImportAsync("gunsounds-b");
        var hud = await world.ImportAsync("hud-a");
        var hudB = await world.ImportAsync("hud-b");
        await world.EnableAsync(a, b, hud, hudB);
        await world.OrderLastAsync(a, b);
        await world.ApplyAsync();
        var bankA = world.Sandbox.Archive("gunsounds-a").Entry("Weapons.bank").Data;
        var bankB = world.Sandbox.Archive("gunsounds-b").Entry("Weapons.bank").Data;
        var before = world.State.ActiveProfile.Order;
        Assert.Equal(2, world.Manager.PlanOrder([]).Pairs.Count);

        OrderChoice[] choices = [new(b.Id, a.Id), new(hudB.Id, hud.Id)];
        await world.Manager.SortAsync(world.Manager.PlanOrder(choices), choices);
        Assert.True(world.Snapshot().Find(WeaponsKey)!.SameBytes(bankB), "Sorting alone must not touch the game.");
        await world.ApplyAsync();
        Assert.True(world.Snapshot().Find(WeaponsKey)!.SameBytes(bankA));
        Assert.Contains(hudB.Name, world.Row(hud).Overrides);

        await world.Manager.UndoSortAsync();
        Assert.Equal(before, world.State.ActiveProfile.Order);
        await world.ApplyAsync();
        Assert.True(world.Snapshot().Find(WeaponsKey)!.SameBytes(bankB));
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }
}
