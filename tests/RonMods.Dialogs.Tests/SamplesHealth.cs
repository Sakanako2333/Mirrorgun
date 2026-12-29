using RonMods.Contracts;

namespace RonMods.Dialogs.Tests;

internal static class SamplesHealth
{
    public static readonly ModPackage Script = Samples.Mod("击杀提示 Kill Feed", "1.4");
    public static readonly ModPackage Gear = Samples.Mod("多地形迷彩作战服（MultiCam / MultiCam Black / AOR1 / AOR2 / Ranger Green 全套）", "2.2");

    private static HealthItem Item(HealthArea area, HealthLevel level, string message, params string[] details) => new(area, level, message, details);

    public static HealthReport Good() => new(new DateTimeOffset(2026, 12, 27, 15, 4, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 27, 15, 4, 0))),
    [
        Item(HealthArea.Game, HealthLevel.Good, "找到了游戏，版本是 24942528。上次应用之后游戏没有更新过。"),
        Item(HealthArea.Game, HealthLevel.Good, "游戏自带的文件没有发现改动。"),
        Item(HealthArea.Installed, HealthLevel.Good, "装进游戏的 42 个文件都在，内容也对。"),
        Item(HealthArea.Mods, HealthLevel.Good, "启用的 Mod 都装进了游戏。"),
        Item(HealthArea.Tools, HealthLevel.Good, "UE4SS 4.0.0 已经装好。"),
        Item(HealthArea.LastRun, HealthLevel.Good, "ronbank 加载了 2 个声音文件。", @"ModBanks\M110.bank", @"ModBanks\AK.bank"),
    ], "Mirrorgun report");

    public static HealthReport Bad() => Good() with
    {
        Items =
        [
            Item(HealthArea.Game, HealthLevel.Warning, "游戏里有 14 个不是由本工具安装的 pak。它们会照常加载，还可能和列表里的 Mod 冲突。", Enumerable.Range(1, 14).Select(i => $"ReadyOrNot/Content/Paks/pakchunk99-Old{i:00}_P.pak").ToArray()),
            Item(HealthArea.Game, HealthLevel.Good, "找到了游戏，版本是 24942528。上次应用之后游戏没有更新过。"),
            Item(HealthArea.Installed, HealthLevel.Problem, "这个 Mod 有 1 个文件不见了，可能是被杀毒软件拿走的。点“应用”会重新放进去。", "ReadyOrNot/Content/Paks/~mods/0004-Camo/pakchunk99-Mods_Camo_P.pak") with { ModId = Gear.Id },
            Item(HealthArea.Mods, HealthLevel.Info, "有 4 处冲突。选中 Mod，可以看到是谁生效。"),
            Item(HealthArea.Tools, HealthLevel.Problem, "3 个启用的 Mod 没有装进游戏，还差 UE4SS。在主界面点“下载 UE4SS”就能装好。"),
            Item(HealthArea.LastRun, HealthLevel.Warning, "最近闪退过 4 次，最后一次在 12 月 26 日 23:37。闪退不一定和 Mod 有关。", "Unhandled Exception: EXCEPTION_ACCESS_VIOLATION reading address 0x0000000000000018"),
            Item(HealthArea.LastRun, HealthLevel.Good, "ronbank 加载了 2 个声音文件。", @"ModBanks\M110.bank", @"ModBanks\AK.bank"),
        ],
        Suspects =
        [
            new(Script.Id, Script.Name, SuspectConfidence.Likely, "脚本运行到一半出错了，多半是游戏更新后这个 Mod 没有跟上。", "上次运行时，日志里有 2 行写到了它的脚本文件。", "先去它的 Nexus 页面看有没有新版。没有的话，停用它，点“应用”再试。",
            [
                @"[Lua] Error: D:\Game\ReadyOrNot\Binaries\Win64\ue4ss\Mods\KillFeed\Scripts\main.lua:142: attempt to index a nil value (local 'pawn')",
                @"[Lua] Error: D:\Game\ReadyOrNot\Binaries\Win64\ue4ss\Mods\KillFeed\Scripts\main.lua:87: attempt to call a nil value (field 'GetTeam')",
            ]),
            new(Gear.Id, Gear.Name, SuspectConfidence.Possible, "游戏启动后几秒就闪退，可能和刚加的 pak 有关。", "4 次闪退里有 3 次在同一个地方，都发生在导入它之后。这只是猜测。", "停用它，点“应用”，再启动游戏看看。还是闪退的话，就不是它。", []),
            new(null, "显卡驱动", SuspectConfidence.Possible, "显卡停止了响应，不一定是 Mod 引起的。", "4 次闪退里有 1 次提到了显卡。", "先更新显卡驱动，再把画质调低一档试试。", ["LowLevelFatalError: D3D device removed. Reason: DXGI_ERROR_DEVICE_HUNG"]),
        ],
    };

    /// <summary>A manager with both mods in its list. Without a report its check only ends when it is cancelled.</summary>
    public static FakeManager Manager(HealthReport? report)
    {
        var manager = new FakeManager { Health = report is null ? async ct => { await Task.Delay(Timeout.Infinite, ct); return Good(); } : _ => Task.FromResult(report) };
        manager.State = manager.State! with { Mods = [new ModRow(Script, true, 0, true, [], []), new ModRow(Gear, true, 1, true, [], [])] };
        return manager;
    }
}
