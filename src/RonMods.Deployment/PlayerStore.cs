using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Deployment;

/// <summary>
/// Identity of a file in a script folder, of UE4SS, ronbank or ReShade, the same in both layouts. Folder is also its folder below
/// player-files.
/// </summary>
internal sealed record PlayerKey(string Folder, string Path)
{
    public string Id => $"{Folder}/{Path}".ToUpperInvariant();
}

/// <summary>&lt;state&gt;/player-files/&lt;folder&gt;/index.json. Only a memory aid: files it does not mention are still the player's.</summary>
internal sealed class StoreIndex
{
    public int Version { get; set; } = 1;
    public List<StoreIndexFile> Files { get; set; } = [];
}

/// <param name="Path">For an outdated file the place inside the store folder, beginning with <see cref="PlayerStore.OutdatedFolder"/>.</param>
/// <param name="Original">Hash of the file as the mod brought it, before the player changed it. Null: not from the mod's archive.</param>
/// <param name="Loader">For UE4SS-settings.ini: hash of the UE4SS.dll it was used with.</param>
/// <param name="Found">
/// It was in the game before us, see <see cref="ManifestEntry.Found"/>. Null for files that an older version stored: nobody noted it.
/// </param>
internal sealed record StoreIndexFile(string Path, string? Original, string? Loader, bool? Found = null);

internal static class PlayerStore
{
    /// <summary>Folder name for the files of UE4SS itself.</summary>
    public const string LoaderFolder = "UE4SS";
    public const string SharedFolder = "shared";
    public const string IndexFile = "index.json";
    /// <summary>Changed files that do not fit the installed version, by date.</summary>
    public const string OutdatedFolder = "_旧版"; // zh only
    public const string LogFolder = "_日志"; // zh only
    /// <summary>For a file of a mod whose own name is one of the names used here.</summary>
    private const string EscapeFolder = "_原名"; // zh only
    /// <summary>Inside the folder of a loader: files of a script mod that happens to have the same name.</summary>
    public const string SameNamePrefix = "_mod/";
    public const string SettingsFile = "UE4SS-settings.ini";
    public const string LoaderDll = "UE4SS.dll";

    private static readonly string[] Taken = [IndexFile, IndexFile + ".tmp", OutdatedFolder, LogFolder, EscapeFolder];

    /// <summary>Not for a dll of a mod: only the library's copy of that ever goes into the game.</summary>
    public static bool Keeps(FileKind kind, InstallTarget target) => kind is FileKind.Ue4ssMod or FileKind.Ue4ssCore or FileKind.BankLoader or FileKind.ReShadeCore or FileKind.ReShadePreset or FileKind.GameConfig
        || (kind == FileKind.GameDll && !GameDllPaths.IsCode(target));

    /// <summary>Asked about every installed file, so the target is only made when it matters.</summary>
    public static bool Keeps(ManifestEntry entry) => entry.Kind == FileKind.GameDll ? !GameDllPaths.IsCode(InstallTarget.Create(entry.Root, entry.RelativePath)) : Keeps(entry.Kind, null!);

    public static Ue4ssLayout LayoutOf(InstallTarget target) =>
        target.RelativePath.StartsWith(Ue4ssPaths.Root(Ue4ssLayout.New) + "/", StringComparison.OrdinalIgnoreCase) ? Ue4ssLayout.New : Ue4ssLayout.Old;

    /// <summary>The store folder of a loader that a script folder of this name would share. Null for all other names.</summary>
    private static string? LoaderNamed(string folder) => Same(folder, LoaderFolder) ? LoaderFolder : GameDllPaths.IsStoreFolder(folder) || GameConfigPaths.IsStoreFolder(folder) || ModVersions.IsStoreFolder(folder) ? folder : ProxyLoader.All.FirstOrDefault(l => Same(folder, l.Folder))?.Folder;

