using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using RonMods.App.Demo;
using RonMods.App.ViewModels;

namespace RonMods.App.Tests;

public class ColumnTests
{
    private const double Room = 738;

    private static double[] Widths(IReadOnlyDictionary<string, double>? saved, double room = Room)
    {
        var layout = new ColumnLayout();
        layout.Load(saved);
        return layout.Measure(room);
    }

    private static double At(double[] widths, ListColumn column) => widths[(int)column];

    // ---- widths ----

    [Fact]
    public void Saved_widths_come_back_and_untouched_ones_stay_as_designed()
    {
        var plain = Widths(null, 1000);
        var layout = new ColumnLayout();
        layout.Resize(ListColumn.Size, 90, 1000);
        var saved = layout.ToSettings();
        var again = Widths(saved, 1000);
        Assert.Equal(layout.Measure(1000), again);
        Assert.Equal(90, At(again, ListColumn.Size));
        Assert.Equal(At(plain, ListColumn.Type), At(again, ListColumn.Type));
        Assert.False(saved!.ContainsKey("type"));
        layout.Reset();
        Assert.Null(layout.ToSettings());
        Assert.Equal(plain, layout.Measure(1000));
    }

    [Fact]
    public void Broken_saved_widths_count_as_not_saved()
    {
        var plain = Widths(null);
        Assert.Equal(plain, Widths(new Dictionary<string, double> { ["type"] = double.NaN, ["size"] = -40, ["status"] = double.PositiveInfinity, ["name"] = 0, ["colour"] = 300, [""] = 5, ["hint"] = 900 }));
        // A number that could be meant, but nobody could read the column: the smallest width that works.
        Assert.Equal(ColumnLayout.MinOf(ListColumn.Type), At(Widths(new Dictionary<string, double> { ["type"] = 0.5 }), ListColumn.Type));
        // Far too wide for any screen: squeezed until everything fits.
        var wide = Widths(new Dictionary<string, double> { ["name"] = 1e12, ["type"] = 1e300, ["size"] = 5000, ["status"] = 5000 });
        Assert.Equal(Room, wide.Sum());
        Assert.All(Enum.GetValues<ListColumn>(), c => Assert.True(At(wide, c) >= ColumnLayout.MinOf(c), $"{c}: {At(wide, c)}"));
    }

    [Theory]
    [InlineData(ListColumn.Name), InlineData(ListColumn.Type), InlineData(ListColumn.Size), InlineData(ListColumn.Status)]
    public void A_separator_moves_exactly_with_the_mouse_and_leaves_the_other_columns_alone(ListColumn column)
    {
        var layout = new ColumnLayout();
        var before = layout.Measure(Room);
        layout.Resize(column, At(before, column) + 17, Room);
        var after = layout.Measure(Room);
        foreach (var other in Enum.GetValues<ListColumn>())
            Assert.Equal(At(before, other) + (other == column ? 17 : other == ListColumn.Hint ? -17 : 0), At(after, other));

        layout.Resize(column, -500, Room);
        Assert.Equal(ColumnLayout.MinOf(column), At(layout.Measure(Room), column));
        layout.Resize(column, 5000, Room);
        after = layout.Measure(Room);
        Assert.Equal(ColumnLayout.MinOf(ListColumn.Hint), At(after, ListColumn.Hint));
        Assert.Equal(Room, after.Sum());
        layout.Resize(column, double.NaN, Room);
        Assert.Equal(after, layout.Measure(Room));
    }

