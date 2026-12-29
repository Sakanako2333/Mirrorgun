using RonMods.Contracts;

namespace RonMods.Deployment;

internal sealed partial class Planner
{
    /// <summary>Below the originals of a game folder, see <see cref="SupersededPath"/>.</summary>
    public const string SupersededFolder = "_superseded";

    private const string InterruptedSuffix = ".interrupted";

    /// <summary>
    /// Moves what one run left in &lt;originals&gt;/_superseded/&lt;run&gt;/ back. There is no list of it: the place of a file is its path in there.
    /// As with files set aside, a place that is taken is skipped, and what is skipped stays.
    /// </summary>
    public Plan BuildPutBackSuperseded(string folder)
    {
        var dirs = new List<string>();
        var files = new List<(string From, InstallTarget Target)>();
        foreach (var (path, _) in PlayerStore.Walk(_fs, folder, dirs))
        {
            if (PlaceOf(Path.GetRelativePath(folder, path)) is { } target) files.Add((path, target));
            else _plan.Warnings.Add(Trf($"看不出 {path} 原来在哪里，所以没有放回，它还在那里。"));
        }
        PutBackFiles(files, folder, new HeldFolders(Owned));
        // Only those that are empty by then are removed.
        _plan.PruneDirs.AddRange(dirs.Append(folder).Append(Path.GetDirectoryName(folder)!).OrderByDescending(d => d.Length));
        KeepRecords();
        return _plan;
    }

    /// <summary>
    /// The reverse of <see cref="SupersededPath"/> and <see cref="AsidePath"/>. Null for a leftover of an old run (".earlier-…", see
    /// <see cref="FreeName"/>): it had a temporary name in the game and never was a file of its own.
    /// </summary>
    private static InstallTarget? PlaceOf(string relative)
    {
        var path = relative.Replace(Path.DirectorySeparatorChar, '/');
        var slash = path.IndexOf('/');
        if (slash <= 0 || !Enum.TryParse<TargetRoot>(path[..slash], out var root) || !Enum.IsDefined(root)) return null;
        path = path[(slash + 1)..];
        if (Path.GetExtension(path).StartsWith(".earlier-", StringComparison.Ordinal)) return null;
        foreach (var suffix in new[] { KeptSuffix, InterruptedSuffix })
            if (path.EndsWith(suffix, StringComparison.Ordinal)) path = path[..^suffix.Length];
        return SafePath.TryNormalize(path, out var clean, out _) && clean == path ? InstallTarget.Create(root, path) : null;
    }
}
