using Avalonia;
using Avalonia.Controls;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Media;
using Avalonia.VisualTree;
using RonMods.App.Demo;

namespace RonMods.App.Tests;

/// <summary>Whether the small parts sit where they should. An eye sees one pixel, but only when it looks for it.</summary>
public class PartsTests
{
    private static async Task<MainWindow> OpenAsync()
    {
        var window = new MainWindow(new DemoManager(DemoOptions.Instant), new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        await Headless.Settle();
        return window;
    }

    /// <summary>Where the drawn shape is, not the box it was given.</summary>
    private static Point MiddleOfShape(Path path, Visual within)
    {
        var drawn = path.RenderedGeometry!.Bounds;
        return path.TranslatePoint(drawn.Center, within)!.Value;
    }

    private static T Part<T>(Visual owner, string name) where T : Control => owner.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static void AssertTickInTheMiddle(Control owner)
    {
        var box = Part<Border>(owner, "box");
        var tick = MiddleOfShape(Part<Path>(owner, "tick"), box);
        Assert.Equal(box.Bounds.Width / 2, tick.X, 0.51);
        // Not the exact middle: the long arm pulls the eye up, so the tick is set a little lower.
        Assert.InRange(tick.Y - box.Bounds.Height / 2, 0.4, 1.2);
    }

    [Fact]
    public Task Ticks_look_centred_in_their_boxes() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        AssertTickInTheMiddle(window.Find<ListBox>("ModList")!.GetVisualDescendants().OfType<CheckBox>().First(c => c.IsChecked == true));
        window.Find<Button>("GroupsButton")!.Flyout!.ShowAt(window.Find<Button>("GroupsButton")!);
        await Headless.Settle();
        AssertTickInTheMiddle(window.Find<ContentControl>("GroupList")!.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("on")));

        // The one of the dialogs, with a text and without.
        var plain = new Window { Width = 300, Height = 200, Content = new StackPanel { Children = { new CheckBox { IsChecked = true, Content = "导入后自动启用" }, new CheckBox { IsChecked = true, MinHeight = 0 } } } };
        plain.Show();
        await Headless.Settle();
        foreach (var box in plain.GetVisualDescendants().OfType<CheckBox>()) AssertTickInTheMiddle(box);
        var text = plain.GetVisualDescendants().OfType<TextBlock>().First();
        var frame = plain.GetVisualDescendants().OfType<Border>().First(b => b.Name == "box");
        Assert.Equal(frame.TranslatePoint(new Point(0, frame.Bounds.Height / 2), plain)!.Value.Y, text.TranslatePoint(new Point(0, text.Bounds.Height / 2), plain)!.Value.Y, 1.0);
        plain.Close();
        window.Close();
    });

    [Fact]
    public Task Icons_are_square_so_that_none_sticks_to_the_top_of_its_box() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        var crooked = new List<string>();
        foreach (var name in new[] { "Search", "Warning", "Info", "Check", "Plus", "Minus", "Swap", "Close", "ChevronDown", "List", "Folder", "Tag", "Health", "Settings", "Update", "Play", "More", "Grip", "Import" })
        {
            var bounds = ((Geometry)window.FindResource("Icon" + name)!).Bounds;
            if (Math.Abs(bounds.Width - bounds.Height) > 0.6) crooked.Add($"{name} {bounds.Width:0.0} x {bounds.Height:0.0}");
        }
        Assert.Empty(crooked);
        window.Close();
    });

    [Fact]
    public Task Everything_in_the_toolbar_has_one_height() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        var tops = new[] { "ProfileBox", "SearchBox", "DirectionButton", "NoticesButton", "ImportButton", "ImportMenuButton", "LaunchButton" }
            .Select(n => window.Find<Control>(n)!).Select(c => (c.Name, c.TranslatePoint(default, window)!.Value.Y, c.Bounds.Height)).ToList();
        Assert.All(tops, t => Assert.Equal((tops[0].Y, 34.0), (t.Y, t.Height)));
        window.Close();
    });
}
