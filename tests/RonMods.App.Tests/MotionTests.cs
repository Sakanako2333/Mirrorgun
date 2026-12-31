using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.VisualTree;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Ui;

namespace RonMods.App.Tests;

/// <summary>What moves ends exactly where it would have been without, and nobody has to wait for it.</summary>
public class MotionTests
{
    private static async Task WithMotionAsync(Func<MainWindow, Task> body, bool motion = true)
    {
        Motion.IsOn = motion;
        try
        {
            var window = new MainWindow(new DemoManager(DemoOptions.Instant), new RonMods.Dialogs.Dialogs(), new DemoPageOpener()) { Width = 1280, Height = 800 };
            window.Show();
            await Headless.WaitFor(() => window.Model.State is not null, "start");
            await RestAsync();
            await body(window);
            window.Model.Dispose();
            foreach (var dialog in window.OwnedWindows.ToList()) dialog.Close();
            window.Hide();
        }
        finally { Motion.IsOn = false; }
    }

    /// <summary>Until everything has ended. Animations go by the real time, but only move when something is drawn.</summary>
    internal static async Task RestAsync()
    {
        for (var time = System.Diagnostics.Stopwatch.StartNew(); time.ElapsedMilliseconds < 450; await Task.Delay(15)) await FrameAsync();
        await FrameAsync();
        await Headless.Settle();
    }

    private static async Task FrameAsync()
    {
        await Headless.Settle();
        // One and not two: an animation begins with the first, and on a slow computer much of it is over by the second.
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
    }

    private static void SelectRow(MainWindow window, int row)
    {
        window.Model.Selection.Clear();
        window.Model.Selection.Select(row);
    }

    private static byte[] Pixels(Window window)
    {
        using var frame = window.CaptureRenderedFrame()!;
        using var data = frame.Lock();
        var bytes = new byte[data.RowBytes * data.Size.Height];
        Marshal.Copy(data.Address, bytes, 0, bytes.Length);
        return bytes;
    }

