using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

public sealed record DetailFact(string Label, string Value);

/// <param name="Title">A file name, or a count when a folder holds many files.</param>
/// <param name="Destination">Where it goes, in plain words.</param>
/// <param name="Tip">The technical path, shown on demand.</param>
public sealed record DetailFile(string Title, string SizeText, string Destination, string Tip, bool Installed);

/// <summary>One clash of the selected mod with others, told in words.</summary>
public sealed partial class ConflictViewModel : ObservableObject
{
    /// <summary>More than this many asset paths are of no use to a player and slow the panel down.</summary>
    public const int MaxItems = 200;

    [ObservableProperty] private string _sentence = string.Empty;
    [ObservableProperty] private string _advice = string.Empty;
    [ObservableProperty] private bool _selfWins;
    [ObservableProperty] private bool _decidedByFileName;
    [ObservableProperty] private bool _canMoveBelowWinner;
    [ObservableProperty] private string _moveText = string.Empty;
    [ObservableProperty] private string _itemsHeader = string.Empty;
    [ObservableProperty] private bool _showItems;
    [ObservableProperty] private IReadOnlyList<string> _items = [];
    [ObservableProperty] private string _moreItemsText = string.Empty;
    [ObservableProperty] private bool _hasMoreItems;
    [ObservableProperty] private bool _canShowItems = true;

    internal ConflictViewModel(string key, Func<Guid, Task> moveBelow)
    {
        Key = key;
        MoveBelowWinnerCommand = new AsyncRelayCommand(() => WinnerId is { } id ? moveBelow(id) : Task.CompletedTask, () => CanMoveBelowWinner);
    }

    public string Key { get; }
    public Guid? WinnerId { get; private set; }
    public IAsyncRelayCommand MoveBelowWinnerCommand { get; }

    internal static string KeyOf(ModConflict conflict) =>
        $"{conflict.Kind}|{string.Join('|', conflict.Participants.Select(p => p.ModId?.ToString() ?? p.FilePath).Order(StringComparer.Ordinal))}|{conflict.Participants[^1].ModId?.ToString() ?? conflict.Participants[^1].FilePath}|{ScriptFolder(conflict)}";

    /// <summary>One entry for everything that the same mods share and the same one wins; the report has one for each file, and for each way the files compare.</summary>
    internal static List<(ModConflict Conflict, IReadOnlyDictionary<AssetMatch, List<string>> Items, IReadOnlyList<ConflictParticipant> Alike)> Merged(IEnumerable<ModConflict> conflicts, Guid self) =>
        [.. conflicts.GroupBy(KeyOf).Select(g => (g.First() with { Items = [.. g.SelectMany(c => c.Items).Distinct(StringComparer.OrdinalIgnoreCase)] },
            (IReadOnlyDictionary<AssetMatch, List<string>>)g.GroupBy(c => MatchFor(c, self)).ToDictionary(m => m.Key, m => m.SelectMany(c => c.Items).Distinct(StringComparer.OrdinalIgnoreCase).ToList()),
            (IReadOnlyList<ConflictParticipant>)[.. g.First().Participants.Where(p => p.ModId != self && g.All(c => IsAlike(c, self, p)))]))];

    /// <summary>With three mods the winner can be like this one and the third not.</summary>
    private static bool IsAlike(ModConflict conflict, Guid self, ConflictParticipant other)
    {
        if (conflict.Copies.Count != conflict.Participants.Count) return false;
        var all = conflict.Participants.ToList();
        var mine = all.FindLastIndex(p => p.ModId == self);
        var its = all.FindLastIndex(p => other.ModId is { } mod ? p.ModId == mod : p.ModId is null && p.FilePath == other.FilePath);
        return mine >= 0 && its >= 0 && conflict.Copies[mine] == conflict.Copies[its];
    }

    /// <summary>What a mod loses to the winner, or, when it is the winner, the most that somebody loses to it.</summary>
    private static AssetMatch MatchFor(ModConflict conflict, Guid self)
    {
        if (conflict.Matches.Count != conflict.Participants.Count) return AssetMatch.Different;
        if (conflict.Participants[^1].ModId == self) return conflict.Matches.Min();
        return conflict.Matches[conflict.Participants.Index().Last(p => p.Item.ModId == self).Index];
    }

    /// <summary>Everything in common is the same: nothing to do.</summary>
    [ObservableProperty] private bool _isSame;

