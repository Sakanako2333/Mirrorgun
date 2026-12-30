using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App;

/// <summary>
/// Stands in front of an interface and writes every call, how it ended and how long it took to the log. A proxy and not
/// a class with one method per call: a new member of the interface is logged without anybody having to think of it.
/// </summary>
internal class LogProxy<T> : DispatchProxy where T : class
{
    private T _target = null!;
    private ActivityLog _log = null!;
    private int _calls;

    public static T Wrap(T target, ActivityLog log)
    {
        var proxy = Create<T, LogProxy<T>>();
        var self = (LogProxy<T>)(object)proxy;
        (self._target, self._log) = (target, log);
        if (target is IModManager manager) LogStates.Follow(manager, log);
        return proxy;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        // Properties and events are asked for all the time and say nothing, and documents with every click on a mod. The clipboard is the player's own business.
        var quiet = method!.IsSpecialName || !typeof(Task).IsAssignableFrom(method.ReturnType) || method.Name is nameof(IShell.GetClipboardTextAsync) or nameof(IModManager.ReadDocumentsAsync);
        if (quiet) return Call(method, args);

        var id = Interlocked.Increment(ref _calls);
        var name = $"{(typeof(T) == typeof(IModManager) ? "操作" : "窗口")} {id} {method.Name}";
        _log.Write($"{name}({LogText.Arguments(method, args, (_target as IModManager)?.State)})");
        var clock = Stopwatch.StartNew();
        try
        {
            var task = (Task)Call(method, args)!;
            _ = task.ContinueWith(done => _log.Write($"{name} {LogText.Outcome(done, clock.ElapsedMilliseconds, method.ReturnType.IsGenericType)}"),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
        catch (Exception e)
        {
            _log.Write($"{name} 出错，{clock.ElapsedMilliseconds} ms：{e}");
            throw;
        }
    }

    private object? Call(MethodInfo method, object?[]? args)
    {
        try { return method.Invoke(_target, args); }
        catch (TargetInvocationException e) when (e.InnerException is { } inner)
        {
            ExceptionDispatchInfo.Throw(inner);
            throw;
        }
    }
}

/// <summary>Writes what changed from one state to the next.</summary>
internal static class LogStates
{
    public static void Follow(IModManager manager, ActivityLog log)
    {
        var last = new Dictionary<string, string>();
        var gate = new Lock();
        manager.StateChanged += (_, state) =>
        {
            lock (gate)
                foreach (var (topic, text) in LogText.Describe(state))
                    if (last.GetValueOrDefault(topic) != text)
                    {
                        last[topic] = text;
                        log.Write($"{topic}：{text}");
                    }
        };
    }
}

/// <summary>
/// Short text for the things that matter when a problem is looked into. Never the notes of a mod: they are personal, and the log
/// is passed on. A type that holds a <see cref="ModPackage"/> or a <see cref="PackMod"/> needs its own line in <see cref="Value"/>, because
/// the text a record makes of itself has everything in it.
/// </summary>
internal static class LogText
{
    private const int MaxItems = 400;

    public static string Arguments(MethodInfo method, object?[]? args, ManagerState? state) =>
        string.Join("，", method.GetParameters().Zip(args ?? [], (p, a) => (p.Name, Value: a))
            .Where(p => p.Value is not (CancellationToken or Delegate or IProgress<OperationProgress> or ManagerState)).Select(p => method.Name == nameof(IModManager.SetNotesAsync) && p.Name == "notes" ? "改了备注" : $"{p.Name}: {p.Value switch
            {
                // Both were described in full when they were opened.
                IImportSession session => List(session.SourcePaths),
                PackPreview pack => pack.FilePath,
                _ => Value(p.Value, state),
            }}"));

    public static string Outcome(Task task, long milliseconds, bool hasResult) => task.Status switch
    {
        TaskStatus.Canceled => $"取消（{milliseconds} ms）",
        TaskStatus.Faulted => $"出错（{milliseconds} ms）：{task.Exception!.InnerException}",
        _ => $"完成（{milliseconds} ms）{(hasResult ? $"，结果 {Value(task.GetType().GetProperty("Result")!.GetValue(task), null)}" : "")}",
    };

    public static string Value(object? value, ManagerState? state) => value switch
    {
        null => "无",
        bool yes => yes ? "是" : "否",
        string text => $"“{text}”",
        Guid id => state?.Mods.FirstOrDefault(m => m.Mod.Id == id) is { } row ? $"“{row.Mod.Name}”" : id.ToString("N")[..8],
        ManagerState => "新状态",
        ModPackage mod => Mod(mod),
        NexusLookup lookup => $"{lookup with { InLibrary = null }}{(lookup.InLibrary is { } mine ? $"\n库里已有：“{mine.Name}”" : "")}",
        IImportSession session => $"{Analysis(session.Analysis)}{(session.Ronbank is { } bank ? $"\nronbank 版本 {bank.Version ?? "没有核对过"}" : "")}{(session.ReShade is { } reShade ? $"\nReShade 版本 {reShade.Version ?? "没有核对过"}" : "")}{(session.ExistingMod is { } old ? $"\n库里已有：“{old.Name}”（{session.Relation}）" : "")}{(session.PatchFor.Count > 0 ? $"\n像是补丁：{string.Join("、", session.PatchFor.Values.Select(p => $"“{p.Mod.Name}”{(p.Enabled ? "" : "（停用）")}").Distinct())}" : "")}",
        ImportChoices choices => $"“{choices.Name}”{string.Concat(choices.SelectedOptions.Select(o => $"\n选择 {o.Key}：{string.Join("、", o.Value)}"))}{string.Concat(choices.VoiceFolders.Select(v => $"\n语音 {v.Key} → {v.Value}"))}{(choices.UseBundledLoader ? "\n同时使用包里的 UE4SS" : "")}{(choices.TrustBankLoader ? "\n信任没有核对过的 ronbank" : "")}{(choices.TrustReShade ? "\n信任没有核对过的 ReShade" : "")}",
        ModExportPlan plan => $"{plan.FileName}，{plan.Size} 字节，语言 {List(plan.Languages)}（在用 {plan.CurrentLanguage ?? "无"}），补丁：{(plan.IsPatch ? "是" : "否")}",
        ImportDecision decision => $"{(decision.ReplaceModId is null ? "作为新的 Mod" : "更新现有的 Mod")} {Value(decision.Choices, state)}",
        PackPreview pack => $"{pack.FilePath}，分组“{pack.Contents.GroupName}”{Lines(pack.Mods.Select(m => $"{m.Mod.Name}：{m.Status}{(m.NeedsTrust ? "，要先信任" : "")}"))}",
        DeploymentPreview preview => Preview(preview),
        EnvironmentReport report => $"{report.Findings.Count} 条",
        // What was offered and what was ticked: the sandbox reads it, too (tools/try-out/app/Story.cs).
        TakeOverPlan plan => $"可以接管 {plan.Mods.Count} 个：{List(plan.Mods.Select(m => m.Place).ToList())}；不能接管：{List(plan.Others.Select(o => o.Path).ToList())}；没有看到：{List(plan.Unread)}",
        TakeOverMod mod => $"“{mod.Name}”[{string.Join(" + ", mod.Parts.Select(p => p.Place))}]",
        HealthReport health => Health(health),
        IEnumerable<string> texts => List(texts.ToList()),
        IEnumerable many => List(many.Cast<object?>().Select(v => Value(v, state)).ToList()),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>One entry per topic; only the topics that changed are written.</summary>
    public static IEnumerable<(string Topic, string Text)> Describe(ManagerState state)
    {
        yield return ("游戏", state.Game is { } game ? $"{game.RootPath}，版本 {game.BuildId ?? "未知"}" : state.UnreachableGameFolder is { } away ? $"现在读不到 {away}" : "没有找到");
        yield return ("设置", $"Mod 库 {state.LibraryRoot}，导入后启用：{(state.Settings.EnableAfterImport ? "是" : "否")}，界面 {(IsEnglish ? EnglishCode : Chinese)}（设置 {state.Settings.Language ?? "跟随系统"}）");
        yield return ("UE4SS", $"游戏里 {state.Ue4ss.Game.Owner} {state.Ue4ss.Game.Version} {state.Ue4ss.Game.Layout} 问题 {state.Ue4ss.Game.Problem} BPModLoader {state.Ue4ss.Game.BpModLoader}；库里 {state.Ue4ss.Loader?.Version ?? "没有"}；有 {state.Ue4ss.NeededBy} 个 Mod 需要");
        yield return ("ronbank", $"游戏里 {state.Ronbank.Game}；库里 {(state.Ronbank.Loader is { } bank ? bank.Version ?? "版本不明" : "没有")}；有 {state.Ronbank.NeededBy} 个 Mod 需要");
        yield return ("ReShade", $"游戏里 {state.ReShade.Game}；库里 {(state.ReShade.Core is { } core ? core.Version ?? "版本不明" : "没有")}；有 {state.ReShade.NeededBy} 个 Mod 需要；默认预设 {state.ReShade.Preset ?? "无"}；库里的着色器包 {List([.. ReShadePackages.In(state.ReShade.Core)])}；能补的着色器包 {List([.. state.ReShade.Fetchable.Select(p => p.Id)])}");
        yield return ("方案", $"“{state.ActiveProfile.Name}”，共 {state.Profiles.Count} 个方案");
        yield return ("Mod 列表", $"{state.Mods.Count} 个{Lines(state.Mods.Select(m => $"{m.Order,3} {(m.Enabled ? "开" : "关")} {(m.Applied ? "已应用" : "未应用")} {m.Mod.Name} [{m.Mod.FolderName}]{(m.Blocked is { } b ? $" 挡住：{b.Reason} {b.Message}" : "")}{(m.OverriddenBy.Count > 0 ? $" 输给：{string.Join("、", m.OverriddenBy)}" : "")}{(m.PatchedBy.Count > 0 ? $" 被补丁换掉一部分：{string.Join("、", m.PatchedBy)}" : "")}{(m.MissingShaders.Count > 0 ? $" 缺着色器：{List(m.MissingShaders)}" : "")}{(m.Languages is { } l ? $" 语言：{(l.Count > 0 ? string.Join("、", l) : "都不用")}" : "")}"))}");
        yield return ("待应用", Preview(state.Preview));
        yield return ("环境", $"{state.Environment.Findings.Count} 条{Lines(state.Environment.Findings.Select(f => $"{f.Severity} {f.Kind}：{f.Message}"))}\n不是管理器装的 pak：{List(state.Environment.ForeignPaks)}");
        if (state.Conflicts.Unreadable.Count > 0) yield return ("读不出的 pak", List(state.Conflicts.Unreadable.Select(p => p.ToString()).ToList()));
        yield return ("提示", state.Notices.Count == 0 ? "无" : string.Join("\n", state.Notices));
    }

    private static string Preview(DeploymentPreview preview) =>
        $"{preview.Steps.Count} 步，被改动 {preview.Drifted.Count}，跳过 {preview.Skipped.Count}，没有记录 {preview.Unrecorded}{(preview.NextPreset is { } preset ? $"，默认预设换成 {preset}" : "")}"
        + Lines(preview.Steps.Select(s => $"{s.Action} {s.Target}（{s.ModName}，{s.Size} 字节{(s.BacksUpOriginal ? "，先备份原文件" : "")}）")
            .Concat(preview.Drifted.Select(d => $"被改动 {d.Kind} {d.Target}（{d.ModName}）"))
            .Concat(preview.Skipped.Select(s => $"跳过 {s.Target}：{s.Reason}"))
            .Concat(preview.PlayerFiles.Select(p => $"玩家的文件 {p.Action} {p.Folder}/{p.Path}")));

    private static string Mod(ModPackage mod) =>
        $"“{mod.Name}” [{mod.FolderName}] 版本 {mod.Version ?? "未知"}，来源 {mod.Source.OriginalFileName}{Lines(mod.Files.Select(f => $"{(f.Selected ? "装" : f.Kept ? "留着" : f.SettingsFor is not null ? "UE4SS 设置" : "不装")} {f.Kind} {f.LibraryPath} → {f.Target}"))}";

    private static string Analysis(PackageAnalysis analysis) =>
        $"识别为“{analysis.SuggestedName}”{Lines(analysis.Files.GroupBy(f => f.Kind).Select(g => $"{g.Key}：{g.Count()} 个"))}"
        + Lines(analysis.Variants.Select(v => $"要选择 {v.Id} {v.Title}（{v.Mode}）：{string.Join("、", v.Options.Select(o => (o.SelectedByDefault ? "✓" : "") + o.Title))}"))
        + Lines(analysis.Issues.Select(i => $"{i.Severity} {i.Code}：{i.Message}"));

    // Not the text for sharing: the log already has the list of mods.
    private static string Health(HealthReport report) =>
        $"{report.Items.Count} 条{Lines(report.Items.Where(i => i.Level != HealthLevel.Good).Select(i => $"{i.Level} {i.Area}：{i.Message}"))}"
        + Lines(report.Suspects.Select(s => $"线索 {s.Confidence} “{s.Name}”：{s.Problem} {s.Evidence}"));

    private static string List(IReadOnlyList<string> items) =>
        items.Count == 0 ? "（空）" : string.Join("、", items.Take(MaxItems)) + (items.Count > MaxItems ? $"… 共 {items.Count} 个" : "");

    private static string Lines(IEnumerable<string> items)
    {
        var all = items.ToList();
        return string.Concat(all.Take(MaxItems).Select(l => "\n  " + l)) + (all.Count > MaxItems ? $"\n  … 共 {all.Count} 行" : "");
    }
}
