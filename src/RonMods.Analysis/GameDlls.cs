using RonMods.Contracts;

namespace RonMods.Analysis;

/// <summary>
/// Finds what an archive puts beside the game's exe: a dll or .asi below ReadyOrNot/Binaries/Win64 with everything that lies there
/// with it. All of it is installed at just that place; only programs (<see cref="GameDllPaths.IsProgram"/>) and dlls whose name is taken
/// stay in the library. Where a dll goes that lies anywhere else is for the player to say, see <see cref="RefusedDlls"/>.
/// </summary>
internal static class GameDlls
{
    private const int RootDepth = 3;

    /// <summary>Runs after everything else has its kind: files of UE4SS, scripts, ronbank and ReShade are none of these.</summary>
    /// <param name="gameFolders">
    /// Folders with the game's own exe. Such a folder is the game's Win64, whatever lies around it, and the author may have packed the whole of
    /// it. What the mod needs only the player can find out, so all of it waits for their answer.
    /// </param>
    public static void Place(List<Item> items, IReadOnlySet<string> gameFolders)
    {
        var hasGameProgram = gameFolders.Count > 0;
        var hasUe4ss = items.Any(i => i.LowerName == "ue4ss.dll");
        var hasReShade = items.Any(i => i.Kind is FileKind.ReShadePreset or FileKind.ReShadeShader or FileKind.ReShadeCore);
        // Wherever it lies: a pack that replaces DLSS in the game's folder of plugins may not work without that part. One in an optional
        // folder is only missed by what lies there too.
        var ofTheGame = items.Where(i => (IsFree(i) || (hasGameProgram && IsBesideProgram(i))) && GameDllPaths.IsOfTheGame(i.LowerName)).ToList();
        foreach (var item in ofTheGame) item.GameRootDepth = Math.Max(0, DepthOf(item, gameFolders));
        foreach (var root in items.Select(i => (Item: i, Depth: DepthOf(i, gameFolders))).Where(i => i.Depth >= 0)
                     .GroupBy(i => string.Join('/', i.Item.Lower, 0, i.Depth), StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var depth = root.First().Depth;
            var files = root.Select(r => (r.Item, Target: TargetOf(r.Item, depth))).Where(f => IsFree(f.Item) || (hasGameProgram && IsBesideProgram(f.Item))).ToList();
            var runs = files.Where(f => IsLibrary(f.Item) && !(hasReShade && IsOfReShade(f.Item))).Select(f => f.Item).ToList();
            if (runs.Count == 0) continue;

            bool AtTop(Item item) => item.Lower.Length == depth + 1;
            var reserved = files.Select(f => f.Item).Where(i => AtTop(i) && GameDllPaths.Reserved.ContainsKey(i.LowerName) && !(hasReShade && IsOfReShade(i)))
                .Concat(root.Select(r => r.Item).Where(i => AtTop(i) && i.LowerName == "dwmapi.dll" && i.Kind == FileKind.Ue4ssCore && !hasUe4ss)).ToList();
            var isOptional = root.First().Item.Segments.Take(depth).Any(s => Variants.OptionalFolder().IsMatch(s));
            foreach (var item in reserved) (item.Refused, item.GameRootDepth) = (new(RefusalReason.ReservedName, isOptional), depth);
            foreach (var item in ofTheGame.Where(i => RefusedDlls.OptionalPartOf(i) is not { } part || (isOptional && RefusedDlls.OptionalPartOf(root.First().Item) == part)))
                // The same file can be missed in an optional part and in the rest.
                if (item.Refused is not { OnlyAPart: false }) (item.Kind, item.Refused) = (FileKind.Injector, new(RefusalReason.OfTheGame, isOptional));
            // What lies beside a dll that cannot be installed is of no use when there is no other.
            if (!files.Any(f => runs.Contains(f.Item) && f.Target is not null && GameDllPaths.Fits(f.Target))) continue;
            foreach (var (item, target) in files)
            {
                if (target is null || !GameDllPaths.Fits(target) || (hasReShade && IsOfReShade(item))) continue;
                if (hasGameProgram)
                {
                    item.AskedPlace = target;
                    if (GameDllPaths.IsDll(target)) item.Refused = new(RefusalReason.WithTheGame, false);
                    continue;
                }
                item.Kind = FileKind.GameDll;
                item.Target = target;
                item.GameRootDepth = depth;
                item.Notes = Note.None;
                (item.Character, item.LooseVoiceFolder) = (null, null);
            }
        }
    }

    /// <summary>Taken for the game's own because its exe lies there too.</summary>
    private static bool IsBesideProgram(Item item) => item.Extension == ".dll" && (item.Notes & Note.GameFile) != 0;

    /// <summary>Number of segments of the ReadyOrNot/Binaries/Win64 the file lies below, the folders before it included. -1 when there is none.</summary>
    private static int DepthOf(Item item, IReadOnlySet<string> gameFolders)
    {
        var lower = item.Lower;
        for (var i = 0; i + RootDepth < lower.Length; i++)
            if (lower[i] == "readyornot" && lower[i + 1] == "binaries" && lower[i + 2] == "win64") return i + RootDepth;
        if (gameFolders.Count > 0)
            for (var depth = 0; depth < lower.Length; depth++)
                if (gameFolders.Contains(string.Join('/', lower, 0, depth))) return depth;
        return -1;
    }

    private static InstallTarget? TargetOf(Item item, int depth) =>
        SafePath.TryNormalize(GameFolders.Binaries + "/" + string.Join('/', item.Segments, depth, item.Segments.Length - depth), out var normalized, out _)
            ? InstallTarget.Create(TargetRoot.Game, normalized) : null;

    public static bool IsFree(Item item) => (item.Notes & (Note.Junk | Note.Fomod | Note.IoStore | Note.GameFile)) == 0
        && item.Kind is not (FileKind.Ue4ssMod or FileKind.Ue4ssCore or FileKind.BankLoader or FileKind.ReShadeCore or FileKind.ReShadePreset or FileKind.ReShadeShader or FileKind.Pak or FileKind.LogicModPak);

    private static bool IsLibrary(Item item) => item.Extension is ".dll" or ".asi" && !GameDllPaths.IsOfTheEditor(item.LowerName);

    /// <summary>Beside presets and shaders: a dll that may be ReShade, and the compiler that some packs bring for it.</summary>
    public static bool IsOfReShade(Item item) => Classifier.MayBeReShade(item) || item.LowerName.StartsWith("d3dcompiler_", StringComparison.Ordinal);
}