    [Fact]
    public void A_narrow_window_squeezes_on_screen_only()
    {
        var layout = new ColumnLayout();
        layout.Load(new Dictionary<string, double> { ["name"] = 500, ["type"] = 160, ["size"] = 90, ["status"] = 130 });
        var wide = layout.Measure(1100);
        Assert.Equal(500, At(wide, ListColumn.Name));

        // The name gives way first, but not below what can be read; then the narrow ones; everything stays inside.
        var middle = layout.Measure(720);
        Assert.InRange(At(middle, ListColumn.Name), 200, 260);
        Assert.Equal(160, At(middle, ListColumn.Type));
        for (var room = 1100.0; room >= 485; room -= 7.5)
        {
            var widths = layout.Measure(room);
            Assert.Equal(room, widths.Sum(), 0.001);
            Assert.All(Enum.GetValues<ListColumn>(), c => Assert.True(At(widths, c) >= (ColumnLayout.IsShown(c, room) ? ColumnLayout.MinOf(c) : 0), $"{room} {c}: {At(widths, c)}"));
        }
        Assert.Equal(wide, layout.Measure(1100));
        Assert.Equal(500, layout.ToSettings()!["name"]);
    }

    private const double Wide = 1200;
    /// <summary>Name, type, size, status, hint; the grip and the switch have no text.</summary>
    private static readonly double[] Content = [0, 0, 300, 104, 66, 78, 200];
    private static readonly ListColumn[] Text = [ListColumn.Name, ListColumn.Type, ListColumn.Size, ListColumn.Status, ListColumn.Hint];

    /// <summary>As the mouse does it: pixel by pixel. After every one the list is full, and no column too small.</summary>
    private static double[] Pull(ColumnLayout layout, ListColumn column, int pixels, double[] exact)
    {
        for (var i = 0; i < Math.Abs(pixels); i++)
        {
            exact = layout.Drag(column, Math.Sign(pixels), exact, Content, Wide);
            var now = layout.Measure(Wide);
            Assert.Equal(Wide, now.Sum());
            Assert.All(Text, c => Assert.True(At(now, c) >= ColumnLayout.MinOf(c), $"{c}: {At(now, c)}"));
        }
        return exact;
    }

    [Theory]
    [InlineData(ListColumn.Name, 180), InlineData(ListColumn.Name, -250), InlineData(ListColumn.Type, 200), InlineData(ListColumn.Type, -250)]
    [InlineData(ListColumn.Size, 150), InlineData(ListColumn.Size, -300), InlineData(ListColumn.Status, 200), InlineData(ListColumn.Status, -300)]
    public void Short_columns_never_get_wider_than_their_words_and_the_rest_goes_to_the_name_and_the_hint(ListColumn column, int by)
    {
        var layout = new ColumnLayout();
        var start = layout.Measure(Wide);
        Pull(layout, column, by, start);
        var now = layout.Measure(Wide);
        // The line is where the mouse is.
        Assert.Equal(start.Take((int)column + 1).Sum() + by, now.Take((int)column + 1).Sum());
        Assert.All(new[] { ListColumn.Type, ListColumn.Size, ListColumn.Status }, c => Assert.True(At(now, c) <= Math.Max(At(start, c), Content[(int)c]) + 1, $"{c}: {At(start, c)} -> {At(now, c)}"));
        // The side that gained: its long column got it.
        var grown = by > 0 ? ListColumn.Name : ListColumn.Hint;
        Assert.True(At(now, grown) >= At(start, grown) + Math.Abs(by) - 1);
    }

    [Fact]
    public void What_is_empty_goes_first_then_each_gives_by_what_it_has_above_its_smallest()
    {
        var layout = new ColumnLayout();
        layout.Load(new Dictionary<string, double> { ["name"] = 400, ["type"] = 204, ["size"] = 66, ["status"] = 78 });
        var start = layout.Measure(Wide);
        // The name has 100 and the type 100 more than they need.
        var exact = Pull(layout, ListColumn.Type, -200, start);
        var now = layout.Measure(Wide);
        Assert.Equal((300, 104), (At(now, ListColumn.Name), At(now, ListColumn.Type)));
        // 140 and 44 above the smallest: half of the way for both.
        exact = Pull(layout, ListColumn.Type, -92, exact);
        now = layout.Measure(Wide);
        Assert.Equal((230, 82), (At(now, ListColumn.Name), At(now, ListColumn.Type)));
        // To the end, and back: the type stops when its words are there in full.
        exact = Pull(layout, ListColumn.Type, -1000, exact);
        now = layout.Measure(Wide);
        Assert.Equal((ColumnLayout.MinOf(ListColumn.Name), ColumnLayout.MinOf(ListColumn.Type)), (At(now, ListColumn.Name), At(now, ListColumn.Type)));
        Pull(layout, ListColumn.Type, 400, exact);
        now = layout.Measure(Wide);
        Assert.Equal((516, 104), (At(now, ListColumn.Name), At(now, ListColumn.Type)));
    }

