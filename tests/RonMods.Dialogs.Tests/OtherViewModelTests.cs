using RonMods.Contracts;
using RonMods.Dialogs.Apply;
using RonMods.Dialogs.Common;
using RonMods.Dialogs.Findings;
using RonMods.Dialogs.Settings;
using RonMods.Dialogs.Shell;
using GroupRow = RonMods.Dialogs.Apply.GroupRow;

namespace RonMods.Dialogs.Tests;

public class ApplyPreviewViewModelTests
{
    [Fact]
    public void Replaced_originals_come_before_the_other_changes_and_start_open()
    {
        var model = new ApplyPreviewViewModel(Samples.Preview());
        var titles = model.Rows.OfType<SectionRow>().Select(s => s.Title.Split('（')[0]);

        Assert.Equal(["替换游戏原文件", "新增", "更新", "移除", "放回游戏原文件"], titles);
        Assert.Equal([true, true, false, false, false, false], model.Rows.OfType<GroupRow>().Select(g => g.IsExpanded));
        Assert.Contains("替换 2 个游戏原文件（先备份）", model.Summary);
    }

    [Fact]
    public void Every_step_is_listed_exactly_once()
    {
        var preview = Samples.Preview();
        var files = new ApplyPreviewViewModel(preview).Rows.OfType<GroupRow>().SelectMany(g => g.Files).Select(f => f.Path).Order();

        Assert.Equal(preview.Steps.Select(s => Format.TargetPath(s.Target)).Order(), files);
    }

    [Fact]
    public void Details_open_and_close_in_place()
    {
        var model = new ApplyPreviewViewModel(Samples.BigPreview());
        var before = model.Rows.ToList();
        var group = model.Rows.OfType<GroupRow>().Last();

        model.Toggle(group);
        Assert.Equal(before.Count + 3000, model.Rows.Count);
        model.Toggle(group);
        Assert.Equal(before, model.Rows);
    }

    [Fact]
    public void Drift_is_explained_per_kind_with_the_lost_backup_first()
    {
        var notices = new ApplyPreviewViewModel(Samples.BigPreview()).Rows.OfType<NoticeRow>().Select(r => r.Notice).ToList();

        Assert.Equal(3, notices.Count);
        Assert.Contains("备份不见了", notices[0].Message);
        Assert.Contains("Steam 更新过", notices[1].Message);
        Assert.All(notices, n => Assert.Equal(20, n.PathCount));
    }

    private static DeployStep PakStep(DeployAction action, string folder, Guid? mod, long size, string name = "a_P.pak") =>
        new(action, InstallTarget.Create(TargetRoot.Game, $"{GameFolders.ManagedPaks}/{folder}/{name}"), "Skins", size, false) { ModId = mod };

    [Fact]
    public void A_reorder_is_shown_as_moved_and_not_as_removed_and_added()
    {
        var (mod, other) = (Guid.NewGuid(), Guid.NewGuid());
        var model = new ApplyPreviewViewModel(new DeploymentPreview(
        [
            PakStep(DeployAction.Remove, "0001-skins", mod, 10), PakStep(DeployAction.Add, "0002-skins", mod, 10),
            PakStep(DeployAction.Remove, "0002-other", other, 10, "b_P.pak"),
        ], []));

        Assert.Equal(["调整顺序（1 个文件）", "移除（1 个文件）"], model.Rows.OfType<SectionRow>().Select(s => s.Title));
        Assert.EndsWith(@"0002-skins\a_P.pak", Assert.Single(model.Rows.OfType<GroupRow>().First().Files).Path);
        Assert.StartsWith("将改动 2 个文件", model.Summary);
    }

    [Fact]
    public void Same_file_name_of_another_mod_or_other_content_is_not_a_reorder()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var mixed = new ApplyPreviewViewModel(new DeploymentPreview([PakStep(DeployAction.Remove, "0001-a", a, 10), PakStep(DeployAction.Add, "0001-b", b, 10)], []));
        Assert.Equal(["新增（1 个文件）", "移除（1 个文件）"], mixed.Rows.OfType<SectionRow>().Select(s => s.Title));

