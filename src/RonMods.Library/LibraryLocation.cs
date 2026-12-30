using System.Text.Json;
using System.Text.Json.Serialization;
using RonMods.Contracts;

namespace RonMods.Library;

/// <summary>ronmods-library.json in the library root: proof that the folder was created by this program.</summary>
internal sealed class LibraryMarkerFile
{
    [JsonPropertyName("format")] public int Format { get; set; }
    [JsonPropertyName("libraryId")] public Guid LibraryId { get; set; }
    [JsonPropertyName("note")] public string? Note { get; set; }
}

/// <summary>library-location.json in the data folder: where the library was last used, in case settings.json is lost.</summary>
internal sealed class LibraryPointerFile
{
    [JsonPropertyName("format")] public int Format { get; set; }
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("libraryId")] public Guid? LibraryId { get; set; }
}

/// <param name="Id">Null when the marker exists but cannot be read.</param>
internal readonly record struct LibraryMarker(bool Exists, Guid? Id);

internal static class LibraryLocation
{
    public const string MarkerFileName = "ronmods-library.json";
    public const string SubFolderName = IAppPaths.LibraryFolderName;

    // Files Explorer and Finder drop into any folder; a folder holding only these is still "empty".
    private static readonly HashSet<string> Ignorable = new(StringComparer.OrdinalIgnoreCase) { "desktop.ini", "Thumbs.db", ".DS_Store" };

    public static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public static LibraryMarker ReadMarker(string root)
    {
        var path = Path.Combine(root, MarkerFileName);
        try
        {
            if (!File.Exists(path)) return default;
            var file = JsonSerializer.Deserialize(File.ReadAllBytes(path), StoreJsonContext.Readable.LibraryMarkerFile);
            return new LibraryMarker(true, file is { LibraryId: var id } && id != Guid.Empty ? id : null);
        }
        catch (JsonException) { return new LibraryMarker(true, null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return File.Exists(path) ? new LibraryMarker(true, null) : default; }
    }

    /// <summary>Only ever called for a folder that does not exist or is empty.</summary>
    public static Guid CreateWithMarker(string root, DiskRetry retry)
    {
        Directory.CreateDirectory(root);
        var id = Guid.NewGuid();
        var file = new LibraryMarkerFile { Format = StoreFormat.Current, LibraryId = id, Note = Tr("Mirrorgun 的 Mod 库。请不要删除或修改这个文件。") };
        AtomicFile.Write(Path.Combine(root, MarkerFileName), JsonSerializer.SerializeToUtf8Bytes(file, StoreJsonContext.Readable.LibraryMarkerFile), null, retry);
        return id;
    }

    public static bool IsMissingOrEmpty(string folder)
    {
        if (File.Exists(folder)) return false;
        if (!Directory.Exists(folder)) return true;
        return new DirectoryInfo(folder).EnumerateFileSystemInfos().All(IsIgnorable);
    }

    /// <summary>A folder of such a name is somebody's, with whatever is in it.</summary>
    private static bool IsIgnorable(FileSystemInfo entry) => entry is FileInfo && Ignorable.Contains(entry.Name);

    /// <summary>
    /// Takes away a folder for which <see cref="IsMissingOrEmpty"/> is true. Never recursive: what somebody puts there in this moment stays,
    /// and the folder with it.
    /// </summary>
    /// <exception cref="IOException">Something came into it.</exception>
    public static void DeleteEmpty(string folder)
    {
        var info = new DirectoryInfo(folder);
        if (!info.Exists) return;
        if (!SafeFolders.IsLink(info))
        {
            foreach (var entry in info.EnumerateFileSystemInfos().Where(IsIgnorable).ToList())
            {
                entry.Attributes &= ~FileAttributes.ReadOnly;
                entry.Delete();
            }
        }
        info.Delete();
    }

    public static bool IsDriveRoot(string path) => SafeFolders.SamePath(path, Path.GetPathRoot(Path.GetFullPath(path)) ?? path);

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or somewhere below it.</summary>
    public static bool IsInside(string path, string folder)
    {
        var child = Full(path);
        var parent = Full(folder);
        if (SafeFolders.SamePath(child, parent)) return true;
        var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
        return child.StartsWith(prefix, SafeFolders.PathComparison);
    }

    /// <summary>
    /// Turns the folder the player picked into the folder that is used. A folder that is ours (marker), empty or not
    /// there yet is used as it is. Any other folder, and every drive root, only gets a folder of ours inside
    /// it, so the player's own files are never mixed with, mistaken for, or cleaned up as library content.
    /// </summary>
    /// <param name="onlyInside">See <see cref="IAppPaths.OnlyInside"/>.</param>
    /// <exception cref="InvalidOperationException">The place cannot be used; the message says why. Nothing was created.</exception>
    public static string Resolve(string chosen, string? gameRoot, string saveRoot, string? onlyInside, out LibraryMarker marker)
    {
        if (onlyInside is not null && !IsInside(chosen, onlyInside))
            throw new InvalidOperationException(Trf($"这是测试包，只能使用 {onlyInside} 里面的文件夹。没有使用 {chosen}，文件没有动。")).ForPlayer();
        var root = Full(chosen);
        marker = ReadMarker(root);
        if (IsDriveRoot(root) || (!marker.Exists && !IsMissingOrEmpty(root)))
        {
            // Directly on a drive "Library" says nothing (and is a system folder on a Mac), so there it is the same place as the default.
            root = IsDriveRoot(root) ? Path.Combine(root, "Mirrorgun", SubFolderName) : Path.Combine(root, SubFolderName);
            marker = ReadMarker(root);
            if (!marker.Exists && !IsMissingOrEmpty(root))
                throw new InvalidOperationException(Trf($"{chosen} 里已经有一个不是由管理器创建的 {SubFolderName} 文件夹，里面有别的文件，所以没有使用这个位置，文件没有动。请选择别的文件夹，或新建一个空文件夹。")).ForPlayer();
        }
        foreach (var (name, place) in new[] { (Tr("游戏文件夹"), gameRoot), (Tr("游戏的存档和配置文件夹"), saveRoot) })
        {
            if (string.IsNullOrWhiteSpace(place) || !Path.IsPathFullyQualified(place)) continue;
            if (IsInside(root, place))
                throw new InvalidOperationException(Trf($"Mod 库不能放在{name}（{place}）里面：Steam 校验或游戏更新可能会动里面的文件。没有使用这个位置，文件没有动。请选择别的文件夹。")).ForPlayer();
            if (IsInside(place, root))
                throw new InvalidOperationException(Trf($"{root} 里面包含{name}，不能直接当作 Mod 库。没有使用这个位置，文件没有动。请选择别的文件夹。")).ForPlayer();
        }
        return root;
    }
}
