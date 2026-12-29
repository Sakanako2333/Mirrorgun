using System.Diagnostics;
using RonMods.Contracts;

namespace RonMods.Paks.Tests;

public sealed class ConflictDetectorTests
{
    private const string Gun = "ReadyOrNot/Content/Weapons/SK_Gun";
    private readonly ConflictDetector _detector = new(new PakPriority());

    private static DesiredFile Desired(int mod, FileKind kind, string target) =>
        new(Make.Id(mod), "Mod " + mod, $"/lib/{mod}/{Path.GetFileName(target)}", InstallTarget.Create(TargetRoot.Game, target), kind, 1);

    [Theory]
    [InlineData("README.md", false)]
    [InlineData("config.ini", true)]
    [InlineData("version.dll", true)]
    public void Texts_of_one_name_beside_two_dlls_are_no_conflict(string name, bool conflicts)
    {
        var target = GameFolders.Binaries + "/" + name;
        var report = _detector.Detect([Desired(1, FileKind.GameDll, target), Desired(2, FileKind.GameDll, target)], []);
        Assert.Equal(conflicts ? 1 : 0, report.Conflicts.Count);
    }

    [Fact]
    public void Paks_without_common_assets_do_not_conflict()
    {
        var report = _detector.Detect([],
        [
            Make.Pak(Make.Mods + "0001-A/a.pak", Make.Id(1), Gun + ".uasset", Gun + ".uexp"),
            Make.Pak(Make.Mods + "0002-B/b.pak", Make.Id(2), Gun + "2.uasset", "ReadyOrNot/Content/Weapons/SK_Gun/Other.uasset"),
        ]);

        Assert.Empty(report.Conflicts);
        Assert.Empty(report.Unreadable);
    }

    [Fact]
    public void The_parts_of_one_asset_are_one_item_shown_by_its_uasset()
    {
        var report = _detector.Detect([],
        [
            Make.Pak(Make.Mods + "0002-B/b.pak", Make.Id(2), Gun + ".uexp", Gun + ".uasset", Gun + ".ubulk", "ReadyOrNot/Content/Maps/Station.umap", "ReadyOrNot/Content/Maps/Station.uexp"),
            Make.Pak(Make.Mods + "0001-A/a.pak", Make.Id(1), Gun + ".UEXP", Gun + ".m.ubulk", Gun + ".uptnl", "readyornot/content/maps/station.UMAP"),
        ]);

        var conflict = Assert.Single(report.Conflicts);
        Assert.Equal(ConflictKind.SameAsset, conflict.Kind);
        // Which pak's spelling is shown is not promised; the engine does not tell them apart either.
        Assert.Equal(["ReadyOrNot/Content/Maps/Station.umap", Gun + ".uasset"], conflict.Items, StringComparer.OrdinalIgnoreCase);
        Assert.Equal([Make.Id(1), Make.Id(2)], conflict.Participants.Select(p => p.ModId));
        Assert.Equal(Make.Mods + "0002-B/b.pak", conflict.Participants[^1].FilePath);
        Assert.False(conflict.DecidedByFileName);
    }

    [Fact]
    public void Conflicts_are_grouped_by_who_takes_part_not_by_asset()
    {
        var shared = Enumerable.Range(0, 500).Select(i => $"ReadyOrNot/Content/Shared/A{i}.uasset").ToArray();
        var report = _detector.Detect([],
        [
            Make.Pak(Make.Mods + "0001-A/a.pak", Make.Id(1), [.. shared, "ReadyOrNot/Content/All.uasset", "ReadyOrNot/Content/OnlyA.uasset"]),
            Make.Pak(Make.Mods + "0002-B/b.pak", Make.Id(2), [.. shared, "ReadyOrNot/Content/All.uasset", "ReadyOrNot/Content/BC.uasset"]),
            Make.Pak(Make.Mods + "0003-C/c.pak", Make.Id(3), "ReadyOrNot/Content/All.uasset", "ReadyOrNot/Content/BC.uasset"),
        ]);

        Assert.Equal(3, report.Conflicts.Count);
        var ab = report.Conflicts.Single(c => c.Participants.Count == 2 && c.Participants[0].ModId == Make.Id(1));
        Assert.Equal(500, ab.Items.Count);
        Assert.Equal(Make.Id(2), ab.Participants[1].ModId);
        var abc = report.Conflicts.Single(c => c.Participants.Count == 3);
        Assert.Equal(["ReadyOrNot/Content/All.uasset"], abc.Items);
        Assert.Equal([Make.Id(1), Make.Id(2), Make.Id(3)], abc.Participants.Select(p => p.ModId));
        var bc = report.Conflicts.Single(c => c.Participants.Count == 2 && c.Participants[0].ModId == Make.Id(2));
        Assert.Equal(["ReadyOrNot/Content/BC.uasset"], bc.Items);
    }

