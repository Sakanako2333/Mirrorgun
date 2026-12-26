using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>
/// Finds out which UE4SS is in the game folder and whether it can work. Lists folders and reads mods.txt and Vortex's
/// deployment records, nothing else. What cannot be read makes the result "incomplete", never "there is none".
/// </summary>
internal sealed class Ue4ssLook
{
    private const string LibraryName = "UE4SS.dll";
    private const string SettingsName = "UE4SS-settings.ini";
    private const int MaxDepth = 32;
    private const long MaxTextSize = 64 * 1024 * 1024;

    private readonly string _root;
    private readonly Func<string, bool> _isManaged;
    private readonly IReadOnlySet<string> _ourFolders;
    private readonly List<FileSystemInfo> _beside;
    private readonly List<FileSystemInfo> _inside;
    private readonly FileSystemInfo? _proxy;
    private readonly Copy _new;
    private readonly Copy _old;

    /// <param name="isManaged">Whether a path relative to the game folder is a file we installed.</param>
    /// <param name="ourFolders">Script folders with a file we installed, relative to the game folder. Everything in them belongs to our mod.</param>
    private Ue4ssLook(string root, Func<string, bool> isManaged, IReadOnlySet<string> ourFolders)
    {
        _ourFolders = ourFolders;
        _root = root;
        _isManaged = isManaged;
        _beside = List(FullPath(GameFolders.Binaries));
        NewFolder = Folder(_beside, "ue4ss");
        _inside = NewFolder is null ? [] : List(NewFolder.FullName);
        _proxy = File(_beside, Path.GetFileName(Ue4ssPaths.Proxy));
        _new = new Copy(Ue4ssLayout.New, _inside);
        _old = new Copy(Ue4ssLayout.Old, _beside);
        State = Judge();
    }

    public Ue4ssState State { get; }

    public string? Proxy => _proxy?.FullName;

    public FileSystemInfo? NewFolder { get; }

    /// <summary>Folders and files whose content could not be looked at.</summary>
    public List<string> Unreadable { get; } = [];

    /// <summary>The problem in <see cref="State"/> is only that a folder could not be opened.</summary>
    public bool Unclear { get; private set; }

    /// <summary>Which of the three required files are not there. Only meaningful for an incomplete copy.</summary>
    public IReadOnlyList<string> Missing { get; private set; } = [];

    public static Ue4ssLook At(string root, Func<string, bool> isManaged, IReadOnlySet<string> ourFolders) => new(root, isManaged, ourFolders);

    /// <summary>What to show the user: the proxy, then the files or folder of each copy with its Mods folder.</summary>
    public IReadOnlyList<string> Paths()
    {
        var paths = new List<string>();
        if (_proxy is not null) paths.Add(_proxy.FullName);
        if (NewFolder is not null && (_new.HasLoaderFile || Unclear))
        {
            paths.Add(NewFolder.FullName);
            if (_new.Mods is not null) paths.Add(_new.Mods.FullName);
        }

        if (_old.HasLoaderFile)
        {
            paths.Add((_old.Library ?? _old.Settings ?? _old.LoaderFiles[0]).FullName);
            if (_old.Mods is not null) paths.Add(_old.Mods.FullName);
        }

        return paths;
    }

