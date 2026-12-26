using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.Tests;

/// <summary>Script mods: what keeps them out of the game, what the player can press, and the files that are theirs.</summary>
public class Ue4ssTests
{
    private readonly FakeShell _shell = new();

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(DemoUe4ss kind)
    {
        var manager = new HookedManager(DemoOptions.Instant with { Ue4ss = kind });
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

    /// <summary>Two mods with a script folder of one name, as the real conflict check reports it.</summary>
    internal static ManagerState WithSameFolder(ManagerState state)
    {
        ConflictParticipant Of(string name) => state.Mods.First(m => Gallery.IsCalled(m.Mod.Name, name)) is var row ? new(row.Mod.Id, row.Mod.Name, @"D:\x") : null!;
        var conflict = new ModConflict(ConflictKind.SameTarget, [Of("击杀提示"), Of("弹道与")], [Ue4ssPaths.ModsRoot(Ue4ssLayout.New) + "/KillFeed"], false);
        return state with { Conflicts = state.Conflicts with { Conflicts = [conflict, .. state.Conflicts.Conflicts] } };
    }

    [Fact]
    public Task A_blocked_mod_stays_on_and_is_never_called_applied() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoUe4ss.Missing);
        var row = Row(model, "击杀提示");
        Assert.True(row is { IsEnabled: true, IsBlocked: true, IsApplied: false, IsPending: false });
        Assert.Equal(("没装上", "还差 UE4SS"), (row.StatusText, row.BlockText));
        Assert.Equal("脚本", row.KindsText);
        Assert.Contains("没有装进游戏", Select(model, "击杀提示").StateLine);

        // Applying cannot help it, so it is not counted as waiting for that; the filter still finds it.
        Assert.StartsWith("3 个 mod", model.PendingText);
        model.Filter = ModFilter.NotApplied;
        Assert.Contains(model.Rows, r => r.Name.Contains("击杀提示"));

        await model.ApplyCommand.ExecuteAsync(null);
        model.ShowAllCommand.Execute(null);
        Assert.True(Row(model, "击杀提示").IsBlocked);
        Assert.False(model.HasPending);