    /// <summary>What the player changed belongs to one mod, although others can have a file for the same place.</summary>
    public static bool IsPerMod(FileKind kind) => kind is FileKind.GameDll or FileKind.GameConfig;

    /// <param name="source">The file in the library. It names the mod, see <see cref="IsPerMod"/>.</param>
    /// <param name="version">See <see cref="ModVersions"/>. Null for every mod without versions.</param>
    public static PlayerKey KeyOf(FileKind kind, InstallTarget target, string source, string libraryRoot, string? version) => kind switch
    {
        FileKind.GameDll => new PlayerKey(ModVersions.StoreFolder(FolderOf(kind, target, source, libraryRoot)!, version), GameDllPaths.Inside(target)!),
        FileKind.GameConfig => new PlayerKey(ModVersions.StoreFolder(FolderOf(kind, target, source, libraryRoot)!, version), GameConfigPaths.Inside(target)!),
        FileKind.Ue4ssMod when version is not null && Ue4ssPaths.ModFolder(target) is { } folder => new PlayerKey(ModVersions.StoreFolder(folder, version), Ue4ssPaths.PathInModFolder(target)!),
        _ => KeyOf(kind, target),
    };

    /// <summary>What a version is chosen for, as <see cref="ModVersions.FolderOf"/> names it. Null when there is no such thing for this file.</summary>
    public static string? FolderOf(FileKind kind, InstallTarget target, string source, string libraryRoot) => kind switch
    {
        FileKind.GameDll => GameDllPaths.StoreFolder(ModFolderOf(source, libraryRoot)),
        FileKind.GameConfig => GameConfigPaths.StoreFolder(ModFolderOf(source, libraryRoot)),
        FileKind.Ue4ssMod => Ue4ssPaths.ModFolder(target),
        _ => null,
    };

