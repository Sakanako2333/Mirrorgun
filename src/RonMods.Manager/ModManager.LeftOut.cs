using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Files that are gone from the library, or that could not be put into the game, as a rule because of a virus scanner. Only the mod they
/// belong to stays out, as a whole; all others are installed.
/// </summary>
public sealed partial class ModManager
{
    private static readonly IReadOnlySet<Guid> Nobody = new HashSet<Guid>();

    /// <summary>What the player has to hear about an apply that left something out. See <see cref="ModsLeftOutException"/>.</summary>
    private sealed class LeftOutNews
    {
        private readonly List<(Guid Mod, string Text)> _mods = [];
        public IReadOnlyList<string> Mods => [.. _mods.Select(m => m.Text)];
        public List<string> Tools { get; } = [];
        /// <summary>About those that are still in the game, see <see cref="HoldBack"/>.</summary>
        public List<string> Kept { get; } = [];

        public void Add(Guid mod, params IEnumerable<string> texts) => _mods.AddRange(texts.Select(t => (mod, t)));
        public void Forget(Guid mod) => _mods.RemoveAll(m => m.Mod == mod);
    }

    /// <summary>Some of the names, for a message.</summary>
    private static string Some(IReadOnlyList<string> names)
    {
        const int most = 3;
        return names.Count <= most ? string.Join(Tr("、"), names) : Trf($"{string.Join(Tr("、"), names.Take(most))} 等 {names.Count} 个文件");
    }

    // ---- in use ----

    /// <summary>The first file that another program held while the last plan was made. Only applying asks for it.</summary>
    private string? _held;

    /// <summary>ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION; outside of Windows EWOULDBLOCK.</summary>
    /// <returns>Whether it is that.</returns>
    private bool NoteIfHeld(Exception ex, string path)
    {
        if (ex is not IOException || !(OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 32 or 33 : ex.HResult is 11 or 35)) return false;
        _held ??= path;
        return true;
    }

    // ---- gone from the library ----

    /// <summary>A file that has to be in the game is gone from the library: nothing of its mod is installed, and what was comes out.</summary>
    /// <param name="files">What is to be in the game. Files in another language, or covered by another mod, are not among them.</param>
    /// <returns>False when nothing was blocked.</returns>
    private static bool BlockIncomplete(IReadOnlyList<ModPackage> free, IReadOnlyList<DesiredFile> files, IDeploymentEngine? engine, Dictionary<Guid, ModBlock> blocks)
    {
        var before = blocks.Count;
        foreach (var mod in (engine?.FindMissing(files) ?? files.Where(f => !File.Exists(f.SourcePath))).GroupBy(f => f.ModId))
        {
            if (mod.Key == IModStore.LoaderId)
                foreach (var script in free.Where(m => m.Ue4ss is not null)) blocks.TryAdd(script.Id, Ue4ssChoice.Incomplete);
            else if (free.Any(m => m.Id == mod.Key))
                blocks.TryAdd(mod.Key, new(BlockReason.ReimportNeeded,
                    Trf($"Mod 库里少了这个 Mod 的文件 {Some([.. mod.Select(f => Path.GetFileName(f.SourcePath))])}，可能被杀毒软件隔离了，所以整个 Mod 都没有装进游戏。请找到原来的压缩包，重新导入一次。")) { FileGone = true });
        }
        return blocks.Count != before;
    }

    /// <summary>Files that are gone but not needed now are no reason to keep a mod out. The player should know all the same.</summary>
    private void AddUnneededNotices(List<string> notices, IReadOnlyList<ModPackage> enabled, Wanted wanted)
    {
        var needed = wanted.Files.Select(f => f.SourcePath).ToHashSet(StringComparer.Ordinal);
        foreach (var mod in enabled.Where(m => !wanted.Blocks.ContainsKey(m.Id)))
            if (mod.InstallFiles.Concat(mod.Files.Where(f => f.SettingsFor is not null)).Where(f => store.GetSourcePath(mod, f) is var path && !needed.Contains(path) && !File.Exists(path)).Select(f => Path.GetFileName(f.LibraryPath)).ToArray() is { Length: > 0 } gone)
                notices.Add(Trf($"Mod 库里少了“{mod.Name}”的文件 {Some(gone)}，可能被杀毒软件隔离了。现在用不上，这个 Mod 照常使用。想补上，请找到原来的压缩包，重新导入一次。"));
    }

    // ---- could not be installed ----