    /// <param name="logicMods">A LogicMods pak takes part.</param>
    /// <param name="highestFirst">The list is shown with the winners at the top; "above" and "below" follow it.</param>
    /// <param name="byMatch">The items by how they compare.</param>
    /// <param name="alike">Those that have the same as this mod in everything they share.</param>
    /// <param name="comparing">Not all of it is known yet, so nothing is said about it.</param>
    internal void Update(ModConflict conflict, Guid self, IReadOnlyDictionary<AssetMatch, List<string>> byMatch, IReadOnlyList<ConflictParticipant> alike, bool comparing, bool logicMods = false, bool highestFirst = false)
    {
        int Count(AssetMatch match) => byMatch.TryGetValue(match, out var items) ? items.Count : 0;
        IsSame = Count(AssetMatch.Different) + Count(AssetMatch.Unsure) == 0 && Count(AssetMatch.Same) > 0;
        var isMixed = !IsSame && !comparing && Count(AssetMatch.Unsure) + Count(AssetMatch.Same) > 0;
        var winner = conflict.Participants[^1];
        var selfWins = winner.ModId == self;
        var others = (IsSame && alike.Count > 0 ? alike : conflict.Participants).Where(p => p.ModId != self).Select(p => p.DisplayName).Distinct().ToList();
        var otherNames = Texts.Names(others);
        var winnerName = selfWins ? Tr("这个 Mod") : $" {winner.DisplayName}";
        // Follows from the list as it is on screen, which may not have been applied yet. So it says why, and not "now".
        var outcome = conflict.DecidedByFileName && !logicMods ? Trf($"按 pak 的文件名，生效的是{winnerName}。")
            : conflict.DecidedByFileName || conflict.Participants.Any(p => p.ModId is null) ? Trf($"生效的是{winnerName}。")
            : Trf($"按列表顺序，生效的是{winnerName}。");

        // Paks that are not ours, put into the game by hand most of the time.
        var onlyForeign = IsSame && alike.Count > 0 && alike.All(p => p.ModId is null);
        var isPaks = conflict.Items.All(i => i.EndsWith(".pak", StringComparison.OrdinalIgnoreCase));
        var folder = ScriptFolder(conflict);
        CanShowItems = folder is null;
        Sentence = IsSame
            ? onlyForeign ? Trf($"游戏里手动放了一份内容相同的：{otherNames}。")
                : isPaks ? Trf($"和 {otherNames} 带着同样的 {Texts.Count(conflict.Items.Count)} 个 pak，内容相同。")
                : Trf($"和 {otherNames} 改了同样的 {Texts.Count(conflict.Items.Count)} 个文件，内容相同。")
            : isMixed
            ? Trf($"和 {otherNames} 改了同样的 {Texts.Count(conflict.Items.Count)} 个文件：{Compared(Count)}。{outcome}")
            : folder is not null
            ? Trf($"和 {otherNames} 都带有脚本文件夹“{folder}”，内容一样，两个都能用。")
            : conflict.Kind == ConflictKind.NotTogether
            ? selfWins
                ? Trf($"和 {otherNames} 有同名但内容不同的文件，不能一起用。这个 Mod 的优先级更高，所以 {otherNames} 整个没有装进游戏。")
                : Trf($"和 {otherNames} 有同名但内容不同的文件，不能一起用。{otherNames} 的优先级更高，所以这个 Mod 整个没有装进游戏。")
            : conflict.Kind == ConflictKind.Patch
            ? selfWins
                ? Trf($"这是 {otherNames} 的补丁，换掉了同名的 {Texts.Count(conflict.Items.Count)} 个文件。")
                : Trf($"{otherNames} 是它的补丁，换掉了同名的 {Texts.Count(conflict.Items.Count)} 个文件。")
            : conflict is { Kind: ConflictKind.SameTarget, Items.Count: > 1 }
            ? Trf($"和 {otherNames} 都要替换这 {Texts.Count(conflict.Items.Count)} 个文件：{Texts.Names([.. conflict.Items.Select(Texts.FileName)])}。每个文件游戏里只能留一份。{outcome}")
            : conflict.Kind == ConflictKind.SameTarget
            ? Trf($"和 {otherNames} 都要替换 {Texts.FileName(conflict.Items.Count > 0 ? conflict.Items[0] : Tr("同一个文件"))}，游戏里只能留一个。{outcome}")
            : Trf($"和 {otherNames} 改了同样的 {Texts.Count(conflict.Items.Count)} 个文件。{outcome}");

        var canMove = !IsSame && conflict.Kind != ConflictKind.Patch && !conflict.DecidedByFileName && !selfWins && winner.ModId is not null;
        Advice = IsSame && alike.Any(p => p.ModId is null) ? Tr("不用处理。停用这个 Mod 后，手动放的那份仍会生效。")
            : IsSame || folder is not null ? Tr("不用处理。")
            : conflict.Kind == ConflictKind.Patch
            ? Tr("这是正常的，不用处理。游戏里只有新的文件，停用补丁就换回原来的。")
            : conflict.DecidedByFileName && logicMods
            ? Tr("调整顺序不会改变结果。想用另一个，就停用生效的那个。")
            : conflict.DecidedByFileName
            ? Tr("谁生效由 pak 的文件名决定，调整顺序不会改变结果。想用另一个，就停用生效的那个。")
            : selfWins && others.Count > 0 && conflict.Participants.All(p => p.ModId is null || p.ModId == self)
                ? Trf($"{otherNames} 不是本工具安装的，在这里停用不了。用的是这个 Mod，不用处理。")
            : selfWins
                ? highestFirst ? Tr("列表里靠上的生效，所以用的是这个 Mod。") : Tr("列表里靠下的生效，所以用的是这个 Mod。")
                : winner.ModId is null
                    ? Trf($"{winner.DisplayName} 不是本工具安装的，这里调整顺序管不到它。")
                    : highestFirst
                        ? Trf($"列表里靠上的生效。想用这个 Mod 的，就把它移到 {winner.DisplayName} 的上面。")
                        : Trf($"列表里靠下的生效。想用这个 Mod 的，就把它移到 {winner.DisplayName} 的下面。");

        // A mod that has a patch lost nothing, so its entry is not marked either.
        SelfWins = selfWins || IsSame || conflict.Kind == ConflictKind.Patch;
        DecidedByFileName = conflict.DecidedByFileName;
        WinnerId = canMove ? winner.ModId : null;
        MoveText = !canMove ? string.Empty : highestFirst ? Trf($"移到“{winner.DisplayName}”上面") : Trf($"移到“{winner.DisplayName}”下面");
        CanMoveBelowWinner = canMove;
        MoveBelowWinnerCommand.NotifyCanExecuteChanged();

        ItemsHeader = conflict.Items.Count <= 1
            ? Tr("看看是哪个文件")
            : Trf($"看看是哪 {Texts.Count(conflict.Items.Count)} 个文件");
        // What matters comes first, so it is not among those that are left out.
        var all = isMixed ? [.. byMatch.OrderBy(m => m.Key).SelectMany(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase)] : conflict.Items;
        IReadOnlyList<string> shown = all.Count > MaxItems ? [.. all.Take(MaxItems)] : all;
        if (isMixed)
        {
            var left = shown.ToHashSet(StringComparer.OrdinalIgnoreCase);
            shown = [.. byMatch.OrderBy(m => m.Key).Select(m => (m.Key, Items: m.Value.Where(left.Remove).ToList())).Where(m => m.Items.Count > 0).SelectMany(m => m.Items.Prepend(Heading(m.Key)))];
        }
        if (!Items.SequenceEqual(shown)) Items = shown;
        if (!CanShowItems) ShowItems = false;
        HasMoreItems = conflict.Items.Count > MaxItems;
        MoreItemsText = HasMoreItems ? Trf($"还有 {Texts.Count(conflict.Items.Count - MaxItems)} 个没有列出。") : string.Empty;
    }

