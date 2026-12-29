using RonMods.Contracts;
using static RonMods.Analysis.Tests.Support;

namespace RonMods.Analysis.Tests;

/// <summary>An .ini is installed only when its archive names the whole place, ReadyOrNot/Config.</summary>
public class GameConfigTests
{
    private const string Root = "ReadyOrNot/Config/";

    [Theory]
    [InlineData("ReadyOrNot/Config/AILevelData.ini", "AILevelData.ini")]
    [InlineData("ReadyOrNot/Config/Difficulties/HardDifficulty.ini", "Difficulties/HardDifficulty.ini")]
    [InlineData("SWATUnleashedMod099/files/payload/core/ReadyOrNot/Config/Difficulties/X.ini", "Difficulties/X.ini")]
    [InlineData("Ready Or Not/readyornot/CONFIG/a.INI", "a.INI")]
    [InlineData("Navy SEAL AI/Config/Difficulties/HardDifficulty.ini", "Difficulties/HardDifficulty.ini")]
    public void With_its_place_it_is_installed_there(string path, string target)
    {
        var analysis = Analyze(path, "readme.txt");
        Assert.Equal((FileKind.GameConfig, "Game:" + Root + target), (analysis.File(path).Kind, analysis.TargetOf(path)));
        Assert.Equal([path], analysis.ResolveDefaults().InstalledSources());
        Assert.False(analysis.Has(IssueCode.ContainsConfig) || analysis.Has(IssueCode.NothingInstallable));
    }

    [Theory]
    [InlineData("AILevelData.ini")]
    [InlineData("Navy SEAL AI/Config/HardDifficulty.ini")]
    [InlineData("Difficulties/HardDifficulty.ini")]
    [InlineData("ReadyOrNot/Saved/Config/Windows/Engine.ini")]
    [InlineData("Saved/Config/Windows/GameUserSettings.ini")]
    [InlineData("ReadyOrNot/Mods/Config/a.ini")]
    public void Without_it_it_stays_out_as_before(string path)
    {
        var analysis = Analyze(path, "a_P.pak");
        Assert.Equal((FileKind.Config, null), (analysis.File(path).Kind, analysis.File(path).Target));
        Assert.Equal([path], analysis.Issue(IssueCode.ContainsConfig).Paths);
    }

    [Fact]
    public void Only_ini_files_and_none_from_a_copy_of_the_whole_game()
    {
        Assert.Equal([Root + "a.ini"], Analyze(Root + "a.ini", Root + "a.txt", Root + "b.json", Root + "c.uasset").ResolveDefaults().InstalledSources());
        var whole = Analyze("ReadyOrNot/Binaries/Win64/ReadyOrNotSteam-Win64-Shipping.exe", Root + "a.ini", "a_P.pak");
        Assert.Equal(["a_P.pak"], whole.ResolveDefaults().InstalledSources());
        // The player is asked, and nothing in it is code.
        Assert.True(whole.AsMod() is { AsksFirst: true, PlacesFilesOfTheGame: true });
        Assert.Equal([$"Game:{Root}a.ini"], whole.AsMod().WithDlls(true).InstallFiles.Where(f => f.Kind == FileKind.GameConfig).Select(f => f.Target!.ToString()));
        Assert.False(whole.AsMod().WithDlls(true).HasGameDll);
        // The untouched one that the author put beside it.
        Assert.Equal(["New/" + Root + "a.ini"], Analyze("New/" + Root + "a.ini", "Original/" + Root + "a.ini").ResolveDefaults().InstalledSources());
        Assert.Equal(["New/" + Root + "a.ini"], Analyze("New/" + Root + "a.ini", "Backup/" + Root + "a.ini").ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Several_levels_for_one_place_are_a_choice_and_an_optional_one_starts_off()
    {
        var levels = Analyze("Easy/" + Root + "Difficulties/Hard.ini", "Brutal/" + Root + "Difficulties/Hard.ini");
        Assert.Equal((SelectionMode.ExactlyOne, 2), (Assert.Single(levels.Variants).Mode, levels.Variants[0].Options.Count));
        // It can be switched later; what the player changes stays with its version.
        Assert.Single(ModChoices.Plan(levels, ImportChoices.Defaults(levels)).Groups);

        var optional = Analyze("a_P.pak", "Optional/" + Root + "Difficulties/Hard.ini");
        Assert.Equal(["a_P.pak"], optional.ResolveDefaults().InstalledSources());
        Assert.Equal(2, Analyzer.Resolve(optional, optional.Pick(optional.Variants[0].Options[0].Title)).InstalledSources().Length);
        // A folder of that name inside the game's own is none of the author.
        Assert.Empty(Analyze("a_P.pak", Root + "Extras/Hard.ini").Variants);
    }

    [Fact]
    public void A_project_for_maps_is_installed_but_never_without_asking()
    {
        var project = Analyze("Map/ReadyOrNot.uproject", "Map/" + Root + "DefaultEngine.ini", "Map/Content/a.uasset");
        Assert.Equal(["Map/" + Root + "DefaultEngine.ini"], project.ResolveDefaults().InstalledSources());
        Assert.Contains("工程文件", project.Issue(IssueCode.ContainsConfig).Message);
        Assert.True(project.AsMod() is { IsMapProject: true, AsksFirst: true });
        Assert.False(Analyze(Root + "AILevelData.ini").AsMod().AsksFirst);
    }

    [Fact]
    public void A_script_beside_it_does_not_take_it()
    {
        var analysis = Analyze("ReadyOrNot/Binaries/Win64/ue4ss/Mods/Foo/Scripts/main.lua", Root + "FooSettings.ini");
        Assert.Equal(FileKind.GameConfig, analysis.File(Root + "FooSettings.ini").Kind);
    }
}
