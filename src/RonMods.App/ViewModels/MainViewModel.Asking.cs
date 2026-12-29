using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.ViewModels;

/// <summary>What only the player can say about a mod is asked in one window, before it is enabled for the first time.</summary>
public sealed partial class MainViewModel
{
    private const int MaxAsked = 5;

    private static string NamesOf(IReadOnlyList<ModPackage> mods) =>
        string.Join(Tr("、"), mods.Take(MaxAsked).Select(m => $"“{m.Name}”")) + (mods.Count > MaxAsked ? Trf($" 等 {Texts.Count(mods.Count)} 个 mod") : string.Empty);

    private static IEnumerable<string> DllsToPlace(ModPackage mod) => mod.Files.Where(f => f is { AskedPlace: not null, Refused: not null }).Select(f => Texts.FileName(f.LibraryPath));

    /// <summary>All mods of one click are asked about together.</summary>
    /// <param name="alone">Nothing else is switched on by this click. Then the button itself says where the dll goes, and there is nothing to tick.</param>
    /// <param name="enables">False when only the place is chosen, in the details.</param>
    /// <returns>Null = cancelled. Otherwise the mods that may be enabled, what to note for them first, and what to say about the others.</returns>
    private async Task<(IReadOnlyList<Guid> Agreed, Func<Task> Note, string? Refused)?> AskAboutAsync(IReadOnlyList<ModPackage> mods, bool alone, bool enables = true)
    {
        var first = mods.Where(m => m.AsksFirst).ToList();
        var untrusted = mods.Where(m => m.NeedsTrust).ToList();
        var said = new List<string>();
        if (untrusted.Count > 0) said.Add(Trf($"{NamesOf(untrusted)}会把 dll 放在游戏程序旁边，游戏每次启动都会运行里面的代码。你还没有确认过信任它的来源。"));
        // The archive names their place, but nobody can tell whether the mod needs them.
        var withGame = first.Where(m => m.PlacesFilesOfTheGame).ToList();
        if (withGame.Count > 0) said.Add(Trf($"{NamesOf(withGame)}带着游戏自己的程序，作者可能把整个游戏文件夹打包了。里面的 {string.Join(Tr("、"), withGame.SelectMany(DllsToPlace).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxAsked))} 等文件分不清是 mod 需要的，还是游戏自己的。装的话，游戏里同名的会先备份，停用后换回来。要装这些文件吗？"));
        // With the dll or not at all: every mod is its own question.
        var unplaced = first.Where(m => m.WaitsForPlace).ToList();
        if (unplaced.Count > 0)
            said.Add(Trf($"{NamesOf(unplaced)}里的 {string.Join(Tr("、"), unplaced.SelectMany(DllsToPlace).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxAsked))} 要放在游戏程序旁边才有用，但压缩包里没有写明放在哪个文件夹。放过去以后，游戏每次启动都会运行里面的代码。和它在同一个文件夹里、没有别的位置可放的文件也一起放。")
                + (alone ? Tr("放过去，整个 mod 才会装；取消的话，这个 mod 一个文件都不装，下次启用时再问。") : Tr("要装的在下面勾上；没有勾的不启用，一个文件都不装，下次启用时再问。")));
        var projects = first.Where(m => m.IsMapProject).ToList();
        if (projects.Count > 0) said.Add(Trf($"{NamesOf(projects)}是做地图用的工程文件，里面的游戏配置文件（ini）装进去可能影响游戏。"));
        // Those with a place to ask for are named above.
        var left = first.Select(m => (Mod: m, Why: Refusals.LeftOut(m.Files.Where(f => f.AskedPlace is null)))).Where(m => m.Why is not null).ToList();
        said.AddRange(left.Take(MaxAsked).Select(m => Trf($"“{m.Mod.Name}”：{m.Why}")));
        if (left.Count > MaxAsked) said.Add(Trf($"还有 {Texts.Count(left.Count - MaxAsked)} 个 mod 也有装不了的文件，详情里会写明。"));

        var toPlace = withGame.Concat(unplaced).ToList();
        var asksForTrust = untrusted.Count > 0 || toPlace.Any(m => m.WithDlls(true).NeedsTrust);
        var answer = await _shell.AskAsync(new Question(first.Count == 0 ? Tr("信任这个来源吗？") : Tr("启用前先看一下"), string.Join("\n\n", said),
            !enables ? Tr("放到 Win64") : alone && unplaced.Count > 0 ? Tr("放到 Win64 并启用") : Tr("启用"))
        {
            Choices = withGame.Count == 0 ? [] :
            [
                new(Tr("装这些文件"), Tr("放到游戏里对应的位置。游戏自己的 exe 不会装。")),
                new(Tr("只装其余的"), Tr("少了需要的文件，mod 可能没有效果。以后可以在详情里改。")),
            ],
            Items = alone ? [] : [.. unplaced.Select(m => new QuestionChoice(Trf($"“{m.Name}”：放到游戏程序旁边（Win64）"), string.Join(Tr("、"), DllsToPlace(m).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxAsked))))],
            Option = asksForTrust ? Tr("我信任它的来源") : string.Empty,
            OptionNote = !asksForTrust ? string.Empty : toPlace.Count == 0 ? Tr("管理器没有核对过里面的代码。不勾选就不会启用它。") : Tr("管理器没有核对过里面的代码。要把 dll 放进游戏的，不勾选就不会启用。"),
        });
        if (answer is null) return null;

