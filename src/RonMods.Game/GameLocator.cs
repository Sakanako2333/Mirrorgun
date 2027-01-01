using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>Finds the Steam copy of Ready or Not, tells whether it runs, and starts it.</summary>
public sealed class GameLocator : IGameLocator
{
    // Sources disagree on the executable (ReadyOrNot, ReadyOrNot-Win64-Shipping, ReadyOrNotSteam-Win64-Shipping).
    private const string ProcessNamePrefix = "ReadyOrNot";
    private static readonly string LaunchUrl = $"steam://rungameid/{GameFolders.SteamAppId}";
    private static readonly string VerifyUrl = $"steam://validate/{GameFolders.SteamAppId}";
    private static readonly string PaksBelowRoot = GameFolders.Paks.Replace('/', Path.DirectorySeparatorChar);

    private readonly IAppPaths _paths;
    private readonly HostSystem _host;
    private readonly string? _forcedGameFolder;

    public GameLocator(IAppPaths paths)
        : this(paths, HostSystem.Current)
    {
    }

    internal GameLocator(IAppPaths paths, HostSystem host)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
        _host = host;
        _forcedGameFolder = host.OverridePath(HostSystem.GameVariable);
    }

    /// <summary>
    /// Opens a URL with the system shell. Replace it in tests so that nothing is ever started. The built-in one
    /// refuses to run off Windows and while RONMODS_GAME or RONMODS_LOCALAPPDATA redirect the game folders.
    /// </summary>
    public Action<string>? ShellOpen { get; init; }

    public GameInstall? Detect()
    {
        // Read again at this point: a variable set after construction must still keep a test away from the real game.
        var forced = _forcedGameFolder ?? _host.OverridePath(HostSystem.GameVariable);
        if (forced is not null) return FromForcedFolder(forced);
        // A sandboxed run must never scan the host's Steam registry or libraries.
        if (_paths.OnlyInside is not null) return null;

        foreach (var steamRoot in SteamRoots())
        {
            foreach (var library in SteamFiles.Libraries(steamRoot, _host))
            {
                if (FromLibrary(library) is { } install) return install;
            }
        }

        // Steam also registers each installed game with Windows, which still works when its library list is damaged.
        // Mod files outlive an uninstall, so a folder alone is not enough here: Steam's manifest must be beside it.
        foreach (var folder in UninstallLocations())
        {
            if (FindGameRoot(folder) is { } root && ManifestFor(root) is { } manifest) return Describe(root, manifest);
        }

        return null;
    }

    public GameInstall? FromFolder(string folder)
    {
        // What Detect returned for the variable must be accepted again when it comes back from the settings.
        var forced = _forcedGameFolder ?? _host.OverridePath(HostSystem.GameVariable);
        var normalized = PathText.Normalize(folder);
        if (forced is not null && MayLook(normalized) && IsSameOrInside(normalized, forced) && Directory.Exists(normalized!)) return FromForcedFolder(forced);

        return FindGameRoot(folder) is { } root ? Describe(root, ManifestFor(root)) : null;
    }

    public bool IsGameRunning() =>
        _host.RunningProcessNames().Any(name => name.StartsWith(ProcessNamePrefix, StringComparison.OrdinalIgnoreCase));

    /// <exception cref="InvalidOperationException">The game was not started; the message (Chinese) says why.</exception>
    public void Launch() => Open(LaunchUrl, Tr("启动游戏"));

    /// <exception cref="InvalidOperationException">Steam was not asked; the message (Chinese) says why.</exception>
    public void VerifyFiles() => Open(VerifyUrl, Tr("验证游戏文件"));

    private void Open(string url, string purpose)
    {
        if (ShellOpen is { } replaced) replaced(url);
        else _host.ShellOpen(url, purpose);
    }

    /// <summary>
    /// The variable names the game folder itself: it is used exactly as given, even when it does not look like the
    /// game, and folders above it are not considered. Tests rely on getting back the folder they made.
    /// </summary>
    private GameInstall? FromForcedFolder(string folder)
    {
        if (!MayLook(PathText.Normalize(folder)) || !Directory.Exists(folder)) return null;
        var manifest = ManifestFor(folder);
        return new GameInstall(folder, _paths.GameLocalAppData, manifest?.BuildId, manifest?.LastUpdated);
    }

    private GameInstall? FromLibrary(string library)
    {
        var steamApps = Path.Combine(library, "steamapps");
        if (SteamFiles.ReadManifest(steamApps, _host) is not { } manifest) return null;

        // Steam keeps the manifest of a game whose folder is gone (deleted by hand, or still queued for download).
        return InstallFolder(steamApps, manifest) is { } root && LooksLikeGame(root) ? Describe(root, manifest) : null;
    }

    private GameInstall Describe(string root, AppManifest? manifest) =>
        new(PathText.TrueCase(root), _paths.GameLocalAppData, manifest?.BuildId, manifest?.LastUpdated);

    /// <summary>Steam's manifest for a game folder below steamapps\common; null when there is none, or it is about another folder.</summary>
    private AppManifest? ManifestFor(string root)
    {
        var normalized = PathText.Normalize(root);
        if (!MayLook(normalized)) return null;
        var common = Path.GetDirectoryName(normalized);
        if (!string.Equals(Path.GetFileName(common), "common", StringComparison.OrdinalIgnoreCase)) return null;
        var steamApps = Path.GetDirectoryName(common);
        if (string.IsNullOrEmpty(steamApps) || !MayLook(PathText.Normalize(steamApps)) || SteamFiles.ReadManifest(steamApps, _host) is not { } manifest) return null;
        return string.Equals(InstallFolder(steamApps, manifest), normalized, StringComparison.OrdinalIgnoreCase) ? manifest : null;
    }

    public string TempFolder => _paths.OnlyInside is { } only ? Path.Combine(only, "Temp") : _host.TempFolder;

    public bool IsKnownToSteam(GameInstall game) => ManifestFor(game.RootPath) is not null;

    public IReadOnlySet<string>? OriginalFiles(GameInstall game)
    {
        var root = PathText.Normalize(game.RootPath);
        if (root is null || !MayLook(root)) return null;
        // While it is being updated some files are of the old version and some of the new one.
        if (ManifestFor(root) is not { Depots.Count: > 0, IsSettled: true } manifest) return null;
        // Beside the program of Steam. Some keep it in the library with the game.
        var library = PathText.Normalize(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(root))));
        var roots = _paths.OnlyInside is not null
            ? (MayLook(library) ? [library!] : Array.Empty<string>())
            : SteamRoots().Concat(library is not null ? [library] : []);
        var caches = roots.Select(f => Path.Combine(f, "depotcache")).ToList();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (depot, version) in manifest.Depots)
        {
            if (caches.Select(c => DepotManifest.ReadFiles(Path.Combine(c, $"{depot}_{version}.manifest"), depot, version)).FirstOrDefault(f => f is not null) is not { } part) return null;
            files.UnionWith(part);
        }
        // Whatever else it is a list of, not this game: its paks and its program would be missing.
        return files.Any(f => f.StartsWith(GameFolders.Paks + "/", StringComparison.OrdinalIgnoreCase) && StockNames.IsStockPak(Path.GetFileName(f)))
            && files.Any(f => IsGameExecutable(Path.GetFileName(f))) ? files : null;
    }

    private static string? InstallFolder(string steamApps, AppManifest manifest) =>
        PathText.Normalize(Path.Combine(steamApps, "common", manifest.InstallDir ?? SteamFiles.DefaultInstallDir));

    /// <summary>The folder itself, or the nearest one above it, that holds the game. Null for anything else.</summary>
    private string? FindGameRoot(string? folder)
    {
        var current = PathText.Normalize(folder);
        if (!MayLook(current) || !Directory.Exists(current)) return null;
        for (; current is not null && MayLook(current); current = Path.GetDirectoryName(current))
        {
            if (LooksLikeGame(current) && (ManifestFor(current) is not null || HasGameFiles(current))) return current;
        }

        return null;
    }

    // Asked before the disk is: a folder that is not to be used is not looked at either.
    private bool MayLook(string? path) => !string.IsNullOrEmpty(path) && (_paths.OnlyInside is not { } only || (PathText.Normalize(only) is { } root && IsSameOrInside(path, root)));

    private static bool LooksLikeGame(string folder) => Directory.Exists(Path.Combine(folder, PaksBelowRoot));

    /// <summary>
    /// An unpacked mod and what is left after uninstalling the game have the same folders as the game itself. Only
    /// the game brings its own paks or its executable.
    /// </summary>
    private static bool HasGameFiles(string root)
    {
        var binaries = Path.Combine(root, GameFolders.Binaries.Replace('/', Path.DirectorySeparatorChar));
        return HasFile(Path.Combine(root, PaksBelowRoot), name => GameFiles.IsPak(name) && GameFiles.HasStockName(name))
            || HasFile(root, IsGameExecutable)
            || HasFile(binaries, IsGameExecutable);
    }

    private static bool IsGameExecutable(string name) =>
        name.StartsWith(ProcessNamePrefix, StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    private static bool HasFile(string folder, Func<string, bool> matches)
    {
        try
        {
            return Directory.EnumerateFiles(folder).Any(file => matches(Path.GetFileName(file)));
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return false;
        }
    }

    private static bool IsSameOrInside(string? path, string folder)
    {
        if (path is null) return false;
        var prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private IEnumerable<string> SteamRoots()
    {
        string?[] candidates =
        [
            _host.ReadRegistryString(RegistryRoot.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            _host.ReadRegistryString(RegistryRoot.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            _host.ReadRegistryString(RegistryRoot.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
            DefaultSteamFolder("ProgramFiles(x86)"),
            DefaultSteamFolder("ProgramFiles"),
        ];
        return candidates.Select(PathText.Normalize).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private string? DefaultSteamFolder(string variable) =>
        _host.GetEnvironmentVariable(variable) is { Length: > 0 } programs ? Path.Combine(programs, "Steam") : null;

    private IEnumerable<string> UninstallLocations()
    {
        var key = $@"Microsoft\Windows\CurrentVersion\Uninstall\Steam App {GameFolders.SteamAppId}";
        foreach (var software in new[] { @"SOFTWARE\", @"SOFTWARE\WOW6432Node\" })
        {
            if (_host.ReadRegistryString(RegistryRoot.LocalMachine, software + key, "InstallLocation") is { Length: > 0 } folder)
                yield return folder;
        }
    }
}