        var updated = new ApplyPreviewViewModel(new DeploymentPreview([PakStep(DeployAction.Remove, "0001-a", a, 10), PakStep(DeployAction.Add, "0002-a", a, 12)], []));
        Assert.Equal(["更新（1 个文件）"], updated.Rows.OfType<SectionRow>().Select(s => s.Title));
    }

    [Fact]
    public void Drift_alone_can_be_applied_and_says_that_no_file_is_touched()
    {
        var model = new ApplyPreviewViewModel(new DeploymentPreview([], [new DriftedFile(InstallTarget.Create(TargetRoot.Game, "x.pak"), DriftKind.Missing, "Skins")]));

        Assert.True(model.ApplyCommand.CanExecute(null));
        Assert.Contains("不会复制或移除任何文件", model.Summary);
        Assert.Equal("取消", model.CancelText);
    }

    [Fact]
    public void A_lost_backup_alone_is_shown_but_offers_nothing_to_apply()
    {
        var model = new ApplyPreviewViewModel(new DeploymentPreview([], [new DriftedFile(InstallTarget.Create(TargetRoot.Game, "x.bank"), DriftKind.BackupMissing, "Skins") { FixedByApply = false }]));
        Assert.False(model.ApplyCommand.CanExecute(null));
        Assert.Contains("验证游戏文件的完整性", Assert.Single(model.Rows.OfType<NoticeRow>()).Notice.Message);
    }

    [Fact]
    public void Files_that_only_lack_a_record_are_said_to_be_there_already()
    {
        var model = new ApplyPreviewViewModel(new DeploymentPreview([], []) { Unrecorded = 12 });
        Assert.True(model.ApplyCommand.CanExecute(null));
        Assert.Contains("不会复制或移除任何文件", model.Summary);
        var notice = Assert.Single(model.Rows.OfType<NoticeRow>()).Notice;
        Assert.Equal(Tone.Info, notice.Tone);
        Assert.Contains("12 个文件已经在游戏里", notice.Message);
    }

    [Fact]
    public void Without_changes_there_is_nothing_to_apply()
    {
        var model = new ApplyPreviewViewModel(new DeploymentPreview([], []));

        Assert.False(model.ApplyCommand.CanExecute(null));
        Assert.Equal("关闭", model.CancelText);
    }
}

public class SettingsViewModelTests
{
    private sealed class Links : INexusLinks
    {
        public bool IsOn { get; set; }
        public string? Problem { get; set; }
        public void TurnOn() => IsOn = Problem is { } problem ? throw new ManagerException(problem) : true;
        public void TurnOff() => IsOn = false;
    }

    [Fact]
    public void Downloads_from_Nexus_are_switched_where_Windows_keeps_them()
    {
        Assert.False(new SettingsViewModel(new FakeManager(), new Host()).HasNexusLinks);
        var links = new Links();
        var model = new SettingsViewModel(new FakeManager(), new Host(), links);
        Assert.True(model.HasNexusLinks);
        Assert.False(model.TakesNexusLinks);
        model.TakesNexusLinks = true;
        Assert.True(links.IsOn);
        Assert.True(new SettingsViewModel(new FakeManager(), new Host(), links).TakesNexusLinks);
        model.TakesNexusLinks = false;
        Assert.False(links.IsOn);

        links.Problem = "Windows 没有接受";
        model.TakesNexusLinks = true;
        Assert.False(model.TakesNexusLinks);
        Assert.Equal((Tone.Danger, "Windows 没有接受"), (model.ImportMessage.Tone, model.ImportMessage.Text));
    }

    private sealed class Host : ISettingsHost
    {
        public string? Folder { get; init; }
        public bool Confirm { get; init; }
        public bool CanOpen { get; init; } = true;
        public string? Asked { get; private set; }

        public Task<string?> PickFolderAsync(string title, string? startFolder) => Task.FromResult(Folder);
        public Func<Task> FullReset { get; init; } = () => Task.CompletedTask;
        public Task ShowFullResetAsync() => FullReset();
        public Task<bool> OpenFolderAsync(string folder) => Task.FromResult(CanOpen);
        public bool CanOpenPages => true;
        public bool BrowserWorks { get; init; } = true;
        public List<Uri> Opened { get; } = [];
        public Task<bool> OpenPageAsync(Uri page) { Opened.Add(page); return Task.FromResult(BrowserWorks); }
        public Task<bool> ConfirmAsync(string title, string message, string confirmText)
        {
            Asked = message;
            return Task.FromResult(Confirm);
        }
    }

