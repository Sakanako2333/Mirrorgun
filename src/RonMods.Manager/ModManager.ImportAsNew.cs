using RonMods.Contracts;

namespace RonMods.Manager;

// What another manager has, or what was put into the game by hand. Names and numbers only suggest that two mods are the same, and a wrong guess
// would leave one of them behind, so here nothing but the content counts.
public sealed partial class ModManager
{
    public Task<IImportSession> BeginImportAsNewAsync(string path, CancellationToken ct) => BeginImport([path], asNew: true, ct);

    /// <summary>Is a file of the package the same as this one of a mod in the library?</summary>
    private delegate bool IsSame(PlannedFile file, ModPackage mod, ModFile inLibrary, CancellationToken ct);

    private IsSame AsOnDisk(Func<string, string> place) => (file, mod, other, _) => SameContent(place(file.SourcePath), store.GetSourcePath(mod, other));

    /// <summary>
    /// An archive says of every file how long it is and what its checksum has to be, so nothing has to be unpacked to compare it. Where it does not
    /// say so, only the mod that came from this very archive is the same, as long as all of it is still there.
    /// </summary>
    private IsSame AsInArchive(string? sha256) => (file, mod, other, ct) =>
        new FileInfo(store.GetSourcePath(mod, other)) is { Exists: true } there && there.Length == file.Size
        && (file.Size == 0 || (file.Crc is { } crc ? ChecksumOf(there.FullName, ct) == crc : IsFrom(mod, sha256)));

    private static bool IsFrom(ModPackage mod, string? sha256) => sha256 is not null && sha256.Equals(mod.Source.Sha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>Nothing may be missing on either side: an archive with one of two versions is another archive, whichever of them is in use.</summary>
    private ModPackage? FindSameArchive(string? sha256, PackageAnalysis analysis, IReadOnlyList<ModPackage> library, CancellationToken ct)
    {
        // Files of it cannot be stored, so they cannot be compared either.
        var candidates = analysis.Issues.Any(i => i.Code == IssueCode.UnsafePathRejected) ? library.Where(m => IsFrom(m, sha256)) : library;
        return analysis.Files.Count == 0 ? null : candidates.FirstOrDefault(mod => mod.Files.Count(f => !f.Generated && !HandPlaced.IsJunk(f.LibraryPath)) == analysis.Files.Count(f => !HandPlaced.IsJunk(f.SourcePath))
            && Match(AsInArchive(sha256), [.. analysis.Files.Where(f => !HandPlaced.IsJunk(f.SourcePath))], mod, all: false, ct) is not null);
    }

    private static uint? ChecksumOf(string path, CancellationToken ct)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
            var crc = new Crc32();
            var buffer = new byte[1 << 20];
            while (stream.Read(buffer) is > 0 and var read)
            {
                ct.ThrowIfCancellationRequested();
                crc.Append(buffer.AsSpan(0, read));
            }
            return crc.Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A loose file is a package that has nothing but itself in it.</summary>
    private static bool IsArchive(IReadOnlyList<string> sources, PackageAnalysis analysis) => sources is [var only] && File.Exists(only)
        && !(analysis.Files is [var file] && file.SourcePath == Path.GetFileName(only) && file.Size == new FileInfo(only).Length);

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
    /// <param name="all">Every file that has a place in the game has to be installed by that mod, not only be in its folder.</param>
    private ModPackage? FindSameContent(IsSame isSame, PackageAnalysis analysis, IReadOnlyList<ModPackage> library, CancellationToken ct, bool all = false) =>
        analysis.Files.Count == 0 ? null : library.FirstOrDefault(mod => Installed(mod) is var installed && Match(isSame, analysis.Files, mod, all, ct) is { } found && installed.All(f => found.Values.Any(o => o.LibraryPath == f.LibraryPath)));

    private static List<ModFile> Installed(ModPackage mod) => [.. (mod.WaitsForPlace ? mod.WithDlls(true) : mod).InstallFiles.Where(f => !f.Generated)];

    /// <summary>For every file one of the mod with the same content, and never the same one twice. Null when one has none.</summary>
    private Dictionary<string, ModFile>? Match(IsSame isSame, IReadOnlyList<PlannedFile> files, ModPackage mod, bool all, CancellationToken ct)
    {
        var installed = Installed(mod).Select(f => f.LibraryPath).ToHashSet(StringComparer.Ordinal);
        // The records without the answer about dlls: those are the ones whose place is compared.
        var candidates = files.Select(file => (File: file, Of: mod.Files.Where(f => !f.Generated && MayBeSame(file, f) && (!all || file.Target is null || installed.Contains(f.LibraryPath))).ToList())).ToList();
        // By name and size alone nearly every mod is out already. Reading what is left can take long.
        if (candidates.Any(c => c.Of.Count == 0)) return null;
        var found = new Dictionary<string, ModFile>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        // Those with the fewest to choose from first, and what is installed before what is only kept.
        foreach (var (file, of) in candidates.OrderBy(c => c.Of.Count))
        {
            foreach (var other in of.OrderByDescending(f => installed.Contains(f.LibraryPath)))
            {
                ct.ThrowIfCancellationRequested();
                if (used.Contains(other.LibraryPath) || !isSame(file, mod, other, ct)) continue;
                used.Add(other.LibraryPath);
                found[file.SourcePath] = other;
                break;
            }
            if (!found.ContainsKey(file.SourcePath)) return null;
        }
        return found;
    }

    /// <summary>The same name and size, and not known to go to different places. The folder of a pak is only its load order.</summary>
    private static bool MayBeSame(PlannedFile a, ModFile b)
    {
        static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];
        return a.Size == b.Size && NameOf(a.SourcePath).Equals(NameOf(b.LibraryPath), StringComparison.OrdinalIgnoreCase)
            && (a.Kind == FileKind.Pak || b.Kind == FileKind.Pak ? a.Kind == b.Kind : (a.Target ?? a.AskedPlace) is not { } here || (b.Target ?? b.AskedPlace) is not { } there || here.Key == there.Key);
    }
}
