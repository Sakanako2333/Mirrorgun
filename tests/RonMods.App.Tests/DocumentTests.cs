using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

public class DocumentTests
{
    private static async Task<MainWindow> OpenAsync(string name)
    {
        var window = new MainWindow(new DemoManager(DemoOptions.Instant), new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        window.Model.SelectOnly(window.Model.Rows.First(r => r.Name.Contains(name)));
        await Headless.Settle();
        return window;
    }

    private static T Named<T>(MainWindow window, string name) where T : Control => window.Find<T>(name)!;

    /// <summary>With the list as well: the box takes back a document that is not in it.</summary>
    private static void Show(MainWindow window, DocumentViewModel document)
    {
        window.Model.Detail!.Documents = [document, document with { Title = "y", Path = "y" }];
        window.Model.Detail.SelectedDocument = document;
    }

    private static async Task Click(MainWindow window, string name)
    {
        var button = Named<Button>(window, name);
        Assert.True(button.IsEffectivelyVisible, name);
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        await Headless.Settle();
    }

    private static async Task Press(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        await Headless.Settle();
    }

    [Fact]
    public Task The_panel_fills_the_window_and_comes_back() => Headless.Run(async () =>
    {
        var window = await OpenAsync("Forest House");
        Assert.True(Named<Control>(window, "DocumentPreview").IsEffectivelyVisible);
        Assert.False(Named<Control>(window, "DocumentReader").IsVisible);
        Named<TextBox>(window, "NotesBox").Text = "typed before";

        await Click(window, "ReadDocumentButton");
        foreach (var hidden in new[] { "Sidebar", "MainArea", "ModList", "SearchBox", "DocumentPreview", "DetailCloseButton" }) Assert.False(Named<Control>(window, hidden).IsEffectivelyVisible, hidden);
        foreach (var shown in new[] { "DocumentText", "NotesBox", "LeaveFullButton", "ApplyButton" }) Assert.True(Named<Control>(window, shown).IsEffectivelyVisible, shown);
        Assert.True(Named<Control>(window, "DetailPageHost").Bounds.Width > 900);
        Assert.Contains("林间别墅", Named<SelectableTextBlock>(window, "DocumentText").Text);
        Assert.Equal("typed before", Named<TextBox>(window, "NotesBox").Text);

        await Press(window, PhysicalKey.Escape);
        Assert.False(window.Model.IsDetailFull);
        Assert.True(Named<Control>(window, "ModList").IsEffectivelyVisible && Named<Control>(window, "DocumentPreview").IsEffectivelyVisible);
        // The mod is still selected; only the next Esc closes the panel.
        Assert.True(window.Model.ShowDetailSingle);
        await Press(window, PhysicalKey.Escape);
        Assert.False(window.Model.ShowDetail);
        window.Close();
    });

    [Fact]
    public Task The_button_beside_the_name_works_without_documents_and_so_does_the_search_key() => Headless.Run(async () =>
    {
        var window = await OpenAsync("LSPD SWAT");
        Assert.False(Named<Control>(window, "DocumentPanel").IsVisible);
        await Click(window, "DetailFullButton");
        Assert.True(Named<Control>(window, "DetailPage").IsEffectivelyVisible);
        Assert.False(Named<Control>(window, "DocumentReader").IsVisible);
        await Press(window, PhysicalKey.F, RawInputModifiers.Control);
        Assert.False(window.Model.IsDetailFull);
        Assert.True(Named<TextBox>(window, "SearchBox").IsFocused);
        await Click(window, "DetailFullButton");
        await Click(window, "LeaveFullButton");
        Assert.True(Named<Control>(window, "ModList").IsEffectivelyVisible);
        window.Close();
    });

    [Theory]
    [InlineData(1000)]
    [InlineData(1010)]
    [InlineData(1440)]
    public Task Long_lines_are_wrapped_inside_the_panel(double width) => Headless.Run(async () =>
    {
        var window = await OpenAsync("Forest House");
        window.Width = width;
        window.Model.IsDetailFull = true;
        await Headless.Settle();
        var text = Named<SelectableTextBlock>(window, "DocumentText");
        for (var words = 5; words < 60; words++)
        {
            Show(window, new("x", "x", string.Join(' ', Enumerable.Repeat("players", words)), ""));
            await Headless.Settle();
            Assert.True(text.TextLayout.Width > 200);
            // Against the window: a panel that grows with its text would take its own edge along.
            var right = text.TranslatePoint(new Point(text.TextLayout.Width, 0), window)!.Value.X;
            Assert.True(right <= window.ClientSize.Width - 36, $"{words} words end at {right} of {window.ClientSize.Width}");
        }
        window.Close();
    });

    /// <summary>As when the edge of the window is dragged in and out again: many sizes in one go, and each has to fit.</summary>
    [Theory]
    [InlineData("Forest House", true)]
    [InlineData("Forest House", false)]
    [InlineData("LSPD SWAT", true)]
    [InlineData("LSPD SWAT", false)]
    public Task Everything_fits_while_the_window_is_dragged(string name, bool full) => Headless.Run(async () =>
    {
        var window = await OpenAsync(name);
        if (full) await Click(window, "DetailFullButton");
        var reads = full && window.Model.Detail!.HasDocuments;
        if (reads) Show(window, new("x", "x", string.Join(' ', Enumerable.Repeat("players", 200)), ""));
        else if (!full && window.Model.Detail!.HasDocuments) Show(window, new("x", "x", "", string.Join(' ', Enumerable.Repeat("players", 60))));
        await Headless.Settle();

        var before = new Dictionary<(double, double), string>();
        double[] widths = [.. Enumerable.Range(0, 32).Select(i => 1000d + i * 37), 2560];
        foreach (var (width, height) in widths.Concat(widths.Reverse()).Select(w => (w, 640 + (w - 1000) / 3)))
        {
            (window.Width, window.Height) = (width, height);
            await Headless.Settle();
            var size = window.ClientSize;
            Assert.Equal(width, size.Width);
            var places = new List<string>();
            foreach (var part in new[] { "DetailSingle", "DetailFacts", "DocumentReader", "DocumentText", "DocumentPreview", "NotesBox", "LeaveFullButton", "ReaderDocumentBox", "ModList", "DetailFullButton" })
            {
                var control = Named<Control>(window, part);
                if (!control.IsEffectivelyVisible || (part.StartsWith("Doc") || part.StartsWith("Reader")) && !Named<Control>(window, full ? "DocumentReader" : "DocumentPanel").IsEffectivelyVisible) continue;
                if (control.TranslatePoint(default, window) is not { } from) continue;
                var right = from.X + control.Bounds.Width;
                Assert.True(from.X >= 0 && right <= size.Width - 15, $"{part} from {from.X} to {right} in {size}");
                places.Add($"{part} {from.X:0} {right:0}");
            }
            if (reads)
            {
                var facts = Named<Control>(window, "DetailFacts");
                var text = Named<SelectableTextBlock>(window, "DocumentText");
                var left = text.TranslatePoint(default, window)!.Value.X;
                Assert.True(left >= facts.TranslatePoint(new Point(facts.Bounds.Width, 0), window)!.Value.X, $"the text begins over the facts in {size}");
                Assert.InRange(text.TextLayout.Width, Math.Min(860, size.Width - left - 41) - 90, Math.Min(860, size.Width - left - 40));
            }
            // The way back ends up where it began: nothing remembers a size it once had.
            var now = string.Join("; ", places);
            if (!before.TryAdd((width, height), now)) Assert.Equal(before[(width, height)], now);
        }
        window.Close();
    });

    private sealed class TextOpener : IPageOpener
    {
        public List<string> Texts { get; } = [];
        public Task<bool> OpenAsync(Uri page) => Task.FromResult(false);
        public Task<bool> OpenTextAsync(string file) { Texts.Add(file); return Task.FromResult(true); }
    }

    [Fact]
    public Task What_is_not_shown_is_marked_and_opens_in_Notepad() => Headless.Run(async () =>
    {
        var manager = new HookedManager
        {
            DocumentFile = @"D:\library\file.txt",
            Documents = [new("readme.txt", "Read this.", null), new("long.txt", "The beginning", null, Shortened: true), new("huge.txt", "", null) { Limit = DocumentLimit.TooLarge }, new("last.txt", "", null) { Limit = DocumentLimit.TooMany }],
        };
        var opener = new TextOpener();
        var window = new MainWindow(manager, new DemoDialogs(), opener) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        window.Model.SelectOnly(window.Model.Rows.First(r => r.Name.Contains("Forest House")));
        await Headless.Settle();
        var detail = window.Model.Detail!;
        Assert.Equal(["readme.txt", "long.txt（没有显示完）", "huge.txt（没有显示）", "last.txt（没有显示）"], detail.Documents.Select(d => d.Title));
        // Seen without opening the list; the one that comes first is shown whole and needs no button.
        Assert.True(Named<TextBlock>(window, "CutDocumentsLine").IsEffectivelyVisible);
        Assert.Contains("3", Named<TextBlock>(window, "CutDocumentsLine").Text);
        Assert.False(Named<Control>(window, "OpenDocumentButton").IsEffectivelyVisible || Named<Control>(window, "DocumentMissing").IsEffectivelyVisible);

        foreach (var (index, reason, hasText) in new[] { (1, "前面的部分", true), (2, "1 MB", false), (3, "50 份", false) })
        {
            Named<ComboBox>(window, "DocumentBox").SelectedIndex = index;
            await Headless.Settle();
            Assert.Contains(reason, Named<TextBlock>(window, "DocumentMissing").Text);
            Assert.Equal((hasText, hasText), (Named<Control>(window, "DocumentPreview").IsEffectivelyVisible, Named<Control>(window, "ReadDocumentButton").IsEffectivelyVisible));
            Named<Control>(window, "OpenDocumentButton").BringIntoView();
            await Headless.Settle();
            await Click(window, "OpenDocumentButton");
            Assert.Equal(index, opener.Texts.Count);
        }
        Assert.Equal(["FindDocument long.txt", "FindDocument huge.txt", "FindDocument last.txt"], manager.Calls.Where(c => c.StartsWith("FindDocument", StringComparison.Ordinal)));
        Assert.All(opener.Texts, t => Assert.Equal(manager.DocumentFile, t));

        // The same in the full window.
        window.Model.IsDetailFull = true;
        await Headless.Settle();
        Assert.Contains("50 份", Named<TextBlock>(window, "ReaderMissing").Text);
        await Click(window, "ReaderOpenButton");
        Assert.Equal(4, opener.Texts.Count);
        Named<ComboBox>(window, "ReaderDocumentBox").SelectedIndex = 0;
        await Headless.Settle();
        Assert.False(Named<Control>(window, "ReaderOpenButton").IsEffectivelyVisible);
        window.Close();
    });

    [Fact]
    public Task A_single_document_that_is_too_large_is_not_passed_over_in_silence() => Headless.Run(async () =>
    {
        var manager = new HookedManager { Documents = [new("x/huge.txt", "", null) { Limit = DocumentLimit.TooLarge }] };
        var shell = new FakeShell();
        var model = new MainViewModel(manager, shell);
        await model.StartAsync();
        model.SelectOnly(model.Rows.First(r => r.Name.Contains("Forest House")));
        await Headless.Settle();
        Assert.True(model.Detail!.HasDocuments);
        Assert.False(model.Detail.HasCutDocuments);
        Assert.Contains("“huge.txt”", model.Detail.SelectedDocument!.Missing);
        // Gone in the meantime, or Notepad does not start: that is said.
        await model.OpenDocumentCommand.ExecuteAsync(null);
        Assert.Empty(shell.OpenedTexts);
        (manager.DocumentFile, shell.BrowserWorks) = ("/library/huge.txt", false);
        await model.OpenDocumentCommand.ExecuteAsync(null);
        Assert.Equal(["/library/huge.txt"], shell.OpenedTexts);
        Assert.Equal(2, shell.Errors.Count);
        Assert.Contains("/library/huge.txt", shell.Errors[1].Message);
    });

    [Fact]
    public void Files_the_program_added_and_programs_that_stay_out_are_explained()
    {
        static ModFile Of(string path, FileKind kind, bool installed = true) => new(path, kind, installed ? InstallTarget.Create(TargetRoot.Game, path) : null, 5, installed);
        const string win64 = GameFolders.Binaries + "/", foo = win64 + "ue4ss/Mods/Foo/", bar = win64 + "ue4ss/Mods/Bar/";
        var mod = new ModPackage(Guid.NewGuid(), "x", "x", null, new ModSource(null, null, null, null, null), DateTimeOffset.Now,
            [Of(foo + "Scripts/main.lua", FileKind.Ue4ssMod), Of(foo + "enabled.txt", FileKind.Ue4ssMod) with { Generated = true }, Of(bar + "Scripts/main.lua", FileKind.Ue4ssMod), Of(bar + "enabled.txt", FileKind.Ue4ssMod),
             Of(win64 + "version.dll", FileKind.GameDll), Of(win64 + "Setup.exe", FileKind.Executable, false), Of(win64 + "install.bat", FileKind.Executable, false), Of("other.zip", FileKind.NestedArchive, false)], null);
        var files = DetailViewModel.BuildFiles(mod);
        // Which file, in which folder.
        Assert.Contains("enabled.txt 是本程序补的空文件", files.Single(f => f.Title.StartsWith("Foo", StringComparison.Ordinal)).Destination);
        Assert.DoesNotContain("补的", files.Single(f => f.Title.StartsWith("Bar", StringComparison.Ordinal)).Destination);
        var programs = files.Single(f => f.Title == "2 个程序文件不会安装");
        Assert.False(programs.Installed);
        Assert.Contains("Mod 库", programs.Destination);
        Assert.Contains("Setup.exe", programs.Tip);
        Assert.Equal("other.zip", files.Single(f => f.Title == "1 个文件没有选用").Tip);
    }

    [Fact]
    public Task A_mod_that_goes_away_takes_the_full_view_with_it() => Headless.Run(async () =>
    {
        var window = await OpenAsync("Forest House");
        window.Model.IsDetailFull = true;
        await Headless.Settle();
        window.Model.ClearSelectionCommand.Execute(null);
        await Headless.Settle();
        Assert.False(window.Model.IsDetailFull);
        Assert.True(Named<Control>(window, "ModList").IsEffectivelyVisible);
        // Nothing to fill the window with.
        window.Model.ToggleDetailFullCommand.Execute(null);
        Assert.False(window.Model.IsDetailFull);
        window.Close();
    });

    [Fact]
    public Task The_player_picks_another_document_and_finds_it_again() => Headless.Run(async () =>
    {
        var window = await OpenAsync("Forest House");
        var detail = window.Model.Detail!;
        Assert.Equal(["README_ZH_CN.txt（中文）", "README_EN.txt（英文）", "CHANGELOG.md"], detail.Documents.Select(d => d.Title));
        Assert.Equal("README_ZH_CN.txt", detail.SelectedDocument!.Path);

        Named<ComboBox>(window, "DocumentBox").SelectedIndex = 1;
        await Headless.Settle();
        Assert.Equal("README_EN.txt", detail.SelectedDocument!.Path);
        window.Model.IsDetailFull = true;
        await Headless.Settle();
        Assert.Contains("INSTALLATION", Named<SelectableTextBlock>(window, "DocumentText").Text);
        Assert.Equal(1, Named<ComboBox>(window, "ReaderDocumentBox").SelectedIndex);

        window.Model.SelectOnly(window.Model.Rows.First(r => r.Name.Contains("LSPD")));
        await Headless.Settle();
        window.Model.SelectOnly(window.Model.Rows.First(r => r.Name.Contains("Forest House")));
        await Headless.Settle();
        Assert.Equal("README_EN.txt", window.Model.Detail!.SelectedDocument!.Path);
        window.Close();
    });

    [Theory]
    [InlineData("HK416D", true)]
    [InlineData("简洁 HUD", false)] // not linked to a page
    public Task A_mod_that_lacks_files_says_what_to_do(string name, bool linked) => Headless.Run(async () =>
    {
        var manager = new HookedManager { Adjust = s => s with { Mods = [.. s.Mods.Select(m => m.Mod.Name.Contains(name) ? m with { MayBeIncomplete = true } : m)] } };
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        await window.Model.CatchingUp;
        Assert.Equal(1, manager.CatchUps);
        window.Model.SelectOnly(window.Model.Rows.First(r => r.Name.Contains(name)));
        await Headless.Settle();
        Assert.True(Named<Control>(window, "IncompletePanel").IsEffectivelyVisible);
        Assert.Contains("更新现有的 Mod", window.Model.Detail!.IncompleteText);
        Assert.Equal(linked, Named<Control>(window, "FetchAgainButton").IsEffectivelyVisible);
        window.Model.SelectOnly(window.Model.Rows.First(r => r.Name.Contains("Glock")));
        await Headless.Settle();
        Assert.False(Named<Control>(window, "IncompletePanel").IsVisible);
        window.Close();
    });

    [Fact]
    public void Titles_leave_out_the_folder_that_all_share_and_documents_are_not_listed_as_left_out()
    {
        ModDocument Doc(string path) => new(path, "=====\n\n  Hello  \nthere", null);
        Assert.Equal(["ReadMe.txt", "Arcade/ReadMe.txt"], DocumentViewModel.Of([Doc("Bundle 1.6/ReadMe.txt"), Doc("Bundle 1.6/Arcade/ReadMe.txt")]).Select(d => d.Title));
        Assert.Equal(["a/r.txt", "ab/r.txt"], DocumentViewModel.Of([Doc("x/a/r.txt"), Doc("x/ab/r.txt")]).Select(d => d.Title));
        var one = Assert.Single(DocumentViewModel.Of([Doc("Bundle/ReadMe.txt")]));
        Assert.Equal(("ReadMe.txt", "Hello\nthere"), (one.Title, one.Preview));

        var mod = new ModPackage(Guid.NewGuid(), "x", "x", null, new ModSource(null, null, null, null, null), DateTimeOffset.Now,
            [DemoData.Pak("a.pak", 1), new ModFile("readme.txt", FileKind.Document, null, 5, true), new ModFile("a.png", FileKind.Document, null, 5, true)], null);
        Assert.Equal(["a.pak", "1 个文件不会安装"], DetailViewModel.BuildFiles(mod).Select(f => f.Title));
    }
}
