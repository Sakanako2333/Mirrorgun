using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.Tests;

/// <summary>What the outside review of 2026-12 found in the main window.</summary>
public class ReviewTests
{
    private readonly FakeShell _shell = new();

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(Func<ManagerState, ManagerState>? adjust = null, Func<string, bool>? isDirectory = null)
    {
        var manager = new HookedManager();
        if (adjust is not null) manager.Adjust = adjust;
        var model = new MainViewModel(manager, _shell, isDirectory: isDirectory ?? (_ => false));
        await model.StartAsync();
        await model.AutoCheck;
        return (model, manager);
    }

    private static ModRowViewModel Row(MainViewModel model, string name) => model.Rows.First(r => r.Name.Contains(name));
    private static void Select(MainViewModel model, string name) => model.SelectOnly(Row(model, name));

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }

    private static InstallTarget Target(string path) => InstallTarget.Create(TargetRoot.Game, path);
    private static DeploymentPreview Harmless() => new([new(DeployAction.Add, Target("a/b.pak"), "x", 1, false)], []);
    private static DeploymentPreview ReplacesOriginal() => new([new(DeployAction.Replace, Target("a/b.bank"), "x", 1, true)], []);

    // ---- the plan changed since the player looked ----

    [Fact]
    public Task A_changed_plan_is_shown_and_asked_again_before_applying() => Headless.Run(async () =>
    {
        var preview = Harmless();
        var (model, manager) = await StartAsync(s => s with { Preview = preview });
        manager.Before = (call, _) =>
        {
            if (call != "Apply" || manager.Seen.Count > 1) return Task.CompletedTask;
            preview = ReplacesOriginal();
            throw new PlanChangedException("游戏里的文件有变化，还没有写入。");
        };
        await model.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(1, _shell.Previews);
        Assert.Equal([false, true], manager.Seen.Select(s => s.Preview.Steps[0].BacksUpOriginal));
        Assert.Empty(_shell.Errors);
        Assert.Contains("已应用", model.ResultText);
    });

    [Theory, InlineData(false), InlineData(true)]
    public Task Declining_the_changed_plan_changes_nothing(bool launch) => Headless.Run(async () =>
    {
        var preview = Harmless();
        var (model, manager) = await StartAsync(s => s with { Preview = preview });
        _shell.ApprovePreview = false;
        manager.Before = (call, _) =>
        {
            if (call is not ("Apply" or "ApplyAndLaunch")) return Task.CompletedTask;
            preview = ReplacesOriginal();
            throw new PlanChangedException("游戏里的文件有变化，还没有写入。");
        };
        await (launch ? model.LaunchCommand : model.ApplyCommand).ExecuteAsync(null);

        Assert.Equal(1, _shell.Previews);
        Assert.Single(manager.Seen);
        Assert.Empty(_shell.Errors);
        Assert.Contains("还没有写入", model.ResultText);
        Assert.True(model.HasPending);
    });

    [Fact]
    public Task Launching_never_repeats_by_itself_when_nothing_is_left_to_show() => Headless.Run(async () =>
    {
        var preview = Harmless();
        var (model, manager) = await StartAsync(s => s with { Preview = preview });
        manager.Before = (call, _) =>
        {
            if (call != "ApplyAndLaunch") return Task.CompletedTask;
            preview = new DeploymentPreview([], []);
            throw new PlanChangedException("游戏里的文件有变化。");
        };
        _shell.Confirm = false;
        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Single(manager.Seen);
        Assert.Single(_shell.Confirms);
    });

    // ---- a lost backup ----

    private static DriftedFile LostBackup() => new(Target("ReadyOrNot/Content/FMOD/Desktop/Weapons.bank"), DriftKind.BackupMissing, "x") { FixedByApply = false };

    [Fact]
    public Task A_lost_backup_is_a_warning_and_nothing_to_apply() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(s => s with { Preview = new([], [LostBackup()]) });
        Assert.False(model.HasPending);
        Assert.False(model.ApplyCommand.CanExecute(null));
        var notice = Assert.Single(model.Notices, n => n.Text.Contains("备份"));
        Assert.Contains("验证游戏文件的完整性", notice.Text);
        Assert.Equal([@"ReadyOrNot\Content\FMOD\Desktop\Weapons.bank"], notice.Files);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("应用后"));
        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Equal(0, _shell.Previews);
    });

    [Fact]
    public Task A_pak_damaged_together_with_the_library_is_no_lost_backup() => Headless.Run(async () =>
    {
        var drift = new DriftedFile(InstallTarget.Create(TargetRoot.Game, "ReadyOrNot/Content/Paks/~mods/0001-X/x_P.pak"), DriftKind.Changed, "夜视仪") { FixedByApply = false };
        var (model, _) = await StartAsync(s => s with { Preview = new([], [drift]) });
        Assert.False(model.HasPending);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("备份"));
    });

    [Fact]
    public Task A_lost_backup_does_not_ask_at_every_later_apply() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(s => s with { Preview = Harmless() with { Drifted = [LostBackup()] } });
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(0, _shell.Previews);
        Assert.Contains("Apply", manager.Calls);
    });

    // ---- files that are left out ----

    /// <summary>For the gallery: everything is applied, one map cache was left out, and a backup is lost.</summary>
    internal static ManagerState WithSkippedMap(ManagerState state)
    {
        var map = state.Mods.First(m => m.Mod.Name.Contains("Forest House"));
        return state with
        {
            Mods = state.Mods.Select(m => m with { Applied = true, Enabled = m.Enabled || m == map, Mod = m == map ? m.Mod with { Files = m.Mod.Files.Where(f => f.Kind == FileKind.WorldGenSave).ToList() } : m.Mod }).ToList(),
            Preview = new([], [LostBackup()])
            {
                Skipped = map.Mod.InstallFiles.Where(f => f.Kind == FileKind.WorldGenSave)
                    .Select(f => new SkippedFile(f.Target!, map.Mod.Id, "游戏里已经有这张地图的缓存，所以没有装 Mod 里的那份，你的存档没有动。")).ToList(),
            },
        };
    }

    [Theory, InlineData(false), InlineData(true)]
    public Task A_mod_whose_files_were_all_left_out_is_not_called_applied(bool reportedAsBlocked) => Headless.Run(async () =>
    {
        const string reason = "游戏里已经有这张地图的缓存，所以没有装 Mod 里的那份。";
        ModFile[] files = [new("a.sav", FileKind.WorldGenSave, InstallTarget.Create(TargetRoot.LocalAppData, "Saved/SaveGames/a.sav"), 5, true),
            new("b.sav", FileKind.WorldGenSave, InstallTarget.Create(TargetRoot.LocalAppData, "Saved/SaveGames/b.sav"), 5, true)];
        var skipped = 2;
        var (model, manager) = await StartAsync(s =>
        {
            var first = s.Mods[0] with { Mod = s.Mods[0].Mod with { Files = files }, Enabled = true, Applied = true };
            // The manager reports it like this when nothing of the mod is left to install.
            if (reportedAsBlocked && skipped == 2) first = first with { Applied = false, Blocked = new ModBlock(BlockReason.NothingToInstall, reason) };
            return s with
            {
                Mods = [first, .. s.Mods.Skip(1)],
                Preview = new([], []) { Skipped = files.Take(skipped).Select(f => new SkippedFile(f.Target!, first.Mod.Id, reason)).ToList() },
            };
        });
        model.SelectOnly(model.Rows[0]);
        Assert.Equal("未安装", model.Rows[0].StatusText);
        Assert.False(model.Rows[0].IsApplied);
        Assert.Contains(reason, model.Rows[0].StatusTip);
        Assert.Equal(reason, model.Detail!.SkippedText);
        Assert.DoesNotContain("已经应用", model.Detail.StateLine);
        Assert.False(model.HasPending);
        Assert.False(model.Detail.HasBlock);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("没有装进游戏"));
        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Empty(_shell.Confirms);

        skipped = 1;
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.True(model.Rows[0].IsApplied);
        Assert.Contains(reason, model.Rows[0].StatusTip);
        Assert.Contains("1 个文件没有安装", model.Detail.StateLine);

        skipped = 0;
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.False(model.Detail.HasSkipped);
        Assert.Equal("已应用", model.Rows[0].StatusText);
    });

    // ---- reading archives in the background ----

    [Fact]
    public Task Dropped_paths_are_looked_at_in_the_background() => Headless.Run(async () =>
    {
        var threads = new System.Collections.Concurrent.ConcurrentBag<int>();
        var (model, manager) = await StartAsync(isDirectory: _ => { threads.Add(Environment.CurrentManagedThreadId); return false; });
        manager.PackCheck = _ => threads.Add(Environment.CurrentManagedThreadId);
        await model.ImportPathsAsync(["/d/一.zip", "/d/二.zip"]);
        Assert.Equal(4, threads.Count);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, threads);
        Assert.Equal(2, model.SelectedCount);
    });

    [Theory, InlineData(false), InlineData(true)]
    public Task A_disk_that_does_not_answer_can_be_cancelled(bool whileGrouping) => Headless.Run(async () =>
    {
        using var stuck = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        void Hang() { entered.Set(); stuck.Wait(TimeSpan.FromSeconds(5)); }
        var (model, manager) = await StartAsync(isDirectory: _ => { if (whileGrouping) Hang(); return false; });
        manager.PackCheck = _ => Hang();
        var import = model.ImportPathsAsync(["/d/一.zip"]);
        await Until(() => entered.IsSet);
        Assert.False(import.IsCompleted);
        model.CancelCommand.Execute(null);
        await import;
        Assert.False(stuck.IsSet);
        Assert.Equal("已取消。", model.ResultText);
        Assert.DoesNotContain("BeginImport", manager.Calls);
        stuck.Set();
        await Task.Delay(50, TestContext.Current.CancellationToken);
    });

    // ---- profiles ----

    [Fact]
    public Task Going_back_to_the_first_profile_at_once_ends_there() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var (a, b) = (model.Profiles[0], model.Profiles[1]);
        TaskCompletionSource first = new(), second = new();
        manager.Before = (call, _) => call != "SwitchProfile" ? Task.CompletedTask : manager.Calls.Count(c => c == call) == 1 ? first.Task : second.Task;
        model.SelectedProfile = b;
        model.SelectedProfile = a;
        first.SetResult();
        await Until(() => manager.State!.ActiveProfile.Id == b.Id);
        // The box shows what was picked last, not where the manager is on its way there.
        Assert.Same(a, model.SelectedProfile);
        second.SetResult();
        await Until(() => manager.State!.ActiveProfile.Id == a.Id);
        Assert.Same(a, model.SelectedProfile);
    });

    // ---- notes ----

    private async Task<(MainViewModel Model, HookedManager Manager, TaskCompletionSource Gate)> TypeWhileSavingAsync()
    {
        var (model, manager) = await StartAsync();
        // Changes that wait would hold up closing as well.
        await model.ApplyCommand.ExecuteAsync(null);
        var gate = new TaskCompletionSource();
        manager.Before = (call, _) => call == "SetNotes" ? gate.Task : Task.CompletedTask;
        Select(model, "HK416D");
        model.Detail!.Notes = "第一";
        _ = model.Detail.SaveNotesAsync();
        model.Detail.Notes = "第一第二";
        return (model, manager, gate);
    }

    [Fact]
    public Task Notes_typed_during_a_save_survive_another_row() => Headless.Run(async () =>
    {
        var (model, _, gate) = await TypeWhileSavingAsync();
        Select(model, "Glock");
        Assert.False(model.CanCloseNow);
        Select(model, "HK416D");
        Assert.Equal("第一第二", model.Detail!.Notes);
        Select(model, "Glock");
        gate.SetResult();
        await Until(() => Row(model, "HK416D").Row.Mod.Notes == "第一第二");
        Assert.True(model.CanCloseNow);
    });

    [Theory, InlineData(false), InlineData(true)]
    public Task Notes_typed_during_a_save_survive_closing(bool otherRow) => Headless.Run(async () =>
    {
        var (model, manager, gate) = await TypeWhileSavingAsync();
        if (otherRow) Select(model, "Glock");
        var close = model.PrepareCloseAsync();
        gate.SetResult();
        Assert.True(await close);
        Assert.Equal("第一第二", manager.State!.Mods.First(m => m.Mod.Name.Contains("HK416D")).Mod.Notes);
        Assert.Empty(_shell.Confirms);
    });

    [Fact]
    public Task Notes_that_cannot_be_saved_are_not_dropped_without_a_word() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.Before = (call, _) => call == "SetNotes" ? Task.FromException(new ManagerException("磁盘满了。")) : Task.CompletedTask;
        Select(model, "HK416D");
        model.Detail!.Notes = "写了很久";
        Select(model, "Glock");
        Assert.Single(_shell.Errors);
        Select(model, "HK416D");
        Assert.Equal("写了很久", model.Detail!.Notes);

        _shell.Confirm = false;
        Assert.False(await model.PrepareCloseAsync());
        Assert.Contains("备注", Assert.Single(_shell.Confirms));
        _shell.Confirm = true;
        Assert.True(await model.PrepareCloseAsync());
    });

    // ---- the library is back ----

    [Fact]
    public Task The_notice_about_a_missing_library_goes_when_it_is_back() => Headless.Run(async () =>
    {
        var missing = true;
        var (model, manager) = await StartAsync(s => missing ? s with { RestoreWarning = "读不到。", Notices = [.. s.Notices, $"读不到 Mod 库文件夹：{s.LibraryRoot}。"] } : s);
        bool Shown() => model.Notices.Any(n => n.Text.Contains("读不到 Mod 库"));
        Assert.True(Shown());
        var others = model.Notices.Count - 1;

        missing = false;
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.False(Shown());
        Assert.Equal(others, model.Notices.Count);

        // Dismissing it once does not silence the next time.
        missing = true;
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        model.Notices.First(n => n.Text.Contains("读不到 Mod 库")).DismissCommand.Execute(null);
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.False(Shown());
        missing = false;
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        missing = true;
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.True(Shown());
    });

    // ---- import: the mod the player saw ----

    [Fact]
    public Task Exactly_the_confirmed_mod_is_replaced() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var seen = Row(model, "Glock").Id;
        _shell.Import = s => new ImportDecision(ImportChoices.Defaults(s.Analysis), seen);
        await model.ImportPathsAsync(["/d/HK416D.zip"]);
        Assert.Equal(seen, manager.Replaced);
        Assert.Equal([seen], model.SelectedRows.Select(r => r.Id));
        Assert.DoesNotContain("CommitImport by flag", manager.Calls);
    });
}