    [Fact]
    public async Task Changing_the_game_folder_goes_through_the_manager()
    {
        var manager = new FakeManager();
        var model = new SettingsViewModel(manager, new Host { Folder = @"E:\Games\Ready Or Not" });

        await model.ChangeGameCommand.ExecuteAsync(null);

        Assert.Equal([@"game E:\Games\Ready Or Not"], manager.Calls);
        Assert.Equal(@"E:\Games\Ready Or Not", model.GameFolder);
        Assert.Equal(Tone.Success, model.GameMessage.Tone);
    }

    [Fact]
    public async Task A_refused_folder_shows_the_managers_message_and_keeps_the_old_one()
    {
        var manager = new FakeManager { Failure = new ManagerException("旧文件夹里还装着 Mod。") };
        var model = new SettingsViewModel(manager, new Host { Folder = @"E:\Other" });

        await model.ChangeGameCommand.ExecuteAsync(null);
        await model.ChangeLibraryCommand.ExecuteAsync(null);

        Assert.Equal("旧文件夹里还装着 Mod。", model.GameMessage.Text);
        Assert.Equal("旧文件夹里还装着 Mod。", model.LibraryMessage.Text);
        Assert.Equal(FakeManager.GameRoot, model.GameFolder);
        Assert.Equal(@"D:\Mirrorgun\Library", model.LibraryFolder);
        Assert.True(model.IsIdle);
    }

    [Fact]
    public async Task Cancelling_the_folder_picker_changes_nothing()
    {
        var manager = new FakeManager();
        var model = new SettingsViewModel(manager, new Host());

        await model.ChangeGameCommand.ExecuteAsync(null);
        await model.ChangeLibraryCommand.ExecuteAsync(null);

        Assert.Empty(manager.Calls);
        Assert.False(model.GameMessage.HasText);
    }

    [Fact]
    public async Task Detection_is_offered_only_without_a_game_and_reports_the_result()
    {
        Assert.False(new SettingsViewModel(new FakeManager(), new Host()).DetectGameCommand.CanExecute(null));

        var manager = new FakeManager(hasGame: false);
        var model = new SettingsViewModel(manager, new Host());
        await model.DetectGameCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Warning, model.GameMessage.Tone);
        Assert.True(model.CanDetect);

