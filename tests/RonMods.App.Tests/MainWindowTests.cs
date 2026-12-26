using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using RonMods.App.Demo;
using RonMods.App.ViewModels;

namespace RonMods.App.Tests;

public class MainWindowTests
{
    private static async Task<MainWindow> OpenAsync(DemoOptions? options = null)
    {
        var window = new MainWindow(new DemoManager(options ?? DemoOptions.Instant), new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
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
        var point = Gallery.RowPoint(window, row).WithX(200);
        window.MouseDown(point, MouseButton.Left, modifiers);
        window.MouseUp(point, MouseButton.Left, modifiers);
        await Headless.Settle();
    }

    private static string[] First(MainWindow window, int count) => window.Model.Rows.Take(count).Select(r => r.Name.Split(' ')[0]).ToArray();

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

    private static IEnumerable<Button> GroupButtons(MainWindow window) =>
        ((Control)((Flyout)window.Find<Button>("GroupsButton")!.Flyout!).Content!).GetVisualDescendants().OfType<Button>();

    [Fact]
    public Task Group_list_switches_a_group_with_the_mouse_and_shows_only_its_mods() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        await ClickOn(window, window.Find<Button>("GroupsButton")!);
        var group = window.Model.Groups[1];
        await ClickOn(window, GroupButtons(window).First(b => b.DataContext == group && ReferenceEquals(b.Command, group.ToggleCommand)));
        Assert.True(group.IsOn);

        await ClickOn(window, GroupButtons(window).First(b => b.DataContext == group && ReferenceEquals(b.Command, group.ShowCommand)));
        Assert.Equal(4, window.Model.Rows.Count);
        Assert.False(window.Find<Button>("GroupsButton")!.Flyout!.IsOpen);
        window.Close();
    });

    [Fact]
    public Task Group_button_is_absent_without_groups_and_nothing_overlaps_with_thirty() => Headless.Run(async () =>
    {
        var window = await OpenAsync(DemoOptions.Instant with { Groups = 0 });
        Assert.False(window.Find<Button>("GroupsButton")!.IsVisible);
        window.Close();

        window = await OpenAsync(DemoOptions.Instant with { Groups = 30, FillerMods = 900 });
        window.Model.ToggleGroupFilter(window.Model.Groups[0]);
        window.Model.ShowAllCommand.Execute(null);
        await Headless.Settle();
        var boxes = new Control[] { window.Find<ListBox>("FilterList")!, window.Find<Button>("GroupsButton")!, window.Find<Button>("OrderButton")! }
            .Select(c => (Left: c.TranslatePoint(default, window)!.Value.X, c.Bounds.Width)).ToList();
        Assert.True(boxes[0].Left + boxes[0].Width <= boxes[1].Left);
        Assert.True(boxes[1].Left + boxes[1].Width <= boxes[2].Left);
        Assert.True(boxes[1].Width > 60);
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
}
