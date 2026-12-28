using RonMods.Contracts;

namespace RonMods.App;

internal sealed record VortexFiles(IReadOnlyList<ModFile> Files, IReadOnlyList<PakInfo> Paks)
{
    internal static Dictionary<string, VortexFiles> Scan(VortexSnapshot snapshot)
    {
        Dictionary<string, VortexFiles> result = [];
        var root = snapshot.Staging;
        if (root == null || !Path.IsPathFullyQualified(root) || !char.IsAsciiLetter(root[0]) || root[1] != ':') return result;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        var reader = new Paks.PakReader();
        var analyzer = new Analysis.PackageAnalyzer();
        foreach (var mod in snapshot.Mods)
        {
            if (!SafePath.TryNormalize(mod.Folder, out var folder, out _) || folder.Contains('/')) continue;
            try
            {
                var dir = new DirectoryInfo(Path.Combine(root, folder));
                if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var entries = dir.EnumerateFiles("*", options)
                    .Select(f => new PackageEntry(Path.GetRelativePath(dir.FullName, f.FullName).Replace('\\','/'), f.Length))
                    .Where(e => SafePath.TryNormalize(e.Path, out _, out _)).ToList();
                var analysis = analyzer.Analyze(new(mod.Id, entries, []));
                var files = analysis.Files.Select(f => new ModFile(f.SourcePath, f.Kind, f.Target, f.Size, true)).ToList();
                var paks = entries.Where(e => e.Path.EndsWith(".pak", StringComparison.OrdinalIgnoreCase))
                    .Select(e => reader.Read(Path.Combine(dir.FullName, e.Path), CancellationToken.None)).ToList();
                result[mod.Id] = new(files, paks);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException) { }
        }
        return result;
    }

    internal static ConflictReport Conflicts(List<ModRow> rows, Dictionary<Guid,VortexMod> mods, Dictionary<string,VortexFiles> files)
    {
        List<DesiredFile> desired = [];
        List<MountedPak> mounted = [];
        foreach (var row in rows.Where(r => r.Enabled))
        {
            var package = row.Mod;
            var mod = mods[package.Id];
            if (!files.TryGetValue(mod.Id, out var scan)) continue;
            foreach (var f in package.InstallFiles.Where(f => f.Kind != FileKind.Pak))
                desired.Add(new(package.Id, package.Name, f.LibraryPath, f.Target!, f.Kind, f.Size));
            foreach (var pak in scan.Paks)
                mounted.Add(new(package.Id, package.Name, $"ReadyOrNot/Content/Paks/~mods/{row.Order:D6}/{Path.GetFileName(pak.FilePath)}", pak));
        }
        return new Paks.ConflictDetector(new Paks.PakPriority()).Detect(desired, mounted);
    }
}
