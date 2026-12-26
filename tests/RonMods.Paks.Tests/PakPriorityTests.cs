using RonMods.Contracts;

namespace RonMods.Paks.Tests;

public sealed class PakPriorityTests
{
    private readonly PakPriority _priority = new();

    private string[] Order(params string[] paths)
    {
        var paks = paths.Select(p => Make.Pak(p)).ToArray();
        var forward = _priority.Sort(paks).Select(p => p.GameRelativePath).ToArray();
        // The result must not depend on the order the paks are handed in.
        var backward = _priority.Sort(paks.Reverse()).Select(p => p.GameRelativePath).ToArray();
        Assert.Equal(forward, backward);
        return forward;
    }

    [Theory]
    [InlineData("ReadyOrNot/Content/Paks/ReadyOrNot-Windows.pak", 4u)]
    [InlineData("readyornot/content/paks/readyornot-windows.pak", 4u)]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk0-Windows.pak", 3u)]
    [InlineData("ReadyOrNot/Content/Paks/~mods/ReadyOrNot-Windows.pak", 3u)]
    [InlineData("ReadyOrNot/Content/Paks/~mods/0001-Foo/a.pak", 3u)]
    [InlineData("ReadyOrNot/Content/Paks/LogicMods/Menu.pak", 3u)]
    [InlineData("ReadyOrNot/Content/Paks/LogicMods/ReadyOrNot-Menu.pak", 3u)]
    [InlineData("ReadyOrNot/Content/Paks/LogicMods/Sub/Menu_1_P.pak", 203u)]
    [InlineData("Engine/Content/Paks/a.pak", 2u)]
    [InlineData("ReadyOrNot/Saved/Paks/a.pak", 1u)]
    [InlineData("Elsewhere/a.pak", 0u)]
    [InlineData("ReadyOrNot/Content/Paks/a_P.pak", 103u)]
    [InlineData("ReadyOrNot/Content/Paks/a_p.PAK", 103u)]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk99-Mods_Foo_P.pak", 103u)]
    [InlineData("ReadyOrNot/Content/Paks/a_0_P.pak", 103u)]
    [InlineData("ReadyOrNot/Content/Paks/a_1_P.pak", 203u)]
    [InlineData("ReadyOrNot/Content/Paks/a_2_P.pak", 303u)]
    [InlineData("ReadyOrNot/Content/Paks/a_9999_P.pak", 1000003u)]
    [InlineData("ReadyOrNot/Content/Paks/a_3.7_P.pak", 403u)]
    [InlineData("ReadyOrNot/Content/Paks/a_-2_P.pak", 103u)]
    [InlineData("ReadyOrNot/Content/Paks/a_x2_P.pak", 103u)]
    [InlineData("ReadyOrNot/Content/Paks/a__P.pak", 103u)]
    [InlineData("ReadyOrNot/Content/Paks/5_P.pak", 103u)]
    [InlineData("ReadyOrNot/Content/Paks/~mods/Pack_2/5_P.pak", 103u)]
    [InlineData("ReadyOrNot/Content/Paks/a_P_2.pak", 3u)]
    [InlineData("ReadyOrNot/Content/Paks/a_Patch.pak", 3u)]
    [InlineData("ReadyOrNot/Saved/Paks/a_1_P.pak", 201u)]
    public void Read_order_follows_folder_and_patch_suffix(string path, uint expected)
    {
        Assert.Equal(expected, UnrealPakOrder.ReadOrder(UnrealPakOrder.EnginePath(path)));
    }

    [Fact]
    public void Patch_number_overflow_wraps_like_the_engine_instead_of_failing()
    {
        // (2147483647 + 1) * 100 in 32-bit unsigned arithmetic is 0x80000000 * 100 mod 2^32 = 0.
        Assert.Equal(3u, UnrealPakOrder.ReadOrder("ReadyOrNot/Content/Paks/a_99999999999_P.pak"));
    }

    [Fact]
    public void Higher_read_order_wins_whatever_the_names_are()
    {
        var order = Order(
            Make.Mods + "zzz.pak",
            Make.Paks + "aaa_P.pak",
            Make.Paks + "ReadyOrNot-Windows.pak",
            Make.Mods + "0001-A/a_1_P.pak",
            "ReadyOrNot/Saved/Paks/zzz.pak",
            Make.Paks + "pakchunk0-Windows.pak");

        Assert.Equal(
        [
            "ReadyOrNot/Saved/Paks/zzz.pak",
            Make.Paks + "pakchunk0-Windows.pak",
            Make.Mods + "zzz.pak",
            Make.Paks + "ReadyOrNot-Windows.pak",
            Make.Paks + "aaa_P.pak",
            Make.Mods + "0001-A/a_1_P.pak",
        ], order);
    }

