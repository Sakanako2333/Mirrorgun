using RonMods.Contracts;
using static RonMods.Analysis.Tests.Support;

namespace RonMods.Analysis.Tests;

public class PakTests
{
    [Theory]
    [InlineData("pakchunk99-Mods_X_P.pak")]
    [InlineData("Wrapper/Inner/pakchunk99-Mods_X_P.pak")]
    [InlineData("Ready Or Not/ReadyOrNot/Content/Paks/pakchunk99-Mods_X_P.pak")]
    [InlineData("Core/readyornot/CONTENT/paks/~MODS/Sub/pakchunk99-Mods_X_P.pak")]
    public void Pak_goes_to_the_managed_folder_without_wrapper_folders(string path)
    {
        var analysis = Analyze(path);
        Assert.Equal(FileKind.Pak, analysis.File(path).Kind);
        Assert.Equal("Game:ReadyOrNot/Content/Paks/~mods/pakchunk99-Mods_X_P.pak", analysis.TargetOf(path));
        Assert.Empty(analysis.Issues);
        Assert.False(analysis.NeedsUserInput);
    }

    [Theory]
    [InlineData("pakchunk99-Mods_X_P(1).pak", "pakchunk99-Mods_X_P.pak")]
    [InlineData("Sub/pakchunk99-Mods_X_P (12).pak", "pakchunk99-Mods_X_P.pak")]
    [InlineData("pakchunk99-Mods_X (1).pak", "pakchunk99-Mods_X (1).pak")]
    [InlineData("pakchunk99-Mods_X_P_(1)_P.pak", "pakchunk99-Mods_X_P_(1)_P.pak")]
    public void The_mark_of_a_second_download_does_not_cost_a_pak_its_patch_level(string path, string installed) =>
        Assert.Equal("Game:ReadyOrNot/Content/Paks/~mods/" + installed, Analyze(path).TargetOf(path));

    [Fact]
    public void Pak_below_LogicMods_keeps_its_name_and_sub_folder()
    {
        var analysis = Analyze("ReadyOrNot/Content/Paks/LogicMods/MyLogic.pak", "x/logicmods/Sub/Other.pak");
        Assert.All(analysis.Files, f => Assert.Equal(FileKind.LogicModPak, f.Kind));
        Assert.Equal("Game:ReadyOrNot/Content/Paks/LogicMods/MyLogic.pak", analysis.TargetOf("ReadyOrNot/Content/Paks/LogicMods/MyLogic.pak"));
        Assert.Equal("Game:ReadyOrNot/Content/Paks/LogicMods/Sub/Other.pak", analysis.TargetOf("x/logicmods/Sub/Other.pak"));
        Assert.Equal([IssueCode.NeedsUe4ss], analysis.Issues.Select(i => i.Code));
        Assert.Equal(2, analysis.ResolveDefaults().InstalledSources().Length);
    }

    [Fact]
    public void Pak_deeper_below_LogicMods_than_the_loader_looks_moves_up_and_keeps_its_name()
    {
        var analysis = Analyze("Content/Paks/LogicMods/Weapons/RPG7/RPG7.pak", "Content/Paks/LogicMods/Sub/Other.pak", "ue4ss/Mods/RPG7/Scripts/main.lua");
        Assert.Equal("Game:ReadyOrNot/Content/Paks/LogicMods/RPG7.pak", analysis.TargetOf("Content/Paks/LogicMods/Weapons/RPG7/RPG7.pak"));
        Assert.Equal("Game:ReadyOrNot/Content/Paks/LogicMods/Sub/Other.pak", analysis.TargetOf("Content/Paks/LogicMods/Sub/Other.pak"));
        Assert.Equal(3, analysis.ResolveDefaults().InstalledSources().Length);
    }

    [Fact]
    public void Deep_LogicMods_paks_of_one_name_become_a_choice()
    {
        var analysis = Analyze("LogicMods/Menu/Red/Menu.pak", "LogicMods/Menu/Blue/Menu.pak");
        Assert.True(analysis.Has(IssueCode.DuplicateTarget));
        Assert.Equal(SelectionMode.ExactlyOne, Assert.Single(analysis.Variants).Mode);
        Assert.Single(analysis.ResolveDefaults().InstalledSources());
        Assert.Equal(["LogicMods/Menu/Red/Menu.pak"], Analyzer.Resolve(analysis, analysis.Pick("Red")).InstalledSources());
    }

