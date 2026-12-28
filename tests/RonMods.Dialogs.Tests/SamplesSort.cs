using RonMods.Contracts;

namespace RonMods.Dialogs.Tests;

/// <summary>Every kind of reason once.</summary>
internal static class SamplesSort
{
    private static readonly string[] Names = ["真实枪声（Weapons.bank）", "Tactical Gunfire 枪声重制", "LSPD SWAT 制服包", "FBI HRT 装备包", "多地形迷彩作战服（MultiCam / MultiCam Black / AOR1 / AOR2 / Ranger Green 全套）", "战术背心贴图", "夜视仪白磷效果", "夜视仪白磷效果 1.1 补丁"];
    private static Guid Id(int n) => new(n, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    public static string Name(Guid id) => Names[Enumerable.Range(0, Names.Length).First(n => Id(n) == id)];

    public static OrderProposal Plan(IReadOnlyList<OrderChoice> choices) => new(Id(99), [], [],
    [
        new(Id(6), Id(7), OrderReason.Patch, 3, 40, true, ["ReadyOrNot/Content/NVG/M_White.uasset"]),
        new(Id(4), Id(5), OrderReason.Hidden, 12, 1_860, true, ["ReadyOrNot/Content/Vest/T_JPC.uasset"]),
        new(Id(2), Id(3), OrderReason.LessCovered, 24, 310, false, ["ReadyOrNot/Content/Vest/SK_JPC.uasset"]),
        new(Id(0), Id(1), null, 1, 1, false, ["ReadyOrNot/Content/FMOD/Desktop/Weapons.bank"]),
    ]);
}
