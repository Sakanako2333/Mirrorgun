using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

public class TagTests
{
    private readonly FakeShell _shell = new();

    /// <summary>What the demo has: 枪械 6 (two of them also 常用, with FBI HRT three), 夜战 3, 地图 2, one long one on FBI HRT.</summary>
    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(bool noTags = false)
    {
        var manager = new HookedManager();
        await manager.StartAsync(TestContext.Current.CancellationToken);
        if (noTags) foreach (var tag in manager.State!.Mods.SelectMany(m => m.Mod.Tags).Distinct().ToList()) await manager.DeleteTagAsync(tag);
        manager.Calls.Clear();
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        manager.Calls.Clear();
        return (model, manager);
    }

    private static TagViewModel Tag(MainViewModel model, string name) => model.Tags.Single(t => t.Name == name);
    private static ModRowViewModel Row(MainViewModel model, string name) => model.Rows.First(r => r.Name.Contains(name));
    private static string[] TagsOf(HookedManager manager, string mod) => [.. manager.State!.Mods.First(m => m.Mod.Name.Contains(mod)).Mod.Tags];

    private static void Select(MainViewModel model, params string[] names)
    {
        using (model.Selection.BatchUpdate())
        {
            model.Selection.Clear();
            foreach (var name in names) model.Selection.Select(model.Rows.IndexOf(Row(model, name)));
        }
    }

    // ---- filter ----

    [Fact]
    public Task Several_tags_show_only_the_mods_that_have_all_of_them() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        Assert.Equal(6, Tag(model, "枪械").Count);

        model.ToggleTagFilter(Tag(model, "枪械"));
        Assert.Equal(6, model.Rows.Count);
        Assert.All(model.Rows, r => Assert.Contains("枪械", r.Row.Mod.Tags));
        Assert.True(Tag(model, "枪械").IsSelected);
        Assert.Equal(28, model.Filters[0].Count);
        Assert.Null(model.MarkedFilter);
        Assert.False(model.CanReorder);
        Assert.Contains("“枪械”", model.OrderHint);
        Assert.Contains("不能调整顺序", model.OrderHint);

        model.ToggleTagFilter(Tag(model, "常用"));
        Assert.Equal(3, model.Rows.Count);
        Assert.Contains("“常用”", model.OrderHint);
        // The filters and the groups count within it.
        model.Filter = ModFilter.Enabled;
        Assert.Equal(model.SelectedFilter.Count, model.Rows.Count);

