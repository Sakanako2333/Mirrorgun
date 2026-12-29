using RonMods.Contracts;

namespace RonMods.App.Demo;

// The health check, made up like the rest: one report without anything to do and one with a bit of everything.
public sealed partial class DemoManager
{
    public async Task<HealthReport> CheckHealthAsync(CancellationToken ct)
    {
        await Task.Delay(_options.WorkDuration / 2, ct);
        var items = _options.Unwell ? UnwellItems() : WellItems();
        var suspects = _options.Unwell ? DemoSuspects().ToList() : [];
        var text = $"Mirrorgun demo\n{string.Join('\n', suspects.Select(s => $"[{s.Confidence}] {s.Name}: {s.Problem}").Concat(items.Select(i => $"[{i.Level}] {i.Area}: {i.Message}")))}";
        return new HealthReport(DateTimeOffset.Now, items, text) { Suspects = suspects };
    }

    private ModPackage? Called(string folder) => _mods.Values.FirstOrDefault(m => m.FolderName == folder);

    private static HealthItem Item(HealthArea area, HealthLevel level, string message, params string[] details) => new(area, level, message, details);

    private static List<HealthItem> WellItems() =>
    [
        Item(HealthArea.Game, HealthLevel.Good, Tr("找到了游戏，版本是 17438516。上次应用之后游戏没有更新过。")),
        Item(HealthArea.Game, HealthLevel.Good, Tr("游戏自带的文件没有发现改动，也没有别人放的 pak。")),
        Item(HealthArea.Installed, HealthLevel.Good, Tr("装进游戏的文件都在，内容也对。")),
        Item(HealthArea.Mods, HealthLevel.Good, Tr("启用的 Mod 都装进了游戏。")),
        Item(HealthArea.Tools, HealthLevel.Good, Tr("现在没有 Mod 需要 UE4SS、ronbank 或 ReShade。")),
        Item(HealthArea.LastRun, HealthLevel.Good, Tr("没有找到闪退记录。")),
    ];

    private List<HealthItem> UnwellItems()
    {
        var items = new List<HealthItem>
        {
            Item(HealthArea.Game, HealthLevel.Warning, Trf($"游戏自带的 {DemoData.ChangedGameFiles.Length} 个文件被改过，可能是手动覆盖的。游戏出问题时，可以用“还原成原版”。"), DemoData.ChangedGameFiles),
            Item(HealthArea.Game, HealthLevel.Good, Tr("找到了游戏，版本是 17438516。上次应用之后游戏没有更新过。")),
            Item(HealthArea.Installed, HealthLevel.Problem, Tr("有 1 个装进游戏的文件不见了，可能是被杀毒软件拿走的。点“应用”会重新放进去。"), "ReadyOrNot/Content/Paks/~mods/0004-MP5SD6/pakchunk99-Mods_MP5SD6_P.pak") with { ModId = Called("MP5SD6")?.Id },
            Item(HealthArea.Mods, HealthLevel.Warning, Tr("“主菜单音乐替换”换的 MainMenu.bank 在现在的游戏里没有对应的原文件，装上可能没有效果。")) with { ModId = Called("MainMenu_Music")?.Id },
            Item(HealthArea.Mods, HealthLevel.Info, Tr("有 4 处冲突。选中 Mod，可以看到是谁生效。")),
            Item(HealthArea.Tools, HealthLevel.Good, Tr("现在没有 Mod 需要 UE4SS、ronbank 或 ReShade。")),
            Item(HealthArea.LastRun, HealthLevel.Warning, Tr("最近闪退过 4 次，最后一次在昨天 23:37。闪退不一定和 Mod 有关。"), "Unhandled Exception: EXCEPTION_ACCESS_VIOLATION reading address 0x0000000000000018"),
        };
        if (State is { } state && state.Mods.Count(m => m.Blocked is not null) is > 0 and var blocked)
        {
            var needed = Item(HealthArea.Tools, HealthLevel.Problem, Trf($"{blocked} 个启用的 Mod 没有装进游戏，还差 UE4SS。在主界面点“下载 UE4SS”就能装好。"));
            items[items.FindIndex(i => i.Area == HealthArea.Tools)] = needed;
        }
        return items;
    }

    private IEnumerable<HealthSuspect> DemoSuspects()
    {
        if (Called("KillFeed") is { } script)
            yield return new(script.Id, script.Name, SuspectConfidence.Likely, Tr("脚本运行到一半出错了，多半是游戏更新后这个 Mod 没有跟上。"), Tr("上次运行时，日志里有 3 行写到了它的脚本文件。"),
                Tr("先去它的 Nexus 页面看有没有新版。没有的话，停用它，点“应用”再试。"),
            [
                @"[Lua] Error: D:\Game\ReadyOrNot\Binaries\Win64\ue4ss\Mods\KillFeed\Scripts\main.lua:142: attempt to index a nil value (local 'pawn')",
                @"stack traceback: D:\Game\ReadyOrNot\Binaries\Win64\ue4ss\Mods\KillFeed\Scripts\main.lua:142: in function 'OnKilled'",
                @"[Lua] Error: D:\Game\ReadyOrNot\Binaries\Win64\ue4ss\Mods\KillFeed\Scripts\main.lua:87: attempt to call a nil value (field 'GetTeam')",
            ]);
        if (Called("FBI_HRT") is { } gear)
            yield return new(gear.Id, gear.Name, SuspectConfidence.Possible, Tr("游戏启动后几秒就闪退，可能和刚加的 pak 有关。"), Tr("4 次闪退里有 3 次在同一个地方，都发生在导入它之后。这只是猜测。"),
                Tr("停用它，点“应用”，再启动游戏看看。还是闪退的话，就不是它。"), []);
        yield return new(null, Tr("显卡驱动"), SuspectConfidence.Possible, Tr("显卡停止了响应，不一定是 Mod 引起的。"), Tr("4 次闪退里有 1 次提到了显卡。"), Tr("先更新显卡驱动，再把画质调低一档试试。"),
            ["LowLevelFatalError: D3D device removed. Reason: DXGI_ERROR_DEVICE_HUNG"]);
    }
}
