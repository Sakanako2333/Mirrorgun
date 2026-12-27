using RonMods.Contracts;

namespace RonMods.App.ViewModels;

/// <summary>A tool that some mods need and that the player can get with one click.</summary>
/// <param name="FileName">The file to download; players look for exactly this name.</param>
internal sealed record HelperTool(string Name, string FileName, string Page)
{
    public static readonly HelperTool Ue4ss = new("UE4SS", Ue4ssPaths.DownloadName, Ue4ssPaths.DownloadPage);
    public static readonly HelperTool Ronbank = new("ronbank", RonbankPaths.DownloadName, RonbankPaths.DownloadPage);
    public static readonly HelperTool ReShade = new("ReShade", ReShadePaths.DownloadName, ReShadePaths.DownloadPage);
    /// <summary>What presets need besides ReShade. No single file to get by hand.</summary>
    public static HelperTool Shaders => new(Tr("着色器"), string.Empty, string.Empty);
}

/// <summary>What the detail panel and the list say about the tool that a part of a mod needs. The mod is installed without it too.</summary>
/// <param name="Silent">That part does nothing as things are now.</param>
/// <param name="Hint">Fits the narrow column of the list; empty when there is nothing to do in this window.</param>
public sealed record ToolInfo(string Message, bool Silent, string Hint, bool CanDownload);

/// <summary>Sounds that need ronbank.</summary>
public static class RonbankInfo
{
    public static string DownloadTip => Trf($"从 GitHub 下载 {RonbankPaths.DownloadName}（约 150 KB），核对无误后存进 mod 库");

    /// <summary>Null when the mod does not need it, or when the game folder cannot be looked at.</summary>
    public static ToolInfo? Of(ModPackage mod, ManagerState state, bool enabled)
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

/// <summary>Presets and shaders, which need ReShade.</summary>
/// <param name="Preset">Which preset is used, and how to change it in the game; empty while there is no ReShade to do it with.</param>
/// <param name="Missing">Shaders the preset uses that are nowhere; empty when all are there.</param>
/// <param name="MissingNames">The first of them, one per line.</param>
/// <param name="MoreNames">All others, shown on demand.</param>
public sealed record ReShadeInfo(ToolInfo Tool, string Preset, string Missing, string MissingNames, string MoreNames, string MoreText)
{
    /// <summary>One click brings some of the missing shaders. Not while ReShade itself is missing: its button does both.</summary>
    public bool CanFetch { get; init; }

    private const int MaxNames = 5;

    public static string DownloadTip => Trf($"从 reshade.me 下载 {ReShadePaths.DownloadName}（约 4 MB），从 GitHub 下载 ReShade 的公共着色器（约 60 KB）和预设要用的其他着色器，核对无误后存进 mod 库。不会运行安装程序");

    public bool HasPreset => Preset.Length > 0;
    public bool HasMissing => Missing.Length > 0;
    public bool HasMore => MoreNames.Length > 0;
    /// <summary>Everything the mod brings has its effect.</summary>
    public bool IsFine => !Tool.Silent && !HasMissing;

    /// <summary>Null when the mod does not need it, or when the game folder cannot be looked at.</summary>
    public static ReShadeInfo? Of(ModRow row, ManagerState state, bool enabled, bool highestFirst)
    {
        if (state.Game is null || !row.Mod.NeedsReShade) return null;
        var missing = MissingOf(row, enabled);
        var more = Math.Max(0, missing.Count - MaxNames);
        return new ReShadeInfo(Describe(state.ReShade, enabled), DescribePreset(row, state, enabled, highestFirst),
            missing.Count > 0 ? DescribeMissing(missing, row.FetchableShaders, state.ReShade.IsMissing) : string.Empty,
            string.Join('\n', missing.Take(MaxNames)), string.Join('\n', missing.Skip(MaxNames)),
            more > 0 ? Trf($"看看另外 {Texts.Count(more)} 个") : string.Empty)
        {
            CanFetch = missing.Count > 0 && row.FetchableShaders.Count > 0 && !state.ReShade.IsMissing,
        };
    }

    /// <summary>For the list. Leaves the presets alone: which one is used takes a look at every mod, and this is asked for every row.</summary>
    public static RowHint? HintOf(ModRow row, ManagerState state, bool enabled)
    {
        if (state.Game is null || !row.Mod.NeedsReShade) return null;
        var tool = Describe(state.ReShade, enabled);
        if (tool.Hint.Length > 0) return new RowHint(tool.Hint, tool.Message);
        // Shaders that nobody could use are no news.
        if (tool.Silent || MissingOf(row, enabled) is not { Count: > 0 } missing) return null;
        return new RowHint(Trf($"缺 {Texts.Count(missing.Count)} 个着色器"), $"{DescribeMissing(missing, row.FetchableShaders, state.ReShade.IsMissing)}\n{string.Join('\n', missing.Take(MaxNames))}{(missing.Count > MaxNames ? "\n……" : "")}");
    }

    private static IReadOnlyList<string> MissingOf(ModRow row, bool enabled) => enabled ? row.MissingShaders : [];

