using CommunityToolkit.Mvvm.ComponentModel;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

/// <summary>A few words in the list about something a mod still needs, and the whole story when the mouse is over them.</summary>
public sealed record RowHint(string Text, string Tip);

/// <summary>How a row relates to what is in the game folder right now.</summary>
public enum RowStatus
{
    /// <summary>Not enabled and not in the game.</summary>
    Off,
    /// <summary>Enabled and in the game.</summary>
    Applied,
    /// <summary>Enabled, not in the game yet.</summary>
    WillEnable,
    /// <summary>Not enabled, still in the game.</summary>
    WillDisable,
    /// <summary>Enabled and in the game, but its order or files changed.</summary>
    WillUpdate,
    /// <summary>Enabled, but a part is missing, so none of it is in the game.</summary>
    Blocked,
    /// <summary>Enabled and nothing to apply, but all of its files were deliberately left out.</summary>
    Skipped,
    /// <summary>The game folder cannot be read, so nothing is said about what is in it.</summary>
    Unknown,
}

public enum RowConflict { None, Wins, Loses }

/// <summary>One line of the mod list. The instance lives as long as the mod does, so selection and scroll position survive a new state.</summary>
public sealed partial class ModRowViewModel : ObservableObject
{
    private readonly Action<ModRowViewModel, bool> _requestEnabled;
    private bool _isEnabled;
    private string _skipped = string.Empty;

    [ObservableProperty] private string _name = string.Empty;
    /// <summary>The whole name, and the tags, for which the list has no room.</summary>
    [ObservableProperty] private string _nameTip = string.Empty;
    [ObservableProperty] private string _kindsText = string.Empty;
    [ObservableProperty] private string _sizeText = string.Empty;
    [ObservableProperty] private RowStatus _status;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _statusTip = string.Empty;
    [ObservableProperty] private bool _isPending;
    [ObservableProperty] private bool _isApplied;
    [ObservableProperty] private bool _willEnable;
    [ObservableProperty] private bool _willDisable;
    [ObservableProperty] private bool _willUpdate;
    [ObservableProperty] private bool _isBlocked;
    [ObservableProperty] private string _blockText = string.Empty;
    [ObservableProperty] private string _blockTip = string.Empty;
    /// <summary>Installed or about to be, but some of its sounds do not play.</summary>
    [ObservableProperty] private bool _isSilent;
    [ObservableProperty] private string _silentText = string.Empty;
    [ObservableProperty] private string _silentTip = string.Empty;
    [ObservableProperty] private string _conflictText = string.Empty;
    [ObservableProperty] private string _conflictTip = string.Empty;
    [ObservableProperty] private bool _hasConflict;
    [ObservableProperty] private bool _isOverridden;
    /// <summary>There is something to say about other mods: a conflict or a patch.</summary>
    [ObservableProperty] private bool _hasHint;
    [ObservableProperty] private bool _canEdit = true;
    [ObservableProperty] private bool _isDragSource;
    [ObservableProperty] private string _groupName = string.Empty;
    [ObservableProperty] private bool _showGroup;
    [ObservableProperty] private bool _hasUpdate;
    [ObservableProperty] private bool _mayHaveUpdate;

    public ModRowViewModel(ModRow row, Action<ModRowViewModel, bool> requestEnabled)
    {
        Id = row.Mod.Id;
        Row = row;
        _requestEnabled = requestEnabled;
    }

    public Guid Id { get; }

    /// <summary>The row as the manager last reported it; <see cref="IsEnabled"/> may already be ahead of it.</summary>
    public ModRow Row { get; private set; }

    /// <summary>Text the search box looks through.</summary>
    public string SearchText { get; private set; } = string.Empty;

