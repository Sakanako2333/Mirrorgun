using RonMods.Contracts;

namespace RonMods.Paks.Tests;

public sealed class LoadOrderPlannerTests
{
    private readonly PakPriority _priority = new();
    private readonly LoadOrderPlanner _planner;

    public LoadOrderPlannerTests() => _planner = new LoadOrderPlanner(_priority);

    private static string Source(ModPackage mod, ModFile file) => $"/lib/{mod.FolderName}/{file.LibraryPath}";

    [Fact]
    public void Paks_go_to_a_numbered_folder_per_mod_and_keep_their_name_and_sub_path()
    {
        var plan = _planner.Plan(
        [
            Make.Mod(1, "First", Make.PakFile("pakchunk99-Mods_A_P.pak"), Make.PakFile("Extra/b.pak")),
            Make.Mod(2, "Second", Make.PakFile("c.pak")),
        ], Source);

        Assert.Equal(
        [
            Make.Mods + "0001-First/pakchunk99-Mods_A_P.pak",
            Make.Mods + "0001-First/Extra/b.pak",
            Make.Mods + "0002-Second/c.pak",
        ], plan.Files.Select(f => f.Target.RelativePath));
        Assert.Empty(plan.Overridden);
        Assert.Equal(plan.Files, plan.All);

        var first = plan.Files[0];
        Assert.Equal(Make.Id(1), first.ModId);
        Assert.Equal("Mod First", first.ModName);
        Assert.Equal("/lib/First/paks/pakchunk99-Mods_A_P.pak", first.SourcePath);
        Assert.Equal(FileKind.Pak, first.Kind);
        Assert.Equal(1000, first.Size);
        Assert.Equal(TargetRoot.Game, first.Target.Root);
    }

    [Fact]
    public void A_later_mod_wins_among_equal_paks_according_to_the_priority_model()
    {
        // Names chosen so that the file names alone would give the opposite result.
        var mods = Enumerable.Range(1, 120).Select(i => Make.Mod(i, $"{(char)('z' - i % 26)}Mod{i}", Make.PakFile($"{(char)('z' - i % 26)}{200 - i}.pak"))).ToArray();

        var plan = _planner.Plan(mods, Source);
        var mounted = plan.Files.Select(f => new MountedPak(f.ModId, f.ModName, f.Target.RelativePath, Make.Pak("x.pak").Info)).Reverse();

        Assert.Equal(mods.Select(m => (Guid?)m.Id), _priority.Sort(mounted).Select(p => p.ModId));
    }

    [Fact]
    public void Only_mods_with_normal_paks_use_up_numbers()
    {
        var plan = _planner.Plan(
        [
            Make.Mod(1, "Voices", Make.Other(FileKind.VoiceOver, TargetRoot.Game, GameFolders.VoiceMod + "/Judge/line.ogg")),
            Make.Mod(2, "Mixed",
                Make.PakFile("off.pak", selected: false),
                new ModFile("readme.txt", FileKind.Document, null, 10, true),
                new ModFile("LogicMods/x.pak", FileKind.LogicModPak, InstallTarget.Create(TargetRoot.Game, GameFolders.LogicMods + "/x.pak"), 10, true)),
            Make.Mod(3, "Real", Make.PakFile("a.pak"), Make.Other(FileKind.WorldGenSave, TargetRoot.LocalAppData, GameFolders.SaveGames + "/Map_WorldGen.sav")),
        ], Source);

        Assert.Equal(
        [
            "Game:" + GameFolders.VoiceMod + "/Judge/line.ogg",
            "Game:" + GameFolders.LogicMods + "/x.pak",
            "Game:" + Make.Mods + "0001-Real/a.pak",
            "LocalAppData:" + GameFolders.SaveGames + "/Map_WorldGen.sav",
        ], plan.Files.Select(f => f.Target.ToString()));
    }

