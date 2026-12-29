using RonMods.Contracts;
using RonMods.Dialogs.Apply;
using RonMods.Dialogs.Import;
using RonMods.Dialogs.Packs;
using RonMods.Dialogs.Settings;
using RonMods.Dialogs.Shell;
using RonMods.Ui;

namespace RonMods.Dialogs.Tests;

public class Ue4ssTests
{
    // ---- import ----

    [Fact]
    public void A_mixed_mod_is_imported_whole_and_the_code_is_mentioned_once()
    {
        var model = new ImportViewModel(SamplesUe4ss.Mixed());
        Assert.True(model.CanImport);
        Assert.Equal(5, model.InstallCount);
        Assert.Contains("1 个 pak、1 个 LogicMods pak、3 个脚本文件", model.Summary);
        Assert.Single(model.Issues, i => i.Message.Contains("运行的代码"));
        Assert.False(model.CanUseBundledLoader);
        Assert.False(model.BuildDecision().Choices.UseBundledLoader);

        var silent = SamplesUe4ss.Mixed();
        Assert.Single(new ImportViewModel(silent with { Issues = [] }).Issues, i => i.Message.Contains("运行的代码"));
    }

    [Fact]
    public void The_bundled_ue4ss_is_offered_only_when_there_is_none()
    {
        var analysis = SamplesUe4ss.Mixed(SamplesUe4ss.Loader(null));
        var offered = new ImportViewModel(analysis, canUseBundledLoader: true);
        Assert.False(offered.UseBundledLoader); // the official one is preferred
        Assert.Contains("下载 UE4SS", offered.BundledLoaderText);
        Assert.Contains("版本不明", offered.BundledLoaderText);
        Assert.DoesNotContain(offered.Issues, i => i.Message.Contains("自带 UE4SS"));
        Assert.Equal(5, offered.InstallCount);
        Assert.False(offered.BuildDecision().Choices.UseBundledLoader);
        offered.UseBundledLoader = true;
        Assert.True(offered.BuildDecision().Choices.UseBundledLoader);

        var other = new ImportViewModel(analysis);
        Assert.False(other.CanUseBundledLoader);
        Assert.Contains(other.Issues, i => i.Message.Contains("自带 UE4SS"));
        Assert.False(other.BuildDecision().Choices.UseBundledLoader);
        Assert.Contains(other.CreateFileList().Rows, r => r.Source == "ue4ss/UE4SS.dll" && !r.Installed && r.Outcome.Contains("不算 mod"));
    }

    [Theory]
    [InlineData("4.0.0", null, false, "保存 UE4SS 4.0.0", "保存")]
    [InlineData("4.0.0", "3.0.1", true, "把 UE4SS 从 3.0.1 换成 4.0.0", "替换")]
    [InlineData(null, "4.0.0", true, "把 UE4SS 从 4.0.0 换成另一个版本（版本不明）", "替换")]
    [InlineData("4.0.0", null, true, "把 UE4SS 从 版本不明 换成 4.0.0", "替换")]
    [InlineData("4.0.0", "4.0.0", true, "重新保存 UE4SS 4.0.0", "替换")]
    public void Ue4ss_itself_gets_a_short_question(string? version, string? current, bool has, string title, string button)
    {
        var model = new ImportViewModel(SamplesUe4ss.LoaderOnly(version), Samples.Mod("UE4SS"), currentLoader: has ? SamplesUe4ss.Installed(current) : null);
        Assert.True(model.IsLoader);
        Assert.False(model.ShowForm || model.HasExisting || model.HasGroups);
        Assert.Equal((title, button), (model.LoaderTitle, model.ImportText));
        Assert.True(model.CanImport);
        var decision = model.BuildDecision();
        Assert.True(decision.Choices.UseBundledLoader);
        Assert.Null(decision.ReplaceModId);
        Assert.Equal(5, model.CreateFileList().Rows.Count(r => r.Installed));
    }

    [Fact]
    public void The_wrong_ue4ss_download_says_which_one_is_right()
    {
        var model = new ImportViewModel(SamplesUe4ss.WrongPackage());
        Assert.True(model.IsNothingInstallable);
        Assert.Contains(Ue4ssPaths.DownloadName, model.NothingInstallableText);
        Assert.Contains("不是要用的", model.NothingInstallableTitle);
        Assert.DoesNotContain("手动安装", model.NothingInstallableAdvice);
        Assert.Empty(model.Issues);
    }

