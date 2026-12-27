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

    /// <summary>With one of these in the archive, only the script's own files go into the folder.</summary>
    private static readonly HashSet<string> OtherContent = new(StringComparer.Ordinal) { ".pak", ".utoc", ".ucas", ".bank", ".mp4", ".sav", ".zip", ".7z", ".rar" };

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

        var all = depth == 0 && !items.Any(i => !Classifier.IsJunk(i) && (OtherContent.Contains(i.Extension) || i.Lower.SkipLast(1).Any(ScriptScan.IsKnownPlace)));
        var apart = reShade.ToHashSet(StringComparer.Ordinal);
        for (var n = 0; n < items.Count; n++)
        {
            var item = items[n];
            if (Classifier.IsJunk(item) || item.Lower.Length <= depth || string.Join('/', item.Lower, 0, depth) != place) continue;
            var isDirectly = item.Lower.Length == depth + 1;
            if (isDirectly && bankLoader.Contains(item.Path)) continue;
            var own = isDirectly ? item.LowerName == Ue4ssPaths.EnabledFile : item.Lower[depth] is "scripts" or "dlls";
            if (!own && apart.Contains(item.Path)) continue;
            // mods.txt lies beside the folder, not in it.
            if (!own && !(all && !(isDirectly && item.LowerName.StartsWith("mods.", StringComparison.Ordinal)))) continue;
            string[] segments = [.. item.Segments[..depth], name, .. item.Segments[depth..]];
            items[n] = new Item { Entry = item.Entry, Segments = segments, Lower = Array.ConvertAll(segments, s => s.ToLowerInvariant()), Dir = string.Join('/', segments, 0, segments.Length - 1), Extension = item.Extension };
        }
        return name;
    }

    private static string? NameFrom(string name)
    {
        // UE4SS cuts a folder name at its last dot.
        var result = Version().Replace(name.Trim(), "").Replace('.', ' ').Trim(' ', '_', '-');
        if (result.Length == 0 || !SafePath.TryNormalize(result, out var safe, out _) || safe.Contains('/')) return null;
        if (safe.ToLowerInvariant() is var lower && (lower is "scripts" or "dlls" || ScriptScan.IsKnownPlace(lower))) safe += " mod";
        return Ue4ssPaths.Fits(FileKind.Ue4ssMod, InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{safe}/{Ue4ssPaths.EnabledFile}")) ? safe : safe + " mod";
    }
}
