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
        $"{conflict.Kind}|{string.Join('|', conflict.Participants.Select(p => p.ModId?.ToString() ?? p.FilePath).Order(StringComparer.Ordinal))}";

    /// <param name="logicMods">A LogicMods pak takes part.</param>
    /// <param name="highestFirst">The list is shown with the winners at the top; "above" and "below" follow it.</param>
    internal void Update(ModConflict conflict, Guid self, bool logicMods = false, bool highestFirst = false)
    {
        var winner = conflict.Participants[^1];
        var selfWins = winner.ModId == self;
        var others = conflict.Participants.Where(p => p.ModId != self).Select(p => p.DisplayName).Distinct().ToList();
        var otherNames = Texts.Names(others);
        var winnerName = selfWins ? Tr("这个 mod") : $" {winner.DisplayName}";

        var folder = ScriptFolder(conflict);
        CanShowItems = folder is null;
        Sentence = folder is not null
            ? Trf($"和 {otherNames} 都带有脚本文件夹“{folder}”，只能用一个，现在用的是{winnerName} 的。")
            : conflict.Kind == ConflictKind.Patch
            ? selfWins
                ? Trf($"这是 {otherNames} 的补丁，换掉了同名的 {Texts.Count(conflict.Items.Count)} 个文件。")
                : Trf($"{otherNames} 是它的补丁，换掉了同名的 {Texts.Count(conflict.Items.Count)} 个文件。")
            : conflict.Kind == ConflictKind.SameTarget
            ? Trf($"和 {otherNames} 都要替换 {Texts.FileName(conflict.Items.Count > 0 ? conflict.Items[0] : Tr("同一个文件"))}，游戏里只能留一个，现在生效的是{winnerName}。")
            : Trf($"和 {otherNames} 改了同样的 {Texts.Count(conflict.Items.Count)} 个文件，现在生效的是{winnerName}。");

        var canMove = conflict.Kind != ConflictKind.Patch && !conflict.DecidedByFileName && !selfWins && winner.ModId is not null;
        Advice = conflict.Kind == ConflictKind.Patch
            ? Tr("这是正常的，不用处理。游戏里只有新的文件，停用补丁就换回原来的。")
            : conflict.DecidedByFileName && logicMods
            ? Tr("调整顺序不会改变结果。想用另一个，就停用现在生效的那个。")
            : conflict.DecidedByFileName
            ? Tr("谁生效由 pak 的文件名决定，调整顺序不会改变结果。想用另一个，就停用现在生效的那个。")
            : selfWins && others.Count > 0 && conflict.Participants.All(p => p.ModId is null || p.ModId == self)
                ? Trf($"{otherNames} 不是本工具安装的，在这里停用不了。现在用的是这个 mod，不用处理。")
            : selfWins
                ? highestFirst ? Tr("列表里靠上的生效，所以现在用的是这个 mod。") : Tr("列表里靠下的生效，所以现在用的是这个 mod。")
                : winner.ModId is null
                    ? Trf($"{winner.DisplayName} 不是本工具安装的，这里调整顺序管不到它。")
                    : highestFirst
                        ? Trf($"列表里靠上的生效。想用这个 mod 的，就把它移到 {winner.DisplayName} 的上面。")
                        : Trf($"列表里靠下的生效。想用这个 mod 的，就把它移到 {winner.DisplayName} 的下面。");

        // A mod that has a patch lost nothing, so its entry is not marked either.
        SelfWins = selfWins || conflict.Kind == ConflictKind.Patch;
        DecidedByFileName = conflict.DecidedByFileName;
        WinnerId = canMove ? winner.ModId : null;
        MoveText = !canMove ? string.Empty : highestFirst ? Trf($"移到“{winner.DisplayName}”上面") : Trf($"移到“{winner.DisplayName}”下面");
        CanMoveBelowWinner = canMove;
        MoveBelowWinnerCommand.NotifyCanExecuteChanged();

        ItemsHeader = conflict.Kind == ConflictKind.SameTarget || conflict.Items.Count == 1
            ? Tr("看看是哪个文件")
            : Trf($"看看是哪 {Texts.Count(conflict.Items.Count)} 个文件");
        var shown = conflict.Items.Count > MaxItems ? conflict.Items.Take(MaxItems).ToList() : conflict.Items;
        if (!Items.SequenceEqual(shown)) Items = shown;
        if (!CanShowItems) ShowItems = false;
        HasMoreItems = conflict.Items.Count > MaxItems;
        MoreItemsText = HasMoreItems ? Trf($"还有 {Texts.Count(conflict.Items.Count - MaxItems)} 个没有列出。") : string.Empty;
    }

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
    private string _savedNotes = string.Empty;
    private Task<bool>? _savingNotes;

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _stateLine = string.Empty;
    [ObservableProperty] private string _summary = string.Empty;
    [ObservableProperty] private IReadOnlyList<DetailFact> _facts = [];
    [ObservableProperty] private IReadOnlyList<DetailFile> _files = [];
    [ObservableProperty] private bool _hasConflicts;
    [ObservableProperty] private string _conflictsHeader = string.Empty;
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
    [ObservableProperty] private ToolInfo? _ronbank;
    [ObservableProperty] private bool _hasRonbank;
    [ObservableProperty] private ReShadeInfo? _reShade;
    [ObservableProperty] private bool _hasReShade;
    /// <summary>Versions and parts that can be switched without importing the mod again.</summary>
    [ObservableProperty] private IReadOnlyList<ConfigViewModel> _configs = [];
    [ObservableProperty] private bool _hasConfigs;
    [ObservableProperty] private string _configHint = string.Empty;
    /// <summary>The player wants to see every missing shader.</summary>
    [ObservableProperty] private bool _showAllShaders;

    internal DetailViewModel(Guid modId, Func<Guid, string?, Task<bool>> saveNotes, Func<Guid, Guid, Task> moveBelow,
        Func<Guid, string, IReadOnlyCollection<string>, Action, Task> choose)
    {
        ModId = modId;
        _saveNotes = saveNotes;
        _moveBelow = moveBelow;
        _choose = choose;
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
        SkippedText = string.Join('\n', skipped.Select(s => s.Reason).Distinct());
        HasSkipped = skipped.Count > 0;
        StateLine = status switch
        {
            RowStatus.Skipped => Tr("已启用，但它的文件都没有装进游戏。"),
            RowStatus.Applied when HasSkipped => Trf($"已启用，已经应用到游戏，有 {Texts.Count(skipped.Count)} 个文件没有安装。"),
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
        Script = ScriptInfo.Of(mod, state);
        HasScript = Script is not null;
        Ronbank = RonbankInfo.Of(mod, state, enabled);
        HasRonbank = Ronbank is not null;
        ReShade = ReShadeInfo.Of(row, state, enabled, highestFirst);
        HasReShade = ReShade is not null;

        // The same boxes stay as long as the questions are the same, so that an open list does not close.
        if (Configs.Count == mod.Choices.Count && Configs.Zip(mod.Choices).All(c => c.First.IsFor(c.Second)))
            foreach (var (config, choice) in Configs.Zip(mod.Choices)) config.Update(choice);
        else Configs = mod.Choices.Select(c => new ConfigViewModel(c, (id, picked, settled) => _choose(ModId, id, picked, settled))).ToList();
        HasConfigs = Configs.Count > 0;
        ConfigHint = !HasConfigs ? string.Empty : Trf($"只改方案“{state.ActiveProfile.Name}”，其他方案不变。{(enabled ? Tr("应用后生效。") : Tr("启用并应用后生效。"))}");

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
    }

    private void UpdateConflicts(ManagerState state, Guid self, bool highestFirst)
    {
        var wanted = state.Conflicts.Conflicts.Where(c => c.Participants.Count > 1 && c.Participants.Any(p => p.ModId == self)).ToList();
        var existing = Conflicts.ToDictionary(c => c.Key);
        var target = new List<ConflictViewModel>(wanted.Count);
        foreach (var conflict in wanted)
        {
            var key = ConflictViewModel.KeyOf(conflict);
            if (!existing.TryGetValue(key, out var vm)) existing[key] = vm = new ConflictViewModel(key, winner => _moveBelow(self, winner));
            vm.Update(conflict, self, highestFirst: highestFirst, logicMods: conflict.Participants.Any(p => p.FilePath.Replace('\\', '/').Contains("/LogicMods/", StringComparison.OrdinalIgnoreCase)
                || state.Mods.Any(m => m.Mod.Id == p.ModId && m.Mod.InstallFiles.Any(f => f.Kind == FileKind.LogicModPak))));
            if (!target.Contains(vm)) target.Add(vm);
        }
        ListSync.Apply(Conflicts, target);
        HasConflicts = target.Count > 0;
        ConflictsHeader = target.Count == 0 ? string.Empty : wanted.All(c => c.Kind == ConflictKind.Patch) ? Tr("补丁") : Trf($"冲突（{target.Count}）");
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
            result.Add(new DetailFile(Trf($"{folder.Key}（{Texts.Count(files.Count)} 个脚本文件）"), Texts.Size(files.Sum(f => f.Size)),
                Trf($@"放进 {Texts.Folder(place)[(GameFolders.Binaries.LastIndexOf('/') + 1)..]}。你改过的设置会保留"),
                NameList(files.Select(f => Texts.FullPath(Ue4ssPaths.ToLayout(f.Target!, layout)))), true));
        }
        foreach (var group in mod.InstallFiles.Where(f => f.Kind is not (FileKind.Ue4ssMod or FileKind.ReShadeShader)).GroupBy(f => (f.Kind, Folder: Texts.Folder(f.Target!), ByRonbank: f.Kind == FileKind.FmodBank && RonbankPaths.NeedsLoader(f.Target!))))
        {
            var files = group.ToList();
            var destination = group.Key.Kind switch
            {
                FileKind.FmodBank when group.Key.ByRonbank => Trf($@"放进 {group.Key.Folder}，是新增的声音，由 ronbank 加载"),
                FileKind.FmodBank or FileKind.Movie => Trf($@"放进 {group.Key.Folder}。同名的游戏原文件会先备份，停用后还原"),
                FileKind.LogicModPak => Trf($@"放进 {group.Key.Folder}，由 UE4SS 加载"),
                FileKind.WorldGenSave => Trf($@"放进 {group.Key.Folder}。这是地图缓存，不是你的游戏进度；要和地图版本一致"),
                FileKind.VoiceOver => Trf($@"放进 {group.Key.Folder}，是新增的文件。语音包里缺的台词会没有声音，不会改放原版"),
                FileKind.ReShadePreset => Trf($@"放进 {group.Key.Folder}。你在游戏里调过的参数会保留"),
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
            result.Add(new DetailFile(Trf($"{Texts.Count(lost.Count)} 个脚本文件不在 mod 库里"), string.Empty, Tr("导入时的版本还不支持脚本，重新导入后才能用"), NameList(lost.Select(f => f.LibraryPath)), false));

        var bundled = mod.Files.Where(f => f.Kind == FileKind.Ue4ssCore).ToList();
        if (bundled.Count > 0)
            result.Add(new DetailFile(Tr("自带的 UE4SS"), Texts.Size(bundled.Sum(f => f.Size)), Tr("不算 mod 的一部分，不会覆盖你在用的 UE4SS"), NameList(bundled.Select(f => f.LibraryPath)), false));

        foreach (var (kind, title) in new[] { (FileKind.BankLoader, Tr("自带的 ronbank")), (FileKind.ReShadeCore, Tr("自带的 ReShade")) })
        {
            var tool = mod.Files.Where(f => f.Kind == kind).ToList();
            if (tool.Count > 0)
                result.Add(new DetailFile(title, Texts.Size(tool.Sum(f => f.Size)), Tr("不算 mod 的一部分，不使用这一份"), NameList(tool.Select(f => f.LibraryPath)), false));
            bundled.AddRange(tool);
        }

        var skipped = mod.Files.Except(lost).Except(bundled).Where(f => f.Selected && (f.Target is null || !f.Kind.CanDeploy())).ToList();
        if (skipped.Count > 0)
        {
            var kinds = string.Join(Tr("、"), skipped.Select(f => Texts.Kind(f.Kind)).Distinct());
            result.Add(new DetailFile(Trf($"{Texts.Count(skipped.Count)} 个文件不会安装"), Texts.Size(skipped.Sum(f => f.Size)), Trf($"{kinds}：这一版不安装这类文件"), NameList(skipped.Select(f => f.LibraryPath)), false));
        }

        var kept = mod.Files.Where(f => f is { Selected: false, Kept: true }).ToList();
        if (kept.Count > 0)
            result.Add(new DetailFile(Trf($"{Texts.Count(kept.Count)} 个文件属于没有用的配置"), Texts.Size(kept.Sum(f => f.Size)), Tr("存在 mod 库里，不会放进游戏"), NameList(kept.Select(f => f.LibraryPath)), false));

        var unselected = mod.Files.Except(lost).Except(bundled).Where(f => !f.InLibrary).ToList();
        if (unselected.Count > 0)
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