    // ---- packs ----

    [Fact]
    public void Trust_is_asked_for_code_that_would_be_switched_on_and_starts_off()
    {
        var pack = SamplesUe4ss.Pack();
        var model = new PackImportViewModel(pack, "x", true, _ => null);
        PackDecision? decision = null;
        model.CloseRequested += d => decision = d;
        Assert.Equal(3, model.Rows.Count(r => r.HasCode));
        Assert.True(model.AsksForTrust);
        Assert.Contains("2 个含脚本", model.TrustNote);
        model.ImportCommand.Execute(null);
        Assert.False(decision!.TrustCode);
        model.TrustCode = true;
        model.ImportCommand.Execute(null);
        Assert.True(decision.TrustCode);
        model.Enable = false;
        model.ImportCommand.Execute(null);
        Assert.False(decision.TrustCode);

        // In the library is not trusted: only a mod that is on already needs no question.
        var known = pack.Mods.Where(m => m.Status == PackModStatus.AlreadyInLibrary).ToList();
        Assert.False(new PackImportViewModel(pack with { Mods = known }, "x", true, _ => null).AsksForTrust);
        var off = new PackImportViewModel(pack with { Mods = known.Select(m => m with { NeedsTrust = m.Mod.HasCode }).ToList() }, "x", true, _ => null);
        Assert.True(off.AsksForTrust);
        Assert.Contains("1 个含脚本", off.TrustNote);
        Assert.False(new PackImportViewModel(Samples.Pack(), "x", true, _ => null).AsksForTrust);
    }

    // ---- apply preview ----

    [Fact]
    public void Kept_and_outdated_files_are_told_apart()
    {
        var notices = new ApplyPreviewViewModel(SamplesUe4ss.Preview()).Rows.OfType<NoticeRow>().Select(r => r.Notice).ToList();
        Assert.Equal(2, notices.Count);
        Assert.Equal(Tone.Warning, notices[0].Tone);
        Assert.Equal([@"KillFeed\Scripts\main.lua"], notices[0].PreviewPaths);
        Assert.Contains("会保留你改过的 3 个文件", notices[1].Message);
        Assert.Equal([@"FreeCam\settings.ini（随 mod 移出，单独保管）", @"KillFeed\Scripts\config.lua（留在原处）", @"RPG7\Scripts\rpg7_config.lua（放回游戏）"], notices[1].PreviewPaths);
    }

    [Fact]
    public void The_import_window_names_the_settings_an_update_deletes()
    {
        var existing = new ModPackage(Guid.NewGuid(), "KillFeed", "KillFeed", "1", new ModSource(null, null, null, null, null), default, [], null);
        var analysis = new PackageAnalysis("KillFeed", "2", existing.Source, [], [], [], []);
        ImportViewModel Window(params string[] changed) => new(analysis, existing, changedSettings: () => changed);
        Assert.DoesNotContain("删掉", Window().UpdateHint);
        var hint = Window([.. Enumerable.Range(1, 9).Select(i => $"KillFeed/Scripts/config{i}.lua")]).UpdateHint;
        Assert.Contains("作者新版的设置", hint);
        Assert.Contains(@"KillFeed\Scripts\config8.lua 等 9 个文件", hint);
        Assert.DoesNotContain("config9", hint);
    }

    [Fact]
    public void Settings_that_will_be_deleted_are_not_among_what_is_kept()
    {
        var preview = SamplesUe4ss.Preview();
        var notices = new ApplyPreviewViewModel(preview with { PlayerFiles = [.. preview.PlayerFiles, new(PlayerFileAction.Delete, "KillFeed (版本 V1)", "Scripts/config.lua")] }).Rows.OfType<NoticeRow>().Select(r => r.Notice).ToList();
        var gone = Assert.Single(notices, n => n.Message.Contains("删掉"));
        Assert.Equal(Tone.Warning, gone.Tone);
        Assert.Equal([@"KillFeed (版本 V1)\Scripts\config.lua"], gone.PreviewPaths);
        Assert.DoesNotContain(notices, n => n != gone && n.PreviewPaths.Any(p => p.Contains("V1")));
    }

