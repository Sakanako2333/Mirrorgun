using RonMods.Contracts;
using RonMods.Dialogs.TakeOver;

namespace RonMods.Dialogs.Tests;

public sealed class TakeOverTests
{
    private const string Mods = "ReadyOrNot/Binaries/Win64/ue4ss/Mods/";
    private const string Paks = "ReadyOrNot/Content/Paks/";

    private static HandPlacedMod Script(string name, bool off = false) =>
        new(HandPlacedKind.Script, name, Mods + name, [new($"{Mods}{name}/Scripts/main.lua", 13_374, 1), new($"{Mods}{name}/Scripts/config.lua", 937, 1)]) { IsWholeFolder = true, IsOff = off };

    private static HandPlacedMod Pak(string name, string file, long size = 40_000_000) => new(HandPlacedKind.Pak, name, Paks + file, [new(Paks + file, size, 1)]) { IsOff = file.EndsWith(".disabled", StringComparison.Ordinal) };

    internal static TakeOverPlan Plan() => new(
    [
        Pak("NoTraps", "pakchunk999-NoTraps_P.pak", 239_000), Pak("zz_WeaponsFree_Scoring_5", "pakchunk99-zz_WeaponsFree_Scoring_5_P.pak", 3_675),
        Pak("ExsaitX_Armory_V2_Assets", "pakchunk99-Mods_ExsaitX_Armory_V2_Assets_P.pak", 310_000_000), Pak("ExsaitX_Armory_V2_BluePrints", "pakchunk99-Mods_ExsaitX_Armory_V2_BluePrints_P.pak"),
        Pak("KFC_HUD", "pakchunk999-KFC_HUD_P.pak") with { SameAs = "KFC HUD" }, Pak("PlayerHealthHUD", "pakchunk99-Mod_PlayerHealthHUD_P.pak.disabled"),
        Script("WeaponsFree"), Script("KFCGamepadFix"), Script("OldTool", off: true),
    ], ["ReadyOrNot/Binaries/Win64/ue4ss/", "ReadyOrNot/Binaries/Win64/dwmapi.dll", "ReadyOrNot/Content/VO_MOD/SWATJudge/"]);

    internal static TakeOverPlan Many(int count) => new([.. Enumerable.Range(1, count).Select(i => Pak($"Some very long name of a mod that nobody can read at once, number {i:000}", $"pakchunk99-Mod{i:000}_P.pak"))], []);

    private static (TakeOverViewModel Model, List<IReadOnlyList<TakeOverMod>?> Answers) Open(TakeOverPlan? plan = null)
    {
        var (model, answers) = (new TakeOverViewModel(plan ?? Plan()), new List<IReadOnlyList<TakeOverMod>?>());
        model.CloseRequested += answers.Add;
        return (model, answers);
    }

    private static BindRow Row(TakeOverViewModel model, string name) => model.Rows.Single(r => r.Name == name);

    [Fact]
    public void Nothing_is_chosen_at_first_and_nothing_goes_on_without_a_choice()
    {
        var (model, answers) = Open();
        Assert.DoesNotContain(model.Choices, c => c.IsChosen);
        Assert.Equal("下一步", model.PrimaryText);
        model.NextCommand.Execute(null);
        Assert.True(model.IsChoosing);
        Assert.Contains("勾选", model.Hint);
        Assert.Empty(answers);
        model.Choices[0].IsChosen = true;
        Assert.Empty(model.Hint);
        model.CancelCommand.Execute(null);
        Assert.Null(Assert.Single(answers));
    }

    [Fact]
    public void One_alone_needs_no_second_page()
    {
        var (model, answers) = Open();
        model.Choices.Single(c => c.Name == "NoTraps").IsChosen = true;
        model.Choices.Single(c => c.Name == "KFC_HUD").IsChosen = true;
        Assert.Equal("开始接管", model.PrimaryText);
        model.NextCommand.Execute(null);
        Assert.Equal(["NoTraps", "KFC_HUD"], Assert.Single(answers)!.Select(m => m.Name));
    }

