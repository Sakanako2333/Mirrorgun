using System.Diagnostics;
using RonMods.Contracts;
using static RonMods.Analysis.Tests.Support;

namespace RonMods.Analysis.Tests;

public class SourceNameTests
{
    // Names of downloads since autumn 2026; the times were compared with the pages.
    [Theory]
    [InlineData("KFC HUD 9600 1 2026-12-07T14-37Z EFI1bKfQz.zip", "KFC HUD", 9600, "1", "2026-12-07T14:37:00Z")]
    [InlineData("KFC HUD 9600 1 2026-12-07T14-37Z EFI1bKfQz", "KFC HUD", 9600, "1", "2026-12-07T14:37:00Z")]
    [InlineData("Requiem 7407 v.8.0 2026-12-04T22-50Z NhaneFYjV", "Requiem", 7407, "v.8.0", "2026-12-04T22:50:00Z")]
    [InlineData("Experimental AI Changes (works standalone) 3169 13.1 2026-12-05T18-18Z Clq8UcxND.7z", "Experimental AI Changes (works standalone)", 3169, "13.1", "2026-12-05T18:18:00Z")]
    [InlineData("Yinjian School20268262.0.100AI-2.0 5252 1.76 2026-08-27T15-18Z xz1H5hDcI", "Yinjian School20268262.0.100AI-2.0", 5252, "1.76", "2026-08-27T15:18:00Z")]
    [InlineData("Underworld Factory 2.0 100AI 6992 2.0 2026-10-05T18-00Z oc7VQBP64 (2)", "Underworld Factory 2.0 100AI", 6992, "2.0", "2026-10-05T18:00:00Z")]
    [InlineData("Assets (Part2) 5933 2.0.3.5 2026-12-04T12-14Z JIXKwiCSj.zip", "Assets (Part2)", 5933, "2.0.3.5", "2026-12-04T12:14:00Z")]
    public void New_download_names_of_Nexus_are_read(string file, string name, int id, string version, string uploaded)
    {
        var analysis = AnalyzeNamed(file, "pakchunk99-X_P.pak");
        Assert.Equal((name, id, version), (analysis.SuggestedName, analysis.Source.NexusModId!.Value, analysis.Source.NexusVersion));
        Assert.Equal(DateTimeOffset.Parse(uploaded, System.Globalization.CultureInfo.InvariantCulture), analysis.Source.NexusUploadedAt);
        Assert.Equal(file, analysis.Source.OriginalFileName);
    }

    [Theory]
    [InlineData("My notes 2026-12-07T14-37Z.zip")]
    [InlineData("Backup 9600 2026-12-07T14-37Z EFI1bKfQz.zip")]
    [InlineData("KFC HUD 9600 1 2026-19-47T14-37Z EFI1bKfQz.zip")]
    public void Names_that_only_look_similar_are_not_taken_for_Nexus(string file) => Assert.Null(AnalyzeNamed(file, "pakchunk99-X_P.pak").Source.NexusModId);

    private static PackageAnalysis Copies(params (string Path, long Size, uint? Crc)[] paks) =>
        Analyzer.Analyze(new PackageListing("Gun.zip", [.. paks.Select(p => new PackageEntry(p.Path, p.Size) { Crc = p.Crc })], []));

    // Pak names from the game folder of a real player.
    [Fact]
    public void Browser_copy_of_a_pak_is_not_installed_beside_the_same_one()
    {
        const string first = "pakchunk999-Mods_ExsaitX_AERO_M4E1_Pro_P.pak", copy = "pakchunk999-Mods_ExsaitX_AERO_M4E1_Pro_P (1).pak";
        var pair = Copies((copy, 100, 7), (first, 100, 7));
        Assert.Equal([first], pair.ResolveDefaults().InstalledSources());
        Assert.Empty(pair.Variants);
        Assert.Contains("(1)", pair.Issue(IssueCode.DuplicateTarget).Message);

        var among = Copies((copy, 100, 7), (first, 100, 7), ("pakchunk999-Mods_ExsaitX_BCM_P.pak", 100, 1), ("pakchunk999-Mods_ExsaitX_Vulcan_P.pak", 100, 2));
        Assert.Equal([first, "pakchunk999-Mods_ExsaitX_BCM_P.pak", "pakchunk999-Mods_ExsaitX_Vulcan_P.pak"], among.ResolveDefaults().InstalledSources());
        Assert.Equal(["pakchunk999-Mods_ExsaitX_BCM_P (1).pak"], Analyze("pakchunk999-Mods_ExsaitX_BCM_P (1).pak").ResolveDefaults().InstalledSources());
    }

