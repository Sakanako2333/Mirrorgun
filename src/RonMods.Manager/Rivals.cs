using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Mods that cannot work side by side. For a sound or a movie the file of the higher priority is played and the rest of both mods works. A
/// script, a dll, settings or a LogicMods pak belong to the rest of their mod: with the file of another one in the place the mod may fail
/// in any way. So of two such mods only the one with the higher priority is installed, unless what they share has the same content, or one
/// is a patch for the other.
/// </summary>
/// <param name="sameContent">The first file is of the mod that would lose.</param>
internal sealed class Rivals(Func<(ModPackage Mod, ModFile File), (ModPackage Mod, ModFile File), bool> sameContent)
{
    /// <param name="Items">Targets in the game: files, or script folders as a whole.</param>
    public sealed record Clash(ModPackage Loser, ModPackage Winner, IReadOnlyList<InstallTarget> Items)
    {
        /// <summary>The loser is a patch for the winner.</summary>
        public bool PatchLost { get; init; }
    }

    /// <summary>What one mod has in one place: a file, or everything in a script folder by the path below it.</summary>
    private sealed record Claim(InstallTarget Place, bool IsFolder, IReadOnlyDictionary<string, ModFile> Files);

    /// <param name="inOrder">Mods in load order that nothing else keeps out of the game.</param>
    /// <param name="patches">Gets the pairs of a mod and its patch that share such files. Both are installed, with the files of the higher priority.</param>
    public List<Clash> Find(IReadOnlyList<ModPackage> inOrder, List<Clash>? patches = null)
    {
        var clashes = new List<Clash>();
        var taken = new Dictionary<InstallTarget, List<(ModPackage Mod, Claim Claim)>>();
        // The last one in load order wins, as everywhere. A mod that loses takes no place itself, so it is in nobody's way.
        foreach (var mod in inOrder.Reverse())
        {
            var claims = ClaimsOf(mod);
            var lost = new List<Clash>();
            foreach (var (winner, items) in claims.SelectMany(c => (taken.GetValueOrDefault(c.Place) ?? []).Where(t => !IsSame(mod, c, t.Mod, t.Claim)).Select(t => (t.Mod, c.Place)))
                         .GroupBy(c => c.Mod.Id).Select(g => (g.First().Mod, (IReadOnlyList<InstallTarget>)[.. g.Select(c => c.Place)])))
            {
                if (ImportMatch.IsClearlyPatchOf(winner, mod)) patches?.Add(new Clash(mod, winner, items));
                else if (ImportMatch.IsClearlyPatchOf(mod, winner)) patches?.Add(new Clash(mod, winner, items) { PatchLost = true });
                else lost.Add(new Clash(mod, winner, items));
            }
            clashes.AddRange(lost);
            if (lost.Count > 0) continue;
            foreach (var claim in claims)
            {
                if (!taken.TryGetValue(claim.Place, out var there)) taken[claim.Place] = there = [];
                there.Add((mod, claim));
            }
        }
        return clashes;
    }

    public static bool IsExclusive(FileKind kind, InstallTarget target) =>
        kind is FileKind.LogicModPak or FileKind.GameConfig || (kind == FileKind.GameDll && !GameDllPaths.IsNote(target))
        // In a folder of its own a text is looked at with the rest of the folder; beside the libraries that mods share it says nothing about them.
        || (kind == FileKind.Ue4ssMod && (Ue4ssPaths.ModFolder(target) is not null || !GameDllPaths.IsNote(target)));

    private static List<Claim> ClaimsOf(ModPackage mod)
    {
        var claims = new List<Claim>();
        foreach (var place in mod.InstallFiles.Where(f => IsExclusive(f.Kind, f.Target!)).GroupBy(f => FolderOf(f) ?? f.Target!))
        {
            var isFolder = FolderOf(place.First()) is not null;
            claims.Add(new Claim(place.Key, isFolder, place.ToDictionary(f => f.Target!.RelativePath[(isFolder ? place.Key.RelativePath.Length + 1 : 0)..], f => f, StringComparer.OrdinalIgnoreCase)));
        }
        return claims;
    }

    /// <summary>A folder in Mods is one script. In Mods/shared libraries of several mods lie side by side, so there every file counts for itself.</summary>
    private static InstallTarget? FolderOf(ModFile file) =>
        file.Kind == FileKind.Ue4ssMod && Ue4ssPaths.PathInModFolder(file.Target!) is { } inside ? InstallTarget.Create(file.Target!.Root, file.Target.RelativePath[..^(inside.Length + 1)]) : null;

    private bool IsSame(ModPackage a, Claim one, ModPackage b, Claim other)
    {
        // What is in enabled.txt nobody reads, and a text about the mod changes nothing.
        static List<string> Telling(Claim claim) => [.. claim.Files.Keys.Where(p => !claim.IsFolder || (!p.Equals(Ue4ssPaths.EnabledFile, StringComparison.OrdinalIgnoreCase) && !GameDllPaths.IsNote(InstallTarget.Create(TargetRoot.Game, p))))];
        var files = Telling(one);
        return files.Count == Telling(other).Count && files.TrueForAll(p => other.Files.TryGetValue(p, out var theirs) && sameContent((a, one.Files[p]), (b, theirs)));
    }
}