    [Fact]
    public void Winner_is_last_even_when_it_is_the_earlier_mod_because_of_its_file_name()
    {
        var report = _detector.Detect([],
        [
            Make.Pak(Make.Mods + "0001-A/a_P.pak", Make.Id(1), Gun + ".uasset"),
            Make.Pak(Make.Mods + "0002-B/b.pak", Make.Id(2), Gun + ".uasset"),
        ]);

        var conflict = Assert.Single(report.Conflicts);
        Assert.Equal([Make.Id(2), Make.Id(1)], conflict.Participants.Select(p => p.ModId));
        Assert.True(conflict.DecidedByFileName);
    }

    [Theory]
    // Both are patch paks of the same level: the mod order decides.
    [InlineData("0001-A/a_P.pak", "0002-B/b_P.pak", false)]
    [InlineData("0001-A/a_1_P.pak", "0002-B/b_P.pak", true)]
    [InlineData("0001-A/a.pak", "0002-B/b.pak", false)]
    public void Decided_by_file_name_only_when_reordering_cannot_change_the_winner(string first, string second, bool decided)
    {
        var report = _detector.Detect([],
        [
            Make.Pak(Make.Mods + first, Make.Id(1), Gun + ".uasset"),
            Make.Pak(Make.Mods + second, Make.Id(2), Gun + ".uasset"),
        ]);

        Assert.Equal(decided, Assert.Single(report.Conflicts).DecidedByFileName);
    }

    [Fact]
    public void With_three_paks_only_the_winner_matters_for_decided_by_file_name()
    {
        var report = _detector.Detect([],
        [
            Make.Pak(Make.Mods + "0001-A/a.pak", Make.Id(1), Gun + ".uasset"),
            Make.Pak(Make.Mods + "0002-B/b_P.pak", Make.Id(2), Gun + ".uasset"),
            Make.Pak(Make.Mods + "0003-C/c.pak", Make.Id(3), Gun + ".uasset"),
        ]);

        var conflict = Assert.Single(report.Conflicts);
        Assert.Equal([Make.Id(1), Make.Id(3), Make.Id(2)], conflict.Participants.Select(p => p.ModId));
        Assert.True(conflict.DecidedByFileName);
    }

    [Theory]
    // A pak the user dropped into ~mods by hand: above or below every numbered folder for good.
    [InlineData("ReadyOrNot/Content/Paks/~mods/zzz.pak", true)]
    [InlineData("ReadyOrNot/Content/Paks/~mods/!first.pak", false)]
    // The game's own pak loses to anything in ~mods.
    [InlineData("ReadyOrNot/Content/Paks/pakchunk0-Windows.pak", false)]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk99-Other_P.pak", true)]
    public void A_pak_we_do_not_manage_takes_part_with_no_mod_id_and_cannot_be_reordered(string foreignPath, bool foreignWins)
    {
        var report = _detector.Detect([],
        [
            Make.Pak(Make.Mods + "0005-A/a.pak", Make.Id(1), Gun + ".uasset"),
            Make.Pak(foreignPath, null, Gun + ".uasset"),
        ]);

        var conflict = Assert.Single(report.Conflicts);
        Assert.Equal(foreignWins, conflict.Participants[^1].ModId is null);
        Assert.Contains(conflict.Participants, p => p.ModId is null && p.FilePath == foreignPath);
        Assert.True(conflict.DecidedByFileName);
    }

    [Fact]
    public void Several_paks_of_one_mod_sharing_an_asset_are_not_a_conflict()
    {
        var report = _detector.Detect([],
        [
            Make.Pak(Make.Mods + "0001-A/a.pak", Make.Id(1), Gun + ".uasset"),
            Make.Pak(Make.Mods + "0001-A/a_patch_P.pak", Make.Id(1), Gun + ".uasset"),
        ]);

        Assert.Empty(report.Conflicts);
    }

