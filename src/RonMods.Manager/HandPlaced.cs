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
        AddPaks(GameFolders.Paks, isRoot: true);
        foreach (var layout in Enum.GetValues<Ue4ssLayout>()) AddScripts(Ue4ssPaths.ModsRoot(layout));
    }

    public static bool IsPak(string path) => path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase);
    public static bool IsPakSwitchedOff(string path) => path.EndsWith(".pak" + Off, StringComparison.OrdinalIgnoreCase);
    /// <summary>The path with which the file works.</summary>
    public static string SwitchedOn(string path) => IsPakSwitchedOff(path) ? path[..^Off.Length] : path;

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
    private void AddLoose(IReadOnlyList<HandPlacedFile> files, bool inPaks = false)
    {
        foreach (var pak in files.Where(f => IsPak(f.Path) || IsPakSwitchedOff(f.Path)))
        {
            var path = SwitchedOn(pak.Path);
            if (_ours.Contains(pak.Path) || (inPaks && StockNames.IsStockPak(NameOf(path)))) continue;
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
        var off = files.Where(f => IsPakSwitchedOff(f.Path)).ToList();
        // The player added something to a folder of ours: that says nothing about the rest of it.
        if (!files.Any(f => IsPak(f.Path)) || files.Any(f => _ours.Contains(f.Path)))
        {
            foreach (var group in files.GroupBy(f => f.Path[..f.Path.LastIndexOf('/')])) AddLoose([.. group]);
            return;
        }
        foreach (var pak in off) AddLoose([pak]);
        Mods.Add(new(HandPlacedKind.Pak, NameOf(folder), folder, [.. files.Except(off)]) { IsWholeFolder = complete && off.Count == 0 });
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
            // What UE4SS starts. A folder without either is no script, whoever made it.
            if (!complete || !(Has("Scripts/main.lua") || Has("dlls/main.dll"))) continue;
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
        var complete = depth < MaxDepth;
        if (complete)
            foreach (var sub in folders) complete &= Collect(sub, into, depth + 1);
        return complete && Unread.Count == before;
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

    /// <summary>The files of a mod as they are now; null when one is gone, or when its folder has others.</summary>
    public static bool IsAsSeen(GameInstall game, HandPlacedMod mod)
    {
        try
        {
            foreach (var file in mod.Files)
                if (new FileInfo(Full(game, file.Path)) is not { Exists: true } now || now.Length != file.Size || now.LastWriteTimeUtc.Ticks != file.Written) return false;
            return !mod.IsWholeFolder || Directory.EnumerateFiles(Full(game, mod.Place), "*", new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = true }).Count() == mod.Files.Count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static string Full(GameInstall game, string relative) => Path.Combine(game.RootPath, relative.Replace('/', Path.DirectorySeparatorChar));
    private string Full(string relative) => Full(_game, relative);
    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];
}