    /// <summary>
    /// Everything was undone because of this file. Notes which mods have to stay out for the next try. Each try leaves out at least
    /// one more, so there are never more of them than mods.
    /// </summary>
    /// <param name="left">Gets what to tell the player once the rest is installed.</param>
    /// <returns>False when nothing can be left out for it: then the whole run has failed.</returns>
    private bool LeaveOut(TakenFile taken, Wanted wanted, HashSet<Guid> leftOut, LeftOutNews left)
    {
        // Installed as a file of UE4SS, but it is the mod that lost it: the others do with other settings.
        if (taken is { FromLibrary: true } && taken.ModId == IModStore.LoaderId && wanted.Settings is { } settings && !File.Exists(settings.Path) && taken.FileName.Equals(Ue4ssSettings.FileName, StringComparison.OrdinalIgnoreCase))
            taken = taken with { ModId = settings.Mod.Id };
        var enabled = EnabledInOrder().Where(m => !leftOut.Contains(m.Id)).ToArray();
        string owner, result;
        if (taken.ModId == IModStore.LoaderId)
        {
            var mods = enabled.Where(m => m.Ue4ss is not null).ToArray();
            if (mods.Length == 0) return false;
            leftOut.UnionWith(mods.Select(m => m.Id));
            owner = LoaderName;
            result = Trf($"所以这次没有装 UE4SS，需要它的 Mod 也整个没有装进游戏：{string.Join(Tr("、"), mods.Select(m => $"“{m.Name}”"))}。其他改动已经照常完成。");
        }
        // A shader; what else there is of ReShade the engine leaves out by itself.
        else if (taken.ModId == IModStore.ReShadeId)
        {
            if (!leftOut.Add(IModStore.ReShadeId)) return false;
            owner = ReShadeName;
            result = Tr("所以这次没有装 ReShade，预设的画面效果不会出现，其他改动已经照常完成。");
        }
        else
        {
            if (enabled.FirstOrDefault(m => m.Id == taken.ModId) is not { } mod) return false;
            leftOut.Add(mod.Id);
            owner = $"“{mod.Name}”";
            result = Tr("所以这次整个 Mod 都没有装进游戏，其他改动已经照常完成。");
        }
        var (what, advice) = taken switch
        {
            { FromLibrary: true } => (Trf($"Mod 库里的 {taken.FileName}（{owner}）刚才不见了，多半是被杀毒软件隔离了。"),
                taken.ModId == IModStore.LoaderId || taken.ModId == IModStore.ReShadeId ? Trf($"请在杀毒软件里允许它，再重新下载 {owner}。") : Tr("请在杀毒软件里允许它，再重新导入这个 Mod。")),
            { Cause: TakenCause.Scanner } => (Trf($"{taken.FileName}（{owner}）没能留在游戏里，多半是被杀毒软件拦下或隔离了。"),
                Tr("请在杀毒软件里允许它，或者把游戏文件夹加入排除列表，再点一次“应用”。")),
            _ => (Trf($"{taken.FileName}（{owner}）没能写进游戏，可能是没有写入权限，也可能是被杀毒软件拦下了。"),
                Tr("请在杀毒软件里允许它，或者把游戏文件夹加入排除列表；如果游戏文件夹是只读的，或者写入需要管理员权限，请先改好。然后再点一次“应用”。")),
        };
        string[] said = [Language.Append(Language.Append(what, result), advice), .. taken.Warnings];
        if (taken.ModId == IModStore.ReShadeId) left.Tools.AddRange(said);
        else left.Add(taken.ModId, said);
        return true;
    }

    /// <summary>
    /// Why ronbank or ReShade is not in the game now although an installed mod needs it. Also when the library never had one: the main window
    /// says so all the time, with a button to get it, but who only wants to play does not look there.
    /// </summary>
    private void AddMissingTools(List<string> tools, Wanted wanted, IReadOnlySet<Guid> leftOut)
    {
        var mods = EnabledInOrder().Where(m => !leftOut.Contains(m.Id) && !wanted.Blocks.ContainsKey(m.Id)).ToArray();
        // One of ours that cannot be used any more is out of the game by now.
        var ronbank = wanted.Ronbank == RonbankFound.Managed ? RonbankFound.None : wanted.Ronbank;
        var reShade = wanted.ReShade == ReShadeFound.Managed ? ReShadeFound.None : wanted.ReShade;
        var sounds = RonbankNow(ronbank, mods.Count(m => m.NeedsRonbank), libraryThere: true);
        var effects = ReShadeNow(reShade, mods.Count(m => m.NeedsReShade), wanted, libraryThere: true);
        if (sounds.IsMissing && store.BankLoader is null)
            tools.Add(Tr("还没有 ronbank，有些 Mod 的声音不会播放。想听到这些声音，请先取消，在主窗口点“下载 ronbank”，再启动游戏。"));
        if (effects is { IsMissing: true, Game: ReShadeFound.None } && store.ReShade is null)
            tools.Add(Tr("还没有 ReShade，画面预设不会生效。想用这些预设，请先取消，在主窗口点“下载 ReShade”，再启动游戏。"));
        AddRonbankNotices(tools, sounds, wanted, null);
        AddReShadeNotices(tools, effects, wanted, null);
    }

    /// <summary>
    /// The paks of a mod that is left out only this time keep their number. Otherwise those of all later mods would get another
    /// one, and the list, which counts the mod again, would show them as not applied.
    /// </summary>
    private LoadOrderPlan PlanWithGaps(IReadOnlyList<ModPackage> enabledInOrder, Ue4ssLayout layout, IReadOnlySet<Guid> leftOut, SlotPins pins)
    {
        if (leftOut.Count == 0) return planner.Plan(enabledInOrder, store.GetSourcePath, layout, pins);
        var wanted = enabledInOrder.ToDictionary(m => m.Id);
        var all = EnabledInOrder().Where(m => leftOut.Contains(m.Id) || wanted.ContainsKey(m.Id))
            .Select(m => wanted.GetValueOrDefault(m.Id) ?? m with { Files = [.. m.Files.Where(f => f.Kind == FileKind.Pak)] }).ToArray();
        // Every mod's paks lie in a folder of its own, so these are in nobody's way.
        var plan = planner.Plan(all, store.GetSourcePath, layout, pins);
        DesiredFile[] Without(IReadOnlyList<DesiredFile> files) => [.. files.Where(f => !leftOut.Contains(f.ModId))];
        return plan with { Files = Without(plan.Files), Overridden = Without(plan.Overridden), All = Without(plan.All), Refused = [.. plan.Refused.Where(r => !leftOut.Contains(r.ModId))] };
    }
}