    [Fact]
    public void Same_asset_through_different_mount_points_is_found_with_real_paks()
    {
        using var temp = new TempFolder();
        var reader = new PakReader();
        var ct = TestContext.Current.CancellationToken;
        var a = reader.Read(new PakBuilder { Version = 11, MountPoint = "../../../" }.Add("ReadyOrNot/Content/Weapons/SK_Gun.uasset", "ReadyOrNot/Content/A.uasset").WriteTo(temp.Path, "a.pak"), ct);
        var b = reader.Read(new PakBuilder { Version = 8, MountPoint = "../../../ReadyOrNot/Content/Weapons/" }.Add("SK_Gun.uexp", "B.uasset").WriteTo(temp.Path, "b.pak"), ct);

        var report = _detector.Detect([],
        [
            new MountedPak(Make.Id(1), "A", Make.Mods + "0001-A/a.pak", a),
            new MountedPak(Make.Id(2), "B", Make.Mods + "0002-B/b.pak", b),
        ]);

        Assert.Equal([Gun + ".uasset"], Assert.Single(report.Conflicts).Items);
    }

    [Fact]
    public void Files_the_game_never_opens_are_ignored_but_whole_game_files_are_not()
    {
        string[] harmless = ["ReadyOrNot/Metadata/DevelopmentAssetRegistry.bin", "ReadyOrNot/Content/desktop.ini", "ReadyOrNot/Content/Mods/.DS_Store", "ReadyOrNot/Content/Thumbs.db"];
        string[] wholeGame = ["ReadyOrNot/AssetRegistry.bin", "ReadyOrNot/Config/DefaultGame.ini", "ReadyOrNot/Content/ShaderArchive-ReadyOrNot-PCD3D_SM6.ushaderbytecode"];

        var report = _detector.Detect([],
        [
            Make.Pak(Make.Mods + "0001-A/a.pak", Make.Id(1), [.. harmless, .. wholeGame]),
            Make.Pak(Make.Mods + "0002-B/b.pak", Make.Id(2), [.. harmless, .. wholeGame]),
        ]);

        Assert.Equal(wholeGame.Order(StringComparer.OrdinalIgnoreCase), Assert.Single(report.Conflicts).Items);
    }

    [Fact]
    public void Unreadable_paks_are_reported_and_skipped()
    {
        var encrypted = new MountedPak(Make.Id(2), "B", Make.Mods + "0002-B/b.pak", new PakInfo("/lib/b.pak", PakReadStatus.EncryptedIndex, 11, "", [], "加密"));
        var report = _detector.Detect([],
        [
            Make.Pak(Make.Mods + "0001-A/a.pak", Make.Id(1), Gun + ".uasset"),
            encrypted,
        ]);

        Assert.Empty(report.Conflicts);
        Assert.Same(encrypted.Info, Assert.Single(report.Unreadable));
    }

    [Fact]
    public void Same_target_conflicts_come_from_the_full_desired_list()
    {
        var bank = GameFolders.Fmod + "/Weapons.bank";
        var report = _detector.Detect(
        [
            Desired(1, FileKind.FmodBank, bank),
            Desired(2, FileKind.Movie, GameFolders.Movies + "/Intro.mp4"),
            Desired(3, FileKind.FmodBank, GameFolders.Fmod + "/weapons.BANK"),
            Desired(4, FileKind.FmodBank, bank),
        ], []);

        var conflict = Assert.Single(report.Conflicts);
        Assert.Equal(ConflictKind.SameTarget, conflict.Kind);
        Assert.Equal([Make.Id(1), Make.Id(3), Make.Id(4)], conflict.Participants.Select(p => p.ModId));
        Assert.Equal([bank], conflict.Items);
        Assert.False(conflict.DecidedByFileName);
    }

