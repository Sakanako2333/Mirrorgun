using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App.Tests;

/// <summary>Voices without a character in the panel of their mod: chosen, changed, typed, and taken back.</summary>
public class VoiceConfigTests
{
    private const string Mod = "Ops-Core";
    private readonly FakeShell _shell = new();

    /// <summary>Puts such voices into the mod with the parts. One group goes with the part that is not in use.</summary>
    internal static ManagerState WithVoices(ManagerState state) => state with
    {
        Mods = [.. state.Mods.Select(r => r.Mod.Choices.Count == 0 ? r : r with { Mod = Add(r.Mod) })],
    };

    private static readonly VoiceGroup[] Groups =
        [new("v1", "SWAT4 TOC Voice", ["SWAT4 TOC Voice/arrest_001.ogg", "SWAT4 TOC Voice/arrest_002.ogg"], ["TOC", "SWATJudge"], null), new("v2", "Backup/Old", ["Backup/Old/line.ogg"], [], null)];

    private static ModPackage Add(ModPackage mod)
    {
        var choice = mod.Choices[0];
        return mod with
        {
            Voices = Groups,
            Choices = [choice with { Options = [.. choice.Options.Select(o => o.Picked ? o : o with { Files = [.. o.Files, "Backup/Old/line.ogg"] })] }],
            Files = [.. mod.Files, .. Groups.SelectMany(g => g.Files).Select(f => new ModFile(f, FileKind.VoiceOver, null, 52_000, false) { Kept = true })],
        };
    }

    /// <summary>The demo knows nothing of these voices, so the answers are put on top of what it says.</summary>
    private static HookedManager Manager()
    {
        var picks = new Dictionary<string, IReadOnlySet<string>>();
        var manager = new HookedManager();
        manager.Adjust = state => WithVoices(state) is var with ? with with { Mods = [.. with.Mods.Select(r => r with { Mod = r.Mod.With(picks) })] } : state;
        manager.Choosing = (id, picked) => { if (id.StartsWith('v')) picks[id] = picked.ToHashSet(); };
        return manager;
    }

    private static void Select(MainViewModel model) => model.Selection.Select(model.Rows.IndexOf(model.Rows.First(r => r.Name.Contains(Mod))));

    private static string[] Places(HookedManager manager) => [.. manager.State!.Mods.First(m => m.Mod.Name.Contains(Mod)).Mod.InstallFiles.Where(f => f.Kind == FileKind.VoiceOver).Select(f => f.Target!.RelativePath[(GameFolders.VoiceMod.Length + 1)..])];

    [Fact]
    public Task A_character_is_chosen_changed_and_taken_back() => Headless.Run(async () =>
    {
        var manager = Manager();
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        Select(model);
        var detail = model.Detail!;
        Assert.True(detail.HasConfigs);
        Assert.Contains(manager.State!.ActiveProfile.Name, detail.ConfigHint);
        var voice = detail.Voices[0];
        Assert.Equal(["不装", "TOC", "SWATJudge"], voice.Choices);
        Assert.Equal("不装", voice.Text);
        Assert.True(voice.Question.IsOpen);
        Assert.Contains(detail.Files, f => f.Title == "2 个语音文件没有选角色" && !f.Installed);
        // The part with these is not in use, so there is nothing to answer.
        Assert.False(detail.Voices[1].Question.IsApplicable);

        voice.Text = "TOC";
        Assert.Empty(Places(manager));
        await voice.CommitAsync();
        await Headless.WaitFor(() => Places(manager).Length == 2, "the character");
        Assert.Equal("TOC/arrest_001.ogg", Places(manager)[0]);
        Assert.DoesNotContain(model.Detail!.Files, f => f.Title.Contains("没有选角色"));

        // A name that is not on the list, and one that no folder can have.
        voice = model.Detail.Voices[0];
        voice.Text = "SWAT:Eli";
        await voice.CommitAsync();
        Assert.True(voice.Question.HasVisibleError);
        Assert.Equal("TOC/arrest_001.ogg", Places(manager)[0]);
        voice.Text = " swatjudge ";
        await voice.CommitAsync();
        await Headless.WaitFor(() => Places(manager)[0].StartsWith("SWATJudge/", StringComparison.Ordinal), "the other one");
        foreach (var none in new[] { "不装", "" })
        {
            voice.Text = none;
            await voice.CommitAsync();
            await Headless.WaitFor(() => Places(manager).Length == 0, "nothing");
            voice.Text = "TOC";
            await voice.CommitAsync();
            await Headless.WaitFor(() => Places(manager).Length == 2, "again");
        }
    });

    [Fact]
    public Task What_is_being_typed_outlives_a_new_state() => Headless.Run(async () =>
    {
        var manager = Manager();
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        Select(model);
        var voice = model.Detail!.Voices[0];
        voice.Text = "SWATKi";
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Same(voice, model.Detail!.Voices[0]);
        Assert.Equal("SWATKi", voice.Text);
        Assert.Empty(Places(manager));
    });

    [Fact]
    public Task The_box_takes_an_answer_from_its_list_and_from_the_keyboard() => Headless.Run(async () =>
    {
        var manager = Manager();
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener()) { Width = 1440, Height = 900 };
        window.Show();
        await Headless.WaitFor(() => window.Model.Rows.Count > 0, "the list");
        Select(window.Model);
        await Headless.Settle();
        var box = window.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "VoicePanel").GetVisualDescendants().OfType<ComboBox>().First();
        Assert.Equal("不装", box.Text);

        box.IsDropDownOpen = true;
        await Headless.Settle();
        box.SelectedIndex = 1;
        await Headless.Settle();
        Assert.Empty(Places(manager));
        box.IsDropDownOpen = false;
        await Headless.WaitFor(() => Places(manager).Length == 2, "the one from the list");
        Assert.StartsWith("TOC/", Places(manager)[0]);

        box.Text = "Somebody New";
        await Headless.Settle();
        Assert.StartsWith("TOC/", Places(manager)[0]);
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await Headless.WaitFor(() => Places(manager)[0].StartsWith("Somebody New/", StringComparison.Ordinal), "the one that was typed");
        window.Close();
    });
}
