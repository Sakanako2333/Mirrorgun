using RonMods.Contracts;

namespace RonMods.App.ViewModels;

public enum BlockAction { None, Download, DownloadPage, TakeOver, SetAside, Reimport }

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
        BlockReason.FolderTaken => Tr("有同名脚本"),
        _ => Tr("要重新导入"),
    };

    /// <summary>Setting a broken UE4SS aside helps only when there is a good one to put in its place.</summary>
    public static BlockAction ActionFor(BlockReason reason, Ue4ssStatus status) => reason switch
    {
        BlockReason.Ue4ssMissing => BlockAction.Download,
        // One that the player put in is never changed, so ours would not be used; its missing folder has to be added by hand.
        BlockReason.BpModLoaderMissing => status.Game.Owner is Ue4ssOwner.ByHand or Ue4ssOwner.Vortex ? BlockAction.DownloadPage : BlockAction.Download,
        BlockReason.Ue4ssBroken when status.CanTakeOver => status.Loader is null ? BlockAction.Download : BlockAction.TakeOver,
        BlockReason.FolderTaken => BlockAction.SetAside,
        BlockReason.ReimportNeeded => BlockAction.Reimport,
        _ => BlockAction.None,
    };

    public static BlockInfo Of(ModBlock block, Ue4ssStatus status)
    {
        var action = ActionFor(block.Reason, status);
        var (text, tip) = action switch
        {
            BlockAction.Download => (Tr("下载 UE4SS"), Trf($"从 GitHub 下载官方的 {DownloadName}（约 9 MB），核对无误后存进 mod 库")),
            BlockAction.DownloadPage => (Tr("打开下载页"), Trf($"在浏览器里打开 UE4SS 的下载页。下载 {DownloadName}，不用解压，直接拖进这个窗口")),
            BlockAction.TakeOver => (Tr("由管理器接管…"), Tr("把游戏里现在的 UE4SS 移到一边，换成 mod 库里的那份")),
            BlockAction.SetAside => (Tr("移到一边再装…"), Tr("把游戏里的同名脚本文件夹移出来，不会删除")),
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

    /// <summary>Kept files of these mods. They are kept by folder name, so they also belong to a mod that was imported again.</summary>
    public static IReadOnlyList<StoredPlayerFiles> Stored(IEnumerable<ModPackage> mods, ManagerState state)
    {
        var folders = mods.SelectMany(m => m.Ue4ss?.Folders ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return state.StoredPlayerFiles.Where(s => s.Files.Count > 0 && folders.Contains(s.Folder)).ToList();
    }

    // Lists compare by reference; without this every new state would redraw the section.
    public bool Equals(ScriptInfo? other) => other is not null && Folders == other.Folders && SettingsFiles.SequenceEqual(other.SettingsFiles)
        && MoreSettings == other.MoreSettings && Warning == other.Warning && StoredText == other.StoredText && StoredLocation == other.StoredLocation && StoredFolders.SequenceEqual(other.StoredFolders);

    public override int GetHashCode() => HashCode.Combine(Folders, SettingsFiles.Count, StoredText, StoredLocation);
}
