using System.Security;

namespace RonMods.Game;

internal static class PathText
{
    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    /// <summary>Failures a folder that is missing, locked, protected or oddly named can cause. Never a reason to crash.</summary>
    public static bool IsExpectedError(Exception e) =>
        e is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException;

    /// <summary>Absolute form without a trailing separator; null when the text is not an absolute path on this system.</summary>
    public static string? Normalize(string? path)
    {
        var text = path?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            return Path.IsPathFullyQualified(text) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(text)) : null;
        }
        catch (Exception e) when (IsExpectedError(e))
        {
            return null;
        }
    }

    /// <summary>
    /// Rebuilds an absolute path with the names as they are stored on disk. The registry gives the Steam folder in
    /// lower case; the result is shown to the user, saved in the settings and compared by other parts of the program.
    /// Parts that cannot be looked up are kept as given.
    /// </summary>
    public static string TrueCase(string fullPath)
    {
        try
        {
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root)) return fullPath;
            var result = root.Length >= 2 && root[1] == ':' ? char.ToUpperInvariant(root[0]) + root[1..] : root;
            foreach (var name in fullPath[root.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries))
                result = Path.Combine(result, NameOnDisk(result, name));
            return result;
        }
        catch (Exception e) when (IsExpectedError(e))
        {
            return fullPath;
        }
    }

    private static string NameOnDisk(string parent, string name)
    {
        // These would act as wildcards in the lookup below.
        if (name.AsSpan().IndexOfAny("*?<>\"") >= 0) return name;
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(parent, name))
            {
                var found = Path.GetFileName(entry);
                if (string.Equals(found, name, StringComparison.OrdinalIgnoreCase)) return found;
            }
        }
        catch (Exception e) when (IsExpectedError(e))
        {
        }

        return name;
    }
}
