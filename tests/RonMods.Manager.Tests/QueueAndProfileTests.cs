using System.Collections.Concurrent;
using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class QueueAndProfileTests : TestBase
{
    [Fact]
    public async Task Profile_names_are_trimmed_and_unique_and_the_last_profile_stays()
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        var first = W.State.ActiveProfile;

        await Assert.ThrowsAsync<ManagerException>(() => M.CreateProfileAsync("   ", false));
        await Assert.ThrowsAsync<ManagerException>(() => M.CreateProfileAsync(" " + first.Name + " ", false));
        await Assert.ThrowsAsync<ManagerException>(() => M.DeleteProfileAsync(first.Id));

        var copy = await M.CreateProfileAsync("  Coop  ", true);
        Assert.Equal("Coop", copy.Name);
        Assert.Contains(a.Id, copy.Enabled);
        Assert.Equal(first.Id, W.State.ActiveProfile.Id);
        var empty = await M.CreateProfileAsync("Vanilla", false);
        Assert.Empty(empty.Enabled);

        await Assert.ThrowsAsync<ManagerException>(() => M.RenameProfileAsync(empty.Id, "coop"));
        await M.RenameProfileAsync(empty.Id, " vanilla ");
        Assert.Contains(W.State.Profiles, p => p.Name == "vanilla");

        await M.SwitchProfileAsync(empty.Id);
        Assert.Equal(empty.Id, W.State.ActiveProfile.Id);
        Assert.False(W.Row(a).Enabled);
        Assert.Equal(0, W.State.PendingChanges);

        // The store refuses to delete the active profile, so the switch has to come first.
        W.Probe.Clear();
        await M.DeleteProfileAsync(empty.Id);
        Assert.Equal(["store.SetActiveProfile", "store.DeleteProfile"], W.Probe.Calls.Where(c => c.StartsWith("store.", StringComparison.Ordinal) && c.EndsWith("Profile", StringComparison.Ordinal)));
        Assert.NotEqual(empty.Id, W.State.ActiveProfile.Id);
        Assert.Equal(2, W.State.Profiles.Count);
        Assert.Contains(W.State.Profiles, p => p.Id == W.State.ActiveProfile.Id);
        await Assert.ThrowsAsync<ManagerException>(() => M.SwitchProfileAsync(empty.Id));
    }

    [Fact]
    public async Task List_edits_validate_their_input()
    {
        var a = W.Store.Seed("A", false, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", false, ("b.pak", "X/b"));
        await Start();

        await Assert.ThrowsAsync<ManagerException>(() => M.SetEnabledAsync([a.Id, Guid.NewGuid()], true));
        Assert.False(W.Row(a).Enabled);
        await Assert.ThrowsAsync<ManagerException>(() => M.RenameModAsync(a.Id, "  "));
        await Assert.ThrowsAsync<ManagerException>(() => M.RemoveModAsync(Guid.NewGuid(), Ct));

        // An order made from an older list: unknown ids are dropped, missing mods keep their place at the end.
        await M.SetOrderAsync([Guid.NewGuid(), b.Id, b.Id]);
        Assert.Equal([b.Id, a.Id], W.State.Mods.Select(r => r.Mod.Id));
        Assert.Equal([b.Id, a.Id], W.Store.ActiveProfile.Order);

        await M.RenameModAsync(a.Id, " New name ");
        await M.SetNotesAsync(a.Id, "note");
        Assert.Equal("New name", W.Row(a).Mod.Name);
        Assert.Equal("note", W.Row(a).Mod.Notes);
        await M.SetNotesAsync(a.Id, " ");
        Assert.Null(W.Row(a).Mod.Notes);
    }

    [Fact]
    public async Task Fifty_mixed_calls_at_once_run_one_at_a_time_in_call_order()
    {
        var mods = Enumerable.Range(0, 6).Select(i => W.Store.Seed("M" + i, false, ($"m{i}.pak", $"X/{i}"))).ToArray();
        await Start();
        var events = new ConcurrentQueue<ManagerState>();
        var mismatch = false;
        M.StateChanged += (_, state) =>
        {
            mismatch |= !ReferenceEquals(state, M.State);
            events.Enqueue(state);
        };
        W.Probe.Clear();

        var expectedEnabled = new HashSet<Guid>();
        var expectedCalls = new List<string>();
        var tasks = new List<Task>();
        for (var i = 0; i < 50; i++)
        {
            var mod = mods[i % mods.Length];
            switch (i % 5)
            {
                case 0: tasks.Add(M.SetEnabledAsync([mod.Id], true)); expectedEnabled.Add(mod.Id); expectedCalls.Add("store.SaveProfile"); break;
                case 1: tasks.Add(M.ApplyAsync(null, Ct)); break;
                case 2: tasks.Add(M.SetNotesAsync(mod.Id, "n" + i)); expectedCalls.Add("store.UpdateMod"); break;
                case 3: tasks.Add(M.SetEnabledAsync([mod.Id], false)); expectedEnabled.Remove(mod.Id); expectedCalls.Add("store.SaveProfile"); break;
                default: tasks.Add(M.SetOrderAsync(mods.Select(m => m.Id).Reverse().ToArray())); expectedCalls.Add("store.SaveProfile"); break;
            }
        }
        await Task.WhenAll(tasks);

        Assert.False(W.Probe.Overlapped);
        Assert.False(mismatch);
        Assert.Equal(expectedCalls, W.Probe.Calls.Where(c => c is "store.SaveProfile" or "store.UpdateMod"));
        Assert.Equal(50, events.Count);
        Assert.Same(events.Last(), M.State);
        Assert.True(expectedEnabled.SetEquals(W.Store.ActiveProfile.Enabled));
        Assert.True(expectedEnabled.SetEquals(W.State.Mods.Where(r => r.Enabled).Select(r => r.Mod.Id)));
        Assert.Equal(mods.Select(m => m.Id).Reverse(), W.State.Mods.Select(r => r.Mod.Id));

        // Edits came after the last apply, so the state must say exactly what a fresh look says.
        var last = events.Last();
        var fresh = await M.RefreshAsync(Ct);
        Assert.Equal(fresh.PendingChanges, last.PendingChanges);
        Assert.Equal(fresh.Mods.Select(r => (r.Mod.Id, r.Enabled, r.Applied)), last.Mods.Select(r => (r.Mod.Id, r.Enabled, r.Applied)));
    }

    [Theory]
    [InlineData("store.SaveProfile")]
    [InlineData("store.SaveSettings")]
    [InlineData("store.UpdateMod")]
    [InlineData("store.RemoveMod")]
    [InlineData("store.CreateStagingFolder")]
    [InlineData("store.AddMod")]
    [InlineData("archives.List")]
    [InlineData("archives.Extract")]
    [InlineData("analyzer.Analyze")]
    [InlineData("analyzer.Resolve")]
    [InlineData("locator.IsGameRunning")]
    [InlineData("locator.FromFolder")]
    [InlineData("locator.Launch")]
    [InlineData("engine.Apply")]
    [InlineData("engine.RestoreAll")]
    [InlineData("engine.Preview")]
    [InlineData("engine.ManagedTargets")]
    [InlineData("planner.Plan")]
    [InlineData("inspector.Inspect")]
    [InlineData("detector.Detect")]
    [InlineData("pak.Read")]
    public async Task A_failure_at_any_dependency_is_reported_and_leaves_state_store_and_game_in_agreement(string failAt)
    {
        var a = W.Store.Seed("A", true, ("a.pak", "X/a"));
        var b = W.Store.Seed("B", false, ("b.pak", "X/b"), ("Weapons.bank", "bank"));
        var c = W.Store.Seed("C", true, ("c.pak", "X/c"));
        await Start();
        await Apply();
        var archive = W.Archive("New.zip", ("n.pak", "X/n"));
        W.Probe.FailAt = failAt;

        var steps = new Func<Task>[]
        {
            () => M.SetEnabledAsync([b.Id], true),
            () => M.SetNotesAsync(a.Id, "x"),
            () => M.ApplyAsync(null, Ct),
            async () =>
            {
                await using var session = await M.BeginImportAsync([archive], Ct);
                await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
            },
            () => M.ApplyAndLaunchAsync(null, Ct),
            () => M.RemoveModAsync(c.Id, Ct),
            () => M.RefreshAsync(Ct),
            () => M.RestoreAllAsync(null, Ct),
        };
        foreach (var step in steps)
        {
            try
            {
                await step();
            }
            catch (ManagerException error)
            {
                Assert.False(string.IsNullOrWhiteSpace(error.Message));
                Assert.NotNull(error.InnerException);
            }

            // Whatever happened, the published state describes the store as it is now.
            var state = M.State!;
            var stored = W.Store.Mods.ToDictionary(m => m.Id);
            Assert.Equal(stored.Count, state.Mods.Count);
            Assert.All(state.Mods, r => Assert.Equal(stored[r.Mod.Id], r.Mod));
            Assert.True(W.Store.ActiveProfile.Enabled.SetEquals(state.Mods.Where(r => r.Enabled).Select(r => r.Mod.Id)));
            Assert.Equal(W.Store.Settings, state.Settings);
        }

        // And once the dependency works again, a fresh look finds nothing the last state got wrong about the game.
        var last = M.State!;
        W.Probe.FailAt = null;
        var fresh = await M.RefreshAsync(Ct);
        if (failAt is "engine.Preview" or "engine.ManagedTargets" or "planner.Plan")
            Assert.NotEmpty(last.Notices);
        else
        {
            Assert.Equal(fresh.PendingChanges, last.PendingChanges);
            Assert.Equal(fresh.Mods.Select(r => (r.Mod.Id, r.Enabled, r.Applied)), last.Mods.Select(r => (r.Mod.Id, r.Enabled, r.Applied)));
        }
        Assert.False(Directory.Exists(W.Store.StagingRoot) && Directory.GetFileSystemEntries(W.Store.StagingRoot).Length > 0);
        Assert.False(W.Probe.Overlapped);
    }

    /// <summary>A UI thread stand-in: callbacks run one after another on one dedicated thread.</summary>
    private sealed class PumpContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback, object?)> _queue = [];
        public Thread Thread { get; }

        public PumpContext()
        {
            Thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                foreach (var (callback, state) in _queue.GetConsumingEnumerable()) callback(state);
            }) { IsBackground = true };
            Thread.Start();
        }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public Task Run(Func<Task> work)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(async _ =>
            {
                try { await work(); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
            }, null);
            return done.Task;
        }

        public void Dispose() => _queue.CompleteAdding();
    }

    [Fact]
    public async Task With_a_ui_context_work_runs_elsewhere_and_events_arrive_on_it_in_order()
    {
        var a = W.Store.Seed("A", false, ("a.pak", "X/a"));
        using var ui = new PumpContext();
        var eventThreads = new List<int>();
        var events = new List<ManagerState>();
        var token = Ct;

        await ui.Run(async () =>
        {
            M.StateChanged += (_, state) =>
            {
                eventThreads.Add(Environment.CurrentManagedThreadId);
                events.Add(state);
            };
            var started = await M.StartAsync(token);
            // By the time the awaiting UI code continues, the event for this operation has been delivered.
            Assert.Same(started, events.Last());

            var pending = new List<Task>();
            for (var i = 0; i < 10; i++) pending.Add(M.SetEnabledAsync([a.Id], i % 2 == 0));
            pending.Add(M.ApplyAsync(new Progress<OperationProgress>(_ => { }), token));
            await Task.WhenAll(pending);
            await Assert.ThrowsAsync<ManagerException>(() => M.RenameModAsync(a.Id, ""));
            Assert.Equal(ui.Thread.ManagedThreadId, Environment.CurrentManagedThreadId);
        });

        Assert.Equal(12, events.Count);
        Assert.All(eventThreads, id => Assert.Equal(ui.Thread.ManagedThreadId, id));
        Assert.Same(events.Last(), M.State);
        Assert.Equal(Enumerable.Range(0, 10).Select(i => i % 2 == 0), events.Skip(1).Take(10).Select(s => s.Mods[0].Enabled));
        Assert.DoesNotContain(ui.Thread.ManagedThreadId, W.Probe.Threads);
        Assert.Equal(0, W.Engine.Applies);
    }
}
