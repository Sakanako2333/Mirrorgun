using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using RonMods.App.Demo;
using RonMods.App.ViewModels;

namespace RonMods.App.Tests;

public class MainWindowTests
{
    private static async Task<MainWindow> OpenAsync(DemoOptions? options = null, double width = 1000)
    {
        var window = new MainWindow(new DemoManager(options ?? DemoOptions.Instant), new DemoDialogs(), new DemoPageOpener()) { Width = width, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        return window;
    }

    private static ListBox List(MainWindow window) => window.Find<ListBox>("ModList")!;

    private static async Task Press(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        await Headless.Settle();
    }

    private static async Task Click(MainWindow window, int row, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var point = Gallery.OnName(window, row);
        window.MouseDown(point, MouseButton.Left, modifiers);
        window.MouseUp(point, MouseButton.Left, modifiers);
        await Headless.Settle();
    }

    private static string[] First(MainWindow window, int count) => window.Model.Rows.Take(count).Select(r => r.Name.Split(' ')[0]).ToArray();

    /// <summary>With the mouse in the real window: a button that is never told that it can be pressed stays grey.</summary>
    [Fact]
    public Task The_lock_of_Vortex_can_be_opened_with_the_mouse() => Headless.Run(async () =>
    {
        var manager = new HookedManager { Adjust = s => s with { Settings = s.Settings with { MigratedMods = [.. s.Mods.Select(m => m.Mod.Id)] }, Environment = s.Environment with { Findings = [.. s.Environment.Findings, new(EnvironmentFindingKind.VortexManaged, IssueSeverity.Warning, "", ["vortex.deployment.json"])] } } };
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        Button Named(string name) => window.Find<Button>(name)!;
        foreach (var name in new[] { "MigrateButton", "CheckVortexButton", "IgnoreVortexButton" })
            Assert.True(Named(name).IsEffectivelyVisible && Named(name).IsEffectivelyEnabled, name);
        Assert.False(Named("ApplyButton").IsEffectivelyEnabled);

        var button = Named("IgnoreVortexButton");
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        await Headless.WaitFor(() => window.OwnedWindows.Count > 0, "the question");
        window.OwnedWindows[0].Close();
        await Headless.Settle();
        window.Close();
    });

    [Fact]
    public Task Every_command_tells_its_button_when_it_can_be_used() => Headless.Run(async () =>
    {
        using var model = new MainViewModel(new HookedManager(), new FakeShell());
        var commands = typeof(MainViewModel).GetProperties().Where(p => typeof(System.Windows.Input.ICommand).IsAssignableFrom(p.PropertyType))
            .Select(p => (p.Name, Command: (System.Windows.Input.ICommand)p.GetValue(model)!)).ToList();
        var shown = commands.ToDictionary(c => c.Name, c => c.Command.CanExecute(null));
        foreach (var (name, command) in commands) command.CanExecuteChanged += (_, _) => shown[name] = command.CanExecute(null);
        void Check(string when) => Assert.Equal([], commands.Where(c => shown[c.Name] != c.Command.CanExecute(null)).Select(c => $"{c.Name} {when}"));
        await model.StartAsync();
        Check("after the start");
        model.SelectOnly(model.Rows[0]);
        Check("with a mod selected");
    });

    [Fact]
    public Task Keyboard_alone_selects_toggles_and_moves_and_keeps_focus() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        await Press(window, PhysicalKey.ArrowDown);
        Assert.Equal("HK416D 高精度模型", Assert.Single(window.Model.SelectedRows).Name);
        var item = Assert.IsType<ListBoxItem>(window.FocusManager!.GetFocusedElement());
        Assert.Contains(item.GetVisualDescendants().OfType<Border>(), b => b is { Name: "focusFrame", IsVisible: true });
        await Click(window, 2);
        Assert.DoesNotContain(List(window).GetVisualDescendants().OfType<Border>(), b => b is { Name: "focusFrame", IsVisible: true });
        await Press(window, PhysicalKey.ArrowUp);

        await Press(window, PhysicalKey.Space);
        Assert.False(window.Model.SelectedRows[0].IsEnabled);

        await Press(window, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        await Press(window, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Assert.Equal(["MK18", "Glock", "MP5SD6", "HK416D"], First(window, 4));
        Assert.Same(window.Model.SelectedRows[0], (window.FocusManager.GetFocusedElement() as Control)?.DataContext);

        await Press(window, PhysicalKey.F, RawInputModifiers.Control);
        Assert.Same(window.Find<TextBox>("SearchBox"), window.FocusManager.GetFocusedElement());
        window.KeyTextInput("glock");
        await Headless.Settle();
        Assert.Single(window.Model.Rows);
        await Press(window, PhysicalKey.Escape);
        Assert.Equal(28, window.Model.Rows.Count);
        window.Close();
    });

    [Fact]
    public Task Shift_and_ctrl_click_select_several_and_delete_asks_first() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        await Click(window, 1);
        await Click(window, 3, RawInputModifiers.Shift);
        await Click(window, 5, RawInputModifiers.Control);
        Assert.Equal(4, window.Model.SelectedCount);

        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "confirmation");
        Assert.Equal(28, window.Model.Rows.Count);
        window.OwnedWindows[0].Close(true);
        await Headless.WaitFor(() => window.Model.Rows.Count == 24, "removal");
        window.Close();
    });

    [Fact]
    public Task Dragging_the_grip_moves_the_whole_selection() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        await Click(window, 0);
        await Click(window, 1, RawInputModifiers.Shift);
        var from = Gallery.RowPoint(window, 0);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from.WithY(from.Y + 20));
        window.MouseMove(from.WithY(from.Y + 4 * 32 - 10));
        Assert.True(window.Find<Border>("DropMark")!.IsVisible);
        window.MouseUp(from.WithY(from.Y + 4 * 32 - 10), MouseButton.Left);
        await Headless.Settle();
        Assert.Equal(["Glock", "MP5SD6", "MK18", "HK416D"], First(window, 4));
        Assert.Equal(2, window.Model.SelectedCount);
        Assert.False(window.Find<Border>("DropMark")!.IsVisible);
        Assert.DoesNotContain(window.Model.Rows, r => r.IsDragSource);
        window.Close();
    });

    [Fact]
    public Task Escape_ends_a_drag_without_a_change() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        await Click(window, 2);
        var from = Gallery.RowPoint(window, 0);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from.WithY(from.Y + 100));
        await Press(window, PhysicalKey.Escape);
        window.MouseUp(from.WithY(from.Y + 100), MouseButton.Left);
        await Headless.Settle();
        Assert.Equal(["MK18", "HK416D", "Glock"], First(window, 3));
        window.Close();
    });

    [Fact]
    public Task Ticking_the_box_in_a_long_list_keeps_scroll_position_and_builds_only_visible_rows() => Headless.Run(async () =>
    {
        var window = await OpenAsync(DemoOptions.Instant with { FillerMods = 1000 });
        var list = List(window);
        list.ScrollIntoView(600);
        await Headless.Settle();
        Assert.InRange(list.GetRealizedContainers().Count(), 5, 40);
        var offset = list.Scroll!.Offset.Y;
        Assert.True(offset > 1000);
        window.Model.Rows[600].IsEnabled ^= true;
        await Headless.Settle();
        Assert.Equal(offset, list.Scroll.Offset.Y);

        var watch = Stopwatch.StartNew();
        window.Model.SearchText = "涂装 5";
        await Headless.Settle();
        window.Model.SearchText = "";
        await Headless.Settle();
        Assert.True(watch.ElapsedMilliseconds < 2000, $"filtering 1000 rows twice took {watch.ElapsedMilliseconds} ms");
        window.Close();
    });

    [Fact]
    public Task Files_dropped_on_the_window_are_imported() => Headless.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("ronmods-app-");
        try
        {
            var path = Path.Combine(folder.FullName, "拖进来的.zip");
            await File.WriteAllTextAsync(path, "x", TestContext.Current.CancellationToken);
            var window = await OpenAsync();
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateFile((await window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)))!));

            var point = new Point(500, 300);
            window.DragDrop(point, Avalonia.Input.Raw.RawDragEventType.DragEnter, data, DragDropEffects.Copy);
            Assert.True(window.Find<Border>("DropOverlay")!.IsVisible);
            window.DragDrop(point, Avalonia.Input.Raw.RawDragEventType.Drop, data, DragDropEffects.Copy);
            await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "import dialog");
            Assert.False(window.Find<Border>("DropOverlay")!.IsVisible);
            window.OwnedWindows[0].Close(true);
            await Headless.WaitFor(() => window.Model.Rows.Count == 29, "import");
            Assert.Equal("拖进来的", window.Model.SelectedRows[0].Name);
            window.Close();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    [Fact]
    public Task Typed_notes_are_saved_when_the_window_closes() => Headless.Run(async () =>
    {
        var manager = new DemoManager(DemoOptions.Instant);
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        await manager.ApplyAsync(null, TestContext.Current.CancellationToken);
        await Click(window, 1);
        window.Model.Detail!.Notes = "关窗前写的";
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Close();
        await Headless.WaitFor(() => closed, "close");
        Assert.Equal("关窗前写的", manager.State!.Mods[1].Mod.Notes);
    });

    private static async Task ClickOn(MainWindow window, Control target)
    {
        var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        await Headless.Settle();
    }

    private static async Task OpenGroupsAsync(MainWindow window)
    {
        if (!window.Find<Button>("GroupsButton")!.Flyout!.IsOpen) await ClickOn(window, window.Find<Button>("GroupsButton")!);
    }

    private static IEnumerable<Button> GroupButtons(MainWindow window) => window.Find<ContentControl>("GroupList")!.GetVisualDescendants().OfType<Button>();

    private static Button Of(MainWindow window, GroupViewModel group, object command) =>
        GroupButtons(window).First(b => b.DataContext == group && ReferenceEquals(b.Command, command));

    [Fact]
    public Task Group_list_switches_a_group_with_the_mouse_and_shows_only_its_mods() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        var group = window.Model.Groups[1];
        await OpenGroupsAsync(window);
        await ClickOn(window, Of(window, group, group.ToggleCommand));
        Assert.True(group.IsOn);

        var name = (ToggleButton)Of(window, group, group.ShowCommand);
        await ClickOn(window, name);
        Assert.Equal(4, window.Model.Rows.Count);
        // A choice closes the list; opened again, it shows what is chosen.
        Assert.False(window.Find<Button>("GroupsButton")!.Flyout!.IsOpen);
        await OpenGroupsAsync(window);
        name = (ToggleButton)Of(window, group, group.ShowCommand);
        Assert.True(name.IsChecked);
        // Another group takes its place, and the same click again ends it.
        await ClickOn(window, Of(window, window.Model.Groups[0], window.Model.Groups[0].ShowCommand));
        await OpenGroupsAsync(window);
        Assert.False(((ToggleButton)Of(window, group, group.ShowCommand)).IsChecked);
        await ClickOn(window, Of(window, window.Model.Groups[0], window.Model.Groups[0].ShowCommand));
        Assert.Equal(28, window.Model.Rows.Count);
        window.Close();
    });

    [Fact]
    public Task The_plus_sign_makes_a_group_of_the_selection_only() => Headless.Run(async () =>
    {
        var window = await OpenAsync(DemoOptions.Instant with { Groups = 0 }, 1300);
        await OpenGroupsAsync(window);
        var plus = GroupButtons(window).Single(b => ReferenceEquals(b.Command, window.Model.NewGroupCommand));
        Assert.False(plus.IsEffectivelyEnabled);
        window.Find<Button>("GroupsButton")!.Flyout!.Hide();
        await Headless.Settle();
        await Click(window, 0);
        await OpenGroupsAsync(window);
        plus = GroupButtons(window).Single(b => ReferenceEquals(b.Command, window.Model.NewGroupCommand));
        await ClickOn(window, plus);
        await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "name of the group");
        Assert.False(window.Find<Button>("GroupsButton")!.Flyout!.IsOpen);
        window.OwnedWindows[0].Close(true);
        await Headless.WaitFor(() => window.Model.Groups.Count == 1, "group");
        window.Close();
    });

    // ---- who gets the width ----

    [Fact]
    public Task The_detail_panel_is_there_only_for_a_selection_and_closes_in_two_ways() => Headless.Run(async () =>
    {
        var window = await OpenAsync(width: 1300);
        var (panel, list) = (window.Find<Border>("DetailPanel")!, List(window));
        Assert.False(panel.IsVisible);
        var whole = list.Bounds.Width;
        await Click(window, 1);
        Assert.True(panel.IsVisible);
        Assert.True(list.Bounds.Width < whole - 300);

        await ClickOn(window, panel.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("close") && b.IsEffectivelyVisible));
        Assert.False(panel.IsVisible);
        Assert.Equal(whole, list.Bounds.Width);
        Assert.Equal(0, window.Model.SelectedCount);
        Assert.True(list.ContainerFromIndex(1)!.IsFocused);

        await Click(window, 2);
        await Press(window, PhysicalKey.Escape);
        Assert.False(panel.IsVisible);
        window.Close();
    });

    [Fact]
    public Task The_side_bar_has_only_icons_and_shows_what_is_chosen() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        var (side, profile) = (window.Find<Border>("Sidebar")!, window.Find<ComboBox>("ProfileBox")!);
        // Their names come up after a second.
        foreach (var name in new[] { "FilterRailButton", "GroupsButton", "TagsButton", "HealthButton", "SettingsButton", "MoreButton" })
        {
            var icon = window.Find<Button>(name)!;
            Assert.Equal(1000, ToolTip.GetShowDelay(icon));
            Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(icon) as string), name);
        }
        Assert.Equal(52, side.Bounds.Width);
        await Click(window, 1);
        // The mods have a readable name and hint beside the panel.
        Assert.Equal(52, side.Bounds.Width);
        Assert.True(profile.IsEffectivelyVisible);
        var widths = window.Model.Columns.Measure(window.Find<ColumnsPanel>("HeaderLine")!.Bounds.Width);
        Assert.Equal((0, 0), (widths[(int)ListColumn.Type], widths[(int)ListColumn.Size]));
        Assert.True(widths[(int)ListColumn.Name] >= 200 && widths[(int)ListColumn.Hint] >= 160);

        // Its menus hold the same lists.
        await ClickOn(window, window.Find<Button>("GroupsButton")!);
        var group = window.Model.Groups[1];
        var content = (Control)((Flyout)window.Find<Button>("GroupsButton")!.Flyout!).Content!;
        await ClickOn(window, content.GetVisualDescendants().OfType<ToggleButton>().First(b => b.DataContext == group));
        Assert.Same(group, window.Model.SelectedGroup);
        Assert.False(window.Find<Button>("GroupsButton")!.Flyout!.IsOpen);

        // The icon shows that a group is chosen, and the strip above the list leads out of it.
        static Avalonia.Media.Color? Ground(Button b) => (b.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First().Background as Avalonia.Media.ISolidColorBrush)?.Color;
        var (chosenIcon, otherIcon, strip) = (window.Find<Button>("GroupsButton")!, window.Find<Button>("TagsButton")!, window.Find<Border>("ShownStrip")!);
        await Headless.Settle();
        Assert.NotEqual(Ground(otherIcon), Ground(chosenIcon));
        Assert.True(strip.IsEffectivelyVisible);
        await ClickOn(window, window.Find<Button>("LeaveFilterButton")!);
        Assert.Null(window.Model.SelectedGroup);
        Assert.False(strip.IsVisible);

        // So does "all" in the menu of the filters, where nothing is marked while a group is shown.
        window.Model.ToggleGroupFilter(group);
        await ClickOn(window, window.Find<Button>("FilterRailButton")!);
        var filters = (ListBox)((Flyout)window.Find<Button>("FilterRailButton")!.Flyout!).Content!;
        Assert.Null(filters.SelectedItem);
        await ClickOn(window, filters.ContainerFromIndex(0)!);
        Assert.Null(window.Model.SelectedGroup);
        Assert.False(window.Find<Button>("FilterRailButton")!.Flyout!.IsOpen);
        await ClickOn(window, window.Find<Button>("FilterRailButton")!);
        Assert.Same(window.Model.Filters[0], filters.SelectedItem);
        // Another filter works within the group, and is marked when the list is opened again.
        window.Model.ToggleGroupFilter(group);
        await ClickOn(window, filters.ContainerFromIndex(1)!);
        Assert.Same(group, window.Model.SelectedGroup);
        Assert.Equal(ModFilter.Enabled, window.Model.Filter);
        await ClickOn(window, window.Find<Button>("FilterRailButton")!);
        Assert.Same(window.Model.Filters[1], filters.SelectedItem);
        window.Find<Button>("FilterRailButton")!.Flyout!.Hide();
        await Headless.Settle();

        window.Width = 1300;
        await Headless.Settle();
        Assert.Equal(52, side.Bounds.Width);
        Assert.True(profile.IsEffectivelyVisible);
        window.Close();
    });

    [Theory]
    [InlineData(1000, false)]
    [InlineData(1000, true)]
    [InlineData(1180, true)]
    public Task Nothing_in_the_toolbar_or_the_side_bar_overlaps(double width, bool selected) => Headless.Run(async () =>
    {
        var window = await OpenAsync(DemoOptions.Instant with { Groups = 30, FillerMods = 900 }, width);
        if (selected) await Click(window, 0);
        var line = new[] { "SearchBox", "DirectionButton", "NoticesButton", "ImportButton", "ImportMenuButton", "LaunchButton" }.Select(n => window.Find<Control>(n)!)
            .Select(c => (Left: c.TranslatePoint(default, window)!.Value.X, c.Bounds.Width)).ToList();
        Assert.All(line, c => Assert.True(c.Width > 20));
        Assert.True(line[0].Width > 180);
        for (var i = 1; i < line.Count; i++) Assert.True(line[i - 1].Left + line[i - 1].Width <= line[i].Left + 1.5, $"{i}");
        Assert.True(line[^1].Left + line[^1].Width <= width - 15);
        // Thirty groups scroll; the buttons below stay.
        var side = window.Find<Border>("Sidebar")!;
        var more = window.Find<Button>("MoreButton")!;
        var corner = more.TranslatePoint(new Point(more.Bounds.Width, more.Bounds.Height), side)!.Value;
        Assert.True(corner.X <= side.Bounds.Width && corner.Y <= side.Bounds.Height, $"{corner} in {side.Bounds.Size}");
        window.Close();
    });

    [Fact]
    public Task Notices_wait_behind_their_button() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        var panel = window.Find<Border>("NoticesPanel")!;
        Assert.Equal("2 条提示", window.Model.NoticesText);
        Assert.False(panel.IsVisible);
        await ClickOn(window, window.Find<ToggleButton>("NoticesButton")!);
        Assert.True(panel.IsVisible);
        window.Model.DismissAllNoticesCommand.Execute(null);
        await Headless.Settle();
        Assert.False(panel.IsVisible || window.Find<ToggleButton>("NoticesButton")!.IsVisible);
        window.Close();
    });

    [Fact]
    public Task Row_menu_lists_the_groups_and_adds_the_selection() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        await Click(window, 2);
        await Gallery.RightClick(window, 2, openGroups: true);
        var menu = window.Find<MenuItem>("GroupMenu")!;
        var target = menu.Items.OfType<MenuItem>().Single(i => ReferenceEquals(i.CommandParameter, window.Model.Groups[0]));
        await ClickOn(window, target);
        await Headless.WaitFor(() => window.Model.Groups[0].Members.Count == 5, "joined");
        window.Close();
    });

    [Theory]
    [InlineData("DetailGroupButton", 1)]
    [InlineData("MultiGroupButton", 2)]
    public Task Group_buttons_of_the_panel_open_a_filled_menu(string button, int selected) => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        await Click(window, 0);
        if (selected > 1) await Click(window, 2, RawInputModifiers.Control);
        await ClickOn(window, window.Find<Button>(button)!);
        var entries = window.GetVisualDescendants().OfType<MenuItem>().ToList();
        Assert.Equal(5, entries.Count);
        Assert.All(entries, e => Assert.True(e.IsEffectivelyVisible && e.Bounds is { Width: > 40, Height: > 10 }, $"{e.Bounds}"));
        await ClickOn(window, entries.Single(e => e.Header as string == "移出分组"));
        await Headless.WaitFor(() => window.Model.Groups[1].Members.Count == 3, "left the group");
        window.Close();
    });

    [Fact]
    public Task Ctrl_v_with_an_address_asks_nexus_but_a_text_box_keeps_its_own_paste() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText("https://www.nexusmods.com/readyornot/mods/8536"));
        await window.Clipboard!.SetDataAsync(data);

        await Press(window, PhysicalKey.F, RawInputModifiers.Control);
        await Press(window, PhysicalKey.V, RawInputModifiers.Control);
        Assert.Empty(window.OwnedWindows);

        window.Model.SearchText = string.Empty;
        await Headless.Settle();
        await Click(window, 1);
        await Press(window, PhysicalKey.V, RawInputModifiers.Control);
        await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "nexus dialog");
        window.OwnedWindows[0].Close(true);
        await Headless.WaitFor(() => window.Model.ResultText.Contains("浏览器"), "opened");
        window.Close();
    });

    [Theory]
    [InlineData(1920, 1040, 1180, 760, 1000, 640)] // 1080p at 100 %: untouched
    [InlineData(1280, 672, 1180, 632, 1000, 632)]  // 150 %
    [InlineData(1097, 569, 1081, 529, 1000, 529)]  // 175 %
    public Task Window_starts_inside_a_small_work_area(double width, double height, double w, double h, double minW, double minH) => Headless.Run(() =>
    {
        var window = new MainWindow(new DemoManager(DemoOptions.Instant), new DemoDialogs(), new DemoPageOpener()) { Width = 1180, Height = 760, MinWidth = 1000, MinHeight = 640 };
        window.FitInto(new Size(width, height));
        Assert.Equal((w, h, minW, minH), (window.Width, window.Height, window.MinWidth, window.MinHeight));
        return Task.CompletedTask;
    });

    private static MainWindow Opened(HookedManager manager, Contracts.WindowSize? size = null)
    {
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener(), size: size);
        window.Show();
        return window;
    }

    [Fact]
    public Task The_window_opens_as_big_as_it_was_left() => Headless.Run(async () =>
    {
        var manager = new HookedManager { Adjust = s => s with { Preview = new([], []) } };
        var window = Opened(manager);
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        // Opening it is no change.
        await Task.Delay(700);
        Assert.Null(manager.State!.Settings.Window);
        (window.Width, window.Height) = (1300, 720);
        await Headless.WaitFor(() => manager.State!.Settings.Window is not null, "size");
        Assert.Equal(new Contracts.WindowSize(1300, 720, false), manager.State!.Settings.Window);
        // Closed before the edge came to rest.
        (window.Width, window.Height) = (1200, 700);
        await Headless.WaitFor(() => window.ClientSize.Width == 1200, "resize");
        window.Close();
        await Headless.WaitFor(() => !window.IsVisible, "close");
        Assert.Equal(new Contracts.WindowSize(1200, 700, false), manager.State!.Settings.Window);

        var again = Opened(new HookedManager(), new Contracts.WindowSize(1200, 700, false));
        Assert.Equal((1200, 700), (again.Width, again.Height));
        again.Close();
    });

    [Fact]
    public Task A_maximised_window_keeps_the_size_to_go_back_to() => Headless.Run(async () =>
    {
        var manager = new HookedManager();
        var window = Opened(manager, new Contracts.WindowSize(1250, 700, true));
        Assert.Equal((WindowState.Maximized, 1250), (window.WindowState, window.Width));
        window.WindowState = WindowState.Normal;
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        await Headless.WaitFor(() => manager.State!.Settings.Window is { Maximized: false }, "size");
        window.WindowState = WindowState.Maximized;
        await Headless.WaitFor(() => manager.State!.Settings.Window is { Maximized: true }, "maximised");
        window.Close();
    });

    /// <summary>Saved on a big screen, or typed in.</summary>
    [Fact]
    public Task A_size_that_does_not_fit_is_put_right() => Headless.Run(() =>
    {
        var small = new MainWindow(new HookedManager(), new DemoDialogs(), new DemoPageOpener(), size: new Contracts.WindowSize(300, 200, false));
        Assert.Equal((small.MinWidth, small.MinHeight), (small.Width, small.Height));
        var big = new MainWindow(new HookedManager(), new DemoDialogs(), new DemoPageOpener(), size: new Contracts.WindowSize(3800, 2000, false));
        big.FitInto(new Size(1920, 1040));
        Assert.Equal((1904, 1000), (big.Width, big.Height));
        return Task.CompletedTask;
    });
}