    [Fact]
    public void Files_of_ue4ss_stand_under_its_name_even_when_the_step_has_none()
    {
        var steps = SamplesUe4ss.Preview().Steps.Take(2).Select((s, i) => i == 0 ? s with { ModName = null } : s with { ModName = null, ModId = null }).ToList();
        var group = Assert.Single(new ApplyPreviewViewModel(new(steps, [])).Rows.OfType<RonMods.Dialogs.Apply.GroupRow>());
        Assert.Equal("UE4SS", group.Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_import_says_that_the_mod_brings_settings(bool canUseBundled)
    {
        var model = new ImportViewModel(SamplesUe4ss.Mixed(SamplesUe4ss.Loader("4.0.0")), canUseBundledLoader: canUseBundled);
        Assert.Contains(model.Issues, i => i.Message == SamplesUe4ss.SettingsSentence);
        var analysis = SamplesUe4ss.Mixed(SamplesUe4ss.Loader("4.0.0"));
        analysis = analysis with { Files = [.. analysis.Files.Select(f => f.SourcePath.EndsWith("UE4SS-settings.ini", StringComparison.Ordinal) ? f with { SettingsFor = Ue4ssLayout.New } : f)] };
        var rows = new ImportViewModel(analysis, canUseBundledLoader: canUseBundled).CreateFileList().Rows;
        Assert.Contains("用这份设置", Assert.Single(rows, r => r.Source.EndsWith("UE4SS-settings.ini", StringComparison.Ordinal)).Outcome);
        Assert.Contains("UE4SS 本身的文件", Assert.Single(rows, r => r.Source.EndsWith("UE4SS.dll", StringComparison.Ordinal)).Outcome);
    }

    // ---- settings ----

    public static TheoryData<Ue4ssStatus, string, string, bool> Lines()
    {
        var ours = SamplesUe4ss.Installed("4.0.0");
        return new()
        {
            { SamplesUe4ss.Status(), "还没有 UE4SS", "3 个启用的 mod 需要它", true },
            { SamplesUe4ss.Status(needed: 0), "还没有 UE4SS", Ue4ssPaths.DownloadName, false },
            { SamplesUe4ss.Status(loader: ours), "UE4SS 4.0.0，已就绪", "3 个启用的 mod", false },
            { SamplesUe4ss.Status(loader: SamplesUe4ss.Installed(null), needed: 0), "UE4SS 版本不明", "不会装进游戏", false },
            { SamplesUe4ss.Status(Ue4ssOwner.Managed, "4.0.0", Ue4ssProblem.Incomplete, ours), "UE4SS 4.0.0，已就绪", "一起装进游戏", false },
            { SamplesUe4ss.Status(Ue4ssOwner.Managed, "4.0.0", loader: ours) with { LacksFiles = true }, "UE4SS 4.0.0，少了文件", "重新下载", true },
            { SamplesUe4ss.Status(Ue4ssOwner.Managed, "4.0.0"), "已经移除", "取出", true },
            { SamplesUe4ss.Status(Ue4ssOwner.ByHand, "3.0.1", loader: ours), "UE4SS 3.0.1，手动安装", "不会改动它", false },
            { SamplesUe4ss.Status(Ue4ssOwner.Vortex), "UE4SS 版本不明，由 Vortex 安装", "不会改动它", false },
            { SamplesUe4ss.Status(Ue4ssOwner.ByHand, null, Ue4ssProblem.BothLayouts), "有问题", "两套", true },
            { SamplesUe4ss.Status(Ue4ssOwner.Vortex, null, Ue4ssProblem.Incomplete), "有问题", "在 Vortex 里清除部署", true },
            { SamplesUe4ss.Status(Ue4ssOwner.ByHand, null, Ue4ssProblem.ProxyOfOtherTool), "用不了", "别的工具", true },
        };
    }

    [Theory, MemberData(nameof(Lines), DisableDiscoveryEnumeration = true)]
    public void The_settings_line_says_whose_it_is(Ue4ssStatus status, string text, string note, bool attention)
    {
        var line = SettingsViewModel.Describe(status);
        Assert.Contains(text, line.Text);
        Assert.Contains(note, line.Note);
        Assert.Equal(attention, line.Attention);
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
    public async Task Removing_ue4ss_asks_first_and_says_what_leaves_with_it()
    {
        var manager = SamplesUe4ss.Manager(SamplesUe4ss.Status(loader: SamplesUe4ss.Installed("4.0.0")));
        var refused = new Host(confirm: false);
        await new SettingsViewModel(manager, refused).RemoveUe4ssCommand.ExecuteAsync(null);
        Assert.Contains("3 个启用的 mod", refused.Asked);
        Assert.Empty(manager.Calls);

        var model = new SettingsViewModel(manager, new Host());
        await model.RemoveUe4ssCommand.ExecuteAsync(null);
        Assert.Equal(["remove ue4ss"], manager.Calls);
        Assert.False(model.HasOwnUe4ss);
        Assert.False(model.RemoveUe4ssCommand.CanExecute(null));
        Assert.Equal(Tone.Success, model.Ue4ssMessage.Tone);
    }

    [Fact]
    public async Task One_button_downloads_it_and_the_page_is_offered_when_that_fails()
    {
        var manager = SamplesUe4ss.Manager(SamplesUe4ss.Status());
        var model = new SettingsViewModel(manager, new Host());
        Assert.True(model.CanDownloadUe4ss);
        Assert.False(model.ShowUe4ssPage);
        Assert.DoesNotContain("download ue4ss", manager.Calls);

        manager.DownloadFailure = new ManagerException("现在连不上 GitHub。");
        await model.DownloadUe4ssCommand.ExecuteAsync(null);
        Assert.Equal((Tone.Danger, "现在连不上 GitHub。"), (model.Ue4ssMessage.Tone, model.Ue4ssMessage.Text));
        Assert.True(model.ShowUe4ssPage);

        manager.DownloadFailure = null;
        await model.DownloadUe4ssCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Success, model.Ue4ssMessage.Tone);
        Assert.True(model.HasOwnUe4ss);
        Assert.False(model.CanDownloadUe4ss);
        // One that came with a mod can be exchanged for the official one.
        var bundled = new SettingsViewModel(SamplesUe4ss.Manager(SamplesUe4ss.Status(loader: SamplesUe4ss.Installed(null))), new Host());
        Assert.True(bundled.CanDownloadUe4ss);
        // New enough, but part of it is gone.
        var broken = new SettingsViewModel(SamplesUe4ss.Manager(SamplesUe4ss.Status(loader: SamplesUe4ss.Installed("4.0.0")) with { LacksFiles = true }), new Host());
        Assert.Equal((true, "重新下载 UE4SS"), (broken.CanDownloadUe4ss, broken.DownloadUe4ssText));
        Assert.Equal("换成 GitHub 最新", bundled.DownloadUe4ssText);
        // A good one put in by hand is used as it is.
        Assert.False(new SettingsViewModel(SamplesUe4ss.Manager(SamplesUe4ss.Status(Ue4ssOwner.ByHand, "4.0.0")), new Host()).CanDownloadUe4ss);
    }

    [Fact]
    public async Task The_download_page_opens_or_its_address_is_shown()
    {
        var host = new Host(browser: false);
        var model = new SettingsViewModel(SamplesUe4ss.Manager(SamplesUe4ss.Status()), host);
        await model.OpenUe4ssPageCommand.ExecuteAsync(null);
        Assert.Equal(Ue4ssPaths.DownloadPage, Assert.Single(host.Opened).AbsoluteUri);
        Assert.Contains(Ue4ssPaths.DownloadPage, model.Ue4ssMessage.Text);
    }

    [Fact]
    public async Task Kept_files_are_cleared_only_after_a_clear_yes()
    {
        var manager = SamplesUe4ss.Manager(SamplesUe4ss.Status(), stored: true);
        var refused = new Host(confirm: false);
        var asking = new SettingsViewModel(manager, refused);
        await asking.DeletePlayerFilesCommand.ExecuteAsync(asking.PlayerFiles[0]);
        Assert.Contains("不能恢复", refused.Asked);
        Assert.Empty(manager.Calls);

        var model = new SettingsViewModel(manager, new Host());
        await model.DeletePlayerFilesCommand.ExecuteAsync(model.PlayerFiles[0]);
        Assert.Equal(["delete KillFeed"], manager.Calls);
        Assert.Equal(["RealBallistics"], model.PlayerFiles.Select(r => r.Folder));
        Assert.True(model.PlayerFilesMessage.HasText);
    }
}
