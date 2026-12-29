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

    /// <summary>The same parts when they only look like versions.</summary>
    internal static ManagerState Guessed(ManagerState state) => state with
    {
        Mods = [.. state.Mods.Select(r => r.Mod.Choices.Count == 0 ? r : r with { Mod = r.Mod with
        {
            Choices = [r.Mod.Choices[0] with { Title = "选择版本", LooksExclusive = true }],
            Files = [.. r.Mod.Files, new ModFile("ue4ss/Mods/Keybinds/Scripts/main.lua", FileKind.Ue4ssCore, null, 4200, false) { BundledScript = BundledScriptState.Changed }],
        } })],
    };

    [Fact]
    public Task What_only_looks_like_versions_has_a_remark_and_any_number_of_ticks() => Headless.Run(async () =>
    {
        var manager = new HookedManager { Adjust = Guessed };
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        SelectHelmets(model);
        var config = Assert.Single(model.Detail!.Configs);
        Assert.True(config is { IsMany: true, HasNote: true });
        Assert.Contains("作者可能要求只选一个", config.Note);
        config.Options[2].ToggleCommand.Execute(null);
        await Headless.WaitFor(() => InUse(manager).Length == 3, "all three");

        // Said in the details too: a changed script of UE4SS stays out, and why.
        var script = Assert.Single(model.Detail!.Files, f => f.Title.Contains("UE4SS 自带的脚本没有安装", StringComparison.Ordinal));
        Assert.Contains("Keybinds/Scripts/main.lua", script.Destination);
        Assert.Contains("所有脚本 Mod 共用", script.Destination);
        Assert.False(script.Installed);
        Assert.DoesNotContain(model.Detail.Files, f => f.Title == "自带的 UE4SS");
    });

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

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public Task A_part_with_a_dll_is_only_ticked_when_its_source_is_trusted(bool confirmed, bool ticked) => Headless.Run(async () =>
    {
        // The part that is off has a dll, and nobody was asked about it on import.
        var manager = Manager(single: false);
        manager.Adjust = state => state with { Mods = [.. state.Mods.Select(r => r.Mod.Choices is not [var choice] ? r : r with { Mod = r.Mod with
        {
            Source = r.Mod.Source with { Untrusted = manager.Calls.All(c => c != "Trust 1") },
            Files = [.. r.Mod.Files.Select(f => choice.Options[2].Files.Contains(f.LibraryPath) ? f with { Kind = FileKind.GameDll, Target = InstallTarget.Create(TargetRoot.Game, GameFolders.Binaries + "/version.dll") } : f)],
        } })] };
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        manager.Calls.Clear();
        SelectHelmets(model);
        (_shell.Confirm, _shell.Ticked) = (confirmed, ticked);
        var config = Assert.Single(model.Detail!.Configs);
        var title = config.Options[2].Title;

        config.Options[2].ToggleCommand.Execute(null);
        await Headless.WaitFor(() => _shell.Confirms.Count == 1 && (ticked ? manager.Calls.Contains("ChooseConfig") : !config.Options[2].IsPicked), "the question");
        Assert.Contains(title, _shell.Confirms[0]);
        if (!ticked)
        {
            Assert.Equal([true, true, false], config.Options.Select(o => o.IsPicked));
            Assert.Empty(manager.Calls);
            Assert.Equal(confirmed, model.ResultText?.Contains("没有勾选信任") == true);
            // The boxes go on working.
            config.Options[0].ToggleCommand.Execute(null);
            await Headless.WaitFor(() => manager.Calls.Contains("ChooseConfig"), "the switch without a dll");
            Assert.Single(_shell.Confirms);
            return;
        }
        Assert.Equal(["Trust 1", "ChooseConfig"], manager.Calls);
        await Headless.WaitFor(() => InUse(manager).Length == 3, "the switch");
        Assert.Equal([true, true, true], config.Options.Select(o => o.IsPicked));
        config.Options[2].ToggleCommand.Execute(null);
        config.Options[2].ToggleCommand.Execute(null);
        await Headless.WaitFor(() => manager.Calls.Count(c => c == "ChooseConfig") == 3, "both clicks");
        Assert.Single(_shell.Confirms);
    });

    [Fact]
    public Task A_switch_that_fails_shows_what_is_really_in_use() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.Before = (call, _) => call == "ChooseConfig" ? Task.FromException(new ManagerException("Mod 库里少了这个配置的文件")) : Task.CompletedTask;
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

    /// <summary>A project for maps whose settings were left out on import: nobody was asked about them then.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Settings_of_a_map_project_are_asked_about_when_they_are_ticked(bool agreed) => Headless.Run(async () =>
    {
        const string ini = "Optional/ReadyOrNot/Config/DefaultGame.ini";
        var shell = new FakeShell { Confirm = agreed };
        var manager = new HookedManager
        {
            Adjust = state => state with
            {
                Mods = [.. state.Mods.Select(r => r.Mod.Choices.Count == 0 ? r : r with { Mod = r.Mod with
                {
                    Choices = [r.Mod.Choices[0] with { Options = [.. r.Mod.Choices[0].Options.Select(o => o.Picked ? o : o with { Files = [ini] })] }],
                    Files = [.. r.Mod.Files, new ModFile("Map.uproject", FileKind.Unknown, null, 10, false), new ModFile(ini, FileKind.GameConfig, InstallTarget.Create(TargetRoot.Game, "ReadyOrNot/Config/DefaultGame.ini"), 10, false) { Kept = true }],
                } })],
            },
        };
        var model = new MainViewModel(manager, shell, isDirectory: _ => false);
        await model.StartAsync();
        var row = model.Rows.First(r => r.Row.Mod.Choices.Count > 0);
        Assert.False(row.Row.Mod.AsksFirst);
        model.SelectOnly(row);
        await Headless.Settle();
        manager.Calls.Clear();
        model.Detail!.Configs[0].Options.Last().ToggleCommand.Execute(null);
        await Headless.WaitFor(() => shell.Confirms.Count > 0, "the question");
        await Headless.Settle();
        Assert.Contains("做地图用的工程文件", Assert.Single(shell.Confirms));
        // Enter does not agree.
        Assert.True(shell.EnterCancels);
        if (agreed) await Headless.WaitFor(() => manager.Calls.Any(c => c.StartsWith("Settle", StringComparison.Ordinal)), "the answer");
        Assert.Equal(agreed, manager.Calls.Contains("ChooseConfig"));
    });
}