    [Fact]
    public void Same_target_goes_to_the_later_mod_and_the_others_are_listed_as_overridden()
    {
        var bank = GameFolders.Fmod + "/Weapons.bank";
        var plan = _planner.Plan(
        [
            Make.Mod(1, "A", Make.Other(FileKind.FmodBank, TargetRoot.Game, bank), Make.PakFile("a.pak")),
            Make.Mod(2, "B", Make.Other(FileKind.FmodBank, TargetRoot.Game, GameFolders.Fmod + "/WEAPONS.BANK")),
            Make.Mod(3, "C", Make.Other(FileKind.Movie, TargetRoot.Game, GameFolders.Movies + "/Intro.mp4")),
            Make.Mod(4, "D", Make.Other(FileKind.FmodBank, TargetRoot.Game, bank), Make.PakFile("a.pak")),
        ], Source);

        Assert.Equal(["Mod A", "Mod C", "Mod D", "Mod D"], plan.Files.Select(f => f.ModName));
        Assert.Equal(Make.Id(4), plan.Files.Single(f => f.Kind == FileKind.FmodBank).ModId);
        Assert.Equal(["Mod A", "Mod B"], plan.Overridden.Select(f => f.ModName));
        Assert.All(plan.Overridden, f => Assert.Equal(FileKind.FmodBank, f.Kind));
        Assert.Equal(["Mod A", "Mod A", "Mod B", "Mod C", "Mod D", "Mod D"], plan.All.Select(f => f.ModName));
        // The same pak name in two mods is not a clash: each has its own folder.
        Assert.Equal(2, plan.Files.Count(f => f.Kind == FileKind.Pak));
    }

    [Theory]
    [InlineData(Ue4ssLayout.New, "ReadyOrNot/Binaries/Win64/ue4ss/Mods/")]
    [InlineData(Ue4ssLayout.Old, "ReadyOrNot/Binaries/Win64/Mods/")]
    public void Script_files_go_to_the_layout_in_use_and_the_other_parts_stay_where_they_are(Ue4ssLayout layout, string modsRoot)
    {
        var plan = _planner.Plan(
        [
            Make.Mod(1, "ScriptOnly", Make.Script("Foo/Scripts/main.lua"), Make.Script("Foo/enabled.txt")),
            Make.Mod(2, "Mixed",
                Make.PakFile("a_P.pak"),
                Make.LogicPak("Sub/Menu_P.pak"),
                Make.Script("Bar/dlls/main.dll"),
                Make.Script("shared/MyLib/lib.lua"),
                Make.Script("Bar/off.txt") with { Selected = false },
                new ModFile("Bar/old.lua", FileKind.Ue4ssMod, null, 1, true)),
            Make.Mod(3, "Pak", Make.PakFile("b.pak")),
        ], Source, layout);

        Assert.Equal(
        [
            modsRoot + "Foo/Scripts/main.lua",
            modsRoot + "Foo/enabled.txt",
            Make.Mods + "0001-Mixed/a_P.pak",
            GameFolders.LogicMods + "/Sub/Menu_P.pak",
            modsRoot + "Bar/dlls/main.dll",
            modsRoot + "shared/MyLib/lib.lua",
            Make.Mods + "0002-Pak/b.pak",
        ], plan.Files.Select(f => f.Target.RelativePath));
        Assert.Empty(plan.Overridden);
        Assert.Equal("/lib/ScriptOnly/scripts/Foo/Scripts/main.lua", plan.Files[0].SourcePath);
        Assert.Equal(FileKind.Ue4ssMod, plan.Files[0].Kind);
    }

    [Fact]
    public void Without_a_layout_script_files_go_to_the_new_one()
    {
        ModPackage[] mods = [Make.Mod(1, "A", Make.Script("Foo/Scripts/main.lua"))];

        Assert.Equal(_planner.Plan(mods, Source, Ue4ssLayout.New).Files, _planner.Plan(mods, Source).Files);
    }

    [Theory]
    [InlineData(Ue4ssLayout.New)]
    [InlineData(Ue4ssLayout.Old)]
    public void A_script_folder_comes_from_the_later_mod_only_even_the_files_that_mod_does_not_have(Ue4ssLayout layout)
    {
        var plan = _planner.Plan(
        [
            Make.Mod(1, "A", Make.Script("Camo/Scripts/main.lua"), Make.Script("Camo/Scripts/extra.lua"), Make.Script("Other/Scripts/main.lua"), Make.PakFile("a.pak")),
            Make.Mod(2, "B", Make.Script("CAMO/Scripts/config.lua")),
            Make.Mod(3, "C", Make.Script("camo/scripts/MAIN.lua"), Make.Script("camo/enabled.txt")),
            Make.Mod(4, "D", Make.Script("Camo2/Scripts/main.lua")),
        ], Source, layout);

        string Path(string rest) => Ue4ssPaths.ModsRoot(layout) + "/" + rest;
        Assert.Equal(
        [
            Path("Other/Scripts/main.lua"),
            Make.Mods + "0001-A/a.pak",
            Path("camo/scripts/MAIN.lua"),
            Path("camo/enabled.txt"),
            Path("Camo2/Scripts/main.lua"),
        ], plan.Files.Select(f => f.Target.RelativePath));
        Assert.Equal([Path("Camo/Scripts/main.lua"), Path("Camo/Scripts/extra.lua"), Path("CAMO/Scripts/config.lua")], plan.Overridden.Select(f => f.Target.RelativePath));
        Assert.Equal(8, plan.All.Count);
    }