    [Theory]
    [InlineData(Ue4ssLayout.New)]
    [InlineData(Ue4ssLayout.Old)]
    public void A_script_folder_of_several_mods_is_one_conflict_about_the_folder(Ue4ssLayout layout)
    {
        var plan = new LoadOrderPlanner(new PakPriority()).Plan(
        [
            Make.Mod(1, "A", Make.Script("Camo/Scripts/main.lua"), Make.Script("Camo/Scripts/a.lua"), Make.Script("OnlyA/Scripts/main.lua"), Make.Script("shared/Lib/x.lua")),
            // No file in common with A, still the same folder.
            Make.Mod(2, "B", Make.Script("CAMO/Scripts/b.lua"), Make.Script("CAMO/enabled.txt"), Make.Script("shared/Lib/y.lua")),
            Make.Mod(3, "C", Make.Script("camo/Scripts/main.lua"), Make.Script("shared/lib/X.lua")),
        ], (mod, file) => mod.FolderName + "/" + file.LibraryPath, layout);

        var report = _detector.Detect(plan.All, []);

        Assert.All(report.Conflicts, c => Assert.Equal(ConflictKind.SameTarget, c.Kind));
        Assert.All(report.Conflicts, c => Assert.False(c.DecidedByFileName));
        Assert.Equal(2, report.Conflicts.Count);
        Assert.Equal([Ue4ssPaths.ModsRoot(layout) + "/camo"], report.Conflicts[0].Items);
        Assert.Equal([Make.Id(1), Make.Id(2), Make.Id(3)], report.Conflicts[0].Participants.Select(p => p.ModId));
        Assert.Equal([Ue4ssPaths.ModsRoot(layout) + "/shared/lib/X.lua"], report.Conflicts[1].Items);
        Assert.Equal([Make.Id(1), Make.Id(3)], report.Conflicts[1].Participants.Select(p => p.ModId));
    }

