namespace RonMods.Archives;

/// <summary>The only place this module writes to. Every file is created new, below the root.</summary>
internal sealed class Destination
{
    private readonly bool _existed;
    private readonly string _prefix;

    public string Root { get; }

    private Destination(string root, bool existed)
    {
        Root = root;
        _existed = existed;
        _prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
    }

    /// <summary>Refuses a destination that holds anything, before touching it.</summary>
    public static Destination Prepare(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("destination is empty", nameof(path));
        var root = Path.GetFullPath(path);
        try
        {
            if (File.Exists(root)) throw Failure.DestinationNotEmpty(root);
            if (Directory.Exists(root))
            {
                if (Directory.EnumerateFileSystemEntries(root).Any()) throw Failure.DestinationNotEmpty(root);
                return new Destination(root, existed: true);
            }
            Directory.CreateDirectory(root);
            return new Destination(root, existed: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Failure.FromWrite(ex, root, 0);
        }
    }

    public string PathOf(string relativePath)
    {
        // Windows cannot open longer paths in any way, and .NET reports that in ways that look like a damaged archive.
        if (Root.Length + relativePath.Length > 32000) throw Failure.PathTooLong(relativePath);
        var full = Path.GetFullPath(Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        // The paths are validated before they get here; this is the last line of defence, not the check.
        if (!full.StartsWith(_prefix, StringComparison.Ordinal)) throw new InvalidOperationException($"Path leaves the destination: {relativePath}");
        return full;
    }

    public FileStream Create(string relativePath, long size)
    {
        var full = PathOf(relativePath);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            return new FileStream(full, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = 0,
                // Reserving the space reports a full disk before gigabytes have been written.
                PreallocationSize = size,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw Failure.FromWrite(ex, full, size);
        }
    }

    /// <summary>Puts the destination back the way it was found. False when something could not be deleted.</summary>
    public bool Remove()
    {
        try
        {
            if (!Directory.Exists(Root)) return true;
            if (!_existed) { Directory.Delete(Root, recursive: true); return true; }
            foreach (var directory in Directory.EnumerateDirectories(Root)) Directory.Delete(directory, recursive: true);
            foreach (var file in Directory.EnumerateFiles(Root)) File.Delete(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
