using System.Reflection;

namespace RonMods.SandboxTool;

/// <summary>What another program does to a pak.</summary>
internal enum Hold { None, CannotBeRead, CannotBeDeleted }

/// <param name="Scene">The folder in scenes.zip, see TryOut.cs of the end-to-end tests.</param>
internal sealed record Preset(string Key, string Scene, string Name, string About)
{
    public Hold Hold { get; init; }
    /// <summary>Each of 1 GB.</summary>
    public int BigPaks { get; init; }

    private const string ByHand = "1-手动放的", Vortex = "2-Vortex和手动放的", Clean = "3-干净的游戏和一批压缩包";

    public static IReadOnlyList<Preset> All { get; } =
    [
        new("hand", ByHand, "手动放的 Mod", "游戏里有 11 个 pak、3 个脚本，还有别的工具和语音"),
        new("vortex", Vortex, "Vortex 和手动放的", "3 个 Mod 由 Vortex 部署，其他是手动放的"),
        new("unreadable", ByHand, "有一个 pak 读不了", "和第一个一样，但 CleanHUD 被别的程序占用") { Hold = Hold.CannotBeRead },
        new("undeletable", ByHand, "有一个 pak 删不掉", "和第一个一样，但 CleanHUD 能读、不能删") { Hold = Hold.CannotBeDeleted },
        new("big", ByHand, "很大的 pak", "多放 3 个 1 GB 的，试速度和中途取消，要 10 GB 空间") { BigPaks = 3 },
        new("clean", Clean, "干净的游戏", "没有 Mod，Downloads 里有一批压缩包可以导入"),
    ];

    /// <summary>What to do and what to expect: the part of 步骤.txt below "== name ==".</summary>
    public string Steps
    {
        get
        {
            using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("steps.txt")!);
            var parts = reader.ReadToEnd().ReplaceLineEndings("\n").Split("\n== ");
            return parts.Select(p => p.Split(" ==\n", 2)).First(p => p.Length == 2 && p[0] == Name)[1].Trim();
        }
    }
}
