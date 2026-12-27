using System.Globalization;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Manager;

internal sealed record LibraryFile(ModPackage Mod, ModFile File, string Path);

/// <summary>What the check works with, taken together inside the queue. Only the disk is looked at afterwards.</summary>
/// <param name="State">Fresh, not the published one.</param>
internal sealed record HealthFacts(ManagerState State, DateTimeOffset Now)
{
    /// <summary>The engine could be asked; otherwise nothing is known about the installed files.</summary>
    public bool Usable { get; init; }
    /// <summary>Why not, for the player.</summary>
    public string? NotLookedAt { get; init; }
    public string? LibraryProblem { get; init; }
    public bool GameRuns { get; init; }
    /// <summary>The original files were compared with the record; false right after Steam was asked to repair them.</summary>
    public bool StockCompared { get; init; }
    public IReadOnlyDictionary<InstallTarget, Guid> Owners { get; init; } = new Dictionary<InstallTarget, Guid>();
    public IReadOnlyList<DriftedFile> Drift { get; init; } = [];
    /// <summary>Places where a file was before ours, kept or lost since.</summary>
    public IReadOnlySet<InstallTarget> Originals { get; init; } = new HashSet<InstallTarget>();
    public IReadOnlyList<LibraryFile> Library { get; init; } = [];
    /// <summary>Null when nobody can read logs.</summary>
    public GameLogs? Logs { get; init; }

    /// <summary>The logs of a run can be written this much later than the record of its crash.</summary>
    internal static readonly TimeSpan AfterCrash = TimeSpan.FromMinutes(2);

    private readonly Dictionary<Guid, DateTimeOffset> _changed = [];

    /// <summary>Enabled mods with at least one file in the game.</summary>
    public IEnumerable<ModRow> Installed
    {
        get
        {
            var owners = Owners.Values.ToHashSet();
            return State.Mods.Where(r => r.Enabled && r.Blocked is null && owners.Contains(r.Mod.Id));
        }
    }

    public ModPackage? Mod(Guid? id) => State.Mods.FirstOrDefault(r => r.Mod.Id == id)?.Mod;

