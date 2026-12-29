using System.Text.RegularExpressions;

namespace RonMods.Contracts;

/// <summary>What the author wrote about a mod, ready to be shown.</summary>
/// <param name="Path">In the mod, '/' separators.</param>
/// <param name="Language">As in <see cref="ModLanguage"/>; null when the text does not tell.</param>
/// <param name="Shortened">Only the beginning is in <paramref name="Text"/>.</param>
public sealed record ModDocument(string Path, string Text, string? Language, bool Shortened = false)
{
    /// <summary>Why there is no <see cref="Text"/>. The player can still open the file itself, see <see cref="IModManager.FindDocumentAsync"/>.</summary>
    public DocumentLimit Limit { get; init; }
}

public enum DocumentLimit
{
    None,
    /// <summary>Over <see cref="ModDocuments.MaxSize"/>.</summary>
    TooLarge,
    /// <summary>After the first <see cref="ModDocuments.MaxCount"/>.</summary>
    TooMany,
}

/// <summary>
/// Which files of a mod are shown as its documents. This only ever adds something to look at: kind, target and selection of a
/// file are decided without it, so a file that is taken for a document by mistake is installed all the same.
/// </summary>
public static partial class ModDocuments
{
    /// <summary>The longest text among some 2000 archives has 60 KB; anything much bigger is data.</summary>
    public const long MaxSize = 1L << 20;
    public const int MaxCount = 50;

    /// <summary>Name of that guide, at the top of the zip.</summary>
    public const string OwnGuideName = "安装说明.txt"; // zh only

    /// <summary>First line of the guide that is written into an exported zip. It says how to install the zip by hand.</summary>
    public const string OwnGuideTitle = "安装说明（由 Mirrorgun 生成） / How to install (written by Mirrorgun)"; // zh only