    [Theory]
    [InlineData("Paks(Original files.)/Paks/pakchunk0-WindowsNoEditor.pak")]
    [InlineData("pakchunk10-WindowsNoEditor_0_P.pak")]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk3optional-Windows.pak")]
    [InlineData("Paks/pakchunk12_s4-Windows_1_P.pak")]
    public void Copies_of_the_games_own_paks_are_never_installed(string path)
    {
        var analysis = Analyze(path, "Mod/pakchunk99-Mods_Real_P.pak");
        Assert.Null(analysis.File(path).Target);
        Assert.Equal([path], analysis.Issue(IssueCode.ContainsGameFiles).Paths);
        Assert.Empty(analysis.Variants);
        Assert.Equal(["Mod/pakchunk99-Mods_Real_P.pak"], analysis.ResolveDefaults().InstalledSources());
    }

    [Theory]
    [InlineData("Original files/pakchunk99-Whatever_P.pak")]
    [InlineData("Backup/pakchunk99-Whatever_P.pak")]
    public void Another_pak_in_such_a_folder_can_be_ticked(string path)
    {
        var analysis = Analyze(path, "Mod/pakchunk99-Mods_Real_P.pak");
        analysis.AssertOfferedAsOriginal(path);
        Assert.Equal(["Mod/pakchunk99-Mods_Real_P.pak"], analysis.ResolveDefaults().InstalledSources());
        // Nothing else in it: it is kept all the same, says why nothing is on, and can be ticked.
        var alone = Analyze(path);
        alone.AssertOfferedAsOriginal(path);
        Assert.Contains("副本或备份", alone.Issue(IssueCode.NothingInstallable).Message);
    }

    [Fact]
    public void Mod_paks_with_similar_names_are_not_taken_for_game_files()
    {
        var analysis = Analyze("pakchunk99-WindowsNoEditor_Fix_P.pak", "Vanilla Plus/pakchunk0-Mods_Windows_P.pak");
        Assert.All(analysis.Files, f => Assert.NotNull(f.Target));
        Assert.False(analysis.Has(IssueCode.ContainsGameFiles));
    }

    [Fact]
    public void IoStore_files_and_their_pak_are_not_installed()
    {
        var analysis = Analyze("Mod/pakchunk5-Big.pak", "Mod/pakchunk5-Big.utoc", "Mod/pakchunk5-Big.ucas", "Mod/pakchunk9-Normal_P.pak");
        Assert.Null(analysis.File("Mod/pakchunk5-Big.pak").Target);
        Assert.Null(analysis.File("Mod/pakchunk5-Big.utoc").Target);
        Assert.NotNull(analysis.File("Mod/pakchunk9-Normal_P.pak").Target);
        Assert.Equal(3, analysis.Issue(IssueCode.ContainsIoStore).Paths.Count);
        Assert.False(analysis.Has(IssueCode.NothingInstallable));
    }
}

public class FmodTests
{
    [Fact]
    public void Loose_bank_goes_to_the_Desktop_root()
    {
        var analysis = Analyze("Weapons.bank", "Some Folder/MainMenu.bank");
        Assert.Equal("Game:ReadyOrNot/Content/FMOD/Desktop/Weapons.bank", analysis.TargetOf("Weapons.bank"));
        Assert.Equal("Game:ReadyOrNot/Content/FMOD/Desktop/MainMenu.bank", analysis.TargetOf("Some Folder/MainMenu.bank"));
        Assert.Equal(FileKind.FmodBank, analysis.File("Weapons.bank").Kind);
        Assert.False(analysis.Has(IssueCode.NeedsBankLoader));
    }