    /// <summary>
    /// When the files of a mod got into the game, or into the library if that was later. A log from before says nothing about
    /// the mod as it is now. A copy keeps the time of the last change, so the time of creation is what tells.
    /// </summary>
    public DateTimeOffset Changed(ModPackage mod)
    {
        if (_changed.TryGetValue(mod.Id, out var known)) return known;
        var latest = mod.ImportedAt;
        foreach (var target in Owners.Where(o => o.Value == mod.Id).Select(o => o.Key))
        {
            try
            {
                var made = new FileInfo(State.Game!.Resolve(target));
                if (made.Exists && made.CreationTimeUtc > latest.UtcDateTime) latest = new DateTimeOffset(made.CreationTimeUtc, TimeSpan.Zero);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return _changed[mod.Id] = latest;
    }

    /// <summary>The last time something shows that the game ran.</summary>
    public DateTimeOffset? LastRun => Logs is null ? null
        : new[] { Logs.Ue4ss?.At, Logs.Ronbank?.At, Logs.ReShade?.At, Logs.Crashes.FirstOrDefault()?.At, Logs.Earlier.FirstOrDefault()?.At }.Max();

    /// <summary>The game was started again after this crash and left a log.</summary>
    public bool RanAgain(GameCrash crash) => LastRun > crash.At + AfterCrash;
}

/// <summary>Puts into words what was found. Reads only. Areas and levels: docs/0.7.0任务.md, second part.</summary>
internal static partial class HealthCheck
{
    private const int MaxDetails = 200;
    /// <summary>More often than a player does anything: something that runs all the time.</summary>
    private const int ManyTimes = 500;

    public static HealthReport Run(HealthFacts facts, CancellationToken ct)
    {
        var suspects = HealthSuspects.Find(facts);
        var items = new List<HealthItem>();
        AddGame(facts, items);
        ct.ThrowIfCancellationRequested();
        AddInstalled(facts, items);
        ct.ThrowIfCancellationRequested();
        AddMods(facts, items);
        AddTools(facts, items);
        AddLastRun(facts, suspects, items);
        ct.ThrowIfCancellationRequested();
        var sorted = items.OrderBy(i => i.Area).ThenByDescending(i => i.Level).ToArray();
        return new HealthReport(facts.Now, sorted, HealthText.Write(facts, sorted, suspects)) { Suspects = suspects };
    }

    internal static string When(DateTimeOffset time) => time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    /// <summary>With the number in front, because long lines are cut at their end.</summary>
    internal static string Counted(Ue4ssError error) => error.Count > 1 ? Trf($"（出现了 {error.Count} 次）{error.Line}") : error.Line;
    internal static string NameOf(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
    internal static bool IsBelow(InstallTarget target, string folder) => target.Root == TargetRoot.Game && target.RelativePath.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    private static HealthItem Item(HealthArea area, HealthLevel level, string message, IEnumerable<string>? details = null, Guid? modId = null)
    {
        var all = details?.ToArray() ?? [];
        return new HealthItem(area, level, message, all.Length <= MaxDetails ? all : [.. all.Take(MaxDetails), Trf($"……还有 {all.Length - MaxDetails} 个没有列出")]) { ModId = modId };
    }

    private static HealthLevel LevelOf(IssueSeverity severity) => severity switch
    {
        IssueSeverity.Blocking => HealthLevel.Problem,
        IssueSeverity.Warning => HealthLevel.Warning,
        _ => HealthLevel.Info,
    };

    // ---- the game itself ----

    private static void AddGame(HealthFacts facts, List<HealthItem> items)
    {
        void Add(HealthLevel level, string message, IEnumerable<string>? details = null) => items.Add(Item(HealthArea.Game, level, message, details));

        if (facts.State.Game is not { } game)
        {
            Add(HealthLevel.Problem, facts.NotLookedAt ?? Tr("还没有找到游戏，所以游戏文件夹没有检查。请在设置里选择 Ready or Not 的安装文件夹。"));
            return;
        }
        var environment = facts.State.Environment;
        // What says where UE4SS stands is in its own part.
        foreach (var finding in environment.Findings.Where(f => f.Kind is not (EnvironmentFindingKind.Ue4ssInstalled or EnvironmentFindingKind.LibraryOnOtherDrive)))
            Add(LevelOf(finding.Severity), finding.Message, finding.Paths);

        if (Directory.Exists(game.RootPath) || environment.Findings.All(f => f.Kind != EnvironmentFindingKind.MissingFolder))
            Add(HealthLevel.Good, game.BuildId is { } build ? Trf($"找到了游戏，版本号 {build}。") : Tr("找到了游戏。"), [game.RootPath]);
        if (!facts.Usable) return;

        if (game.BuildId is null) Add(HealthLevel.Info, Tr("不知道游戏的版本号，所以没有比较游戏原来的文件有没有被改过。"));
        else if (!facts.StockCompared) Add(HealthLevel.Info, Tr("刚刚让 Steam 检查过游戏文件，它可能还在修复，所以这次没有比较游戏原来的文件。"));
        else if (environment.Findings.All(f => f.Kind != EnvironmentFindingKind.GameFilesModified)) Add(HealthLevel.Good, Tr("没有发现游戏原来的文件被改过（只比较了大小和修改时间）。"));

        AddSameNames(facts, items);
        if (ForeignFiles.OtherTools(game, environment, facts.Owners.Keys.ToHashSet()) is { Count: > 0 } tools)
        {
            Add(HealthLevel.Info, Tr("游戏的 Win64 文件夹里有别的工具放的 dll，游戏启动时会加载它们。它们不一定有问题；游戏闪退又找不到原因时，可以按那个工具的说明先停用它再试。"),
                tools);
        }
    }

    private static void AddSameNames(HealthFacts facts, List<HealthItem> items)
    {
        var paks = facts.Owners.Keys.Where(t => IsBelow(t, GameFolders.Paks) && t.RelativePath.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)).Select(t => (Path: t.RelativePath, Ours: true))
            .Concat(facts.State.Environment.ForeignPaks.Select(p => (Path: p.Replace('\\', '/'), Ours: false)));
        var same = paks.GroupBy(p => NameOf(p.Path), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToArray();
        if (same.Length == 0) return;
        var byHand = same.Any(g => g.Any(p => !p.Ours));
        items.Add(Item(HealthArea.Game, byHand ? HealthLevel.Warning : HealthLevel.Info, byHand
            ? Trf($"有 {same.Length} 个 pak 的文件名在几个文件夹里都有，其中有的不是管理器放的。可能是同一个 mod 装了两次，游戏会两份都加载。如果是，请把自己放的那份移走。")
            : Trf($"有 {same.Length} 个 pak 的文件名在几个文件夹里都有。可能是同一个 mod 的两个版本都启用了；如果是，停用其中一个。"),
            same.SelectMany(g => g.Select(p => p.Path).Order(StringComparer.OrdinalIgnoreCase))));
    }

    // ---- what we installed ----

    private static void AddInstalled(HealthFacts facts, List<HealthItem> items)
    {
        void Add(HealthLevel level, string message, IEnumerable<string>? details = null, Guid? mod = null) => items.Add(Item(HealthArea.Installed, level, message, details, mod));
        var before = items.Count;

        if (facts.LibraryProblem is { } library) Add(HealthLevel.Problem, library);
        if (!facts.Usable)
        {
            Add(facts.State.Game is null ? HealthLevel.Info : HealthLevel.Problem, facts.State.Game is null ? Tr("没有游戏文件夹，所以没有检查装进去的文件。") : facts.NotLookedAt!);
            return;
        }

        string Describe(DriftedFile file) => file.ModName is { } name ? $"{file.Target.RelativePath}  ({name})" : file.Target.RelativePath;
        void AddDrift(Func<DriftedFile, bool> which, HealthLevel level, Func<int, string> message)
        {
            var files = facts.Drift.Where(which).ToArray();
            if (files.Length == 0) return;
            var mods = files.Select(f => facts.Owners.TryGetValue(f.Target, out var owner) ? facts.Mod(owner)?.Id : null).Distinct().ToArray();
            Add(level, message(files.Length), files.Select(Describe), mods.Length == 1 ? mods[0] : null);
        }
        AddDrift(d => d.Kind == DriftKind.Missing, HealthLevel.Problem, n => Trf($"有 {n} 个装进游戏的文件不见了，可能是被杀毒软件隔离了，或者被别的程序删掉了。点“应用”会重新放进去；如果又不见了，请在杀毒软件里允许它们。"));
        AddDrift(d => d is { Kind: DriftKind.Changed, FixedByApply: true }, HealthLevel.Warning, n => Trf($"有 {n} 个装进游戏的文件和安装时不一样了，可能是 Steam 或别的程序换掉的。点“应用”会换回 mod 的文件。"));
        AddDrift(d => d is { Kind: DriftKind.Changed, FixedByApply: false }, HealthLevel.Warning, n => Trf($"有 {n} 个装进游戏的文件被改写了，mod 库里的那份也跟着变了，点“应用”修不好。请重新导入这些 mod。"));
        AddDrift(d => d.Kind == DriftKind.BackupMissing, HealthLevel.Warning, n => Trf($"有 {n} 个游戏原文件的备份找不到了。mod 不受影响，但停用后换不回原来的文件；到时候可以用“还原成原版”，让 Steam 重新下载。"));

        // A mod that is not installed for this reason is named with the mods.
        var blocked = facts.State.Mods.Where(r => r.Blocked is not null).Select(r => r.Mod.Id).ToHashSet();
        foreach (var mod in facts.Library.Where(f => !blocked.Contains(f.Mod.Id)).GroupBy(f => f.Mod))
        {
            var wrong = new List<string>();
            foreach (var file in mod)
            {
                var length = LengthOf(file.Path);
                if (length is null) wrong.Add(Trf($"{file.File.LibraryPath}：不见了"));
                else if (length != file.File.Size) wrong.Add(Trf($"{file.File.LibraryPath}：大小不对，应该是 {file.File.Size} 字节，现在是 {length} 字节"));
            }
            if (wrong.Count > 0)
                Add(HealthLevel.Problem, Trf($"mod 库里“{mod.Key.Name}”有 {wrong.Count} 个文件不见了或者大小不对。请找到原来的压缩包，重新导入一次。"), wrong, mod.Key.Id);
        }

        if (items.Count == before)
        {
            Add(HealthLevel.Good, facts.Owners.Count == 0 ? Tr("游戏里现在没有管理器装的文件。")
                : Trf($"装进游戏的 {facts.Owners.Count} 个文件都在，没有发现被别的程序改过。启用的 mod 在 mod 库里也不缺文件。"));
        }
        if (facts.State.PendingChanges > 0)
            Add(HealthLevel.Info, Trf($"有 {facts.State.PendingChanges} 处改动还没有写进游戏。点“应用”后，再玩一次，日志才说明现在的情况。"));
        if (facts.State.Preview.NextPreset is { } preset)
            Add(HealthLevel.Info, Trf($"默认的画面预设会换成 {preset}，还没有应用。"));
        foreach (var finding in facts.State.Environment.Findings.Where(f => f.Kind == EnvironmentFindingKind.LibraryOnOtherDrive))
            Add(LevelOf(finding.Severity), finding.Message, finding.Paths);
    }

    private static long? LengthOf(string path)
    {
        try
        {
            return new FileInfo(path) is { Exists: true } file ? file.Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---- the mods ----

    private static void AddMods(HealthFacts facts, List<HealthItem> items)
    {
        void Add(HealthLevel level, string message, IEnumerable<string>? details = null, Guid? mod = null) => items.Add(Item(HealthArea.Mods, level, message, details, mod));
        var enabled = facts.State.Mods.Where(r => r.Enabled).ToArray();

        foreach (var row in enabled.Where(r => r.Blocked is not null))
            Add(row.Blocked!.Reason == BlockReason.NothingToInstall ? HealthLevel.Info : HealthLevel.Problem, Trf($"“{row.Mod.Name}”没有装进游戏。{row.Blocked.Message}"), mod: row.Mod.Id);

        var bySource = facts.Library.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Mod, StringComparer.OrdinalIgnoreCase);
        string Describe(PakInfo pak) => bySource.TryGetValue(pak.FilePath, out var mod) ? $"{NameOf(pak.FilePath)}  ({mod.Name})" : NameOf(pak.FilePath);
        var unreadable = facts.State.Conflicts.Unreadable;
        var broken = unreadable.Where(p => p.Status is PakReadStatus.Damaged or PakReadStatus.NotAPak).ToArray();
        if (broken.Length > 0)
            Add(HealthLevel.Warning, Trf($"有 {broken.Length} 个 pak 读不出内容，文件可能坏了，游戏也可能加载不了它。请重新下载并导入对应的 mod。"), broken.Select(Describe));
        var closed = unreadable.Except(broken).ToArray();
        if (closed.Length > 0)
            Add(HealthLevel.Info, Trf($"有 {closed.Length} 个 pak 是加密的，或者用了管理器不认识的格式，没法检查它们和别的 mod 有没有冲突。不一定有问题。"), closed.Select(Describe));

        var conflicts = facts.State.Conflicts.Conflicts.Count(c => c.Kind != ConflictKind.Patch);
        if (conflicts > 0)
            Add(HealthLevel.Info, Trf($"启用的 mod 之间有 {conflicts} 处冲突。同一个内容只有一个 mod 生效，不一定是问题。选中列表里的 mod 可以看到是和谁冲突。"));

        AddWithoutOriginal(facts, enabled, Add);

        if (enabled.Length == 0) Add(HealthLevel.Good, Tr("现在没有启用的 mod。"));
        else if (facts.Usable && facts.LibraryProblem is null && enabled.All(r => r.Blocked is null))
            Add(HealthLevel.Good, facts.State.PendingChanges > 0 ? Trf($"启用的 {enabled.Length} 个 mod 都能装进游戏。") : Trf($"启用的 {enabled.Length} 个 mod 都装进了游戏。这不代表它们一定适合现在的游戏版本。"));
        else if (enabled.All(r => r.Blocked is null)) Add(HealthLevel.Info, Trf($"启用了 {enabled.Length} 个 mod，现在没法确认它们有没有装进游戏。"));
    }

    /// <summary>
    /// The game loads banks and movies by a fixed list of names, so one that replaces nothing is most likely never played. Our
    /// own file in the place does not count; lost records would make it look like an original, so then nothing is said.
    /// </summary>
    private static void AddWithoutOriginal(HealthFacts facts, ModRow[] enabled, Action<HealthLevel, string, IEnumerable<string>?, Guid?> add)
    {
        if (!facts.Usable || facts.State.Preview.Unrecorded > 0) return;
        // It loads banks of any name directly in the folder too.
        var loadsAll = facts.State.Ronbank.Game is RonbankFound.Managed or RonbankFound.ByHand;
        bool Replaces(ModFile file) => file.Target!.Root == TargetRoot.Game && file.Kind switch
        {
            FileKind.FmodBank => !loadsAll && IsBelow(file.Target, GameFolders.Fmod) && !RonbankPaths.NeedsLoader(file.Target),
            FileKind.Movie => IsBelow(file.Target, GameFolders.Movies),
            _ => false,
        };
        bool HasOriginal(InstallTarget target) => facts.Originals.Contains(target) || (!facts.Owners.ContainsKey(target) && File.Exists(facts.State.Game!.Resolve(target)));

        foreach (var row in enabled.Where(r => r.Blocked is null))
        {
            var files = row.Mod.InstallFiles.ToArray();
            var idle = files.Where(f => Replaces(f) && !HasOriginal(f.Target!)).ToArray();
            if (idle.Length == 0) continue;
            var names = idle.Select(f => f.Target!.RelativePath);
            if (idle.Length == files.Length)
                add(HealthLevel.Warning, Trf($"“{row.Mod.Name}”替换的声音或视频，在现在的游戏里没有对应的原文件，可能是给以前的游戏版本做的，装上后可能没有效果。不会弄坏游戏。"), names, row.Mod.Id);
            else
                add(HealthLevel.Info, Trf($"“{row.Mod.Name}”有 {idle.Length} 个声音或视频在现在的游戏里没有对应的原文件，这几个可能没有效果。别的部分不受影响。"), names, row.Mod.Id);
        }
    }

    // ---- UE4SS, ronbank and ReShade ----

    private static void AddTools(HealthFacts facts, List<HealthItem> items)
    {
        void Add(HealthLevel level, string message, IEnumerable<string>? details = null) => items.Add(Item(HealthArea.Tools, level, message, details));
        var ue4ss = facts.State.Ue4ss;
        var needed = ue4ss.NeededBy > 0;
        var version = ue4ss.Game.Version ?? facts.Logs?.Ue4ss?.Version ?? (ue4ss.Game.Owner == Ue4ssOwner.Managed ? ue4ss.Loader?.Version : null);
        var name = version is null ? "UE4SS" : $"UE4SS {version}";
        var found = facts.State.Environment.Findings.FirstOrDefault(f => f.Kind == EnvironmentFindingKind.Ue4ssInstalled);
        if (!facts.Usable) Add(HealthLevel.Info, Tr("现在读不到游戏文件夹里的情况，所以没有检查 UE4SS、ronbank 和 ReShade。"));
        else
        {
            // The finding already says who put it there and what is wrong with it.
            if (found is not null) Add(ue4ss.Game.Usable ? HealthLevel.Good : needed ? HealthLevel.Problem : HealthLevel.Info, found.Message, found.Paths);
            else if (ue4ss.Game.Usable) Add(HealthLevel.Good, Trf($"游戏里有 {name}，文件是完整的。"));
            else if (ue4ss.Game.Owner != Ue4ssOwner.None || (needed && ue4ss.Game.Problem != Ue4ssProblem.None))
                Add(needed ? HealthLevel.Problem : HealthLevel.Info, Tr("游戏里的 UE4SS 不完整，或者被别的工具占了位置，脚本类 mod 不会运行。选中需要它的 mod，可以看到怎么处理。"));
            else if (!needed) Add(HealthLevel.Good, Tr("没有启用需要 UE4SS 的 mod。"));
            else if (ue4ss.Loader is null) Add(HealthLevel.Problem, Trf($"有 {ue4ss.NeededBy} 个启用的 mod 需要 UE4SS，现在还没有。在主界面点“下载 UE4SS”。"));
            else Add(HealthLevel.Info, Tr("UE4SS 在 mod 库里，还没有装进游戏。点“应用”会和需要它的 mod 一起装上。"));

            var ronbank = facts.State.Ronbank;
            if (ronbank.IsMissing) Add(HealthLevel.Warning, Trf($"有 {ronbank.NeededBy} 个启用的 mod 的声音要靠 ronbank 播放，现在还没有它，这些声音不会响。在主界面点“下载 ronbank”。"));
            else if (ronbank.IsBlocked) Add(HealthLevel.Warning, Tr("游戏 Win64 文件夹里的 dsound.dll 是别的工具的，或者读不出来。ronbank 要用同一个位置，所以有些 mod 的声音不会播放。"));
            else if (ronbank.Game == RonbankFound.OtherTool) Add(HealthLevel.Info, Tr("游戏 Win64 文件夹里的 dsound.dll 是别的工具的，或者读不出来。现在启用的 mod 用不到这个位置，不用处理。"));
            else if (ronbank.Game == RonbankFound.ByHand) Add(HealthLevel.Good, Tr("游戏里有 ronbank，不是管理器装的，会直接用它。"));
            else if (ronbank.Game == RonbankFound.Managed) Add(HealthLevel.Good, Tr("游戏里有 ronbank，是管理器装的。"));
            else if (ronbank.NeededBy > 0) Add(HealthLevel.Info, Tr("ronbank 在 mod 库里，现在不在游戏里。点“应用”会放进去。"));
            else Add(HealthLevel.Good, Tr("没有启用需要 ronbank 的 mod。"));

            var reShade = facts.State.ReShade;
            var build = facts.Logs?.ReShade?.Version ?? (reShade.Game == ReShadeFound.Managed ? reShade.Core?.Version : null);
            var called = build is null ? "ReShade" : $"ReShade {build}";
            if (reShade is { IsMissing: true, LacksStandard: true }) Add(HealthLevel.Warning, Trf($"ReShade 的公共着色器没有装全，{reShade.NeededBy} 个启用的画面 mod 里，有些效果可能不会出现。在主界面点“下载 ReShade”补上。"));
            else if (reShade.IsMissing) Add(HealthLevel.Warning, Trf($"有 {reShade.NeededBy} 个启用的 mod 是给 ReShade 用的画面预设或着色器，现在还没有 ReShade，它们不会生效。在主界面点“下载 ReShade”。"));
            else if (reShade.IsBlocked) Add(HealthLevel.Warning, Tr("游戏 Win64 文件夹里的 dxgi.dll 是别的工具的，或者读不出来。ReShade 要用同一个位置，所以画面预设不会生效。"));
            else if (reShade.Game == ReShadeFound.OtherTool) Add(HealthLevel.Info, Tr("游戏 Win64 文件夹里的 dxgi.dll 是别的工具的，或者读不出来，游戏启动时会加载它。它不一定有问题；游戏闪退又找不到原因时，可以按那个工具的说明先停用它再试。"));
            else if (reShade.Game == ReShadeFound.ByHand) Add(HealthLevel.Good, Trf($"游戏里有 {called}，不是管理器装的，会直接用它。预设要进游戏按 Home 键自己选。"));
            else if (reShade.Game == ReShadeFound.Managed) Add(HealthLevel.Good, Trf($"游戏里有 {called}，是管理器装的。"));
            else if (reShade.NeededBy > 0) Add(HealthLevel.Info, Tr("ReShade 在 mod 库里，现在不在游戏里。点“应用”会放进去。"));
            else Add(HealthLevel.Good, Tr("没有启用需要 ReShade 的 mod。"));
        }
    }

    // ---- the last time the game ran ----

    private static void AddLastRun(HealthFacts facts, IReadOnlyList<HealthSuspect> suspects, List<HealthItem> items)
    {
        void Add(HealthLevel level, string message, IEnumerable<string>? details = null, Guid? mod = null) => items.Add(Item(HealthArea.LastRun, level, message, details, mod));
        if (facts.Logs is not { } logs)
        {
            Add(HealthLevel.Info, Tr("没有读到游戏的日志，所以不知道上次运行的情况。"));
            return;
        }
        if (facts.GameRuns) Add(HealthLevel.Info, Tr("游戏正在运行，日志还在写。退出游戏以后再检查一次会更准。"));
        if (facts.LastRun is { } last) Add(HealthLevel.Good, Trf($"从日志看，游戏上次运行到 {When(last)}。"));
        else Add(HealthLevel.Info, Tr("没有找到日志。只有用了 UE4SS、ronbank 或 ReShade，或者游戏闪退过，才会有日志，所以这里看不出上次运行正不正常。"));

        AddScripts(facts, logs.Ue4ss, Add);
        AddSounds(facts, logs.Ronbank, Add);
        AddEffects(facts, logs.ReShade, Add);
        if (logs.Earlier.Count > 0)
            Add(HealthLevel.Info, Trf($"另外存有之前 {logs.Earlier.Count} 次运行的 UE4SS 日志，用来查找闪退的原因。这些副本只留在这台电脑上，最多留 5 份。"), logs.Earlier.Select(l => When(l.At)));
        AddCrashes(facts, logs.Crashes, suspects, Add);
    }

    private static void AddScripts(HealthFacts facts, Ue4ssLog? log, Action<HealthLevel, string, IEnumerable<string>?, Guid?> add)
    {
        var scripts = facts.Installed.Where(r => r.Mod.Ue4ss is { Folders.Count: > 0 }).Select(r => r.Mod).ToArray();
        if (log is null)
        {
            if (scripts.Length > 0) add(HealthLevel.Info, Tr("没有 UE4SS 的日志，还不知道脚本类 mod 有没有启动。装好后先玩一次，再来检查。"), null, null);
            return;
        }
        var outdated = scripts.Where(m => facts.Changed(m) > log.At).ToArray();
        if (outdated.Length > 0)
            add(HealthLevel.Info, Trf($"UE4SS 的日志是 {When(log.At)} 的，这 {outdated.Length} 个脚本类 mod 是在那之后才装上或更新的，日志里看不出它们的情况。玩一次再来检查。"), outdated.Select(m => m.Name), null);

        var started = log.StartedMods.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var running = 0;
        foreach (var mod in scripts.Except(outdated))
        {
            // Without this file a folder is only started when the player's own mods.txt names it.
            var expected = facts.Owners.Where(o => o.Value == mod.Id && Ue4ssPaths.PathInModFolder(o.Key) is { } path && path.Equals(Ue4ssPaths.EnabledFile, StringComparison.OrdinalIgnoreCase))
                .Select(o => Ue4ssPaths.ModFolder(o.Key)!).ToArray();
            var missing = expected.Where(f => !started.Contains(f)).ToArray();
            // A log without any start was cut or belongs to a UE4SS that did not get that far.
            if (missing.Length > 0 && started.Count > 0)
                add(HealthLevel.Warning, Trf($"上次运行时，日志里没有“{mod.Name}”的脚本启动的记录，它可能没有生效。可以重新导入它，点“应用”，再玩一次看看。"), missing, mod.Id);
            else if (expected.Length > 0 && missing.Length == 0) running++;
        }
        if (started.Count == 0 && scripts.Length > outdated.Length)
            add(HealthLevel.Warning, Tr("UE4SS 的日志里没有任何脚本启动的记录，它可能没有正常启动，脚本类 mod 可能都没有生效。"), log.Errors.Take(5).Select(Counted), null);
        if (running > 0) add(HealthLevel.Good, Trf($"上次运行时，{running} 个脚本类 mod 都启动了。"), null, null);

        var unclear = new List<string>();
        foreach (var group in log.Errors.GroupBy(e => HealthSuspects.OwnerOf(facts, e.ModFolder)))
        {
            if (group.Key is not { } mod) unclear.AddRange(group.Select(Counted));
            else if (facts.Changed(mod) <= log.At)
                add(HealthLevel.Warning, Language.Append(Trf($"上次运行时，“{mod.Name}”的脚本报了 {group.Count()} 种错误，它的一部分功能可能没有生效。"), Slowing(group)), group.Select(Counted), mod.Id);
        }
        if (unclear.Count > 0)
            add(HealthLevel.Info, Trf($"UE4SS 的日志里还有 {unclear.Count} 种报错，对不上列表里启用的 mod。不一定影响游戏。"), unclear, null);
        if (log.Errors.Count == 0) add(HealthLevel.Good, Tr("UE4SS 的日志里没有认出报错。没有报错不等于脚本一定正常。"), null, null);
        AddClashes(facts, log, add);
        AddRemarks(facts, log, add);
    }

    /// <summary>An error in every frame costs time each time.</summary>
    private static string Slowing(IEnumerable<Ue4ssError> errors) => errors.Max(e => e.Count) is var most and >= ManyTimes
        ? Trf($"同一种错误出现了 {most} 次，可能每一帧都在报，会拖慢游戏。") : string.Empty;

    /// <summary>Nothing is broken then: two players only have to agree on a version.</summary>
    private static void AddClashes(HealthFacts facts, Ue4ssLog log, Action<HealthLevel, string, IEnumerable<string>?, Guid?> add)
    {
        foreach (var clash in log.Clashes)
        {
            var mod = HealthSuspects.OwnerOf(facts, clash.ModFolder);
            // Another version is there by now.
            if (mod is not null && facts.Changed(mod) > log.At) continue;
            var name = mod?.Name ?? clash.ModFolder;
            add(HealthLevel.Warning, name is null
                ? Trf($"上次联机时，你和房主有一个 mod 的版本不同（房主 {clash.HostVersion}，你 {clash.OwnVersion}），它的联机功能可能停用了。mod 没有坏，请两个人装同一个版本。")
                : Trf($"上次联机时，你和房主的“{name}”版本不同（房主 {clash.HostVersion}，你 {clash.OwnVersion}），它的联机功能可能停用了。mod 没有坏，请两个人装同一个版本。"),
                [clash.Line], mod?.Id);
        }
    }

    [GeneratedRegex(@"\bno UFunction with the specified name\b|\bTried to register a hook\b", RegexOptions.IgnoreCase)]
    private static partial Regex MissingFunction();

    private static void AddRemarks(HealthFacts facts, Ue4ssLog log, Action<HealthLevel, string, IEnumerable<string>?, Guid?> add)
    {
        var lines = new List<string>();
        var missing = false;
        foreach (var remark in log.Remarks)
        {
            var mod = HealthSuspects.OwnerOf(facts, remark.ModFolder);
            if (mod is not null && facts.Changed(mod) > log.At) continue;
            missing |= MissingFunction().IsMatch(remark.Line);
            var name = mod?.Name ?? remark.ModFolder;
            var line = Counted(remark);
            lines.Add(name is null ? line : remark.Line.StartsWith("[Lua] ", StringComparison.Ordinal) ? Trf($"“{name}”自己写的：{line}") : $"“{name}”: {line}");
        }
        if (lines.Count == 0) return;
        var message = Trf($"UE4SS 的日志里有 {lines.Count} 种提示或警告，只供参考，不代表哪个 mod 坏了。有些是 mod 自己写的。");
        add(HealthLevel.Info, missing ? Language.Append(message, Tr("其中有 mod 要用的游戏功能没有找到，多半是游戏更新后改了名，要等 mod 更新。")) : message, lines, null);
    }

    private static void AddSounds(HealthFacts facts, RonbankLog? log, Action<HealthLevel, string, IEnumerable<string>?, Guid?> add)
    {
        var needing = facts.Installed.Where(r => r.Mod.NeedsRonbank).Select(r => r.Mod).ToArray();
        if (log is null)
        {
            if (needing.Length > 0 && facts.State.Ronbank.Game is RonbankFound.Managed or RonbankFound.ByHand)
                add(HealthLevel.Info, Tr("没有 ronbank 的日志，还不知道声音有没有加载。装好后先玩一次，再来检查。"), null, null);
            return;
        }
        if (needing.Any(m => facts.Changed(m) > log.At))
            add(HealthLevel.Info, Trf($"ronbank 的日志是 {When(log.At)} 的，有些声音是在那之后才装上或更新的，日志里看不出它们的情况。玩一次再来检查。"), needing.Where(m => facts.Changed(m) > log.At).Select(m => m.Name), null);
        if (log.Loaded.Count > 0) add(HealthLevel.Good, Trf($"上次运行时，ronbank 加载了 {log.Loaded.Count} 个声音文件。"), log.Loaded, null);
        foreach (var group in log.Failed.GroupBy(f => HealthSuspects.OwnerOfBank(facts, f.Bank)))
        {
            if (group.Key is not { } mod)
                add(HealthLevel.Info, Trf($"上次运行时，ronbank 有 {group.Count()} 个声音文件没有加载，对不上列表里启用的 mod。"), group.Select(f => f.Line), null);
            else if (facts.Changed(mod) <= log.At)
                add(HealthLevel.Warning, Trf($"上次运行时，“{mod.Name}”有 {group.Count()} 个声音文件没有加载，这些声音可能没有响。"), group.Select(f => f.Line), mod.Id);
        }
    }

    /// <summary>One entry for everything: a ReShade put in by hand often has a hundred effects that nobody uses.</summary>
    private static void AddEffects(HealthFacts facts, ReShadeLog? log, Action<HealthLevel, string, IEnumerable<string>?, Guid?> add)
    {
        var needing = facts.Installed.Where(r => r.Mod.NeedsReShade).Select(r => r.Mod).ToArray();
        if (log is null)
        {
            if (needing.Length > 0 && facts.State.ReShade.Game is ReShadeFound.Managed or ReShadeFound.ByHand)
                add(HealthLevel.Info, Tr("没有 ReShade 的日志，还不知道画面效果有没有加载。装好后先玩一次，再来检查。"), null, null);
            return;
        }
        // Without its dll the log is only left over.
        if (facts.State.ReShade.Game is not (ReShadeFound.Managed or ReShadeFound.ByHand)) return;
        if (needing.Any(m => facts.Changed(m) > log.At))
            add(HealthLevel.Info, Trf($"ReShade 的日志是 {When(log.At)} 的，有些预设或着色器是在那之后才装上或更新的，日志里看不出它们的情况。玩一次再来检查。"), needing.Where(m => facts.Changed(m) > log.At).Select(m => m.Name), null);

        var failed = log.Failed.Select(f => (f.Line, f.Effect, Owner: HealthSuspects.OwnerOfShader(facts, f.Effect))).Where(f => f.Owner is null || facts.Changed(f.Owner) <= log.At).ToArray();
        // The missing shaders may have been installed since.
        var newer = facts.Installed.Where(r => r.Mod.NeedsReShade && facts.Changed(r.Mod) > log.At).SelectMany(r => r.Mod.InstallFiles).Select(f => NameOf(f.Target!.RelativePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknown = log.UnknownTechniques.Select(u => (Name: u.Technique[(u.Technique.LastIndexOf('@') + 1)..], u.Line)).Where(u => !newer.Contains(u.Name)).ToArray();
        if (failed.Length == 0 && log.MissingTextures.Count == 0 && unknown.Length == 0)
        {
            if (log.Failed.Count == 0 && log.UnknownTechniques.Count == 0) add(HealthLevel.Good, Tr("ReShade 的日志里没有效果加载失败。"), null, null);
            return;
        }
        var owners = failed.Select(f => f.Owner).OfType<ModPackage>().DistinctBy(m => m.Id).ToArray();
        var message = string.Empty;
        var level = owners.Length > 0 ? HealthLevel.Warning : HealthLevel.Info;
        if (failed.Length > 0)
        {
            message = Trf($"上次运行时，ReShade 有 {failed.Length} 个效果没有编译成功，不会显示，其余效果照常。不影响游戏本身。");
            var lacking = failed.Where(f => log.MissingIncludes.ContainsKey(f.Effect)).Select(f => NameOf(log.MissingIncludes[f.Effect].Replace('\\', '/'))).ToArray();
            var standard = lacking.Where(n => ReShadePaths.StandardFiles.Any(s => n.Equals(NameOf(s.Path), StringComparison.OrdinalIgnoreCase))).ToArray();
            var others = lacking.Where(n => !standard.Contains(n, StringComparer.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            string Names(IEnumerable<string> files) => string.Join(Tr("、"), files.Distinct(StringComparer.OrdinalIgnoreCase).Take(5));
            if (standard.Length > 0)
            {
                var core = facts.State.ReShade.Core;
                var isFixed = facts.State.ReShade.Game == ReShadeFound.Managed && core is not null && core.ImportedAt > log.At
                    && standard.All(n => core.InstallFiles.Any(f => n.Equals(NameOf(f.Target!.RelativePath), StringComparison.OrdinalIgnoreCase)));
                message = Language.Append(message, Trf($"其中 {standard.Length} 个是因为缺 ReShade 的公共着色器（{Names(standard)}）。"));
                message = Language.Append(message, isFixed ? Tr("现在已经补上了，再玩一次就能确认。")
                    : facts.State.ReShade.Game == ReShadeFound.Managed ? Tr("请在主界面点“下载 ReShade”补上，再点“应用”。")
                    : Tr("游戏里的 ReShade 是手动装的，请再运行一次它的安装程序，把 Standard effects 装上。"));
                if (isFixed && standard.Length == failed.Length) level = HealthLevel.Info;
            }
            if (others.Length > 0) message = Language.Append(message, Trf($"{(standard.Length > 0 ? Tr("另有") : Tr("其中"))} {others.Length} 个缺少要用的文件：{Names(others)}。请看作者的说明，把缺的着色器也装上。"));
            if (owners.Length > 0 && lacking.Length < failed.Length) message = Language.Append(message, Trf($"出问题的着色器来自{string.Join(Tr("、"), owners.Select(m => Trf($"“{m.Name}”")))}，可以看看它有没有更新，或者作者有没有说还要装别的着色器。"));
        }
        if (unknown.Select(u => u.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() is { Length: > 0 } names)
        {
            var some = string.Join(Tr("、"), names.Take(5)) + (names.Length > 5 ? Tr(" 等") : string.Empty);
            var have = ReShadePackages.In(facts.State.ReShade.Core);
            var why = names.All(n => ReShadePackages.Of(n) is { } package && !have.Contains(package.Id)) ? facts.State.ReShade.IsMissing ? Tr("在主界面点“下载 ReShade”，会一起补齐。") : Tr("在主界面点“补齐着色器”就能自动下载。")
                // The file is there, so the author of the shader has changed something since the preset was made.
                : names.All(n => ReShadePackages.Of(n) is { } package && have.Contains(package.Id)) ? Tr("着色器已经有了，多半是它后来改了名字，这个预设是按旧版做的。其余效果不受影响，想用它可以在游戏里按 Home 键重新打开。")
                : Tr("多半是没有装它的着色器，请看作者的说明，把缺的也装上。");
            message = Language.Append(message, Trf($"预设打开的效果里有 {names.Length} 个没有找到：{some}。") + why);
        }
        if (log.MissingTextures.Count > 0) message = Language.Append(message, Trf($"ReShade 有 {log.MissingTextures.Count} 张图片没有找到，用到它们的效果可能不对。请看作者的说明，把缺的文件也装上。"));
        add(level, message, failed.Select(f => f.Line).Concat(unknown.Select(u => u.Line)).Concat(log.MissingTextures.Select(t => t.Line)), owners.Length == 1 && failed.All(f => f.Owner is not null) ? owners[0].Id : null);
    }

    private static void AddCrashes(HealthFacts facts, IReadOnlyList<GameCrash> crashes, IReadOnlyList<HealthSuspect> suspects, Action<HealthLevel, string, IEnumerable<string>?, Guid?> add)
    {
        if (crashes.Count == 0)
        {
            add(HealthLevel.Good, Tr("没有找到游戏闪退的记录。"), null, null);
            return;
        }
        var crash = crashes[0];
        var past = facts.RanAgain(crash) || facts.Now - crash.At > HealthSuspects.CrashMatters;
        var message = Trf($"游戏上次闪退是 {When(crash.At)}。");
        if (facts.RanAgain(crash)) message = Language.Append(message, Tr("之后又运行过，没有留下新的闪退记录。"));
        if (HealthSuspects.WhileStarting(crash)) message = Language.Append(message, Tr("那次在启动阶段就闪退了，原因可能是启动时加载的 pak 或 dll，可以先停用最近加的 pak 试试。"));
        if (HealthSuspects.SameAs(crash, crashes) is var same and > 1) message = Language.Append(message, Trf($"最近 {crashes.Count} 次闪退里，有 {same} 次在同一个地方。"));
        message = Language.Append(message, Tr("闪退不一定和 mod 有关。"));
        add(past ? HealthLevel.Info : HealthLevel.Warning, message, crashes.Select(c =>
        {
            var line = $"{When(c.At)}  {(c.Message.Length > 0 ? c.Message : Tr("没有错误信息"))}";
            return c.AfterSeconds is { } seconds ? Language.Append(line, Trf($"（启动后 {seconds} 秒）")) : line;
        }), null);
        if (past || suspects.Count > 0) return;
        add(HealthLevel.Info, Tr("日志看不出是哪个 mod 引起闪退。想找出来，可以每次停用一半来试，步骤在下面。"),
        [
            Tr("1. 新建一个方案，复制现在的，这样原来的不会乱。"),
            Tr("2. 先停用全部 mod，点“应用”，玩一次。还是闪退，就和这些 mod 无关，可以在 Steam 里验证游戏文件，再更新显卡驱动。"),
            Tr("3. 不闪退，就启用其中一半（最近加的先留着不启用），点“应用”，再玩一次。"),
            Tr("4. 闪退，问题就在启用的这一半里；不闪退，就在另一半里。对有问题的那一半，再重复第 3 步。补丁要和它的原 mod 一起启用或停用。"),
            Tr("5. 剩下一个时，看它有没有新版；没有就先停用它。"),
        ], null);
    }
}