    [Fact]
    public void Among_equals_the_alphabetically_later_full_path_wins()
    {
        var order = Order(
            Make.Mods + "0002-B/aaa.pak",
            Make.Mods + "0001-A/zzz.pak",
            Make.Paks + "pakchunk0-Windows.pak",
            Make.Paks + "zz_last.pak",
            Make.Mods + "0010-C/mmm.pak");

        Assert.Equal(
        [
            Make.Paks + "pakchunk0-Windows.pak",
            Make.Paks + "zz_last.pak",
            Make.Mods + "0001-A/zzz.pak",
            Make.Mods + "0002-B/aaa.pak",
            Make.Mods + "0010-C/mmm.pak",
        ], order);
    }

    [Fact]
    public void Logic_mods_rank_by_folder_name_below_the_game_and_managed_paks_unless_they_are_patches()
    {
        var order = Order(
            Make.Mods + "0001-A/a.pak",
            GameFolders.LogicMods + "/zzz.pak",
            GameFolders.LogicMods + "/Menu_P.pak",
            GameFolders.LogicMods + "/Sub/aaa.pak",
            Make.Paks + "pakchunk0-Windows.pak",
            Make.Mods + "0001-A/a_P.pak");

        Assert.Equal(
        [
            GameFolders.LogicMods + "/Sub/aaa.pak",
            GameFolders.LogicMods + "/zzz.pak",
            Make.Paks + "pakchunk0-Windows.pak",
            Make.Mods + "0001-A/a.pak",
            GameFolders.LogicMods + "/Menu_P.pak",
            Make.Mods + "0001-A/a_P.pak",
        ], order);
    }

    [Fact]
    public void The_pakchunk_number_only_counts_as_text()
    {
        var order = Order(Make.Mods + "pakchunk100-Mods_A_P.pak", Make.Mods + "pakchunk99-Mods_B_P.pak", Make.Mods + "pakchunk1000-Mods_C_P.pak");

        Assert.Equal([Make.Mods + "pakchunk100-Mods_A_P.pak", Make.Mods + "pakchunk1000-Mods_C_P.pak", Make.Mods + "pakchunk99-Mods_B_P.pak"], order);
    }

    [Fact]
    public void Letters_compare_without_case_and_other_characters_by_code()
    {
        // 'Z' folds to 'z' (122), which is above '_' (95) and 'a'; unfolded it would be below both.
        Assert.Equal([Make.Mods + "_x.pak", Make.Mods + "a.pak", Make.Mods + "Z.pak"], Order(Make.Mods + "Z.pak", Make.Mods + "a.pak", Make.Mods + "_x.pak"));
        // No culture rules: 'é' (233) is above every ASCII letter, and "a" before "a2" because it is shorter.
        Assert.Equal([Make.Mods + "a.pak", Make.Mods + "z.pak", Make.Mods + "é.pak"], Order(Make.Mods + "é.pak", Make.Mods + "z.pak", Make.Mods + "a.pak"));
        Assert.Equal([Make.Mods + "a/x.pak", Make.Mods + "a2/x.pak"], Order(Make.Mods + "a2/x.pak", Make.Mods + "a/x.pak"));
    }

    [Fact]
    public void Separators_and_case_of_the_folders_do_not_matter()
    {
        var order = Order("ReadyOrNot\\Content\\Paks\\~mods\\b.pak", "readyornot/content/paks/~mods/a.pak", "/ReadyOrNot/Content/Paks/~mods/c_P.pak");

        Assert.Equal(["readyornot/content/paks/~mods/a.pak", "ReadyOrNot\\Content\\Paks\\~mods\\b.pak", "/ReadyOrNot/Content/Paks/~mods/c_P.pak"], order);
    }

    [Fact]
    public void Sorting_ten_thousand_paks_keeps_every_one()
    {
        var paks = Enumerable.Range(0, 10_000).Select(i => Make.Pak($"{Make.Mods}{i % 9999 + 1:D4}-M/p{i}{(i % 3 == 0 ? "_P" : "")}.pak")).ToArray();

        var sorted = _priority.Sort(paks);

        Assert.Equal(paks.Length, sorted.Count);
        Assert.Equal(paks.Length, sorted.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.Empty(_priority.Sort([]));
    }
}
