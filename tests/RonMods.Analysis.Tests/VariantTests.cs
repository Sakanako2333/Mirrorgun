using RonMods.Contracts;
using static RonMods.Analysis.Tests.Support;

namespace RonMods.Analysis.Tests;

public class VariantTests
{
    [Fact]
    public void Same_pak_name_in_sibling_folders_is_one_exclusive_choice()
    {
        var analysis = Analyze(
            "Museum/README.txt",
            "Museum/Museum_WorldGen_155543.sav",
            "Museum/With Bomb/pakchunk99-Mod_Museum.pak",
            "Museum/Without Bomb/pakchunk99-Mod_Museum.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.ExactlyOne, group.Mode);
        Assert.Equal(["With Bomb", "Without Bomb"], group.Options.Select(o => o.Title));
        Assert.Single(group.Options, o => o.SelectedByDefault);
        Assert.True(analysis.Has(IssueCode.DuplicateTarget));

        Assert.Equal(["Museum/Museum_WorldGen_155543.sav", "Museum/With Bomb/pakchunk99-Mod_Museum.pak"], analysis.ResolveDefaults().InstalledSources());
        var other = Analyzer.Resolve(analysis, analysis.Pick("Without Bomb"));
        Assert.Equal(["Museum/Museum_WorldGen_155543.sav", "Museum/Without Bomb/pakchunk99-Mod_Museum.pak"], other.InstalledSources());
        Assert.False(other.Single(f => f.LibraryPath == "Museum/With Bomb/pakchunk99-Mod_Museum.pak").Selected);
    }

    [Fact]
    public void A_variant_folder_takes_all_its_files_along()
    {
        var analysis = Analyze(
            "Calm/ReadyOrNot/Content/Movies/ReadyOrNot_StartupMovie.mp4", "Calm/ReadyOrNot/Content/Paks/calm_P.pak",
            "Chaos/ReadyOrNot/Content/Movies/ReadyOrNot_StartupMovie.mp4", "Chaos/ReadyOrNot/Content/Paks/chaos_P.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(["Calm", "Chaos"], group.Options.Select(o => o.Title));
        var files = Analyzer.Resolve(analysis, analysis.Pick("Chaos"));
        Assert.Equal(["Chaos/ReadyOrNot/Content/Movies/ReadyOrNot_StartupMovie.mp4", "Chaos/ReadyOrNot/Content/Paks/chaos_P.pak"], files.InstalledSources());
    }

    [Fact]
    public void Independent_duplicates_are_asked_separately_and_shared_files_stay()
    {
        var analysis = Analyze(
            "P/Core/pakchunk9-LLP_Core_P.pak",
            "P/Breach/8/pakchunk9-LLP_Breach_P.pak", "P/Breach/12/pakchunk9-LLP_Breach_P.pak",
            "P/HE/8/pakchunk9-LLP_HE_P.pak", "P/HE/12/pakchunk9-LLP_HE_P.pak", "P/HE/20/pakchunk9-LLP_HE_P.pak");
        var exclusive = analysis.Variants.Where(v => v.Mode == SelectionMode.ExactlyOne).ToList();
        Assert.Equal(2, exclusive.Count);
        Assert.Contains(exclusive, g => g.Title.Contains("Breach") && g.Options.Select(o => o.Title).SequenceEqual(["8", "12"]));
        Assert.Contains(exclusive, g => g.Title.Contains("HE") && g.Options.Select(o => o.Title).SequenceEqual(["8", "12", "20"]));
        // The core pak is required: it is in no option at all.
        Assert.DoesNotContain(analysis.Variants.SelectMany(v => v.Options).SelectMany(o => o.SourcePaths), p => p.Contains("Core"));

        var files = analysis.ResolveDefaults();
        AssertNoSharedTarget(files);
        Assert.Equal(3, files.InstalledSources().Length);
    }

    [Theory]
    [InlineData("Vanilla/pakchunk99-M_P.pak", "Extra/pakchunk99-M_P.pak", "Extra")]
    [InlineData("Normal/UI.bank", "SlowedReverb/UI.bank", "Normal")]
    [InlineData("Slow/UI.bank", "Default/UI.bank", "Default")]
    public void Pre_selected_alternative_is_the_default_one_and_never_the_stock_copy(string first, string second, string expected)
    {
        var group = Assert.Single(Analyze(first, second).Variants);
        Assert.Equal(expected, group.Options.Single(o => o.SelectedByDefault).Title);
    }

    [Fact]
    public void Nested_alternative_folders_are_offered_as_combinations()
    {
        var analysis = Analyze(
            "Default Skin/No Quick/pakchunk99-Taser_P.pak", "Default Skin/With Quick/pakchunk99-Taser_P.pak",
            "No Quick/pakchunk99-Taser_P.pak", "With Quick/pakchunk99-Taser_P.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.ExactlyOne, group.Mode);
        Assert.Equal(["Default Skin / No Quick", "Default Skin / With Quick", "No Quick", "With Quick"], group.Options.Select(o => o.Title));
        foreach (var option in group.Options)
            Assert.Single(Analyzer.Resolve(analysis, analysis.Pick(option.Title)).InstalledSources());
    }

    [Fact]
    public void Author_note_choose_only_one_makes_the_paks_exclusive()
    {
        var analysis = Analyze("Taser/CHOOSE ONLY ONE", "Taser/pakchunk99-Taser10Rag_P.pak", "Taser/pakchunk99-Taser10_P.pak", "Taser/pakchunk99-Taser2_P.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal((SelectionMode.AnyNumber, true), (group.Mode, group.LooksExclusive));
        Assert.Equal(3, group.Options.Count);
        Assert.Single(analysis.ResolveDefaults().InstalledSources());
    }

    [Theory]
    [InlineData("pakchunk9999-Chemlight.pak", "pakchunk9999-Chemlight_50.pak", "pakchunk9999-Chemlight_100.pak")]
    [InlineData("pakchunk99999-AS_ChemlightsVanilla_100_P.pak", "pakchunk99999-AS_ChemlightsVanilla_10_P.pak", "pakchunk99999-AS_ChemlightsVanilla_200_P.pak")]
    [InlineData("Mod/pakchunkHIC-MoreSlots_25_P.pak", "Mod/pakchunkHIC-MoreSlots_35_P.pak")]
    [InlineData("pakchunk99-AI_Easy_P.pak", "pakchunk99-AI_Hard_P.pak")]
    [InlineData("pakchunk99-Thing_v1_P.pak", "pakchunk99-Thing_v2_P.pak")]
    [InlineData("pakchunkHIC-Bombies_Easy_MP_P.pak", "pakchunkHIC-Bombies_Easy_SP_P.pak", "pakchunkHIC-Bombies_Hard_MP_P.pak", "pakchunkHIC-Bombies_Hard_SP_P.pak")]
    public void Names_that_differ_by_strength_version_or_difficulty_are_exclusive(params string[] paths)
    {
        var analysis = Analyze(paths);
        var group = Assert.Single(analysis.Variants);
        Assert.Equal((SelectionMode.AnyNumber, true), (group.Mode, group.LooksExclusive));
        Assert.Equal(paths.Length, group.Options.Count);
        Assert.Single(group.Options, o => o.SelectedByDefault);
        Assert.All(group.Options, o => Assert.DoesNotContain("pakchunk", o.Title));
        Assert.Single(analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Strength_titles_are_short_and_the_plain_version_is_the_default()
    {
        var analysis = Analyze("pakchunk9999-Chemlight.pak", "pakchunk9999-Chemlight_50.pak", "pakchunk9999-Chemlight_100.pak");
        var group = analysis.Variants[0];
        Assert.Equal(["标准版", "50", "100"], group.Options.Select(o => o.Title));
        Assert.Equal("标准版", group.Options.Single(o => o.SelectedByDefault).Title);
    }

    [Fact]
    public void Same_strengths_in_every_colour_folder_give_two_questions()
    {
        var paths = new List<string>();
        foreach (var colour in new[] { "Blue", "Red", "Default" })
        {
            var tag = colour == "Default" ? "" : colour;
            paths.AddRange([$"{colour} Chemlight/pakchunk9-Chemlight{tag}.pak", $"{colour} Chemlight/pakchunk9-Chemlight{tag}_50.pak", $"{colour} Chemlight/pakchunk9-Chemlight{tag}_100.pak"]);
        }
        var analysis = Analyze([.. paths]);
        Assert.Equal(2, analysis.Variants.Count);
        Assert.All(analysis.Variants, g => Assert.Equal((SelectionMode.AnyNumber, true), (g.Mode, g.LooksExclusive)));
        Assert.Equal(["Blue", "Default", "Red"], analysis.Variants[0].Options.Select(o => o.Title));
        Assert.Equal(["标准版", "50", "100"], analysis.Variants[1].Options.Select(o => o.Title));

        Assert.Equal(["Default Chemlight/pakchunk9-Chemlight.pak"], analysis.ResolveDefaults().InstalledSources());
        Assert.Equal(["Red Chemlight/pakchunk9-ChemlightRed_100.pak"], Analyzer.Resolve(analysis, analysis.Pick("Red", "100")).InstalledSources());
    }

    [Theory]
    [InlineData("pakchunk99-BigMod_Main_P.pak", "pakchunk99-BigMod_Assets_P.pak")]
    [InlineData("pakchunk99-BigMod_Part1_P.pak", "pakchunk99-BigMod_Part2_P.pak", "pakchunk99-BigMod_Part3_P.pak")]
    [InlineData("Mod/pakchunk99-BigMod_P.pak", "Mod/pakchunk99-BigMod_Textures_P.pak")]
    [InlineData("pakchunk99-BigMod_1_P.pak", "pakchunk99-BigMod_2_P.pak")]
    [InlineData("BigMod Blueprints (Part 1).pak", "BigMod Assets (Part 2).pak")]
    public void Required_parts_stay_together_without_a_question(params string[] paths)
    {
        var analysis = Analyze(paths);
        Assert.Empty(analysis.Variants);
        Assert.Equal(paths.Length, analysis.ResolveDefaults().InstalledSources().Length);
    }

    [Fact]
    public void One_pak_per_weapon_is_a_free_choice_with_everything_ticked()
    {
        var weapons = new[] { "357Magnum", "509", "B92X", "FiveSeven", "G19", "M45A1", "USP45" };
        var analysis = Analyze(weapons.Select(w => $"pakchunk99-Mods_PistolsAsPrimaryWeapon_{w}_P.pak").ToArray());
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.AnyNumber, group.Mode);
        Assert.Equal(weapons.OrderBy(w => w, StringComparer.Ordinal), group.Options.Select(o => o.Title).OrderBy(t => t, StringComparer.Ordinal));
        Assert.All(group.Options, o => Assert.True(o.SelectedByDefault));
        Assert.Equal(7, analysis.ResolveDefaults().InstalledSources().Length);

        var two = Analyzer.Resolve(analysis, analysis.Pick("509", "G19"));
        Assert.Equal(2, two.InstalledSources().Length);
        var none = Analyzer.Resolve(analysis, ImportChoices.Defaults(analysis) with { SelectedOptions = new Dictionary<string, IReadOnlySet<string>> { [group.Id] = new HashSet<string>() } });
        Assert.Empty(none.InstalledSources());
    }

    [Fact]
    public void Unclear_small_set_is_asked_with_everything_ticked()
    {
        var analysis = Analyze("pakchunk99-TOC_HOTFIX.pak", "pakchunk99-TOC_Legacy2.pak", "pakchunk999-Something.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.AnyNumber, group.Mode);
        Assert.All(group.Options, o => Assert.True(o.SelectedByDefault));
    }

    [Theory]
    [InlineData("pakchunk9-AS_Armor_Extra_P.pak", "pakchunk9-AS_Armor_P.pak", "pakchunk9-AS_Armor_Vanilla_P.pak")]
    [InlineData("pakchunk9-AS_Ballistics.pak", "pakchunk9-AS_Ballistics_LessGore_P.pak", "pakchunk9-AS_Ballistics_P.pak")]
    [InlineData("pakchunk9-Thing.pak", "pakchunk9-Thing_P.pak")]
    [InlineData("pakchunkHIC-JWHighStun_P.pak", "pakchunkHIC-JWHigh_P.pak", "pakchunkHIC-JWMaxStun_P.pak", "pakchunkHIC-JWMax_P.pak")]
    [InlineData("pakchunkHIC-THuntHigh_P.pak", "pakchunkHIC-THuntMax_P.pak", "pakchunkHIC-TerroristHuntModerate_P.pak")]
    [InlineData("pakchunkHIC-RealDamageRebuff_P.pak", "pakchunkHIC-VanillaDamageRebuff_P.pak")]
    [InlineData("pakchunk9-VestRed_P.pak", "pakchunk9-VestBlue_P.pak", "pakchunk9-VestBlack_P.pak")]
    public void Flavours_of_one_pak_are_exclusive(params string[] paths)
    {
        var analysis = Analyze(paths);
        var group = Assert.Single(analysis.Variants);
        Assert.Equal((SelectionMode.AnyNumber, true), (group.Mode, group.LooksExclusive));
        Assert.Equal(paths.Length, group.Options.Count);
        Assert.Equal(paths.Length, group.Options.Select(o => o.Title).Distinct().Count());
        Assert.Single(analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Of_two_builds_with_the_same_name_the_P_one_is_pre_selected()
    {
        var analysis = Analyze("pakchunk9-AS_Ballistics.pak", "pakchunk9-AS_Ballistics_LessGore_P.pak", "pakchunk9-AS_Ballistics_P.pak");
        Assert.Equal(["pakchunk9-AS_Ballistics_P.pak"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void All_in_one_pak_starts_alone_and_the_user_is_warned()
    {
        var analysis = Analyze("pakchunk9-AS_RealismAI_P.pak", "pakchunk9-AS_RealismSwatAI_P.pak", "pakchunk9-AS_Realism_AIO_P.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.AnyNumber, group.Mode);
        Assert.Equal(["pakchunk9-AS_Realism_AIO_P.pak"], analysis.ResolveDefaults().InstalledSources());
        var issue = analysis.Issue(IssueCode.PossiblyExclusive);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Equal(3, issue.Paths.Count);
        // The two single pieces together are a valid choice.
        Assert.Equal(2, Analyzer.Resolve(analysis, analysis.Pick("AI", "SwatAI")).InstalledSources().Length);
    }

    [Fact]
    public void Colours_of_one_item_are_exclusive_and_the_other_item_is_just_installed()
    {
        var analysis = Analyze("pakchunk9-CrimsonPepperball_P.pak", "pakchunk9-DefaultPepperball_P.pak", "pakchunk9-GraphiteBlackPepperball_P.pak", "pakchunk9-Pepperspray_P.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal((SelectionMode.AnyNumber, true), (group.Mode, group.LooksExclusive));
        Assert.Equal(["Crimson", "Default", "GraphiteBlack"], group.Options.Select(o => o.Title));
        Assert.Equal("Default", group.Options.Single(o => o.SelectedByDefault).Title);
        Assert.Equal(["pakchunk9-DefaultPepperball_P.pak", "pakchunk9-Pepperspray_P.pak"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void A_kit_of_alternatives_in_many_folders_starts_with_one_pak_and_a_warning()
    {
        var analysis = Analyze(
            "Pack/Arcade/pakchunkHIC-JWHigh_P.pak", "Pack/Arcade/pakchunkHIC-JWMax_P.pak",
            "Pack/Realism/pakchunkHIC-Realism_P.pak",
            "Pack/Lore/pakchunkHIC-LoreRoleplay_P.pak",
            "Pack/Better Swat AI/pakchunkHIC-BetterSwatAI_Tactical_P.pak", "Pack/Better Swat AI/pakchunkHIC-BetterSwatAI_Terrorist Hunt_P.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.AnyNumber, group.Mode);
        Assert.Equal(6, group.Options.Count);
        Assert.Single(analysis.ResolveDefaults().InstalledSources());
        Assert.Equal(6, analysis.Issue(IssueCode.PossiblyExclusive).Paths.Count);
    }

    [Fact]
    public void One_pak_per_folder_stays_fully_ticked_without_a_warning()
    {
        var analysis = Analyze("Pack/AK/pakchunk9-AK_P.pak", "Pack/M4/pakchunk9-M4_P.pak", "Pack/Shotgun/pakchunk9-M870_P.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.AnyNumber, group.Mode);
        Assert.Equal(3, analysis.ResolveDefaults().InstalledSources().Length);
        Assert.False(analysis.Has(IssueCode.PossiblyExclusive));
    }

    [Fact]
    public void Folders_named_like_levels_are_exclusive()
    {
        var analysis = Analyze("AI/Easy/pakchunk9-AiA_P.pak", "AI/Hard/pakchunk9-AiB_P.pak", "AI/Insane/pakchunk9-AiC_P.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal((SelectionMode.AnyNumber, true), (group.Mode, group.LooksExclusive));
        Assert.Equal(["Easy", "Hard", "Insane"], group.Options.Select(o => o.Title));
    }

    [Fact]
    public void Optional_patch_with_two_versions_can_be_left_out_and_starts_that_way()
    {
        const string main = "Armory/[Main File] Armory/pakchunk99-Armory_P.pak";
        var analysis = Analyze(main,
            "Armory/[Optional] Vests Patch/ATAK Version/pakchunk9999-Patch_P.pak",
            "Armory/[Optional] Vests Patch/Standard Version/pakchunk9999-Patch_P.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.ExactlyOne, group.Mode);
        Assert.Equal(["ATAK Version", "Standard Version", "都不装"], group.Options.Select(o => o.Title));
        Assert.Empty(group.Options[2].SourcePaths);
        Assert.True(group.Options[2].SelectedByDefault);
        Assert.Equal([main], analysis.ResolveDefaults().InstalledSources());
        Assert.Equal(2, Analyzer.Resolve(analysis, analysis.Pick("ATAK Version")).InstalledSources().Length);
    }

    [Fact]
    public void Optional_folder_starts_unticked()
    {
        var analysis = Analyze("Main/pakchunk99-Gun_P.pak", "Optional/pakchunk99-GunSound_P.pak", "Optional - Skins/pakchunk99-GunSkin_P.pak");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.AnyNumber, group.Mode);
        Assert.Equal(2, group.Options.Count);
        Assert.All(group.Options, o => Assert.False(o.SelectedByDefault));
        Assert.Equal(["Main/pakchunk99-Gun_P.pak"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Paks_whose_names_differ_only_in_case_never_install_together()
    {
        var analysis = Analyze("A/Mod_P.pak", "A/mod_p.PAK");
        Assert.Single(analysis.Variants);
        Assert.Single(analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Titles_and_ids_are_unique_and_every_option_path_is_a_planned_file()
    {
        var analysis = Analyze(
            "P/Core/pakchunk9-LLP_Core_P.pak", "P/Breach/8/pakchunk9-LLP_Breach_P.pak", "P/Breach/12/pakchunk9-LLP_Breach_P.pak",
            "P/HE/8/pakchunk9-LLP_HE_P.pak", "P/HE/12/pakchunk9-LLP_HE_P.pak", "P/Extra/pakchunk9-LLP_Nuke_P.pak");
        Assert.Equal(analysis.Variants.Count, analysis.Variants.Select(v => v.Id).Distinct().Count());
        var known = analysis.Files.Select(f => f.SourcePath).ToHashSet();
        foreach (var group in analysis.Variants)
        {
            Assert.False(string.IsNullOrWhiteSpace(group.Title));
            Assert.Equal(group.Options.Count, group.Options.Select(o => o.Id).Distinct().Count());
            Assert.Equal(group.Options.Count, group.Options.Select(o => o.Title).Distinct().Count());
            Assert.All(group.Options, o => Assert.All(o.SourcePaths, p => Assert.Contains(p, known)));
        }
    }
}

public class ResolveTests
{
    private static PackageAnalysis Bomb() => Analyze("With Bomb/pakchunk99-M.pak", "Without Bomb/pakchunk99-M.pak", "readme.txt");

    [Fact]
    public void Missing_group_is_refused()
    {
        var analysis = Bomb();
        var choices = new ImportChoices("x", new Dictionary<string, IReadOnlySet<string>>(), new Dictionary<string, string>());
        Assert.Throws<ImportChoiceException>(() => Analyzer.Resolve(analysis, choices));
    }

    [Fact]
    public void Exclusive_group_needs_exactly_one()
    {
        var analysis = Bomb();
        var group = analysis.Variants[0];
        ImportChoices With(params string[] ids) => new("x", new Dictionary<string, IReadOnlySet<string>> { [group.Id] = ids.ToHashSet() }, new Dictionary<string, string>());
        Assert.Throws<ImportChoiceException>(() => Analyzer.Resolve(analysis, With()));
        Assert.Throws<ImportChoiceException>(() => Analyzer.Resolve(analysis, With(group.Options[0].Id, group.Options[1].Id)));
        Assert.Throws<ImportChoiceException>(() => Analyzer.Resolve(analysis, With("no-such-option")));
        Assert.Single(Analyzer.Resolve(analysis, With(group.Options[1].Id)).InstalledSources());
    }

    [Fact]
    public void Unknown_group_or_question_id_is_refused()
    {
        var analysis = Bomb();
        var defaults = ImportChoices.Defaults(analysis);
        var extraGroup = defaults.SelectedOptions.ToDictionary(p => p.Key, p => p.Value);
        extraGroup["ghost"] = new HashSet<string>();
        Assert.Throws<ImportChoiceException>(() => Analyzer.Resolve(analysis, defaults with { SelectedOptions = extraGroup }));
        Assert.Throws<ImportChoiceException>(() => Analyzer.Resolve(analysis, defaults with { VoiceFolders = new Dictionary<string, string> { ["ghost"] = "TOC" } }));
    }

    [Fact]
    public void Result_lists_every_file_once_with_kind_size_and_library_path()
    {
        var analysis = Bomb();
        var files = analysis.ResolveDefaults();
        Assert.Equal(analysis.Files.Select(f => f.SourcePath), files.Select(f => f.LibraryPath));
        var readme = files.Single(f => f.LibraryPath == "readme.txt");
        Assert.Equal(FileKind.Document, readme.Kind);
        Assert.Null(readme.Target);
        Assert.Equal(100, readme.Size);
        var skipped = files.Single(f => f.LibraryPath == "Without Bomb/pakchunk99-M.pak");
        Assert.False(skipped.Selected);
        Assert.NotNull(skipped.Target);
    }

    [Fact]
    public void Defaults_never_install_two_files_to_one_place()
    {
        var random = new Random(20261223);
        string[] folders = ["", "A/", "B/", "A/x/", "B/x/", "Optional/", "ReadyOrNot/Content/Paks/", "Backup/", "FMOD/Desktop/", "Movies/", "TOC/", "VO_MOD/TOC/"];
        string[] names = ["m_P.pak", "M_p.pak", "n.pak", "n_50.pak", "n_100.pak", "Weapons.bank", "ReadyOrNot_StartupMovie.mp4", "readyornot_startupmovie.mp4", "a.ogg", "X_WorldGen_1.sav", "sub_en.csv"];
        for (var round = 0; round < 400; round++)
        {
            var paths = Enumerable.Range(0, random.Next(2, 14)).Select(_ => folders[random.Next(folders.Length)] + names[random.Next(names.Length)]).Distinct().ToArray();
            var analysis = Analyze(paths);
            var choices = ImportChoices.Defaults(analysis);
            var voice = analysis.VoiceQuestions.ToDictionary(q => q.Id, q => "Custom" + q.Id);
            var files = Analyzer.Resolve(analysis, choices with { VoiceFolders = voice });
            AssertNoSharedTarget(files);

            // Any other valid answer must be just as safe.
            var other = analysis.Variants.ToDictionary(
                v => v.Id,
                v => (IReadOnlySet<string>)(v.Mode == SelectionMode.ExactlyOne
                    ? new HashSet<string> { v.Options[random.Next(v.Options.Count)].Id }
                    : v.Options.Where(_ => random.Next(2) == 0).Select(o => o.Id).ToHashSet()));
            AssertNoSharedTarget(Analyzer.Resolve(analysis, choices with { SelectedOptions = other, VoiceFolders = voice }));
        }
    }
}

public class MapCacheTests
{
    private static string[] Installed(PackageAnalysis analysis, params string[] titles) => Analyzer.Resolve(analysis, analysis.Pick(titles)).InstalledSources();

    [Theory]
    [InlineData("Easy/", "Easy/", "Hard/", "Hard/")]
    [InlineData("Harbor/Easy/Paks/", "Harbor/Easy/SaveGames/", "Harbor/Hard/Paks/", "Harbor/Hard/SaveGames/")]
    [InlineData("", "", "", "")]
    [InlineData("Easy/", "SaveGames/", "Hard/", "SaveGames/")]
    public void Each_map_version_brings_only_its_own_cache(string easyPaks, string easySaves, string hardPaks, string hardSaves)
    {
        string[] easy = [easyPaks + "pakchunk99-HarborEasy_P.pak", easySaves + "HarborEasy_WorldGen_155543.sav"];
        string[] hard = [hardPaks + "pakchunk99-HarborHard_P.pak", hardSaves + "HarborHard_WorldGen_155543.sav"];
        var analysis = Analyze([.. easy, .. hard]);
        Assert.Equal(["Easy", "Hard"], Assert.Single(analysis.Variants).Options.Select(o => o.Title));
        Assert.Equal(easy.Order(StringComparer.Ordinal), Installed(analysis, "Easy"));
        Assert.Equal(hard.Order(StringComparer.Ordinal), Installed(analysis, "Hard"));
    }

    [Fact]
    public void Cache_above_the_versions_belongs_to_all_of_them()
    {
        var analysis = Analyze("Easy/HarborEasy.pak", "Hard/HarborHard.pak", "Harbor_WorldGen_155543.sav");
        Assert.Equal(["Harbor_WorldGen_155543.sav", "Hard/HarborHard.pak"], Installed(analysis, "Hard"));
    }

    [Fact]
    public void Two_questions_about_one_map_share_its_cache()
    {
        var analysis = Analyze("Day/Harbor_50.pak", "Day/Harbor_100.pak", "Day/HarborDay_WorldGen_1.sav", "Night/HarborN_50.pak", "Night/HarborN_100.pak", "Night/HarborNight_WorldGen_1.sav");
        Assert.Equal(2, analysis.Variants.Count);
        Assert.Equal(["Night/HarborN_100.pak", "Night/HarborNight_WorldGen_1.sav"], Installed(analysis, "Night", "100"));
        Assert.Equal(["Day/HarborDay_WorldGen_1.sav", "Day/Harbor_50.pak"], Installed(analysis, "Day", "50"));
    }

    [Fact]
    public void Cache_of_a_map_that_is_not_ticked_stays_out()
    {
        var analysis = Analyze("Harbor/Harbor.pak", "Harbor/Harbor_WorldGen_1.sav", "Museum/Museum.pak", "Museum/Museum_WorldGen_1.sav");
        Assert.Equal(SelectionMode.AnyNumber, Assert.Single(analysis.Variants).Mode);
        Assert.Equal(4, analysis.ResolveDefaults().InstalledSources().Length);
        Assert.Equal(["Museum/Museum.pak", "Museum/Museum_WorldGen_1.sav"], Installed(analysis, "Museum"));
    }

    [Fact]
    public void Cache_of_a_pak_that_is_always_installed_does_not_follow_an_optional_one()
    {
        var analysis = Analyze("Core/Harbor.pak", "Core/Harbor_WorldGen_1.sav", "Optional/Fog.pak");
        Assert.Equal(["Core/Harbor.pak", "Core/Harbor_WorldGen_1.sav"], analysis.ResolveDefaults().InstalledSources());
    }

    [Theory]
    [InlineData("Char/a_114_P.pak", "VoiceCN/b_126_P.pak", "VoiceJP/c_121_P.pak")]
    [InlineData("Char/a_114_P.pak", "VoiceCN/same_120_P.pak", "VoiceJP/same_120_P.pak")]
    [InlineData("Char/a_114_P.pak", "Mod_Voice_CN_V10/K/b_P.pak", "Mod_Voice_JP_V10/K/c_P.pak")]
    [InlineData("a_114_P.pak", "pakchunk99-VoiceCN_126_P.pak", "pakchunk99-VoiceJP_121_P.pak")]
    [InlineData("a_114_P.pak", "Voice/Chinese/b_P.pak", "Voice/Japanese/c_P.pak")]
    [InlineData("a_114_P.pak", "中文语音/b_P.pak", "日文语音/c_P.pak")]
    public void Languages_are_one_choice_and_the_rest_is_installed(string rest, string chinese, string japanese)
    {
        var analysis = Analyze(rest, chinese, japanese);
        var group = Assert.Single(analysis.Variants, v => v.Options.Any(o => o.Language is not null));
        Assert.Equal(SelectionMode.ExactlyOne, group.Mode);
        Assert.Equal(["zh", "ja", null], group.Options.Select(o => o.Language));
        Assert.Equal(new[] { rest, chinese }.Order(StringComparer.Ordinal), analysis.ResolveDefaults().InstalledSources());
        Assert.Equal(new[] { rest, japanese }.Order(StringComparer.Ordinal), Analyzer.Resolve(analysis, analysis.Pick(group.Options[1].Title)).InstalledSources());
        Assert.Equal([rest], Analyzer.Resolve(analysis, analysis.Pick(group.Options[2].Title)).InstalledSources());
    }

    [Theory]
    // Only one language, languages of different things, both in one name, and character folders that can be used side by side.
    [InlineData("VoiceCN/a_P.pak", "Char/b_P.pak")]
    [InlineData("VoiceCN/a_P.pak", "MenuJP/b_P.pak")]
    [InlineData("CN_to_EN/a_P.pak", "CN_to_JP/b_P.pak")]
    [InlineData("VO_MOD/Judge_CN/arrest_001.ogg", "VO_MOD/Judge_JP/arrest_001.ogg")]
    public void Other_names_with_a_language_are_no_choice_of_languages(params string[] paths) =>
        Assert.DoesNotContain(Analyze(paths).Variants, v => v.Options.Any(o => o.Language is not null));
}
