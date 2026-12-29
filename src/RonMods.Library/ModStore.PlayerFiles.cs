using RonMods.Contracts;

namespace RonMods.Library;

// The folder of a mod is the player's to look into, and some put files of their own there.
public sealed partial class ModStore
{
    public IReadOnlyList<string> AddedFiles(Guid id)
    {
        if (!_loaded) throw NotLoaded();
        if (LibraryProblem is not null || _mods.FirstOrDefault(m => m.Package.Id == id) is not { } stored) return [];
        var folder = ModFolder(stored.Package.FolderName);
        // A folder that is not provably this mod's is never deleted, so there is nothing to ask about.
        if (!Directory.Exists(folder) || SafeFolders.IsLink(folder) || FolderMismatch(folder, stored) is not null) return [];
        return Unlisted(folder, stored.Package.Files, stored.Others);
    }

    /// <summary>What lies in the folder besides these files and our own, relative to it. In a staging folder all of it came with the archive.</summary>
    private static List<string> Unlisted(string folder, IReadOnlyList<ModFile> files, IReadOnlyList<string>? others = null)
    {
        var known = files.Select(f => f.LibraryPath).Concat(others ?? [])
            // The other two are written and removed on the way to it.
            .Concat(new[] { "", ".tmp", ".bak" }.Select(end => StoreFormat.ModMetaFileName + end)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        void Look(DirectoryInfo directory, string prefix)
        {
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                var path = prefix + entry.Name;
                // A link is not followed when the folder is deleted; only the link itself goes.
                if (entry is DirectoryInfo sub && !SafeFolders.IsLink(sub)) Look(sub, path + "/");
                else if (!known.Contains(path)) result.Add(path);
            }
        }
        Look(new DirectoryInfo(folder), string.Empty);
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }
}