    /// <summary>What a click downloads.</summary>
    public static string FetchTip(ReShadeStatus status) =>
        Trf($"从作者的 GitHub 仓库下载 {Texts.Count(status.Fetchable.Count)} 个着色器包（约 {Texts.Size(status.Fetchable.Sum(p => p.Download))}）：{string.Join(Tr("、"), status.Fetchable.Select(p => p.Name))}。核对无误后存进 mod 库");

    private static string DescribeMissing(IReadOnlyList<string> missing, IReadOnlyList<string> fetchable, bool withReShade) =>
        withReShade && fetchable.Count > 0 ? Trf($"还缺 {Texts.Count(missing.Count)} 个着色器，其中 {Texts.Count(fetchable.Count)} 个会和 ReShade 一起下载：")
        : fetchable.Count == missing.Count ? Trf($"还缺 {Texts.Count(missing.Count)} 个着色器，用到它们的效果不会出现，其余效果照常。点“补齐着色器”就能自动下载：")
        : fetchable.Count > 0 ? Trf($"还缺 {Texts.Count(missing.Count)} 个着色器，用到它们的效果不会出现，其余效果照常。其中 {Texts.Count(fetchable.Count)} 个点“补齐着色器”就能自动下载，别的要看作者的说明自己装：")
        : Trf($"还缺 {Texts.Count(missing.Count)} 个着色器，用到它们的效果不会出现，其余效果照常。想要完整的效果，看看作者的说明，装上缺的着色器：");

    private static ToolInfo Describe(ReShadeStatus status, bool enabled) => (status.Game, status.Core) switch
    {
        _ when status.LacksStandard => new(Tr("它的画面效果要靠 ReShade 显示。ReShade 已经有了，但公共着色器没有装全，有些效果可能不会出现。点“下载 ReShade”补上，再应用一次。"),
            true, Tr("还差公共着色器"), true),
        (ReShadeFound.OtherTool, _) => new(Tr("它的画面效果要靠 ReShade 显示，但游戏里的 dxgi.dll 是别的工具的，ReShade 要用同一个位置，不能同时装。这些效果不会出现，别的部分不受影响。想要效果，要先移走那个工具，再点“更多 → 刷新”。"),
            true, string.Empty, false),
        (ReShadeFound.ByHand, _) => new(Tr("它的画面效果要靠 ReShade 显示。游戏里已经有 ReShade，是手动装的，直接用它，不会改动。"), false, string.Empty, false),
        (ReShadeFound.Managed, null) => new(Tr("它的画面效果要靠 ReShade 显示。ReShade 已经从 mod 库里移除，下次应用时会从游戏里取出，之后就没有效果了。"), false, string.Empty, true),
        (ReShadeFound.Managed, _) => new(Tr("它的画面效果要靠 ReShade 显示，ReShade 已经装进游戏。"), false, string.Empty, false),
        (_, null) => new(Tr("它的画面效果要靠 ReShade 显示，现在还没有。文件会照常安装，只是看不到效果。"), true, Tr("还差 ReShade"), true),
        _ => new(enabled ? Tr("它的画面效果要靠 ReShade 显示。mod 库里已经有 ReShade，应用时会一起装进游戏。")
            : Tr("它的画面效果要靠 ReShade 显示。mod 库里已经有 ReShade，启用并应用后会一起装进游戏。"), false, string.Empty, false),
    };

    private static string DescribePreset(ModRow row, ManagerState state, bool enabled, bool highestFirst)
    {
        var status = state.ReShade;
        var own = PresetsOf(row.Mod);
        if (own.Count == 0 || status.Game == ReShadeFound.OtherTool || (status.Game != ReShadeFound.ByHand && status.Core is null)) return string.Empty;
        var names = string.Join(Tr("、"), own.Select(ShownName));
        if (!enabled) return Trf($"启用并应用后，进游戏按 Home 键可以选“{names}”，也可以调整效果。");
        // Its settings are the player's, so nothing is chosen there.
        if (status.Game == ReShadeFound.ByHand) return Trf($"要自己选预设：进游戏按 Home 键，选“{names}”。");
        if (status.Preset is not { } preset) return Tr("进游戏按 Home 键，可以换预设、调整效果，改动会保留。");

        var shown = ShownName(preset);
        // Of two mods with a preset of the same name the later one has its file in the game.
        var owner = state.Mods.Where(m => m.Enabled && PresetsOf(m.Mod).Contains(preset, StringComparer.OrdinalIgnoreCase)).MaxBy(m => m.Order);
        if (owner is null || owner.Mod.Id == row.Mod.Id) return Trf($"默认用“{shown}”这个预设。进游戏按 Home 键，可以换预设、调整效果，改动会保留。");
        return highestFirst
            ? Trf($"现在默认用的是“{owner.Mod.Name}”的预设“{shown}”。想默认用这个，就把它移到“{owner.Mod.Name}”上面；也可以进游戏按 Home 键换。")
            : Trf($"现在默认用的是“{owner.Mod.Name}”的预设“{shown}”。想默认用这个，就把它移到“{owner.Mod.Name}”下面；也可以进游戏按 Home 键换。");
    }

    private static List<string> PresetsOf(ModPackage mod) =>
        mod.InstallFiles.Where(f => f.Kind == FileKind.ReShadePreset).Select(f => Texts.FileName(f.Target!.RelativePath)).Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>ReShade lists them without the extension.</summary>
    internal static string ShownName(string file) => Path.GetFileNameWithoutExtension(file);
}