    [Fact]
    public void Paks_and_scripts_are_bound_in_any_mixture_and_taken_apart_again()
    {
        var (model, answers) = Open();
        model.SelectAllCommand.Execute(null);
        model.NextCommand.Execute(null);
        Assert.True(model.IsBinding);
        // What the library has already is not offered.
        Assert.Equal(8, model.Rows.Count);
        Assert.DoesNotContain(model.Rows, r => r.Name == "KFC_HUD");
        Assert.Contains("另有 1 个", model.Summary);

        Row(model, "NoTraps").IsPicked = true;
        model.BindCommand.Execute(null);
        Assert.Contains("两项", model.Hint);
        Row(model, "KFCGamepadFix").IsPicked = Row(model, "WeaponsFree").IsPicked = true;
        model.BindCommand.Execute(null);
        // Called like the script that stands first.
        var bound = model.Rows.Single(r => r.IsBound);
        Assert.Equal(("KFCGamepadFix", 3, false), (bound.Name, bound.Parts.Count, bound.HasRemark));
        Assert.Equal(6, model.Rows.Count);
        Assert.DoesNotContain(model.Rows, r => r.IsPicked);

        // A bound one can take in more. The name the player gave stays, and it is said that something off will run.
        bound.Name = "My set";
        bound.IsPicked = Row(model, "OldTool").IsPicked = true;
        model.BindCommand.Execute(null);
        bound = model.Rows.Single(r => r.IsBound);
        Assert.Equal(("My set", 4), (bound.Name, bound.Parts.Count));
        Assert.Contains("已停用", bound.Remark);

        bound.Name = " ";
        model.NextCommand.Execute(null);
        Assert.Contains("名称", model.Hint);
        Assert.Empty(answers);
        bound.Name = " My set ";
        model.NextCommand.Execute(null);
        var mods = Assert.Single(answers)!;
        Assert.Equal(4, mods.Single(m => m.Name == "My set").Parts.Count);
        // Every one of them exactly once.
        Assert.Equal(Plan().Mods.Select(m => m.Place).Order(), mods.SelectMany(m => m.Parts).Select(p => p.Place).Order());

        bound.UnbindCommand.Execute(null);
        Assert.Equal(8, model.Rows.Count);
        Assert.DoesNotContain(model.Rows, r => r.IsBound);
    }

    [Fact]
    public void A_step_back_keeps_what_was_bound_as_long_as_all_of_it_is_chosen()
    {
        var (model, _) = Open();
        model.SelectAllCommand.Execute(null);
        model.NextCommand.Execute(null);
        Row(model, "NoTraps").IsPicked = Row(model, "WeaponsFree").IsPicked = true;
        model.BindCommand.Execute(null);
        model.BackCommand.Execute(null);
        model.Choices.Single(c => c.Name == "OldTool").IsChosen = false;
        model.NextCommand.Execute(null);
        Assert.Single(model.Rows, r => r.IsBound);
        Assert.Equal(6, model.Rows.Count);
        model.BackCommand.Execute(null);
        model.Choices.Single(c => c.Name == "NoTraps").IsChosen = false;
        model.NextCommand.Execute(null);
        Assert.DoesNotContain(model.Rows, r => r.IsBound);
        Assert.Contains(model.Rows, r => r.Name == "WeaponsFree");
    }