        manager.Detectable = FakeManager.GameRoot;
        await model.DetectGameCommand.ExecuteAsync(null);
        Assert.Equal(FakeManager.GameRoot, model.GameFolder);
        Assert.Equal(Tone.Success, model.GameMessage.Tone);
    }

    [Fact]
    public void The_language_is_saved_and_says_that_a_restart_is_needed()
    {
        var manager = new FakeManager();
        var model = new SettingsViewModel(manager, new Host());
        Assert.Null(model.SelectedLanguage!.Code);
        Assert.Empty(manager.Calls);

        model.SelectedLanguage = model.Languages.Single(l => l.Code == Language.EnglishCode);
        Assert.Equal("en", manager.State!.Settings.Language);
        Assert.Contains("Restart", model.LanguageMessage.Text);

        model.SelectedLanguage = model.Languages.Single(l => l.Code == Language.Chinese);
        Assert.Equal("zh", manager.State!.Settings.Language);
        Assert.False(model.LanguageMessage.HasText);
        Assert.Equal("zh", new SettingsViewModel(manager, new Host()).SelectedLanguage!.Code);
    }

    [Fact]
    public void The_import_option_is_saved_at_once_and_goes_back_when_saving_fails()
    {
        var manager = new FakeManager();
        var model = new SettingsViewModel(manager, new Host()) { EnableAfterImport = false };
        Assert.False(manager.State!.Settings.EnableAfterImport);

        manager.Failure = new ManagerException("没能保存设置。");
        model.EnableAfterImport = true;

        Assert.False(model.EnableAfterImport);
        Assert.Equal("没能保存设置。", model.ImportMessage.Text);
        Assert.Equal(2, manager.Calls.Count);
    }

    [Fact]
    public async Task Restore_asks_first_and_says_what_happens()
    {
        var manager = new FakeManager();
        var host = new Host { Confirm = false };
        await new SettingsViewModel(manager, host).RestoreCommand.ExecuteAsync(null);

        Assert.Empty(manager.Calls);
        Assert.Contains("所有 Mod 会从游戏里移除", host.Asked);
        Assert.Contains("原文件会放回", host.Asked);
        Assert.Contains("Mod 库保留", host.Asked);
        Assert.Contains("切换到空方案“原版”（名字被占用时叫“原版 2”），原来的方案不变", host.Asked);
    }

    [Fact]
    public async Task Restore_blocks_everything_else_until_it_is_done()
    {
        var gate = new TaskCompletionSource();
        var manager = new FakeManager { Restore = (_, _) => gate.Task };
        var model = new SettingsViewModel(manager, new Host { Confirm = true });

        var running = model.RestoreCommand.ExecuteAsync(null);
        Assert.True(model.IsRestoring);
        Assert.False(model.CloseCommand.CanExecute(null));
        Assert.False(model.ChangeGameCommand.CanExecute(null));

        gate.SetResult();
        await running;
        Assert.False(model.IsRestoring);
        Assert.True(model.CloseCommand.CanExecute(null));
        Assert.Equal(Tone.Success, model.RestoreResult.Tone);
    }

    [Theory(DisplayName = "坏了的话：设置里再点一次“移除所有 Mod”，和上次一样没移走的，这次却说已完成")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_still_wrong_the_second_time_is_said_again(bool kept)
    {
        var manager = new FakeManager();
        manager.Restore = (_, _) =>
        {
            manager.State = manager.State! with { Notices = ["游戏里的 a.pak 移不走。", "一直都在的提示"], OperationNotices = ["游戏里的 a.pak 移不走。"], KeptInGame = kept ? [Guid.NewGuid()] : [] };
            return Task.CompletedTask;
        };
        var model = new SettingsViewModel(manager, new Host { Confirm = true });
        await model.RestoreCommand.ExecuteAsync(null);
        await model.RestoreCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Warning, model.RestoreResult.Tone);
        Assert.Contains("a.pak 移不走", model.RestoreResult.Text);
        // That one is no news.
        Assert.DoesNotContain("一直都在", model.RestoreResult.Text);
    }

    [Fact]
    public async Task Restore_reports_failure_cancellation_and_new_notices()
    {
        var manager = new FakeManager { Restore = (_, _) => throw new ManagerException("游戏正在运行。") };
        var model = new SettingsViewModel(manager, new Host { Confirm = true });
        await model.RestoreCommand.ExecuteAsync(null);
        Assert.Equal("游戏正在运行。", model.RestoreResult.Text);

        manager.Restore = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        var running = model.RestoreCommand.ExecuteAsync(null);
        model.CancelRestoreCommand.Execute(null);
        await running;
        Assert.Contains("已取消", model.RestoreResult.Text);

        manager.Restore = (_, _) =>
        {
            manager.State = manager.State! with { Notices = ["已切换到方案“原版 2”。"], ActiveProfile = manager.State.ActiveProfile with { Name = "原版 2" } };
            return Task.CompletedTask;
        };
        await model.RestoreCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Success, model.RestoreResult.Tone);
        Assert.Contains("现在用的是方案“原版 2”", model.RestoreResult.Text);

        manager.Restore = (_, _) =>
        {
            manager.State = manager.State! with { Notices = ["有 1 个备份不见了。"] };
            return Task.CompletedTask;
        };
        await model.RestoreCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Warning, model.RestoreResult.Tone);
        Assert.Contains("有 1 个备份不见了。", model.RestoreResult.Text);
    }

    [Fact]
    public async Task The_library_folder_that_is_really_used_is_shown()
    {
        var manager = new FakeManager { UsedLibrary = folder => folder + @"\Library" };
        var model = new SettingsViewModel(manager, new Host { Folder = @"E:\Games" });
        await model.ChangeLibraryCommand.ExecuteAsync(null);
        Assert.Equal(@"E:\Games\Library", model.LibraryFolder);
        Assert.Contains(@"E:\Games\Library", model.LibraryMessage.Text);

        var plain = new SettingsViewModel(new FakeManager(), new Host { Folder = @"E:\Library\" });
        await plain.ChangeLibraryCommand.ExecuteAsync(null);
        Assert.Equal("已更改 Mod 库文件夹。", plain.LibraryMessage.Text);
    }

    [Fact]
    public async Task Set_aside_files_can_go_back_and_what_stays_is_said()
    {
        var manager = new FakeManager();
        Assert.False(new SettingsViewModel(manager, new Host()).HasSetAside);

        manager.State = manager.State! with { SetAside = Samples.SetAside() };
        var model = new SettingsViewModel(manager, new Host());
        Assert.Equal(["b", "a"], model.SetAside.Select(r => r.Id));

        await model.PutBackCommand.ExecuteAsync(model.SetAside[1]);
        Assert.Equal(["putback a"], manager.Calls);
        Assert.Single(model.SetAside);
        Assert.Equal(Tone.Success, model.SetAsideMessage.Tone);

        manager.StayAside = 1;
        await model.PutBackCommand.ExecuteAsync(model.SetAside[0]);
        Assert.Equal(Tone.Warning, model.SetAsideMessage.Tone);
        Assert.Contains("1 个文件没有放回", model.SetAsideMessage.Text);
        Assert.True(model.HasSetAside);

        manager.Failure = new ManagerException("游戏正在运行。");
        await model.PutBackCommand.ExecuteAsync(model.SetAside[0]);
        Assert.Equal("游戏正在运行。", model.SetAsideMessage.Text);
    }

    [Fact]
    public async Task After_a_full_reset_the_moved_files_are_listed()
    {
        var manager = new FakeManager();
        var model = new SettingsViewModel(manager, new Host { FullReset = () => { manager.State = manager.State! with { SetAside = Samples.SetAside() }; return Task.CompletedTask; } });
        await model.FullResetCommand.ExecuteAsync(null);
        Assert.Equal(2, model.SetAside.Count);
        Assert.False(new SettingsViewModel(new FakeManager(hasGame: false), new Host()).FullResetCommand.CanExecute(null));
    }

    [Fact]
    public void An_unreachable_game_folder_is_named_and_not_called_missing()
    {
        var manager = new FakeManager(hasGame: false);
        manager.State = manager.State! with { UnreachableGameFolder = @"F:\Ready Or Not" };
        var model = new SettingsViewModel(manager, new Host());
        Assert.Contains(@"F:\Ready Or Not", model.GameText);
        Assert.Equal("重试", model.DetectText);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_opened_is_reported()
    {
        var model = new SettingsViewModel(new FakeManager(), new Host { CanOpen = false });
        await model.OpenLibraryCommand.ExecuteAsync(null);
        Assert.Equal(Tone.Warning, model.LibraryMessage.Tone);
    }
}

public class SmallViewModelTests
{
    [Fact]
    public void Findings_are_sorted_and_foreign_paks_without_a_finding_are_still_mentioned()
    {
        var sorted = new EnvironmentViewModel(Samples.Environment()).Findings.Select(f => f.Tone);
        Assert.Equal([Tone.Danger, Tone.Warning, Tone.Info], sorted);

        var paks = new EnvironmentViewModel(new EnvironmentReport([], ["ReadyOrNot/Content/Paks/a_P.pak"])).Findings;
        Assert.Equal([@"ReadyOrNot\Content\Paks\a_P.pak"], Assert.Single(paks).PreviewPaths);
    }

    [Fact]
    public void Prompt_returns_the_trimmed_text_and_refuses_an_invalid_one()
    {
        var model = new PromptViewModel("t", "l", "", "新建", Samples.ProfileNameRule);
        string? result = null;
        model.CloseRequested += r => result = r;
        Assert.Null(model.VisibleError);

        model.PressEnter();
        Assert.Null(result);
        Assert.NotNull(model.VisibleError);

        model.Text = "  夜间  ";
        Assert.Null(model.VisibleError);
        model.PressEnter();
        Assert.Equal("夜间", result);
    }

    [Fact]
    public async Task A_failed_copy_tells_the_way_out()
    {
        var model = new ErrorViewModel("标题", "内容", _ => throw new InvalidOperationException());
        await model.CopyCommand.ExecuteAsync(null);
        Assert.Contains("Ctrl+C", model.CopyNote);
        Assert.StartsWith("标题", model.ClipboardText);
    }
}