    [Fact]
    public void Sub_folders_below_Desktop_are_kept_and_ModBanks_needs_the_loader()
    {
        const string bank = "Core/ReadyOrNot/Content/FMOD/Desktop/ModBanks/TTI2011.bank";
        var analysis = Analyze(bank, "TO INSTALL/fmod/desktop/Club.bank");
        Assert.Equal("Game:ReadyOrNot/Content/FMOD/Desktop/ModBanks/TTI2011.bank", analysis.TargetOf(bank));
        Assert.Equal("Game:ReadyOrNot/Content/FMOD/Desktop/Club.bank", analysis.TargetOf("TO INSTALL/fmod/desktop/Club.bank"));
        var issue = analysis.Issue(IssueCode.NeedsBankLoader);
        Assert.Equal([bank], issue.Paths);
        Assert.Contains("9485", issue.Message);
        Assert.Contains("下载 ronbank", issue.Message);
        // Installed like everything else, so the import needs no second look.
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.Equal(2, analysis.ResolveDefaults().InstalledSources().Length);
    }

    [Theory]
    // Of an old version of the game, of its newest maps, and a name nobody knows: the list of the game changes, so a name says nothing.
    [InlineData("MainMenu.bank")]
    [InlineData("FMOD/Desktop/Lantern.bank")]
    [InlineData("FMOD/Desktop/My Guns.bank")]
    [InlineData("FMOD/Desktop/Other/My Guns.bank")]
    public void Bank_outside_ModBanks_does_not_ask_for_the_loader(string path)
    {
        var analysis = Analyze(path, "Club.bank");
        Assert.NotNull(analysis.File(path).Target);
        Assert.False(analysis.Has(IssueCode.NeedsBankLoader));
    }

    [Theory]
    [InlineData("ModBanks/A.bank", "ModBanks/A.bank")]
    [InlineData("ReadyOrNot/Content/FMOD/Desktop/ModBanks/AK_OG.bank", "ModBanks/AK_OG.bank")]
    [InlineData("ModBanks/M4_old.bank", "ModBanks/M4_old.bank")]
    [InlineData("Desktop/ModBanks/A.bank", "ModBanks/A.bank")]
    [InlineData("Sound Pack/modbanks/Guns/A.bank", "modbanks/Guns/A.bank")]
    public void ModBanks_is_kept_without_the_folders_above_it(string path, string below)
    {
        var analysis = Analyze(path, "pakchunk99-Mods_A_P.pak");
        Assert.Equal("Game:ReadyOrNot/Content/FMOD/Desktop/" + below, analysis.TargetOf(path));
        Assert.Equal([path], analysis.Issue(IssueCode.NeedsBankLoader).Paths);
    }

    [Fact]
    public void Backup_of_a_ModBanks_bank_does_not_ask_for_the_loader()
    {
        var analysis = Analyze("Backup/FMOD/Desktop/ModBanks/A.bank", "FMOD/Desktop/Weapons.bank");
        analysis.AssertOfferedAsOriginal("Backup/FMOD/Desktop/ModBanks/A.bank");
        Assert.False(analysis.Has(IssueCode.NeedsBankLoader));
    }

    [Fact]
    public void Bank_in_a_backup_folder_starts_off()
    {
        var analysis = Analyze("RONREMIX/Dealer Level.bank", "RONREMIX/backup/Dealer Level.bank");
        Assert.NotNull(analysis.File("RONREMIX/Dealer Level.bank").Target);
        Assert.Equal(FileKind.FmodBank, analysis.File("RONREMIX/backup/Dealer Level.bank").Kind);
        analysis.AssertOfferedAsOriginal("RONREMIX/backup/Dealer Level.bank");
        var files = analysis.ResolveDefaults();
        Assert.False(files.Single(f => f.LibraryPath == "RONREMIX/backup/Dealer Level.bank").Selected);
        Assert.Equal(["RONREMIX/Dealer Level.bank"], files.InstalledSources());
    }
}

