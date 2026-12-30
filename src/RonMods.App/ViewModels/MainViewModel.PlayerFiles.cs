using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.ViewModels;

// What an import or a removal does to something the player already has: files of their own in the library, and mods that lose to the new one.
public sealed partial class MainViewModel
{
    /// <summary>The player's own files in the folders of these mods, by mod. Mods without any are left out.</summary>
    private async Task<Dictionary<Guid, IReadOnlyList<string>>> FindAddedFilesAsync(IEnumerable<Guid> mods, CancellationToken ct)
    {
        var found = new Dictionary<Guid, IReadOnlyList<string>>();
        foreach (var id in mods)
            if (await _manager.ListAddedFilesAsync(id, ct) is { Count: > 0 } files) found[id] = files;
        return found;
    }

    /// <summary>Lists all of them: whoever agrees has to be able to see what goes.</summary>
    private Task<bool> ConfirmAddedFilesAsync(string title, IReadOnlyList<(string Mod, IReadOnlyList<string> Files)> added, string consequence, string confirm)
    {
        static string Lines(IReadOnlyList<string> files) => string.Join('\n', files.Select(f => f.Replace('/', '\\')));
        var list = added is [var only]
            ? Trf($"“{only.Mod}”在 Mod 库的文件夹里有 {Texts.Count(only.Files.Count)} 个文件是压缩包里没有的，可能是你自己放的：\n\n{Lines(only.Files)}")
            : Trf($"这 {Texts.Count(added.Count)} 个 Mod 在 Mod 库的文件夹里有压缩包里没有的文件，可能是你自己放的：\n\n{string.Join("\n\n", added.Select(a => Trf($"{a.Mod}：\n{Lines(a.Files)}")))}");
        return _shell.ConfirmAsync(title, $"{list}\n\n{consequence}", confirm, destructive: true);
    }

    /// <summary>Null when the player does not want to lose what they put there; nothing has been changed then.</summary>
    private async Task<ImportDecision?> AgreeToUpdateAsync(ImportDecision decision, CancellationToken ct)
    {
        if (decision.ReplaceModId is not { } id || (await FindAddedFilesAsync([id], ct)).GetValueOrDefault(id) is not { } files) return decision;
        var name = State?.Mods.FirstOrDefault(m => m.Mod.Id == id)?.Mod.Name ?? decision.Choices.Name;
        return await ConfirmAddedFilesAsync(Tr("更新 Mod"), [(name, files)], Tr("更新会把它们一起删除，不能恢复。想留着的话，先点“取消”，把它们复制到别的地方再更新。"), Tr("更新并删除"))
            ? decision with { Choices = decision.Choices with { AddedFilesToDelete = files } } : null;
    }

    /// <summary>The mods from before an import of which it is not known yet whether the new ones really cover them.</summary>
    private IReadOnlySet<Guid>? _coveredLater;

    /// <summary>
    /// A new mod has the highest priority, so it may win against mods the player had put in order before. Says which ones, here and in a
    /// notice that stays until it is dismissed.
    /// </summary>
    /// <param name="before">The mods that were in the library before the import. One that was updated keeps its place and is not new.</param>
    private string DescribeCovered(IReadOnlySet<Guid> before)
    {
        if (State is not { } state) return string.Empty;
        var keptOut = state.Mods.Where(r => r.Blocked is { Reason: BlockReason.Conflict }).Select(r => r.Mod.Name).ToHashSet();
        // Without those that are off: they win against nobody, and nobody wins against them.
        var winners = state.Mods.Where(r => r.Enabled && !before.Contains(r.Mod.Id))
            .Select(r => (r.Mod.Name, Covered: (IReadOnlyList<string>)[.. r.Overrides.Concat(r.Patches).Distinct().Select(n => keptOut.Contains(n) ? Trf($"“{n}”（不能一起用，没有装进游戏）") : Trf($"“{n}”"))])).Where(w => w.Covered.Count > 0).ToList();
        if (winners.Count == 0) return string.Empty;

        static string All(IReadOnlyList<string> names) => string.Join(Tr("、"), names);
        var text = winners is [var one]
            ? Trf($"刚导入的“{one.Name}”盖过了{All(one.Covered)}。它们有相同的内容，应用后用“{one.Name}”的。")
            : Trf($"刚导入的 Mod 里，有些盖过了别的 Mod。相同的内容，应用后用前面那个的：\n{string.Join('\n', winners.Select(w => Trf($"“{w.Name}”盖过了{All(w.Covered)}")))}");
        KeepNotice(text);

        const int few = 3;
        var alone = state.Mods.Count(r => !before.Contains(r.Mod.Id)) == 1;
        return winners is not [var winner] ? Trf($"其中 {Texts.Count(winners.Count)} 个盖过了别的 Mod，名字见上面的提示。")
            : winner.Covered.Count > few ? Trf($"“{winner.Name}”盖过了 {Texts.Count(winner.Covered.Count)} 个 Mod，名字见上面的提示。")
            : alone ? Trf($"它盖过了{All(winner.Covered)}。") : Trf($"其中“{winner.Name}”盖过了{All(winner.Covered)}。");
    }

    /// <summary>Stays above the list until it is dismissed, also when the same was dismissed before.</summary>
    private void KeepNotice(string text)
    {
        Undismiss($"note|{text}");
        if (!_managerNotices.Contains(text)) _managerNotices.Add(text);
        if (State is { } state) SyncNotices(state);
    }
}
