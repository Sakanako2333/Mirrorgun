using Avalonia.Controls;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Dialogs.About;

namespace RonMods.App.Tests;

public class ExportAndAboutTests
{
    private readonly FakeShell _shell = new();

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync()
    {
        var manager = new HookedManager(DemoOptions.Instant with { Ronbank = DemoRonbank.Missing });
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        await model.AutoCheck;
        return (model, manager);
    }

    private static void Select(MainViewModel model, params string[] names)
    {
        using (model.Selection.BatchUpdate())
        {
            model.Selection.Clear();
            foreach (var name in names) model.Selection.Select(model.Rows.IndexOf(model.Rows.First(r => r.Name.Contains(name))));
        }
    }

    private static bool Exported(HookedManager manager) => manager.Calls.Any(c => c.StartsWith("ExportMod"));

    // ---- one mod as a zip ----

    [Fact]
    public Task One_mod_is_written_to_the_picked_file() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        Select(model, "队友语音");
        await model.ExportSelectedCommand.ExecuteAsync(null);
        Assert.Equal("Teammate_Voices-9512-2-0-1797480690.zip", _shell.SuggestedZipName);
        Assert.False(Exported(manager)); // no place was picked

        _shell.ZipDestination = "/out/voices.zip";
        _shell.Export = (_, plan) => { Assert.Equal(["zh", "ja"], plan.Languages); return new("ja"); };
        await model.ExportSelectedCommand.ExecuteAsync(null);
        Assert.Contains("ExportMod ja /out/voices.zip", manager.Calls);
        Assert.Contains("/out/voices.zip", model.ResultText);
    });

    [Fact]
    public Task Nothing_is_written_when_the_question_is_declined_or_the_work_fails() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        _shell.ZipDestination = "/out/x.zip";
        Select(model, "MK18");
        _shell.Export = (_, _) => null;
        await model.ExportSelectedCommand.ExecuteAsync(null);
        Assert.False(Exported(manager));
        Assert.Null(_shell.SuggestedZipName);

        _shell.Export = (_, _) => new(null);
        manager.Before = (call, _) => call.StartsWith("ExportMod") ? throw new ArchiveException("磁盘空间不够，没有导出。") : Task.CompletedTask;
        await model.ExportSelectedCommand.ExecuteAsync(null);
        Assert.Equal(("没有导出成功", "磁盘空间不够，没有导出。"), Assert.Single(_shell.Errors));

        manager.Before = (call, ct) => call.StartsWith("ExportMod") ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        var export = model.ExportSelectedCommand.ExecuteAsync(null);
        await Headless.WaitFor(() => model.IsBusy, "export");
        model.CancelCommand.Execute(null);
        await export;
        Assert.Equal("已取消。", model.ResultText);
        Assert.Single(_shell.Errors);
    });

    [Fact]
    public Task A_mod_without_files_says_why_and_several_have_no_entry() => Headless.Run(async () =>
    {
        var manager = new DemoManager(DemoOptions.Instant);
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        var entry = window.Find<MenuItem>("ExportMenu")!;
        Select(window.Model, "MK18", "HK416D");
        await Gallery.RightClick(window, 1, openGroups: false);
        Assert.False(entry.IsVisible);
        Assert.False(window.Model.ExportSelectedCommand.CanExecute(null));
        Select(window.Model, "HK416D");
        await Headless.Settle();
        Assert.True(entry.IsVisible && window.Model.ExportSelectedCommand.CanExecute(null));
        window.Close();

        var (model, hooked) = await StartAsync();
        Select(model, "MK18");
        hooked.ExportProblem = "“MK18”在 mod 库里没有可以导出的文件，要先重新导入。";
        await model.ExportSelectedCommand.ExecuteAsync(null);
        Assert.Equal(("不能导出", hooked.ExportProblem), Assert.Single(_shell.Errors));
    });

    // ---- about ----

    [Fact]
    public Task About_names_the_version_and_the_only_page_it_may_open() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        await model.OpenAboutCommand.ExecuteAsync(null);
        Assert.Equal(typeof(App).Assembly.GetName().Version!.ToString(3), _shell.About!.Version);
        Assert.Equal("https://github.com/Sakanako2333/Mirrorgun/releases", _shell.About.ReleasePage.AbsoluteUri);
        Assert.False(_shell.About.CanCheckUpdates);
        Assert.True(NexusPages.MayOpen(_shell.About.ReleasePage));
        Assert.False(NexusPages.MayOpen(new Uri("https://github.com/Sakanako2333")));
    });

    private sealed class RecordingOpener : IPageOpener
    {
        public List<Uri> Opened { get; } = [];
        public Task<bool> OpenAsync(Uri page) { Opened.Add(page); return Task.FromResult(true); }
    }

    [Fact]
    public Task The_menu_opens_the_window_and_its_button_hands_over_the_address() => Headless.Run(async () =>
    {
        var opener = new RecordingOpener();
        var window = new MainWindow(new DemoManager(DemoOptions.Instant), new DemoDialogs(), opener) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        var flyout = Assert.IsType<MenuFlyout>(window.Find<Button>("MoreButton")!.Flyout);
        var entry = Assert.IsType<MenuItem>(flyout.Items[^1]);
        Assert.Equal("关于 Mirrorgun…", entry.Header);
        await Gallery.Open(window, "MoreButton");
        entry.Command!.Execute(null);
        await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "about");
        var about = Assert.IsType<AboutWindow>(window.OwnedWindows[0]);
        Assert.Empty(opener.Opened);
        about.Find<Button>("ReleasesButton")!.Command!.Execute(null);
        Assert.Equal("https://github.com/Sakanako2333/Mirrorgun/releases", Assert.Single(opener.Opened).AbsoluteUri);
        Assert.False(about.Find<Button>("CheckUpdatesButton")!.IsVisible);
        about.Close();
        window.Close();
    });
}