    private Ue4ssState Judge()
    {
        var both = _new.Library is not null && _old.Library is not null;
        var copy = Current();
        var mods = copy?.Mods is { } folder ? List(folder.FullName) : [];

        // Only the folders looked at so far can hide a part of UE4SS; what sits deeper is somebody's mod.
        Unclear = Unreadable.Count > 0;

        var hasProxy = _proxy is not null;
        var knownProxy = hasProxy && Ue4ssPaths.KnownReleases.Any(r => r.ProxySize == Size(_proxy!));
        var ourProxy = hasProxy && _isManaged(Ue4ssPaths.Proxy);
        var hasRequiredFile = _new.HasRequiredFile || _old.HasRequiredFile;
        var hasLoaderFile = _new.HasLoaderFile || _old.HasLoaderFile;
        if (!Unclear && !hasRequiredFile && !knownProxy && !ourProxy)
        {
            // Mods and logs that were left behind do nothing without a loader.
            if (!hasProxy) return Ue4ssState.None;
            if (!hasLoaderFile)
                return new Ue4ssState(ForeignOwner([Ue4ssPaths.Proxy]), null, null, Ue4ssProblem.ProxyOfOtherTool);
        }

        var missing = new List<string>();
        if (!hasProxy) missing.Add(Path.GetFileName(Ue4ssPaths.Proxy));
        if (copy?.Library is null) missing.Add(LibraryName);
        if (copy?.Settings is null) missing.Add(SettingsName);
        Missing = missing;

        var owner = Owner();
        var problem = both ? Ue4ssProblem.BothLayouts
            : Unclear || missing.Count > 0 ? Ue4ssProblem.Incomplete
            : copy!.Layout == Ue4ssLayout.New && IsProxyOfOldRelease() ? Ue4ssProblem.ProxyDoesNotFit
            : Ue4ssProblem.None;
        return new Ue4ssState(owner, both || Unclear ? null : copy?.Layout, copy?.Library is { } library ? Ue4ssPaths.VersionOfDll(Size(library)) : null, problem)
        {
            BpModLoader = copy is null ? BpModLoaderState.Missing : LookAtBpModLoader(mods),

            // A take-over must know everything it moves.
            Files = Unclear ? [] : ForeignFiles(owner),
        };
    }

    /// <summary>The copy the files belong to. Null when both have a UE4SS.dll or nothing says which one it is.</summary>
    private Copy? Current()
    {
        if (_new.Library is not null || _old.Library is not null)
            return _new.Library is null ? _old : _old.Library is null ? _new : null;
        if (_isManaged(_new.PathOf(LibraryName))) return _new;
        if (_isManaged(_old.PathOf(LibraryName))) return _old;
        if (_new.HasRequiredFile != _old.HasRequiredFile) return _new.HasRequiredFile ? _new : _old;
        return _new.HasLoaderFile != _old.HasLoaderFile ? _new.HasLoaderFile ? _new : _old : null;
    }

    private bool IsProxyOfOldRelease() =>
        Ue4ssPaths.KnownReleases.Any(r => r.Layout == Ue4ssLayout.Old && r.ProxySize == Size(_proxy!));

    private Ue4ssOwner Owner()
    {
        string[] libraries = [.. new[] { _new, _old }.Where(copy => copy.Library is not null).Select(copy => copy.PathOf(LibraryName))];
        if (libraries.Any(_isManaged)) return Ue4ssOwner.Managed;
        if (libraries.Length > 0) return ForeignOwner(libraries);

        // Without the DLL (removed by a virus scanner, or hidden in a folder that cannot be opened) it is still ours
        // when we installed one.
        string[] ours = [Ue4ssPaths.Proxy, _new.PathOf(LibraryName), _old.PathOf(LibraryName)];
        if (ours.Any(_isManaged)) return Ue4ssOwner.Managed;
        return ForeignOwner([Ue4ssPaths.Proxy, .. ours[1..], _new.PathOf(SettingsName), _old.PathOf(SettingsName)]);
    }

    // ---------- Vortex ----------

