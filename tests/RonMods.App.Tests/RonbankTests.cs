using Avalonia.Controls;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.Tests;

/// <summary>Sounds that need ronbank: what is said, what can be pressed, and that nothing is held up by it.</summary>
public class RonbankTests
{
    private readonly FakeShell _shell = new();

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(DemoRonbank kind, DemoUe4ss scripts = DemoUe4ss.NoScripts)
    {
        var manager = new HookedManager(DemoOptions.Instant with { Ronbank = kind, Ue4ss = scripts });
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        await model.AutoCheck;
        return (model, manager);
    }

    private static ModRowViewModel Row(MainViewModel model, string name) => model.Rows.First(r => r.Name.Contains(name));

    private static DetailViewModel Select(MainViewModel model, string name)
    {
        model.SelectOnly(Row(model, name));
        return model.Detail!;
    }

    private static NoticeViewModel Notice(MainViewModel model) => Assert.Single(model.Notices, n => n.Text.Contains("ronbank"));

    [Fact]
    public Task A_mod_without_ronbank_is_installed_and_only_its_sound_is_missing() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoRonbank.Missing);
        var row = Row(model, "M110 狙击");
        Assert.True(row is { IsApplied: true, IsBlocked: false, IsSilent: true, SilentText: "还差 ronbank" });
        Assert.StartsWith("“M110 狙击枪（自带枪声）”的声音不会播放", Notice(model).Text);
        Assert.Equal("下载 ronbank", Assert.Single(Notice(model).Links).Text);
        var info = Select(model, "M110 狙击").Ronbank!;
        Assert.True(info is { Silent: true, CanDownload: true });
        Assert.Null(Select(model, "HK416D").Ronbank);

        // Starting the game is not questioned: everything else works.
        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Contains("ApplyAndLaunch", manager.Calls);
        Assert.Empty(_shell.Confirms);

        row.IsEnabled = false;
        Assert.False(row.IsSilent);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("ronbank"));
    });

    [Fact]
    public Task It_is_downloaded_only_when_asked_for_and_goes_in_with_the_next_apply() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoRonbank.Missing);
        Assert.DoesNotContain("DownloadRonbank", manager.Calls);
        manager.Before = (call, _) => call == "DownloadRonbank" ? throw new ManagerException("现在连不上 GitHub。") : Task.CompletedTask;
        await model.DownloadRonbankCommand.ExecuteAsync(null);
        Assert.Equal("现在连不上 GitHub。", Assert.Single(_shell.Confirms));
        Assert.Equal(RonbankPaths.DownloadPage, Assert.Single(_shell.Opened).AbsoluteUri);
        Assert.Contains(RonbankPaths.DownloadName, model.ResultText);

        manager.Before = null;
        await model.DownloadRonbankCommand.ExecuteAsync(null);
        Assert.Equal("ronbank 0.1.0 已就绪。点“应用”后，需要它的声音就会播放。", model.ResultText);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("ronbank"));
        Assert.Contains("应用时会一起装进游戏", Select(model, "M110 狙击").Ronbank!.Message);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(RonbankFound.Managed, model.State!.Ronbank.Game);
        Assert.Contains("已经装进游戏", model.Detail!.Ronbank!.Message);
        Assert.True(NexusPages.MayOpen(new Uri(RonbankPaths.DownloadPage)));
    });

    [Fact]
    public Task Both_tools_missing_share_one_notice_with_a_button_each() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoRonbank.Missing, DemoUe4ss.Missing);
        var both = Notice(model);
        Assert.Contains("4 个 mod 没有装进游戏，1 个 mod 的声音不会播放", both.Text);
        Assert.Equal(["下载 UE4SS", "下载 ronbank"], both.Links.Select(l => l.Text));

        await model.DownloadUe4ssCommand.ExecuteAsync(null);
        Assert.StartsWith("“M110", Notice(model).Text);
    });

    [Fact]
    public Task Dismissing_the_shared_notice_dismisses_both() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoRonbank.Missing, DemoUe4ss.Missing);
        Notice(model).DismissCommand.Execute(null);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("还差"));
        await model.DownloadUe4ssCommand.ExecuteAsync(null);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("还差"));
    });

    [Theory]
    [InlineData(DemoRonbank.Ready, "一起装进游戏", false)]
    [InlineData(DemoRonbank.Installed, "已经装进游戏", false)]
    [InlineData(DemoRonbank.ByHand, "手动装的", false)]
    [InlineData(DemoRonbank.OtherTool, "别的工具", true)]
    public Task The_details_tell_the_situations_apart(DemoRonbank kind, string text, bool silent) => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(kind);
        var info = Select(model, "M110 狙击").Ronbank!;
        Assert.Contains(text, info.Message);
        Assert.Equal((silent, false), (info.Silent, info.CanDownload));
        // That another tool is in the way is a notice of the manager.
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("ronbank"));
        Assert.False(Row(model, "M110 狙击").IsSilent);
    });

    [Fact]
    public Task A_removed_ronbank_can_be_downloaded_again_before_it_leaves() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoRonbank.Installed);
        await manager.RemoveRonbankAsync();
        var info = Select(model, "M110 狙击").Ronbank!;
        Assert.True(info is { Silent: false, CanDownload: true });
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.True(Row(model, "M110 狙击") is { IsSilent: true, IsApplied: true });
    });

    [Fact]
    public Task Dropping_ronbank_adds_no_row() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoRonbank.Missing);
        var rows = model.Rows.Count;
        await model.ImportPathsAsync(["/" + RonbankPaths.DownloadName]);
        Assert.StartsWith("ronbank 0.1.0 已就绪。", model.ResultText);
        Assert.Equal(rows, model.Rows.Count);
    });

    [Fact]
    public Task An_unknown_ronbank_among_several_files_is_never_taken_silently() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoRonbank.Missing);
        _shell.Choice = true;
        // Whoever only clicks the window away with its defaults has not said yes.
        await model.ImportPathsAsync(["/a_P.pak", "/b_P.pak", "/ronbank-loader-9.9.zip"]);
        Assert.Equal(1, _shell.ImportWindows);
        Assert.Null(manager.State!.Ronbank.Loader);
        Assert.Contains("没有核对过", Assert.Single(_shell.Errors).Message);
        Assert.Contains(model.Rows, r => r.Name.StartsWith("a_P"));

        _shell.Import = s => new ImportDecision(ImportChoices.Defaults(s.Analysis) with { TrustBankLoader = true }, null);
        await model.ImportPathsAsync(["/ronbank-loader-9.9.zip"]);
        Assert.StartsWith("ronbank 已就绪。", model.ResultText);
        Assert.NotNull(manager.State!.Ronbank.Loader);
    });

    [Fact]
    public void Files_for_ronbank_are_not_said_to_replace_anything()
    {
        var gun = DemoData.Sounds(true).First().Mod;
        var bundled = new ModFile("dsound.dll", FileKind.BankLoader, null, 300_000, false);
        var files = DetailViewModel.BuildFiles(gun with { Files = [.. gun.Files, bundled] });
        Assert.Contains(files, f => f.Title == "M110.bank" && f.Destination.EndsWith("由 ronbank 加载"));
        Assert.Contains(files, f => f is { Title: "自带的 ronbank", Installed: false });
        Assert.Contains(files, f => f.Title == "1 个文件没有选用");
        Assert.Contains("先备份", DetailViewModel.BuildFiles(DemoData.Build().First(e => e.Mod.FolderName == "Real_Gunfire").Mod)[0].Destination);
    }

    [Fact]
    public Task The_window_shows_the_panel_and_its_button() => Headless.Run(async () =>
    {
        var window = new MainWindow(new DemoManager(DemoOptions.Instant with { Ronbank = DemoRonbank.Missing }), new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        Select(window.Model, "M110 狙击");
        await Headless.Settle();
        Assert.True(window.Find<Border>("RonbankPanel")!.IsEffectivelyVisible);
        var button = window.Find<Button>("RonbankButton")!;
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        button.Command!.Execute(null);
        await Headless.WaitFor(() => window.Model.State!.Ronbank.Loader is not null, "download");
        await Headless.Settle();
        Assert.False(button.IsEffectivelyVisible);
        window.Close();
    });
}