    /// <summary>Only the same content makes it the same file. A folder comes without checksums, and there nobody knows.</summary>
    [Theory]
    [InlineData(100L, 8u)]
    [InlineData(100L, null)]
    [InlineData(200L, 7u)]
    public void A_numbered_pak_with_another_content_is_installed_as_well(long size, uint? crc)
    {
        const string first = "pakchunk99-Mods_Gun_P.pak", second = "pakchunk99-Mods_Gun_P (1).pak";
        var pair = Copies((second, size, crc), (first, 100, crc is null ? null : 7u));
        Assert.Equal([second, first], pair.ResolveDefaults().InstalledSources());
        Assert.False(pair.Has(IssueCode.DuplicateTarget));
        var among = Copies((second, size, crc), (first, 100, crc is null ? null : 7u), ("pakchunk99-Mods_Knife_P.pak", 5, 1));
        Assert.Equal([second, first, "pakchunk99-Mods_Knife_P.pak"], among.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Paks_the_author_numbered_one_after_another_are_installed_together()
    {
        const string look = "AsteriaRedOne_Char_V8/KEEP_INSIDE_ASTERIA/pakchunk99-Asteria", voice = "AsteriaRedOne_VoiceCN_V8/KEEP_INSIDE_ASTERIA/pakchunk99-Asteria";
        string[] paks = [look + "CharAppearanceExpansion_112_P.pak", look + "CharAppearancePrimaryA_110_P.pak", look + "CharAppearancePrimaryB_111_P.pak", look + "CharThirdPerson_142_P.pak",
            voice + "VoiceCNGeneralA_127_P.pak", voice + "VoiceCNGeneralB_128_P.pak", voice + "VoiceCNMap_130_P.pak", voice + "VoiceCommon_120_P.pak"];
        var together = Analyze(paks);
        Assert.Empty(together.Variants);
        Assert.DoesNotContain(together.Issues, i => i.Code == IssueCode.PossiblyExclusive);

        // Strengths of one thing are numbered too, but have the same name; and levels far apart are no series.
        Assert.NotEmpty(Analyze("A/x_50_P.pak", "A/x_100_P.pak", "A/x_150_P.pak", "B/x_200_P.pak").Variants);
        Assert.NotEmpty(Analyze("AI/Calm_10_P.pak", "AI/Hard_200_P.pak", "Other/Mean_3000_P.pak", "Other/Mad_999_P.pak").Variants);
    }

    [Fact]
    public void Assets_and_BluePrints_are_parts_of_one_mod() =>
        Assert.Empty(Analyze("pakchunk99-Mods_ExsaitX_Armory_V2_Assets_P.pak", "pakchunk99-Mods_ExsaitX_Armory_V2_BluePrints_P.pak").Variants);

    [Fact]
    public void All_numbered_paks_of_one_folder_are_installed_by_default()
    {
        string[] paks = ["PrimaryA_110", "PrimaryB_111", "Expansion_112", "MotionPhysics_113", "Runtime_114", "SelectorWardrobe_115", "ThirdPerson_142"];
        var analysis = Analyze([.. paks.Select(p => $"Red_V8/KEEP_INSIDE/pakchunk99-RedChar{p}_P.pak")]);
        Assert.Equal(paks.Length, analysis.ResolveDefaults().InstalledSources().Length);
    }

    [Theory]
    [InlineData("SplitLightKeys-9825-1-1797480690.zip", "SplitLightKeys", 9825, "1")]
    [InlineData("Forest House-1235-1-0-1797480690.zip", "Forest House", 1235, "1.0")]
    [InlineData("LethalLauncherPack-Complete-1.2.1-Vortex-8603-1-2-1-1797480690.7z", "LethalLauncherPack-Complete-1.2.1-Vortex", 8603, "1.2.1")]
    [InlineData("Rico's Immersive TOC V3.0  PAK update-6337-2-1-1754191663.rar", "Rico's Immersive TOC V3.0  PAK update", 6337, "2.1")]
    [InlineData("Glock-17 Gen 5-4321-2-0b-1797480690.zip", "Glock-17 Gen 5", 4321, "2.0b")]
    [InlineData("AK-74-1234-1-0-1797480690.zip", "AK-74", 1234, "1.0")]
    [InlineData("MK-18 Mod 1-777-v2-1797480690.zip", "MK-18 Mod 1", 777, "v2")]
    [InlineData("VO_GFL_HK416-5430-2026-11-18-1797480690.zip", "VO_GFL_HK416", 5430, "2026.11.18")]
    [InlineData("OperatorDiscovery-7937-3-1781045650 (1).zip", "OperatorDiscovery", 7937, "3")]
    [InlineData("pakchunk999-Mods_GF_AI3_P-6186-3-1-1797056726.zip", "GF_AI3", 6186, "3.1")]
    public void Nexus_download_names(string source, string name, int modId, string version)
    {
        var analysis = AnalyzeNamed(source, "x.pak");
        Assert.Equal(name, analysis.SuggestedName);
        Assert.Equal(version, analysis.SuggestedVersion);
        Assert.Equal(modId, analysis.Source.NexusModId);
        Assert.Equal(version, analysis.Source.NexusVersion);
        Assert.Equal(source, analysis.Source.OriginalFileName);
        Assert.NotNull(analysis.Source.NexusUploadedAt);
        Assert.Null(analysis.Source.Sha256);
    }

    [Fact]
    public void Upload_time_is_read_from_the_name()
    {
        var analysis = AnalyzeNamed("SplitLightKeys-9825-1-1797480690.zip", "x.pak");
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797480690), analysis.Source.NexusUploadedAt);
    }

