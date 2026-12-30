using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>Finds the paks and script folders that somebody put into the game by hand. Only reads.</summary>
internal sealed class HandPlaced
{
    private const string Off = ".disabled";
    private const int MaxDepth = 16;
    private static readonly string[] Companions = [".utoc", ".ucas", ".sig"];
    /// <summary>Places to put mods, not mods themselves.</summary>
    private static readonly string[] Shelves = ["~mods", "mods", "LogicMods"];
    private static readonly string[] ModIo = ["mod.io", "modio"];
    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    private readonly GameInstall _game;
    private readonly HashSet<string> _ours;

    public List<HandPlacedMod> Mods { get; } = [];
    public List<string> Unread { get; } = [];

    public HandPlaced(GameInstall game, IReadOnlySet<InstallTarget> managed)
    {
        _game = game;
        _ours = managed.Where(t => t.Root == TargetRoot.Game).Select(t => t.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (IsReached(GameFolders.Paks)) AddPaks(GameFolders.Paks, isRoot: true);
        foreach (var layout in Enum.GetValues<Ue4ssLayout>())
            if (IsReached(Ue4ssPaths.ModsRoot(layout))) AddScripts(Ue4ssPaths.ModsRoot(layout));
    }

    public static bool IsPak(string path) => path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase);
    public static bool IsPakSwitchedOff(string path) => path.EndsWith(".pak" + Off, StringComparison.OrdinalIgnoreCase);
    /// <summary>Put there by an operating system. It leaves the game with the rest, but makes no mod another one. As in Plan.IsJunk.</summary>
    public static bool IsJunk(string path) => NameOf(path) is var name && (name.StartsWith("._", StringComparison.Ordinal) || new[] { "desktop.ini", "Thumbs.db", ".DS_Store" }.Contains(name, StringComparer.OrdinalIgnoreCase));
    private static string SwitchedOn(string path) => IsPakSwitchedOff(path) ? path[..^Off.Length] : path;
    /// <summary>The path with which the file works. In the folder of a script every name is the author's.</summary>
    public static string SwitchedOn(HandPlacedMod part, string path) => part.Kind == HandPlacedKind.Pak ? SwitchedOn(path) : path;
    /// <summary>What UE4SS starts.</summary>
    public static bool IsEntry(HandPlacedMod script, string path) => Entries.Any(e => path.Equals($"{script.Place}/{e}", StringComparison.OrdinalIgnoreCase));
    private static readonly string[] Entries = ["Scripts/main.lua", "dlls/main.dll"];

    // ---- paks ----

    private void AddPaks(string shelf, bool isRoot)
    {
        var (folders, files) = List(shelf);
        AddLoose(files, isRoot);
        foreach (var folder in folders)
        {
            var name = NameOf(folder);
            if (isRoot && ModIo.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            if (isRoot && Shelves.Contains(name, StringComparer.OrdinalIgnoreCase)) AddPaks(folder, isRoot: false);
            else AddPakFolder(folder);
        }
    }

    /// <summary>Every pak is one mod, with the files that belong to it by name.</summary>
    private void AddLoose(IReadOnlyList<HandPlacedFile> files, bool inPaks = false, bool onlyOff = false)
    {
        foreach (var pak in files.Where(f => IsPak(f.Path) || IsPakSwitchedOff(f.Path)))
        {
            var path = SwitchedOn(pak.Path);
            if ((onlyOff && path == pak.Path) || _ours.Contains(pak.Path) || (inPaks && StockNames.IsStockPak(NameOf(path)))) continue;
            var stem = path[..^".pak".Length];
            // One that is off leaves them to the pak of the same name that is on.
            var own = path != pak.Path && files.Any(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) ? []
                : files.Where(f => Companions.Any(c => f.Path.Equals(stem + c, StringComparison.OrdinalIgnoreCase)) && !_ours.Contains(f.Path));
            Mods.Add(new(HandPlacedKind.Pak, NameOf(stem), pak.Path, [pak, .. own]) { IsOff = path != pak.Path });
        }
    }

    private void AddPakFolder(string folder)
    {
        var files = new List<HandPlacedFile>();
        var complete = Collect(folder, files, 0);
        // Half a mod would look like a complete one.
        if (!complete) return;
        // The player added something to a folder of ours: that says nothing about the rest of it.
        if (!files.Any(f => IsPak(f.Path)) || files.Any(f => _ours.Contains(f.Path)))
        {
            foreach (var group in files.GroupBy(f => f.Path[..f.Path.LastIndexOf('/')])) AddLoose([.. group]);
            return;
        }
        // Those that are off are mods of their own, with what belongs to them.
        var before = Mods.Count;
        foreach (var group in files.GroupBy(f => f.Path[..f.Path.LastIndexOf('/')])) AddLoose([.. group], onlyOff: true);
        var off = Mods.Skip(before).SelectMany(m => m.Files).ToHashSet();
        Mods.Add(new(HandPlacedKind.Pak, NameOf(folder), folder, [.. files.Where(f => !off.Contains(f))]) { IsWholeFolder = off.Count == 0 });
    }

    // ---- scripts ----

    private void AddScripts(string root)
    {
        IReadOnlySet<string>? on = null;
        foreach (var folder in List(root).Folders)
        {
            if (Ue4ssPaths.BundledFolders.Contains(NameOf(folder)) || _ours.Any(o => o.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))) continue;
            var files = new List<HandPlacedFile>();
            var complete = Collect(folder, files, 0);
            bool Has(string inside) => files.Any(f => f.Path.Equals($"{folder}/{inside}", StringComparison.OrdinalIgnoreCase));
            // A folder without what UE4SS starts is no script, whoever made it.
            if (!complete || !Entries.Any(Has)) continue;
            on ??= EnabledIn(root + "/mods.txt");
            Mods.Add(new(HandPlacedKind.Script, NameOf(folder), folder, files) { IsWholeFolder = true, IsOff = !Has(Ue4ssPaths.EnabledFile) && !on.Contains(NameOf(folder)) });
        }
    }

