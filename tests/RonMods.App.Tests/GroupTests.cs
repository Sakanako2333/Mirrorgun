using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.Tests;

public class GroupTests
{
    private readonly FakeShell _shell = new();

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(DemoOptions? options = null)
    {
        var manager = new HookedManager(options);
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        await model.AutoCheck;
        return (model, manager);
    }

    private static GroupViewModel Group(MainViewModel model, string name) => model.Groups.Single(g => g.Name == name);
    private static ModRowViewModel Row(MainViewModel model, string name) => model.Rows.First(r => r.Name.Contains(name));

    private static void Select(MainViewModel model, params string[] names)
    {
        using (model.Selection.BatchUpdate())
        {
            model.Selection.Clear();
            foreach (var name in names) model.Selection.Select(model.Rows.IndexOf(Row(model, name)));
        }
    }

    [Fact]
    public Task Without_groups_nothing_about_groups_is_shown() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoOptions.Instant with { Groups = 0 });
        Assert.False(model.HasGroups);
        Assert.All(model.Rows, r => Assert.False(r.ShowGroup));
        Select(model, "MK18");
        Assert.False(model.Detail!.HasGroupLine);
        Assert.False(model.RemoveFromGroupCommand.CanExecute(null));
    });

    [Fact]
    public Task Switch_has_three_states_and_partly_on_goes_to_on_first() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        var group = Group(model, "武器重制");
        Assert.True(group.IsPartial);
        Assert.Equal("4 个 Mod，启用了 3 个", group.CountText);

        await group.ToggleCommand.ExecuteAsync(null);
        Assert.True(group.IsOn);
        Assert.True(Row(model, "Benelli").IsEnabled);
        Assert.True(model.HasPending);

        await group.ToggleCommand.ExecuteAsync(null);
        Assert.Equal(GroupSwitch.Off, group.Switch);
        Assert.False(Row(model, "MK18").IsEnabled);

        // Members can still be switched one by one, and the group follows.
        Row(model, "MK18").IsEnabled = true;
        Assert.True(group.IsPartial);
        Assert.True(Row(model, "Glock").IsEnabled);
    });

    [Fact]
    public Task Group_switch_shows_at_once_and_is_taken_back_when_refused() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var gate = new TaskCompletionSource();
        manager.Before = async (call, _) => { if (call == "SetGroupEnabled") { await gate.Task; throw new ManagerException("没有改动。"); } };
        var group = Group(model, "周末联机");

        var toggle = group.ToggleCommand.ExecuteAsync(null);
        Assert.Equal(GroupSwitch.Off, group.Switch);
        gate.SetResult();
        await toggle;

        Assert.True(group.IsOn);
        Assert.Single(_shell.Errors);
    });

    [Fact]
    public Task Choosing_a_group_narrows_the_list_keeps_its_order_and_blocks_reordering() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        var order = model.Rows.Select(r => r.Id).ToList();
        Assert.True(Row(model, "MK18").ShowGroup);
        var group = Group(model, "武器重制");

        model.ToggleGroupFilter(group);
        Assert.Equal(["MK18", "HK416D", "Benelli", "SCAR-H"], model.Rows.Select(r => r.Name.Split(' ')[0]));
        Assert.All(model.Rows, r => Assert.False(r.ShowGroup));
        Assert.False(model.CanReorder);
        Assert.Contains("武器重制", model.OrderHint);
        foreach (var option in model.Filters.Where(f => f.Filter != ModFilter.All).ToList())
        {
            model.MarkedFilter = option;
            Assert.Same(option, model.MarkedFilter);
            Assert.Same(group, model.SelectedGroup);
            Assert.Equal(option.Count, model.Rows.Count);
        }
        model.Filter = ModFilter.Conflicts;
        Assert.Contains("分组“武器重制”里没有", model.NoMatchesText);

        model.ShowAllCommand.Execute(null);
        Assert.Null(model.SelectedGroup);
        Assert.Equal(order, model.Rows.Select(r => r.Id));
        Assert.True(model.CanReorder);

        model.ToggleGroupFilter(group);
        model.ToggleGroupFilter(group);
        Assert.Equal(28, model.Rows.Count);
    });

    [Fact]
    public Task All_means_all_mods_and_leaves_a_group_and_the_tags() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        var all = model.Filters[0];
        Assert.Same(all, model.MarkedFilter);
        Assert.False(model.ShowResetFilter);

        // Inside a group "all" is not marked, still says how many mods there are, and the strip names the group.
        var group = Group(model, "武器重制");
        model.ToggleGroupFilter(group);
        Assert.Null(model.MarkedFilter);
        Assert.Equal(28, all.Count);
        Assert.True(model.ShowResetFilter);
        Assert.Equal("正在只看 4 / 28 个：分组“武器重制”", model.ShownText);

        model.MarkedFilter = all;
        Assert.Null(model.SelectedGroup);
        Assert.False(group.IsSelected);
        Assert.Same(all, model.MarkedFilter);
        Assert.Equal(28, model.Rows.Count);
        Assert.False(model.ShowResetFilter);

        // Out of a filter within a group and a tag in one step; what is being searched for stays.
        model.ToggleGroupFilter(group);
        model.ToggleTagFilter(model.Tags.First(t => t.Name == "枪械"));
        model.Filter = ModFilter.Enabled;
        model.SearchText = "HK416D";
        Assert.Equal("正在只看 1 / 28 个：分组“武器重制” + “已启用” + 搜索“HK416D”", model.ShownText);
        Assert.Equal(["枪械"], model.ShownTags.Select(t => t.Name));
        model.MarkedFilter = all;
        Assert.Null(model.SelectedGroup);
        Assert.False(model.HasTagFilter);
        Assert.Empty(model.ShownTags);
        Assert.Equal((ModFilter.All, "HK416D"), (model.Filter, model.SearchText));
        Assert.Equal("正在只看 1 / 28 个：搜索“HK416D”", model.ShownText);

        // The strip stays while nothing fits.
        model.SearchText = "没有这个";
        Assert.True(model.ShowNoMatches && model.ShowResetFilter);
        model.ShowAllCommand.Execute(null);
        Assert.False(model.ShowResetFilter);
    });

    [Fact]
    public Task New_group_takes_the_selection_and_needs_a_free_name() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        Select(model, "MK18", "Glock");
        _shell.PromptAnswer = " 手枪和步枪 ";
        await model.NewGroupCommand.ExecuteAsync(null);

        Assert.Equal("新分组", _shell.PromptInitial);
        Assert.NotNull(_shell.PromptRule!("周末联机"));
        Assert.NotNull(_shell.PromptRule("  "));
        Assert.Null(_shell.PromptRule(new string('组', 30)));
        Assert.NotNull(_shell.PromptRule(new string('组', 31)));
        // Two letters take the room of one Chinese character.
        Assert.Null(_shell.PromptRule(new string('a', 60)));
        Assert.NotNull(_shell.PromptRule(new string('a', 61)));
        Assert.Null(_shell.PromptRule(new string('组', 10) + new string('a', 40)));
        Assert.NotNull(_shell.PromptRule(new string('组', 10) + new string('a', 41)));
        Assert.Null(_shell.PromptRule("别的名字"));
        Assert.Equal(2, Group(model, "手枪和步枪").Members.Count);
        // A mod is in one group at most.
        Assert.Equal(3, Group(model, "武器重制").Members.Count);
        Assert.Contains("1 个是从别的分组移过来的", model.ResultText);
    });

    [Fact]
    public Task Selection_can_join_and_leave_groups() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        Select(model, "Glock", "MP5SD6");
        await model.AddToGroupCommand.ExecuteAsync(Group(model, "周末联机"));
        Assert.Equal(6, Group(model, "周末联机").Members.Count);
        Assert.Equal("周末联机", Row(model, "Glock").GroupName);

        await model.RemoveFromGroupCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, Row(model, "Glock").GroupName);
        Assert.True(Row(model, "Glock").IsEnabled);
        Assert.False(model.RemoveFromGroupCommand.CanExecute(null));
    });

    [Fact]
    public Task Dissolving_says_the_mods_stay_and_leaves_the_group_view() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        var group = Group(model, "周末联机");
        model.ToggleGroupFilter(group);

        _shell.Confirm = false;
        await group.DissolveCommand.ExecuteAsync(null);
        Assert.Contains("Mod 都会保留", Assert.Single(_shell.Confirms));
        Assert.True(_shell.EnterCancels);
        Assert.Equal(3, model.Groups.Count);

        _shell.Confirm = true;
        await group.DissolveCommand.ExecuteAsync(null);
        Assert.Equal(2, model.Groups.Count);
        Assert.Null(model.SelectedGroup);
        Assert.Equal(28, model.Rows.Count);
    });

    [Fact]
    public Task Renaming_to_its_own_name_in_other_capitals_is_allowed() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        _shell.PromptAnswer = "周末开黑";
        await Group(model, "周末联机").RenameCommand.ExecuteAsync(null);
        Assert.Null(_shell.PromptRule!("周末联机"));
        Assert.Equal("周末开黑", Row(model, "LSPD").GroupName);
    });

    [Fact]
    public Task Export_asks_about_notes_reminds_of_permission_then_writes_to_the_picked_file() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var group = Group(model, "周末联机");
        await group.ExportCommand.ExecuteAsync(null);
        Assert.Equal("带上备注", Assert.Single(_shell.Options));
        Assert.Contains("作者允许", _shell.Confirms[0]);
        Assert.Equal("周末联机.ronpack", _shell.SuggestedPackName);
        Assert.DoesNotContain(manager.Calls, c => c.StartsWith("ExportGroup"));

        _shell.PackDestination = "/out/x.ronpack";
        await group.ExportCommand.ExecuteAsync(null);
        Assert.Contains("ExportGroup /out/x.ronpack", manager.Calls);
        Assert.Contains("/out/x.ronpack", model.ResultText);
        Assert.False(manager.WithNotes);
        _shell.Ticked = true;
        await group.ExportCommand.ExecuteAsync(null);
        Assert.True(manager.WithNotes);
    });

    [Fact]
    public Task The_profile_is_exported_with_what_is_switched_on() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var profile = model.State!.ActiveProfile;
        _shell.PackDestination = "/out/all.ronpack";
        manager.LeftOut = ["坏掉的 Mod"];
        await model.ExportProfileCommand.ExecuteAsync(null);
        Assert.Contains($"启用的 {model.State.Mods.Count(r => r.Enabled)} 个", _shell.Confirms[0]);
        Assert.Equal(MainViewModel.PackFileName(profile.Name), _shell.SuggestedPackName);
        Assert.Contains("ExportProfile /out/all.ronpack", manager.Calls);
        Assert.Equal((false, "带上备注"), (manager.WithNotes, Assert.Single(_shell.Options)));
        Assert.Contains("坏掉的 Mod", Assert.Single(_shell.Errors).Message);
        Assert.Contains("/out/all.ronpack", model.ResultText);
        _shell.Ticked = true;
        await model.ExportProfileCommand.ExecuteAsync(null);
        Assert.True(manager.WithNotes);
    });

    [Fact]
    public Task Export_can_be_cancelled() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        _shell.PackDestination = "/out/x.ronpack";
        manager.Before = (call, ct) => call.StartsWith("ExportGroup") ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        var export = Group(model, "周末联机").ExportCommand.ExecuteAsync(null);
        Assert.True(model.IsBusy);
        model.CancelCommand.Execute(null);
        await export;
        Assert.Equal("已取消。", model.ResultText);
        Assert.Empty(_shell.Errors);
    });

    [Theory]
    [InlineData("联机", "联机.ronpack")]
    [InlineData("a/b:c?", "a_b_c_.ronpack")]
    [InlineData("结尾. ", "结尾.ronpack")]
    [InlineData("CON", "分组.ronpack")]
    [InlineData("...", "分组.ronpack")]
    public void Export_file_name_is_legal_on_windows(string group, string expected) => Assert.Equal(expected, MainViewModel.PackFileName(group));

    [Fact]
    public Task Pack_comes_in_through_the_normal_import_and_shows_its_warnings() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        string? proposed = null;
        _shell.Pack = (_, name) => { proposed = name; return new PackDecision(name, false); };
        await model.ImportPathsAsync(["/d/周末联机.ronpack", "/d/x.zip"]);

        Assert.Equal("周末联机 2", proposed);
        Assert.Contains("BeginImport", manager.Calls);
        // One of the pack's mods is in another group already and stays there.
        Assert.Contains(model.Notices, n => n.Text.Contains("周末联机 2") && n.Text.Contains("留在原来的分组"));
        Assert.Equal(3, Group(model, "周末联机 2").Members.Count);
        Assert.Equal("已导入 1 个 Mod 和 1 个分组。", model.ResultText);
        Assert.Equal(4, model.SelectedCount);
    });

    [Fact]
    public Task Declined_or_broken_pack_changes_nothing() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        _shell.Pack = (_, _) => null;
        await model.ImportPathsAsync(["/d/a.ronpack"]);
        Assert.DoesNotContain("ImportPack", manager.Calls);

        manager.Before = (call, _) => call == "ReadPack" ? throw new ManagerException("文件损坏。") : Task.CompletedTask;
        await model.ImportPathsAsync(["/d/a.ronpack"]);
        Assert.Contains("文件损坏", Assert.Single(_shell.Errors).Message);
        Assert.Equal(3, model.Groups.Count);
    });

    // ---- records only ----

    [Fact]
    public Task Drift_without_steps_can_be_applied() => Headless.Run(async () =>
    {
        var manager = new HookedManager();
        var drifted = true;
        manager.Adjust = s => s with
        {
            Preview = new DeploymentPreview([], drifted ? [new DriftedFile(InstallTarget.Create(TargetRoot.Game, "a.pak"), DriftKind.Missing, "MK18 CQBR 重制")] : []),
            Mods = s.Mods.Select((m, i) => m with { Applied = i > 0 || !drifted }).ToList(),
        };
        manager.Before = (call, _) => { if (call == "Apply") drifted = false; return Task.CompletedTask; };
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();

        Assert.True(model.ShowPendingBar);
        Assert.Contains("1 个文件和记录对不上", model.PendingText);
        Assert.Equal(RowStatus.WillUpdate, model.Rows[0].Status);
        Assert.True(model.ApplyCommand.CanExecute(null));
        await model.ApplyCommand.ExecuteAsync(null);

        Assert.Contains("Apply", manager.Calls);
        Assert.Equal(1, _shell.Previews);
        Assert.False(model.HasPending);
        Assert.Contains("没有复制或移除", model.ResultText);
    });
}
