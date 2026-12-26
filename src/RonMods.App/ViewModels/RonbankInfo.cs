using RonMods.Contracts;

namespace RonMods.App.ViewModels;

/// <summary>A tool that some mods need and that the player can get with one click.</summary>
/// <param name="FileName">The file to download; players look for exactly this name.</param>
internal sealed record HelperTool(string Name, string FileName, string Page)
{
    public static readonly HelperTool Ue4ss = new("UE4SS", Ue4ssPaths.DownloadName, Ue4ssPaths.DownloadPage);
    public static readonly HelperTool Ronbank = new("ronbank", RonbankPaths.DownloadName, RonbankPaths.DownloadPage);
}

/// <summary>What the detail panel and the list say about the sounds of a mod that need ronbank.</summary>
/// <param name="Silent">Nothing will be heard as things are now.</param>
/// <param name="Hint">Fits the narrow column of the list; empty when there is nothing to do in this window.</param>
public sealed record RonbankInfo(string Message, bool Silent, string Hint, bool CanDownload)
{
    public static string DownloadTip => Trf($"从 GitHub 下载 {RonbankPaths.DownloadName}（约 150 KB），核对无误后存进 mod 库");

    /// <summary>Null when the mod does not need it, or when the game folder cannot be looked at.</summary>
    public static RonbankInfo? Of(ModPackage mod, ManagerState state, bool enabled)
    {
        if (state.Game is null || !mod.NeedsRonbank) return null;
        var status = state.Ronbank;
        return (status.Game, status.Loader) switch
        {
            (RonbankFound.OtherTool, _) => new(Tr("它有一些声音要靠 ronbank 播放，但游戏里的 dsound.dll 是别的工具的，ronbank 要用同一个位置，不能同时装。这些声音不会播放，别的部分不受影响。想要声音，要先移走那个工具，再点“更多 → 刷新”。"),
                // The manager has a notice about it; one place in the window is enough.
                true, string.Empty, false),
            (RonbankFound.ByHand, _) => new(Tr("它有一些声音要靠 ronbank 播放。游戏里已经有 ronbank，是手动装的，直接用它，不会改动。"), false, string.Empty, false),
            (RonbankFound.Managed, null) => new(Tr("它有一些声音要靠 ronbank 播放。ronbank 已经从 mod 库里移除，下次应用时会从游戏里取出，之后就没有声音了。"), false, string.Empty, true),
            (RonbankFound.Managed, _) => new(Tr("它有一些声音要靠 ronbank 播放，ronbank 已经装进游戏。"), false, string.Empty, false),
            (_, null) => new(Tr("它有一些声音要靠 ronbank 播放，现在还没有。文件会照常安装，只是听不到这些声音。"), true, Tr("还差 ronbank"), true),
            _ => new(enabled ? Tr("它有一些声音要靠 ronbank 播放。mod 库里已经有 ronbank，应用时会一起装进游戏。")
                : Tr("它有一些声音要靠 ronbank 播放。mod 库里已经有 ronbank，启用并应用后会一起装进游戏。"), false, string.Empty, false),
        };
    }
}