public class MovieTests
{
    [Theory]
    [InlineData("ReadyOrNot_StartupMovie.mp4", "ReadyOrNot_StartupMovie.mp4")]
    [InlineData("ReadyOrNot_StartUpMovie.mp4", "ReadyOrNot_StartupMovie.mp4")]
    [InlineData("readyornot_startupmovie.MP4", "ReadyOrNot_StartupMovie.mp4")]
    [InlineData("Intro/Movies/ReadyOrNot_StartupMovie.mp4", "ReadyOrNot_StartupMovie.mp4")]
    [InlineData("X/ReadyOrNot/Content/Movies/SinsMoviescreen.mp4", "SinsMoviescreen.mp4")]
    [InlineData("SinsMoviescreen.mp4", "SinsMoviescreen.mp4")]
    [InlineData("Automatic Installation/files/ronlogo.mp4", "RoNLogo.mp4")]
    [InlineData("Sins_MovieScreen_Cherade1963_film_B.mp4", "Sins_MovieScreen_Cherade1963_film_B.mp4")]
    [InlineData("x/DLC03_WarMovie.mp4", "DLC03_WarMovie.mp4")]
    [InlineData("lowres_Intro.mp4", "lowres_Intro.mp4")]
    [InlineData("ReadyOrNot_StartupMovie - Copy.mp4", "ReadyOrNot_StartupMovie - Copy.mp4")]
    public void Game_movies(string path, string targetName)
    {
        var analysis = Analyze(path);
        Assert.Equal(FileKind.Movie, analysis.File(path).Kind);
        Assert.Equal("Game:ReadyOrNot/Content/Movies/" + targetName, analysis.TargetOf(path));
    }

    [Theory]
    [InlineData("ReadyOrNot/Content/Movies/ReadyOrNot_StartupMovie.mp4", "ReadyOrNot/Content/Movies/ReadyOrNot_StartupMovie_old.mp4", FileKind.Movie)]
    [InlineData("Club.bank", "ClubOriginal.bank", FileKind.FmodBank)]
    [InlineData("Song/Club.bank", "Song/Club(OG).bank", FileKind.FmodBank)]
    [InlineData("Club.bank", "ClubOG.bank", FileKind.FmodBank)]
    [InlineData("ReadyOrNot/Content/FMOD/Desktop/Club.bank", "ReadyOrNot/Content/FMOD/Desktop/Club-Backup.bank", FileKind.FmodBank)]
    [InlineData("Alarm Sound/Club.bank", "Original .bank File/Club.bank", FileKind.FmodBank)]
    [InlineData("Loud/UI.bank", "Vanilla/UI.bank", FileKind.FmodBank)]
    [InlineData("Mod/FMOD(Modded.)/Club.bank", "Mod/Fmod(Original Files)/Club.bank", FileKind.FmodBank)]
    public void Original_kept_beside_the_mod_starts_off(string mod, string original, FileKind kind)
    {
        var analysis = Analyze(mod, original);
        Assert.Equal(kind, analysis.File(original).Kind);
        analysis.AssertOfferedAsOriginal(original);
        // For one place it is one or the other; a copy under another name wants none of the mod's.
        Assert.Equal(analysis.TargetOf(mod) == analysis.TargetOf(original) ? SelectionMode.ExactlyOne : SelectionMode.AnyNumber, Assert.Single(analysis.Variants).Mode);
        var files = analysis.ResolveDefaults();
        Assert.Equal([mod], files.InstalledSources());
        Assert.False(files.Single(f => f.LibraryPath == original).Selected);
    }

    [Fact]
    public void A_folder_only_called_Vanilla_is_kept_when_nothing_shows_it_is_the_stock_file()
    {
        var analysis = Analyze("Vanilla/UI.bank", "Vanilla/pakchunk99-Sound_Vanilla_P.pak");
        Assert.NotNull(analysis.File("Vanilla/UI.bank").Target);
        Assert.NotNull(analysis.File("Vanilla/pakchunk99-Sound_Vanilla_P.pak").Target);
        Assert.False(analysis.Has(IssueCode.ContainsGameFiles));
    }

    [Fact]
    public void Preview_video_is_a_document()
    {
        var analysis = Analyze("pakchunk99-X_P.pak", "Preview.mp4", "Showcase/video (3).mp4");
        Assert.Equal(FileKind.Document, analysis.File("Preview.mp4").Kind);
        Assert.Equal(FileKind.Document, analysis.File("Showcase/video (3).mp4").Kind);
        Assert.Empty(analysis.Issues);
    }