    [Theory]
    [InlineData(Ue4ssLayout.New)]
    [InlineData(Ue4ssLayout.Old)]
    public void The_shared_folder_and_logic_mods_are_decided_file_by_file(Ue4ssLayout layout)
    {
        var plan = _planner.Plan(
        [
            Make.Mod(1, "A", Make.Script("shared/Lib/a.lua"), Make.Script("shared/Lib/both.lua"), Make.LogicPak("Menu.pak"), Make.LogicPak("OnlyA.pak")),
            Make.Mod(2, "B", Make.Script("Shared/lib/BOTH.lua"), Make.LogicPak("menu.PAK")),
        ], Source, layout);

        Assert.Equal(["a.lua", "OnlyA.pak", "BOTH.lua", "menu.PAK"], plan.Files.Select(f => Path.GetFileName(f.Target.RelativePath)));
        Assert.Equal(["both.lua", "Menu.pak"], plan.Overridden.Select(f => Path.GetFileName(f.Target.RelativePath)));
    }

    [Fact]
    public void Files_of_UE4SS_itself_are_never_planned_from_a_mod()
    {
        var core = Make.Other(FileKind.Ue4ssCore, TargetRoot.Game, Ue4ssPaths.Proxy);

        var plan = _planner.Plan([Make.Mod(1, "A", core, Make.Script("Foo/Scripts/main.lua"))], Source, Ue4ssLayout.New);

        Assert.Equal([FileKind.Ue4ssMod], plan.All.Select(f => f.Kind));
    }

    [Fact]
    public void The_length_limit_applies_to_the_path_in_the_layout_in_use()
    {
        // Fits only without the "ue4ss/" of the new layout.
        var name = new string('a', LoadOrderPlanner.MaxRelativePathLength - (Ue4ssPaths.ModsRoot(Ue4ssLayout.Old) + "/Foo/").Length);
        ModPackage[] mods = [Make.Mod(1, "Long", Make.Script("Foo/" + name))];

        Assert.Single(_planner.Plan(mods, Source, Ue4ssLayout.Old).Files);
        Assert.Contains("太长", Assert.Single(_planner.Plan(mods, Source, Ue4ssLayout.New).Refused).Message);
    }

    [Fact]
    public void Same_root_relative_path_in_different_roots_is_not_the_same_target()
    {
        var plan = _planner.Plan(
        [
            Make.Mod(1, "A", Make.Other(FileKind.WorldGenSave, TargetRoot.LocalAppData, "Saved/SaveGames/X_WorldGen.sav")),
            Make.Mod(2, "B", Make.Other(FileKind.Movie, TargetRoot.Game, "Saved/SaveGames/X_WorldGen.sav")),
        ], Source);

        Assert.Equal(2, plan.Files.Count);
        Assert.Empty(plan.Overridden);
    }

    [Fact]
    public void Nothing_enabled_gives_an_empty_plan()
    {
        var plan = _planner.Plan([], Source);

        Assert.Empty(plan.Files);
        Assert.Empty(plan.Overridden);
        Assert.Empty(plan.All);
    }

