using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>The report as plain text, to be pasted into a chat. Goes to strangers, so nothing personal may be in it.</summary>
internal static partial class HealthText
{
    internal const int MaxLength = 30_000;
    private const int MaxLineLength = 300;

    /// <summary>How much of the long parts is written. Details and log lines get shorter first, then the lists.</summary>
    private sealed record Limits(int Details, int Mods, int Conflicts, int Items);

    private static readonly Limits[] Steps =
    [
        new(40, int.MaxValue, 200, int.MaxValue), new(15, int.MaxValue, 100, int.MaxValue), new(5, int.MaxValue, 50, int.MaxValue), new(2, int.MaxValue, 30, 100),
        new(0, 300, 20, 60), new(0, 150, 10, 40), new(0, 60, 5, 25), new(0, 20, 3, 15),
    ];

    public static string Write(HealthFacts facts, IReadOnlyList<HealthItem> items, IReadOnlyList<HealthSuspect> suspects)
    {
        var text = string.Empty;
        foreach (var limits in Steps)
        {
            text = Hide(Write(facts, items, suspects, limits));
            if (text.Length <= MaxLength) return text;
        }
        var note = "\n" + Tr("报告太长，后面的没有写出来。");
        var end = MaxLength - note.Length;
        return text[..(char.IsHighSurrogate(text[end - 1]) ? end - 1 : end)] + note;
    }

    private static string Write(HealthFacts facts, IReadOnlyList<HealthItem> items, IReadOnlyList<HealthSuspect> suspects, Limits limits)
    {
        var text = new StringBuilder();
        void Line(string line = "")
        {
            // Names come from archives and other players; a line break in one must not look like a new entry.
            var one = line.ReplaceLineEndings(" ");
            text.Append(one.Length <= MaxLineLength || !line.StartsWith("   ", StringComparison.Ordinal) ? one : one[..(char.IsHighSurrogate(one[MaxLineLength - 1]) ? MaxLineLength - 1 : MaxLineLength)] + "…").Append('\n');
        }
        void Section(string title) { Line(); Line($"== {title} =="); }
        void List<T>(IReadOnlyList<T> all, int limit, Action<T> write, Func<int, string> left)
        {
            foreach (var one in all.Take(limit)) write(one);
            if (all.Count > limit) Line("   " + left(all.Count - limit));
        }
        void Details(IReadOnlyList<string> lines) => List(lines, limits.Details, l => Line("   | " + l), n => Trf($"（省略了 {n} 行）"));

        var state = facts.State;
        Line(Trf($"Mirrorgun {typeof(HealthText).Assembly.GetName().Version?.ToString(3)} 游戏体检，{facts.Now.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)}"));
        Line(Trf($"系统：{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}，{CultureInfo.CurrentCulture.Name}"));
        Line(state.Game is { } game ? Trf($"游戏：{game.RootPath}，版本号 {game.BuildId ?? "?"}") : Tr("游戏：没有找到"));

        Section(Tr("可能有问题的 Mod"));
        if (suspects.Count == 0) Line(Tr("日志里没有指向哪个 Mod 的线索。"));
        foreach (var suspect in suspects)
        {
            Line($"* [{(suspect.Confidence == SuspectConfidence.Likely ? Tr("很可能") : Tr("可能"))}] {suspect.Name}");
            Line("  " + Trf($"问题：{suspect.Problem}"));
            Line("  " + Trf($"依据：{suspect.Evidence}"));
            Line("  " + Trf($"建议：{suspect.Advice}"));
            Details(suspect.Lines);
        }

        var enabled = state.Mods.Where(r => r.Enabled).ToArray();
        Section(Trf($"启用的 Mod：{enabled.Length} 个（按优先级从低到高排列，有冲突时优先级更高的生效）"));
        List(enabled, limits.Mods, row => Line(string.Join(" | ", new[]
        {
            $"{row.Order}. {row.Mod.Name}", row.Mod.Version ?? Tr("版本不明"), row.Mod.Source.NexusModId is { } nexus ? $"Nexus {nexus}" : Tr("没有 Nexus 编号"), Kinds(row.Mod),
            row.Blocked is not null ? Tr("没有装进游戏") : row.Applied ? null : Tr("还没有应用"),
        }.OfType<string>())), n => Trf($"（还有 {n} 个 Mod 没有写出来）"));
        Line(Trf($"停用的 Mod：{state.Mods.Count - enabled.Length} 个"));

        var conflicts = state.Conflicts.Worthwhile().Where(c => c.Participants.Count > 1).ToArray();
        Section(Trf($"冲突和补丁：{conflicts.Length} 处"));
        List(conflicts, limits.Conflicts, c => Line($"- {Describe(c)}"), n => Trf($"（还有 {n} 处没有写出来）"));

        Section(Tr("检查结果"));
        // The worst ones stay when the list has to be cut.
        var kept = items.Count <= limits.Items ? items : items.OrderByDescending(i => i.Level).Take(limits.Items).OrderBy(i => i.Area).ThenByDescending(i => i.Level).ToArray();
        foreach (var area in kept.GroupBy(i => i.Area))
        {
            Line($"[{NameOf(area.Key)}]");
            foreach (var item in area)
            {
                Line($"- {NameOf(item.Level)}: {item.Message}");
                Details(item.Details);
            }
        }
        if (kept.Count < items.Count) Line("   " + Trf($"（还有 {items.Count - kept.Count} 条没有写出来）"));
        return text.ToString();
    }

