using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Which mods the logs point at, and with what. To blame the wrong mod is worse than to say nothing, so every rule needs
/// a trace that leads to one mod only, and a log that is newer than the mod. "Likely" is only for a log that names the
/// mod's own file, or for the game saying itself what was wrong.
/// </summary>
internal static partial class HealthSuspects
{
    /// <summary>Older crashes say little about the mods of today.</summary>
    internal static readonly TimeSpan CrashMatters = TimeSpan.FromDays(14);
    private static readonly TimeSpan CrashSoonAfter = TimeSpan.FromDays(1);
    /// <summary>What one apply puts into the game counts as one change.</summary>
    private static readonly TimeSpan OneChange = TimeSpan.FromMinutes(30);
    /// <summary>A quiet log ends some time before the crash.</summary>
    private static readonly TimeSpan BeforeCrash = TimeSpan.FromMinutes(5);
    private const int MaxPossible = 3;
    private const int MaxLines = 8;
    private const int InnermostFrames = 3;
    private const int StartSeconds = 20;
    /// <summary>As many as the reader returns; with a full list it is unknown what was before.</summary>
    private const int FullCrashList = 10;

    public static IReadOnlyList<HealthSuspect> Find(HealthFacts facts)
    {
        if (!facts.Usable || facts.Logs is not { } logs) return [];
        var found = new List<HealthSuspect>();
        if (logs.Ue4ss is { } ue4ss) AddScripts(facts, ue4ss, found);
        if (logs.Ronbank is { } ronbank) AddSounds(facts, ronbank, found);
        if (logs.Crashes.Count > 0 && facts.Now - logs.Crashes[0].At <= CrashMatters) AddCrash(facts, logs.Crashes, found);
        // One entry per mod: the first is the one with the better evidence.
        var ordered = found.OrderByDescending(s => s.Confidence).DistinctBy(s => s.ModId?.ToString() ?? s.Name).ToArray();
        return [.. ordered.Where(s => s.Confidence == SuspectConfidence.Likely), .. ordered.Where(s => s.Confidence == SuspectConfidence.Possible).Take(MaxPossible)];
    }

    // ---- whose file it is ----

    /// <summary>The enabled mod whose files are in this script folder now.</summary>
    internal static ModPackage? OwnerOf(HealthFacts facts, string? scriptFolder) => scriptFolder is null ? null
        : OnlyOwner(facts, target => string.Equals(Ue4ssPaths.ModFolder(target), scriptFolder, StringComparison.OrdinalIgnoreCase));

    /// <param name="bank">As ronbank names it: relative to FMOD/Desktop.</param>
    internal static ModPackage? OwnerOfBank(HealthFacts facts, string bank)
    {
        var path = GameFolders.Fmod + "/" + bank.Replace('\\', '/').TrimStart('/');
        return OnlyOwner(facts, target => target.Root == TargetRoot.Game && target.RelativePath.Equals(path, StringComparison.OrdinalIgnoreCase));
    }

    /// <param name="effect">Full path, as ReShade writes it.</param>
    internal static ModPackage? OwnerOfShader(HealthFacts facts, string effect)
    {
        const string folder = "/reshade-shaders/";
        var path = effect.Replace('\\', '/');
        return path.LastIndexOf(folder, StringComparison.OrdinalIgnoreCase) is >= 0 and var at
            ? OnlyOwner(facts, target => target.Root == TargetRoot.Game && target.RelativePath.Equals(ReShadePaths.ShaderRoot + "/" + path[(at + folder.Length)..], StringComparison.OrdinalIgnoreCase)) : null;
    }

    private static ModPackage? OnlyOwner(HealthFacts facts, Func<InstallTarget, bool> which)
    {
        var owners = facts.Owners.Where(o => which(o.Key)).Select(o => o.Value).Distinct().ToArray();
        return owners.Length == 1 ? facts.Installed.FirstOrDefault(r => r.Mod.Id == owners[0])?.Mod : null;
    }

    // ---- what to try ----

