using System.Text;
using RonMods.Contracts;

namespace RonMods.Groups;

// A mod as an ordinary zip, for people without this manager; every entry is stored without compression.
//   安装说明.txt               written by us, Chinese and English
//   ReadyOrNot/...             as in the game folder, paks directly in ~mods
//                              also the UE4SS settings the mod brings (Ue4ssSettings), where a new UE4SS reads them
//   SaveGames/<file>           map caches, which do not belong into the game folder
//   说明文件/<file>            the author's documents
//   没有写明位置的文件/...     dlls whose place neither the author nor the sender said, as they lie beside each other

/// <summary>Names and texts inside an exported zip. They do not depend on the language of the program: the zip is for others.</summary>
internal static class ZipLayout
{
    public const string GuideName = ModDocuments.OwnGuideName;
    private const string GuideStem = "安装说明"; // zh only
    private const string DocumentFolder = "说明文件/"; // zh only
    private const string UnplacedFolder = "没有写明位置的文件/"; // zh only
    private const string SaveFolder = "SaveGames/";
    private static readonly string PresetFolder = ReShadePaths.Presets.Replace('/', '\\');
    private const string GuideTitle = ModDocuments.OwnGuideTitle;

    /// <summary>One name in the zip for each file, in the same order.</summary>
    public static IReadOnlyList<string> EntryNames(IReadOnlyList<ModFile> files)
    {
        var documents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return [.. files.Select(f => f.Target switch
        {
            null when f.AskedPlace is { } asked => UnplacedFolder + GameDllPaths.Inside(asked),
            null => DocumentFolder + FreeName(FileName(f.LibraryPath), documents),
            { Root: TargetRoot.Game } target => target.RelativePath,
            { } save => SaveFolder + FileName(save.RelativePath),
        })];
    }