    /// <summary>&lt;library&gt;/mods/&lt;folder&gt;/... Records may still name an earlier place of the library; then the folder is found by what follows it.</summary>
    private static string ModFolderOf(string source, string libraryRoot)
    {
        var parts = source.Split('/', '\\');
        var start = System.IO.Path.Combine(libraryRoot, "mods") + System.IO.Path.DirectorySeparatorChar;
        if (source.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return source[start.Length..].Split('/', '\\')[0];
        var inGame = Array.FindLastIndex(parts, p => Same(p, "ReadyOrNot"));
        var mods = Array.FindLastIndex(parts, inGame < 0 ? parts.Length - 1 : inGame, p => Same(p, "mods"));
        return mods >= 0 && mods + 1 < parts.Length ? parts[mods + 1] : "mod";
    }

    public static PlayerKey KeyOf(FileKind kind, InstallTarget target)
    {
        if (ProxyLoader.Of(kind) is { } proxy) return new PlayerKey(proxy.Folder, NameOf(Same(target.RelativePath, proxy.Dll) ? proxy.Dll : proxy.Settings));
        if (kind == FileKind.ReShadePreset) return new PlayerKey(ProxyLoader.ReShade.Folder, $"{ReShadePaths.PresetsName}/{NameOf(target.RelativePath)}");
        var modsRoot = Ue4ssPaths.ModsRoot(Ue4ssLayout.New) + "/";
        var inNew = Ue4ssPaths.ToLayout(target, Ue4ssLayout.New).RelativePath;
        var belowMods = inNew.StartsWith(modsRoot, StringComparison.OrdinalIgnoreCase) ? inNew[modsRoot.Length..] : null;
        if (kind == FileKind.Ue4ssMod)
        {
            if (Ue4ssPaths.ModFolder(target) is not { } folder) return new PlayerKey(SharedFolder, belowMods![(SharedFolder.Length + 1)..]);
            var path = Ue4ssPaths.PathInModFolder(target)!;
            return LoaderNamed(folder) is { } shared ? new PlayerKey(shared, SameNamePrefix + path) : new PlayerKey(folder, path);
        }
        if (belowMods is not null) return new PlayerKey(LoaderFolder, "Mods/" + belowMods);
        if (Same(target.RelativePath, Ue4ssPaths.Proxy)) return new PlayerKey(LoaderFolder, "dwmapi.dll");
        var inRoot = target.RelativePath[(Ue4ssPaths.Root(LayoutOf(target)).Length + 1)..];
        return new PlayerKey(LoaderFolder, Same(inRoot, "dwmapi.dll") ? "ue4ss/" + inRoot : inRoot);
    }

    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    /// <summary>A preset is no settings file: a new version of the mod brings a new one, and the player's belongs to the old.</summary>
    public static bool IsPreset(PlayerKey key) => key.Folder == ProxyLoader.ReShade.Folder && key.Path.StartsWith(ReShadePaths.PresetsName + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>What the keys of all files in one folder below Mods begin with. The store folder comes first.</summary>
    public static (string Folder, string Prefix) KeysOf(string modFolder, bool ofLoader, string? version = null) =>
        version is not null ? (ModVersions.StoreFolder(modFolder, version), "") : ofLoader ? (LoaderFolder, $"Mods/{modFolder}/") : LoaderNamed(modFolder) is { } shared ? (shared, SameNamePrefix) : (modFolder, "");

    /// <summary>Where a file lies inside its store folder.</summary>
    public static string ToStored(string path) => Taken.Contains(path.Split('/')[0], StringComparer.OrdinalIgnoreCase) ? $"{EscapeFolder}/{path}" : path;

    /// <summary>Null for the names used here (index, outdated files, logs).</summary>
    public static string? FromStored(string stored)
    {
        if (stored.StartsWith(EscapeFolder + "/", StringComparison.OrdinalIgnoreCase)) return stored[(EscapeFolder.Length + 1)..];
        return Taken.Contains(stored.Split('/')[0], StringComparer.OrdinalIgnoreCase) ? null : stored;
    }

    public static bool IsLoaderDll(FileKind kind, InstallTarget target) =>
        kind == FileKind.Ue4ssCore && KeyOf(kind, target) is { } key && Same(key.Path, LoaderDll);

    /// <summary>Settings: the player's version is right for every version of the mod or loader.</summary>
    public static bool IsEditable(FileKind kind, InstallTarget target) => kind switch
    {
        FileKind.GameConfig => true,
        FileKind.GameDll => GameDllPaths.IsPlayerEditable(target),
        _ => Ue4ssPaths.IsPlayerEditable(target) || ProxyLoader.IsSettings(target),
    };

    public static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// All files below a folder. Does not enter links: what they point to is somewhere else on the disk.
    /// Folders are added parents first.
    /// </summary>
    public static List<(string Path, FileStat Stat)> Walk(IFileSystem fs, string folder, List<string>? folders = null, List<string>? links = null)
    {
        var files = new List<(string, FileStat)>();
        void Enter(string directory)
        {
            foreach (var child in fs.ListChildren(directory).Order(StringComparer.OrdinalIgnoreCase))
            {
                if (fs.Stat(child) is not { } stat) continue;
                if (stat.IsLink) links?.Add(child);
                else if (stat.IsDirectory)
                {
                    folders?.Add(child);
                    Enter(child);
                }
                else files.Add((child, stat));
            }
        }
        if (fs.Stat(folder) is { IsDirectory: true, IsLink: false }) Enter(folder);
        return files;
    }

    /// <summary>A missing index is an empty one: then no changed code is taken for current. Null when it is damaged: what it said is lost.</summary>
    public static StoreIndex? LoadIndex(IFileSystem fs, string path)
    {
        if (fs.ReadAll(path) is not { } data) return new StoreIndex();
        try
        {
            var index = JsonSerializer.Deserialize(data, StateJson.Default.StoreIndex);
            if (index?.Files is null || index.Files.Any(f => f?.Path is null)) return null;
            return index;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