    [GeneratedRegex(@"read[\W_]*me|guide|gu[ií]a|manual|instruc|install|how[\W_]*to|help|usage|tutorial|l[eé]e?[\W_]*me|lisez|lies[\W_]*mich|leia|anleitung|自述|说明|說明|必读|必讀|须知|須知|注意|事项|事項|安装|安裝|教程|用法|讀我|お読み|прочти|инструкц|ინსტრუქცია", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GuideName();

    [GeneratedRegex(@"change[\W_]*log|release[\W_]*notes|history|credits?|uninstall|更新日志|更新記錄|更新记录|卸载", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LogName();

    [GeneratedRegex(@"licen[sc]e|third[\W_]*party|(^|[\W_])notices?([\W_]|$)|^minhook\.|^copying\.|^requirements\.txt$|^(enabled|mods|load_order|steam_appid)(\.txt)+$|^manifest_\w*files", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoDocumentName();

    // Written by a program to check the other files.
    [GeneratedRegex(@"^(sha256sums|sha256|md5|checksums)\.\w+$|^[0-9a-f]{32,}\.txt$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChecksumName();

    // What a script reads, not a person.
    [GeneratedRegex(@"(?i:(^|[\W_])(settings?|config(uration)?|cfg|options?|key(s|binds?|bindings?)?|hotkeys?|overrides?|state|rules|data))$|[a-z0-9](Settings?|Config(uration)?|Options?|Key(s|[Bb]inds?|[Bb]indings?)|Hotkeys?|Overrides?|Rules)$", RegexOptions.CultureInvariant)]
    private static partial Regex SettingsStem();

    /// <summary>The name says that it holds settings: settings.txt, my_config.json, FooOptions.ini.</summary>
    public static bool IsSettingsName(string name) => SettingsStem().IsMatch(System.IO.Path.GetFileNameWithoutExtension(name));

    /// <summary>Called "read me": the one name that no script gives to a file it needs. Every other name of a guide may also be data (helper.txt).</summary>
    public static bool IsReadMe(string name) => ReadMe().IsMatch(name);

    // UE4SS brings a manual of its own, shaders have help files, and a project has thousands of generated texts.
    [GeneratedRegex(@"(^|/)(__macosx|fomod|reshade-shaders|shaders|textures|intermediate|licen[sc]es|ue4ss/docs|customgameconfigs)/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherFolder();

    /// <summary>The documents to put into the library with a mod: files that are not installed and would be left out otherwise.</summary>
    /// <param name="files">As resolved on import.</param>
    public static IReadOnlyList<ModFile> ToKeep(IReadOnlyList<ModFile> files) =>
        [.. InOrder(WithoutUe4ss(files).Where(f => f is { Selected: true, Kind: FileKind.Document, Target: null } && IsShown(f))).Take(MaxCount)];

    private static IEnumerable<ModFile> InOrder(IEnumerable<ModFile> files) =>
        files.OrderBy(f => Rank(f.LibraryPath)).ThenBy(f => Depth(f.LibraryPath)).ThenBy(f => f.LibraryPath, StringComparer.OrdinalIgnoreCase);

    /// <summary>The documents of a mod that are in the library, those inside its script folders included.</summary>
    public static IReadOnlyList<ModFile> Of(ModPackage mod) => [.. WithoutUe4ss(mod.Files).Where(f => f.Selected && IsShown(f)).Take(MaxCount)];

    /// <summary>
    /// Those that a limit keeps out of <see cref="Of"/>. The record of the import calls most of them left out, so it is worked out again
    /// which ones that was. Not every one has to be in the library, and some may turn out to be data.
    /// </summary>
    public static IReadOnlyList<(ModFile File, DocumentLimit Limit)> BeyondLimits(ModPackage mod)
    {
        var shown = Of(mod).ToHashSet();
        var others = WithoutUe4ss(mod.Files).Where(f => !shown.Contains(f) && (f.Selected || f is { Kind: FileKind.Document, Target: null, Kept: false }) && IsDocument(f)).ToList();
        if (others.Count == 0) return [];
        // Whatever comes first there and is not in use was looked at on import: settings or numbers, nothing to read.
        var considered = InOrder(WithoutUe4ss(mod.Files).Where(f => f is { Kind: FileKind.Document, Target: null, Kept: false } && IsShown(f))).Take(MaxCount).Where(f => !f.Selected).ToHashSet();
        return [.. others.Where(f => !considered.Contains(f)).OrderBy(f => f.LibraryPath, StringComparer.OrdinalIgnoreCase).Select(f => (f, f.Size > MaxSize ? DocumentLimit.TooLarge : DocumentLimit.TooMany))];
    }

    /// <summary>Many archives bring UE4SS along, and its README.md and Changelog.md beside it say nothing about the mod.</summary>
    private static IEnumerable<ModFile> WithoutUe4ss(IReadOnlyList<ModFile> files)
    {
        var folders = files.Where(f => NameOf(f.LibraryPath).Equals("UE4SS.dll", StringComparison.OrdinalIgnoreCase)).Select(f => FolderOf(f.LibraryPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return folders.Count == 0 ? files : files.Where(f => NameOf(f.LibraryPath).ToLowerInvariant() is not ("readme.md" or "changelog.md") || !folders.Contains(FolderOf(f.LibraryPath)));
    }

    private static bool IsShown(ModFile file) => file.Size <= MaxSize && IsDocument(file);

    private static bool IsDocument(ModFile file) => file.Kind is FileKind.Document or FileKind.Ue4ssMod or FileKind.GameDll && file.Size > 0 && IsDocument(file.LibraryPath, inScriptFolder: file.Kind != FileKind.Document);

    /// <summary>
    /// Every .txt and .md is a document unless it is known to be something else. Script folders are the exception: there a .txt
    /// is as a rule read by the script (settings.txt, speed.txt), so it needs the name of a document.
    /// </summary>
    public static bool IsDocument(string path, bool inScriptFolder)
    {
        var name = NameOf(path);
        var extension = System.IO.Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".txt" or ".md") || name.StartsWith("._", StringComparison.Ordinal) || OtherFolder().IsMatch(path) || ChecksumName().IsMatch(name)) return false;
        // Paths that are fine on the disk but too long for a pack would keep the mod from being exported.
        if (path.Length > 400 || path.Split('/').Any(s => s.Length > 200)) return false;
        var guide = GuideName().IsMatch(name);
        if (NoDocumentName().IsMatch(name) && !(guide && !name.Contains("licen", StringComparison.OrdinalIgnoreCase))) return false;
        if (extension == ".txt" && IsSettingsName(name) && !ReadMe().IsMatch(name) && (inScriptFolder || !guide)) return false;
        return !inScriptFolder || extension == ".md" || guide || LogName().IsMatch(name);
    }

    [GeneratedRegex(@"^(\[[^\]]*\]|[^=]{1,60}=.{0,80}|[\w .\-]{1,40}:\s*\S{0,40}|[\x21-\x7E]{1,40})$", RegexOptions.CultureInvariant)]
    private static partial Regex DataLine();

    /// <summary>
    /// The content is settings, numbers or a list for a script: speed.txt with "1.35" in it. Only asked about a .txt whose name does
    /// not already say that it is a guide.
    /// </summary>
    public static bool IsData(string path, string text)
    {
        var name = NameOf(path);
        if (!name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || ReadMe().IsMatch(name) || ((GuideName().IsMatch(name) || LogName().IsMatch(name)) && !IsSettingsName(name))) return false;
        int lines = 0, data = 0;
        foreach (var part in text.AsSpan().EnumerateLines())
        {
            var line = part.Trim();
            if (line.IsEmpty || line.StartsWith("#") || line.StartsWith(";") || line.StartsWith("//") || line.StartsWith("--")) continue;
            lines++;
            if (!line.Contains("://", StringComparison.Ordinal) && DataLine().IsMatch(line)) data++;
        }
        return lines > 0 && data * 10 >= lines * 7;
    }

    /// <summary>The one to show first comes first: a guide the player can read, then guides in other languages, change logs last.</summary>
    /// <param name="language">Of the program. A Chinese reader gets Chinese before English; every other one English first.</param>
    public static IReadOnlyList<ModDocument> Sort(IEnumerable<ModDocument> documents, string language) =>
        [.. documents.OrderBy(d => Rank(d.Path) == LogRank).ThenBy(d => LanguageRank(d.Language, language)).ThenBy(d => Rank(d.Path)).ThenBy(d => Depth(d.Path)).ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase)];

    private const int LogRank = 2;

    // "Changelog README" is a readme.
    private static int Rank(string path) => NameOf(path) is var name && ReadMe().IsMatch(name) ? 0 : LogName().IsMatch(name) ? LogRank : GuideName().IsMatch(name) ? 0 : 1;

    [GeneratedRegex(@"read[\W_]*me", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReadMe();

    private static int LanguageRank(string? found, string wanted) => wanted == Contracts.Language.Chinese
        ? found switch { "zh" => 0, "zh-tw" => 1, "en" or null => 2, _ => 3 }
        : found switch { "en" => 0, null => 1, _ => 2 };

    private static int Depth(string path) => path.Count(c => c == '/');
    private static string FolderOf(string path) => path[..(path.LastIndexOf('/') + 1)];
    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    // ---- language ----

    [GeneratedRegex(@"\p{L}+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    // Short words that hardly any text of the language goes without.
    private static readonly Dictionary<string, string[]> SmallWords = new(StringComparer.Ordinal)
    {
        ["en"] = ["the", "and", "to", "of", "is", "this", "you", "your", "with", "for", "it", "are", "if"],
        ["de"] = ["der", "die", "das", "und", "ist", "nicht", "den", "mit", "ein", "im", "auf"],
        ["fr"] = ["le", "les", "des", "et", "est", "dans", "vous", "pour", "une", "du"],
        ["es"] = ["el", "los", "las", "y", "del", "una", "para", "con", "en", "por"],
        ["pt"] = ["o", "os", "não", "uma", "você", "em", "para", "com", "do", "da"],
        ["it"] = ["il", "di", "che", "gli", "per", "non", "della", "con", "nel"],
    };

    /// <summary>The name says it (README_ZH_CN.txt), or the text does, or the folder.</summary>
    public static string? LanguageOf(string path, string text)
    {
        var name = NameOf(path);
        if (ModLanguage.Of(System.IO.Path.GetFileNameWithoutExtension(name), out _) is { } named) return named;
        if (LanguageOfText(text) is { } written) return written;
        var folder = path.Length > name.Length ? NameOf(path[..^(name.Length + 1)]) : string.Empty;
        return ModLanguage.Of(folder, out var rest) is { } around && rest.Length == 0 ? around : null;
    }

    private static string? LanguageOfText(string text)
    {
        if (text.Length > 20_000) text = text[..20_000];
        int han = 0, japanese = 0, hangul = 0, cyrillic = 0, latin = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            // Japanese is written with Chinese characters too; kana in the same line tells them apart.
            int characters = 0, kana = 0;
            foreach (var c in line)
            {
                if (char.IsAsciiLetter(c) || c is >= '\u00C0' and <= '\u024F') latin++;
                else if (c is >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF') characters++;
                else if (c is >= '\u3040' and <= '\u30FA') kana++;
                else if (c is >= '\uAC00' and <= '\uD7AF') hangul++;
                else if (c is >= '\u0400' and <= '\u04FF') cyrillic++;
            }
            if (kana > 0) japanese += characters + kana;
            else han += characters;
        }
        // Names and paths in English are part of every guide, so a few sentences decide; a name alone does not.
        bool Enough(int letters) => letters >= 20 || (letters >= 4 && letters * 3 >= latin);
        // One text in several languages counts as Chinese when a good part of it is; headings of a Japanese one do not make it that.
        if (Enough(han) && han * 4 >= japanese) return "zh";
        if (Enough(japanese)) return "ja";
        if (Enough(hangul)) return "ko";
        if (Enough(cyrillic)) return "ru";
        var words = Word().Matches(text).Select(m => m.Value.ToLowerInvariant()).CountBy(w => w).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var best = SmallWords.Select(l => (Language: l.Key, Count: l.Value.Sum(w => words.GetValueOrDefault(w)))).MaxBy(l => l.Count);
        return best.Count >= 3 ? best.Language : null;
    }
}
