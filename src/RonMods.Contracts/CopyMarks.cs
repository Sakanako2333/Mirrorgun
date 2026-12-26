using System.Text.RegularExpressions;

namespace RonMods.Contracts;

/// <summary>
/// A browser calls the second download of "x_P.pak" "x_P (1).pak". The game gives a pak its patch level only when the
/// name ends with "_P", so with the mark the mod loses against every "_P" pak that changes the same file, and its place in
/// the list changes nothing. Such a pak goes into the game without the mark; in the library it keeps the name it came with.
/// </summary>
public static partial class CopyMarks
{
    // Only behind "_P": "Camo (1).pak" and "Camo (2).pak" may be names the author chose, and nothing is lost with them.
    [GeneratedRegex(@"(?<=_P)\s*\(\d{1,3}\)(?=\.pak$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Mark();

    /// <param name="targets">Where all files of one mod go.</param>
    /// <returns>The targets to change. One whose better name is taken by another file of the mod stays as it is.</returns>
    public static IReadOnlyDictionary<InstallTarget, InstallTarget> Repair(IEnumerable<InstallTarget> targets)
    {
        var all = targets.ToHashSet();
        var renamed = new Dictionary<InstallTarget, InstallTarget>();
        foreach (var group in all.Where(t => Mark().IsMatch(t.RelativePath)).GroupBy(t => InstallTarget.Create(t.Root, Mark().Replace(t.RelativePath, ""))))
            if (!all.Contains(group.Key) && group.Count() == 1) renamed[group.Single()] = group.Key;
        return renamed;
    }

    /// <summary>For mods that are in the library or in a group file since before 0.5.2.</summary>
    public static IReadOnlyList<ModFile> Repair(IReadOnlyList<ModFile> files)
    {
        var renamed = Repair(files.Where(f => f is { Kind: FileKind.Pak, Target: not null }).Select(f => f.Target!));
        return renamed.Count == 0 ? files : [.. files.Select(f => f.Kind == FileKind.Pak && f.Target is { } t && renamed.TryGetValue(t, out var better) ? f with { Target = better } : f)];
    }
}
