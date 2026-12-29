using RonMods.Contracts;
using RonMods.Dialogs.About;
using RonMods.Dialogs.Apply;
using RonMods.Dialogs.Export;
using RonMods.Dialogs.Import;
using RonMods.Dialogs.Settings;
using RonMods.Dialogs.Shell;
using GroupRow = RonMods.Dialogs.Apply.GroupRow;

namespace RonMods.Dialogs.Tests;

public class ReShadeTests
{
    // ---- import ----

    [Theory]
    [InlineData(null, "保存 ReShade 6.9.1", "保存")]
    [InlineData("6.9.1", "重新保存 ReShade 6.9.1", "替换")]
    [InlineData("6.8.0", "换成 ReShade 6.9.1", "替换")]
    public void The_known_installer_gets_a_short_question(string? current, string title, string button)
    {
        var model = SamplesReShade.Import(known: true, current);
        Assert.True(model is { IsLoader: true, CanImport: true, AsksForTrust: false, ShowForm: false, HasIssues: false });
        Assert.Equal((title, button, "ReShade"), (model.LoaderTitle, model.ImportText, model.LoaderName));
        Assert.Equal([ReShadePaths.Dll.Replace('/', '\\')], model.CreateFileList().Rows.Where(r => r.Installed).Select(r => r.Outcome));
        if (current == "6.8.0") Assert.Contains("ReShade.ini 会保留", model.LoaderText);
    }

    [Fact]
    public void One_that_nobody_checked_needs_a_tick_of_its_own()
    {
        var model = SamplesReShade.Import(known: false, version: "7.0.0");
        Assert.True(model is { AsksForTrust: true, Trust: false, CanImport: false });
        Assert.Contains("reshade.me", model.TrustText);
        Assert.Contains("没有核对过", Assert.Single(model.Issues).Message);
        Assert.False(model.BuildDecision().Choices.TrustReShade);
        model.Trust = true;
        Assert.True(model.CanImport);
        // Trusting one tool says nothing about the other.
        Assert.True(model.BuildDecision().Choices is { TrustReShade: true, TrustBankLoader: false });
        Assert.False(new ImportViewModel(SamplesReShade.Setup()).CanImport);
    }

    [Fact]
    public void A_preset_is_a_mod_and_its_own_ReShade_is_not_counted()
    {
        var model = new ImportViewModel(SamplesReShade.Look());
        Assert.True(model is { IsNormal: true, CanImport: true, AsksForTrust: false, InstallCount: 5 });
        Assert.Contains("2 个画面预设、3 个着色器文件", model.Summary);
        // The warning about missing shaders stands before the remarks.
        Assert.Contains("8 个着色器", model.Issues[0].Message);
        Assert.Contains(model.CreateFileList().Rows, r => r.Source == "dxgi.dll" && !r.Installed && r.Outcome.Contains("ReShade 本身"));
    }

    [Fact]
    public void Another_program_is_refused_in_plain_words()
    {
        var model = new ImportViewModel(SamplesReShade.OtherProgram());
        Assert.True(model is { IsNothingInstallable: true, CanImport: false, NothingInstallableTitle: "这是程序，不能导入" });
        Assert.Contains("没有被运行", model.NothingInstallableAdvice);
    }

    // ---- apply preview, export, about ----

    [Fact]
    public void Its_files_stand_under_its_name()
    {
        var preview = SamplesReShade.Preview();
        Assert.Equal(2, new ApplyPreviewViewModel(preview).Rows.OfType<GroupRow>().Single(g => g.Name == "ReShade").Files.Count);
        Assert.Equal([@"ReShade\reshade-presets\Cinematic Dark.ini（放回游戏）", @"ReShade\ReShade.ini（放回游戏）"], new ApplyPreviewViewModel(preview).Rows.OfType<NoticeRow>().Single().Notice.PreviewPaths);
        var nameless = new DeploymentPreview([.. preview.Steps.Take(2).Select(s => s with { ModName = null, ModId = null }),
            new(DeployAction.Remove, InstallTarget.Create(TargetRoot.Game, ReShadePaths.Log), null, 1, false)], []);
        Assert.All(new ApplyPreviewViewModel(nameless).Rows.OfType<GroupRow>(), g => Assert.Equal("ReShade", g.Name));
    }

    [Fact]
    public void A_new_default_preset_is_listed_also_when_nothing_else_changes()
    {
        var alone = new ApplyPreviewViewModel(new([], []) { NextPreset = "Night Raid.ini" });
        Assert.True(alone.CanApply);
        Assert.Contains("只改 ReShade 的设置", alone.Summary);
        Assert.Contains("会换成“Night Raid”", Assert.Single(alone.Rows.OfType<NoticeRow>()).Notice.Message);

        // With records to correct as well, both are said.
        var both = new ApplyPreviewViewModel(new([], []) { NextPreset = "Night Raid.ini", Unrecorded = 2 });
        Assert.Contains("更新本工具的记录", both.Summary);
        Assert.Equal(2, both.Rows.OfType<NoticeRow>().Count());
        Assert.Contains("新增 3 个", new ApplyPreviewViewModel(SamplesReShade.Preview() with { NextPreset = "Night Raid.ini" }).Summary);
    }