        Row(model, "击杀提示").IsEnabled = false;
        Assert.Equal(RowStatus.Off, Row(model, "击杀提示").Status);
    });

    [Fact]
    public void A_blocked_mod_with_files_still_in_the_game_is_taken_out_when_switched_off()
    {
        var mod = DemoData.Scripts().First().Mod;
        var row = new ModRow(mod, true, 0, false, [], []) { Blocked = new(BlockReason.Ue4ssMissing, "x") };
        var steps = new[] { new DeployStep(DeployAction.Remove, mod.Files[0].Target!, mod.Name, 1, false) { ModId = mod.Id } }.ToLookup(s => s.ModId!.Value.ToString());
        Assert.Equal(RowStatus.Blocked, MainViewModel.StatusOf(row, true, steps));
        Assert.Equal(RowStatus.WillDisable, MainViewModel.StatusOf(row, false, steps));
    }

    [Theory]
    [InlineData(DemoUe4ss.Missing, "击杀提示", BlockReason.Ue4ssMissing, BlockAction.Download)]
    [InlineData(DemoUe4ss.ByHand, "RPG-7", BlockReason.BpModLoaderMissing, BlockAction.DownloadPage)]
    [InlineData(DemoUe4ss.Broken, "击杀提示", BlockReason.Ue4ssBroken, BlockAction.TakeOver)]
    [InlineData(DemoUe4ss.BrokenAlone, "击杀提示", BlockReason.Ue4ssBroken, BlockAction.Download)]
    [InlineData(DemoUe4ss.Ready, "队友 CQB", BlockReason.FolderTaken, BlockAction.SetAside)]
    [InlineData(DemoUe4ss.Ready, "自由视角", BlockReason.ReimportNeeded, BlockAction.Reimport)]
    public Task Every_reason_has_its_own_way_out(DemoUe4ss kind, string name, BlockReason reason, BlockAction action) => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(kind);
        Row(model, name).IsEnabled = true;
        var block = Select(model, name).Block!;
        Assert.Equal((reason, action), (block.Reason, block.Action));
        Assert.NotEmpty(block.ActionText);
        Assert.True(model.ResolveBlockCommand.CanExecute(null));
        if (kind == DemoUe4ss.BrokenAlone) Assert.Contains("UE4SS_v4.0.0.zip", block.Message);
    });

    [Fact]
    public void A_ue4ss_of_vortex_or_another_tool_gets_no_button()
    {
        var vortex = new Ue4ssStatus(new(Ue4ssOwner.Vortex, null, null, Ue4ssProblem.Incomplete) { Files = ["a"] }, DemoData.Loader("4.0.0"), 1);
        Assert.False(BlockInfo.Of(new(BlockReason.Ue4ssBroken, "x"), vortex).HasAction);
        var other = vortex with { Game = new(Ue4ssOwner.ByHand, null, null, Ue4ssProblem.ProxyOfOtherTool) };
        Assert.False(BlockInfo.Of(new(BlockReason.Ue4ssBroken, "x"), other).HasAction);
    }

    [Fact]
    public Task The_download_page_opens_and_nothing_else_on_that_site_does() => Headless.Run(async () =>
    {
        // A UE4SS put in by hand is not changed by us, so its missing part has to be added by hand.
        var (model, _) = await StartAsync(DemoUe4ss.ByHand);
        Row(model, "RPG-7").IsEnabled = true;
        Select(model, "RPG-7");
        await model.ResolveBlockCommand.ExecuteAsync(null);
        Assert.Equal(Ue4ssPaths.DownloadPage, Assert.Single(_shell.Opened).AbsoluteUri);
        Assert.Contains("UE4SS_v4.0.0.zip", model.ResultText);
        _shell.BrowserWorks = false;
        await model.OpenUe4ssPageCommand.ExecuteAsync(null);
        Assert.Contains(Ue4ssPaths.DownloadPage, Assert.Single(_shell.Errors).Message);

        Assert.True(NexusPages.MayOpen(new Uri(Ue4ssPaths.DownloadPage)));
        Assert.False(NexusPages.MayOpen(new Uri("https://github.com/UE4SS-RE/RE-UE4SS/releases")));
    });

    [Fact]
    public Task Ue4ss_is_downloaded_only_when_the_button_is_pressed() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoUe4ss.Missing);
        Assert.DoesNotContain("DownloadUe4ss", manager.Calls);
        Assert.Equal("下载 UE4SS", Assert.Single(Assert.Single(model.Notices, n => n.Text.Contains("还差 UE4SS")).Links).Text);

        // Not reachable: said once, with the page in the browser as the other way.
        manager.Before = (call, _) => call == "DownloadUe4ss" ? throw new ManagerException("现在连不上 GitHub。") : Task.CompletedTask;
        _shell.Confirm = false;
        await model.DownloadUe4ssCommand.ExecuteAsync(null);
        Assert.Single(_shell.Confirms);
        Assert.Empty(_shell.Opened);
        Assert.Empty(_shell.Errors);

        manager.Before = null;
        Select(model, "击杀提示");
        await model.ResolveBlockCommand.ExecuteAsync(null);
        Assert.StartsWith("UE4SS 4.0.0 已就绪。点“应用”后", model.ResultText);
        Assert.Equal(RowStatus.WillEnable, Row(model, "击杀提示").Status);
    });

    [Fact]
    public Task Dropping_ue4ss_makes_the_waiting_mods_installable() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoUe4ss.Missing);
        Assert.Contains(model.Notices, n => n.Text.Contains("还差 UE4SS"));
        await model.ImportPathsAsync(["/UE4SS_v4.0.0.zip"]);
        Assert.StartsWith("UE4SS 4.0.0 已就绪。点“应用”后", model.ResultText);
        Assert.DoesNotContain(model.Rows, r => r.Name == "UE4SS");
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("还差 UE4SS"));
        Assert.Equal(RowStatus.WillEnable, Row(model, "击杀提示").Status);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.True(Row(model, "RPG-7").IsApplied);
        Assert.Contains(@"Win64\ue4ss\Mods\RPG7", Select(model, "RPG-7").Files[0].Destination);
    });

    [Fact]
    public Task Taking_over_and_setting_aside_ask_first() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoUe4ss.Broken);
        _shell.Confirm = false;
        Select(model, "击杀提示");
        await model.ResolveBlockCommand.ExecuteAsync(null);
        Assert.Contains("不会删除", Assert.Single(_shell.Confirms));
        Assert.DoesNotContain("TakeOver", manager.Calls);

        _shell.Confirm = true;
        await model.ResolveBlockCommand.ExecuteAsync(null);
        Assert.False(Row(model, "击杀提示").IsBlocked);
        Select(model, "队友 CQB");
        await model.ResolveBlockCommand.ExecuteAsync(null);
        Assert.Contains("RonCQB", _shell.Confirms[^1]);
        Assert.False(Row(model, "队友 CQB").IsBlocked);
        Assert.Equal(2, model.State!.SetAside.Count);
    });

    [Fact]
    public Task Reimporting_opens_the_file_picker() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoUe4ss.Ready);
        Row(model, "自由视角").IsEnabled = true;
        var detail = Select(model, "自由视角");
        Assert.Contains(detail.Files, f => f.Title.Contains("不在 mod 库里"));
        _shell.Picked = ["/FreeCam.zip"];
        await model.ResolveBlockCommand.ExecuteAsync(null);
        Assert.Contains("BeginImport", manager.Calls);
    });

    [Fact]
    public Task Launching_mentions_blocked_mods_once_per_situation() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoUe4ss.Missing);
        _shell.Confirm = false;
        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Contains("击杀提示 Kill Feed：还差 UE4SS", Assert.Single(_shell.Confirms));
        Assert.DoesNotContain("ApplyAndLaunch", manager.Calls);

        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Single(_shell.Confirms);
        Assert.Contains("ApplyAndLaunch", manager.Calls);

        Row(model, "击杀提示").IsEnabled = false;
        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Equal(2, _shell.Confirms.Count);
    });

    [Fact]
    public Task Details_name_the_parts_the_settings_and_the_dll() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoUe4ss.ByHand);
        var detail = Select(model, "弹道与");
        Assert.StartsWith("pak · 脚本", detail.Summary);
        Assert.Equal([@"RealBallistics\dlls\RealBallistics.ini", @"RealBallistics\Scripts\config.lua"], detail.Script!.SettingsFiles);
        Assert.True(detail.Script.HasWarning);
        // The UE4SS in the game uses the old place, so that is where the files go.
        Assert.Contains(@"Win64\Mods\RealBallistics", detail.Files[0].Destination);
        Assert.Equal("pak · LogicMods · 脚本", Row(model, "RPG-7").KindsText);
        Assert.Null(Select(model, "HK416D").Script);
    });

    [Fact]
    public Task Kept_files_are_shown_and_cleared_after_a_question() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoUe4ss.Ready);
        var detail = Select(model, "安静开门");
        Assert.Contains("2 个文件", detail.Script!.StoredText);
        Assert.Contains("player-files", detail.Script.StoredLocation);
        _shell.Confirm = false;
        await model.ClearPlayerFilesCommand.ExecuteAsync(null);
        Assert.Contains("不能恢复", Assert.Single(_shell.Confirms));
        Assert.DoesNotContain("DeletePlayerFiles QuietDoors", manager.Calls);
        _shell.Confirm = true;
        await model.ClearPlayerFilesCommand.ExecuteAsync(null);
        Assert.Contains("DeletePlayerFiles QuietDoors", manager.Calls);
        Assert.False(model.Detail!.Script!.HasStored);
        Assert.False(model.ClearPlayerFilesCommand.CanExecute(null));
    });

    [Fact]
    public Task Removing_a_mod_says_that_its_settings_are_kept() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoUe4ss.Ready);
        Select(model, "安静开门");
        await model.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.Contains("还留着", model.ResultText);
        Assert.Contains("QuietDoors", model.ResultText);
    });

    [Theory, InlineData(false), InlineData(true)]
    public Task Shared_code_is_enabled_only_when_trusted(bool trust) => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoUe4ss.Ready);
        _shell.Pack = (_, name) => new PackDecision(name, true) { TrustCode = trust };
        await model.ImportPathsAsync(["/周末.ronpack"]);
        Assert.Equal(trust, manager.TrustedCode);
        Assert.Equal(trust, Row(model, "命中反馈").IsEnabled);
        Assert.True(Row(model, "短枪托").IsEnabled);
        Assert.Equal(!trust, model.Notices.Any(n => n.Text.Contains("没有启用")));
    });

    [Fact]
    public Task Changed_code_that_gives_way_is_shown_before_applying() => Headless.Run(async () =>
    {
        var manager = new HookedManager();
        var step = PlayerFileAction.Outdated;
        // Only an ordinary new pak waits, which alone needs no question.
        manager.Adjust = s => s with { Preview = new([new(DeployAction.Add, DemoData.Target(TargetRoot.Game, "a/b.pak"), "x", 1, false)], []) { PlayerFiles = [new(step, "KillFeed", "Scripts/main.lua")] } };
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(1, _shell.Previews);
        step = PlayerFileAction.Keep;
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(1, _shell.Previews);
    });

    [Fact]
    public Task One_script_folder_in_two_mods_is_told_as_a_folder() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoUe4ss.Ready);
        manager.Adjust = WithSameFolder;
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        var loser = Select(model, "击杀提示").Conflicts[0];
        Assert.Equal("和 弹道与后坐力 都带有脚本文件夹“KillFeed”，只能用一个，现在用的是 弹道与后坐力 的。", loser.Sentence);
        Assert.False(loser.CanShowItems);
        Assert.True(loser.CanMoveBelowWinner);
        Assert.Equal("和 击杀提示 Kill Feed 都带有脚本文件夹“KillFeed”，只能用一个，现在用的是这个 mod 的。", Select(model, "弹道与").Conflicts[0].Sentence);
    });

    [Fact]
    public Task A_logicmods_conflict_does_not_blame_the_file_name() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(DemoUe4ss.Ready);
        manager.Adjust = s =>
        {
            ConflictParticipant Of(string name) => s.Mods.First(m => m.Mod.Name.Contains(name)) is var r ? new(r.Mod.Id, r.Mod.Name, "x") : null!;
            return s with { Conflicts = new([new(ConflictKind.SameAsset, [Of("RPG-7"), Of("HK416D")], ["Game/a.uasset"], true)], []) };
        };
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        var advice = Select(model, "RPG-7").Conflicts[0].Advice;
        Assert.Contains("调整顺序不会改变结果", advice);
        Assert.DoesNotContain("文件名", advice);
        Assert.False(model.Detail!.Conflicts[0].CanMoveBelowWinner);
    });
}
