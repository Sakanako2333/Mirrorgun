using RonMods.Contracts;

namespace RonMods.Deployment;

/// <summary>
/// A program the game loads because its dll lies beside the exe, with one settings file and a log: ronbank and ReShade. The same
/// rules hold for both; what differs is here.
/// </summary>
internal sealed class ProxyLoader
{
    public static readonly ProxyLoader Ronbank = new()
    {
        Kind = FileKind.BankLoader, Folder = "ronbank-loader", Dll = RonbankPaths.Dll, Settings = RonbankPaths.Settings, Log = RonbankPaths.Log,
    };

    public static readonly ProxyLoader ReShade = new()
    {
        Kind = FileKind.ReShadeCore, Folder = "reshade-loader", Dll = ReShadePaths.Dll, Settings = ReShadePaths.Settings, Log = ReShadePaths.Log,
    };

    public static readonly IReadOnlyList<ProxyLoader> All = [Ronbank, ReShade];

    private ProxyLoader()
    {
    }

    public required FileKind Kind { get; init; }
    /// <summary>
    /// Folder below player-files, for ReShade also of its presets. Not simply the program's name: a script mod may be called that
    /// and have files there already.
    /// </summary>
    public required string Folder { get; init; }
    public required string Dll { get; init; }
    public required string Settings { get; init; }
    public required string Log { get; init; }

    public static ProxyLoader? Of(FileKind kind) => kind == FileKind.BankLoader ? Ronbank : kind == FileKind.ReShadeCore ? ReShade : null;

    /// <summary>One of the shaders that came with our ReShade. Not the packages that presets need: those stay ours beside any ReShade.</summary>
    public static bool IsStandardShader(ManifestEntry entry) => entry.Kind == FileKind.ReShadeShader && entry.ModId == IModStore.ReShadeId && ReShadePaths.FitsStandard(InstallTarget.Create(entry.Root, entry.RelativePath));

    public static bool IsDll(FileKind kind, InstallTarget target) => Of(kind) is { } loader && PlayerStore.Same(target.RelativePath, loader.Dll);

    public static bool IsSettings(InstallTarget target) => target.Root == TargetRoot.Game && All.Any(l => PlayerStore.Same(target.RelativePath, l.Settings));

    public bool Fits(InstallTarget target) => this == ReShade ? ReShadePaths.Fits(target) : RonbankPaths.Fits(target);

    // ---------- what the player is told ----------

    public string ModsThatNeedIt => this == ReShade ? Tr("需要 ReShade 的 mod") : Tr("需要 ronbank 的 mod");

    public string WrongPlace(string target) => this == ReShade
        ? Trf($"{target} 不是 ReShade 的文件应在的位置，管理器不会把 ReShade 写到别的地方。没有做任何改动。")
        : Trf($"{target} 不是 ronbank 的文件应在的位置，管理器不会把 ronbank 写到别的地方。没有做任何改动。");

    public string PlaceIsTaken(string path, string modName) => this == ReShade
        ? Trf($"游戏里已经有 {path}，不是管理器放的，所以没有动它，也没有装入 mod 库里的 {modName}。如果它不是 ReShade，预设和着色器不会起作用。")
        : Trf($"游戏里已经有 {path}，不是管理器放的，所以没有动它，也没有装入 mod 库里的 {modName}。如果它不是 ronbank，需要 ronbank 的声音不会播放。");

    public string LeftOut(string fileName, TakenCause cause) => (this == ReShade, cause) switch
    {
        (false, TakenCause.Scanner) => Trf($"ronbank 的 {fileName} 没能留在游戏里，多半是被杀毒软件拦下或隔离了。所以这次没有装 ronbank，需要它的声音不会播放，其他改动已经照常完成。请在杀毒软件里允许它，或者把游戏文件夹加入排除列表，再点一次“应用”。"),
        (false, _) => Trf($"ronbank 的 {fileName} 没能写进游戏，可能是没有写入权限，也可能是被杀毒软件拦下了。所以这次没有装 ronbank，需要它的声音不会播放，其他改动已经照常完成。请在杀毒软件里允许它，或者把游戏文件夹加入排除列表；如果游戏文件夹是只读的，或者写入需要管理员权限，请先改好。然后再点一次“应用”。"),
        (true, TakenCause.Scanner) => Trf($"ReShade 的 {fileName} 没能留在游戏里，多半是被杀毒软件拦下或隔离了。所以这次没有装 ReShade，预设的画面效果不会出现，其他改动已经照常完成。请在杀毒软件里允许它，或者把游戏文件夹加入排除列表，再点一次“应用”。"),
        (true, _) => Trf($"ReShade 的 {fileName} 没能写进游戏，可能是没有写入权限，也可能是被杀毒软件拦下了。所以这次没有装 ReShade，预设的画面效果不会出现，其他改动已经照常完成。请在杀毒软件里允许它，或者把游戏文件夹加入排除列表；如果游戏文件夹是只读的，或者写入需要管理员权限，请先改好。然后再点一次“应用”。"),
    };
}
