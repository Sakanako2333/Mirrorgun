using System.Globalization;
using RonMods.Contracts;

namespace RonMods.Dialogs.Shell;

/// <summary>Wording shared by all dialogs, so that the same thing is always called the same.</summary>
internal static class Format
{
    private static readonly string[] NounOrder = ["pak", "LogicMods pak", Tr("脚本文件"), Tr("音频文件"), Tr("语音文件"), Tr("字幕"), Tr("视频"), Tr("地图缓存"), Tr("画面预设"), Tr("着色器文件"), Tr("dll 和配套文件"), Tr("游戏配置文件")];

    public static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Files(long count) => Trf($"{Count(count)} 个文件");

    public static string Size(long bytes)
    {
        if (bytes < 1000) return $"{Math.Max(bytes, 0)} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        var value = bytes / 1024d;
        var unit = 0;
        // Switching at 1000 keeps the number at three digits ("0.98 MB" instead of "1004 KB").
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1024d;
            unit++;
        }
        var text = value < 10 ? value.ToString("0.#", CultureInfo.InvariantCulture) : value.ToString("0", CultureInfo.InvariantCulture);
        return $"{text} {units[unit]}";
    }

    /// <summary>What a player would call this file.</summary>
    private static string Noun(string path, FileKind kind) => kind switch
    {
        FileKind.Pak => "pak",
        FileKind.LogicModPak => "LogicMods pak",
        FileKind.Ue4ssMod => Tr("脚本文件"),
        FileKind.FmodBank => Tr("音频文件"),
        FileKind.VoiceOver => IsSubtitle(path) ? Tr("字幕") : Tr("语音文件"),
        FileKind.Movie => Tr("视频"),
        FileKind.WorldGenSave => Tr("地图缓存"),
        FileKind.ReShadePreset => Tr("画面预设"),
        FileKind.ReShadeShader => Tr("着色器文件"),
        FileKind.GameDll => Tr("dll 和配套文件"),
        FileKind.GameConfig => Tr("游戏配置文件"),
        _ => Tr("文件"),
    };

    /// <summary>Subtitles (sub_*.csv) belong to a voice pack but are not something one can hear.</summary>
    private static bool IsSubtitle(string path) => path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

    /// <summary>"3 个 pak、1 个音频文件"; empty when there is nothing.</summary>
    public static string Kinds(IEnumerable<PlannedFile> files) => Nouns(files.Select(f => Noun(f.SourcePath, f.Kind)));

    /// <summary>"420 个语音文件、2 个字幕".</summary>
    public static string VoiceFiles(IEnumerable<string> paths) => Nouns(paths.Select(p => Noun(p, FileKind.VoiceOver)));

    private static string Nouns(IEnumerable<string> nouns)
    {
        var counts = nouns.CountBy(n => n).ToDictionary();
        return string.Join(Tr("、"), NounOrder.Where(counts.ContainsKey).Select(n => Trf($"{Count(counts[n])} 个{Spaced(Inside(n))}")));
    }

    /// <summary>English words shared with labels begin with a capital there.</summary>
    private static string Inside(string noun) => IsEnglish && !noun.StartsWith("LogicMods", StringComparison.Ordinal) ? noun.ToLowerInvariant() : noun;

    /// <summary>Why a file of this kind stays out of the game.</summary>
    public static string NotInstalledReason(string path, FileKind kind) => kind switch
    {
        _ when path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) => Tr("游戏只播放 .ogg 语音，不播放 .wav"),
        FileKind.Ue4ssCore => Tr("这是 UE4SS 本身的文件，不算 mod 的一部分"),
        FileKind.BankLoader => Tr("这是 ronbank 本身的文件，不算 mod 的一部分"),
        FileKind.ReShadeCore => Tr("这是 ReShade 本身的文件，不算 mod 的一部分"),
        FileKind.PlayerSave => Tr("可能是游戏存档，为了不覆盖进度不安装"),
        FileKind.Config => Tr("配置文件，不会自动改动游戏设置"),
        FileKind.Injector => Tr("注入类文件（接管游戏的 dll、ReShade 附加组件等），目前不支持"),
        FileKind.Executable => Tr("可执行文件，不安装也不运行"),
        FileKind.NestedArchive => Tr("压缩包里的压缩包，不会自动解开"),
        FileKind.Document => Tr("说明或图片"),
        FileKind.Unknown => Tr("无法识别的文件"),
        _ => Tr("无法确定安装位置"),
    };

    /// <summary>A target as the player would type it into Explorer, always with Windows separators.</summary>
    public static string TargetPath(InstallTarget target) => TargetPath(target.Root, target.RelativePath);

    public static string TargetPath(TargetRoot root, string relativePath)
    {
        var path = relativePath.Replace('/', '\\');
        return root == TargetRoot.Game ? path : @"%LocalAppData%\ReadyOrNot\" + path;
    }

    /// <summary>"4.0.0"; a copy we do not recognise is said to be one.</summary>
    public static string Ue4ssVersion(string? version) => string.IsNullOrWhiteSpace(version) ? Tr("版本不明") : version;

    /// <summary>Folder of kept files as the player knows it. The engine keeps those of the tools apart from script mods of the same name.</summary>
    public static string KeptFolder(string folder) => folder.ToLowerInvariant() switch
    {
        "ronbank-loader" => "ronbank",
        "reshade-loader" => "ReShade",
        _ => folder,
    };

    public static string ArchivePath(string path) => path.Replace('\\', '/');

    // Latin words read better with a space after the Chinese measure word: "3 个 pak" but "1 个音频文件".
    private static string Spaced(string noun) => noun.Length > 0 && noun[0] < 128 ? " " + noun : noun;
}

/// <summary>How serious a line is. Always shown as an icon shape plus a word, never as colour alone.</summary>
public enum Tone
{
    None,
    Info,
    Warning,
    Danger,
    Success,
}

internal static class ToneExtensions
{
    public static Tone ToTone(this IssueSeverity severity) => severity switch
    {
        IssueSeverity.Blocking => Tone.Danger,
        IssueSeverity.Warning => Tone.Warning,
        _ => Tone.Info,
    };
}