    /// <summary>The guide of an earlier export. It would pile up when a mod is exported and imported repeatedly.</summary>
    public static bool IsOwnGuide(ModFile file, string source)
    {
        if (!FileName(file.LibraryPath).StartsWith(GuideStem, StringComparison.Ordinal)) return false;
        try
        {
            using var reader = new StreamReader(source, Encoding.UTF8);
            var start = new char[GuideTitle.Length];
            return reader.ReadBlock(start) == start.Length && start.AsSpan().SequenceEqual(GuideTitle);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <param name="language">Null when no other language was left out.</param>
    /// <param name="settings">The zip has settings for UE4SS.</param>
    public static byte[] Guide(string name, string? version, bool isPatch, string? language, IReadOnlyList<ModFile> files, bool settings = false)
    {
        var targets = files.Where(f => f.Target is not null).ToArray();
        var unplaced = files.Any(f => f is { Target: null, AskedPlace: not null });
        var game = settings || targets.Any(f => f.Target!.Root == TargetRoot.Game);
        var saves = targets.Any(f => f.Target!.Root == TargetRoot.LocalAppData);
        var ue4ss = targets.Any(f => PackFormat.NeedsUe4ss(f.Kind));
        var ronbank = targets.Any(f => f.Kind == FileKind.FmodBank && RonbankPaths.NeedsLoader(f.Target!));
        var reshade = targets.Any(f => PackFormat.NeedsReShade(f.Kind));
        var preset = targets.Any(f => f.Kind == FileKind.ReShadePreset);
        var replaces = targets.Any(f => f.Kind.MayReplaceGameFile() && !RonbankPaths.NeedsLoader(f.Target!));
        name = OneLine(name);
        version = version is null ? null : OneLine(version);

        var text = new StringBuilder();
        void Line(string line = "") => text.Append(line).Append("\r\n");
        var step = 0;

        Line(GuideTitle);
        Line();
        Line($"mod：{name}"); // zh only
        if (version is not null) Line($"版本：{version}"); // zh only
        if (language is not null) Line($"语言：只有{LanguageName(language).Chinese}，原来的 Mod 还有别的语言"); // zh only
        Line();
        Line("怎么安装"); // zh only
        Line($"{++step}. 先关闭游戏。"); // zh only
        if (game) Line($"{++step}. 把 zip 里的 ReadyOrNot 文件夹解压到游戏文件夹“Ready Or Not”，和那里已有的 ReadyOrNot 合并。在 Steam 库里右键游戏，选“管理”→“浏览本地文件”，打开的就是游戏文件夹。"); // zh only
        if (saves) Line($"{++step}. 把 zip 里 SaveGames 文件夹中的文件放到 %LocalAppData%\\ReadyOrNot\\Saved\\SaveGames。它们是地图缓存，不是游戏进度。"); // zh only
        if (unplaced) Line($"{++step}. “没有写明位置的文件”文件夹里是作者没有写明放在哪里的 dll。这种文件一般要放到游戏文件夹的 ReadyOrNot\\Binaries\\Win64 里（游戏程序旁边），请看作者的说明。"); // zh only
        // The importer asks which paks of several to install, as for every archive.
        var several = files.Count(f => f.Kind == FileKind.Pak) > 1;
        Line("用 Mirrorgun 的话不用解压，直接把这个 zip 拖进去。" + (several ? "它会问要装哪些文件，全部勾上。" : "")); // zh only
        if (isPatch || ue4ss || settings || ronbank || reshade || replaces)
        {
            Line();
            Line("注意"); // zh only
            if (isPatch) Line("- 这是补丁，要和它对应的原 Mod 一起安装，单独装没有用。"); // zh only
            if (ue4ss) Line($"- 需要先安装 UE4SS（GitHub 最新版），这个 zip 里没有：{Ue4ssPaths.DownloadPage}"); // zh only
            if (settings) Line($"- 里面的 {Ue4ssSettings.FileName} 是作者给这个 Mod 配的 UE4SS 设置。手动安装时要先装 UE4SS，再解压这个 zip，让它替换原来的；想换回来，请先备份原来的那份。"); // zh only
            if (ronbank) Line($"- 需要安装 ronbank 才有声音，这个 zip 里没有：{RonbankPaths.DownloadPage}"); // zh only
            if (reshade) Line($"- 需要安装 ReShade 才有画面效果，这个 zip 里没有：{ReShadePaths.DownloadPage}"); // zh only
            if (preset) Line($"- 装好后进游戏按 Home 打开 ReShade，在最上面选 {PresetFolder} 里的预设。提示缺少着色器（.fx 文件）时，按作者的说明补上；其余效果照常。"); // zh only
            if (replaces) Line("- 手动解压时如果提示替换文件，请先备份原来的文件。想换回来，也可以在 Steam 里验证游戏文件的完整性。"); // zh only
        }

        step = 0;
        Line();
        Line("----------------------------------------");
        Line();
        Line($"Mod: {name}");
        if (version is not null) Line($"Version: {version}");
        if (language is not null) Line($"Language: {LanguageName(language).English} only; the original mod has other languages too");
        Line();
        Line("How to install");
        Line($"{++step}. Close the game.");
        if (game) Line($"{++step}. Extract the ReadyOrNot folder of this zip into the game folder \"Ready Or Not\", so that it merges with the ReadyOrNot folder already there. To open the game folder, right-click the game in your Steam library and choose Manage > Browse local files.");
        if (saves) Line($"{++step}. Put the files from the SaveGames folder of this zip into %LocalAppData%\\ReadyOrNot\\Saved\\SaveGames. They are map caches, not game progress.");
        if (unplaced) Line($"{++step}. The folder \"没有写明位置的文件\" has DLLs of which the author did not say where they go. Such files usually belong in ReadyOrNot\\Binaries\\Win64 of the game folder, beside the game program. See what the author says."); // zh only
        Line("With Mirrorgun there is no need to extract anything: drag this zip into it." + (several ? " It asks which files to install: tick all of them." : ""));
        if (isPatch || ue4ss || settings || ronbank || reshade || replaces)
        {
            Line();
            Line("Please note");
            if (isPatch) Line("- This is a patch. Install it together with the mod it was made for; it does nothing on its own.");
            if (ue4ss) Line($"- Needs UE4SS (the latest version on GitHub), which is not in this zip: {Ue4ssPaths.DownloadPage}");
            if (settings) Line($"- {Ue4ssSettings.FileName} in this zip has the UE4SS settings the author chose for this mod. When you install by hand, install UE4SS first and then extract this zip, so that it replaces the one there. Back that one up first if you want to go back to it.");
            if (ronbank) Line($"- The sounds only play with ronbank, which is not in this zip: {RonbankPaths.DownloadPage}");
            if (reshade) Line($"- The effects only show with ReShade, which is not in this zip: {ReShadePaths.DownloadPage}");
            if (preset) Line($"- Once it is installed, press Home in the game to open ReShade and choose the preset from {PresetFolder} at the top. If it says that shaders (.fx files) are missing, add them as the author describes; the other effects still work.");
            if (replaces) Line("- If you extract by hand and are asked to replace files, back up the old ones first. Verifying the game files in Steam also brings them back.");
        }
        return [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    // ModLanguage.DisplayName only knows the language the program runs in; the guide needs both.
    private static (string Chinese, string English) LanguageName(string language) => language switch
    {
        "zh" => ("中文", "Chinese"), // zh only
        "zh-tw" => ("繁体中文", "Traditional Chinese"), // zh only
        "ja" => ("日文", "Japanese"), // zh only
        "en" => ("英文", "English"), // zh only
        "ko" => ("韩文", "Korean"), // zh only
        "ru" => ("俄文", "Russian"), // zh only
        "de" => ("德文", "German"), // zh only
        "fr" => ("法文", "French"), // zh only
        "es" => ("西班牙文", "Spanish"), // zh only
        "it" => ("意大利文", "Italian"), // zh only
        "pl" => ("波兰文", "Polish"), // zh only
        "pt" => ("葡萄牙文", "Portuguese"), // zh only
        _ => (language, language),
    };

    private static string FreeName(string name, HashSet<string> taken)
    {
        var free = name;
        for (var i = 2; !taken.Add(free); i++) free = $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
        return free;
    }

    private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static string OneLine(string text) => string.Join(' ', text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