    /// <summary>Where the pictures differ. Text that was moved may be a shade off, which nobody sees.</summary>
    private static string Difference(byte[] one, byte[] other, int width)
    {
        var (left, top, right, bottom, most) = (int.MaxValue, int.MaxValue, -1, -1, 0);
        for (var i = 0; i < one.Length; i++)
        {
            var by = Math.Abs(one[i] - other[i]);
            if (by <= 2) continue;
            var (x, y) = (i / 4 % width, i / 4 / width);
            (left, top, right, bottom, most) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y), Math.Max(most, by));
        }
        return right < 0 ? "" : $"({left},{top})-({right},{bottom}), by up to {most}";
    }

    [Fact(DisplayName = "坏了的话：动完以后停的位置不对，或者有东西一直半透明")]
    public Task At_rest_the_window_looks_as_it_does_without_motion() => Headless.Run(async () =>
    {
        var pictures = new List<List<byte[]>>();
        foreach (var motion in new[] { false, true })
        {
            var taken = new List<byte[]>();
            pictures.Add(taken);
            await WithMotionAsync(async w =>
            {
                Assert.Equal(motion, w.Classes.Contains("motion"));
                taken.Add(Pixels(w));
                SelectRow(w, 8);
                await RestAsync();
                taken.Add(Pixels(w));
                await w.Model.MoveDownCommand.ExecuteAsync(null);
                w.Model.NoticesExpanded = true;
                await RestAsync();
                taken.Add(Pixels(w));
            }, motion);
        }
        for (var i = 0; i < pictures[0].Count; i++) Assert.Equal("", Difference(pictures[0][i], pictures[1][i], 1280));
    });

    [Fact]
    public Task The_details_slide_in_and_can_be_used_at_once() => Headless.Run(() => WithMotionAsync(async w =>
    {
        var panel = w.Find<Border>("DetailPanel")!;
        SelectRow(w, 8);
        await FrameAsync();
        Assert.InRange(panel.Opacity, 0, 0.95);
        Assert.True(panel is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsHitTestVisible: true });
        await RestAsync();
        Assert.Equal(1, panel.Opacity);
    }));

    [Theory(DisplayName = "坏了的话：调整顺序时行没有滑过去，或者滑完没有回到位置")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Rows_glide_to_their_new_place(bool dragged) => Headless.Run(() => WithMotionAsync(async w =>
    {
        var list = w.Find<ListBox>("ModList")!;
        double Shift(object row) => list.GetRealizedContainers().Single(c => c.DataContext == row).RenderTransform?.Value.M32 ?? 0;
        SelectRow(w, 3);
        await RestAsync();
        var (moved, next) = (w.Model.Rows[3], w.Model.Rows[4]);
        if (dragged)
        {
            var from = Gallery.RowPoint(w, 3);
            w.MouseDown(from, MouseButton.Left);
            w.MouseMove(from.WithY(from.Y + 20));
            w.MouseMove(from.WithY(from.Y + 44));
            w.MouseUp(from.WithY(from.Y + 44), MouseButton.Left);
        }
        else await w.Model.MoveDownCommand.ExecuteAsync(null);
        await FrameAsync();
        Assert.Equal((next, moved), (w.Model.Rows[3], w.Model.Rows[4]));
        Assert.InRange(Shift(next), 1, 32);
        // The one in the hand is there already.
        if (dragged) Assert.Equal(0, Shift(moved));
        else Assert.InRange(Shift(moved), -32, -1);
        await RestAsync();
        Assert.Equal((0, 0), (Shift(next), Shift(moved)));
    }));

    [Theory(DisplayName = "坏了的话：光标划过时，行和图标按钮闪一下亮灰")]
    [InlineData("row")]
    [InlineData("GroupsButton")]
    [InlineData("SettingsButton")]
    public Task What_the_mouse_passes_never_gets_lighter_than_it_ends(string what) => Headless.Run(async () =>
    {
        var before = Application.Current!.RequestedThemeVariant;
        Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        try
        {
            await WithMotionAsync(async w =>
            {
                var target = what == "row" ? w.Find<ListBox>("ModList")!.ContainerFromIndex(5)! : w.Find<Button>(what)!;
                // A place without a letter or an icon
                var at = target.TranslatePoint(what == "row" ? new Point(300, 3) : new Point(5, target.Bounds.Height / 2), w)!.Value;
                byte Light()
                {
                    using var frame = w.CaptureRenderedFrame()!;
                    using var data = frame.Lock();
                    return Marshal.ReadByte(data.Address, (int)at.Y * data.RowBytes + (int)at.X * 4 + 1);
                }
                async Task<List<byte>> WatchAsync(Point to)
                {
                    w.MouseMove(to);
                    var seen = new List<byte>();
                    for (var time = System.Diagnostics.Stopwatch.StartNew(); time.ElapsedMilliseconds < 300; await Task.Delay(5)) { await Headless.Settle(); seen.Add(Light()); }
                    return seen;
                }
                var rest = Light();
                var onto = await WatchAsync(at);
                Assert.True(onto[^1] > rest);
                Assert.All(onto, l => Assert.InRange(l, rest, onto[^1] + 1));
                Assert.All(await WatchAsync(new Point(900, 790)), l => Assert.InRange(l, rest, onto[^1] + 1));
            });
        }
        finally { Application.Current.RequestedThemeVariant = before; }
    });

    [Fact]
    public Task A_search_lets_no_row_glide() => Headless.Run(() => WithMotionAsync(async w =>
    {
        w.Model.SearchText = "ai";
        await FrameAsync();
        Assert.All(w.Find<ListBox>("ModList")!.GetRealizedContainers(), c => Assert.Equal(0, c.RenderTransform?.Value.M32 ?? 0));
    }));

    [Fact]
    public Task Only_the_tick_that_was_set_is_drawn_and_not_the_others() => Headless.Run(() => WithMotionAsync(async w =>
    {
        var boxes = w.Find<ListBox>("ModList")!.GetVisualDescendants().OfType<CheckBox>().ToList();
        Assert.DoesNotContain(boxes, b => b.Classes.Contains("tapped"));
        var box = boxes.First(b => b.IsChecked == false);
        var point = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), w)!.Value;
        w.MouseDown(point, MouseButton.Left);
        w.MouseUp(point, MouseButton.Left);
        await Headless.Settle();
        Assert.True(((ModRowViewModel)box.DataContext!).IsEnabled);
        Assert.Equal([box], boxes.Where(b => b.Classes.Contains("tapped")));
        await Headless.WaitFor(() => !box.Classes.Contains("tapped"), "the end of it");
    }));

    [Fact]
    public Task Menus_and_dialogs_come_up_softly_and_end_solid() => Headless.Run(() => WithMotionAsync(async w =>
    {
        foreach (var (name, inside) in new[] { ("GroupsButton", "GroupList"), ("MoreButton", "AboutMenu") })
        {
            var button = w.Find<Button>(name)!;
            button.Flyout!.ShowAt(button);
            await FrameAsync();
            var shown = (inside == "GroupList" ? w.Find<Control>(inside)! : w.Find<MenuItem>(inside)!).GetVisualAncestors().OfType<Control>().First(c => c is FlyoutPresenter or MenuFlyoutPresenter);
            Assert.InRange(shown.Opacity, 0, 0.95);
            await RestAsync();
            Assert.Equal(1, shown.Opacity);
            button.Flyout.Hide();
        }
        _ = w.Model.OpenAboutCommand.ExecuteAsync(null);
        await Headless.WaitFor(() => w.OwnedWindows.Count == 1, "the dialog");
        var dialog = (Window)w.OwnedWindows[0];
        Assert.Contains("motion", dialog.Classes);
        await RestAsync();
        var content = dialog.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First(p => p.Name == "PART_ContentPresenter" && p.TemplatedParent == dialog);
        Assert.Equal(1, content.Opacity);
    }));

    [Fact]
    public void The_setting_of_Windows_can_be_read()
    {
        // On a computer without animations it is false; what matters is that asking works.
        var wanted = Motion.IsWanted();
        if (!OperatingSystem.IsWindows()) Assert.True(wanted);
        Assert.False(Motion.IsOn);
    }

    [Theory(DisplayName = "坏了的话：有更新只剩一个箭头，或者预览按钮还叫“查看”")]
    [InlineData("MK18", "有更新")]
    [InlineData("真实枪声", "可能有新版")]
    public Task What_was_hard_to_understand_is_said_in_words(string mod, string words) => Headless.Run(() => WithMotionAsync(async w =>
    {
        var row = w.Model.Rows.First(r => r.Name.Contains(mod));
        var container = w.Find<ListBox>("ModList")!.GetRealizedContainers().Single(c => c.DataContext == row);
        var shown = container.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains(words, shown);
        Assert.Equal("预览改动", w.Find<Button>("ReviewButton")!.Content);
        var grouped = w.Find<ListBox>("ModList")!.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("grouptag") && b.IsEffectivelyVisible);
        Assert.Single(grouped.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>());
        await Task.CompletedTask;
    }, motion: false));
}
