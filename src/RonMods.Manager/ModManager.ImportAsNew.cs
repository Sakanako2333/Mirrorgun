using RonMods.Contracts;

namespace RonMods.Manager;

// Files that another manager has in the game as a mod of its own. Names and numbers only suggest that two mods are the same, and a wrong guess
// would leave one of them behind, so here nothing but the content counts.
public sealed partial class ModManager
{
    public Task<IImportSession> BeginImportAsNewAsync(string folder, CancellationToken ct) => BeginImport([folder], asNew: true, ct);

    /// <summary>Where a file of the package lies: in the one folder that was given, or beside it when it is one of several files and folders.</summary>
    private static string InSources(IReadOnlyList<string> sources, string path)
    {
        if (sources is [var only]) return Directory.Exists(only) ? InStaging(only, path) : only;
        var top = path.Split('/')[0];
        var source = sources.First(s => Path.GetFileName(Path.TrimEndingDirectorySeparator(s)) == top);
        return path.Length == top.Length ? source : InStaging(source, path[(top.Length + 1)..]);
    }

    /// <summary>What this is most like, without the mods it could only update. Those it may be a patch for stay: that is worth asking.</summary>
    private ImportMatch CompareAsNew(string[] sources, PackageAnalysis analysis, IReadOnlyList<ModPackage> library)
    {
        var others = library;
        while (true)
        {
            var match = Compare(sources, analysis, others, null);
            if (match is not { Existing: { } like, Relation: not ExistingRelation.PatchedByThis }) return match;
            others = [.. others.Where(m => m.Id != like.Id)];
        }
    }

    /// <summary>
    /// The mod in the library that has every file of the package, and of which nothing goes into the game that is not in there. It may
    /// have more that is not installed: a text file or another version stays behind when a manager puts a mod into the game.
    /// </summary>
    private ModPackage? FindSameContent(Func<string, string> onDisk, PackageAnalysis analysis, IReadOnlyList<ModPackage> library, CancellationToken ct)
    {
        return analysis.Files.Count == 0 ? null : library.FirstOrDefault(IsSame);

        bool IsSame(ModPackage mod)
        {
            var candidates = analysis.Files.Select(file => (File: file, Of: mod.Files.Where(f => !f.Generated && MayBeSame(file, f)).ToList())).ToList();
            var installed = (mod.WaitsForPlace ? mod.WithDlls(true) : mod).InstallFiles.Where(f => !f.Generated).Select(f => f.LibraryPath).ToHashSet(StringComparer.Ordinal);
            // By name and size alone nearly every mod is out already. Reading what is left can take long.
            if (candidates.Any(c => c.Of.Count == 0) || !installed.IsSubsetOf(candidates.SelectMany(c => c.Of).Select(f => f.LibraryPath))) return false;
            foreach (var (file, of) in candidates)
            {
                var found = false;
                foreach (var other in of)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!SameContent(onDisk(file.SourcePath), store.GetSourcePath(mod, other))) continue;
                    found = true;
                    installed.Remove(other.LibraryPath);
                }
                if (!found) return false;
            }
            return installed.Count == 0;
        }
    }

    /// <summary>The same name and size, and not known to go to different places. The folder of a pak is only its load order.</summary>
    private static bool MayBeSame(PlannedFile a, ModFile b)
    {
        static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];
        return a.Size == b.Size && NameOf(a.SourcePath).Equals(NameOf(b.LibraryPath), StringComparison.OrdinalIgnoreCase)
            && (a.Kind == FileKind.Pak || b.Kind == FileKind.Pak ? a.Kind == b.Kind : (a.Target ?? a.AskedPlace) is not { } here || (b.Target ?? b.AskedPlace) is not { } there || here.Key == there.Key);
    }
}
