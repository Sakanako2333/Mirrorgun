using RonMods.Contracts;
using static RonMods.Analysis.Tests.Support;

namespace RonMods.Analysis.Tests;

/// <summary>By their names the files look like versions of one thing. That is a guess: one is ticked, and the player may tick more.</summary>
public class GuessedVersionTests
{
    private static ImportChoices All(PackageAnalysis analysis) => ImportChoices.Defaults(analysis) with { SelectedOptions = analysis.Variants.ToDictionary(v => v.Id, v => (IReadOnlySet<string>)v.Options.Select(o => o.Id).ToHashSet()) };

    /// <summary>One for each way of guessing: 9442 (numbers), colours, folders, a note, a shared word, combinations.</summary>
    [Theory]
    [InlineData("pakchunk99-Mods_GFL2Char_P.pak", "pakchunk99-Mods_GFL2Char_10_P.pak", "pakchunk99-Mods_GFL2Char_20_P.pak")]
    [InlineData("pakchunk99-Mods_Helmet_Red_P.pak", "pakchunk99-Mods_Helmet_Black_P.pak")]
    [InlineData("Easy/pakchunk99-Mods_AiE_P.pak", "Hard/pakchunk99-Mods_AiH_P.pak")]
    [InlineData("CHOOSE ONE.txt", "pakchunk99-Mods_Cat_P.pak", "pakchunk99-Mods_Dog_P.pak")]
    [InlineData("pakchunk99-Mods_CrimsonPepperball_P.pak", "pakchunk99-Mods_DefaultPepperball_P.pak", "pakchunk99-Mods_PepperSpray_P.pak")]
    [InlineData("pakchunk99-Mods_AI_High_P.pak", "pakchunk99-Mods_AI_HighStun_P.pak", "pakchunk99-Mods_AI_Max_P.pak", "pakchunk99-Mods_AI_MaxStun_P.pak")]
    public void More_than_one_can_be_ticked(params string[] files)
    {
        var analysis = Analyze(files);
        var group = Assert.Single(analysis.Variants, v => v.LooksExclusive);
        Assert.Equal(SelectionMode.AnyNumber, group.Mode);
        Assert.Single(group.Options, o => o.SelectedByDefault);
        Assert.Equal(files.Where(f => f.EndsWith(".pak", StringComparison.Ordinal)).Order(StringComparer.Ordinal), Analyzer.Resolve(analysis, All(analysis)).InstalledSources().Order(StringComparer.Ordinal));
    }

    /// <summary>6323: a colour and a strength. Two of each are four paks.</summary>
    [Fact]
    public void Two_questions_about_the_same_paks_combine()
    {
        var analysis = Analyze([.. from colour in new[] { "Red", "Blue" } from strength in new[] { "50", "100" } select $"{colour}/pakchunk99-Mods_Light{colour}_{strength}_P.pak"]);
        Assert.Equal(2, analysis.Variants.Count);
        Assert.All(analysis.Variants, v => Assert.True(v is { Mode: SelectionMode.AnyNumber, LooksExclusive: true }));
        Assert.Single(analysis.ResolveDefaults().InstalledSources());
        Assert.Equal(4, Analyzer.Resolve(analysis, All(analysis)).InstalledSources().Length);
    }

    /// <summary>One place in the game holds one file, and one language is spoken at a time.</summary>
    [Theory]
    [InlineData("Red/pakchunk99-Mods_Helmet_P.pak", "Black/pakchunk99-Mods_Helmet_P.pak")]
    [InlineData("VoiceCN/pakchunk99-Mods_VoiceCN_P.pak", "VoiceJP/pakchunk99-Mods_VoiceJP_P.pak")]
    public void What_really_excludes_each_other_stays_a_choice_of_one(params string[] files)
    {
        var group = Assert.Single(Analyze(files).Variants);
        Assert.Equal((SelectionMode.ExactlyOne, false), (group.Mode, group.LooksExclusive));
    }

    [Theory]
    [InlineData("AK 47-9001-1-0-1797480690.zip", "AK", "AK 47")]
    [InlineData("Fast Run V6.zip", "Fast Run", "Fast Run V6")]
    [InlineData("Fast Run_1.2.zip", "Fast Run", "Fast Run_1 2")]
    [InlineData("Fast Run.zip", "Fast Run", null)]
    public void The_name_of_a_script_folder_is_known_in_full(string archive, string folder, string? full)
    {
        var analysis = AnalyzeNamed(archive, "Scripts/main.lua", "enabled.txt");
        Assert.Equal((folder, full), (analysis.NamedScriptFolder, analysis.NamedScriptFolderInFull));
    }

    [Fact]
    public void Scripts_that_come_with_UE4SS_are_marked_wherever_they_lie()
    {
        var analysis = Analyze("ue4ss/Mods/Foo/Scripts/main.lua", "ue4ss/Mods/Keybinds/Scripts/main.lua", "ue4ss/Mods/shared/UEHelpers/UEHelpers.lua", "ue4ss/Mods/shared/Types.lua", "ue4ss/Mods/shared/Own/own.lua", "ue4ss/Mods/Keybinds/enabled.txt");
        Assert.Equal(["Keybinds/Scripts/main.lua", "shared/UEHelpers/UEHelpers.lua"], analysis.Files.Select(f => f.BundledScript).OfType<string>().Order(StringComparer.Ordinal));
        Assert.DoesNotContain(analysis.ResolveDefaults().InstalledSources(), p => p.Contains("Keybinds", StringComparison.Ordinal) || p.Contains("UEHelpers", StringComparison.Ordinal));
        Assert.True(BundledScripts.IsOfficial("keybinds/scripts/MAIN.lua", 4190, 0x7c3717dd));
        Assert.False(BundledScripts.IsOfficial("Keybinds/Scripts/main.lua", 4190, 1));
        Assert.Equal(0xCBF43926u, BundledScripts.Crc32("123456789"u8));
    }
}
