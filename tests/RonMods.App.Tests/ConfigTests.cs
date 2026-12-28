using Avalonia.Controls;
using Avalonia.VisualTree;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

/// <summary>The versions and parts of a mod in its panel. The demo has one mod with three parts, of which two are in use.</summary>
public class ConfigTests
{
    private const string Helmets = "Ops-Core";
    private readonly FakeShell _shell = new();

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync()
    {
        var manager = Manager(single: false);
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        manager.Calls.Clear();
        SelectHelmets(model);
        return (model, manager);
    }

    private static HookedManager Manager(bool single)
    {
        var manager = new HookedManager();
        if (single) manager.Adjust = state => state with { Mods = [.. state.Mods.Select(r => r.Mod.Choices.Count == 0 ? r : r with { Mod = r.Mod with { Choices = [One(r.Mod.Choices[0])] } })] };
        return manager;
    }

    private static void SelectHelmets(MainViewModel model) => model.Selection.Select(model.Rows.IndexOf(model.Rows.First(r => r.Name.Contains(Helmets))));

    /// <summary>The same parts as versions that exclude each other.</summary>
    internal static ModChoice One(ModChoice choice) => choice with { Mode = Contracts.SelectionMode.ExactlyOne, Options = [.. choice.Options.Select(o => o with { Picked = o == choice.Options.First(x => x.Picked) })] };

    private static string[] InUse(HookedManager manager) => [.. manager.State!.Mods.First(m => m.Mod.Name.Contains(Helmets)).Mod.InstallFiles.Select(f => f.LibraryPath)];

    [Fact]
    public Task Parts_are_ticked_and_wait_for_apply() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var config = Assert.Single(model.Detail!.Configs);
        Assert.True(config.IsMany);
        Assert.Equal([true, true, false], config.Options.Select(o => o.IsPicked));
        Assert.Contains($"“{manager.State!.ActiveProfile.Name}”", model.Detail.ConfigHint);
        Assert.Contains(model.Detail.Files, f => f.Title.Contains("没有用的配置"));

        config.Options[2].ToggleCommand.Execute(null);
        config.Options[0].ToggleCommand.Execute(null);
        // What the player sees changes at once.
        Assert.Equal([false, true, true], config.Options.Select(o => o.IsPicked));
        await Headless.WaitFor(() => manager.Calls.Count(c => c == "ChooseConfig") == 2 && InUse(manager).Length == 2 && InUse(manager)[1].Contains("Tan"), "the switch");
        Assert.Same(config, Assert.Single(model.Detail!.Configs));
        Assert.Equal([false, true, true], config.Options.Select(o => o.IsPicked));
    });

    [Fact]
    public Task A_switch_that_fails_shows_what_is_really_in_use() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.Before = (call, _) => call == "ChooseConfig" ? Task.FromException(new ManagerException("mod 库里少了这个配置的文件")) : Task.CompletedTask;
        var config = model.Detail!.Configs[0];
        config.Options[2].ToggleCommand.Execute(null);
        await Headless.WaitFor(() => _shell.Errors.Count == 1 && !config.Options[2].IsPicked, "the switch");
        Assert.Equal("没有切换成功", _shell.Errors[0].Title);
        Assert.Equal([true, true, false], config.Options.Select(o => o.IsPicked));
    });

    [Fact]
    public Task Versions_that_exclude_each_other_are_one_box_in_the_window() => Headless.Run(async () =>
    {
        var manager = Manager(single: true);
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener()) { Width = 1280, Height = 800 };
        window.Show();
        await Headless.WaitFor(() => window.Model.Rows.Count > 0, "list");
        var model = window.Model;
        SelectHelmets(model);
        manager.Calls.Clear();
        await Headless.Settle();
        var panel = window.FindControl<StackPanel>("ConfigPanel")!;
        Assert.True(panel.IsEffectivelyVisible);
        var box = panel.GetVisualDescendants().OfType<ComboBox>().Single();
        Assert.True(box.IsEffectivelyVisible);
        Assert.DoesNotContain(panel.GetVisualDescendants().OfType<CheckBox>(), c => c.IsEffectivelyVisible);
        Assert.Equal("FAST Black", ((ConfigOptionViewModel)box.SelectedItem!).Title);
        Assert.Empty(manager.Calls);

        box.SelectedIndex = 2;
        await Headless.WaitFor(() => manager.Calls.Contains("ChooseConfig") && InUse(manager).SequenceEqual(["pakchunk99-FAST_Tan_P.pak"]), "the switch");

        // A mod without anything to switch has no such section.
        model.Selection.Clear();
        model.Selection.Select(0);
        await Headless.Settle();
        Assert.False(panel.IsEffectivelyVisible);
        window.Close();
    });
}