    private static string Compared(Func<AssetMatch, int> count)
    {
        var parts = new List<string>();
        if (count(AssetMatch.Different) is > 0 and var different) parts.Add(Trf($"{Texts.Count(different)} 个不同"));
        if (count(AssetMatch.Unsure) is > 0 and var unsure) parts.Add(Trf($"{Texts.Count(unsure)} 个不确定"));
        if (count(AssetMatch.Same) is > 0 and var same) parts.Add(Trf($"{Texts.Count(same)} 个相同"));
        return string.Join(Tr("，"), parts);
    }

    private static string Heading(AssetMatch match) => match switch
    {
        AssetMatch.Same => Tr("【相同】"),
        AssetMatch.Unsure => Tr("【不确定】"),
        _ => Tr("【不同】"),
    };

    /// <summary>Two mods with a script folder of one name are reported once, with the folder instead of a file.</summary>
    private static string? ScriptFolder(ModConflict conflict) =>
        conflict is { Kind: ConflictKind.SameTarget, Items: [var item] } && SafePath.TryNormalize(item + "/x", out var path, out _)
            ? Ue4ssPaths.ModFolder(InstallTarget.Create(TargetRoot.Game, path)) : null;
}

/// <summary>Right-hand panel for exactly one selected mod.</summary>
public sealed partial class DetailViewModel : ObservableObject
{
    /// <summary>Folders with more files than this are shown as one line with a count.</summary>
    private const int MaxFilesPerFolder = 4;

