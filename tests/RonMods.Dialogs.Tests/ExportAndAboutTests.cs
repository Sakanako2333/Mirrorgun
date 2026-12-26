using RonMods.Contracts;
using RonMods.Dialogs.About;
using RonMods.Dialogs.Export;

namespace RonMods.Dialogs.Tests;

public class ExportAndAboutTests
{
    internal static readonly ModExportPlan Plain = new("M110-9443-1-1-1797480690.zip", 130_000_000, [], null, false, false, false, false);
    internal static readonly ModExportPlan Everything = Plain with { Languages = ["zh", "ja"], IsPatch = true, NeedsUe4ss = true, NeedsRonbank = true, LeftOutOnImport = true };

    internal static ModPackage Scripted() => Samples.Mod("M110") with
    {
        Notes = "配消音器用",
        Files = [new ModFile("ue4ss/Mods/M110/Scripts/main.lua", FileKind.Ue4ssMod, SamplesUe4ss.Script("ue4ss/Mods/M110/Scripts/main.lua").Target, 4096, true)],
    };

    internal static AboutInfo Info(bool updates = true) =>
        new("0.7.0", new Uri("https://github.com/Sakanako2333/Mirrorgun/releases"), new Uri("https://github.com/Sakanako2333/Mirrorgun"), updates);

    private static ModExportDecision? Press(ModExportViewModel model)
    {
        ModExportDecision? decision = null;
        model.CloseRequested += d => decision = d;
        Assert.True(model.ConfirmCommand.CanExecute(null));
        model.ConfirmCommand.Execute(null);
        return decision;
    }

    [Fact]
    public void Only_what_applies_is_said()
    {
        var plain = new ModExportViewModel(Samples.Mod("M110"), Plain);
        Assert.False(plain.HasLanguages || plain.HasLeftOut || plain.HasNeeds);
        Assert.Equal(new ModExportDecision(null), Press(plain));

        var all = new ModExportViewModel(Scripted(), Everything);
        Assert.Equal(3, all.LeftOut.Count);
        Assert.Collection(all.Needs, n => Assert.Contains("补丁", n), n => Assert.StartsWith("UE4SS", n), n => Assert.StartsWith("ronbank", n));
    }

    [Fact]
    public void The_language_in_use_is_chosen_and_an_unknown_one_has_to_be()
    {
        var known = new ModExportViewModel(Samples.Mod("x"), Plain with { Languages = ["zh", "ja"], CurrentLanguage = "ja" });
        Assert.Equal("日文（正在用）", known.Language!.Name);
        Assert.Equal("ja", Press(known)!.Language);

        var open = new ModExportViewModel(Samples.Mod("x"), Plain with { Languages = ["zh", "ja"] });
        Assert.True(open.HasLanguages);
        Assert.False(open.ConfirmCommand.CanExecute(null));
        open.Language = open.Languages[0];
        Assert.Equal("zh", Press(open)!.Language);
    }

    [Fact]
    public void A_single_language_is_passed_on_without_a_question()
    {
        foreach (var current in new[] { "zh", null })
        {
            var model = new ModExportViewModel(Samples.Mod("x"), Plain with { Languages = ["zh"], CurrentLanguage = current });
            Assert.False(model.HasLanguages);
            Assert.Equal("zh", Press(model)!.Language);
        }
    }

    [Fact]
    public async Task About_opens_the_release_page_and_says_when_it_could_not()
    {
        var opened = new List<Uri>();
        var works = false;
        var model = new AboutViewModel(Info(), page => { opened.Add(page); return Task.FromResult(works); });
        Assert.Empty(opened);
        await model.OpenReleasesCommand.ExecuteAsync(null);
        Assert.Equal(Info().ReleasePage, Assert.Single(opened));
        Assert.True(model.HasProblem);
        works = true;
        await model.OpenReleasesCommand.ExecuteAsync(null);
        Assert.False(model.HasProblem);

        bool? check = null;
        model.CloseRequested += c => check = c;
        model.CheckUpdatesCommand.Execute(null);
        Assert.True(check);
        model.CloseCommand.Execute(null);
        Assert.False(check);
    }
}
