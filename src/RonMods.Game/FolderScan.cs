namespace RonMods.Game;

/// <param name="RelativePath">Below the scanned folder, '/' separators, names as stored on disk.</param>
internal readonly record struct ScannedFile(string FullPath, string RelativePath, string Name)
{
    /// <summary>True for a file directly in the scanned folder.</summary>
    public bool IsTopLevel => !RelativePath.Contains('/');

    /// <summary>The first folder below the scanned one that the file is in; null for a top-level file.</summary>
    public string? TopFolder => RelativePath.IndexOf('/') is var slash and >= 0 ? RelativePath[..slash] : null;
}

/// <summary>
/// Lists every file below a folder without ever failing or writing. Folders that cannot be opened are remembered
/// so that the caller can say that the result is incomplete.
/// </summary>
internal sealed class FolderScan
{
    private const int MaxDepth = 16;
    private const int MaxFiles = 200_000;

    private FolderScan()
    {
    }

    /// <summary>Ordered by relative path, ignoring case.</summary>
    public List<ScannedFile> Files { get; } = [];

    /// <summary>Folders whose content is missing from <see cref="Files"/>, in part or completely.</summary>
    public List<string> Unreadable { get; } = [];

    public static FolderScan Run(string root, int maxFiles = MaxFiles)
    {
        var scan = new FolderScan();

        // Links are followed, because the game follows them too. Every real folder is listed only once, whichever
        // way it is reached: a link that points back up the tree would otherwise never end.
        var visited = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal) { root };
        var pending = new Stack<(string Path, string RealPath, string Relative, int Depth)>();
        pending.Push((root, root, string.Empty, 0));
        while (pending.Count > 0 && scan.Files.Count < maxFiles)
        {
            var folder = pending.Pop();
            try
            {
                foreach (var entry in new DirectoryInfo(folder.Path).EnumerateFileSystemInfos())
                {
                    var attributes = entry.Attributes;

                    // Gone again between listing and looking.
                    if ((int)attributes == -1) continue;
                    var relative = folder.Relative.Length == 0 ? entry.Name : folder.Relative + "/" + entry.Name;
                    if ((attributes & FileAttributes.Directory) == 0)
                    {
                        scan.Files.Add(new ScannedFile(entry.FullName, relative, entry.Name));
                        if (scan.Files.Count >= maxFiles) break;
                        continue;
                    }

                    if (folder.Depth >= MaxDepth)
                    {
                        scan.Unreadable.Add(entry.FullName);
                        continue;
                    }

                    var realPath = Path.Combine(folder.RealPath, entry.Name);
                    if ((attributes & FileAttributes.ReparsePoint) != 0 && !TryResolveLink(entry, ref realPath))
                    {
                        scan.Unreadable.Add(entry.FullName);
                        continue;
                    }

                    if (visited.Add(realPath)) pending.Push((entry.FullName, realPath, relative, folder.Depth + 1));
                }
            }
            catch (Exception e) when (PathText.IsExpectedError(e))
            {
                scan.Unreadable.Add(folder.Path);
            }
        }

        if (scan.Files.Count >= maxFiles) scan.Unreadable.Add(root);
        scan.Files.Sort((a, b) =>
            StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath) is var order and not 0
                ? order
                : StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath));
        return scan;
    }

    /// <summary>False for a link whose target cannot be found. Reparse points that are not links keep their own path.</summary>
    private static bool TryResolveLink(FileSystemInfo entry, ref string realPath)
    {
        try
        {
            if (entry.ResolveLinkTarget(returnFinalTarget: true) is { } target) realPath = Path.TrimEndingDirectorySeparator(target.FullName);
            return true;
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return false;
        }
    }
}