    private static string Update(HealthFacts facts, ModPackage mod) => facts.State.Updates.GetValueOrDefault(mod.Id) switch
    {
        { Status: UpdateStatus.UpdateAvailable, Candidate: { } file } => Trf($"Nexus 上有新版 {file.Version ?? file.Name}，先换成新版。还是不行，就停用它，点“应用”，再玩一次看看。"),
        { Status: UpdateStatus.UpToDate, Current: not null } => Tr("Nexus 上现在没有更新的版本。可以先停用它，点“应用”，再玩一次看看，等作者更新。"),
        _ when mod.Source.NexusModId is not null => Tr("到它的 Nexus 页面看看有没有新版，页面上有没有写要先装别的 Mod。还是不行，就停用它，点“应用”，再玩一次看看。"),
        _ => Tr("到下载它的页面看看有没有新版，页面上有没有写要先装别的 Mod。还是不行，就停用它，点“应用”，再玩一次看看。"),
    };

    private static string Reimport(HealthFacts facts, ModPackage mod) => Language.Append(Tr("重新下载它的压缩包，再导入一次，点“应用”。"), Update(facts, mod));

    private static string TryWithout() => Tr("停用它，点“应用”，再玩一次。不再闪退，多半就是它；还是闪退，就不是它，可以重新启用。");

    // ---- scripts ----

    /// <param name="Problem">With the match of <paramref name="Pattern"/>.</param>
    private sealed record Rule(Regex Pattern, Func<Match, string> Problem, Func<HealthFacts, ModPackage, string> Advice);

    /// <summary>First match counts. A new kind of error is one more line here.</summary>
    private static readonly Rule[] ScriptRules =
    [
        new(new(@"module '(?<name>[^']+)' not found"), m => Trf($"它的脚本找不到要用的文件“{m.Groups["name"].Value}”，可能没有装全，或者还需要另一个 Mod。"), Reimport),
        new(new(@"unexpected symbol|unfinished (?:string|long)|malformed number|'[^']+' expected|<\w+> expected|expected near|LUA_ERRSYNTAX"),
            _ => Tr("它的脚本有一处读不懂，整个文件都不会运行。文件可能坏了，或者被改错了。"),
            (facts, mod) => Language.Append(Tr("如果你改过它的脚本或设置，先检查改的地方。"), Reimport(facts, mod))),
        new(new(@"failed to load (?:the )?(?:dll|c\+\+ mod|library)\b", RegexOptions.IgnoreCase),
            _ => Tr("它的 dll 没有加载成功，可能和现在的 UE4SS 版本不合，也可能被杀毒软件拦下了。"),
            (facts, mod) => Language.Append(Tr("先看看杀毒软件有没有隔离它的文件。"), Update(facts, mod))),
        new(new(@"no UFunction with the specified name", RegexOptions.IgnoreCase),
            _ => Tr("它的脚本要用的游戏功能没有找到，多半是游戏更新后改了名，它没有跟上。"), Update),
        new(new(@"attempt to (?:index|call|compare|concatenate|get length of|perform arithmetic on) .*\bnil\b"),
            _ => Tr("它的脚本要用的东西现在不存在。多半是游戏更新后它没有跟上，也可能缺了它需要的另一个 Mod。"), Update),
        new(new(@"not enough memory|stack overflow"), _ => Tr("它的脚本把内存用完了，多半是脚本自己的错误。"), Update),
        new(new(@"attempt to \w+|bad argument #|expected, got "), _ => Tr("它的脚本运行到一半出错，后面的部分没有执行。"), Update),
        new(new(@"."), _ => Tr("它的脚本报了错，但认不出是什么问题。"), Update),
    ];