    private static string Describe(ModConflict conflict)
    {
        static string Name(ConflictParticipant p) => p.DisplayName;
        var losers = string.Join(Tr("、"), conflict.Participants.SkipLast(1).Where((_, i) => !conflict.IsSameAsWinner(i)).Select(Name).Distinct());
        var winner = Name(conflict.Participants[^1]);
        var example = conflict.Items.Count == 0 ? string.Empty : conflict.Items[0];
        return conflict.Kind == ConflictKind.NotTogether ? Trf($"{winner} 和 {losers} 不能一起用，{losers} 没有装进游戏：{conflict.Items.Count} 处，例如 {example}")
            : conflict.Kind == ConflictKind.Patch
            ? Trf($"{winner} 是 {losers} 的补丁：{conflict.Items.Count} 个 pak，例如 {example}")
            : Trf($"{winner} 盖过 {losers}：{conflict.Items.Count} 个文件，例如 {example}");
    }

    private static string Kinds(ModPackage mod)
    {
        var kinds = mod.InstallFiles.Select(f => f.Kind).ToHashSet();
        var names = new (FileKind Kind, string Name)[]
        {
            (FileKind.Pak, "pak"), (FileKind.LogicModPak, "LogicMods"), (FileKind.Ue4ssMod, Tr("脚本")), (FileKind.GameDll, "dll"), (FileKind.FmodBank, Tr("声音")),
            (FileKind.VoiceOver, Tr("语音")), (FileKind.Movie, Tr("视频")), (FileKind.WorldGenSave, Tr("地图缓存")), (FileKind.GameConfig, Tr("游戏配置")),
            (FileKind.ReShadePreset, Tr("画面预设")), (FileKind.ReShadeShader, Tr("着色器")),
        }.Where(k => kinds.Contains(k.Kind)).Select(k => k.Name).ToArray();
        return names.Length == 0 ? Tr("没有可安装的文件") : string.Join("+", names);
    }

    private static string NameOf(HealthArea area) => area switch
    {
        HealthArea.Game => Tr("游戏"),
        HealthArea.Installed => Tr("装进游戏的文件"),
        HealthArea.Mods => "mod",
        HealthArea.Tools => Tr("UE4SS、ronbank 和 ReShade"),
        _ => Tr("上次运行"),
    };

    private static string NameOf(HealthLevel level) => level switch
    {
        HealthLevel.Problem => Tr("要处理"),
        HealthLevel.Warning => Tr("注意"),
        HealthLevel.Info => Tr("说明"),
        _ => Tr("正常"),
    };

    // ---- nothing personal ----

    /// <summary>Also the folder of somebody else: some mods write paths of their author's computer into the log.</summary>
    [GeneratedRegex(@"[A-Za-z]:[\\/]+Users[\\/]+(?!%)[^\s\\/\r\n:*?""<>|'()\[\]，。；：,;、（）]+(?: [^\s\\/\r\n:*?""<>|'()\[\]，。；：,;、（）]+)*(?=[\\/\s\r\n:*?""<>|'()\[\]，。；：,;、（）]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex AnyHome();

    private static string Hide(string text) =>
        Hide(text, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName);

    internal static string Hide(string text, string home, string user, string machine)
    {
        const string hidden = "%USERPROFILE%";
        text = AnyHome().Replace(text, hidden);
        if (home.TrimEnd('/', '\\') is { Length: >= 4 } folder)
            // Not C:\Users\Annabel for C:\Users\Anna, and not a file with an extension.
            text = Regex.Replace(text, $@"{string.Join(@"[\\/]+", folder.Split('/', '\\').Select(Regex.Escape))}(?![\w\-]|\.\w)", hidden, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // As a part of a path, e.g. D:\Anna\Mods or \\ANNA-PC\Games; anywhere else it may be an ordinary word.
        text = Segment(text, user, "%USERNAME%");
        return Segment(text, machine, "%COMPUTERNAME%");
    }

    private static string Segment(string text, string name, string hidden) => name.Length < 2 ? text
        : Regex.Replace(text, $@"(?<=[\\/]){Regex.Escape(name)}(?![\w\-]|\.\w)", hidden, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
