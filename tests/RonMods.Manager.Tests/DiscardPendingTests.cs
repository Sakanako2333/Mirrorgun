using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public sealed class DiscardPendingTests : TestBase
{
    [Fact]
    public async Task Enable_disable_and_reorder_can_be_cancelled_without_touching_game_files()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", false, ("b.pak", "X/b"));
        await Start();
        await Apply();

        Assert.False(W.State.Preview.NeedsApply);
        Assert.False(W.State.CanDiscardPending);

        await M.SetEnabledAsync([a.Id], false);
        await M.SetEnabledAsync([b.Id], true);
        await M.SetOrderAsync([b.Id, a.Id]);

        Assert.True(W.State.Preview.NeedsApply);
        Assert.True(W.State.CanDiscardPending);

        var appliesBefore = W.Engine.Applies;
        var result = await M.DiscardPendingAsync();

        Assert.True(result.Reverted);
        Assert.Null(result.SwitchedBackTo);
        Assert.False(result.StillPending);
        Assert.Equal(appliesBefore, W.Engine.Applies);
        Assert.False(W.State.Preview.NeedsApply);
        Assert.False(W.State.CanDiscardPending);
        Assert.True(W.Row(a).Enabled);
        Assert.False(W.Row(b).Enabled);
        Assert.Equal([a.Id, b.Id], W.State.ActiveProfile.Order);
    }

    [Fact]
    public async Task Cancelling_after_switching_profile_switches_back_without_overwriting_other_profile()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", false, ("b.pak", "X/b"));
        await Start();
        await Apply();

        var originalProfile = W.State.ActiveProfile;
        var other = await M.CreateProfileAsync("Other", copyCurrent: false);
        await M.SwitchProfileAsync(other.Id);
        await M.SetEnabledAsync([b.Id], true);
        // Switch back to clean baseline so Other is a pre-existing saved profile with only B enabled.
        await M.SwitchProfileAsync(originalProfile.Id);
        Assert.False(W.State.Preview.NeedsApply);

        // Now switch to Other -> pending changes appear.
        await M.SwitchProfileAsync(other.Id);
        Assert.True(W.State.Preview.NeedsApply);
        Assert.True(W.State.CanDiscardPending);

        var result = await M.DiscardPendingAsync();

        Assert.True(result.Reverted);
        Assert.Equal(originalProfile.Name, result.SwitchedBackTo);
        Assert.False(result.StillPending);
        Assert.Equal(originalProfile.Id, W.State.ActiveProfile.Id);
        Assert.False(W.State.Preview.NeedsApply);

        // Other profile's saved configuration must stay completely intact!
        var savedOther = W.State.Profiles.Single(p => p.Id == other.Id);
        Assert.Equal([b.Id], savedOther.Enabled.ToArray());
    }

    [Fact]
    public async Task Cancelling_after_importing_and_auto_enabling_disables_mod_but_keeps_it_in_library()
    {
        var existing = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();

        var staging = W.Store.CreateStagingFolder();
        File.WriteAllText(Path.Combine(staging, "n.pak"), "X/n");
        var added = W.Store.AddMod(staging, "NewMod", "1.0", new ModSource("new.zip", null, null, null, null),
            [new ModFile("n.pak", FileKind.Pak, Target($"{GameFolders.ManagedPaks}/n.pak"), 3, true)], enable: true);
        // Trigger state rebuild after adding a newly enabled mod.
        await M.RefreshAsync(Ct);

        Assert.True(W.State.Preview.NeedsApply);
        Assert.True(W.State.CanDiscardPending);

        var result = await M.DiscardPendingAsync();

        Assert.True(result.Reverted);
        Assert.False(result.StillPending);
        Assert.Contains(W.Store.Mods, m => m.Id == added.Id);
        Assert.False(W.Row(added).Enabled);
        Assert.True(W.Row(existing).Enabled);
    }

    [Fact]
    public async Task Unapplied_changes_from_before_session_start_do_not_offer_cancel_until_edited_in_this_session()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", false, ("b.pak", "X/b"));
        // Start with A already enabled in profile, not yet applied to game (simulates reopening app after unapplied edit).
        await Start();

        Assert.True(W.State.Preview.NeedsApply);
        Assert.False(W.State.CanDiscardPending);

        // Now toggle B in this session -> Cancel becomes available and reverts B only, while A remains pending.
        await M.SetEnabledAsync([b.Id], true);
        Assert.True(W.State.CanDiscardPending);

        var result = await M.DiscardPendingAsync();
        Assert.True(result.Reverted);
        Assert.True(result.StillPending);
        Assert.True(W.Row(a).Enabled);
        Assert.False(W.Row(b).Enabled);
        Assert.False(W.State.CanDiscardPending);
    }

    [Fact]
    public async Task Pure_external_drift_cannot_be_cancelled()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();

        var installedTarget = W.Engine.Installed.Keys.Single();
        W.Engine.Drift.Add(new DriftedFile(installedTarget, DriftKind.Changed, a.Name) { FixedByApply = true });
        await M.RefreshAsync(Ct);

        Assert.True(W.State.Preview.NeedsApply);
        Assert.False(W.State.CanDiscardPending);
    }

    [Fact]
    public async Task Discard_clears_can_undo_sort_and_reverts_group_toggle()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", true, ("b.pak", "X/a"));
        await Start();
        await Apply();

        var proposal = M.PlanOrder([new OrderChoice(b.Id, a.Id)]);
        await M.SortAsync(proposal, [new OrderChoice(b.Id, a.Id)]);
        Assert.True(W.State.CanUndoSort);
        Assert.Equal([b.Id, a.Id], W.State.ActiveProfile.Order);

        var group = await M.CreateGroupAsync("G", [a.Id, b.Id]);
        await M.SetGroupEnabledAsync(group.Id, false);
        Assert.True(W.State.CanDiscardPending);
        Assert.False(W.Row(a).Enabled);
        Assert.False(W.Row(b).Enabled);

        var result = await M.DiscardPendingAsync();
        Assert.True(result.Reverted);
        Assert.False(result.StillPending);
        Assert.False(W.State.CanUndoSort);
        Assert.True(W.Row(a).Enabled);
        Assert.True(W.Row(b).Enabled);
        Assert.Equal([a.Id, b.Id], W.State.ActiveProfile.Order);
    }

    [Fact]
    public async Task Discard_restores_mod_config_choices_back_to_baseline()
    {
        await Start();
        var staging = W.Store.CreateStagingFolder();
        File.WriteAllText(Path.Combine(staging, "opt1.pak"), "X/1");
        File.WriteAllText(Path.Combine(staging, "opt2.pak"), "X/2");
        var choice = new ModChoice("c1", "Style", SelectionMode.ExactlyOne,
        [
            new ModOption("o1", "Light", ["opt1.pak"], Picked: true),
            new ModOption("o2", "Dark", ["opt2.pak"], Picked: false),
        ]);
        var mod = W.Store.AddMod(staging, "Styled", "1.0", new ModSource("styled.zip", null, null, null, null),
        [
            new ModFile("opt1.pak", FileKind.Pak, Target($"{GameFolders.ManagedPaks}/opt1.pak"), 3, Selected: true),
            new ModFile("opt2.pak", FileKind.Pak, Target($"{GameFolders.ManagedPaks}/opt2.pak"), 3, Selected: false) { Kept = true },
        ], enable: true, choices: [choice]);
        await M.RefreshAsync(Ct);
        await Apply();

        await M.ChooseConfigAsync(mod.Id, "c1", ["o2"]);
        Assert.True(W.State.Preview.NeedsApply);
        Assert.True(W.State.CanDiscardPending);
        Assert.Equal(["o2"], W.Row(mod).Mod.Choices[0].Picked.ToArray());

        var result = await M.DiscardPendingAsync();
        Assert.True(result.Reverted);
        Assert.False(result.StillPending);
        Assert.Equal(["o1"], W.Row(mod).Mod.Choices[0].Picked.ToArray());
    }

    [Fact]
    public async Task Full_reset_refreshes_baseline_so_cancel_does_not_re_enable_previous_profile()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();

        var plan = await M.PlanFullResetAsync(Ct);
        await M.FullResetAsync(plan.ExtraFiles, null, Ct);

        Assert.False(W.State.CanDiscardPending);
        Assert.False(W.Row(a).Enabled);
    }

    [Fact]
    public async Task Discard_never_re_enables_a_mod_that_became_untrusted()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        await Apply();

        // Disable A, then mark it as requiring trust (simulates an untrusted DLL addition).
        await M.SetEnabledAsync([a.Id], false);
        var untrustedFile = new ModFile("x.dll", FileKind.GameDll, Target($"{GameFolders.Binaries}/x.dll"), 10, true);
        W.Store.UpdateMod(W.Store.Mods.Single(m => m.Id == a.Id) with
        {
            Source = new ModSource("a.zip", null, null, null, null) { Untrusted = true },
            Files = [.. W.Store.Mods.Single(m => m.Id == a.Id).Files, untrustedFile],
        });
        await M.RefreshAsync(Ct);

        // Restoring A would violate NeedsTrust, so Discard must refuse to re-enable A.
        Assert.False(W.State.CanDiscardPending);
        Assert.False(W.Row(a).Enabled);
    }

    [Fact]
    public async Task Switching_choice_and_manually_reverting_to_default_returns_cancel_to_disabled()
    {
        // Seed mod A enabled before session start (unapplied) so NeedsApply stays true throughout.
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        var staging = W.Store.CreateStagingFolder();
        File.WriteAllText(Path.Combine(staging, "opt1.pak"), "X/1");
        File.WriteAllText(Path.Combine(staging, "opt2.pak"), "X/2");
        var choice = new ModChoice("c1", "Style", SelectionMode.ExactlyOne,
        [
            new ModOption("o1", "Light", ["opt1.pak"], Picked: true),
            new ModOption("o2", "Dark", ["opt2.pak"], Picked: false),
        ]);
        var styled = W.Store.AddMod(staging, "Styled", "1.0", new ModSource("styled.zip", null, null, null, null),
        [
            new ModFile("opt1.pak", FileKind.Pak, Target($"{GameFolders.ManagedPaks}/opt1.pak"), 3, Selected: true),
            new ModFile("opt2.pak", FileKind.Pak, Target($"{GameFolders.ManagedPaks}/opt2.pak"), 3, Selected: false) { Kept = true },
        ], enable: true, choices: [choice]);
        await Start();

        Assert.True(W.State.Preview.NeedsApply);
        Assert.False(W.State.CanDiscardPending);

        // Switching to o2 enables Cancel; manually switching back to default o1 must return CanDiscardPending to false
        // even though the profile now explicitly stores o1 whereas baseline had no explicit override entry.
        await M.ChooseConfigAsync(styled.Id, "c1", ["o2"]);
        Assert.True(W.State.CanDiscardPending);

        await M.ChooseConfigAsync(styled.Id, "c1", ["o1"]);
        Assert.False(W.State.CanDiscardPending);
    }
}