    [Fact]
    public void Names_that_sound_alike_are_offered_and_not_bound_without_asking()
    {
        var (model, _) = Open();
        model.SelectAllCommand.Execute(null);
        model.NextCommand.Execute(null);
        Assert.DoesNotContain(model.Rows, r => r.IsBound);
        Assert.Equal(["ExsaitX_Armory_V2_Assets、ExsaitX_Armory_V2_BluePrints", "WeaponsFree、zz_WeaponsFree_Scoring_5"], model.Likely.Select(l => l.Text).Order(StringComparer.Ordinal));
        model.Likely.Single(l => l.Text.StartsWith("WeaponsFree", StringComparison.Ordinal)).BindCommand.Execute(null);
        Assert.Equal("WeaponsFree", Assert.Single(model.Rows, r => r.IsBound).Name);
        Assert.Single(model.Likely);
    }

    [Theory]
    [InlineData("WANTED_Agency", "WANTED_Boat", false)]
    [InlineData("ExsaitX_BCM", "ExsaitX_APC9K", false)]
    [InlineData("Weapons", "WeaponPack", false)]
    [InlineData("PW_LaserLED", "PW_StrobeDazzle", false)]
    [InlineData("SealBoostAll", "SealBoost", true)]
    [InlineData("HKG11", "Mods_HKG11_AmmoRows", true)]
    [InlineData("沙漠之鹰改装版", "沙漠之鹰改装版_贴图", true)]
    public void Which_names_sound_alike(string a, string b, bool alike) => Assert.Equal(alike, LikelyPairs.Alike(a, b));

    [Fact]
    public void Two_of_one_name_cannot_be_bound()
    {
        var (model, _) = Open(new([Pak("Rifle", "Rifle_P.pak"), Pak("Rifle", "~mods/Rifle_P.pak"), Pak("Rifle off", "x/Rifle_P.pak.disabled")], []));
        model.SelectAllCommand.Execute(null);
        model.NextCommand.Execute(null);
        Assert.Empty(model.Likely);
        model.Rows[0].IsPicked = model.Rows[2].IsPicked = true;
        model.BindCommand.Execute(null);
        Assert.Contains("Rifle_P.pak", model.Hint);
        Assert.Equal(3, model.Rows.Count);
    }

    [Fact]
    public void Search_and_kind_only_narrow_what_is_shown()
    {
        var (model, answers) = Open();
        model.SelectAllCommand.Execute(null);
        model.NextCommand.Execute(null);
        model.Filter = model.Filters.Single(f => f.Kind == HandPlacedKind.Script);
        Assert.Equal(3, model.Rows.Count);
        model.Search = "gamepad";
        Assert.Equal("KFCGamepadFix", Assert.Single(model.Rows).Name);
        model.Search = "nothing like it";
        Assert.True(model.FindsNothing);
        model.NextCommand.Execute(null);
        Assert.Equal(9, Assert.Single(answers)!.Count);
    }

    [Fact]
    public void The_parts_of_a_mod_in_the_library_are_ticked_together_and_two_copies_of_one_are_not()
    {
        var (tool, rifle) = (Guid.NewGuid(), Guid.NewGuid());
        var (model, answers) = Open(new(
        [
            Script("Tool") with { SameAs = "Tool", SameAsId = tool, IsPartOfSame = true }, Pak("ToolData", "ToolData_P.pak") with { SameAs = "Tool", SameAsId = tool, IsPartOfSame = true },
            Pak("Rifle", "Rifle_P.pak") with { SameAs = "Rifle", SameAsId = rifle }, Pak("Rifle", "~mods/Rifle_P.pak") with { SameAs = "Rifle", SameAsId = rifle },
        ], []));
        model.Choices.Single(c => c.Name == "ToolData").IsChosen = true;
        Assert.Equal(["Tool", "ToolData"], model.Choices.Where(c => c.IsChosen).Select(c => c.Name).Order(StringComparer.Ordinal));
        model.SelectAllCommand.Execute(null);
        model.NextCommand.Execute(null);
        Assert.Equal([1, 1, 2], Assert.Single(answers)!.Select(m => m.Parts.Count).Order());
        model.Choices.Single(c => c.Name == "Tool").IsChosen = false;
        Assert.Equal(2, model.Choices.Count(c => c.IsChosen));
    }
}