    /// <summary>Vortex when it deployed one of these files, or when a record that would say so cannot be read.</summary>
    private Ue4ssOwner ForeignOwner(IReadOnlyList<string> files)
    {
        // A record covers the folder it is in and everything below.
        string[] above = [string.Empty, "ReadyOrNot", "ReadyOrNot/Binaries"];
        var folders = above.Select(folder => (Folder: folder, Entries: List(FullPath(folder), note: false)))
            .Append((Ue4ssPaths.Root(Ue4ssLayout.Old), _beside))
            .Append((Ue4ssPaths.Root(Ue4ssLayout.New), _inside));
        foreach (var (folder, entries) in folders)
        {
            var prefix = folder.Length == 0 ? string.Empty : folder + "/";
            var covered = files.Where(file => file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (covered.Count == 0) continue;
            foreach (var record in entries.Where(entry => !IsFolder(entry) && GameFiles.IsVortexManifest(entry.Name)))
            {
                if (DeployedFiles(record.FullName) is not { } deployed || deployed.Any(path => covered.Contains(prefix + path))) return Ue4ssOwner.Vortex;
            }
        }

        return Ue4ssOwner.ByHand;
    }

    /// <summary>Paths relative to the folder of the record, with '/'. Null when it is not a record we understand.</summary>
    private static List<string>? DeployedFiles(string record)
    {
        try
        {
            if (ReadText(record) is not { } text) return null;
            using var json = JsonDocument.Parse(text);
            if (json.RootElement.ValueKind != JsonValueKind.Object
                || !json.RootElement.TryGetProperty("files", out var files)
                || files.ValueKind != JsonValueKind.Array) return null;
            var paths = new List<string>();
            foreach (var file in files.EnumerateArray())
            {
                if (TextOf(file, "relPath") is not { } path) return null;
                paths.Add(Unify(path));

                // Set when the file went to a sub folder.
                if (TextOf(file, "target") is { Length: > 0 } target) paths.Add(Unify(target) + "/" + Unify(path));
            }

            return paths;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException || PathText.IsExpectedError(e))
        {
            return null;
        }

        static string Unify(string path) => path.Replace('\\', '/').Trim('/');

        static string? TextOf(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    // ---------- BPModLoaderMod ----------

    private BpModLoaderState LookAtBpModLoader(List<FileSystemInfo> mods)
    {
        if (Folder(mods, Ue4ssPaths.BpModLoader) is not { } folder) return BpModLoaderState.Missing;
        var files = List(folder.FullName);
        if (Folder(files, "Scripts") is not { } scripts || File(List(scripts.FullName), "main.lua") is null) return BpModLoaderState.Missing;
        if (File(files, Ue4ssPaths.EnabledFile) is not null) return BpModLoaderState.On;
        if (File(mods, "mods.txt") is not { } list) return BpModLoaderState.Off;
        try
        {
            if (ReadText(list.FullName) is { } text)
                return Ue4ssPaths.EnabledInModsTxt(text).Contains(Ue4ssPaths.BpModLoader) ? BpModLoaderState.On : BpModLoaderState.Off;
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
        }

        // "Off" makes the manager add an enabled.txt, which is harmless when the mod is on already.
        Unreadable.Add(list.FullName);
        return BpModLoaderState.Off;
    }

    // ---------- what a take-over moves ----------

    private List<string> ForeignFiles(Ue4ssOwner owner)
    {
        var files = new List<string>();
        if (_proxy is not null && !IsLink(_proxy) && !_isManaged(Ue4ssPaths.Proxy)) files.Add(Ue4ssPaths.Proxy);

        // Script folders the player added beside our own copy stay where they are.
        if (NewFolder is not null && !_isManaged(_new.PathOf(LibraryName)) && (_new.HasLoaderFile || owner != Ue4ssOwner.Managed))
            Collect(NewFolder, Ue4ssPaths.Root(Ue4ssLayout.New), 0, files);

        if (_old.HasLoaderFile && !_isManaged(_old.PathOf(LibraryName)))
        {
            // This is the folder of the game's exe, where other tools have files too: known names only.
            var runtime = Ue4ssPaths.RuntimeFiles(Ue4ssLayout.Old).Select(path => path.TrimEnd('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _beside)
            {
                var path = _old.PathOf(entry.Name);
                var known = _old.LoaderFiles.Contains(entry) || entry == _old.Mods || (_old.Library is not null && runtime.Contains(path));
                if (known) Collect(entry, path, 0, files);
            }
        }

        return files;
    }

    /// <summary>
    /// Adds the entry, a folder as a whole when it can be moved as a whole. Otherwise its parts are added one by one,
    /// without our files, links and what cannot be read. Returns whether nothing had to be left out.
    /// </summary>
    private bool Collect(FileSystemInfo entry, string path, int depth, List<string> files)
    {
        if (IsLink(entry) || !SafePath.TryNormalize(path, out var normalized, out _) || normalized != path) return false;
        // What the mod wrote while the game ran, and what was there before it: the engine takes care of both.
        if (_ourFolders.Contains(path)) return false;
        if (!IsFolder(entry))
        {
            if (_isManaged(path)) return false;
            files.Add(path);
            return true;
        }

        var unreadable = Unreadable.Count;
        if (depth >= MaxDepth) Unreadable.Add(entry.FullName);
        var entries = depth >= MaxDepth ? [] : List(entry.FullName);
        var whole = Unreadable.Count == unreadable;
        var start = files.Count;
        foreach (var child in entries) whole &= Collect(child, path + "/" + child.Name, depth + 1, files);
        if (whole && files.Count > start)
        {
            files.RemoveRange(start, files.Count - start);
            files.Add(path + "/");
        }

        return whole;
    }

    // ---------- disk ----------

    private string FullPath(string relative) => relative.Length == 0 ? _root : Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Empty for a folder that is not there. One that cannot be opened is noted as well.</summary>
    private List<FileSystemInfo> List(string folder, bool note = true)
    {
        try
        {
            // Everything, hidden files too. Attributes of -1: gone again between listing and looking.
            var entries = new DirectoryInfo(folder).EnumerateFileSystemInfos().Where(entry => (int)entry.Attributes != -1).ToList();
            entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            return entries;
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            if (note) Unreadable.Add(folder);
            return [];
        }
    }

    /// <summary>Null for a file too large to be what its name says. Others may have it open.</summary>
    private static string? ReadText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MaxTextSize) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Of the file itself; a link, which Vortex can use to deploy, has a size of its own.</summary>
    private static long Size(FileSystemInfo file)
    {
        try
        {
            var real = IsLink(file) ? file.ResolveLinkTarget(returnFinalTarget: true) ?? file : file;
            return real is FileInfo { Exists: true } info ? info.Length : -1;
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return -1;
        }
    }

    private static FileSystemInfo? File(List<FileSystemInfo> entries, string name) =>
        entries.Find(entry => !IsFolder(entry) && entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static FileSystemInfo? Folder(List<FileSystemInfo> entries, string name) =>
        entries.Find(entry => IsFolder(entry) && entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool IsFolder(FileSystemInfo entry) => (entry.Attributes & FileAttributes.Directory) != 0;

    private static bool IsLink(FileSystemInfo entry) => (entry.Attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>What one of the two places holds.</summary>
    private sealed class Copy(Ue4ssLayout layout, List<FileSystemInfo> entries)
    {
        public Ue4ssLayout Layout => layout;

        public FileSystemInfo? Library { get; } = File(entries, LibraryName);

        public FileSystemInfo? Settings { get; } = File(entries, SettingsName);

        public FileSystemInfo? Mods { get; } = Folder(entries, "Mods");

        /// <summary>
        /// Files and folders only UE4SS has. The names allowed beside the exe are used for both places, because in the
        /// ue4ss folder a leftover log would count as well.
        /// </summary>
        public List<FileSystemInfo> LoaderFiles { get; } = entries.Where(IsLoaderFile).ToList();

        public bool HasRequiredFile => Library is not null || Settings is not null;

        public bool HasLoaderFile => LoaderFiles.Count > 0;

        public string PathOf(string name) => Ue4ssPaths.Root(layout) + "/" + name;

        private static bool IsLoaderFile(FileSystemInfo entry)
        {
            // A folder is judged by a file that would be in it. The two names with a meaning of their own are not loader files.
            var name = IsFolder(entry) ? entry.Name + "/x" : entry.Name;
            return !entry.Name.Equals("Mods", StringComparison.OrdinalIgnoreCase)
                && !entry.Name.Equals("dwmapi.dll", StringComparison.OrdinalIgnoreCase)
                && !entry.Name.Equals("ue4ss", StringComparison.OrdinalIgnoreCase)
                && SafePath.TryNormalize(Ue4ssPaths.Root(Ue4ssLayout.Old) + "/" + name, out var path, out _)
                && Ue4ssPaths.Fits(FileKind.Ue4ssCore, InstallTarget.Create(TargetRoot.Game, path));
        }
    }
}
