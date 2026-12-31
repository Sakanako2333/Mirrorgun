using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.Tests;

/// <summary>Presets and shaders that need ReShade: what is said, what can be pressed, and which preset is used.</summary>
public class ReShadeTests
{
    private const string Gaps = "夜间突袭";
    private const string Cinematic = "电影感";

    private readonly FakeShell _shell = new();

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(DemoTool kind, DemoTool sounds = DemoTool.NotNeeded, DemoUe4ss scripts = DemoUe4ss.NoScripts)
    {
        var manager = new HookedManager(DemoOptions.Instant with { ReShade = kind, Ronbank = sounds, Ue4ss = scripts });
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

    private static NoticeViewModel Notice(MainViewModel model) => Assert.Single(model.Notices, n => n.Text.Contains("ReShade"));

    [Fact]
    public Task Without_ReShade_the_mods_are_installed_and_one_notice_offers_the_download() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoTool.Missing);
        Assert.True(Row(model, Cinematic) is { IsApplied: true, IsBlocked: false, IsSilent: true, SilentText: "还差 ReShade" });
        Assert.StartsWith("有 3 个 Mod 的画面效果不会出现", Notice(model).Text);
        var link = Assert.Single(Notice(model).Links);
        Assert.Equal("下载 ReShade", link.Text);
        Assert.Contains("reshade.me", link.Tip);
        Assert.Contains("4 MB", link.Tip);
        var info = Select(model, Cinematic).ReShade!;
        Assert.True(info is { Tool: { Silent: true, CanDownload: true }, HasPreset: false, IsFine: false });
        Assert.Null(Select(model, "HK416D").ReShade);

        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Contains("ApplyAndLaunch", manager.Calls);
        Assert.Empty(_shell.Confirms);
    });

    [Fact]
    public Task It_is_downloaded_only_when_asked_for_and_goes_in_with_the_next_apply() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoTool.Missing);
        Assert.DoesNotContain("DownloadReShade", manager.Calls);
        manager.Before = (call, _) => call == "DownloadReShade" ? throw new ManagerException("现在连不上 reshade.me。") : Task.CompletedTask;
        await model.DownloadReShadeCommand.ExecuteAsync(null);
        Assert.Equal("现在连不上 reshade.me。", Assert.Single(_shell.Confirms));
        Assert.Equal(ReShadePaths.DownloadPage, Assert.Single(_shell.Opened).AbsoluteUri);
        Assert.Contains($"{ReShadePaths.DownloadName}，不用运行", model.ResultText);

        manager.Before = null;
        await model.DownloadReShadeCommand.ExecuteAsync(null);
        Assert.Equal("ReShade 6.9.1 已就绪。点“应用”后，画面效果就会出现。", model.ResultText);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("ReShade"));
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(ReShadeFound.Managed, model.State!.ReShade.Game);
        Assert.Contains("已经装进游戏", Select(model, Cinematic).ReShade!.Tool.Message);
        Assert.True(NexusPages.MayOpen(new Uri(ReShadePaths.DownloadPage)));
        Assert.False(NexusPages.MayOpen(new Uri("https://reshade.me/downloads/other.exe")));
    });

    [Fact]
    public Task Shaders_that_are_missing_are_fetched_with_one_click_and_the_rest_stays_named() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoTool.Installed);
        var notice = Assert.Single(model.Notices, n => n.Text.Contains("着色器没有带齐"));
        Assert.Contains("“夜间突袭画面”用到的着色器", notice.Text);
        var link = Assert.Single(notice.Links);
        Assert.Equal("补齐着色器", link.Text);
        Assert.Contains("SweetFX", link.Tip);
        Assert.Contains("GitHub", link.Tip);
        var info = Select(model, Gaps).ReShade!;
        Assert.True(info is { CanFetch: true, HasMissing: true, Tool.CanDownload: false });
        Assert.Contains("“补齐着色器”就能自动下载", info.Missing);
        Assert.Contains("别的要看作者的说明", info.Missing);
        Assert.False(Select(model, Cinematic).ReShade!.CanFetch);
        Assert.True(model.DownloadShadersCommand.CanExecute(null));

        manager.Before = (call, _) => call == "DownloadShaders" ? throw new ManagerException("现在连不上 GitHub。") : Task.CompletedTask;
        await model.DownloadShadersCommand.ExecuteAsync(null);
        Assert.Contains("现在连不上 GitHub。", Assert.Single(_shell.Errors).ToString());
        manager.Before = null;
        await model.DownloadShadersCommand.ExecuteAsync(null);
        // Those of the author are still missing, and nothing can download them.
        Assert.Matches("能下载的着色器都下载了，还缺 [0-9]+ 个", model.ResultText);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("着色器没有带齐"));
        info = Select(model, Gaps).ReShade!;
        Assert.True(info is { CanFetch: false, HasMissing: true });
        Assert.DoesNotContain("补齐着色器", info.Missing);
        Assert.DoesNotContain("LumaSharpen.fx", info.MissingNames);
    });

    [Fact]
    public Task The_button_in_the_details_can_be_pressed() => Headless.Run(async () =>
    {
        var window = new MainWindow(new HookedManager(DemoOptions.Instant with { ReShade = DemoTool.Installed }), new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        window.Model.SelectOnly(Row(window.Model, Gaps));
        await Headless.Settle();
        var button = window.Find<Button>("ShadersButton")!;
        Assert.True(button is { IsVisible: true, IsEffectivelyEnabled: true });
        button.Command!.Execute(null);
        await Headless.WaitFor(() => !button.IsVisible, "download");
        window.Close();
    });

    [Fact]
    public Task Three_missing_tools_share_one_notice_and_leave_it_one_by_one() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoTool.Missing, DemoTool.Missing, DemoUe4ss.Missing);
        var all = Notice(model);
        Assert.Contains("还差 UE4SS、ronbank、ReShade：4 个 Mod 没有装进游戏，1 个 Mod 的声音不会播放，3 个 Mod 的画面效果不会出现。", all.Text);
        Assert.Equal(["下载 UE4SS", "下载 ronbank", "下载 ReShade"], all.Links.Select(l => l.Text));
        Assert.Contains($"{RonbankPaths.DownloadName}、{ReShadePaths.DownloadName}", all.Text);

        await model.DownloadUe4ssCommand.ExecuteAsync(null);
        Assert.Equal(["下载 ronbank", "下载 ReShade"], Notice(model).Links.Select(l => l.Text));
        // Dismissed together, both stay away.
        Notice(model).DismissCommand.Execute(null);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("还差"));
        await model.DownloadRonbankCommand.ExecuteAsync(null);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("还差"));
    });

    [Theory]
    [InlineData(DemoTool.Ready, "一起装进游戏", false, "默认用“Cinematic Bright”")]
    [InlineData(DemoTool.Installed, "已经装进游戏", false, "默认用“Cinematic Bright”")]
    [InlineData(DemoTool.ByHand, "手动装的", false, "选“Cinematic Bright、Cinematic Dark”")]
    [InlineData(DemoTool.OtherTool, "别的工具", true, "")]
    public Task The_details_tell_the_situations_apart(DemoTool kind, string text, bool silent, string preset) => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(kind);
        var info = Select(model, Cinematic).ReShade!;
        Assert.Contains(text, info.Tool.Message);
        Assert.Equal((silent, false, silent), (info.Tool.Silent, info.Tool.CanDownload, !info.IsFine));
        if (preset.Length > 0) Assert.Contains(preset, info.Preset);
        else Assert.False(info.HasPreset);
        // Shaders that nobody could use are no news.
        Assert.Equal(silent ? "" : "缺 8 个着色器", Row(model, Gaps).SilentText);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("ReShade"));
    });

    [Fact]
    public Task The_last_preset_in_the_order_is_the_default_and_the_others_say_how_to_become_it() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoTool.Installed);
        var other = Select(model, Gaps).ReShade!.Preset;
        Assert.Contains("“电影感画面（带着色器）”的预设“Cinematic Bright”", other);
        Assert.Contains("下面", other);
        await model.ShowHighestFirstCommand.ExecuteAsync(null);
        Assert.Contains("上面", Select(model, Gaps).ReShade!.Preset);

        await manager.SetEnabledAsync([Row(model, Cinematic).Id], false);
        Assert.Contains("默认用“Night Raid”", Select(model, Gaps).ReShade!.Preset);
        Assert.StartsWith("启用并应用后", Select(model, Cinematic).ReShade!.Preset);
        // Shaders alone bring nothing to choose.
        Assert.False(Select(model, "着色器合集").ReShade!.HasPreset);
    });

    [Fact]
    public Task Another_order_of_two_presets_is_a_change_to_apply() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoTool.Installed);
        // Together with other changes it is not what matters.
        await SwapPresets(model, manager);
        Assert.Contains("个 Mod 的改动还没有应用", model.PendingText);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.False(model.HasPending);

        await SwapPresets(model, manager);
        Assert.True(model is { HasPending: true, ShowPendingBar: true, PendingText: "默认的画面预设会换成“Cinematic Bright”，还没有应用" });
        Assert.False(model.State!.Preview.HasChanges);
        Assert.True(model.ApplyCommand.CanExecute(null));
        var previews = _shell.Previews;
        await model.ReviewPendingCommand.ExecuteAsync(null);
        Assert.Equal(previews + 1, _shell.Previews);
        Assert.Equal("默认的画面预设已经换成“Cinematic Bright”。", model.ResultText);
        Assert.False(model.HasPending);

        // The file could not be written: the manager says why, and the change is still there.
        await SwapPresets(model, manager);
        manager.Adjust = s => s with { Preview = s.Preview with { NextPreset = "Night Raid.ini" } };
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.StartsWith("默认的画面预设没有换成", model.ResultText);
        Assert.True(model.HasPending);
    });

    internal static async Task SwapPresets(MainViewModel model, IModManager manager)
    {
        var order = model.State!.Mods.Select(m => m.Mod.Id).ToList();
        var (a, b) = (order.IndexOf(Row(model, Gaps).Id), order.IndexOf(Row(model, Cinematic).Id));
        (order[a], order[b]) = (order[b], order[a]);
        await manager.SetOrderAsync(order);
    }

    [Fact]
    public Task Missing_shaders_are_counted_in_the_list_and_named_in_the_details() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoTool.Installed);
        var row = Row(model, Gaps);
        Assert.True(row is { IsSilent: true, SilentText: "缺 8 个着色器", IsApplied: true });
        Assert.Contains("其余效果照常", row.SilentTip);
        Assert.False(Row(model, Cinematic).IsSilent);

        var detail = Select(model, Gaps);
        var info = detail.ReShade!;
        Assert.True(info is { HasMissing: true, HasMore: true, IsFine: false, MoreText: "看看另外 3 个" });
        Assert.Equal(DemoData.MissingShaders, info.MissingNames.Split('\n').Concat(info.MoreNames.Split('\n')));
        // What was unfolded stays that way when the state is read again.
        detail.ShowAllShaders = true;
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Same(detail, model.Detail);
        Assert.True(detail.ShowAllShaders);

        manager.Adjust = s => s with { Mods = [.. s.Mods.Select(m => m.MissingShaders.Count > 0 ? m with { MissingShaders = ["Clarity2.fx"] } : m)] };
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(model.Detail!.ReShade is { HasMissing: true, HasMore: false, MissingNames: "Clarity2.fx", MoreText: "" });

        row.IsEnabled = false;
        Assert.False(Row(model, Gaps).IsSilent);
        Assert.False(model.Detail!.ReShade!.HasMissing);
    });

    [Fact]
    public Task The_installer_is_read_on_its_own_and_adds_no_row() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoTool.Missing);
        var before = model.Rows.Count;
        await model.ImportPathsAsync(["/" + ReShadePaths.DownloadName]);
        Assert.StartsWith("ReShade 6.9.1 已就绪。", model.ResultText);
        Assert.Equal(before, model.Rows.Count);

        // A build nobody looked at is only kept when the player says so.
        await manager.RemoveReShadeAsync();
        await model.ImportPathsAsync(["/ReShade_Setup_7.0.0.exe"]);
        Assert.Contains("没有核对过", Assert.Single(_shell.Errors).Message);
        Assert.Null(manager.State!.ReShade.Core);
        _shell.Import = s => new ImportDecision(ImportChoices.Defaults(s.Analysis) with { TrustReShade = true }, null);
        await model.ImportPathsAsync(["/ReShade_Setup_7.0.0.exe"]);
        Assert.StartsWith("ReShade 已就绪。", model.ResultText);
        Assert.NotNull(manager.State!.ReShade.Core);
    });

    [Fact]
    public void Only_the_installer_of_ReShade_is_taken_for_an_archive()
    {
        var groups = ImportGrouping.Group(["/a.pak", "/ReShade_Setup_6.9.1.exe", "/reshade_setup_6.9.1 (1).EXE", "/setup.exe", "/ReShade64.dll"], _ => false);
        Assert.Equal(["/a.pak|/setup.exe|/ReShade64.dll", "/ReShade_Setup_6.9.1.exe", "/reshade_setup_6.9.1 (1).EXE"], groups.Select(g => string.Join('|', g)));
    }

    [Fact]
    public void Shaders_are_one_line_and_the_kinds_have_names()
    {
        var mods = DemoData.Pictures(true).Select(e => e.Mod).ToList();
        Assert.Equal(["画面预设", "画面预设 · 着色器", "着色器"], mods.Select(Texts.Kinds));
        Assert.Contains("reshade-shaders", Assert.Single(DetailViewModel.BuildFiles(mods[2])).Destination);
        var files = DetailViewModel.BuildFiles(mods[1] with { Files = [.. mods[1].Files, new ModFile("dxgi.dll", FileKind.ReShadeCore, null, 5_000_000, false)] });
        Assert.Contains(files, f => f.Title == "Cinematic Dark.ini" && f.Destination.Contains("调过的参数会保留"));
        Assert.Contains(files, f => f is { Title: "自带的 ReShade", Installed: false });
        Assert.Equal(4, files.Count);
    }

    [Fact]
    public Task The_window_offers_the_download_in_the_details() => Headless.Run(async () =>
    {
        var window = new MainWindow(new DemoManager(DemoOptions.Instant with { ReShade = DemoTool.Missing }), new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        window.Model.SelectOnly(Row(window.Model, Gaps));
        await Headless.Settle();
        Assert.True(window.Find<Border>("ReShadePanel")!.IsEffectivelyVisible);
        Assert.False(window.Find<TextBlock>("MoreShaders")!.IsEffectivelyVisible);
        window.Find<ToggleButton>("MoreShadersButton")!.IsChecked = true;
        await Headless.Settle();
        Assert.True(window.Find<TextBlock>("MoreShaders")!.IsEffectivelyVisible);
        var button = window.Find<Button>("ReShadeButton")!;
        Assert.True(button.IsEffectivelyVisible);
        button.Command!.Execute(null);
        await Headless.WaitFor(() => window.Model.State!.ReShade.Core is not null, "download");
        window.Model.Dispose();
        window.Close();
    });
}
