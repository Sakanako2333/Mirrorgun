using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Analysis;

/// <summary>
/// Some authors pack what is inside the mod's folder and not the folder: "Scripts/main.lua" at the top of the archive.
/// UE4SS knows a script mod by its folder, so it gets one with the name of the archive, like a player would do it by hand.
/// </summary>
internal static partial class FolderlessScript
{
    // "Name V6", "Name_1.2": the next version has to land in the same folder, that is where the player's settings are.
    [GeneratedRegex(@"([\s_-]+(v|ver|version)?[\s._]*\d+([._]\d+)*)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Version();

    /// <summary>With one of these in the archive, only the script's own files and what may belong to them go into the folder.</summary>
    private static readonly HashSet<string> OtherContent = new(StringComparer.Ordinal) { ".pak", ".utoc", ".ucas", ".bank", ".mp4", ".sav", ".zip", ".7z", ".rar" };

    /// <summary>These have a place of their own, or none, and the player is told so.</summary>
    private static readonly HashSet<string> NotOfTheScript = new(StringComparer.Ordinal)
    {
        "steam_appid.txt", "ue4ss-settings.ini", "engine.ini", "game.ini", "gameusersettings.ini", "input.ini", "scalability.ini",
        "ue4ss.dll", "dwmapi.dll", "xinput1_3.dll",
    };

    private static readonly HashSet<string> PlainDocuments = new(StringComparer.Ordinal) { ".pdf", ".rtf", ".doc", ".docx", ".odt", ".html", ".htm" };

    /// <summary>
    /// Settings, tables, sounds and libraries beside "Scripts". Without them the script does not run, or not as it should; one file too many
    /// in its folder does no harm; a guide that goes along is shown all the same. Not among them: what has a place of its own, what the player
    /// would have to start, and a read-me.
    /// </summary>
    private static bool MayBelongToScript(Item item) =>
        !HasOtherPlace(item) && !PlainDocuments.Contains(item.Extension)
        && (item.Extension is ".lua" or ".dll" || !RunnableFiles.Is(item.Name)) && !item.LowerName.StartsWith("mods.", StringComparison.Ordinal)
        && !ModDocuments.IsReadMe(item.Name) && !Variants.ChooseOneNote().IsMatch(item.Name);

    /// <summary>Voices are .ogg with subtitles in sub_*.csv; which character they belong to is a question of its own.</summary>
    private static bool HasOtherPlace(Item item) =>
        OtherContent.Contains(item.Extension) || NotOfTheScript.Contains(item.LowerName) || Classifier.ProxyDlls.Contains(item.LowerName) || item.LowerName.StartsWith("reshade", StringComparison.Ordinal)
        || item.Extension == ".ogg" || (item.Extension == ".csv" && item.LowerName.StartsWith("sub_", StringComparison.Ordinal));

    private static readonly HashSet<string> SettingsFormats = new(StringComparer.Ordinal) { ".txt", ".ini", ".cfg", ".conf", ".json", ".toml", ".yaml", ".yml", ".xml", ".lua" };

    /// <summary>
    /// "Foo/Scripts/main.lua" with a "settings.txt" outside of Foo. Where the script looks for it only the author knows, but there is just
    /// one script it can be for, and in its folder it is found by most and in nobody's way. With several scripts it stays where it is.
    /// </summary>
    public static void BringSettingsIn(List<Item> items, HashSet<string> bankLoader, IReadOnlyCollection<string> reShade)
    {
        var starts = items.Where(i => !Classifier.IsJunk(i) && ScriptScan.IsAnyStart(i.Lower)).ToList();
        var folders = starts.Where(i => i.Lower.Length > 2 && !Ue4ssPaths.BundledFolders.Contains(i.Lower[^3])).Select(i => string.Join('/', i.Lower, 0, i.Lower.Length - 2)).Distinct().ToList();
        if (folders is not [var folder] || starts.Any(i => ScriptScan.IsNamelessStart(i.Lower))) return;
        var way = starts.First(i => string.Join('/', i.Lower, 0, i.Lower.Length - 2) == folder).Segments[..(folder.Count(c => c == '/') + 1)];
        var inside = items.Where(i => i.Lower.Length == way.Length + 1 && string.Join('/', i.Lower, 0, way.Length) == folder).Select(i => i.LowerName).ToHashSet(StringComparer.Ordinal);
        for (var n = 0; n < items.Count; n++)
        {
            var item = items[n];
            var above = item.Lower.Length - 1;
            // On the way to the folder, but not in a folder of the game or of UE4SS: that is a place the author chose.
            if (above >= way.Length || (above > 0 && (!folder.StartsWith(string.Join('/', item.Lower, 0, above) + "/", StringComparison.Ordinal) || ScriptScan.IsKnownPlace(item.Lower[above - 1])))) continue;
            if (Classifier.IsJunk(item) || HasOtherPlace(item) || bankLoader.Contains(item.Path) || reShade.Contains(item.Path) || !SettingsFormats.Contains(item.Extension)) continue;
            var stem = Plain(item.LowerName[..^item.Extension.Length]);
            if (item.LowerName.StartsWith("mods.", StringComparison.Ordinal) || !(ModDocuments.IsSettingsName(item.Name) || stem == Plain(way[^1].ToLowerInvariant())) || ModDocuments.IsReadMe(item.Name)) continue;
            if (inside.Add(item.LowerName)) items[n] = WithSegments(item, [.. way, item.Name], broughtIn: true);
        }

        static string Plain(string name) => string.Concat(name.Where(char.IsLetterOrDigit));
    }

    private static Item WithSegments(Item item, string[] segments, bool broughtIn = false) => new()
    {
        Entry = item.Entry, Segments = segments, Lower = Array.ConvertAll(segments, s => s.ToLowerInvariant()), Dir = string.Join('/', segments, 0, segments.Length - 1), Extension = item.Extension, BroughtIn = broughtIn,
    };

    /// <summary>Puts the missing folder into the segments. <see cref="Item.Path"/> stays what it is in the archive.</summary>
    /// <param name="bankLoader">Paths of ronbank's files. Its place is beside the game's exe, so lying next to the script does not make it part of it.</param>
    /// <param name="reShade">Paths of presets, shaders and ReShade: they have their own places beside the game's exe too.</param>
    /// <returns>The name of the folder; null when nothing was changed.</returns>
    public static string? AddFolder(List<Item> items, string? sourceName, HashSet<string> bankLoader, IReadOnlyCollection<string> reShade)
    {
        if (string.IsNullOrWhiteSpace(sourceName)) return null;
        var starts = items.Where(i => !Classifier.IsJunk(i) && ScriptScan.IsNamelessStart(i.Lower)).Select(i => string.Join('/', i.Lower, 0, i.Lower.Length - 2)).Distinct().ToList();
        // Loose files: the name is that of one of them, not of the mod.
        if (items.Any(i => i.Segments[0].Equals(sourceName.Trim(), StringComparison.OrdinalIgnoreCase))) return null;
        // Of two of them each would need its own name.
        if (starts is not [var place]) return null;
        var depth = place.Length == 0 ? 0 : place.Count(c => c == '/') + 1;
        if (NameFrom(SourceNames.Parse(sourceName).Name) is not { } name) return null;

        // A folder with a script of its own is another mod of UE4SS and never goes into this one.
        var all = depth == 0 && !items.Any(i => !Classifier.IsJunk(i) && ScriptScan.IsAnyStart(i.Lower) && !ScriptScan.IsNamelessStart(i.Lower)) && !items.Any(i => !Classifier.IsJunk(i) && (OtherContent.Contains(i.Extension) || i.Lower.SkipLast(1).Any(ScriptScan.IsKnownPlace)));
        var apart = reShade.ToHashSet(StringComparer.Ordinal);
        // A folder beside "Scripts" goes along as a whole, unless something in it has another place: then it is a part of its own.
        var others = items.Where(i => i.Lower.Length > depth + 1 && (HasOtherPlace(i) || ScriptScan.IsAnyStart(i.Lower) || apart.Contains(i.Path) || bankLoader.Contains(i.Path) || i.Lower.Skip(depth).SkipLast(1).Any(s => ScriptScan.IsKnownPlace(s) || s == "fomod")))
            .Select(i => string.Join('/', i.Lower, 0, depth + 1)).ToHashSet(StringComparer.Ordinal);
        for (var n = 0; n < items.Count; n++)
        {
            var item = items[n];
            if (Classifier.IsJunk(item) || item.Lower.Length <= depth || string.Join('/', item.Lower, 0, depth) != place) continue;
            var isDirectly = item.Lower.Length == depth + 1;
            if (isDirectly && bankLoader.Contains(item.Path)) continue;
            var own = isDirectly ? item.LowerName == Ue4ssPaths.EnabledFile || (!apart.Contains(item.Path) && MayBelongToScript(item)) : item.Lower[depth] is "scripts" or "dlls" || !others.Contains(string.Join('/', item.Lower, 0, depth + 1));
            if (!own && apart.Contains(item.Path)) continue;
            // mods.txt lies beside the folder, not in it.
            if (!own && !(all && !(isDirectly && item.LowerName.StartsWith("mods.", StringComparison.Ordinal)))) continue;
            string[] segments = [.. item.Segments[..depth], name, .. item.Segments[depth..]];
            items[n] = WithSegments(item, segments);
        }
        return name;
    }

    /// <summary>The name with the numbers at its end, for when another mod has the one without: "AK 47" and "AK 12" are both "AK". Null when there are none.</summary>
    public static string? FullName(string? sourceName, string? folder) =>
        folder is not null && !string.IsNullOrWhiteSpace(sourceName) && NameFrom(SourceNames.Parse(sourceName).Name, keepNumbers: true) is { } full && !full.Equals(folder, StringComparison.OrdinalIgnoreCase) ? full : null;

    private static string? NameFrom(string name, bool keepNumbers = false)
    {
        // UE4SS cuts a folder name at its last dot.
        var result = (keepNumbers ? name : Version().Replace(name.Trim(), "")).Replace('.', ' ').Trim(' ', '_', '-');
        if (result.Length == 0 || !SafePath.TryNormalize(result, out var safe, out _) || safe.Contains('/')) return null;
        if (safe.ToLowerInvariant() is var lower && (lower is "scripts" or "dlls" || ScriptScan.IsKnownPlace(lower))) safe += " mod";
        return Ue4ssPaths.Fits(FileKind.Ue4ssMod, InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{safe}/{Ue4ssPaths.EnabledFile}")) ? safe : safe + " mod";
    }
}