    [Theory]
    [InlineData("My Cool Mod.zip", "My Cool Mod")]
    [InlineData("pakchunk99-Mods_CamoMania_P.pak", "CamoMania")]
    [InlineData("pakchunk999-TooManyRecoil-Lite_P.pak", "TooManyRecoil-Lite")]
    [InlineData("pakchunkz9999-NoYellAnimation.pak", "NoYellAnimation")]
    [InlineData("Weapons.bank", "Weapons.bank")]
    [InlineData("Some Folder", "Some Folder")]
    [InlineData("Mod-v2-final.zip", "Mod-v2-final")]
    [InlineData("Track-12-3-4.zip", "Track-12-3-4")]
    [InlineData("pakchunk99-_P.pak", "pakchunk99-_P")]
    public void Other_names_are_only_tidied(string source, string name)
    {
        var analysis = AnalyzeNamed(source, "x.pak");
        Assert.Equal(name, analysis.SuggestedName);
        Assert.Null(analysis.SuggestedVersion);
        Assert.Null(analysis.Source.NexusModId);
        Assert.Null(analysis.Source.NexusUploadedAt);
        Assert.Equal(source, analysis.Source.OriginalFileName);
    }

    [Fact]
    public void Empty_source_name_still_gives_a_name()
    {
        var analysis = AnalyzeNamed("", "x.pak");
        Assert.False(string.IsNullOrWhiteSpace(analysis.SuggestedName));
        Assert.Null(analysis.Source.OriginalFileName);
    }
}

public class SpeedTests
{
    [Fact]
    public void Thousands_of_files_take_well_under_a_second()
    {
        var entries = new List<PackageEntry>();
        for (var i = 0; i < 3000; i++) entries.Add(new PackageEntry($"Pack/VO_MOD/SWATJudge/Line_{i}.ogg", 10));
        for (var i = 0; i < 1500; i++) entries.Add(new PackageEntry($"Pack/Loose {i % 3}/Line_{i}.ogg", 10));
        for (var i = 0; i < 600; i++) entries.Add(new PackageEntry($"Pack/Guns/{i % 150}/Variant {i / 150}/pakchunk99-Gun{i % 150}_P.pak", 10));
        for (var i = 0; i < 400; i++) entries.Add(new PackageEntry($"Pack/Solo/pakchunk99-Solo_{i}_P.pak", 10));
        for (var i = 0; i < 1500; i++) entries.Add(new PackageEntry($"Pack/ReadyOrNot/Binaries/Win64/ue4ss/Mods/M{i % 20}/Scripts/f{i}.lua", 10));
        for (var i = 0; i < 20; i++) entries.Add(new PackageEntry($"Pack/ReadyOrNot/Binaries/Win64/ue4ss/Mods/M{i}/Scripts/main.lua", 10));
        var listing = new PackageListing("big.zip", entries, []);
        Analyzer.Analyze(new PackageListing("warm.zip", entries.Take(50).ToList(), []));

        var watch = Stopwatch.StartNew();
        var analysis = Analyzer.Analyze(listing);
        var answers = analysis.VoiceQuestions.ToDictionary(q => q.Id, q => "Custom" + q.Id);
        var files = Analyzer.Resolve(analysis, ImportChoices.Defaults(analysis) with { VoiceFolders = answers });
        watch.Stop();

        Assert.Equal(entries.Count, files.Count);
        AssertNoSharedTarget(files);
        Assert.Equal(150, analysis.Variants.Count(v => v.Mode == SelectionMode.ExactlyOne));
        Assert.True(watch.ElapsedMilliseconds < 700 * (int.TryParse(Environment.GetEnvironmentVariable("RONMODS_PATIENCE"), out var times) ? times : 1), $"took {watch.ElapsedMilliseconds} ms");
    }
}