    [Fact]
    public void Nothing_gets_stuck_before_every_column_of_a_side_is_at_its_smallest()
    {
        var layout = new ColumnLayout();
        var exact = Pull(layout, ListColumn.Size, -1500, layout.Measure(Wide));
        Assert.All(new[] { ListColumn.Name, ListColumn.Type, ListColumn.Size }, c => Assert.Equal(ColumnLayout.MinOf(c), At(layout.Measure(Wide), c)));
        Pull(layout, ListColumn.Size, 1500, exact);
        Assert.All(new[] { ListColumn.Status, ListColumn.Hint }, c => Assert.Equal(ColumnLayout.MinOf(c), At(layout.Measure(Wide), c)));
    }

    [Fact]
    public Task The_line_waits_for_the_mouse_after_it_was_pulled_too_far() => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync();
        var splitter = Splitter(window, ListColumn.Name);
        var from = Middle(window, splitter);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from.WithX(from.X - 2000));
        await Headless.Settle();
        var end = Middle(window, splitter).X;
        Assert.True(end < from.X);
        window.MouseMove(from.WithX(end - 50));
        await Headless.Settle();
        Assert.Equal(end, Middle(window, splitter).X, 0.6);
        window.MouseMove(from.WithX(end + 30));
        await Headless.Settle();
        Assert.Equal(end + 30, Middle(window, splitter).X, 1.1);
        window.MouseUp(from.WithX(end + 30), MouseButton.Left);
        await Headless.Settle();
        Assert.Equal(1, Saves(manager));
        AssertAligned(window);
        window.Close();
    });

    /// <summary>The detail panel opens and closes, the window changes: the list is laid out for the room it has.</summary>
    [Fact]
    public void Name_and_hint_grow_and_shrink_together_and_come_back()
    {
        var layout = new ColumnLayout();
        layout.Resize(ListColumn.Name, 560, 1100);
        layout.Resize(ListColumn.Type, 130, 1100);
        var chosen = layout.Measure(1100);
        Assert.Equal((560, 130), (At(chosen, ListColumn.Name), At(chosen, ListColumn.Type)));
        var ratio = At(chosen, ListColumn.Name) / At(chosen, ListColumn.Hint);
        foreach (var room in new double[] { 780, 900, 1500, 2200 })
        {
            var widths = layout.Measure(room);
            Assert.Equal(room, widths.Sum(), 0.001);
            Assert.Equal(ratio, At(widths, ListColumn.Name) / At(widths, ListColumn.Hint), 0.02);
            foreach (var column in new[] { ListColumn.Type, ListColumn.Size, ListColumn.Status }) Assert.Equal(At(chosen, column), At(widths, column));
        }
        // Both, not one after the other.
        var beside = layout.Measure(800);
        Assert.True(At(beside, ListColumn.Name) < At(chosen, ListColumn.Name) && At(beside, ListColumn.Hint) < At(chosen, ListColumn.Hint));
        Assert.Equal(chosen, layout.Measure(1100));
        // Also after a new start, whatever the list is like then.
        var again = new ColumnLayout();
        again.Load(layout.ToSettings());
        Assert.Equal(layout.Measure(800), again.Measure(800));
        Assert.Equal(chosen, again.Measure(1100));
    }

    [Fact]
    public void Widths_of_an_older_version_count_for_the_first_list_that_is_shown()
    {
        var layout = new ColumnLayout();
        layout.Load(new Dictionary<string, double> { ["name"] = 420, ["type"] = 100 });
        var first = layout.Measure(1000);
        Assert.Equal((420, 100), (At(first, ListColumn.Name), At(first, ListColumn.Type)));
        Assert.True(At(layout.Measure(1400), ListColumn.Name) > 420);
        Assert.Equal(first, layout.Measure(1000));
        // A state that arrives later does not start over.
        layout.Load(new Dictionary<string, double> { ["name"] = 420, ["type"] = 100 });
        Assert.Equal(first, layout.Measure(1000));
    }

    [Fact]
    public void Dragging_in_a_squeezed_list_moves_only_the_separator_under_the_mouse()
    {
        var layout = new ColumnLayout();
        layout.Load(new Dictionary<string, double> { ["name"] = 500, ["type"] = 160, ["size"] = 90, ["status"] = 130 });
        var before = layout.Measure(690);
        layout.Resize(ListColumn.Type, At(before, ListColumn.Type) - 10, 690);
        var after = layout.Measure(690);
        Assert.Equal(At(before, ListColumn.Name), At(after, ListColumn.Name));
        Assert.Equal(At(before, ListColumn.Size), At(after, ListColumn.Size));
        Assert.Equal(At(before, ListColumn.Status), At(after, ListColumn.Status));
        Assert.Equal(At(before, ListColumn.Type) - 10, At(after, ListColumn.Type));
    }

    [Fact]
    public void A_narrow_list_leaves_type_and_size_out_and_keeps_their_widths()
    {
        var layout = new ColumnLayout();
        layout.Load(new Dictionary<string, double> { ["type"] = 90, ["size"] = 80 });
        Assert.Equal((90, 80), (At(layout.Measure(700), ListColumn.Type), At(layout.Measure(700), ListColumn.Size)));
        Assert.Equal((0, 80), (At(layout.Measure(640), ListColumn.Type), At(layout.Measure(640), ListColumn.Size)));
        var narrow = layout.Measure(560);
        Assert.Equal((0, 0), (At(narrow, ListColumn.Type), At(narrow, ListColumn.Size)));
        Assert.Equal(560, narrow.Sum());

        // Another separator moves meanwhile: what is not on screen is neither changed nor pinned to nothing.
        layout.Resize(ListColumn.Status, 100, 560);
        layout.Resize(ListColumn.Type, 200, 560);
        Assert.Equal((90, 80, 100), (layout.ToSettings()!["type"], layout.ToSettings()!["size"], layout.ToSettings()!["status"]));
    }

    // ---- in the window ----

    private static async Task<(MainWindow Window, HookedManager Manager)> OpenAsync(IReadOnlyDictionary<string, double>? saved = null)
    {
        var manager = new HookedManager();
        await manager.StartAsync(TestContext.Current.CancellationToken);
        await manager.UpdateSettingsAsync(s => s with { ColumnWidths = saved });
        manager.Calls.Clear();
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        await Headless.Settle();
        return (window, manager);
    }

    private static int Saves(HookedManager manager) => manager.Calls.Count(c => c == "UpdateSettings");

    private static ColumnSplitter Splitter(MainWindow window, ListColumn column) =>
        window.GetVisualDescendants().OfType<ColumnSplitter>().Single(s => Grid.GetColumn(s) == (int)column);

    private static Point Middle(MainWindow window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void AssertAligned(MainWindow window)
    {
        var lines = window.GetVisualDescendants().OfType<ColumnsPanel>().Where(p => p.IsEffectivelyVisible).ToList();
        Assert.True(lines.Count > 5);
        double[] Lefts(ColumnsPanel line) => [.. line.Children.Where(c => c is not ColumnSplitter && Grid.GetColumn(c) >= 2)
            .Select(c => Math.Round(c.TranslatePoint(default, window)!.Value.X - c.Margin.Left, 1))];
        var header = window.Find<ColumnsPanel>("HeaderLine")!;
        foreach (var line in lines)
        {
            Assert.Equal(header.TranslatePoint(default, window)!.Value.X, line.TranslatePoint(default, window)!.Value.X);
            Assert.Equal(header.Bounds.Width, line.Bounds.Width);
            // Left edges of name and type tell the rest: the widths are the same object.
            Assert.Equal(Lefts(header)[..2], Lefts(line)[..2]);
        }
    }

    [Fact]
    public Task Dragging_a_separator_moves_captions_and_rows_together_and_saves_once() => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync();
        AssertAligned(window);
        var splitter = Splitter(window, ListColumn.Name);
        Assert.NotNull(splitter.Cursor);
        var from = Middle(window, splitter);
        window.MouseDown(from, MouseButton.Left);
        for (var i = 1; i <= 30; i++)
        {
            window.MouseMove(from.WithX(from.X + i));
            await Headless.Settle();
        }
        Assert.Equal(from.X + 30, Middle(window, splitter).X, 0.6);
        AssertAligned(window);
        Assert.Equal(0, Saves(manager));
        window.MouseUp(from.WithX(from.X + 30), MouseButton.Left);
        await Headless.Settle();
        Assert.Equal(1, Saves(manager));
        var width = manager.State!.Settings.ColumnWidths!["name"];
        Assert.Equal(width, window.Model.Columns.Measure(window.Find<ColumnsPanel>("HeaderLine")!.Bounds.Width)[(int)ListColumn.Name]);
        // Moving on without the button changes nothing.
        window.MouseMove(from);
        await Headless.Settle();
        Assert.Equal(width, window.Model.Columns.ToSettings()!["name"]);
        window.Close();

        (window, _) = await OpenAsync(manager.State.Settings.ColumnWidths);
        Assert.Equal(from.X + 30, Middle(window, Splitter(window, ListColumn.Name)).X, 0.6);
        AssertAligned(window);
        window.Close();
    });

    private static async Task Drag(MainWindow window, Control handle, params double[] stops)
    {
        var from = Middle(window, handle);
        window.MouseDown(from, MouseButton.Left);
        foreach (var by in stops)
        {
            window.MouseMove(from.WithX(from.X + by));
            await Headless.Settle();
        }
        window.MouseUp(from.WithX(from.X + stops[^1]), MouseButton.Left);
        await Headless.Settle();
    }

    [Fact]
    public Task A_click_saves_nothing_and_a_double_click_fits_the_column_to_its_content() => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync(new Dictionary<string, double> { ["type"] = 300, ["size"] = 62 });
        var type = Middle(window, Splitter(window, ListColumn.Type));
        window.MouseDown(type, MouseButton.Left);
        window.MouseUp(type, MouseButton.Left);
        await Headless.Settle();
        Assert.Equal(0, Saves(manager));

        window.MouseDown(type, MouseButton.Left);
        window.MouseUp(type, MouseButton.Left);
        await Headless.Settle();
        Assert.Equal(1, Saves(manager));
        // Every word of the column on screen is there in full, and there is no more room than that.
        var width = window.Model.Columns.Measure(window.Find<ColumnsPanel>("HeaderLine")!.Bounds.Width)[(int)ListColumn.Type];
        var needed = window.GetVisualDescendants().OfType<ColumnsPanel>().Where(p => p.IsEffectivelyVisible).Max(p => p.ContentWidth(ListColumn.Type));
        await Headless.Settle();
        Assert.InRange(width, needed, needed + 6);
        Assert.InRange(width, ColumnLayout.MinOf(ListColumn.Type), 200);
        AssertAligned(window);
        window.Close();
    });

    [Fact]
    public Task The_line_beside_the_details_gives_one_of_them_more_room() => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync();
        window.Width = 1300;
        window.Model.Selection.Select(1);
        await Headless.Settle();
        var (panel, line, list) = (window.Find<Border>("DetailPanel")!, window.Find<DetailSplitter>("DetailLine")!, window.Find<ListBox>("ModList")!);
        var (before, listBefore) = (panel.Width, list.Bounds.Width);
        await Drag(window, line, -40, -90);
        Assert.Equal((before + 90, listBefore - 90), (panel.Width, list.Bounds.Width));
        Assert.Equal(1, Saves(manager));
        AssertAligned(window);
        // Neither of them can be pushed away.
        await Drag(window, line, -2000);
        Assert.True(list.Bounds.Width >= 470, $"{list.Bounds.Width}");
        await Drag(window, line, 3000);
        Assert.Equal(290, panel.Width);
        await Drag(window, line, -60);
        // It is a part of the window, and is so after a new start.
        var share = panel.Width / 1300;
        window.Width = 1600;
        await Headless.Settle();
        Assert.Equal(1600 * share, panel.Width, 1.0);
        var again = new ColumnLayout();
        again.Load(manager.State!.Settings.ColumnWidths);
        Assert.Equal(panel.Width, again.DetailWidth(1600));
        window.Model.ResetColumnsCommand.Execute(null);
        await Headless.Settle();
        Assert.Equal((400, true), (panel.Width, manager.State.Settings.ColumnWidths is null));
        window.Close();
    });

    [Fact]
    public Task The_arrow_keys_move_a_separator_and_save_when_let_go() => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync();
        var splitter = Splitter(window, ListColumn.Status);
        splitter.Focus(NavigationMethod.Tab);
        Assert.Same(splitter, window.FocusManager!.GetFocusedElement());
        var before = Middle(window, splitter).X;
        var name = window.Model.Columns.Measure(window.Find<ColumnsPanel>("HeaderLine")!.Bounds.Width)[(int)ListColumn.Name];
        for (var i = 0; i < 4; i++) window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        await Headless.Settle();
        Assert.Equal(0, Saves(manager));
        window.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        await Headless.Settle();
        Assert.Equal(1, Saves(manager));
        // Four steps of one drag: the line has moved by all of them, and the name has got the room.
        Assert.Equal(before + 32, Middle(window, splitter).X, 0.6);
        Assert.True(window.Model.Columns.Measure(window.Find<ColumnsPanel>("HeaderLine")!.Bounds.Width)[(int)ListColumn.Name] > name);
        AssertAligned(window);
        window.Close();
    });

    [Fact]
    public Task The_menu_of_the_captions_restores_all_widths() => Headless.Run(async () =>
    {
        var (window, manager) = await OpenAsync(new Dictionary<string, double> { ["type"] = 80 });
        Assert.True(window.Model.ResetColumnsCommand.CanExecute(null));
        var at = window.Find<ColumnsPanel>("HeaderLine")!.TranslatePoint(new Point(80, 15), window)!.Value;
        window.MouseDown(at, MouseButton.Right);
        window.MouseUp(at, MouseButton.Right);
        await Headless.Settle();
        var item = window.GetVisualDescendants().OfType<MenuItem>().Single(i => i.Header as string == "恢复默认栏宽");
        window.MouseDown(Middle(window, item), MouseButton.Left);
        window.MouseUp(Middle(window, item), MouseButton.Left);
        await Headless.Settle();
        Assert.Null(manager.State!.Settings.ColumnWidths);
        Assert.False(window.Model.ResetColumnsCommand.CanExecute(null));
        window.Close();
    });

    [Fact]
    public Task The_name_survives_the_smallest_window() => Headless.Run(async () =>
    {
        var (window, _) = await OpenAsync(new Dictionary<string, double> { ["name"] = 700, ["type"] = 300, ["size"] = 200, ["status"] = 300 });
        var header = window.Find<ColumnsPanel>("HeaderLine")!;
        var widths = window.Model.Columns.Measure(header.Bounds.Width);
        Assert.Equal(header.Bounds.Width, widths.Sum(), 0.001);
        Assert.True(widths[(int)ListColumn.Name] >= ColumnLayout.MinOf(ListColumn.Name));
        AssertAligned(window);
        window.Close();
    });
}
