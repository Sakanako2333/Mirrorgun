using RonMods.Contracts;

namespace RonMods.Analysis;

/// <summary>
/// Dlls that are not simply installed: the name belongs to somebody else, or the archive does not say where the dll goes. The archive is
/// imported all the same; <see cref="ModFile.Refused"/> and <see cref="ModFile.AskedPlace"/> say for later what to ask. Without an answer to where
/// a dll goes nothing of the mod is installed, see <see cref="ModPackage.WaitsForPlace"/>; of the others only the dll is left out.
/// </summary>
internal static class RefusedDlls
{
    /// <summary>Runs last. <see cref="GameDlls"/> has already marked those whose place is known.</summary>
    public static void Settle(List<Item> items)
    {
        // Presets and shaders work with the ReShade of the program, so the dll that may be it is not missed.
        var hasReShadeFiles = items.Any(i => i is { Kind: FileKind.ReShadePreset or FileKind.ReShadeShader, Target: not null });
        var hasOthers = items.Any(IsInstallable);
        // UE4SS or ReShade, or a part of one that is not complete: then it is told what to download instead. A dll beside it is no mod.
        var isTool = !hasOthers && items.Any(i => i.Kind is FileKind.Ue4ssCore or FileKind.ReShadeCore);
        foreach (var item in items.Where(i => i.Refused is null && (Classifier.IsProxyDll(i) || (!isTool && IsLoose(i))) && !(hasReShadeFiles && (Classifier.MayBeReShade(i) || (!Classifier.IsProxyDll(i) && GameDlls.IsOfReShade(i))))))
        {
            if (!GameDllPaths.Reserved.ContainsKey(item.LowerName))
                (item.Kind, item.Refused) = IsOfATool(item, items) ? (FileKind.Executable, new FileRefusal(RefusalReason.OfATool, true)) : (FileKind.Injector, new FileRefusal(RefusalReason.PlaceUnknown, IsExtra(item)));
            else if (hasOthers) item.Refused = new(RefusalReason.ReservedName, IsExtra(item));
        }

        // Nothing is missing without what belongs to a tool.
        var refused = items.Where(i => i.Refused is { Reason: not RefusalReason.OfATool }).ToList();
        var parts = refused.Where(i => i.Refused!.OnlyAPart && OptionalPartOf(i) is not null).ToLookup(i => OptionalPartOf(i)!, i => i.Name, StringComparer.Ordinal);
        // When there is nothing besides, the name of the folder says nothing.
        if (!items.Any(i => IsInstallable(i) && !(OptionalPartOf(i) is { } part && parts.Contains(part))))
        {
            foreach (var item in refused) item.Refused = item.Refused! with { OnlyAPart = false };
            FindPlaces(items, hasReShadeFiles);
            return;
        }
        // Whether the rest of the part is of any use without the dll only the author knows. The player decides, see Variants.
        foreach (var item in items.Where(IsInstallable))
            if (OptionalPartOf(item) is { } part && parts.Contains(part)) item.BesideRefused = Refusals.Names(parts[part]);
        FindPlaces(items, hasReShadeFiles);
    }

    /// <summary>
    /// Somebody who installs such a dll by hand copies the folder it lies in, so everything in there that has no other place goes with it, as
    /// in a Win64 folder that the archive names. Folders with a dll of the same name are versions of one thing (v1/version.dll and
    /// v2/version.dll): both get the place, and <see cref="Variants"/> asks which one is meant.
    /// </summary>
    private static void FindPlaces(List<Item> items, bool hasReShadeFiles)
    {
        var dlls = items.Where(i => i.Refused is { Reason: RefusalReason.PlaceUnknown, OnlyAPart: false }).ToList();
        var stated = items.Select(i => i.Target ?? i.AskedPlace).OfType<InstallTarget>().Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var folders = dlls.Where(i => PlaceOf(i, i.Lower.Length - 1) is { } place && !stated.Contains(place.Key))
            .GroupBy(FolderOf, StringComparer.Ordinal).OrderBy(g => g.Key.Length).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        // A dll further down keeps its folder: Loader/plugins/x.asi beside Loader/version.dll goes to plugins. Not old/version.dll beside version.dll: that is another version of it.
        var tops = new List<IGrouping<string, Item>>();
        foreach (var folder in folders)
            if (!tops.Any(t => IsBelow(folder.Key, t.Key) && !t.Any(d => folder.Any(f => f.LowerName == d.LowerName)))) tops.Add(folder);
        var takenBy = new Dictionary<string, List<(Item Item, int Folder)>>(StringComparer.Ordinal);
        for (var n = 0; n < tops.Count; n++)
        {
            var top = tops[n];
            var depth = top.First().Lower.Length - 1;
            // Those of which a dll is there already in another version.
            var versions = top.SelectMany(d => takenBy.GetValueOrDefault(PlaceOf(d, depth)!.Key) ?? []).Select(t => t.Folder).ToHashSet();
            foreach (var item in items.Where(i => i.AskedPlace is null && IsBelow(FolderOf(i), top.Key) && !tops.Any(t => t != top && t.Key.Length > top.Key.Length && IsBelow(FolderOf(i), t.Key)))
                         .OrderBy(i => !top.Contains(i)).ThenBy(i => i.Path, StringComparer.Ordinal))
            {
                if (IsInstallable(item) || !GameDlls.IsFree(item) || Variants.OptionalIndex(item) >= 0 || (hasReShadeFiles && GameDlls.IsOfReShade(item)) || item.Refused is { Reason: not RefusalReason.PlaceUnknown }) continue;
                if (PlaceOf(item, depth) is { } place && !stated.Contains(place.Key))
                {
                    if (!takenBy.TryGetValue(place.Key, out var there)) takenBy[place.Key] = there = [];
                    if (!there.TrueForAll(t => versions.Contains(t.Folder))) continue;
                    there.Add((item, n));
                    item.AskedPlace = place;
                }
                else if (GameDllPaths.IsOfTheGame(item.LowerName)) (item.Kind, item.Refused) = (FileKind.Injector, new(RefusalReason.OfTheGame, false));
            }
        }
    }