    [Fact]
    public void A_path_too_long_for_windows_refuses_only_that_mod_and_names_the_file()
    {
        var okName = new string('a', LoadOrderPlanner.MaxRelativePathLength - (Make.Mods + "0001-Long/").Length - 4) + ".pak";
        var tooLong = "b" + okName;

        Assert.Single(_planner.Plan([Make.Mod(1, "Long", Make.PakFile(okName))], Source).Files);
        ModPackage[] mods = [Make.Mod(1, "Fine", Make.PakFile("a.pak")), Make.Mod(2, "Long", Make.PakFile("ok.pak"), Make.PakFile(tooLong)), Make.Mod(3, "Last", Make.PakFile("c.pak"))];
        var plan = _planner.Plan(mods, Source);
        var refused = Assert.Single(plan.Refused);
        Assert.Equal(mods[1].Id, refused.ModId);
        Assert.Contains("太长", refused.Message);
        Assert.Contains(tooLong, refused.Message);
        // Nothing of it, and its number stays free: the mod after it does not move.
        Assert.Equal([Make.Mods + "0001-Fine/a.pak", Make.Mods + "0003-Last/c.pak"], plan.All.Select(f => f.Target.RelativePath));
        Assert.Equal(plan.All, plan.Files);

        var longVoice = GameFolders.VoiceMod + "/" + new string('v', 200) + ".ogg";
        plan = _planner.Plan([Make.Mod(1, "Voice", Make.Other(FileKind.VoiceOver, TargetRoot.Game, longVoice), Make.PakFile("v.pak")), mods[0]], Source);
        Assert.Single(plan.Refused);
        Assert.Equal(Make.Mods + "0002-Fine/a.pak", Assert.Single(plan.Files).Target.RelativePath);
    }

    [Fact]
    public void A_refused_mod_does_not_take_a_script_folder_from_another()
    {
        var plan = _planner.Plan(
        [
            Make.Mod(1, "Good", Make.Script("Foo/Scripts/main.lua")),
            Make.Mod(2, "Long", Make.Script("Foo/Scripts/main.lua"), Make.Script("Foo/" + new string('x', 150))),
        ], Source, Ue4ssLayout.New);

        Assert.Single(plan.Refused);
        Assert.Single(plan.Files);
        Assert.Empty(plan.Overridden);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    [InlineData("name.")]
    [InlineData("CON")]
    [InlineData("a:b")]
    public void A_folder_name_that_is_not_one_safe_segment_refuses_the_mod(string folderName)
    {
        var plan = _planner.Plan([Make.Mod(1, folderName, Make.PakFile("a.pak")), Make.Mod(2, "Fine", Make.PakFile("b.pak"))], Source);
        Assert.Contains("文件夹名", Assert.Single(plan.Refused).Message);
        Assert.Single(plan.Files);
    }

    [Fact]
    public void A_pak_that_is_not_below_the_managed_folder_refuses_the_mod()
    {
        var stray = new ModFile("a.pak", FileKind.Pak, InstallTarget.Create(TargetRoot.Game, GameFolders.Paks + "/a.pak"), 1, true);
        var wrongRoot = new ModFile("a.pak", FileKind.Pak, InstallTarget.Create(TargetRoot.LocalAppData, Make.Mods + "a.pak"), 1, true);

        var plan = _planner.Plan([Make.Mod(1, "Stray", stray), Make.Mod(2, "Wrong", wrongRoot)], Source);
        Assert.Equal(2, plan.Refused.Count);
        Assert.Empty(plan.All);
    }

    [Fact]
    public void More_mods_than_numbers_stops_the_plan()
    {
        var mods = Enumerable.Range(1, 10_000).Select(i => Make.Mod(i, "M" + i, Make.PakFile("a.pak"))).ToArray();

        Assert.Equal(9999, _planner.Plan(mods[..9999], Source).Files.Count);
        Assert.Equal(Make.Mods + "9999-M9999/a.pak", _planner.Plan(mods[..9999], Source).Files[^1].Target.RelativePath);
        Assert.Contains("9999", Assert.Throws<InvalidOperationException>(() => _planner.Plan(mods, Source)).Message);
    }

    [Fact]
    public void A_priority_model_in_which_numbered_folders_do_not_work_is_refused_up_front()
    {
        Assert.Throws<ArgumentException>(() => new LoadOrderPlanner(new EarlierPathWins()));
        Assert.Throws<ArgumentNullException>(() => new LoadOrderPlanner(null!));
    }

    private sealed class EarlierPathWins : IPakPriority
    {
        public IReadOnlyList<MountedPak> Sort(IEnumerable<MountedPak> paks) =>
            [.. paks.OrderByDescending(p => p.GameRelativePath, StringComparer.OrdinalIgnoreCase)];
    }
}