    [Fact]
    public void An_exported_preset_needs_ReShade_and_comes_without_the_changes_made_in_the_game()
    {
        var file = new ModFile("a.ini", FileKind.ReShadePreset, InstallTarget.Create(TargetRoot.Game, ReShadePaths.Presets + "/a.ini"), 1, true);
        var model = new ModExportViewModel(Samples.Mod("Look") with { Files = [file] }, ExportAndAboutTests.Plain with { NeedsReShade = true });
        Assert.StartsWith("ReShade：", Assert.Single(model.Needs));
        Assert.Contains("调过的画面参数", Assert.Single(model.LeftOut));
    }

    [Fact]
    public void The_licence_of_ReShade_is_named() =>
        Assert.Contains("ReShade (BSD-3-Clause", new AboutViewModel(ExportAndAboutTests.Info(), _ => Task.FromResult(true)).Tools);

    // ---- settings ----

    public static TheoryData<ReShadeStatus, string, string, bool, bool, bool> Lines()
    {
        var ours = SamplesReShade.Installed();
        return new()
        {
            { new(ReShadeFound.None, null, 2, null), "还没有 ReShade", "2 个启用的 Mod 需要它", true, true, true },
            { new(ReShadeFound.None, null, 0, null), "还没有 ReShade", ReShadePaths.DownloadName, false, true, true },
            { new(ReShadeFound.None, ours, 2, "a.ini"), "ReShade 6.9.1，已就绪", "按 Home 键", false, false, true },
            { new(ReShadeFound.Managed, ours, 0, null), "ReShade 6.9.1，已就绪", "不会装进游戏", false, false, true },
            { new(ReShadeFound.Managed, SamplesReShade.Installed(null), 1, null), "ReShade 版本不明", "一起装进游戏", false, true, true },
            { new(ReShadeFound.Managed, SamplesReShade.Installed(complete: false), 1, null), "还差公共着色器", "点“下载 ReShade”补上", true, true, true },
            { new(ReShadeFound.Managed, null, 1, null), "已经移除", "取出", true, true, true },
            { new(ReShadeFound.ByHand, null, 1, null), "手动装的", "不会改动它", false, false, true },
            { new(ReShadeFound.OtherTool, ours, 1, null), "用不了", "别的工具", true, false, false },
        };
    }

    [Theory, MemberData(nameof(Lines), DisableDiscoveryEnumeration = true)]
    public void The_settings_line_says_what_is_there(ReShadeStatus status, string text, string note, bool attention, bool download, bool page)
    {
        var section = new SettingsViewModel(SamplesReShade.Manager(status), new Host()).ReShade;
        Assert.Contains(text, section.Text);
        Assert.Contains(note, section.Note);
        Assert.Equal((attention, download, page, status.Core is not null), (section.NeedsAttention, section.CanDownload, section.ShowPage, section.HasOwn));
    }

    [Fact]
    public async Task It_can_be_downloaded_and_removed_apart_from_ronbank()
    {
        var manager = SamplesReShade.Manager(new(ReShadeFound.None, null, 2, null));
        var host = new Host();
        var model = new SettingsViewModel(manager, host);
        Assert.Equal("ReShade", Assert.Single(model.PlayerFiles).Name);
        Assert.Equal(("下载 ReShade", "打开官网"), (model.ReShade.DownloadText, model.ReShade.PageText));
        await model.ReShade.DownloadCommand.ExecuteAsync(null);
        Assert.Equal((Tone.Success, "ReShade 6.9.1 已就绪。有启用的 Mod 需要它时，点“应用”会一起装进游戏。"), (model.ReShade.Message.Tone, model.ReShade.Message.Text));
        Assert.False(model.Ronbank.Message.HasText);
        Assert.True(model.Ronbank.CanDownload);

        await model.ReShade.OpenPageCommand.ExecuteAsync(null);
        Assert.Equal(ReShadePaths.DownloadPage, Assert.Single(host.Opened).AbsoluteUri);
        await model.ReShade.RemoveCommand.ExecuteAsync(null);
        Assert.Contains("画面效果不会出现", host.Asked);
        Assert.Equal(["download reshade", "remove reshade"], manager.Calls);
        Assert.False(model.ReShade.HasOwn);

        // One thing at a time, also between the sections.
        model.IsBusy = true;
        Assert.False(model.ReShade.DownloadCommand.CanExecute(null));
        Assert.False(model.Ronbank.OpenPageCommand.CanExecute(null));
    }

    private sealed class Host : ISettingsHost
    {
        public string Asked { get; private set; } = string.Empty;
        public List<Uri> Opened { get; } = [];
        public Task<string?> PickFolderAsync(string title, string? startFolder) => Task.FromResult<string?>(null);
        public Task<bool> OpenFolderAsync(string folder) => Task.FromResult(true);
        public Task ShowFullResetAsync() => Task.CompletedTask;
        public bool CanOpenPages => true;
        public Task<bool> OpenPageAsync(Uri page) { Opened.Add(page); return Task.FromResult(true); }
        public Task<bool> ConfirmAsync(string title, string message, string confirmText) { Asked = message; return Task.FromResult(true); }
    }
}