    private IReadOnlySet<string> EnabledIn(string list)
    {
        try { return Ue4ssPaths.EnabledInModsTxt(File.ReadAllText(Full(list))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new HashSet<string>(); }
    }

    // ---- the disk ----

    /// <summary>False when something in there could not be looked at, or leads elsewhere: then the folder may not be moved as a whole.</summary>
    private bool Collect(string folder, List<HandPlacedFile> into, int depth)
    {
        var before = Unread.Count;
        var (folders, files) = List(folder);
        into.AddRange(files);
        if (depth < MaxDepth) foreach (var sub in folders) Collect(sub, into, depth + 1);
        else Unread.AddRange(folders);
        return Unread.Count == before;
    }

    /// <summary>A link on the way leads out of the game folder, to files that are somebody else's.</summary>
    private bool IsReached(string folder)
    {
        for (var path = folder; path.Length > 0; path = path.Contains('/') ? path[..path.LastIndexOf('/')] : string.Empty)
        {
            if (new DirectoryInfo(Full(path)) is not { Exists: true } there || (there.Attributes & FileAttributes.ReparsePoint) == 0) continue;
            Unread.Add(path);
            return false;
        }
        return true;
    }

    private (List<string> Folders, List<HandPlacedFile> Files) List(string folder)
    {
        var folders = new List<string>();
        var files = new List<HandPlacedFile>();
        try
        {
            var directory = new DirectoryInfo(Full(folder));
            if (!directory.Exists) return (folders, files);
            foreach (var entry in directory.EnumerateFileSystemInfos("*", Everything).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                var path = folder + "/" + entry.Name;
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) Unread.Add(path);
                else if (entry is FileInfo file) files.Add(new(path, file.Length, file.LastWriteTimeUtc.Ticks));
                else folders.Add(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Unread.Add(folder);
        }
        return (folders, files);
    }

    /// <summary>False when a file has changed or is gone, or when its folder has others or a link by now.</summary>
    public static bool IsAsSeen(GameInstall game, HandPlacedMod mod)
    {
        try
        {
            foreach (var file in mod.Files)
                if (new FileInfo(Full(game, file.Path)) is not { Exists: true } now || now.Length != file.Size || now.LastWriteTimeUtc.Ticks != file.Written) return false;
            return !mod.IsWholeFolder || CountIn(new DirectoryInfo(Full(game, mod.Place))) == mod.Files.Count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static int CountIn(DirectoryInfo folder)
    {
        if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) return int.MinValue / 2;
        var count = 0;
        foreach (var entry in folder.EnumerateFileSystemInfos("*", Everything)) count += entry is DirectoryInfo sub ? CountIn(sub) : 1;
        return count;
    }

    public static string Full(GameInstall game, string relative) => Path.Combine(game.RootPath, relative.Replace('/', Path.DirectorySeparatorChar));
    private string Full(string relative) => Full(_game, relative);
    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];
}
