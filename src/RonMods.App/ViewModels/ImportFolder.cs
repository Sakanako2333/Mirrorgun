using System.Text.RegularExpressions;
using RonMods.Ui;

namespace RonMods.App.ViewModels;

/// <summary>
/// A folder that was dropped is one mod, unless there are archives in it: then it is most likely where somebody keeps downloads, and as one mod
/// nothing in the archives would be of any use. What is in it is listed, and the player says what it is. Only reads names and sizes.
/// </summary>
public static partial class ImportFolder
{
    /// <summary>With one of these a folder or a loose file can be a mod. Anything else is listed too, only not ticked.</summary>
    private static readonly string[] OfMods = [".pak", ".utoc", ".ucas", ".bank", ".mp4", ".ogg", ".csv", ".sav", ".lua", ".dll", ".asi", ".ini", ".fx", ".fxh"];
    private static readonly string[] Junk = ["desktop.ini", "Thumbs.db", ".DS_Store"];

    // All parts of a set are one archive, and the reader finds the others from any of them.
    [GeneratedRegex(@"\.part0*(?:[2-9]|[1-9]\d+)\.rar$|\.r\d\d$|\.(?:7z|zip)\.(?!001$)\d{3}$|\.z\d\d$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LaterVolume();
    [GeneratedRegex(@"\.(?:7z|zip)\.001$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FirstVolume();

    private sealed record Found(List<FolderPart> Parts, List<FileInfo> Files);

    /// <returns>Null when there is no archive in it.</returns>
    public static FolderParts? Look(string folder, CancellationToken ct)
    {
        var unread = new List<string>();
        var found = Look(new DirectoryInfo(folder), string.Empty, unread, ct);
        return found.Parts.Any(p => p.Kind == FolderPartKind.Archive) ? new FolderParts(folder, found.Parts, unread) : null;
    }

    private static Found Look(DirectoryInfo folder, string prefix, List<string> unread, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var parts = new List<FolderPart>();
        var all = new List<FileInfo>();
        var loose = new List<FileInfo>();
        FileSystemInfo[] children;
        try { children = [.. folder.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            unread.Add(prefix.Length == 0 ? folder.FullName : prefix.TrimEnd(Path.DirectorySeparatorChar));
            return new([], []);
        }
        foreach (var child in children)
        {
            var name = prefix + child.Name;
            // As when it is imported: nobody follows them.
            if (child.LinkTarget is not null) unread.Add(name);
            else if (child is DirectoryInfo sub)
            {
                var below = Look(sub, name + Path.DirectorySeparatorChar, unread, ct);
                all.AddRange(below.Files);
                if (below.Parts.Any(p => p.Kind == FolderPartKind.Archive)) parts.AddRange(below.Parts);
                else if (below.Files.Count > 0) parts.Add(new(FolderPartKind.Folder, name, [sub.FullName], below.Files.Sum(f => f.Length), below.Files.Count, below.Files.Any(IsOfMod)));
            }
            else
            {
                var file = (FileInfo)child;
                all.Add(file);
                if (ImportGrouping.IsArchive(file.Name) && !LaterVolume().IsMatch(file.Name) || FirstVolume().IsMatch(file.Name)) parts.Add(new(FolderPartKind.Archive, name, [file.FullName], file.Length, 1, true));
                else if (!LaterVolume().IsMatch(file.Name) && !Junk.Contains(file.Name, StringComparer.OrdinalIgnoreCase)) loose.Add(file);
            }
        }

        void AddLoose(IReadOnlyList<FileInfo> files, bool isSuggested)
        {
            if (files.Count > 0) parts.Add(new(FolderPartKind.Loose, prefix + ImportGrouping.DisplayName([.. files.Select(f => f.Name)]), [.. files.Select(f => f.FullName)], files.Sum(f => f.Length), files.Count, isSuggested));
        }
        // A sound or a cache beside paks says that they belong together, as when they are dropped without the folder.
        var paks = loose.Where(f => f.Extension.Equals(".pak", StringComparison.OrdinalIgnoreCase)).ToList();
        if (loose.Except(paks).Any(IsOfMod)) AddLoose(loose, true);
        else
        {
            foreach (var pak in paks) AddLoose([pak], true);
            AddLoose([.. loose.Except(paks)], false);
        }
        return new(parts, all);
    }

    private static bool IsOfMod(FileInfo file) => OfMods.Contains(file.Extension, StringComparer.OrdinalIgnoreCase) && !Junk.Contains(file.Name, StringComparer.OrdinalIgnoreCase);
}