        var withFiles = answer.Choice == 0 && withGame.Count > 0;
        var noPlace = alone ? [] : unplaced.Where((_, i) => !answer.Items.Contains(i)).ToList();
        bool RunsCode(ModPackage mod) => mod.NeedsTrust || ((unplaced.Contains(mod) || (withFiles && withGame.Contains(mod))) && mod.WithDlls(true).NeedsTrust);
        var needTrust = mods.Except(noPlace).Where(RunsCode).ToList();
        var agreed = mods.Except(noPlace).Except(answer.Ticked ? [] : needTrust).ToList();
        var refused = new List<string>();
        if (noPlace.Count > 0) refused.Add(Trf($"没有选放哪里，所以没有启用{NamesOf(noPlace)}。"));
        if (!answer.Ticked && needTrust.Count > 0) refused.Add(Trf($"没有勾选信任，所以没有启用{NamesOf(needTrust)}。"));
        var placed = agreed.Where(m => unplaced.Contains(m) || (withFiles && withGame.Contains(m))).Select(m => m.Id).ToList();
        var settled = agreed.Where(m => m.AsksFirst).Select(m => m.Id).Except(placed).ToList();
        var trusted = agreed.Intersect(needTrust).Select(m => m.Id).ToList();
        return ([.. agreed.Select(m => m.Id)], async () =>
        {
            if (placed.Count > 0) await _manager.SettleAsync(placed, true);
            if (settled.Count > 0) await _manager.SettleAsync(settled, false);
            if (trusted.Count > 0) await _manager.TrustAsync(trusted);
        }, refused.Count == 0 ? null : string.Join('\n', refused));
    }

    private async Task AskAndEnableAsync(IReadOnlyCollection<Guid> ids, List<ModRowViewModel> unsure, Func<IReadOnlyCollection<Guid>, Task>? call)
    {
        (IReadOnlyList<Guid> Agreed, Func<Task> Note, string? Refused)? answer = null;
        await ExclusiveAsync(async () => answer = await AskAboutAsync([.. unsure.Select(r => r.Row.Mod)], ids.Count == 1));
        if (answer is not { } said) return;
        var refused = unsure.Select(r => r.Id).Except(said.Agreed).ToList();
        // The others of the selection or the group are not kept waiting.
        await SwitchAsync([.. ids.Except(refused)], true, async changing =>
        {
            await said.Note();
            await (refused.Count == 0 && call is not null ? call(changing) : _manager.SetEnabledAsync(changing, true));
        });
        if (said.Refused is { } why) ResultText = why;
    }

    /// <summary>What was just imported stays off until this is answered; an updated mod that is on asks as well when there is something new.</summary>
    /// <param name="enable">The mods that would be on by now.</param>
    private async Task AskAfterImportAsync(IReadOnlyCollection<Guid> imported, IReadOnlyCollection<Guid> enable)
    {
        var mods = State?.Mods.Where(r => imported.Contains(r.Mod.Id) && r.Mod.AsksFirst && (r.Enabled || enable.Contains(r.Mod.Id))).ToList() ?? [];
        // They were asked about the dll in the import window a moment ago, and did not say yes.
        var untrusted = State?.Mods.Where(r => imported.Contains(r.Mod.Id) && r is { Enabled: false, Mod: { NeedsTrust: true, AsksFirst: false } }).Select(r => r.Mod).ToList() ?? [];
        if (untrusted.Count > 0) ResultText = Append(ResultText, Trf($"{NamesOf(untrusted)}带有 dll，没有勾选信任，所以还没有启用。启用时会再问。"));
        if (mods.Count == 0) return;
        var answer = await AskAboutAsync([.. mods.Select(r => r.Mod)], mods.Count == 1);
        if (answer is { } said)
        {
            var on = said.Agreed.Where(enable.Contains).ToList();
            if (!await GuardAsync(Tr("没有启用成功"), async () =>
            {
                await said.Note();
                if (on.Count > 0) await _manager.SetEnabledAsync(on, true);
            })) return;
        }
        // An update of a mod that is on brought the dll or the settings of a map project. Without an answer it goes off, so that switching it on asks again.
        var waiting = State?.Mods.Where(r => mods.Any(m => m.Mod.Id == r.Mod.Id) && r is { Enabled: true, Mod.AsksFirst: true } && (r.Mod.WaitsForPlace || r.Mod.IsMapProject)).Select(r => r.Mod.Id).ToList() ?? [];
        if (waiting.Count > 0 && !await GuardAsync(Tr("没有停用成功"), () => _manager.SetEnabledAsync(waiting, false))) return;
        var off = State?.Mods.Where(r => mods.Any(m => m.Mod.Id == r.Mod.Id) && !r.Enabled).Select(r => r.Mod).ToList() ?? [];
        if (off.Count > 0) ResultText = Append(ResultText, Trf($"{NamesOf(off)}还没有启用。勾选它时会再问。"));
    }

    /// <summary>The answer about the dlls of a mod, changed later in its panel.</summary>
    private async Task PlaceDllsAsync(Guid id, bool place, Action settled)
    {
        var mod = State?.Mods.FirstOrDefault(r => r.Mod.Id == id)?.Mod;
        if (place && mod is { WaitsForPlace: true })
        {
            // The same window as when it is switched on, with everything else there is to say about it.
            (IReadOnlyList<Guid> Agreed, Func<Task> Note, string? Refused)? answer = null;
            await ExclusiveAsync(async () => answer = await AskAboutAsync([mod], alone: true, enables: false));
            if (answer is { Agreed.Count: > 0 } said) await RunLightAsync(said.Note, Tr("没有切换成功"), settled);
            else
            {
                settled();
                UpdateSelectionState();
                if (answer is not null) ResultText = Trf($"没有勾选信任，所以“{mod.Name}”保持原来的选择。");
            }
            return;
        }
        var asks = place && mod?.WithDlls(true).NeedsTrust == true;
        if (asks)
        {
            bool? trusted = null;
            await ExclusiveAsync(async () => trusted = await _shell.ConfirmWithOptionAsync(Tr("信任这个来源吗？"),
                Trf($"“{mod!.Name}”会把 dll 放在游戏程序旁边，游戏每次启动都会运行里面的代码。你还没有确认过信任它的来源。"), Tr("使用"), destructive: false,
                Tr("我信任它的来源"), Tr("管理器没有核对过里面的代码。不勾选就保持原来的选择。")));
            if (trusted != true)
            {
                settled();
                UpdateSelectionState();
                if (trusted == false) ResultText = Trf($"没有勾选信任，所以“{mod!.Name}”保持原来的选择。");
                return;
            }
        }
        await RunLightAsync(async () =>
        {
            await _manager.SettleAsync([id], place);
            if (asks) await _manager.TrustAsync([id]);
        }, Tr("没有切换成功"), settled);
        if (!place && State?.Mods.FirstOrDefault(r => r.Mod.Id == id) is { Mod.WaitsForPlace: true } now) ResultText = Trf($"“{now.Mod.Name}”已经停用，应用后移出游戏。下次启用时会再问放哪里。");
    }
}