    private static string FolderOf(Item item) => string.Join('/', item.Lower, 0, item.Lower.Length - 1);

    private static bool IsBelow(string folder, string top) => top.Length == 0 || folder == top || folder.StartsWith(top + "/", StringComparison.Ordinal);

    /// <summary>
    /// Used by a program that the author put into the archive, not by the game: that lies in the same folder, or in one above it that holds
    /// nothing for the game. The top of the archive counts only for dlls that lie there themselves: an installer beside a folder with a dll says nothing.
    /// </summary>
    private static bool IsOfATool(Item dll, List<Item> items)
    {
        var folder = FolderOf(dll);
        return items.Where(i => i.Extension == ".exe" && !Classifier.IsJunk(i) && !ScriptScan.GameProgram().IsMatch(i.Name)).Select(FolderOf).Distinct(StringComparer.Ordinal)
            .Any(f => f == folder || (f.Length > 0 && IsBelow(folder, f) && !items.Any(i => IsInstallable(i) && IsBelow(FolderOf(i), f))));
    }

    /// <summary>
    /// A dll with any other name (MyPlugin.dll, x.asi). Nobody can tell whether the game is to load it, or a tool that lies in the archive too, so
    /// it is asked about like one with a name that Windows loads.
    /// </summary>
    private static bool IsLoose(Item item) => item is { Extension: ".dll" or ".asi", AskedPlace: null } && !IsInstallable(item) && GameDlls.IsFree(item)
        && !GameDllPaths.IsOfTheGame(item.LowerName) && !GameDllPaths.IsOfTheEditor(item.LowerName) && !item.LowerName.StartsWith("reshade", StringComparison.Ordinal) && !NamesItsPlace(item);

    /// <summary>In a folder of the game that the archive names, but not one this program installs dlls to (ReadyOrNot/Plugins). Beside the game's exe would be wrong.</summary>
    private static bool NamesItsPlace(Item item)
    {
        for (var i = 0; i < item.Lower.Length - 2; i++)
            if (item.Lower[i] == "readyornot" && item.Lower[i + 1] is "binaries" or "content" or "plugins" or "config") return true;
        return false;
    }

    private static InstallTarget? PlaceOf(Item item, int depth) =>
        SafePath.TryNormalize(GameFolders.Binaries + "/" + string.Join('/', item.Segments, depth, item.Segments.Length - depth), out var path, out _)
            && InstallTarget.Create(TargetRoot.Game, path) is var target && GameDllPaths.Fits(target) ? target : null;

    public static bool IsInstallable(Item item) => item.Target is not null || item.LooseVoiceFolder is not null;

    /// <summary>
    /// The optional part the file is in, for comparing: what lies in the folder called "optional" itself and in the game's folders below it, or
    /// one other folder below it. Null when it is not in one.
    /// </summary>
    public static string? OptionalPartOf(Item item)
    {
        if (Variants.OptionalIndex(item) is not (>= 0 and var at)) return null;
        var isWhole = item.Lower.Length == at + 2 || Variants.GameFolderNames.Contains(item.Lower[at + 1]);
        return string.Join('/', item.Lower, 0, isWhole ? at + 1 : at + 2) + "/";
    }

    /// <summary>In an optional folder, or in one for ReShade, which many authors add for those who want it.</summary>
    private static bool IsExtra(Item item)
    {
        for (var i = 0; i < item.Lower.Length - 1; i++)
            if (item.Lower[i].Contains("reshade", StringComparison.Ordinal) || Variants.OptionalFolder().IsMatch(item.Segments[i])) return true;
        return false;
    }
}