    [GeneratedRegex(@"\.lua""?\]?:\d+: |\bfailed to load (?:the )?(?:dll|mod|c\+\+ mod|library)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NamesFile();

    private static void AddScripts(HealthFacts facts, Ue4ssLog log, List<HealthSuspect> found)
    {
        foreach (var (mod, problem, advice, lines, kinds) in ScriptErrors(facts, log))
            found.Add(new HealthSuspect(mod.Id, mod.Name, SuspectConfidence.Likely, problem, Trf($"上次运行（{HealthCheck.When(log.At)}）的 UE4SS 日志里，有 {kinds} 种报错写着它的文件。"), advice, lines));
    }

    /// <summary>What each mod reported in a run, for mods that are still the same as then.</summary>
    private static IEnumerable<(ModPackage Mod, string Problem, string Advice, string[] Lines, int Kinds)> ScriptErrors(HealthFacts facts, Ue4ssLog log)
    {
        // A text that a mod printed itself may well start with "Error:" and mean something harmless.
        foreach (var group in log.Errors.Where(e => NamesFile().IsMatch(e.Line)).GroupBy(e => OwnerOf(facts, e.ModFolder)))
        {
            if (group.Key is not { } mod || facts.Changed(mod) > log.At) continue;
            var lines = group.Select(e => e.Line).ToArray();
            var (rule, match) = ScriptRules.Select(r => (Rule: r, Match: lines.Select(l => r.Pattern.Match(l)).FirstOrDefault(m => m.Success))).First(r => r.Match is not null);
            yield return (mod, rule.Problem(match!), rule.Advice(facts, mod), group.Take(MaxLines).Select(HealthCheck.Counted).ToArray(), lines.Length);
        }
    }

    // ---- sounds ----

    // The texts of ronbank 0.1.0 and 1.0.0: "skip X (GUID/FSB collision outside ModBanks)", "fail X [memory] (FMOD err=70)".
    [GeneratedRegex(@"\bcollision\b|\berr(?:or)?\s*[=:]?\s*70\b", RegexOptions.IgnoreCase)]
    private static partial Regex SameSound();
    [GeneratedRegex(@"not a valid|could not read", RegexOptions.IgnoreCase)]
    private static partial Regex BadBank();
    /// <summary>Of ronbank and the game, not of the bank.</summary>
    [GeneratedRegex(@"\bunavailable\b", RegexOptions.IgnoreCase)]
    private static partial Regex NotTheBank();

    private static void AddSounds(HealthFacts facts, RonbankLog log, List<HealthSuspect> found)
    {
        foreach (var group in log.Failed.Where(f => !NotTheBank().IsMatch(f.Line)).GroupBy(f => OwnerOfBank(facts, f.Bank)))
        {
            if (group.Key is not { } mod || facts.Changed(mod) > log.At) continue;
            var lines = group.Select(f => f.Line).ToArray();
            var evidence = Trf($"上次运行（{HealthCheck.When(log.At)}）的 ronbank 日志里，它有 {lines.Length} 个声音文件没有加载。");
            var (problem, advice) = lines.Any(l => SameSound().IsMatch(l))
                ? (Tr("它的声音和已经加载的另一份声音重复，所以没有加载，不会响。"), Tr("看看是不是还启用了改同一把枪或同一个声音的 Mod，只留一个，点“应用”，再玩一次。"))
                : lines.Any(l => BadBank().IsMatch(l))
                ? (Tr("它的声音文件读不出来，可能坏了。"), Reimport(facts, mod))
                : (Tr("它的声音文件没有加载成功，但认不出是什么原因。"), Update(facts, mod));
            found.Add(new HealthSuspect(mod.Id, mod.Name, SuspectConfidence.Likely, problem, evidence, advice, lines.Take(MaxLines).ToArray()));
        }
    }

    // ---- crashes ----

    [GeneratedRegex(@"\b(?:D3D\w*|Direct3D(?: ?\d+)?|graphics|GPU)[ _-]*device\b.*\b(?:removed|hung|lost|reset)\b|DXGI_ERROR_DEVICE_|\b0x887A000[567]\b|\bGPU[ _-]?crash|\bout of video memory\b", RegexOptions.IgnoreCase)]
    private static partial Regex Graphics();
    [GeneratedRegex(@"\b(?:out of memory|ran out of memory)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Memory();
    // "Corrupt data found, please verify your installation", but not a damaged heap or stack.
    [GeneratedRegex(@"\bcorrupt(?:ed)?\b.{0,40}\b(?:data|file|pak|package|chunk|archive|container)\b|\b(?:data|file|pak|package|chunk|archive|container)\b.{0,40}\bcorrupt(?:ed)?\b|\bIoStore\b|\bserial size mismatch\b|\bbad name index\b|\b(?:failed|unable) to (?:open|read|mount)\b.{0,40}\bpak\b", RegexOptions.IgnoreCase)]
    private static partial Regex BadFile();
    [GeneratedRegex(@"[^\\/:*?""<>|]+\.pak\b", RegexOptions.IgnoreCase)]
    private static partial Regex PakName();

    /// <summary>Of NVIDIA, AMD and Intel.</summary>
    [GeneratedRegex(@"^(?:nvwgf2um|nvgpucomp|nvoglv|nvd3dum|atidxx|amdxx|amdxc|igd\d*\w*um|igc\d|igxelp)", RegexOptions.IgnoreCase)]
    private static partial Regex GraphicsDriver();

    /// <summary>They only pass an error on, so the frame below them is the one that counts.</summary>
    private static readonly HashSet<string> SystemModules = new(StringComparer.OrdinalIgnoreCase) { "ntdll", "KERNEL32", "KERNELBASE", "ucrtbase", "VCRUNTIME140", "VCRUNTIME140_1", "MSVCP140", "USER32", "win32u" };

    /// <summary>Names that something else in the process may have as well.</summary>
    private static readonly HashSet<string> CommonNames = new(StringComparer.OrdinalIgnoreCase)
        { "UE4SS", "dwmapi", "dsound", "dxgi", "d3d9", "d3d11", "d3d12", "dinput8", "version", "winhttp", "winmm", "opengl32", "xinput1_3", "xinput1_4", "xinput9_1_0", "steam_api64", "fmod", "fmodstudio", "lua54", "D3DCompiler_47", "libcurl", "zlib1" };

    internal static int SameAs(GameCrash crash, IReadOnlyList<GameCrash> all) => crash.Signature.Length == 0 ? 1 : all.Count(c => c.Signature == crash.Signature);
    internal static bool WhileStarting(GameCrash crash) => crash.AfterSeconds is { } seconds && seconds <= StartSeconds;

    private static bool IsGame(string module) => module.StartsWith("ReadyOrNot", StringComparison.OrdinalIgnoreCase);
    private static string ModuleName(string module) => module.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? module[..^4] : module;

    private static string HowOften(GameCrash crash, IReadOnlyList<GameCrash> all) => SameAs(crash, all) is var same and > 1
        ? Trf($"上次闪退是 {HealthCheck.When(crash.At)}。最近 {all.Count} 次闪退里，有 {same} 次在同一个地方。")
        : Trf($"上次闪退是 {HealthCheck.When(crash.At)}。");

    private static void AddCrash(HealthFacts facts, IReadOnlyList<GameCrash> crashes, List<HealthSuspect> found)
    {
        var crash = crashes[0];
        var ranAgain = facts.RanAgain(crash);
        var frames = crash.Stack.Select(ModuleName).ToArray();
        var inner = frames.Where(f => !SystemModules.Contains(f)).Take(InnermostFrames).ToArray();
        string[] lines = crash.Message.Length > 0 ? [crash.Message] : [];
        void AddOther(string name, SuspectConfidence confidence, string problem, string advice) =>
            found.Add(new HealthSuspect(null, name, confidence, problem, HowOften(crash, crashes), advice, lines));

        // ---- what the game says itself ----
        if (!ranAgain)
        {
            // First, because the text about video memory also contains "out of ... memory".
            if (Graphics().IsMatch(crash.Message))
            {
                AddOther(Tr("显卡"), SuspectConfidence.Likely, Tr("显卡停止响应，或者显存不够了。不一定和 Mod 有关。"), Tr("先更新显卡驱动，把游戏画质调低一些，关掉显卡超频。还是这样，再停用高清贴图之类占显存的 Mod 试试。"));
                return;
            }
            if (crash.OutOfMemory || Memory().IsMatch(crash.Message))
            {
                AddOther(Tr("内存不足"), SuspectConfidence.Likely, Tr("游戏说内存不够用了。不一定和 Mod 有关。"), Tr("先关掉别的占内存的程序，把 Windows 的虚拟内存设成自动管理。还是这样，再停用一些大的 Mod 试试。"));
                return;
            }
            if (BadFile().IsMatch(crash.Message))
            {
                var named = PakName().Matches(crash.Message).Select(m => m.Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (named.Select(n => OnlyOwner(facts, t => HealthCheck.NameOf(t.RelativePath).Equals(n, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(m => m is not null) is { } owner)
                {
                    if (facts.Changed(owner) <= crash.At)
                        found.Add(new HealthSuspect(owner.Id, owner.Name, SuspectConfidence.Likely, Tr("游戏读它的 pak 时出错，文件可能坏了，或者不适合现在的游戏版本。"), HowOften(crash, crashes), Reimport(facts, owner), lines));
                }
                else
                {
                    AddOther(Tr("游戏或 Mod 的文件"), SuspectConfidence.Possible, Tr("游戏说有文件坏了，但没有写明是哪个 Mod 的。"), Tr("先在 Steam 里验证游戏文件。还是这样，就重新导入最近加的 pak。"));
                }
                return;
            }
        }

        // ---- whose code was running ----
        if (AddDll(facts, crashes, frames, inner, found)) return;
        if (AddKeptLog(facts, crash, inner, found) || ranAgain) return;
        if (inner.Length > 0 && GraphicsDriver().IsMatch(inner[0]))
        {
            AddOther(Tr("显卡驱动"), SuspectConfidence.Possible, Tr("闪退发生在显卡驱动里，可能是驱动的问题。不一定和 Mod 有关。"), Tr("先更新显卡驱动；刚更新过的话，换回上一个版本试试。"));
            return;
        }
        // UE4SS hangs on every frame of the game, so one frame of it further out is in nearly every crash and means nothing.
        if (inner.Count(f => f.Equals("UE4SS", StringComparison.OrdinalIgnoreCase)) >= 2)
        {
            if (facts.State.Ue4ss.Game.Owner != Ue4ssOwner.None)
                AddOther(Tr("UE4SS 或某个脚本 Mod"), SuspectConfidence.Possible, Tr("闪退时 UE4SS 正在工作，可能和某个脚本类 Mod 有关，但看不出是哪一个。"), Tr("先停用全部脚本类 Mod，点“应用”，再玩一次。不再闪退，就一个一个启用，找出是哪个。"));
            return;
        }
        AddByTime(facts, crashes, inner, lines, found);
    }

    /// <returns>True when the crash has an explanation.</returns>
    private static bool AddDll(HealthFacts facts, IReadOnlyList<GameCrash> crashes, string[] frames, string[] inner, List<HealthSuspect> found)
    {
        var crash = crashes[0];
        foreach (var module in frames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IsGame(module) || SystemModules.Contains(module) || CommonNames.Contains(module)) continue;
            // Every C++ mod calls its dll "main", also those the player put there.
            var file = module + ".dll";
            if (OnlyOwner(facts, t => HealthCheck.NameOf(t.RelativePath).Equals(file, StringComparison.OrdinalIgnoreCase)) is not { } mod
                || facts.Changed(mod) > crash.At || InFolderOfOthers(facts, file)) continue;
            var isInner = inner.Take(2).Contains(module, StringComparer.OrdinalIgnoreCase);
            // Further out it may only have been passed through, so one later run without a crash is enough to drop it.
            if (!isInner && facts.RanAgain(crash)) continue;
            var times = crashes.Count(c => c.At >= facts.Changed(mod) && c.Stack.Any(f => ModuleName(f).Equals(module, StringComparison.OrdinalIgnoreCase)));
            var evidence = Trf($"最近 {crashes.Count} 次闪退里，有 {times} 次的记录里有它的 {file}，上次是 {HealthCheck.When(crash.At)}。");
            var lines = crash.Message.Length > 0 ? new[] { crash.Message, string.Join(" < ", frames.Take(8)) } : [string.Join(" < ", frames.Take(8))];
            found.Add(isInner
                ? new HealthSuspect(mod.Id, mod.Name, SuspectConfidence.Likely, Tr("闪退就发生在它的 dll 里，或者由它引起。"), evidence, Update(facts, mod), lines)
                : new HealthSuspect(mod.Id, mod.Name, SuspectConfidence.Possible, Tr("闪退的记录里有它的 dll，但位置靠外，也可能只是刚好经过。这只是猜测。"), evidence, TryWithout(), lines));
            return true;
        }
        return false;
    }

    /// <summary>
    /// The log of the run that crashed was overwritten by the next start, unless we kept it. An error in it does not have to be
    /// the reason, so it stays a guess, and it is none when the crash was somewhere scripts have nothing to do with.
    /// </summary>
    private static bool AddKeptLog(HealthFacts facts, GameCrash crash, string[] inner, List<HealthSuspect> found)
    {
        if (inner.Length == 0 || !(IsGame(inner[0]) || inner[0].Equals("UE4SS", StringComparison.OrdinalIgnoreCase))
            || crash.OutOfMemory || Graphics().IsMatch(crash.Message) || Memory().IsMatch(crash.Message) || BadFile().IsMatch(crash.Message)) return false;
        bool IsOfCrash(Ue4ssLog log) => log.At >= crash.At - BeforeCrash && log.At <= crash.At + HealthFacts.AfterCrash;
        // The one that is still in the game folder was looked at already.
        if (facts.Logs!.Ue4ss is { } current && IsOfCrash(current)) return false;
        if (facts.Logs.Earlier.Where(IsOfCrash).MinBy(l => (l.At - crash.At).Duration()) is not { } log) return false;
        var before = found.Count;
        foreach (var (mod, problem, advice, lines, kinds) in ScriptErrors(facts, log))
            found.Add(new HealthSuspect(mod.Id, mod.Name, SuspectConfidence.Possible, Language.Append(problem, Tr("可能和那次闪退有关，这只是猜测。")),
                Trf($"游戏在 {HealthCheck.When(crash.At)} 闪退过，那次运行（到 {HealthCheck.When(log.At)} 为止）的 UE4SS 日志里，有 {kinds} 种报错写着它的文件。"), advice, lines));
        return found.Count > before;
    }

    private static bool InFolderOfOthers(HealthFacts facts, string file)
    {
        foreach (var layout in Enum.GetValues<Ue4ssLayout>())
        {
            var mods = Ue4ssPaths.ModsRoot(layout);
            try
            {
                var root = new DirectoryInfo(facts.State.Game!.Resolve(InstallTarget.Create(TargetRoot.Game, mods)));
                if (root.Exists && root.EnumerateDirectories().Any(d => File.Exists(Path.Combine(d.FullName, "dlls", file))
                    && SafePath.TryNormalize($"{mods}/{d.Name}/dlls/{file}", out var path, out _) && !facts.Owners.ContainsKey(InstallTarget.Create(TargetRoot.Game, path)))) return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Then nobody knows whose dll it is.
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The weakest evidence there is: this crash was never there before the last change, and came within a day of it. Silent when
    /// the change was more than a few mods, when the game was updated in between, and when the crash was in somebody else's dll.
    /// </summary>
    private static void AddByTime(HealthFacts facts, IReadOnlyList<GameCrash> crashes, string[] inner, string[] lines, List<HealthSuspect> found)
    {
        var crash = crashes[0];
        if (crash.Signature.Length == 0 || inner.Length == 0 || !IsGame(inner[0])) return;
        var first = crashes.Where(c => c.Signature == crash.Signature).Min(c => c.At);
        // Everything that came into the game counts, also what cannot be the reason: only a small change is a trace.
        var before = facts.Installed.Select(r => (r.Mod, Changed: facts.Changed(r.Mod))).Where(m => m.Changed < first).ToArray();
        if (before.Length == 0) return;
        var change = before.Max(m => m.Changed);
        if (first - change > CrashSoonAfter || (crashes.Count >= FullCrashList && crashes.All(c => c.At >= change))) return;
        if (facts.State.Game!.LastUpdated is { } updated && updated > change - CrashSoonAfter && updated <= first) return;
        var candidates = before.Where(m => change - m.Changed <= OneChange).ToArray();
        if (candidates.Length > MaxPossible) return;
        // Sounds, movies and voices do not bring the game down in its own code.
        foreach (var (mod, changed) in candidates.Where(m => m.Mod.HasCode || m.Mod.InstallFiles.Any(f => f.Kind is FileKind.Pak or FileKind.LogicModPak)))
        {
            found.Add(new HealthSuspect(mod.Id, mod.Name, SuspectConfidence.Possible,
                WhileStarting(crash) ? Tr("装上它之后，游戏开始在启动阶段闪退。可能是它的 pak 或 dll 不适合现在的游戏版本。这只是猜测。") : Tr("装上它之后，开始出现这种闪退。这只是猜测。"),
                Trf($"它是 {HealthCheck.When(changed)} 装上或更新的，这种闪退第一次出现是 {HealthCheck.When(first)}，在那之前的记录里没有。只是时间吻合。"),
                TryWithout(), lines));
        }
    }
}
