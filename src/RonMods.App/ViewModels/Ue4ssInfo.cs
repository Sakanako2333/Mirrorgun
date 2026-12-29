using RonMods.Contracts;

namespace RonMods.App.ViewModels;

public enum BlockAction { None, Download, DownloadPage, TakeOver, Reimport }

/// <summary>Why an enabled mod is not in the game, and the one thing the player can press.</summary>
public sealed record BlockInfo(BlockReason Reason, string Message, BlockAction Action, string ActionText, string ActionTip)
{
    public bool HasAction => Action != BlockAction.None;

    /// <summary>The file to download; players look for exactly this name.</summary>
    public static string DownloadName => Ue4ssPaths.DownloadName;

    /// <summary>Fits the narrow column of the list.</summary>
    public static string Short(BlockReason reason) => reason switch
    {
        BlockReason.Ue4ssMissing => Tr("还差 UE4SS"),
        BlockReason.Ue4ssBroken => Tr("UE4SS 有问题"),
        BlockReason.BpModLoaderMissing => Tr("UE4SS 不完整"),
        BlockReason.FolderTaken => Tr("位置被占用"),
        BlockReason.Unreadable => Tr("文件读不了"),
        BlockReason.Conflict => Tr("和别的 mod 冲突"),
        BlockReason.NotTrusted => Tr("还没信任"),
        BlockReason.PlaceNotChosen => Tr("还没选位置"),
        BlockReason.NotConfirmed => Tr("还没确认"),
        _ => Tr("要重新导入"),
    };

    /// <summary>Setting a broken UE4SS aside helps only when there is a good one to put in its place.</summary>
    public static BlockAction ActionFor(BlockReason reason, Ue4ssStatus status) => reason switch
    {
        BlockReason.Ue4ssMissing => BlockAction.Download,
        // One that the player put in is never changed, so ours would not be used; its missing folder has to be added by hand.
        BlockReason.BpModLoaderMissing => status.Game.Owner is Ue4ssOwner.ByHand or Ue4ssOwner.Vortex ? BlockAction.DownloadPage : BlockAction.Download,
        BlockReason.Ue4ssBroken when status.CanTakeOver => status.Loader is null ? BlockAction.Download : BlockAction.TakeOver,
        BlockReason.ReimportNeeded => BlockAction.Reimport,
        _ => BlockAction.None,
    };

    public static BlockInfo Of(ModBlock block, Ue4ssStatus status)
    {
        var action = ActionFor(block.Reason, status);
        var (text, tip) = action switch
        {
            BlockAction.Download => (Tr("下载 UE4SS"), Tr("从 GitHub 下载最新的官方 UE4SS（约 9 MB），核对无误后存进 mod 库")),
            BlockAction.DownloadPage => (Tr("打开下载页"), Trf($"在浏览器里打开 UE4SS 的下载页。下载 {DownloadName}，不用解压，直接拖进这个窗口")),
            BlockAction.TakeOver => (Tr("由管理器接管…"), Tr("把游戏里现在的 UE4SS 移到一边，换成 mod 库里的那份")),
            BlockAction.Reimport => (Tr("重新导入…"), Tr("选原来的压缩包，再导入一次")),
            _ => (string.Empty, string.Empty),
        };
        // A broken copy has to go first, but there is nothing to replace it with yet.
        var message = block.Reason == BlockReason.Ue4ssBroken && action == BlockAction.Download && !block.Message.Contains(DownloadName)
            ? Trf($"{block.Message}\n先点“下载 UE4SS”，或者自己下载 {DownloadName} 拖进这个窗口，然后就可以由管理器接管。") : block.Message;
        return new BlockInfo(block.Reason, message, action, text, tip);
    }
}

