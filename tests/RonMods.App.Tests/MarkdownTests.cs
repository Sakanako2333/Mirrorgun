using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using RonMods.App.Demo;
using RonMods.App.Reading;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

public class MarkdownTests
{
    internal const string Guide = """
        # Better Doors

        Doors that **break** when they are *kicked*, not ~~before~~. Needs [UE4SS](https://github.com/UE4SS-RE/RE-UE4SS), see <https://example.com/help>.
        This line was begun with Enter.

        ![A broken door](https://example.com/door.png)

        ## Install

        1. Copy `BetterDoors` to:
           ```
           ReadyOrNot\Binaries\Win64\ue4ss\Mods
           ```
        2. Start the game
           - in single player
           - or as the **host**

        - [x] Works in co-op
        - [ ] Works in VR

        | Setting | Default | What it does |
        |---|:-:|---|
        | `Force` | 1.5 | How hard a kick is. With a larger number the door flies further into the room and may hit whoever stands behind it. |
        | `Sound` | on | [All sounds](docs/sounds.md) |

        > Remove older versions first.

        ---
        <b>Not</b> bold &amp; not a page.
        """;

    private static async Task<(MainWindow Window, List<Uri> Opened)> OpenAsync(string text, string path = "README.md", double width = 1000)
    {
        var manager = new HookedManager { Documents = [new(path, text, null)] };
        var opener = new Browser();
        var window = new MainWindow(manager, new RonMods.Dialogs.Dialogs(), opener) { Width = width, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        window.Model.SelectOnly(window.Model.Rows.First(r => r.Name.Contains("Forest House")));
        window.Model.IsDetailFull = true;
        await Headless.Settle();
        return (window, opener.Opened);
    }

    private sealed class Browser : IPageOpener
    {
        public List<Uri> Opened { get; } = [];
        public Task<bool> OpenAsync(Uri page) { Opened.Add(page); return Task.FromResult(true); }
    }

    private static MarkdownView View(MainWindow window) => window.Find<MarkdownView>("FormattedDocument")!;
    private static List<LinkTextBlock> Texts(MainWindow window) => [.. View(window).GetVisualDescendants().OfType<LinkTextBlock>()];
    private static string Words(LinkTextBlock text) => string.Concat(text.Inlines!.OfType<Run>().Select(r => r.Text));

    [Fact]
    public Task A_guide_is_laid_out_and_the_source_is_one_click_away() => Headless.Run(async () =>
    {
        var (window, _) = await OpenAsync(Guide);
        Assert.True(View(window).IsEffectivelyVisible);
        Assert.False(View(window).IsPlain);
        Assert.False(window.Find<Control>("DocumentText")!.IsVisible);
        var texts = Texts(window);
        var all = texts.Select(Words).ToList();
        Assert.Equal((22d, FontWeight.SemiBold), (texts[0].FontSize, texts[0].FontWeight));
        Assert.Equal("Better Doors", all[0]);
        Assert.Contains(all, t => t.Contains("Doors that break when they are kicked, not before.") && t.Contains("\nThis line was begun with Enter."));
        Assert.Contains("[图片：A broken door]", all);
        Assert.Contains(all, t => t.StartsWith("☑", StringComparison.Ordinal) && t.Contains("Works in co-op"));
        // HTML is only text.
        Assert.Contains("<b>Not</b> bold & not a page.", all);
        Assert.Contains(View(window).GetVisualDescendants().OfType<SelectableTextBlock>(), t => t.Text?.Trim() == @"ReadyOrNot\Binaries\Win64\ue4ss\Mods");
        Assert.Equal(FontWeight.Bold, texts[1].Inlines!.OfType<Run>().Single(r => r.Text == "break").FontWeight);

        var source = window.Find<Control>("SourceButton")!;
        var at = source.TranslatePoint(new Point(source.Bounds.Width / 2, source.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        await Headless.Settle();
        Assert.False(View(window).IsEffectivelyVisible);
        Assert.Equal(Guide, window.Find<SelectableTextBlock>("DocumentText")!.Text);
        window.Close();
    });

    [Fact]
    public Task Text_files_stay_as_they_are() => Headless.Run(async () =>
    {
        var (window, _) = await OpenAsync("# not a heading\n*** stars ***", "readme.txt");
        Assert.False(View(window).IsEffectivelyVisible || window.Find<Control>("SourceButton")!.IsEffectivelyVisible);
        Assert.Equal("# not a heading\n*** stars ***", window.Find<SelectableTextBlock>("DocumentText")!.Text);
        window.Close();
    });

    [Fact]
    public Task A_link_opens_after_its_address_was_shown() => Headless.Run(async () =>
    {
        var (window, opened) = await OpenAsync(Guide);
        var text = Texts(window)[1];
        Assert.Equal(["https://github.com/UE4SS-RE/RE-UE4SS", "https://example.com/help"], text.Links.Select(l => l.Page.AbsoluteUri));
        var link = text.Links[0];
        Assert.Equal("UE4SS", Words(text)[link.Start..link.End]);
        // The second one lies on the second line or beyond a break as well: found by its place, not by counting.
        foreach (var l in text.Links)
        {
            var box = text.TextLayout.HitTestTextPosition(l.Start + 1);
            Assert.Equal(l.Page, text.LinkAt(box.Center));
        }
        Assert.Null(text.LinkAt(text.TextLayout.HitTestTextPosition(1).Center));

        var at = text.TranslatePoint(text.TextLayout.HitTestTextPosition(link.Start + 1).Center, window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "question");
        Assert.Empty(opened);
        Assert.Contains(window.OwnedWindows[0].GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("https://github.com/UE4SS-RE/RE-UE4SS") == true);
        window.OwnedWindows[0].Close(false);
        await Headless.Settle();
        Assert.Empty(opened);

        // The other one: a second click at the same place would be a double click, which selects the word.
        at = text.TranslatePoint(text.TextLayout.HitTestTextPosition(text.Links[1].Start + 1).Center, window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "question");
        window.OwnedWindows[0].Close(true);
        await Headless.WaitFor(() => opened.Count == 1, "browser");
        Assert.Equal("https://example.com/help", opened[0].AbsoluteUri);
        window.Close();
    });

    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("http://example.com", true)]
    [InlineData("docs/sounds.md", false)]
    [InlineData("#install", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData(@"C:\Windows\System32\calc.exe", false)]
    [InlineData(@"\\server\share\x.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ms-settings:", false)]
    [InlineData("mailto:a@example.com", false)]
    [InlineData("https://www.nexusmods.com@example.com/", false)]
    [InlineData(null, false)]
    public void Only_pages_of_the_web_are_links(string? address, bool isPage) => Assert.Equal(isPage, MarkdownText.PageOf(address) is not null);

    [Fact]
    public void An_address_that_only_looks_like_another_is_shown_as_what_it_is() =>
        Assert.StartsWith("https://xn--", MarkdownText.Shown(new Uri("https://nexusmоds.com/readyornot")));

    [Theory]
    [InlineData(1000)]
    [InlineData(1440)]
    public Task Everything_stays_inside_the_window(double width) => Headless.Run(async () =>
    {
        var wide = Guide + "\n\n" + new string('w', 400) + "\n\n```\n" + new string('c', 400) + "\n```\n\n| a | b | c | d | e | f | g | h |\n|-|-|-|-|-|-|-|-|\n|" + string.Concat(Enumerable.Repeat(" https://example.com/a-long-address/without-a-space |", 8));
        var (window, _) = await OpenAsync(wide, width: width);
        foreach (var part in View(window).GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible))
        {
            var right = part.TranslatePoint(new Point(part.Bounds.Width, 0), window)!.Value.X;
            Assert.True(right <= window.ClientSize.Width - 16, $"{part.GetType().Name} ends at {right} of {window.ClientSize.Width}");
        }
        window.Close();
    });

    [Fact]
    public Task What_cannot_be_laid_out_is_shown_as_written() => Headless.Run(async () =>
    {
        var deep = string.Concat(Enumerable.Repeat("> ", 600)) + "deep";
        var endless = string.Join("\n\n", Enumerable.Range(0, 9000).Select(i => $"line {i}"));
        foreach (var text in new[] { deep, endless })
        {
            var (window, _) = await OpenAsync(text);
            Assert.True(View(window).IsPlain);
            Assert.Equal(text, ((SelectableTextBlock)View(window).Child!).Text);
            window.Close();
        }
    });

    [Fact]
    public void The_lines_beside_the_list_have_no_marks()
    {
        var preview = DocumentViewModel.Of([new("README.md", Guide, null)])[0].Preview;
        Assert.StartsWith("Better Doors\nDoors that break when they are kicked", preview);
        Assert.DoesNotContain("**", preview);
        Assert.DoesNotContain("](", preview);
        Assert.StartsWith("# as it is", DocumentViewModel.Of([new("readme.txt", "# as it is", null)])[0].Preview);
    }
}