    private readonly Func<Guid, string?, Task<bool>> _saveNotes;
    private readonly Func<Guid, Guid, Task> _moveBelow;
    private readonly Func<Guid, string, IReadOnlyCollection<string>, Action, Task> _choose;
    private readonly Func<Guid, Task<IReadOnlyList<ModDocument>>> _readDocuments;
    private readonly IDictionary<Guid, string> _openDocuments;
    private string _documentFiles = string.Empty;
    private string _savedNotes = string.Empty;
    private Task<bool>? _savingNotes;

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _stateLine = string.Empty;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private IReadOnlyList<DetailFact> _facts = [];
    [ObservableProperty] private IReadOnlyList<DetailFile> _files = [];
    [ObservableProperty] private bool _hasConflicts;
    [ObservableProperty] private string _conflictsHeader = string.Empty;
    /// <summary>Paks of this mod nobody could look into. Without a word about them, no conflicts would mean that there are none.</summary>
    [ObservableProperty] private string _uncheckedText = string.Empty;
    [ObservableProperty] private bool _hasUnchecked;
    [ObservableProperty] private string _notes = string.Empty;
    [ObservableProperty] private string _groupLine = string.Empty;
    [ObservableProperty] private bool _hasGroupLine;
    [ObservableProperty] private IReadOnlyList<string> _tags = [];
    [ObservableProperty] private NexusInfo? _nexus;
    [ObservableProperty] private BlockInfo? _block;
    [ObservableProperty] private bool _hasBlock;
    /// <summary>Why files of this mod were deliberately left out.</summary>
    [ObservableProperty] private string _skippedText = string.Empty;
    [ObservableProperty] private bool _hasSkipped;
    [ObservableProperty] private ScriptInfo? _script;
    [ObservableProperty] private bool _hasScript;
    /// <summary>Whether the UE4SS settings that came with the mod are used. Empty when it has none.</summary>
    [ObservableProperty] private string _ue4ssSettingsText = string.Empty;
    [ObservableProperty] private bool _hasUe4ssSettings;
    [ObservableProperty] private ToolInfo? _ronbank;
    [ObservableProperty] private bool _hasRonbank;
    [ObservableProperty] private ReShadeInfo? _reShade;
    [ObservableProperty] private bool _hasReShade;
    /// <summary>Versions and parts that can be switched without importing the mod again.</summary>
    [ObservableProperty] private IReadOnlyList<ConfigViewModel> _configs = [];
    /// <summary>Voices of which the archive does not say whose they are.</summary>
    [ObservableProperty] private IReadOnlyList<VoiceConfigViewModel> _voices = [];
    [ObservableProperty] private bool _hasConfigs;
    [ObservableProperty] private string _configHint = string.Empty;
    /// <summary>Where the dlls go whose archive does not say it: the answer from before the mod was enabled, to be changed here.</summary>
    [ObservableProperty] private ConfigViewModel? _dllPlace;
    [ObservableProperty] private bool _hasDllPlace;
    [ObservableProperty] private string _dllPlaceLabel = string.Empty;
    [ObservableProperty] private string _dllPlaceNote = string.Empty;
    private readonly Func<Guid, bool, Action, Task> _placeDlls;
    /// <summary>An older version left files out, and only the author's archive brings them.</summary>
    [ObservableProperty] private string _incompleteText = string.Empty;
    [ObservableProperty] private bool _isIncomplete;
    [ObservableProperty] private bool _canFetchAgain;
    /// <summary>What the author wrote, the one to show first at the front.</summary>
    [ObservableProperty] private IReadOnlyList<DocumentViewModel> _documents = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedText), nameof(PlainText), nameof(IsFormatted))]
    private DocumentViewModel? _selectedDocument;
    /// <summary>Markdown as it was written, with its marks.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedText), nameof(PlainText), nameof(IsFormatted))]
    private bool _showDocumentSource;
    public bool IsFormatted => SelectedDocument is { IsMarkdown: true } && !ShowDocumentSource;
    public string FormattedText => IsFormatted ? SelectedDocument!.Text : string.Empty;
    public string PlainText => IsFormatted ? string.Empty : SelectedDocument?.Text ?? string.Empty;
    [ObservableProperty] private bool _hasDocuments;
    [ObservableProperty] private bool _hasSeveralDocuments;
    /// <summary>How many of them the list marks as not or not completely shown; empty when the list is not there or marks none.</summary>
    [ObservableProperty] private string _cutDocumentsText = string.Empty;
    [ObservableProperty] private bool _hasCutDocuments;
    /// <summary>The player wants to see every missing shader.</summary>
    [ObservableProperty] private bool _showAllShaders;

    /// <param name="openDocuments">Per mod the path of the document the player picked, for the next time the mod is selected.</param>
    internal DetailViewModel(Guid modId, Func<Guid, string?, Task<bool>> saveNotes, Func<Guid, Guid, Task> moveBelow,
        Func<Guid, string, IReadOnlyCollection<string>, Action, Task> choose, Func<Guid, Task<IReadOnlyList<ModDocument>>> readDocuments, IDictionary<Guid, string> openDocuments,
        Func<Guid, bool, Action, Task>? placeDlls = null)
    {
        ModId = modId;
        _saveNotes = saveNotes;
        _moveBelow = moveBelow;
        _choose = choose;
        _readDocuments = readDocuments;
        _openDocuments = openDocuments;
        _placeDlls = placeDlls ?? ((_, _, settled) => { settled(); return Task.CompletedTask; });
    }

    public Guid ModId { get; }
    public ObservableCollection<ConflictViewModel> Conflicts { get; } = [];

    public bool NotesDirty => Normalize(Notes) != _savedNotes;

    /// <summary>
    /// Called when the notes box loses focus; writes only when the text really changed. What is typed while a save is
    /// running is saved right after it. False when the last text could not be saved.
    /// </summary>
    public Task<bool> SaveNotesAsync()
    {
        if (_savingNotes is { IsCompleted: false } running) return running;
        return NotesDirty ? _savingNotes = SaveUntilCleanAsync() : Task.FromResult(true);
    }

    private async Task<bool> SaveUntilCleanAsync()
    {
        while (NotesDirty)
        {
            var text = Normalize(Notes);
            if (!await _saveNotes(ModId, text.Length == 0 ? null : text)) return false;
            // A panel that is no longer shown gets no new state to learn this from.
            _savedNotes = text;
        }
        return true;
    }

    internal void Update(ManagerState state, ModRow row, bool enabled, RowStatus status, string? group, bool highestFirst = false)
    {
        var mod = row.Mod;
        Name = mod.Name;
        Summary = $"{Texts.Kinds(mod)} · {Texts.Size(mod.TotalSize)}";
        var skipped = enabled ? state.Preview.Skipped.Where(s => s.ModId == mod.Id).ToList() : [];
        // Without a file that was skipped nothing in the mod can be installed at all.
        var reasons = status == RowStatus.Skipped && skipped.Count == 0 && row.Blocked is { } nothing ? [nothing.Message] : skipped.Select(s => s.Reason).ToList();
        var left = enabled && status != RowStatus.Skipped ? [.. mod.Files.Where(f => f is { Refused.Reason: not RefusalReason.OfATool, Target: null })] : (IReadOnlyList<ModFile>)[];
        // Of a mod that waits for a place the reason stands above, with what to do.
        if (left.Count > 0 && !mod.WaitsForPlace) reasons.AddRange(Refusals.Remarks(mod));
        SkippedText = string.Join('\n', reasons.Distinct());
        HasSkipped = reasons.Count > 0;
        StateLine = status switch
        {
            RowStatus.Skipped => Tr("已启用，但它的文件都没有装进游戏。"),
            RowStatus.Applied when HasSkipped => Trf($"已启用，已经应用到游戏，有 {Texts.Count(skipped.Count + left.Count)} 个文件没有安装。"),
            RowStatus.Unknown => enabled ? Tr("已启用。现在读不到游戏文件夹，不知道有没有应用。") : Tr("未启用。现在读不到游戏文件夹，不知道里面还有没有它的文件。"),
            RowStatus.Applied => Tr("已启用，已经应用到游戏。"),
            RowStatus.Blocked => state.Preview.Steps.Any(s => s.ModId == mod.Id)
                ? Tr("已启用，但现在用不了。游戏里还有它的文件，应用后移出。") : Tr("已启用，但没有装进游戏。"),
            RowStatus.WillEnable => Tr("已启用，还没有写入游戏。应用后生效。"),
            RowStatus.WillDisable => Tr("已停用，文件还在游戏里。应用后移出。"),
            RowStatus.WillUpdate when !enabled => Tr("未启用。游戏里的文件和记录对不上，应用后更新记录。"),
            RowStatus.WillUpdate => Tr("已启用，顺序或文件有变化。应用后更新。"),
            _ => enabled ? Tr("已启用。") : Tr("未启用。"),
        };

        if (enabled && row.Languages is { } languages)
            StateLine = Append(StateLine, languages.Count > 0
                ? Trf($"里面有几种语言的语音，现在用的是{string.Join(Tr("、"), languages.Select(ModLanguage.DisplayName))}，会跟着你启用的语音包自动换。")
                : Tr("里面有几种语言的语音，启用对应的语音包后才会放进游戏。"));

        HasGroupLine = group is not null;
        GroupLine = group is null ? string.Empty : Trf($"分组：{group}");
        if (!Tags.SequenceEqual(mod.Tags)) Tags = mod.Tags;
        Nexus = NexusInfo.Of(mod, state.Updates.GetValueOrDefault(mod.Id));

        Block = status == RowStatus.Blocked && row.Blocked is { } blocked ? BlockInfo.Of(blocked, state.Ue4ss) : null;
        HasBlock = Block is not null;
        IsIncomplete = row.MayBeIncomplete;
        CanFetchAgain = row.MayBeIncomplete && mod.Source.NexusModId is not null;
        IncompleteText = !row.MayBeIncomplete ? string.Empty : CanFetchAgain
            ? Tr("以前的版本给这个 Mod 漏装了文件，它可能没有效果。请重新下载一次，把压缩包拖进来，选“更新现有的 Mod”。以后压缩包里的文件都会留在 Mod 库里，不用再下载。")
            : Tr("以前的版本给这个 Mod 漏装了文件，它可能没有效果。请把它的压缩包再拖进来一次，选“更新现有的 Mod”。以后压缩包里的文件都会留在 Mod 库里，不用再找。");
        Script = ScriptInfo.Of(mod, state);
        HasScript = Script is not null;
        Ue4ssSettingsText = ScriptInfo.SettingsOf(row);
        HasUe4ssSettings = Ue4ssSettingsText.Length > 0;
        Ronbank = RonbankInfo.Of(mod, state, enabled);
        HasRonbank = Ronbank is not null;
        ReShade = ReShadeInfo.Of(row, state, enabled, highestFirst);
        HasReShade = ReShade is not null;

        // The same boxes stay as long as the questions are the same, so that an open list does not close.
        if (Configs.Count == mod.Choices.Count && Configs.Zip(mod.Choices).All(c => c.First.IsFor(c.Second)))
            foreach (var (config, choice) in Configs.Zip(mod.Choices)) config.Update(choice);
        else Configs = mod.Choices.Select(c => new ConfigViewModel(c, (id, picked, settled) => _choose(ModId, id, picked, settled),
            o => Refusals.Remark(mod.Files.Where(f => (f.BesideRefused is not null || f.LooksOriginal) && o.Files.Contains(f.LibraryPath, StringComparer.OrdinalIgnoreCase)).Select(f => (f.BesideRefused, f.LooksOriginal))))).ToList();
        if (Voices.Count == mod.Voices.Count && Voices.Zip(mod.Voices).All(v => v.First.IsFor(v.Second)))
            foreach (var (voice, now) in Voices.Zip(mod.Voices)) voice.Update(now, VoiceGroups.IsAsked(mod, now));
        else Voices = mod.Voices.Select(v => new VoiceConfigViewModel(v, VoiceGroups.IsAsked(mod, v), (id, picked, settled) => _choose(ModId, id, picked, settled))).ToList();
        HasConfigs = Configs.Count + Voices.Count > 0;
        ConfigHint = !HasConfigs ? string.Empty : Trf($"只改方案“{state.ActiveProfile.Name}”，其他方案不变。{(enabled ? Tr("应用后生效。") : Tr("启用并应用后生效。"))}");

        var place = PlaceChoice(mod);
        if (place is null) DllPlace = null;
        else if (DllPlace?.IsFor(place) == true) DllPlace.Update(place);
        else DllPlace = new ConfigViewModel(place, (_, picked, settled) => _placeDlls(ModId, picked.Contains(PlaceId), settled));
        HasDllPlace = DllPlace is not null;
        (DllPlaceLabel, DllPlaceNote) = mod.PlacesFilesOfTheGame
            ? (Tr("和游戏程序一起打包的文件"), Tr("作者可能把整个游戏文件夹打包了，分不清哪些是 Mod 需要的。这里的选择对所有方案都一样，应用后生效。"))
            : (Tr("没有写明位置的 dll"), Tr("压缩包里没有写明它放在哪个文件夹。选了位置，整个 Mod 才会装；改成不放，就停用整个 Mod，下次启用时再问。位置对所有方案都一样，应用后生效。"));

        var facts = BuildFacts(mod);
        if (!Facts.SequenceEqual(facts)) Facts = facts;
        var files = BuildFiles(mod, LayoutInUse(state.Ue4ss));
        if (!Files.SequenceEqual(files)) Files = files;

        // A draft the player is still typing must survive a state refresh, so the box is only
        // touched when the stored notes really changed and nothing was typed over them.
        var saved = Normalize(mod.Notes);
        if (saved != _savedNotes)
        {
            if (!NotesDirty) Notes = saved;
            _savedNotes = saved;
        }

        UpdateConflicts(state, mod.Id, highestFirst);
        var unread = UnreadPak.About(state, mod.Id);
        HasUnchecked = unread.Count > 0;
        UncheckedText = unread.Count == 0 ? string.Empty : Tr("有没有冲突没能全部查出来：") + "\n" + string.Join('\n', unread);
        UpdateDocuments(mod);
    }

    private const string PlaceId = "place";

    private static ModChoice? PlaceChoice(ModPackage mod) => !mod.CanPlaceDlls ? null
        : new ModChoice("dlls", string.Join(Tr("、"), mod.Files.Where(f => f is { AskedPlace: not null, Refused: not null }).Select(f => Texts.FileName(f.LibraryPath)).Distinct(StringComparer.OrdinalIgnoreCase)), Contracts.SelectionMode.ExactlyOne,
            [new ModOption(PlaceId, mod.PlacesFilesOfTheGame ? Tr("装这些文件") : Tr("放到游戏程序旁边（Win64）"), [], mod.HasPlacedDlls), new ModOption("leave", mod.PlacesFilesOfTheGame ? Tr("只装其余的") : Tr("不放，整个 Mod 都不装"), [], !mod.HasPlacedDlls)]);

    /// <summary>Reads them once, and again after the mod was updated.</summary>
    private async void UpdateDocuments(ModPackage mod)
    {
        IReadOnlyList<ModFile> wanted = [.. ModDocuments.Of(mod), .. ModDocuments.BeyondLimits(mod).Select(f => f.File)];
        var files = wanted.Count == 0 ? string.Empty : $"{mod.ImportedAt.Ticks}|{mod.Source.Sha256}|{string.Join('|', wanted.Select(f => $"{f.LibraryPath}:{f.Size}"))}";
        if (files == _documentFiles) return;
        _documentFiles = files;
        IReadOnlyList<ModDocument> found = [];
        if (wanted.Count > 0)
        {
            // Nothing to tell the player: a mod without documents is an ordinary thing.
            try { found = await _readDocuments(ModId); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            if (files != _documentFiles) return;
        }
        var shown = DocumentViewModel.Of(found);
        SelectedDocument = null;
        Documents = shown;
        HasSeveralDocuments = shown.Count > 1;
        HasCutDocuments = HasSeveralDocuments && shown.Any(d => d.IsCut);
        CutDocumentsText = HasCutDocuments ? Trf($"有 {Texts.Count(shown.Count(d => d.IsCut))} 份没有显示或没有显示完，列表里有标明。选中它，就能用记事本打开。") : string.Empty;
        _selectingFirst = true;
        SelectedDocument = shown.FirstOrDefault(d => _openDocuments.TryGetValue(ModId, out var path) && path == d.Path) ?? shown.FirstOrDefault();
        _selectingFirst = false;
        HasDocuments = shown.Count > 0;
    }

    private bool _selectingFirst;

    partial void OnSelectedDocumentChanged(DocumentViewModel? value)
    {
        if (!_selectingFirst && value is not null) _openDocuments[ModId] = value.Path;
    }

    private void UpdateConflicts(ManagerState state, Guid self, bool highestFirst)
    {
        var wanted = ConflictViewModel.Merged(state.Conflicts.Conflicts.Where(c => c.Participants.Count > 1 && c.Participants.Any(p => p.ModId == self)), self);
        var existing = Conflicts.ToDictionary(c => c.Key);
        var target = new List<ConflictViewModel>(wanted.Count);
        foreach (var (conflict, byMatch, alike) in wanted)
        {
            var key = ConflictViewModel.KeyOf(conflict);
            if (!existing.TryGetValue(key, out var vm)) existing[key] = vm = new ConflictViewModel(key, winner => _moveBelow(self, winner));
            vm.Update(conflict, self, byMatch, alike, state.Conflicts.Comparing, highestFirst: highestFirst, logicMods: conflict.Participants.Any(p => p.FilePath.Replace('\\', '/').Contains("/LogicMods/", StringComparison.OrdinalIgnoreCase)
                || state.Mods.Any(m => m.Mod.Id == p.ModId && m.Mod.InstallFiles.Any(f => f.Kind == FileKind.LogicModPak))));
            if (!target.Contains(vm)) target.Add(vm);
        }
        target = [.. target.OrderBy(c => c.IsSame)];
        ListSync.Apply(Conflicts, target);
        HasConflicts = target.Count > 0;
        // What is the same is no conflict.
        var real = target.Count(c => !c.IsSame);
        ConflictsHeader = target.Count == 0 ? string.Empty : real == 0 ? Tr("内容相同") : wanted.Where(c => !c.Conflict.IsSame).All(c => c.Conflict.Kind == ConflictKind.Patch) ? Tr("补丁") : Trf($"冲突（{real}）");
    }

    internal static IReadOnlyList<DetailFact> BuildFacts(ModPackage mod)
    {
        var facts = new List<DetailFact>();
        var version = mod.Version ?? mod.Source.NexusVersion;
        if (!string.IsNullOrWhiteSpace(version)) facts.Add(new DetailFact(Tr("版本"), version));
        if (!string.IsNullOrWhiteSpace(mod.Source.OriginalFileName)) facts.Add(new DetailFact(Tr("来源文件"), mod.Source.OriginalFileName));
        facts.Add(new DetailFact(Tr("导入时间"), mod.ImportedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
        return facts;
    }

    /// <summary>Where script files really go: the UE4SS in the game decides, then ours.</summary>
    internal static Ue4ssLayout LayoutInUse(Ue4ssStatus status) => status.Game.Layout
        ?? (status.Loader?.Files.Any(f => f.Target?.RelativePath.Equals(Ue4ssPaths.Root(Ue4ssLayout.Old) + "/UE4SS.dll", StringComparison.OrdinalIgnoreCase) == true) == true ? Ue4ssLayout.Old : Ue4ssLayout.New);

    internal static IReadOnlyList<DetailFile> BuildFiles(ModPackage mod, Ue4ssLayout layout = Ue4ssLayout.New)
    {
        var result = new List<DetailFile>();
        // A script folder is one thing, however many files it has.
        foreach (var folder in mod.InstallFiles.Where(f => f.Kind == FileKind.Ue4ssMod).GroupBy(f => Ue4ssPaths.ModFolder(f.Target!) ?? "shared", StringComparer.OrdinalIgnoreCase))
        {
            var files = folder.ToList();
            var place = InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(layout)}/{folder.Key}/x");
            var destination = Trf($@"放进 {Texts.Folder(place)[(GameFolders.Binaries.LastIndexOf('/') + 1)..]}。你改过的设置会保留");
            if (files.Any(f => f.Generated)) destination += Trf($"。其中 {string.Join(Tr("、"), files.Where(f => f.Generated).Select(f => Texts.FileName(f.Target!.RelativePath)))} 是本程序补的空文件，压缩包里没有；有了它，UE4SS 才会启动这个脚本");
            result.Add(new DetailFile(Trf($"{folder.Key}（{Texts.Count(files.Count)} 个脚本文件）"), Texts.Size(files.Sum(f => f.Size)), destination,
                NameList(files.Select(f => Texts.FullPath(Ue4ssPaths.ToLayout(f.Target!, layout)))), true));
        }
        foreach (var group in mod.InstallFiles.Where(f => f.Kind is not (FileKind.Ue4ssMod or FileKind.ReShadeShader)).GroupBy(f => (f.Kind, Folder: Texts.Folder(f.Target!), ByRonbank: f.Kind == FileKind.FmodBank && RonbankPaths.NeedsLoader(f.Target!))))
        {
            var files = group.ToList();
            var destination = group.Key.Kind switch
            {
                FileKind.FmodBank when group.Key.ByRonbank => Trf($@"放进 {group.Key.Folder}，是新增的声音，由 ronbank 加载"),
                FileKind.FmodBank or FileKind.Movie => Trf($@"放进 {group.Key.Folder}。同名的游戏原文件会先备份，停用后还原"),
                FileKind.GameConfig => Trf($@"放进 {group.Key.Folder}。同名的游戏原文件会先备份，停用后还原；你在游戏里改过的会保留"),
                FileKind.LogicModPak => Trf($@"放进 {group.Key.Folder}，由 UE4SS 加载"),
                FileKind.WorldGenSave => Trf($@"放进 {group.Key.Folder}。这是地图缓存，不是你的游戏进度；要和地图版本一致"),
                FileKind.VoiceOver => Trf($@"放进 {group.Key.Folder}，是新增的文件。语音包里缺的台词会没有声音，不会改放原版"),
                FileKind.ReShadePreset => Trf($@"放进 {group.Key.Folder}。你在游戏里调过的参数会保留"),
                FileKind.GameDll => Trf($@"放进 {group.Key.Folder}，游戏启动时会加载。你改过的设置会保留"),
                _ => Trf($@"放进 {group.Key.Folder}，是新增的文件"),
            };
            var orderNote = group.Key.Kind == FileKind.Pak ? Tr("\n应用时会放在 ~mods 里按顺序编号的子文件夹中。") : string.Empty;
            if (files.Count <= MaxFilesPerFolder)
            {
                foreach (var file in files)
                    result.Add(new DetailFile(Texts.FileName(file.Target!.RelativePath), Texts.Size(file.Size), destination, Texts.FullPath(file.Target) + orderNote, true));
            }
            else
            {
                result.Add(new DetailFile(
                    Trf($"{Texts.Count(files.Count)} 个{Texts.Kind(group.Key.Kind)}文件"),
                    Texts.Size(files.Sum(f => f.Size)),
                    destination,
                    NameList(files.Select(f => Texts.FullPath(f.Target!))) + orderNote,
                    true));
            }
        }
        // Shaders are one thing too: hundreds of files in dozens of folders.
        if (mod.InstallFiles.Where(f => f.Kind == FileKind.ReShadeShader).ToList() is { Count: > 0 } shaders)
        {
            result.Add(new DetailFile(Trf($"{Texts.Count(shaders.Count)} 个着色器和贴图文件"), Texts.Size(shaders.Sum(f => f.Size)),
                Trf($@"放进 {ReShadePaths.ShaderRoot.Replace('/', '\\')}，由 ReShade 读取"), NameList(shaders.Select(f => Texts.FullPath(f.Target!))), true));
        }

        // An older version threw these away on import; only the archive still has them.
        var lost = mod.Files.Where(f => f.Kind is FileKind.Ue4ssMod or FileKind.LogicModPak && f.Target is null).ToList();
        if (lost.Count > 0)
            result.Add(new DetailFile(Trf($"{Texts.Count(lost.Count)} 个脚本文件不在 Mod 库里"), string.Empty, Tr("导入时的版本还不支持脚本，重新导入后才能用"), NameList(lost.Select(f => f.LibraryPath)), false));

        // Its settings have a line of their own, see Ue4ssSettingsText.
        var bundled = mod.Files.Where(f => f is { Kind: FileKind.Ue4ssCore, SettingsFor: null }).ToList();
        var changed = bundled.Where(f => f.BundledScript is not null).ToList();
        if (bundled.Except(changed).ToList() is { Count: > 0 } core)
            result.Add(new DetailFile(Tr("自带的 UE4SS"), Texts.Size(core.Sum(f => f.Size)), Tr("不算 Mod 的一部分，不会覆盖你在用的 UE4SS"), NameList(core.Select(f => f.LibraryPath)), false));
        if (BundledScripts.Describe(changed.Select(f => (f.LibraryPath, f.BundledScript))) is { } why)
            result.Add(new DetailFile(Trf($"{Texts.Count(changed.Count)} 个 UE4SS 自带的脚本没有安装"), Texts.Size(changed.Sum(f => f.Size)), why, NameList(changed.Select(f => f.LibraryPath)), false));

        foreach (var (kind, title) in new[] { (FileKind.BankLoader, Tr("自带的 ronbank")), (FileKind.ReShadeCore, Tr("自带的 ReShade")) })
        {
            var tool = mod.Files.Where(f => f.Kind == kind).ToList();
            if (tool.Count > 0)
                result.Add(new DetailFile(title, Texts.Size(tool.Sum(f => f.Size)), Tr("不算 Mod 的一部分，不使用这一份"), NameList(tool.Select(f => f.LibraryPath)), false));
            bundled.AddRange(tool);
        }

        // Documents have a place of their own in the panel.
        var skipped = mod.Files.Except(lost).Except(bundled).Except(ModDocuments.Of(mod)).Where(f => f.Selected && (f.Target is null || !f.Kind.CanDeploy())).ToList();
        if (skipped.Count > 0)
        {
            var kinds = string.Join(Tr("、"), skipped.Select(f => Texts.Kind(f.Kind)).Distinct());
            result.Add(new DetailFile(Trf($"{Texts.Count(skipped.Count)} 个文件不会安装"), Texts.Size(skipped.Sum(f => f.Size)), Trf($"{kinds}：这一版不安装这类文件"), NameList(skipped.Select(f => f.LibraryPath)), false));
        }

        var open = VoiceGroups.Waiting(mod).SelectMany(v => v.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var voices = mod.Files.Where(f => open.Contains(f.LibraryPath)).ToList();
        if (voices.Count > 0)
            result.Add(new DetailFile(Trf($"{Texts.Count(voices.Count)} 个语音文件没有选角色"), Texts.Size(voices.Sum(f => f.Size)), Tr("存在 Mod 库里，在“配置”里选了角色才会放进游戏"), NameList(voices.Select(f => f.LibraryPath)), false));

        var kept = mod.Files.Where(f => f is { Selected: false, Kept: true } && !open.Contains(f.LibraryPath)).ToList();
        if (kept.Count > 0)
            result.Add(new DetailFile(Trf($"{Texts.Count(kept.Count)} 个文件属于没有用的配置"), Texts.Size(kept.Sum(f => f.Size)), Tr("存在 Mod 库里，不会放进游戏"), NameList(kept.Select(f => f.LibraryPath)), false));

        // Nobody left these out on import, and no other answer would install them.
        var programs = mod.HasGameDll ? mod.Files.Where(f => f is { Kind: FileKind.Executable, Selected: false, Target: null } && GameDllPaths.IsProgram(f.LibraryPath)).ToList() : [];
        if (programs.Count > 0)
            result.Add(new DetailFile(Trf($"{Texts.Count(programs.Count)} 个程序文件不会安装"), Texts.Size(programs.Sum(f => f.Size)), Tr(".exe、.bat 一类的程序只存在 Mod 库里，不放进游戏，也不会运行"), NameList(programs.Select(f => f.LibraryPath)), false));

        var unplaced = mod.WaitsForPlace ? mod.Files.Where(f => f.AskedPlace is not null).ToList() : [];
        if (unplaced.Count > 0)
            result.Add(new DetailFile(Trf($"{Texts.Count(unplaced.Count)} 个文件还没有选放哪里"), Texts.Size(unplaced.Sum(f => f.Size)), Tr("压缩包里没有写明。启用时会问你，不选就整个 Mod 都不装"), NameList(unplaced.Select(f => f.LibraryPath)), false));

        var ofTools = mod.Files.Where(f => f is { Refused.Reason: RefusalReason.OfATool }).ToList();
        if (ofTools.Count > 0)
            result.Add(new DetailFile(Trf($"{Texts.Count(ofTools.Count)} 个文件是附带的工具自己用的"), Texts.Size(ofTools.Sum(f => f.Size)), Tr("旁边有 exe，所以不当作给游戏用的 dll。只存在 Mod 库里"), NameList(ofTools.Select(f => f.LibraryPath)), false));

        var refused = mod.Files.Except(bundled).Except(unplaced).Except(ofTools).Where(f => f is { Refused: not null, Target: null }).ToList();
        if (refused.Count > 0)
            result.Add(new DetailFile(Trf($"{Texts.Count(refused.Count)} 个文件不能安装"), Texts.Size(refused.Sum(f => f.Size)),
                string.Join(Tr("；"), new[] { Refusals.Why(refused.Select(f => (f.LibraryPath, f.Refused)), false), Refusals.Why(refused.Select(f => (f.LibraryPath, f.Refused)), true) }.Where(w => w.Length > 0)),
                NameList(refused.Select(f => f.LibraryPath)), false));

        var unselected = mod.Files.Except(lost).Except(bundled).Except(programs).Except(unplaced).Except(ofTools).Except(refused).Where(f => !f.InLibrary).ToList();
        if (unselected.Count > 0 && !mod.InstallFiles.Any() && lost.Count == 0)
            result.Add(new DetailFile(Trf($"{Texts.Count(unselected.Count)} 个文件不会安装"), Texts.Size(unselected.Sum(f => f.Size)), Tr("里面没有能装进游戏的文件，只存在 Mod 库里"), NameList(unselected.Select(f => f.LibraryPath)), false));
        else if (unselected.Count > 0)
            result.Add(new DetailFile(Trf($"{Texts.Count(unselected.Count)} 个文件没有选用"), Texts.Size(unselected.Sum(f => f.Size)), Tr("导入时没有选这些文件"), NameList(unselected.Select(f => f.LibraryPath)), false));

        return result;
    }

    private static string NameList(IEnumerable<string> names)
    {
        const int max = 12;
        var all = names.ToList();
        var text = string.Join('\n', all.Take(max));
        return all.Count > max ? Trf($"{text}\n……共 {Texts.Count(all.Count)} 个") : text;
    }

    private static string Normalize(string? notes) => (notes ?? string.Empty).Trim();
}
