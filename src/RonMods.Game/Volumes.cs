using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>
/// Tells whether two folders are on the same volume. Works on the path text alone, so the
/// Windows rules run and are tested on any system and never wake a sleeping or missing drive.
/// </summary>
internal static class Volumes
{
    /// <summary>
    /// "C:\" (drive letter in upper case) or "\\server\share\". Null when the text is not an absolute Windows path.
    /// Folders mounted from another volume and SUBST drives are not recognised.
    /// </summary>
    public static string? WindowsRoot(string path)
    {
        var text = path.Trim().Replace('/', '\\');
        if (text.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) text = @"\\" + text[8..];
        else if (text.StartsWith(@"\\?\", StringComparison.Ordinal) || text.StartsWith(@"\\.\", StringComparison.Ordinal)) text = text[4..];

        if (text.Length >= 2 && text[1] == ':' && char.IsAsciiLetter(text[0]))
            return char.ToUpperInvariant(text[0]) + @":\";

        if (!text.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        var serverEnd = text.IndexOf('\\', 2);
        if (serverEnd <= 2) return null;
        var shareEnd = text.IndexOf('\\', serverEnd + 1);
        if (shareEnd < 0) shareEnd = text.Length;
        return shareEnd == serverEnd + 1 ? null : text[..shareEnd] + @"\";
    }

    /// <summary>The longest mount point that contains the path; "/" when none is known.</summary>
    public static string UnixRoot(string path, IReadOnlyList<string> mountPoints)
    {
        var best = "/";
        foreach (var mountPoint in mountPoints)
        {
            var mount = mountPoint.Length > 1 ? mountPoint.TrimEnd('/') : mountPoint;
            if (mount.Length <= best.Length || !path.StartsWith(mount, StringComparison.Ordinal)) continue;
            if (path.Length == mount.Length || path[mount.Length] == '/') best = mount;
        }

        return best;
    }

    public static string? RootOf(string path, bool windows, IReadOnlyList<string> mountPoints) =>
        windows ? WindowsRoot(path) : UnixRoot(path, mountPoints);

    /// <summary>Paths whose volume cannot be told count as the same volume: only a known difference matters.</summary>
    public static bool Same(string first, string second, bool windows, IReadOnlyList<string> mountPoints) =>
        RootOf(first, windows, mountPoints) is not { } one || RootOf(second, windows, mountPoints) is not { } other
        || string.Equals(one, other, windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>
    /// The rule documented on IAppPaths.DefaultLibraryRoot. "On the system drive" is taken as "on the drive that
    /// holds the data folder".
    /// </summary>
    public static string DefaultLibraryRoot(string dataRoot, string? gameRoot, bool windows, IReadOnlyList<string> mountPoints)
    {
        var separator = windows ? '\\' : '/';
        var besideData = Join(dataRoot, "Library", separator);
        if (string.IsNullOrWhiteSpace(gameRoot)) return besideData;
        if (RootOf(gameRoot, windows, mountPoints) is not { } gameVolume || Same(gameRoot, dataRoot, windows, mountPoints)) return besideData;
        return Join(Join(gameVolume, "Mirrorgun", separator), IAppPaths.LibraryFolderName, separator);
    }

    private static string Join(string folder, string name, char separator) => folder.TrimEnd(separator) + separator + name;
}
