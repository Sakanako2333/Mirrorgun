namespace RonMods.EndToEnd.Tests;

/// <summary>One file with all its bytes.</summary>
/// <param name="Key">"&lt;root name&gt;/&lt;path below the root with '/'&gt;", for example "game/ReadyOrNot/Content/Paks/x.pak".</param>
internal sealed record FileImage(string Key, byte[] Bytes, DateTime LastWriteUtc)
{
    public string Label => Content.Describe(Bytes);
    public bool SameBytes(ReadOnlySpan<byte> other) => Bytes.AsSpan().SequenceEqual(other);
    public override string ToString() => $"\"{Label}\" ({Bytes.Length} bytes)";
}

/// <summary>
/// Every file of one or more folders, byte for byte, plus the folders themselves. The sandbox is small, so keeping
/// the bytes costs nothing and lets a failed comparison say which variant of a file it found.
/// </summary>
internal sealed class TreeSnapshot
{
    private readonly Dictionary<string, FileImage> _files;
    private readonly Dictionary<string, string> _keysIgnoringCase;

    private TreeSnapshot(Dictionary<string, FileImage> files, HashSet<string> folders)
    {
        _files = files;
        Folders = folders;
        _keysIgnoringCase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in files.Keys) _keysIgnoringCase.TryAdd(key, key);
    }

    public IReadOnlyDictionary<string, FileImage> Files => _files;
    public IReadOnlySet<string> Folders { get; }

    /// <param name="skip">A folder below the roots that is not looked at.</param>
    public static TreeSnapshot CaptureWithout(string skip, params (string Name, string Path)[] roots) => Capture(skip, roots);

    public static TreeSnapshot Capture(params (string Name, string Path)[] roots) => Capture(null, roots);

    private static TreeSnapshot Capture(string? skip, (string Name, string Path)[] roots)
    {
        var files = new Dictionary<string, FileImage>(StringComparer.Ordinal);
        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, root) in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None }))
            {
                if (skip is not null && (path == skip || path.StartsWith(skip + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))) continue;
                var key = name + "/" + System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
                if (Directory.Exists(path)) folders.Add(key);
                // The manager holds its own lock files open; their content says nothing.
                else if (name is "library" or "data" && key.EndsWith(".lock", StringComparison.Ordinal)) continue;
                else files[key] = new FileImage(key, ReadShared(path), File.GetLastWriteTimeUtc(path));
            }
        }
        return new TreeSnapshot(files, folders);
    }

    /// <summary>Looks a file up the way Windows would: ignoring case.</summary>
    public FileImage? Find(string key) => _keysIgnoringCase.TryGetValue(key, out var actual) ? _files[actual] : null;

    public IEnumerable<FileImage> WithContent(byte[] bytes) => _files.Values.Where(f => f.SameBytes(bytes));

    public TreeSnapshot Where(Func<string, bool> keep) =>
        new(_files.Where(f => keep(f.Key)).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal), [.. Folders.Where(keep)]);

    /// <summary>The same tree with one file added or replaced (its folders included).</summary>
    public TreeSnapshot With(string key, byte[] bytes)
    {
        var files = new Dictionary<string, FileImage>(_files, StringComparer.Ordinal) { [key] = new FileImage(key, bytes, DateTime.UtcNow) };
        var folders = new HashSet<string>(Folders, StringComparer.Ordinal);
        var parts = key.Split('/');
        for (var i = 2; i < parts.Length; i++) folders.Add(string.Join('/', parts[..i]));
        return new TreeSnapshot(files, folders);
    }

    public TreeSnapshot Without(string key) =>
        new(_files.Where(f => f.Key != key).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal), [.. Folders]);

    /// <summary>Every way this tree differs from <paramref name="expected"/>; empty when they are identical.</summary>
    public IReadOnlyList<string> DifferencesFrom(TreeSnapshot expected, bool compareFolders = true, bool compareTimes = false)
    {
        var differences = new List<string>();
        foreach (var (key, want) in expected._files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (!_files.TryGetValue(key, out var have))
                differences.Add(Find(key) is { } renamed ? $"name changed its case: {key} is now {renamed.Key}" : $"missing: {key} {want}");
            else if (!have.SameBytes(want.Bytes))
                differences.Add($"content changed: {key} should be {want} but is {have}");
            else if (compareTimes && have.LastWriteUtc != want.LastWriteUtc)
                differences.Add($"time changed: {key} was last written {want.LastWriteUtc:O}, now {have.LastWriteUtc:O}");
        }
        foreach (var (key, have) in _files.OrderBy(f => f.Key, StringComparer.Ordinal))
            if (!expected._files.ContainsKey(key) && expected.Find(key) is null)
                differences.Add($"extra file: {key} {have}");
        if (compareFolders)
        {
            differences.AddRange(expected.Folders.Except(Folders).Order(StringComparer.Ordinal).Select(f => $"missing folder: {f}"));
            differences.AddRange(Folders.Except(expected.Folders).Order(StringComparer.Ordinal).Select(f => $"extra folder: {f}"));
        }
        return differences;
    }

    public static string Format(IReadOnlyList<string> lines, int limit = 40) =>
        lines.Count == 0 ? "(no differences)" : string.Join(Environment.NewLine, lines.Take(limit).Select(l => "  " + l))
            + (lines.Count > limit ? $"{Environment.NewLine}  ... and {lines.Count - limit} more" : "");

    private static byte[] ReadShared(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                return bytes;
            }
            // Windows lets go of the files of a killed process a little after it is gone.
            catch (IOException e) when (e is not FileNotFoundException && OperatingSystem.IsWindows() && attempt < 60) { Thread.Sleep(50); }
        }
    }
}
