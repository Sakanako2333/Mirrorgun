using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

/// <summary>
/// The list can be shown with the winners at the top. What counts is the load order the manager gets: a mistake there
/// means that another mod wins in the game than the one the player sees winning.
/// </summary>
public class ListDirectionTests
{
    private readonly FakeShell _shell = new();

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(bool highestFirst, DemoOptions? options = null)
    {
        var manager = new HookedManager(options);
        await manager.StartAsync(TestContext.Current.CancellationToken);
        if (highestFirst) await manager.UpdateSettingsAsync(s => s with { HighestPriorityFirst = true });
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        manager.Calls.Clear();
        Assert.Equal(highestFirst, model.HighestPriorityFirst);
        return (model, manager);
    }

    private static List<Guid> Order(HookedManager manager) => [.. manager.State!.ActiveProfile.Order];
    private static List<Guid> Shown(MainViewModel model) => [.. model.Rows.Select(r => r.Id)];

    private static void SelectAt(MainViewModel model, params int[] indexes)
    {
        using (model.Selection.BatchUpdate())
        {
            model.Selection.Clear();
            foreach (var index in indexes) model.Selection.Select(index);
        }
    }

    /// <summary>The definition everything else is held against: the last of the load order wins and is at the end the player was told.</summary>
    private static void AssertShownAsStored(MainViewModel model, HookedManager manager)
    {
        var order = Order(manager);
        if (model.HighestPriorityFirst) order.Reverse();
        Assert.Equal(order, Shown(model));
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public Task Turning_the_list_changes_the_screen_but_never_the_order(bool highestFirst) => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(highestFirst);
        var order = Order(manager);
        AssertShownAsStored(model, manager);
        SelectAt(model, 1, 4, 5);
        var selected = model.SelectedRows.Select(r => r.Id).ToHashSet();

        await (highestFirst ? model.ShowLowestFirstCommand : model.ShowHighestFirstCommand).ExecuteAsync(null);

        Assert.Equal(!highestFirst, model.HighestPriorityFirst);
        AssertShownAsStored(model, manager);
        Assert.Equal(order, Order(manager));
        Assert.Equal(selected, model.SelectedRows.Select(r => r.Id).ToHashSet());
        Assert.Equal(["UpdateSettings"], manager.Calls);
        Assert.Equal(!highestFirst, manager.State!.Settings.HighestPriorityFirst);
    });

    /// <summary>All numbers are places on screen; the expected ones are the first six rows afterwards.</summary>
    [Theory]
    [InlineData(false, "MoveUp", new[] { 1, 3 }, new[] { 1, 0, 3, 2, 4, 5 })]
    [InlineData(false, "MoveDown", new[] { 1, 3 }, new[] { 0, 2, 1, 4, 3, 5 })]
    [InlineData(false, "MoveToTop", new[] { 2, 4 }, new[] { 2, 4, 0, 1, 3, 5 })]
    [InlineData(true, "MoveUp", new[] { 1, 3 }, new[] { 1, 0, 3, 2, 4, 5 })]
    [InlineData(true, "MoveDown", new[] { 1, 3 }, new[] { 0, 2, 1, 4, 3, 5 })]
    [InlineData(true, "MoveToTop", new[] { 2, 4 }, new[] { 2, 4, 0, 1, 3, 5 })]
    public Task Moving_means_what_the_player_sees(bool highestFirst, string move, int[] selected, int[] expected) => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(highestFirst);
        var seen = Shown(model);
        SelectAt(model, selected);
        await (move switch { "MoveUp" => model.MoveUpCommand, "MoveDown" => model.MoveDownCommand, _ => model.MoveToTopCommand }).ExecuteAsync(null);

        List<Guid> wanted = [.. expected.Select(i => seen[i]), .. seen.Skip(6)];
        Assert.Equal(wanted, Shown(model));
        if (highestFirst) wanted.Reverse();
        Assert.Equal(wanted, Order(manager));
        Assert.Equal(["SetOrder"], manager.Calls);
    });

    [Theory]
    [InlineData(false), InlineData(true)]
    public Task The_ends_of_the_list_are_the_ends_the_player_sees(bool highestFirst) => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(highestFirst);
        SelectAt(model, 0);
        var mod = model.SelectedRows[0].Id;
        Assert.False(model.MoveUpCommand.CanExecute(null));
        Assert.False(model.MoveToTopCommand.CanExecute(null));
        Assert.True(model.MoveDownCommand.CanExecute(null));

        await model.MoveToBottomCommand.ExecuteAsync(null);
        Assert.Equal(mod, Shown(model)[^1]);
        // At the bottom it wins in one direction and loses in the other.
        Assert.Equal(mod, highestFirst ? Order(manager)[0] : Order(manager)[^1]);
        Assert.False(model.MoveDownCommand.CanExecute(null));
        Assert.True(model.MoveUpCommand.CanExecute(null));
    });

    [Theory]
    [InlineData(0), InlineData(1), InlineData(2), InlineData(3), InlineData(6), InlineData(27), InlineData(28)]
    public Task A_drop_lands_in_the_gap_on_screen_in_both_directions(int gap) => Headless.Run(async () =>
    {
        foreach (var highestFirst in new[] { false, true })
        {
            var (model, manager) = await StartAsync(highestFirst);
            var seen = Shown(model);
            SelectAt(model, 1, 4);
            var moved = new[] { seen[1], seen[4] };
            await model.MoveSelectionToAsync(gap);

            List<Guid> wanted = [.. seen.Take(gap).Except(moved), .. moved, .. seen.Skip(gap).Except(moved)];
            Assert.Equal(wanted, Shown(model));
            if (highestFirst) wanted.Reverse();
            Assert.Equal(wanted, Order(manager));
        }
    });

    [Theory]
    [InlineData(false), InlineData(true)]
    public Task Search_filter_and_group_keep_the_direction_and_still_block_moving(bool highestFirst) => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(highestFirst);
        var all = Shown(model);

        void InTheSameDirection()
        {
            Assert.InRange(model.Rows.Count, 2, all.Count - 1);
            Assert.Equal(all.Where(Shown(model).Contains), Shown(model));
            Assert.False(model.CanReorder);
        }

        model.Filter = ModFilter.Enabled;
        InTheSameDirection();
        SelectAt(model, 0);
        await model.MoveSelectionToAsync(2);
        await model.MoveDownCommand.ExecuteAsync(null);
        Assert.DoesNotContain("SetOrder", manager.Calls);
        model.ShowAllCommand.Execute(null);

        model.SearchText = "包";
        InTheSameDirection();
        model.ShowAllCommand.Execute(null);

        model.ToggleGroupFilter(model.Groups[1]);
        InTheSameDirection();
        await (highestFirst ? model.ShowLowestFirstCommand : model.ShowHighestFirstCommand).ExecuteAsync(null);
        all.Reverse();
        InTheSameDirection();
        model.ShowAllCommand.Execute(null);
        Assert.Equal(all, Shown(model));
        Assert.True(model.CanReorder);
    });

    [Theory]
    [InlineData(false, false), InlineData(true, false), InlineData(false, true), InlineData(true, true)]
    public Task Making_a_mod_win_works_in_both_directions_and_while_filtered(bool highestFirst, bool filtered) => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(highestFirst);
        if (filtered) model.Filter = ModFilter.Conflicts;
        var loser = model.Rows.First(r => r.Name.StartsWith("LSPD"));
        var winner = model.Rows.First(r => r.Name.StartsWith("FBI HRT"));
        model.SelectOnly(loser);
        var conflict = Assert.Single(model.Detail!.Conflicts);
        var (word, other) = highestFirst ? ("上面", "下面") : ("下面", "上面");
        Assert.Contains(highestFirst ? "靠上的生效" : "靠下的生效", conflict.Advice);
        Assert.EndsWith($"{word}。", conflict.Advice);
        Assert.EndsWith(word, conflict.MoveText);
        Assert.DoesNotContain(other, conflict.Advice + conflict.MoveText);

        await conflict.MoveBelowWinnerCommand.ExecuteAsync(null);

        var order = Order(manager);
        Assert.Equal(order.IndexOf(winner.Id) + 1, order.IndexOf(loser.Id));
        Assert.True(highestFirst == model.Rows.IndexOf(loser) < model.Rows.IndexOf(winner));
        Assert.Contains("按列表顺序，生效的是这个 Mod", Assert.Single(model.Detail!.Conflicts).Sentence);
        Assert.Contains(highestFirst ? "靠上的生效" : "靠下的生效", model.Detail!.Conflicts[0].Advice);
    });

    [Fact]
    public Task The_words_follow_when_the_list_is_turned() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(false);
        model.SelectOnly(model.Rows.First(r => r.Name.StartsWith("LSPD")));
        Assert.Contains("靠下的生效", model.OrderHint);
        Assert.Equal("靠下的生效", model.DirectionText);
        await model.ShowHighestFirstCommand.ExecuteAsync(null);
        Assert.Contains("靠上的生效", model.OrderHint);
        Assert.Equal("靠上的生效", model.DirectionText);
        Assert.Contains("靠上的生效", model.ListName);
        Assert.Contains("靠上的生效", model.Detail!.Conflicts[0].Advice);
        await model.ShowLowestFirstCommand.ExecuteAsync(null);
        Assert.Contains("靠下的生效", model.OrderHint);
        Assert.Contains("靠下的生效", model.Detail!.Conflicts[0].Advice);
    });

    [Fact]
    public Task An_order_that_is_refused_goes_back_in_the_turned_list_too() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(true);
        var before = Shown(model);
        manager.Before = (call, _) => call == "SetOrder" ? Task.FromException(new ManagerException("没有保存。")) : Task.CompletedTask;
        SelectAt(model, 3);
        await model.MoveToTopCommand.ExecuteAsync(null);
        Assert.Equal(before, Shown(model));
        Assert.Single(_shell.Errors);
    });

    [Fact]
    public Task A_move_right_after_turning_uses_the_new_direction_although_nothing_is_saved_yet() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(false);
        var gate = new TaskCompletionSource();
        manager.Before = (call, _) => call == "UpdateSettings" ? gate.Task : Task.CompletedTask;
        var turning = model.ShowHighestFirstCommand.ExecuteAsync(null);
        SelectAt(model, 5);
        var mod = model.SelectedRows[0].Id;
        // The state that comes back with the move still says "lowest first".
        await model.MoveToTopCommand.ExecuteAsync(null);
        Assert.False(manager.State!.Settings.HighestPriorityFirst);
        Assert.True(model.HighestPriorityFirst);
        Assert.Equal(mod, Order(manager)[^1]);
        AssertShownAsStored(model, manager);
        gate.SetResult();
        await turning;
        Assert.True(manager.State!.Settings.HighestPriorityFirst);
    });

    [Fact]
    public Task A_direction_that_cannot_be_saved_is_reported_and_stays_for_this_run() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(false);
        manager.Before = (call, _) => call == "UpdateSettings" ? Task.FromException(new ManagerException("磁盘满了。")) : Task.CompletedTask;
        await model.ShowHighestFirstCommand.ExecuteAsync(null);
        Assert.Contains("磁盘满了", Assert.Single(_shell.Errors).Message);
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(model.HighestPriorityFirst);
        AssertShownAsStored(model, manager);
    });

    [Fact]
    public Task Settings_changed_at_the_same_time_do_not_undo_each_other() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(false);
        var gate = new TaskCompletionSource();
        manager.Before = (call, _) => call == "UpdateSettings" ? gate.Task : Task.CompletedTask;
        var theme = model.ToggleThemeCommand.ExecuteAsync(null);
        var turning = model.ShowHighestFirstCommand.ExecuteAsync(null);
        model.Columns.Resize(ListColumn.Type, 150, 700);
        model.Columns.Settle();
        gate.SetResult();
        await Task.WhenAll(theme, turning);
        var settings = manager.State!.Settings;
        Assert.NotNull(settings.Theme);
        Assert.True(settings.HighestPriorityFirst);
        Assert.Equal(150, settings.ColumnWidths!["type"]);
    });

    [Fact]
    public Task Nothing_is_saved_while_a_long_operation_runs_but_right_after_it() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(false);
        var gate = new TaskCompletionSource();
        manager.Before = (call, _) => call == "Refresh" ? gate.Task : Task.CompletedTask;
        var refresh = model.RefreshCommand.ExecuteAsync(null);
        await model.ShowHighestFirstCommand.ExecuteAsync(null);
        Assert.True(model.HighestPriorityFirst);
        Assert.DoesNotContain("UpdateSettings", manager.Calls);
        gate.SetResult();
        await refresh;
        await Headless.WaitFor(() => manager.State!.Settings.HighestPriorityFirst, "saved");
        Assert.Equal(1, manager.Calls.Count(c => c == "UpdateSettings"));
    });

    // ---- in the window --------------------------------------------------------------------------------------

    private static async Task<(MainWindow Window, HookedManager Manager)> OpenAsync(bool highestFirst, DemoOptions? options = null)
    {
        var manager = new HookedManager(options);
        await manager.StartAsync(TestContext.Current.CancellationToken);
        await manager.UpdateSettingsAsync(s => s with { HighestPriorityFirst = highestFirst });
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        return (window, manager);
    }

    private static async Task Press(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        await Headless.Settle();
    }

    private static ListBox List(MainWindow window) => window.Find<ListBox>("ModList")!;

    [Theory]
    [InlineData(false), InlineData(true)]
    public Task Dragging_with_the_mouse_drops_where_the_mark_is(bool highestFirst) => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync(highestFirst);
        var seen = Shown(window.Model);
        var from = Gallery.RowPoint(window, 1);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from.WithY(from.Y + 20));
        window.MouseMove(from.WithY(from.Y + 3 * 32 - 10));
        window.MouseUp(from.WithY(from.Y + 3 * 32 - 10), MouseButton.Left);
        await Headless.Settle();
        List<Guid> wanted = [seen[0], seen[2], seen[3], seen[1], .. seen.Skip(4)];
        Assert.Equal(wanted, Shown(window.Model));
        if (highestFirst) wanted.Reverse();
        Assert.Equal(wanted, Order(manager));
        window.Close();
    });

    [Theory]
    [InlineData(false), InlineData(true)]
    public Task In_a_scrolled_list_the_first_row_on_screen_can_be_dragged_down_again_and_again(bool highestFirst) => Headless.Run(async () =>
    {
        var (window, _) = await OpenAsync(highestFirst, DemoOptions.Instant with { FillerMods = 60 });
        var list = List(window);
        list.Scroll!.Offset = new Vector(0, 40 * 32);
        await Headless.Settle();
        for (var turn = 0; turn < 4; turn++)
        {
            var seen = Shown(window.Model);
            var from = Gallery.RowPoint(window, 40);
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(from.WithY(from.Y + 20));
            window.MouseMove(from.WithY(from.Y + 5 * 32 + 10));
            window.MouseUp(from.WithY(from.Y + 5 * 32 + 10), MouseButton.Left);
            await Headless.Settle();
            Assert.Equal([.. seen.Take(40), .. seen.Skip(41).Take(5), seen[40], .. seen.Skip(46)], Shown(window.Model));
            // The list stays where it was, and every row is where its number says.
            Assert.Equal(40 * 32, list.Scroll.Offset.Y);
            Assert.All(list.GetRealizedContainers(), c => Assert.Equal((list.IndexFromContainer(c) - 40) * 32, c.TranslatePoint(default, list)!.Value.Y));
        }
        window.Close();
    });

    [Fact]
    public void Only_the_rows_that_changed_their_place_are_moved()
    {
        var random = new Random(7);
        for (var round = 0; round < 300; round++)
        {
            var all = Enumerable.Range(0, 12).Select(i => i.ToString()).ToList();
            var before = all.Where(_ => random.Next(5) > 0).OrderBy(_ => random.Next()).ToList();
            var after = all.Where(_ => random.Next(5) > 0).OrderBy(_ => random.Next()).ToList();
            var rows = new System.Collections.ObjectModel.ObservableCollection<string>(before);
            ListSync.Apply(rows, after);
            Assert.Equal(after, rows);
        }

        var names = Enumerable.Range(0, 20).Select(i => i.ToString()).ToList();
        foreach (var (from, to) in new[] { (3, 15), (15, 3), (0, 19), (19, 0) })
        {
            var wanted = names.ToList();
            wanted.RemoveAt(from);
            wanted.Insert(to, names[from]);
            var rows = new System.Collections.ObjectModel.ObservableCollection<string>(names);
            var moves = new List<(int, int)>();
            rows.CollectionChanged += (_, e) => moves.Add((e.OldStartingIndex, e.NewStartingIndex));
            ListSync.Apply(rows, wanted);
            Assert.Equal(wanted, rows);
            Assert.Equal([(from, to)], moves);
        }
    }

    [Theory]
    [InlineData(false), InlineData(true)]
    public Task Alt_and_the_arrow_keys_move_the_way_they_point(bool highestFirst) => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync(highestFirst);
        await Press(window, PhysicalKey.ArrowDown);
        var mod = window.Model.SelectedRows[0];
        Assert.Equal(1, window.Model.Rows.IndexOf(mod));
        await Press(window, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Assert.Equal(2, window.Model.Rows.IndexOf(mod));
        Assert.Equal(highestFirst ? 25 : 2, Order(manager).IndexOf(mod.Id));
        Assert.Same(mod, (window.FocusManager!.GetFocusedElement() as Control)?.DataContext);
        await Press(window, PhysicalKey.Home, RawInputModifiers.Alt);
        Assert.Equal(highestFirst ? 27 : 0, Order(manager).IndexOf(mod.Id));
        await Press(window, PhysicalKey.End, RawInputModifiers.Alt);
        Assert.Equal(highestFirst ? 0 : 27, Order(manager).IndexOf(mod.Id));
        window.Close();
    });

    private static async Task Click(MainWindow window, Control target)
    {
        var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        await Headless.Settle();
    }

    private static async Task Choose(MainWindow window, int item)
    {
        await Click(window, window.Find<Button>("DirectionButton")!);
        var items = window.GetVisualDescendants().OfType<MenuItem>().Where(i => i.ToggleType == MenuItemToggleType.Radio).ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal([window.Model.LowestPriorityFirst, window.Model.HighestPriorityFirst], items.Select(i => i.IsChecked));
        await Click(window, items[item]);
    }

    [Fact]
    public Task The_menu_shows_and_changes_the_direction() => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync(false);
        await Choose(window, 1);
        Assert.True(window.Model.HighestPriorityFirst);
        await Choose(window, 1);
        Assert.True(window.Model.HighestPriorityFirst);
        await Choose(window, 0);
        Assert.False(window.Model.HighestPriorityFirst);
        await Choose(window, 1);
        Assert.True(manager.State!.Settings.HighestPriorityFirst);
        window.Close();
    });

    private static double TopOf(MainWindow window, ModRowViewModel row) =>
        List(window).ContainerFromItem(row)?.TranslatePoint(default, List(window))?.Y ?? double.NaN;

    [Fact]
    public Task What_the_player_looks_at_stays_in_place_when_the_list_turns() => Headless.Run(async () =>
    {
        var (window, _) = await OpenAsync(false, DemoOptions.Instant with { FillerMods = 1000 });
        var list = List(window);
        // At the start of the list the turned one is shown from its start.
        await window.Model.ShowHighestFirstCommand.ExecuteAsync(null);
        await Headless.Settle();
        Assert.Equal(0, list.Scroll!.Offset.Y);
        await window.Model.ShowLowestFirstCommand.ExecuteAsync(null);

        // Without a selection the middle row stays.
        list.Scroll.Offset = new Vector(0, 300 * 32 + 7);
        await Headless.Settle();
        var middle = window.Model.Rows[(int)((list.Scroll.Offset.Y + list.Scroll.Viewport.Height / 2) / 32)];
        var top = TopOf(window, middle);
        var watch = Stopwatch.StartNew();
        await window.Model.ShowHighestFirstCommand.ExecuteAsync(null);
        await Headless.Settle();
        Assert.True(watch.ElapsedMilliseconds < 2000, $"turning 1000 rows took {watch.ElapsedMilliseconds} ms");
        Assert.Equal(top, TopOf(window, middle), 1.0);

        // A selected row in view stays too, although it is not in the middle.
        var index = (int)(list.Scroll.Offset.Y / 32) + 2;
        window.Model.SelectOnly(window.Model.Rows[index]);
        await Headless.Settle();
        var row = window.Model.SelectedRows[0];
        top = TopOf(window, row);
        await window.Model.ShowLowestFirstCommand.ExecuteAsync(null);
        await Headless.Settle();
        Assert.Same(row, Assert.Single(window.Model.SelectedRows));
        Assert.Equal(top, TopOf(window, row), 1.0);
        Assert.InRange(list.GetRealizedContainers().Count(), 5, 40);
        window.Close();
    });

    /// <summary>What to do is the opposite in the two directions.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public Task A_patch_below_its_mod_is_told_with_the_way_to_move_it(bool highestFirst) => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(highestFirst);
        var before = Order(manager);
        var (patch, mod) = (manager.State!.Mods.First(r => r.Enabled), manager.State.Mods.Last(r => r.Enabled));
        var covered = true;
        manager.Adjust = s => s with { Mods = [.. s.Mods.Select(r => r.Mod.Id == patch.Mod.Id && covered ? r with { CoveredByPatched = [mod.Mod.Name] } : r)] };
        await manager.UpdateSettingsAsync(s => s with { AutoCheckMods = false });
        await Headless.Settle();
        var notice = Assert.Single(model.Notices, n => n.Key.StartsWith("patch-below|", StringComparison.Ordinal));
        Assert.Contains(patch.Mod.Name, notice.Text);
        Assert.Contains(highestFirst ? "移到它上面" : "移到它下面", notice.Text);
        Assert.True(model.NoticesExpanded);
        Assert.Contains("补丁被", model.Rows.Single(r => r.Id == patch.Mod.Id).ConflictText);
        // Only told: nothing is moved.
        Assert.Equal(before, Order(manager));
        covered = false;
        await manager.UpdateSettingsAsync(s => s with { AutoCheckMods = true });
        await Headless.Settle();
        Assert.DoesNotContain(model.Notices, n => n.Key.StartsWith("patch-below|", StringComparison.Ordinal));
    });
}
