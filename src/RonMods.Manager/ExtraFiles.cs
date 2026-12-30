using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Everything in the game folder that does not belong to the original game. Steam puts back what is missing of the game, so when in doubt a file is
/// extra. What Steam cannot put back is never listed: the library, the program itself, saves, and what lies behind a link. Only reads.
/// </summary>
internal sealed class ExtraFiles
{
    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };
    /// <summary>Where mods are put. Without the list of the original files nothing is looked for in other places: nobody has a reason to put anything there.</summary>
    private static readonly string[] ModPlaces = [GameFolders.Paks, GameFolders.VoiceMod, GameFolders.Fmod, GameFolders.Movies, GameFolders.Binaries, GameConfigPaths.Root];

    private static readonly string[] PakParts = [".pak", ".utoc", ".ucas", ".sig"];

    private readonly GameInstall _game;
    private readonly IReadOnlySet<string>? _originals;
    private readonly HashSet<string> _originalFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _steamRepairs;
    private readonly HashSet<string> _ours;
    private readonly List<string> _ourPlaces;
    private readonly List<string> _protected;
    private readonly string? _program;

    /// <summary>Relative to the game folder. A link to a folder ends with '/'.</summary>
    public List<string> Files { get; } = [];
    /// <summary>The same for people: a folder with nothing else in it is one entry.</summary>
    public List<ExtraEntry> Entries { get; } = [];
    public List<string> Unread { get; } = [];
    /// <summary>Links that take the place of a folder of the game.</summary>
    public List<string> Links { get; } = [];
    public long Size => Entries.Sum(e => e.Size);

    /// <param name="originals">See <see cref="IGameLocator.OriginalFiles"/>.</param>
    /// <param name="steamRepairs">False: nobody would bring back an original file that was deleted by mistake, so only what is certainly extra is listed.</param>
    /// <param name="protectedFolders">Full paths.</param>
    public ExtraFiles(GameInstall game, IReadOnlySet<string>? originals, bool steamRepairs, IReadOnlySet<InstallTarget> managed, IEnumerable<string> protectedFolders, string? program)
    {
        (_game, _originals, _steamRepairs, _program) = (game, originals, steamRepairs, program);
        _ours = managed.Where(t => t.Root == TargetRoot.Game).Select(t => t.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _ourPlaces = PlacesOf(managed);
        var root = Trimmed(game.RootPath);
        // Whoever has the program in the game folder itself has only the library beside it to lose, and that is a folder of its own.
        _protected = [.. protectedFolders.Select(Trimmed).Where(f => !IsAtOrBelow(root, f))];
        foreach (var file in originals ?? new HashSet<string>())
            for (var at = file.LastIndexOf('/'); at > 0 && _originalFolders.Add(file[..at]);) at = file.LastIndexOf('/', at - 1);

        if (originals is not null) Entries.AddRange(Look(string.Empty, true).Entries);
        else
        {
            foreach (var place in ModPlaces)
                if (IsReached(place)) Entries.AddRange(Look(place, true).Entries);
            // Loaders and their settings are put beside the program of the game, which is in the top folder as well.
            Entries.AddRange(Look(string.Empty, false).Entries);
        }
    }

    /// <summary>
    /// What our mods, UE4SS and the like write while the game runs. It leaves the game together with them and is kept, so it is not somebody else's.
    /// Folders end with '/'.
    /// </summary>
    public static List<string> PlacesOf(IReadOnlySet<InstallTarget> managed)
    {
        var places = new List<string>();
        foreach (var target in managed)
            if (Ue4ssPaths.PathInModFolder(target) is { } inside && Ue4ssPaths.ModFolder(target) is { } name && !Ue4ssPaths.BundledFolders.Contains(name)) places.Add(target.RelativePath[..^inside.Length]);
        foreach (var layout in Enum.GetValues<Ue4ssLayout>())
            if (managed.Contains(Ue4ssChoice.Dll(layout))) places.AddRange(Ue4ssPaths.RuntimeFiles(layout));
        if (managed.Contains(InstallTarget.Create(TargetRoot.Game, ReShadePaths.Dll))) places.AddRange([ReShadePaths.Settings, ReShadePaths.Log]);
        if (managed.Contains(InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll))) places.AddRange([RonbankPaths.Settings, RonbankPaths.Log]);
        return [.. places.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    public static bool IsIn(string path, IReadOnlyList<string> places) =>
        places.Any(p => p.EndsWith('/') ? path.StartsWith(p, StringComparison.OrdinalIgnoreCase) : path.Equals(p, StringComparison.OrdinalIgnoreCase));

    private static string Trimmed(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    private static bool IsAtOrBelow(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <returns>What is extra in there, as few entries as possible, and whether there is nothing else.</returns>
    private (List<ExtraEntry> Entries, bool IsAll) Look(string folder, bool deep)
    {
        var entries = new List<ExtraEntry>();
        var isAll = true;
        FileSystemInfo[] found;
        try { found = new DirectoryInfo(Full(folder)) is { Exists: true } there ? [.. there.EnumerateFileSystemInfos("*", Everything).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Unread.Add(folder);
            return (entries, false);
        }
        foreach (var entry in found)
        {
            var path = folder.Length == 0 ? entry.Name : folder + "/" + entry.Name;
            var isFolder = (entry.Attributes & FileAttributes.Directory) != 0;
            if (IsKept(entry.FullName)) isAll = false;
            else if (isFolder && (entry.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                if (deep && !IsPlaceOfTheGame(path)) Add(path + "/", 0);
                else
                {
                    isAll = false;
                    if (deep) Links.Add(path);
                }
            }
            else if (isFolder)
            {
                if (!deep) continue;
                var (below, all) = IsSaves(path) ? ([], false) : Look(path, true);
                isAll &= all;
                if (all && below.Count > 0) entries.Add(new(path + "/", below.Sum(b => b.Files), below.Sum(b => b.Size)));
                else entries.AddRange(below);
            }
            else if (IsOriginal(path) || _ours.Contains(path) || IsIn(path, _ourPlaces)) isAll = false;
            else Add(path, ((FileInfo)entry).Length);

            void Add(string file, long size)
            {
                Files.Add(file);
                entries.Add(new(file, 1, size));
            }
        }
        return (entries, isAll);
    }

    private bool IsKept(string full) => full.Equals(_program, StringComparison.OrdinalIgnoreCase) || _protected.Any(f => IsAtOrBelow(full, f));

    /// <summary>The game keeps them elsewhere. Should there be any here all the same, nobody could bring them back.</summary>
    private static bool IsSaves(string folder) => PersonalFolders.Any(p => folder.Equals(p, StringComparison.OrdinalIgnoreCase) || folder.EndsWith("/" + p, StringComparison.OrdinalIgnoreCase));
    private static readonly string[] PersonalFolders = ["Saved/SaveGames", "Saved/Config"];

    private bool IsPlaceOfTheGame(string folder) => _originals is not null ? _originalFolders.Contains(folder)
        : ModPlaces.Any(p => p.Equals(folder, StringComparison.OrdinalIgnoreCase) || p.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)) && !folder.Equals(GameFolders.VoiceMod, StringComparison.OrdinalIgnoreCase);

    private bool IsOriginal(string path)
    {
        var slash = path.LastIndexOf('/');
        var (folder, name) = (slash < 0 ? string.Empty : path[..slash], path[(slash + 1)..]);
        bool Is(string place) => folder.Equals(place, StringComparison.OrdinalIgnoreCase);
        if (_originals is not null) return _originals.Contains(path);
        if (Is(GameFolders.Paks) && StockNames.IsStockPak(name) && PakParts.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)) return true;
        if (name.StartsWith("ReadyOrNot", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return true;
        if (Is(GameFolders.Binaries) && GameDllPaths.IsOfTheGame(name)) return true;
        if (_steamRepairs) return false;
        return folder.Length == 0 || Is(GameFolders.Fmod) || Is(GameFolders.Movies) || path.StartsWith(GameConfigPaths.Root + "/", StringComparison.OrdinalIgnoreCase)
            || (Is(GameFolders.Binaries) && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
    }

    private bool IsReached(string folder)
    {
        for (var path = folder; path.Length > 0; path = path.Contains('/') ? path[..path.LastIndexOf('/')] : string.Empty)
        {
            if (new DirectoryInfo(Full(path)) is not { Exists: true } there || (there.Attributes & FileAttributes.ReparsePoint) == 0) continue;
            if (!Links.Contains(path)) Links.Add(path);
            return false;
        }
        return true;
    }

    private string Full(string relative) => relative.Length == 0 ? _game.RootPath : Path.Combine(_game.RootPath, relative.Replace('/', Path.DirectorySeparatorChar));
}