    [Fact]
    public void Several_intro_movies_become_one_choice()
    {
        var analysis = Analyze("Pack/Arizona/ReadyOrNot_StartupMovie.mp4", "Pack/Bing Bong/ReadyOrNot_StartupMovie.mp4", "Pack/Jonker/ReadyOrNot_StartupMovie.mp4");
        var group = Assert.Single(analysis.Variants);
        Assert.Equal(SelectionMode.ExactlyOne, group.Mode);
        Assert.Equal(["Arizona", "Bing Bong", "Jonker"], group.Options.Select(o => o.Title));
        Assert.Single(analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Original_movie_kept_in_a_backup_folder_starts_off()
    {
        var analysis = Analyze("INTRO MOVIE/ReadyOrNot_StartupMovie.mp4", "INTRO MOVIE/ORIGINAL_BACKUP/ReadyOrNot_StartupMovie.mp4");
        analysis.AssertOfferedAsOriginal("INTRO MOVIE/ORIGINAL_BACKUP/ReadyOrNot_StartupMovie.mp4");
        Assert.Equal(["INTRO MOVIE/ReadyOrNot_StartupMovie.mp4"], analysis.ResolveDefaults().InstalledSources());
    }

    /// <summary>Folders of the author's copies, some for a place the mod has a file for, some not.</summary>
    [Fact]
    public void Originals_that_want_a_place_of_the_mod_are_one_or_the_other()
    {
        var analysis = Analyze("Red/Club.bank", "Blue/Club.bank", "Backup/Club.bank", "Backup/UI.bank", "Original files/v1/Club.bank", "Original files/v2/Club.bank", "Vanilla files/Weapons.bank");
        // The choice between the versions of the mod is what it is without the copies.
        Assert.Equal(["Blue", "Red"], analysis.Variants[0].Options.Select(o => o.Title));
        var either = analysis.Variants[1];
        Assert.Equal((SelectionMode.ExactlyOne, 4), (either.Mode, either.Options.Count));
        Assert.Equal(["Blue/Club.bank", "Red/Club.bank"], either.Options.Single(o => o.SelectedByDefault).SourcePaths);
        Assert.Equal((SelectionMode.AnyNumber, "Vanilla files"), (analysis.Variants[2].Mode, Assert.Single(analysis.Variants[2].Options).Title));
        Assert.Equal(["Blue/Club.bank"], analysis.ResolveDefaults().InstalledSources());
        analysis.AssertOfferedAsOriginal("Backup/Club.bank", "Backup/UI.bank", "Original files/v1/Club.bank", "Original files/v2/Club.bank", "Vanilla files/Weapons.bank");
    }
}

public class SaveTests
{
    [Theory]
    [InlineData("USCVillardMuseum-TheCostofCulture_WorldGen_155543.sav")]
    [InlineData("Map/BLACK_LIGHT/RoN_BLACK_PINE_worldgen_117216.sav")]
    [InlineData("Saved/SaveGames/ArcticBaseI_Day_WorldGen_40173.sav")]
    public void WorldGen_cache_goes_to_SaveGames(string path)
    {
        var analysis = Analyze(path);
        Assert.Equal(FileKind.WorldGenSave, analysis.File(path).Kind);
        Assert.Equal("LocalAppData:Saved/SaveGames/" + path[(path.LastIndexOf('/') + 1)..], analysis.TargetOf(path));
        Assert.False(analysis.Has(IssueCode.ContainsPlayerSave));
    }

    [Theory]
    [InlineData("Backup/Harbor_WorldGen_133804.sav")]
    [InlineData("Harbor/old_backup/OldHarbor_WorldGen_133804.sav")]
    public void WorldGen_cache_in_a_backup_folder_starts_off(string path)
    {
        var analysis = Analyze(path, "Harbor/Harbor_WorldGen_155543.sav");
        analysis.AssertOfferedAsOriginal(path);
        Assert.Equal(["Harbor/Harbor_WorldGen_155543.sav"], analysis.ResolveDefaults().InstalledSources());
    }

    [Theory]
    [InlineData("MetaGameProfile.sav")]
    [InlineData("Save File/CommanderSlot000.sav")]
    [InlineData("SessionData.sav")]
    [InlineData("Achievements.sav")]
    [InlineData("SampleMaps/DuckAgent852_Club_2x2.sav")]
    [InlineData("Saved/SaveGames/0_data.sav")]
    public void Any_other_save_is_never_installed(string path)
    {
        var analysis = Analyze("pakchunk99-Map.pak", path);
        Assert.Equal(FileKind.PlayerSave, analysis.File(path).Kind);
        Assert.Null(analysis.File(path).Target);
        var issue = analysis.Issue(IssueCode.ContainsPlayerSave);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Equal([path], issue.Paths);
        Assert.Equal(["pakchunk99-Map.pak"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Old_worldgen_name_is_explained_and_not_installed()
    {
        var analysis = Analyze("pakchunk99-Forest.pak", "worldgen_Forest_House.sav");
        var file = analysis.File("worldgen_Forest_House.sav");
        Assert.Null(file.Target);
        Assert.NotEqual(FileKind.WorldGenSave, file.Kind);
        Assert.False(analysis.Has(IssueCode.ContainsPlayerSave));
        Assert.Contains(analysis.Issues, i => i.Paths.Contains("worldgen_Forest_House.sav") && i.Message.Contains("旧"));
    }
}

public class NotInstalledKindsTests
{
    [Fact]
    public void Full_UE4SS_bundle_with_a_pak()
    {
        var analysis = Analyze(
            "ReadyOrNot/Binaries/Win64/dwmapi.dll",
            "ReadyOrNot/Binaries/Win64/ue4ss/UE4SS.dll",
            "ReadyOrNot/Binaries/Win64/ue4ss/UE4SS-settings.ini",
            "ReadyOrNot/Binaries/Win64/ue4ss/Mods/mods.txt",
            "ReadyOrNot/Binaries/Win64/ue4ss/Mods/BPModLoaderMod/Scripts/main.lua",
            "ReadyOrNot/Binaries/Win64/ue4ss/Mods/shared/UEHelpers/UEHelpers.lua",
            "ReadyOrNot/Binaries/Win64/ue4ss/Mods/RoNGore/Scripts/main.lua",
            "ReadyOrNot/Binaries/Win64/ue4ss/Mods/RoNGore/enabled.txt",
            "ReadyOrNot/Binaries/Win64/ue4ss/Mods/RoNGore/sounds/hit.ogg",
            "ReadyOrNot/Content/Paks/pakchunk99-RoN_Wound_P.pak");
        Assert.Equal(FileKind.Ue4ssCore, analysis.File("ReadyOrNot/Binaries/Win64/dwmapi.dll").Kind);
        Assert.Equal(FileKind.Ue4ssCore, analysis.File("ReadyOrNot/Binaries/Win64/ue4ss/UE4SS-settings.ini").Kind);
        Assert.Equal(FileKind.Ue4ssCore, analysis.File("ReadyOrNot/Binaries/Win64/ue4ss/Mods/mods.txt").Kind);
        Assert.Equal(FileKind.Ue4ssCore, analysis.File("ReadyOrNot/Binaries/Win64/ue4ss/Mods/BPModLoaderMod/Scripts/main.lua").Kind);
        Assert.Equal(FileKind.Ue4ssCore, analysis.File("ReadyOrNot/Binaries/Win64/ue4ss/Mods/shared/UEHelpers/UEHelpers.lua").Kind);
        Assert.Equal(FileKind.Ue4ssMod, analysis.File("ReadyOrNot/Binaries/Win64/ue4ss/Mods/RoNGore/enabled.txt").Kind);
        Assert.Equal(FileKind.Ue4ssMod, analysis.File("ReadyOrNot/Binaries/Win64/ue4ss/Mods/RoNGore/sounds/hit.ogg").Kind);
        Assert.Equal(FileKind.Pak, analysis.File("ReadyOrNot/Content/Paks/pakchunk99-RoN_Wound_P.pak").Kind);

        Assert.Equal(3, analysis.Issue(IssueCode.ContainsCode).Paths.Count);
        Assert.Contains("版本不明", analysis.Issue(IssueCode.BundledUe4ss).Message);
        Assert.False(analysis.Has(IssueCode.VoiceReplacesCharacter));
        Assert.False(analysis.Has(IssueCode.ContainsConfig));
        Assert.Empty(analysis.VoiceQuestions);
        Assert.Equal(["ReadyOrNot/Binaries/Win64/ue4ss/Mods/RoNGore/Scripts/main.lua", "ReadyOrNot/Binaries/Win64/ue4ss/Mods/RoNGore/enabled.txt",
            "ReadyOrNot/Binaries/Win64/ue4ss/Mods/RoNGore/sounds/hit.ogg", "ReadyOrNot/Content/Paks/pakchunk99-RoN_Wound_P.pak"], analysis.ResolveDefaults().InstalledSources());
    }

    [Theory]
    [InlineData("BetterPaperdoll/Scripts/main.lua", "BetterPaperdoll/enabled.txt", "BetterPaperdoll/Frames/carry0.png")]
    [InlineData("ReadyOrNot/Binaries/Win64/Mods/ECOTI/Scripts/main.lua", "ReadyOrNot/Binaries/Win64/Mods/ECOTI/Scripts/config.lua", "ReadyOrNot/Binaries/Win64/Mods/ECOTI/enabled.txt")]
    [InlineData("Wrapper/Mods/Delirium/dlls/main.dll", "Wrapper/Mods/Delirium/delirium.ini", "Wrapper/Mods/Delirium/README.txt")]
    public void Bare_script_mod_folder(params string[] paths)
    {
        var analysis = Analyze(paths);
        Assert.All(analysis.Files, f =>
        {
            Assert.Equal(FileKind.Ue4ssMod, f.Kind);
            Assert.StartsWith("ReadyOrNot/Binaries/Win64/ue4ss/Mods/", f.Target!.RelativePath, StringComparison.Ordinal);
            Assert.EndsWith(f.Target.RelativePath["ReadyOrNot/Binaries/Win64/ue4ss/Mods/".Length..], f.SourcePath, StringComparison.Ordinal);
        });
        Assert.False(analysis.Has(IssueCode.NothingInstallable));
        Assert.Equal(3, analysis.ResolveDefaults().InstalledSources().Length);
    }

    [Fact]
    public void Config_injector_program_and_nested_archive_are_explained()
    {
        var analysis = Analyze("pakchunk99-X_P.pak", "Engine.ini", "ReShade/dxgi.dll", "ReShade/ReShade.ini", "dsound.dll", "Tools/setup.exe", "Tools/run.bat", "Extra/more.7z", "notes.txt");
        Assert.Equal(FileKind.Config, analysis.File("Engine.ini").Kind);
        Assert.Equal(FileKind.Injector, analysis.File("ReShade/dxgi.dll").Kind);
        Assert.Equal(FileKind.Injector, analysis.File("ReShade/ReShade.ini").Kind);
        Assert.Equal(FileKind.Injector, analysis.File("dsound.dll").Kind);
        Assert.Equal(FileKind.Executable, analysis.File("Tools/setup.exe").Kind);
        Assert.Equal(FileKind.Executable, analysis.File("Tools/run.bat").Kind);
        Assert.Equal(FileKind.NestedArchive, analysis.File("Extra/more.7z").Kind);
        Assert.Equal(FileKind.Document, analysis.File("notes.txt").Kind);
        Assert.Equal(["Engine.ini"], analysis.Issue(IssueCode.ContainsConfig).Paths);
        Assert.Equal(["ReShade/ReShade.ini", "ReShade/dxgi.dll", "dsound.dll"], analysis.Issues.Where(i => i.Code == IssueCode.ContainsInjector).SelectMany(i => i.Paths).Order(StringComparer.Ordinal));
        Assert.Equal(2, analysis.Issue(IssueCode.ContainsExecutable).Paths.Count);
        Assert.Equal(["Extra/more.7z"], analysis.Issue(IssueCode.ContainsNestedArchive).Paths);
        Assert.False(analysis.Has(IssueCode.UnknownFiles));
        Assert.Equal(["pakchunk99-X_P.pak"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Fomod_installer_is_reported_and_plain_files_still_install()
    {
        var analysis = Analyze("Core/ReadyOrNot/Content/Paks/~mods/pakchunk99-Mods_TTI_P.pak", "fomod/ModuleConfig.xml", "fomod/info.xml");
        Assert.Equal(["fomod/ModuleConfig.xml", "fomod/info.xml"], analysis.Issue(IssueCode.ContainsFomodInstaller).Paths);
        Assert.Single(analysis.ResolveDefaults().InstalledSources());
        Assert.False(analysis.Has(IssueCode.UnknownFiles));
    }

    [Fact]
    public void Unknown_files_get_no_destination()
    {
        var analysis = Analyze("pakchunk99-X_P.pak", "Validation.json", "ReadyOrNot/Content/Weird/thing.dat", "scripts/CameraFix.lua");
        foreach (var path in new[] { "Validation.json", "ReadyOrNot/Content/Weird/thing.dat", "scripts/CameraFix.lua" })
        {
            Assert.Equal(FileKind.Unknown, analysis.File(path).Kind);
            Assert.Null(analysis.File(path).Target);
        }
        var issue = analysis.Issue(IssueCode.UnknownFiles);
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.Equal(3, issue.Paths.Count);
    }

    [Fact]
    public void Mac_and_Windows_clutter_is_ignored()
    {
        var analysis = Analyze("pakchunk99-X_P.pak", "__MACOSX/._pakchunk99-X_P.pak", ".DS_Store", "Textures/desktop.ini", "Thumbs.db");
        Assert.Empty(analysis.Issues);
        Assert.Empty(analysis.Variants);
        Assert.Equal(["pakchunk99-X_P.pak"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Rejected_entries_are_reported()
    {
        var listing = new PackageListing("x.zip", [new PackageEntry("pakchunk99-X_P.pak", 1)], [new RejectedEntry("../evil.pak", "路径试图跳出目标目录")]);
        var analysis = Analyzer.Analyze(listing);
        Assert.Equal(["../evil.pak"], analysis.Issue(IssueCode.UnsafePathRejected).Paths);
        Assert.False(analysis.Has(IssueCode.NothingInstallable));
    }

    [Fact]
    public void Only_an_empty_archive_or_a_tool_is_refused()
    {
        foreach (var paths in new string[][] { [], ["ue4ss/UE4SS.dll", "ue4ss/UE4SS-settings.ini"], ["ReShade_Setup_6.9.1_Addon.exe"], ["zDEV-UE4SS/ue4ss/UE4SS.pdb", "zDEV-UE4SS/ue4ss/UE4SS.dll"] })
            Assert.Contains(Analyze(paths).Issues, i => i.Severity == IssueSeverity.Blocking);
        foreach (var path in new[] { "Setup.exe", "Engine.ini", "ronbank.exe", "dxgi.dll", "worldgen_X.sav", "MetaGameProfile.sav", "a.utoc", "b.wav" })
            Assert.True(Analyze(path).IsHeldBack(), path);
    }

    [Theory]
    [InlineData("readme.txt", "preview.png")]
    [InlineData("Ready or Not VA-Profile.vap")]
    [InlineData("ReadyOrNot/Content/ReadyOrNot/Level/Glass/BP_Glass.uasset", "ReadyOrNot/Content/ReadyOrNot/Level/Glass/BP_Glass.uexp")]
    [InlineData("inner.zip")]
    public void With_nothing_to_install_it_is_imported_and_the_reason_is_said(params string[] paths)
    {
        var analysis = Analyze(paths);
        var issue = analysis.Issue(IssueCode.NothingInstallable);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Contains("没有", issue.Message);
        Assert.Empty(analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Messages_are_chinese_sentences_without_exclamation_marks()
    {
        var analysis = Analyze("Engine.ini", "dxgi.dll", "a.exe", "b.zip", "MetaGameProfile.sav", "x.utoc", "LogicMods/l.pak", "M/Scripts/main.lua",
            "fomod/ModuleConfig.xml", "FMOD/Desktop/ModBanks/a.bank", "TOC/a.ogg", "TOC/b.wav", "weird.bin", "worldgen_X.sav");
        Assert.All(analysis.Issues, i =>
        {
            Assert.DoesNotContain('!', i.Message);
            Assert.DoesNotContain('！', i.Message);
            Assert.EndsWith("。", i.Message);
        });
        foreach (var code in new[] { IssueCode.ContainsConfig, IssueCode.ContainsInjector, IssueCode.ContainsExecutable, IssueCode.ContainsNestedArchive,
                     IssueCode.ContainsPlayerSave, IssueCode.ContainsIoStore, IssueCode.ContainsCode, IssueCode.NeedsUe4ss, IssueCode.ContainsFomodInstaller,
                     IssueCode.NeedsBankLoader, IssueCode.VoiceReplacesCharacter, IssueCode.UnsupportedAudio, IssueCode.UnknownFiles })
            Assert.True(analysis.Has(code), code.ToString());
    }
}
