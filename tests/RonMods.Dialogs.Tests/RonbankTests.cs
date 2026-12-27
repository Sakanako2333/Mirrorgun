using RonMods.Contracts;
using RonMods.Dialogs.Apply;
using RonMods.Dialogs.Import;
using RonMods.Dialogs.Settings;
using RonMods.Dialogs.Shell;
using GroupRow = RonMods.Dialogs.Apply.GroupRow;

namespace RonMods.Dialogs.Tests;

public class RonbankTests
{
    // ---- import ----

    [Theory]
    [InlineData(null, "保存 ronbank 0.1.0", "保存")]
    [InlineData("0.1.0", "重新保存 ronbank 0.1.0", "替换")]
    [InlineData("0.0.9", "换成 ronbank 0.1.0", "替换")]
    public void A_known_ronbank_gets_a_short_question(string? current, string title, string button)
    {
        var model = SamplesRonbank.Import(known: true, current);
        Assert.True(model is { IsLoader: true, CanImport: true, AsksForTrust: false, ShowForm: false, HasIssues: false });
        Assert.Equal((title, button, "ronbank"), (model.LoaderTitle, model.ImportText, model.LoaderName));
        Assert.False(model.BuildDecision().Choices.TrustBankLoader);
        Assert.Equal([RonbankPaths.Dll.Replace('/', '\\'), RonbankPaths.Settings.Replace('/', '\\')], model.CreateFileList().Rows.Where(r => r.Installed).Select(r => r.Outcome));
        if (current == "0.0.9") Assert.Contains("0.0.9", model.LoaderText);
    }

    [Fact]
    public void One_that_nobody_checked_needs_a_tick()
    {
        var model = SamplesRonbank.Import(known: false, version: "0.1.1");
        Assert.True(model is { AsksForTrust: true, Trust: false, CanImport: false });
        Assert.False(model.ImportCommand.CanExecute(null));
        Assert.Contains("先勾选", model.BlockReason);
        var warning = Assert.Single(model.Issues);
        Assert.Equal((Tone.Warning, "没有核对过这个版本，它会在游戏里运行代码。"), (warning.Tone, warning.Message));
        Assert.False(model.BuildDecision().Choices.TrustBankLoader);

        model.Trust = true;
        Assert.True(model.CanImport);
        Assert.True(model.BuildDecision().Choices.TrustBankLoader);
        // A session that says nothing about the build is no reason to trust it.
        Assert.False(new ImportViewModel(SamplesRonbank.LoaderOnly()).CanImport);
    }

    [Fact]
    public void The_one_in_a_mod_is_not_counted_as_part_of_it()
    {
        var model = new ImportViewModel(SamplesRonbank.Gun());
        Assert.Equal(2, model.InstallCount);
        Assert.False(model.AsksForTrust);
        Assert.Contains(model.CreateFileList().Rows, r => r.Source.EndsWith("dsound.dll") && !r.Installed && r.Outcome.Contains("不算 mod"));
    }

    [Fact]
    public void Nobody_is_told_to_install_the_converter_by_hand()
    {
        var model = new ImportViewModel(SamplesRonbank.Converter());
        Assert.True(model.IsNothingInstallable);
        Assert.Contains("转换工具", model.NothingInstallableText);
        Assert.DoesNotContain("手动安装", model.NothingInstallableAdvice);
    }

    // ---- apply preview ----

    [Fact]
    public void Its_files_stand_under_its_name()
    {
        var preview = SamplesRonbank.Preview();
        var group = new ApplyPreviewViewModel(preview).Rows.OfType<GroupRow>().Single(g => g.Name == "ronbank");
        Assert.Equal(2, group.Files.Count);
        Assert.Equal([@"ronbank\ronbank.ini（放回游戏）"], new ApplyPreviewViewModel(preview).Rows.OfType<NoticeRow>().Single().Notice.PreviewPaths);

        // Also when a step does not say whose file it is.
        var nameless = new DeploymentPreview([.. preview.Steps.Take(2).Select(s => s with { ModName = null, ModId = null }),
            new(DeployAction.Remove, InstallTarget.Create(TargetRoot.Game, RonbankPaths.Log), null, 1, false)], []);
        Assert.All(new ApplyPreviewViewModel(nameless).Rows.OfType<GroupRow>(), g => Assert.Equal("ronbank", g.Name));
    }

    // ---- settings ----

