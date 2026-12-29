using System.Globalization;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

/// <summary>Wording shared by the list, the detail panel and the status bar.</summary>
public static class Texts
{
    public static string Size(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        var kb = bytes / 1024.0;
        if (kb < 1000) return Invariant($"{kb:0} KB");
        var mb = kb / 1024;
        if (mb < 1000) return mb < 10 ? Invariant($"{mb:0.0} MB") : Invariant($"{mb:0} MB");
        var gb = mb / 1024;
        return gb < 10 ? Invariant($"{gb:0.00} GB") : Invariant($"{gb:0.0} GB");
    }

    public static string Count(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Short name of a file kind, as used in the "类型" column.</summary>
    public static string Kind(FileKind kind) => kind switch
    {
        FileKind.Pak => "pak",
        FileKind.FmodBank => Tr("音频"),
        FileKind.VoiceOver => Tr("语音"),
        FileKind.Movie => Tr("视频"),
        FileKind.WorldGenSave => Tr("地图缓存"),
        FileKind.LogicModPak => "LogicMods",
        FileKind.Ue4ssMod => Tr("脚本"),
        FileKind.Ue4ssCore => Tr("UE4SS 本体"),
        FileKind.BankLoader => "ronbank",
        FileKind.ReShadePreset => Tr("画面预设"),
        FileKind.ReShadeShader => Tr("着色器"),
        FileKind.ReShadeCore => "ReShade",
        FileKind.GameDll => "dll",
        FileKind.GameConfig => Tr("游戏配置"),
        FileKind.PlayerSave => Tr("游戏存档"),
        FileKind.Config => Tr("配置文件"),
        FileKind.Injector => Tr("注入文件"),
        FileKind.Executable => Tr("程序"),
        FileKind.NestedArchive => Tr("压缩包"),
        FileKind.Document => Tr("说明文件"),
        _ => Tr("其他文件"),
    };

    private static readonly FileKind[] KindOrder =
        [FileKind.Pak, FileKind.LogicModPak, FileKind.Ue4ssMod, FileKind.GameDll, FileKind.FmodBank, FileKind.VoiceOver, FileKind.Movie, FileKind.WorldGenSave, FileKind.GameConfig, FileKind.ReShadePreset, FileKind.ReShadeShader];

    /// <summary>The installable kinds a mod contains, e.g. "pak · 音频".</summary>
    public static string Kinds(ModPackage mod)
    {
        // Script files without a target come from an older version; they are still what the mod is.
        var present = mod.Files.Where(f => f.Selected && (f.Target is not null || f.Kind is FileKind.Ue4ssMod or FileKind.LogicModPak)).Select(f => f.Kind).ToHashSet();
        present.IntersectWith(KindOrder);
        return present.Count == 0 ? Tr("没有可安装的文件") : string.Join(" · ", KindOrder.Where(present.Contains).Select(Kind));
    }

    /// <summary>Game-relative folder shown the way players see it in Explorer.</summary>
    public static string Folder(InstallTarget target)
    {
        var path = target.RelativePath;
        var slash = path.LastIndexOf('/');
        var folder = slash < 0 ? string.Empty : path[..slash];
        const string content = "ReadyOrNot/Content/";
        if (folder.StartsWith(content, StringComparison.OrdinalIgnoreCase)) folder = folder[content.Length..];
        folder = folder.Replace('/', '\\');
        return target.Root == TargetRoot.LocalAppData ? $@"%LocalAppData%\ReadyOrNot\{folder}" : folder;
    }

    public static string FullPath(InstallTarget target) =>
        (target.Root == TargetRoot.LocalAppData ? @"%LocalAppData%\ReadyOrNot\" : Tr(@"<游戏目录>\")) + target.RelativePath.Replace('/', '\\');

    public static string FileName(string path)
    {
        var index = path.LastIndexOfAny(['/', '\\']);
        return index < 0 ? path : path[(index + 1)..];
    }

    /// <summary>"A"、"A 和 B"、"A、B 等 3 个 mod".</summary>
    public static string Names(IReadOnlyList<string> names) => names.Count switch
    {
        0 => string.Empty,
        1 => names[0],
        2 => Trf($"{names[0]} 和 {names[1]}"),
        _ => Trf($"{names[0]}、{names[1]} 等 {names.Count} 个 mod"),
    };

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
