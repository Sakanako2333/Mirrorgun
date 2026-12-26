using Avalonia.Controls;
using Avalonia.Input.Platform;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Dialogs.Health;

namespace RonMods.App.Tests;

public class HealthTests
{
    private readonly FakeShell _shell = new();

    private async Task<MainViewModel> StartAsync(DemoOptions? options = null)
    {
        var model = new MainViewModel(new HookedManager(options), _shell, isDirectory: _ => false);
        await model.StartAsync();
        await model.AutoCheck;
        return model;
    }

    [Fact]
    public Task The_picked_mod_is_selected_and_a_filter_that_hides_it_goes() => Headless.Run(async () =>
    {
        var model = await StartAsync();
        var mod = model.Rows.First(r => r.Name.Contains("FBI HRT"));
        ModRowViewModel? shown = null;
        model.BringIntoViewRequested += row => shown = row;
        _shell.HealthPick = mod.Id;

        model.SearchText = "FBI";
        await model.OpenHealthCommand.ExecuteAsync(null);
        Assert.Equal([mod], model.SelectedRows);
        Assert.Same(mod, shown);
        Assert.Equal("FBI", model.SearchText); // it was in sight

        model.SearchText = "MK18";
        await model.OpenHealthCommand.ExecuteAsync(null);
        Assert.Equal([mod], model.SelectedRows);
        Assert.Equal(string.Empty, model.SearchText);
    });

    [Fact]
    public Task Closing_or_a_mod_that_is_gone_leaves_the_selection_alone() => Headless.Run(async () =>
    {
        var model = await StartAsync();
        model.SelectOnly(model.Rows[2]);
        foreach (var pick in new Guid?[] { null, Guid.NewGuid() })
        {
            _shell.HealthPick = pick;
            await model.OpenHealthCommand.ExecuteAsync(null);
            Assert.Equal([model.Rows[2]], model.SelectedRows);
        }
        Assert.Equal(2, _shell.HealthWindows);
    });

    [Fact]
    public Task Without_a_game_there_is_nothing_to_check() => Headless.Run(async () =>
        Assert.False((await StartAsync(DemoOptions.Instant with { GameFound = false })).OpenHealthCommand.CanExecute(null)));

    [Fact]
    public Task The_link_in_a_notice_still_opens_the_folder_check() => Headless.Run(async () =>
    {
        var model = await StartAsync();
        var link = model.Notices.SelectMany(n => n.Links).First(l => l.Command == model.OpenEnvironmentCommand);
        link.Command.Execute(null);
        await Headless.Settle();
        Assert.Equal((1, 0), (_shell.EnvironmentWindows, _shell.HealthWindows));
    });

    [Fact]
    public Task The_menu_opens_the_report_and_a_suspect_leads_to_its_row() => Headless.Run(async () =>
    {
        var window = new MainWindow(new DemoManager(DemoOptions.Instant with { Ue4ss = DemoUe4ss.Missing, Unwell = true }), new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        await Gallery.Open(window, "MoreButton");
        var entry = Assert.IsType<MenuFlyout>(window.Find<Button>("MoreButton")!.Flyout).Items.OfType<MenuItem>().Single(i => (string?)i.Header == "游戏体检…");
        entry.Command!.Execute(null);
        await Headless.WaitFor(() => window.OwnedWindows is [HealthWindow { DataContext: HealthViewModel { HasReport: true } }], "report");
        var health = (HealthWindow)window.OwnedWindows[0];
        var report = (HealthViewModel)health.DataContext!;

        await report.CopyCommand.ExecuteAsync(null);
        Assert.StartsWith("Mirrorgun demo", await health.Clipboard!.TryGetTextAsync());

        report.Suspects[0].SelectModCommand.Execute(null);
        await Headless.WaitFor(() => window.OwnedWindows.Count == 0 && window.Model.SelectedCount == 1, "selection");
        Assert.Contains("击杀提示", window.Model.SelectedRows[0].Name);
        window.Close();
    });

    [Fact]
    public async Task The_log_gets_the_findings_but_not_the_whole_report()
    {
        var manager = new DemoManager(DemoOptions.Instant with { Unwell = true });
        await manager.StartAsync(TestContext.Current.CancellationToken);
        var text = LogText.Value(await manager.CheckHealthAsync(TestContext.Current.CancellationToken), null);
        Assert.Contains("Problem Installed：", text);
        Assert.Contains("显卡驱动", text);
        Assert.DoesNotContain("Mirrorgun demo", text);
        Assert.DoesNotContain("没有更新过", text); // fine, so not worth a line
    }
}