        model.ClearTagFilterCommand.Execute(null);
        model.Filter = ModFilter.All;
        Assert.Equal(28, model.Rows.Count);
        Assert.False(model.HasTagFilter);
        Assert.True(model.CanReorder);
        Assert.All(model.Tags, t => Assert.False(t.IsSelected));
    });

    [Fact]
    public Task Tags_that_no_mod_has_together_say_so_and_everything_can_be_shown_again() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        model.ToggleTagFilter(Tag(model, "地图"));
        model.ToggleTagFilter(Tag(model, "夜战"));
        Assert.True(model.ShowNoMatches);
        Assert.Contains("没有同时带标签", model.NoMatchesText);
        // A new state is no reason to change what the player chose.
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.True(model.HasTagFilter);
        model.ShowAllCommand.Execute(null);
        Assert.Equal(28, model.Rows.Count);
        Assert.False(model.HasTagFilter);

        model.ToggleTagFilter(Tag(model, "地图"));
        model.SearchText = "HK416D";
        Assert.True(model.ShowNoMatches);
        Assert.Contains("其他条件", model.NoMatchesText);
    });

    [Fact]
    public Task Search_finds_tags() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        model.SearchText = "夜战";
        Assert.Equal(3, model.Rows.Count);
        model.SearchText = "";
        Assert.Contains("标签：枪械、常用", Row(model, "MK18").NameTip);
    });

    [Fact]
    public Task The_filter_clears_itself_when_the_last_mod_loses_the_tag() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        model.ToggleTagFilter(Tag(model, "地图"));
        Assert.Equal(2, model.Rows.Count);
        Select(model, "Forest");
        await model.RemoveTagCommand.ExecuteAsync("地图");
        Assert.Single(model.Rows);
        Select(model, "Hotel");
        await model.RemoveTagCommand.ExecuteAsync("地图");
        Assert.False(model.HasTagFilter);
        Assert.DoesNotContain(model.Tags, t => t.Name == "地图");
        Assert.Equal(28, model.Rows.Count);
        Assert.True(model.CanReorder);

        // Both tags still exist, but no mod has both any more.
        model.ToggleTagFilter(Tag(model, "夜战"));
        model.ToggleTagFilter(Tag(model, "常用"));
        Select(model, "FBI HRT");
        await model.RemoveTagCommand.ExecuteAsync("夜战");
        Assert.False(model.HasTagFilter);
        Assert.Equal(28, model.Rows.Count);
    });

    [Fact]
    public Task The_filter_follows_a_new_name_and_ends_with_a_deleted_tag() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        model.ToggleTagFilter(Tag(model, "地图"));
        _shell.PromptAnswer = " 新地图 ";
        await model.RenameTagCommand.ExecuteAsync(Tag(model, "地图"));
        Assert.Equal("地图", _shell.PromptInitial);
        Assert.True(Tag(model, "新地图").IsSelected);
        Assert.Equal(2, model.Rows.Count);
        Assert.Empty(_shell.Confirms);

        // Joining with another tag is asked about.
        _shell.PromptAnswer = "夜战";
        _shell.Confirm = false;
        await model.RenameTagCommand.ExecuteAsync(Tag(model, "新地图"));
        Assert.Contains("合并", Assert.Single(_shell.Confirms));
        Assert.True(_shell.EnterCancels);
        Assert.Equal(1, manager.Calls.Count(c => c == "RenameTag"));
        _shell.Confirm = true;
        await model.RenameTagCommand.ExecuteAsync(Tag(model, "新地图"));
        Assert.True(Tag(model, "夜战").IsSelected);
        Assert.Equal(5, model.Rows.Count);

        _shell.Confirms.Clear();
        await model.DeleteTagCommand.ExecuteAsync(Tag(model, "夜战"));
        Assert.Contains("Mod 不会被删除", Assert.Single(_shell.Confirms));
        Assert.Contains("5 个 Mod", _shell.Confirms[0]);
        Assert.False(model.HasTagFilter);
        Assert.Equal(28, model.Rows.Count);
    });

    // ---- tagging ----

    [Fact]
    public Task The_menu_command_adds_to_all_and_takes_off_only_when_all_have_it() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        Select(model, "MK18", "Glock");
        var tag = Tag(model, "常用");
        Assert.False(model.SelectionHas(tag));
        Assert.Null(model.SelectionHas(Tag(model, "地图")));
        Assert.True(model.SelectionHas(Tag(model, "枪械")));

        await model.ToggleTagCommand.ExecuteAsync(tag);
        Assert.True(model.SelectionHas(Tag(model, "常用")));
        Assert.Contains("常用", TagsOf(manager, "Glock"));
        Assert.Contains("加上标签“常用”", model.ResultText);
        await model.ToggleTagCommand.ExecuteAsync(Tag(model, "常用"));
        Assert.Null(model.SelectionHas(Tag(model, "常用")));
        Assert.Equal(["枪械"], TagsOf(manager, "MK18"));
        Assert.Contains("常用", TagsOf(manager, "HK416D"));
        Assert.Equal(["AddTag", "RemoveTag"], manager.Calls);
        Assert.Equal(2, model.SelectedCount);
    });

    [Fact]
    public Task A_new_tag_is_checked_added_and_shown_in_the_panel() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(noTags: true);
        Assert.False(model.HasTags);
        Assert.False(model.NewTagCommand.CanExecute(null));
        Select(model, "HK416D");
        _shell.PromptAnswer = "  周五  开黑 ";
        await model.NewTagCommand.ExecuteAsync(null);
        Assert.NotNull(_shell.PromptRule!("  "));
        Assert.Null(_shell.PromptRule(new string('字', 10)));
        Assert.NotNull(_shell.PromptRule(new string('字', 11)));
        Assert.Null(_shell.PromptRule(new string('a', 20)));
        Assert.NotNull(_shell.PromptRule(new string('a', 21)));
        Assert.Null(_shell.PromptRule("好"));
        Assert.Equal(["周五 开黑"], model.Detail!.Tags);
        Assert.Equal(["周五 开黑"], TagsOf(manager, "HK416D"));

        manager.Before = (call, _) => call == "RemoveTag" ? Task.FromException(new ManagerException("没有保存。")) : Task.CompletedTask;
        await model.RemoveTagCommand.ExecuteAsync("周五 开黑");
        Assert.Equal(["周五 开黑"], model.Detail!.Tags);
        Assert.Single(_shell.Errors);
    });

    [Fact]
    public Task Notes_that_are_being_typed_survive_a_tag() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        Select(model, "HK416D");
        model.Detail!.Notes = "还没写完";
        await model.ToggleTagCommand.ExecuteAsync(Tag(model, "地图"));
        Assert.Equal("还没写完", model.Detail!.Notes);
        await model.Detail.SaveNotesAsync();
        Assert.Contains("地图", TagsOf(manager, "HK416D"));
    });

    // ---- in the window ----

    private static async Task<MainWindow> OpenAsync(DemoOptions? options = null)
    {
        var window = new MainWindow(new DemoManager(options ?? DemoOptions.Instant), new DemoDialogs(), new DemoPageOpener()) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.State is not null, "start");
        await Headless.Settle();
        return window;
    }

    private static async Task Click(MainWindow window, Control target)
    {
        var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        await Headless.Settle();
    }

    private static IEnumerable<T> InTagList<T>(MainWindow window) where T : Control => window.Find<ContentControl>("TagList")!.GetVisualDescendants().OfType<T>();

    [Fact]
    public Task From_a_tag_to_a_group_that_can_be_exported() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        var tag = Tag(window.Model, "枪械");
        await Click(window, window.Find<Button>("TagsButton")!);
        var line = InTagList<ToggleButton>(window).Single(b => b.DataContext == tag);
        await Click(window, line);
        Assert.True(line.IsChecked);
        Assert.Equal(6, window.Model.Rows.Count);
        // The list of tags stays open for the next one.
        Assert.True(window.Find<Button>("TagsButton")!.Flyout!.IsOpen);
        window.Find<Button>("TagsButton")!.Flyout!.Hide();
        await Headless.Settle();

        window.Find<ListBox>("ModList")!.ContainerFromIndex(0)!.Focus();
        window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
        window.KeyReleaseQwerty(PhysicalKey.A, RawInputModifiers.Control);
        await Headless.Settle();
        Assert.Equal(6, window.Model.SelectedCount);

        await Gallery.RightClick(window, 2, openGroups: true);
        Assert.Equal(6, window.Model.SelectedCount);
        await Click(window, (MenuItem)window.Find<MenuItem>("GroupMenu")!.Items[0]!);
        await Headless.WaitFor(() => window.OwnedWindows.Count == 1, "name of the group");
        var name = window.OwnedWindows[0].GetVisualDescendants().OfType<TextBox>().First();
        Assert.Equal("枪械", name.Text);
        window.OwnedWindows[0].Close(true);
        await Headless.WaitFor(() => window.Model.Groups.Any(g => g.Name == "枪械"), "group");
        var group = window.Model.Groups.Single(g => g.Name == "枪械");
        Assert.Equal(6, group.Members.Count);
        Assert.True(group.ExportCommand.CanExecute(null));
        window.Close();
    });

    [Fact]
    public Task Row_menu_and_panel_change_the_tags_of_the_selection() => Headless.Run(async () =>
    {
        var window = await OpenAsync();
        window.Model.SelectOnly(Row(window.Model, "HK416D"));
        await Headless.Settle();
        var chips = window.Find<ItemsControl>("TagChips")!;
        Assert.Equal(2, chips.ItemCount);
        await Click(window, chips.GetVisualDescendants().OfType<Button>().First());
        await Headless.WaitFor(() => window.Model.Detail!.Tags is ["常用"], "tag taken off");

        await Gallery.RightClick(window, 1, openGroups: false);
        var menu = window.Find<MenuItem>("TagMenu")!;
        menu.IsSubMenuOpen = true;
        await Headless.Settle();
        await Click(window, menu.Items.OfType<MenuItem>().Single(i => i.CommandParameter == Tag(window.Model, "地图")));
        await Headless.WaitFor(() => window.Model.Detail!.Tags is ["常用", "地图"], "tag added");
        window.Close();
    });
}