    /// <summary>
    /// Bound two-way to the check box. Setting it only asks the owner; the value changes when the owner agrees,
    /// which is immediately for a normal click and never while a long operation runs.
    /// </summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (value == _isEnabled) return;
            _requestEnabled(this, value);
            // Tell the check box when the request was refused, otherwise it would keep showing the click.
            if (_isEnabled != value) OnPropertyChanged();
        }
    }

    internal void Update(ModRow row, bool enabled, RowStatus status, string conflictText, string conflictTip, RowConflict conflict,
        string groupName, UpdateMark mark, string skipped, RowHint? tool = null)
    {
        Row = row;
        _skipped = skipped;
        var mod = row.Mod;
        Name = mod.Name;
        NameTip = mod.Tags.Count > 0 ? Trf($"{mod.Name}\n标签：{string.Join(Tr("、"), mod.Tags)}") : mod.Name;
        KindsText = Texts.Kinds(mod);
        SizeText = Texts.Size(mod.TotalSize);
        SearchText = string.Join('\n', mod.Name, string.Join('\n', mod.Tags), mod.Source.OriginalFileName, mod.Notes, KindsText, groupName);
        GroupName = groupName;
        HasUpdate = mark == UpdateMark.Available;
        MayHaveUpdate = mark == UpdateMark.Maybe;
        ConflictText = conflictText;
        ConflictTip = conflictTip;
        HasConflict = conflict != RowConflict.None;
        HasHint = conflictText.Length > 0;
        IsOverridden = conflict == RowConflict.Loses;
        SilentText = tool?.Text ?? string.Empty;
        SilentTip = tool is not null ? Trf($"{tool.Tip}\n选中这一行可以看怎么处理。") : string.Empty;
        Show(enabled, status);
    }

    internal void ShowVortex(VortexMod? mod)
    {
        if (Row.Mod.Files.Count == 0)
        {
            KindsText = Tr("模组");
            SizeText = mod?.Size is > 0 ? Texts.Size(mod.Size.Value) : "—";
        }
        StatusText = mod?.Status ?? Tr("已停用");
        StatusTip = mod == null ? Tr("尚未安装，勾选后安装。") : Tr("启用状态来自 Vortex 当前配置，部署由 Vortex 管理。");
        SearchText = $"{Row.Mod.Name}\n{Row.Mod.Source.OriginalFileName}\n{mod?.Id}\n{mod?.Author}\n{Row.Mod.Source.NexusModId}\n{Row.Mod.Version}\n{Row.Mod.Notes}\n{string.Join(' ', Row.Mod.Tags)}";
    }

    internal void Show(bool enabled, RowStatus status)
    {
        SetProperty(ref _isEnabled, enabled, nameof(IsEnabled));
        Status = status;
        IsApplied = status == RowStatus.Applied;
        WillEnable = status == RowStatus.WillEnable;
        WillDisable = status == RowStatus.WillDisable;
        WillUpdate = status == RowStatus.WillUpdate;
        IsBlocked = status == RowStatus.Blocked;
        // One thing at a time: what keeps the whole mod out comes first.
        IsSilent = enabled && !IsBlocked && SilentText.Length > 0;
        BlockText = IsBlocked ? BlockInfo.Short(Row.Blocked!.Reason) : string.Empty;
        BlockTip = IsBlocked ? Trf($"{Row.Blocked!.Message}\n选中这一行可以看怎么处理。") : string.Empty;
        IsPending = WillEnable || WillDisable || WillUpdate;
        (StatusText, StatusTip) = status switch
        {
            RowStatus.Unknown => (enabled ? Tr("已启用") : Tr("未启用"), Tr("现在读不到游戏文件夹，不知道里面装着什么。")),
            RowStatus.Applied => (Tr("已应用"), _skipped.Length > 0 ? Trf($"已经写入游戏目录，有些文件没有安装：\n{_skipped}") : Tr("已经写入游戏目录。")),
            RowStatus.Skipped => (Tr("未安装"), Trf($"已启用，但它的文件都没有装进游戏：\n{_skipped}")),
            RowStatus.Blocked => (Tr("没装上"), BlockTip),
            RowStatus.WillEnable => (Tr("待启用"), Tr("已启用，但还没有写入游戏。点“应用”或“启动游戏”后生效。")),
            RowStatus.WillDisable => (Tr("待停用"), Tr("已停用，但文件还在游戏里。点“应用”或“启动游戏”后移出。")),
            RowStatus.WillUpdate when !enabled => (Tr("待更新"), Tr("没有启用。游戏里的文件和记录对不上，点“应用”后更新记录。")),
            RowStatus.WillUpdate => (Tr("待更新"), Tr("顺序或文件有变化。点“应用”或“启动游戏”后更新到游戏里。")),
            _ => (Tr("未启用"), Tr("没有启用，游戏里没有这个 mod 的文件。")),
        };
    }
}