    [Fact]
    public void Logic_mods_paks_share_assets_with_other_paks_and_mod_order_does_not_decide()
    {
        var report = _detector.Detect([],
        [
            Make.Pak(GameFolders.LogicMods + "/Menu_P.pak", Make.Id(1), Gun + ".uasset"),
            Make.Pak(Make.Mods + "0002-B/b.pak", Make.Id(2), Gun + ".uasset", "ReadyOrNot/Content/BC.uasset"),
            Make.Pak(GameFolders.LogicMods + "/Zed.pak", Make.Id(3), "ReadyOrNot/Content/BC.uasset"),
        ]);

        Assert.Equal(2, report.Conflicts.Count);
        Assert.All(report.Conflicts, c => Assert.True(c.DecidedByFileName));
        Assert.Contains(report.Conflicts, c => c.Participants.Select(p => p.ModId).SequenceEqual([Make.Id(2), Make.Id(1)]));
        Assert.Contains(report.Conflicts, c => c.Participants.Select(p => p.ModId).SequenceEqual([Make.Id(3), Make.Id(2)]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Logic_mods_paks_of_one_name_are_the_same_target_and_only_the_installed_one_is_compared(bool reversed)
    {
        var plan = new LoadOrderPlanner(new PakPriority()).Plan(
        [
            Make.Mod(1, "A", Make.LogicPak("Menu.pak")),
            Make.Mod(2, "B", Make.LogicPak("MENU.pak")),
            Make.Mod(3, "C", Make.PakFile("c.pak")),
        ], (mod, file) => mod.FolderName + "/" + file.LibraryPath);
        // The manager hands in the paks of all enabled mods, the replaced ones included.
        var paks = plan.All.Select(f => Make.Pak(f.Target.RelativePath, f.ModId, "ReadyOrNot/Content/Mods/Menu/ModActor.uasset", f.ModId == Make.Id(2) ? "ReadyOrNot/Content/B.uasset" : Gun + ".uasset")).ToArray();
        if (reversed) Array.Reverse(paks);

        var report = _detector.Detect(plan.All, paks);

        Assert.Equal([ConflictKind.SameTarget, ConflictKind.SameAsset], report.Conflicts.Select(c => c.Kind));
        Assert.Equal([GameFolders.LogicMods + "/MENU.pak"], report.Conflicts[0].Items);
        Assert.Equal([Make.Id(1), Make.Id(2)], report.Conflicts[0].Participants.Select(p => p.ModId));
        Assert.False(report.Conflicts[0].DecidedByFileName);
        Assert.Equal(["ReadyOrNot/Content/Mods/Menu/ModActor.uasset"], report.Conflicts[1].Items);
        Assert.Equal([Make.Id(2), Make.Id(3)], report.Conflicts[1].Participants.Select(p => p.ModId));
    }

    [Fact]
    public void Works_with_the_plan_of_the_planner()
    {
        var planner = new LoadOrderPlanner(new PakPriority());
        var bank = GameFolders.Fmod + "/Weapons.bank";
        var plan = planner.Plan(
        [
            Make.Mod(1, "A", Make.PakFile("a.pak"), Make.Other(FileKind.FmodBank, TargetRoot.Game, bank)),
            Make.Mod(2, "B", Make.PakFile("a.pak"), Make.Other(FileKind.FmodBank, TargetRoot.Game, bank)),
        ], (mod, file) => mod.FolderName + "/" + file.LibraryPath);
        var paks = plan.Files.Where(f => f.Kind == FileKind.Pak).Select(f => Make.Pak(f.Target.RelativePath, f.ModId, Gun + ".uasset")).ToArray();

        var report = _detector.Detect(plan.All, paks);

        Assert.Equal(2, report.Conflicts.Count);
        Assert.All(report.Conflicts, c => Assert.Equal([Make.Id(1), Make.Id(2)], c.Participants.Select(p => p.ModId)));
        Assert.All(report.Conflicts, c => Assert.False(c.DecidedByFileName));
        Assert.Equal([ConflictKind.SameTarget, ConflictKind.SameAsset], report.Conflicts.Select(c => c.Kind));
    }

    [Fact]
    public void Three_hundred_paks_with_a_hundred_thousand_assets_take_well_under_a_second()
    {
        var random = new Random(5);
        var paks = new MountedPak[300];
        for (var p = 0; p < paks.Length; p++)
        {
            var assets = new string[334];
            for (var a = 0; a < assets.Length; a++)
            {
                // One in ten comes from a small shared pool, so there are thousands of overlaps in many groups.
                assets[a] = random.Next(10) == 0
                    ? $"ReadyOrNot/Content/ReadyOrNot/Shared/Pool/Asset_{random.Next(3000):D4}.uasset"
                    : $"ReadyOrNot/Content/Mods/Pack{p:D3}/Meshes/SM_Asset_{a:D4}.{(a % 2 == 0 ? "uasset" : "uexp")}";
            }

            paks[p] = Make.Pak($"{Make.Mods}{p + 1:D4}-Mod{p}/pakchunk99-Mods_{p}{(p % 5 == 0 ? "_P" : "")}.pak", Make.Id(p + 1), assets);
        }

        _detector.Detect([], paks[..20]);
        var clock = Stopwatch.StartNew();
        var report = _detector.Detect([], paks);
        clock.Stop();

        Assert.True(report.Conflicts.Count > 1000);
        Assert.All(report.Conflicts, c => Assert.True(c.Participants.Count >= 2 && c.Items.Count >= 1));
        Assert.True(clock.ElapsedMilliseconds < 1500, $"took {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Contents_count_every_asset_and_every_fixed_place_of_a_mod_once()
    {
        var report = _detector.Detect(
        [
            Desired(1, FileKind.Pak, Make.Mods + "0001-A/a.pak"),
            Desired(1, FileKind.FmodBank, GameFolders.Fmod + "/Weapons.bank"), Desired(2, FileKind.FmodBank, GameFolders.Fmod + "/Weapons.bank"), Desired(2, FileKind.FmodBank, GameFolders.Fmod + "/Music.bank"),
        ],
        [
            Make.Pak(Make.Mods + "0001-A/a.pak", Make.Id(1), Gun + ".uasset", Gun + ".uexp", "ReadyOrNot/Content/One.uasset"),
            Make.Pak(Make.Mods + "0001-A/a_1_P.pak", Make.Id(1), Gun + ".uasset", "ReadyOrNot/Content/Two.uasset"),
            Make.Pak(Make.Mods + "0002-B/b.pak", Make.Id(2), Gun + ".uasset"),
            Make.Pak(Make.Mods + "0003-C/c.pak", Make.Id(3), Gun + ".uasset") with { Info = new PakInfo("/c.pak", PakReadStatus.Damaged, 0, "", [], "x") },
            Make.Pak(Make.Paks + "foreign.pak", null, Gun + ".uasset"),
        ]);

        Assert.Equal(new Dictionary<Guid, int> { [Make.Id(1)] = 4, [Make.Id(2)] = 3 }, report.Contents);
    }
}