/// <summary>What the detail panel says about the UE4SS part of a mod.</summary>
public sealed record ScriptInfo(string Folders, IReadOnlyList<string> SettingsFiles, string MoreSettings, string Warning, string StoredText, string StoredLocation,
    IReadOnlyList<string> StoredFolders)
{
    private const int MaxFiles = 6;

    public bool HasFolders => Folders.Length > 0;
    public bool HasSettings => SettingsFiles.Count > 0;
    public bool HasMoreSettings => MoreSettings.Length > 0;
    public bool HasWarning => Warning.Length > 0;
    public bool HasStored => StoredText.Length > 0;

    public static ScriptInfo? Of(ModPackage mod, ManagerState state)
    {
        if (mod.Ue4ss is not { } info) return null;
        var stored = Stored([mod], state);
        var files = stored.Sum(s => s.Files.Count);
        // Without its files (older version) or with a LogicMods pak only, the list of files says it all.
        if (info.Folders.Count == 0) return null;
        return new ScriptInfo(
            string.Join(Tr("、"), info.Folders),
            info.PlayerFiles.Take(MaxFiles).Select(f => f.Replace('/', '\\')).ToList(),
            info.PlayerFiles.Count > MaxFiles ? Trf($"……共 {Texts.Count(info.PlayerFiles.Count)} 个") : string.Empty,
            info.HasNativeDll ? Tr("它带有 dll，可能只能配某个版本的 UE4SS。没有效果或游戏闪退时，看看作者写的版本要求。") : string.Empty,
            files > 0 ? Trf($"你改过的 {Texts.Count(files)} 个文件现在保管在游戏外面，再装进游戏时会放回去（更新换下来的旧版除外）。") : string.Empty,
            string.Join('\n', stored.Select(s => s.Location)),
            stored.Select(s => s.Folder).ToList());
    }

    /// <summary>What became of the UE4SS settings the mod brought along; empty when it brought none.</summary>
    public static string SettingsOf(ModRow row)
    {
        if (row.Mod.Files.All(f => f.SettingsFor is null)) return string.Empty;
        if (!row.Enabled) return Tr("这个 mod 带了自己的 UE4SS 设置，启用后会用它的。");
        return row.Ue4ssSettings switch
        {
            null => Tr("这个 mod 没有装进游戏，它带的 UE4SS 设置也没有用上。"),
            { Use: Ue4ssSettingsUse.InUse, IsPending: false } => Tr("UE4SS 用的就是这个 mod 带的设置。"),
            { Use: Ue4ssSettingsUse.InUse } => Tr("应用后，UE4SS 会用这个 mod 带的设置。"),
            { Use: Ue4ssSettingsUse.Covered, Winner: var winner } => Trf($"这个 mod 带了自己的 UE4SS 设置，但“{winner}”也带了，而且优先级更高，所以用的是“{winner}”的。"),
            { Use: Ue4ssSettingsUse.ChangedByPlayer } => Tr("你改过 UE4SS-settings.ini，所以 UE4SS 用的是你改过的那份，没有用这个 mod 带的。"),
            { Use: Ue4ssSettingsUse.NotOurUe4ss } => Tr("游戏里的 UE4SS 不是管理器装的，用的是它自己的设置，没有用这个 mod 带的。"),
            _ => Tr("现在没有启用的 mod 需要 UE4SS，所以游戏里没有它，这个 mod 带的 UE4SS 设置用不上。"),
        };
    }

    /// <summary>Kept files of these mods. They are kept by folder name, so they also belong to a mod that was imported again.</summary>
    public static IReadOnlyList<StoredPlayerFiles> Stored(IEnumerable<ModPackage> mods, ManagerState state)
    {
        var all = mods.ToList();
        return state.StoredPlayerFiles.Where(s => s.Files.Count > 0 && all.Exists(m => ModVersions.MayOwn(m, s.Folder))).ToList();
    }

    // Lists compare by reference; without this every new state would redraw the section.
    public bool Equals(ScriptInfo? other) => other is not null && Folders == other.Folders && SettingsFiles.SequenceEqual(other.SettingsFiles)
        && MoreSettings == other.MoreSettings && Warning == other.Warning && StoredText == other.StoredText && StoredLocation == other.StoredLocation && StoredFolders.SequenceEqual(other.StoredFolders);

    public override int GetHashCode() => HashCode.Combine(Folders, SettingsFiles.Count, StoredText, StoredLocation);
}