    public static TheoryData<RonbankStatus, string, string, bool, bool> Lines()
    {
        var ours = SamplesRonbank.Installed();
        return new()
        {
            { new(RonbankFound.None, null, 2), "还没有 ronbank", "2 个启用的 mod 需要它", true, true },
            { new(RonbankFound.None, null, 0), "还没有 ronbank", RonbankPaths.DownloadName, false, true },
            { new(RonbankFound.None, ours, 2), "ronbank 0.1.0，已就绪", "一起装进游戏", false, false },
            { new(RonbankFound.Managed, ours, 0), "ronbank 0.1.0，已就绪", "不会装进游戏", false, false },
            { new(RonbankFound.None, SamplesRonbank.Installed(null), 1), "ronbank 版本不明", "一起装进游戏", false, true },
            { new(RonbankFound.Managed, null, 1), "已经移除", "取出", true, true },
            { new(RonbankFound.ByHand, null, 1), "手动装的", "不会改动它", false, false },
            { new(RonbankFound.OtherTool, ours, 1), "用不了", "别的工具", true, false },
            { new(RonbankFound.OtherTool, null, 0), "用不了", "别的工具", false, false },
        };
    }

    [Theory, MemberData(nameof(Lines), DisableDiscoveryEnumeration = true)]
    public void The_settings_line_says_what_is_there(RonbankStatus status, string text, string note, bool attention, bool download)
    {
        var model = new SettingsViewModel(SamplesRonbank.Manager(status), new Host());
        Assert.Contains(text, model.Ronbank.Text);
        Assert.Contains(note, model.Ronbank.Note);
        Assert.Equal((attention, download, status.Loader is not null), (model.Ronbank.NeedsAttention, model.Ronbank.CanDownload, model.Ronbank.HasOwn));
        if (status.Game == RonbankFound.OtherTool) Assert.False(model.Ronbank.ShowPage);
    }

    private sealed class Host(bool confirm = true, bool browser = true) : ISettingsHost
    {
        public string Asked { get; private set; } = string.Empty;
        public List<Uri> Opened { get; } = [];
        public Task<string?> PickFolderAsync(string title, string? startFolder) => Task.FromResult<string?>(null);
        public Task<bool> OpenFolderAsync(string folder) => Task.FromResult(true);
        public Task ShowFullResetAsync() => Task.CompletedTask;
        public bool CanOpenPages => true;
        public Task<bool> OpenPageAsync(Uri page) { Opened.Add(page); return Task.FromResult(browser); }
        public Task<bool> ConfirmAsync(string title, string message, string confirmText) { Asked = message; return Task.FromResult(confirm); }
    }

    [Fact]
    public async Task Removing_it_asks_first_and_says_what_goes_silent()
    {
        var manager = SamplesRonbank.Manager(new(RonbankFound.Managed, SamplesRonbank.Installed(), 2));
        var refused = new Host(confirm: false);
        await new SettingsViewModel(manager, refused).Ronbank.RemoveCommand.ExecuteAsync(null);
        Assert.Contains("2 个启用的 mod", refused.Asked);
        Assert.Contains("声音不会播放", refused.Asked);
        Assert.Empty(manager.Calls);

        var model = new SettingsViewModel(manager, new Host());
        await model.Ronbank.RemoveCommand.ExecuteAsync(null);
        Assert.Equal(["remove ronbank"], manager.Calls);
        Assert.False(model.Ronbank.RemoveCommand.CanExecute(null));
        Assert.Equal(Tone.Success, model.Ronbank.Message.Tone);
        Assert.False(model.Ue4ssMessage.HasText);
    }

    [Fact]
    public async Task Its_kept_settings_have_its_name_and_are_cleared_by_their_folder()
    {
        var manager = SamplesRonbank.Manager(RonbankStatus.None, stored: true);
        var host = new Host();
        var model = new SettingsViewModel(manager, host);
        Assert.Equal("ronbank", Assert.Single(model.PlayerFiles).Name);
        await model.DeletePlayerFilesCommand.ExecuteAsync(model.PlayerFiles[0]);
        Assert.Contains("“ronbank”", host.Asked);
        Assert.Equal(["delete ronbank-loader"], manager.Calls);
    }

    [Fact]
    public async Task One_button_downloads_it_and_the_page_is_offered_when_that_fails()
    {
        var manager = SamplesRonbank.Manager(new(RonbankFound.None, null, 1));
        var host = new Host(browser: false);
        var model = new SettingsViewModel(manager, host);
        Assert.False(model.Ronbank.ShowPage);
        manager.DownloadFailure = new ManagerException("现在连不上 GitHub。");
        await model.Ronbank.DownloadCommand.ExecuteAsync(null);
        Assert.Equal((Tone.Danger, "现在连不上 GitHub。"), (model.Ronbank.Message.Tone, model.Ronbank.Message.Text));
        Assert.True(model.Ronbank.ShowPage);
        await model.Ronbank.OpenPageCommand.ExecuteAsync(null);
        Assert.Equal(RonbankPaths.DownloadPage, Assert.Single(host.Opened).AbsoluteUri);
        Assert.Contains(RonbankPaths.DownloadPage, model.Ronbank.Message.Text);

        manager.DownloadFailure = null;
        await model.Ronbank.DownloadCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Success, model.Ronbank.Message.Tone);
        Assert.True(model.Ronbank.HasOwn);
        Assert.False(model.Ronbank.CanDownload);
    }
}
