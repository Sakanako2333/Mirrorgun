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

    /// <summary>The paks of the third mod are in the game as number 5, 3 or 1 and cannot be renamed.</summary>
    [Theory]
    [InlineData(5, false, "1,2,5,6")]
    [InlineData(3, false, "1,2,3,4")]
    // Too many come before it now. One that can be renamed gets the next number; one that cannot keeps its own, and nobody else gets that.
    [InlineData(1, false, "1,2,3,4")]
    [InlineData(1, true, "2,3,1,4")]
    [InlineData(5, true, "1,2,5,6")]
    public void Numbers_that_cannot_change_are_counted_around(int installed, bool frozen, string expected)
    {
        var mods = Enumerable.Range(1, 4).Select(i => Make.Mod(i, $"M{i}", Make.PakFile("x.pak"))).ToArray();
        var pins = new SlotPins(new Dictionary<Guid, int> { [mods[2].Id] = installed }, frozen ? new HashSet<Guid> { mods[2].Id } : []);
        var plan = _planner.Plan(mods, Source, Ue4ssLayout.New, pins);
        Assert.Equal(expected, string.Join(',', plan.Files.Select(f => int.Parse(f.Target.RelativePath.AsSpan(Make.Mods.Length, 4)))));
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

    /// <summary>Only mods with the same content, and a patch and its mod, get here with one folder. The others are kept apart before, see Rivals in the manager.</summary>
    [Theory]
    [InlineData(Ue4ssLayout.New)]
    [InlineData(Ue4ssLayout.Old)]
    public void A_script_folder_is_decided_file_by_file(Ue4ssLayout layout)
    {
        var plan = _planner.Plan(
        [
            Make.Mod(1, "A", Make.Script("Camo/Scripts/main.lua"), Make.Script("Camo/Scripts/extra.lua"), Make.PakFile("a.pak")),
            Make.Mod(2, "Patch", Make.Script("camo/scripts/MAIN.lua")),
        ], Source, layout);
        string Path(string rest) => Ue4ssPaths.ModsRoot(layout) + "/" + rest;
        Assert.Equal([Path("Camo/Scripts/extra.lua"), Make.Mods + "0001-A/a.pak", Path("camo/scripts/MAIN.lua")], plan.Files.Select(f => f.Target.RelativePath));
        Assert.Equal([Path("Camo/Scripts/main.lua")], plan.Overridden.Select(f => f.Target.RelativePath));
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

    /// <summary>Whether it fits depends on where the game is. Only the engine knows that, see FindTooLong.</summary>
    [Fact]
    public void A_long_path_is_no_reason_to_refuse_a_mod()
    {
        var name = new string('a', 180);
        var plan = _planner.Plan([Make.Mod(1, "Pak", Make.PakFile(name + ".pak")), Make.Mod(2, "Script", Make.Script("Foo/" + name)), Make.Mod(3, "Voice", Make.Other(FileKind.VoiceOver, TargetRoot.Game, $"{GameFolders.VoiceMod}/{name}.ogg"))], Source);
        Assert.Empty(plan.Refused);
        Assert.Equal(3, plan.Files.Count);
    }

    [Fact]
    public void A_refused_mod_does_not_take_a_script_folder_from_another()
    {
        var plan = _planner.Plan(
        [
            Make.Mod(1, "Good", Make.Script("Foo/Scripts/main.lua")),
            Make.Mod(2, "Bad", Make.Script("Foo/Scripts/main.lua"), Make.PakFile("a.pak")) with { FolderName = "a/b" },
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
