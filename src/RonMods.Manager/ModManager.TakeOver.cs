using RonMods.Contracts;

namespace RonMods.Manager;

// Paks and script folders that were put into the game by hand become mods of the library, by the same import as everything else. What is different:
// nobody has to guess what a file is for, because it lies where it works. The old files stay until the game is restored, see ModManager.Reset.cs.
public sealed partial class ModManager
{
    /// <summary>One file with the part it belongs to. The key it is kept by is its place in the package, and so in the library.</summary>
    private sealed record PlacedFile(HandPlacedMod Part, HandPlacedFile File);

    public Task<TakeOverPlan> PlanTakeOverAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("查看手动放的 Mod"), ct, async op =>
    {
        RequireLibrary();
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        RequireNoVortex(op, engine, Tr("接管手动放的 Mod"));
        RequireMigration();
        var game = _game!;
        var managed = engine.ManagedTargets;
        var found = new HandPlaced(game, managed);
        var library = Library();
        var mods = new List<HandPlacedMod>();
        // All of it has to be in there and be installed from there. The mod may have more: this can be one of several that were bound together.
        foreach (var mod in found.Mods)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new(Tr("正在和 Mod 库比较…"), mods.Count, found.Mods.Count));
            var (analysis, inside) = Analyse([mod]);
            var name = mod is { Kind: HandPlacedKind.Pak } && !IsFolder(mod) && analysis.SuggestedName.Trim() is { Length: > 0 } better ? better : mod.Name;
            mods.Add(mod with { Name = name, SameAs = library.FirstOrDefault(m => Match(AsOnDisk(p => HandPlaced.Full(game, inside[p].File.Path)), analysis.Files, m, all: true, ct) is not null)?.Name });
        }
        // As if they were ours: then what else lies in their folders is named one by one.
        var taken = managed.Concat(mods.SelectMany(m => m.Files).Select(f => InstallTarget.Create(TargetRoot.Game, f.Path))).ToHashSet();
        return new TakeOverPlan(mods, FindExtraFiles(game, taken).Entries) { Unread = found.Unread };
    }, publish: false);

    private static bool IsFolder(HandPlacedMod mod) => mod.Files.All(f => f.Path != mod.Place);

    /// <summary>A pak is called like its file, as when it is dropped into the window.</summary>
    private static string NameOfSource(HandPlacedMod mod) => IsFolder(mod) ? mod.Name : Path.GetFileName(HandPlaced.SwitchedOn(mod, mod.Place));

    /// <summary>The package as it would be with every file at its place in the game.</summary>
    private (PackageAnalysis Analysis, Dictionary<string, PlacedFile> Inside) Analyse(IReadOnlyList<HandPlacedMod> parts)
    {
        var inside = AtTheirPlaces(parts);
        return (AsPlaced(analyzer.Analyze(new PackageListing(NameOfSource(parts[0]), [.. inside.Where(f => !HandPlaced.IsJunk(f.Key)).Select(f => new PackageEntry(f.Key, f.Value.File.Size))], [])), inside), inside);
    }

    private static Dictionary<string, PlacedFile> AtTheirPlaces(IEnumerable<HandPlacedMod> parts) =>
        parts.SelectMany(p => p.Files.Select(f => new PlacedFile(p, f))).ToDictionary(f => HandPlaced.SwitchedOn(f.Part, f.File.Path), StringComparer.Ordinal);

    /// <summary>
    /// The files lay where they work, so nobody has to guess what they are for, choose between versions, or find a place for what did nothing there:
    /// the paks are paks, what is in the folder of a script belongs to it, and everything else is only kept.
    /// </summary>
    private static PackageAnalysis AsPlaced(PackageAnalysis analysis, IReadOnlyDictionary<string, PlacedFile> inside)
    {
        PlannedFile Place(PlannedFile file)
        {
            var kept = new PlannedFile(file.SourcePath, file.Size, file.Kind.CanDeploy() ? FileKind.Unknown : file.Kind, null) { Crc = file.Crc };
            if (!inside.TryGetValue(file.SourcePath, out var placed)) return kept;
            if (placed.Part.Kind == HandPlacedKind.Pak) return file is { Kind: FileKind.Pak or FileKind.LogicModPak, Target: not null } ? kept with { Kind = file.Kind, Target = file.Target } : kept;
            // A program is never installed, wherever it lies.
            if (file.Kind == FileKind.Executable) return kept;
            var target = InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{placed.Part.Name}/{placed.File.Path[(placed.Part.Place.Length + 1)..]}");
            return Ue4ssPaths.Fits(FileKind.Ue4ssMod, target) ? kept with { Kind = FileKind.Ue4ssMod, Target = target } : kept;
        }
        return analysis with
        {
            Files = [.. analysis.Files.Select(Place)], Variants = [], VoiceQuestions = [], Issues = [], Loader = null, IsLoaderOnly = false, BankLoader = null, IsBankLoaderOnly = false,
            ReShade = null, IsReShadeOnly = false, ModsTxtPath = null, NamedScriptFolder = null, NamedScriptFolderInFull = null,
        };
    }

    public async Task<IImportSession> BeginTakeOverAsync(TakeOverMod mod, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mod);
        await Enqueue(Tr("接管手动放的 Mod"), ct, async op =>
        {
            RequireLibrary();
            var engine = await RequireEngine(op, ct).ConfigureAwait(false);
            RequireNotRunning(Tr("接管手动放的 Mod"));
            RequireNoVortex(op, engine, Tr("接管手动放的 Mod"));
            RequireMigration();
            RequireSpace(mod);
            return true;
        }, publish: false).ConfigureAwait(false);
        var game = _game!;
        if (mod.Parts.Any(p => !HandPlaced.IsAsSeen(game, p))) throw new ManagerException(Tr("它的文件在你选择之后变过，没有接管。请重新打开这个窗口再看一次。"));
        if (TakeOverMod.Clash(mod.Parts) is { } twice) throw new ManagerException(Trf($"里面有两个 {twice}，在一个 Mod 里只能装其中一个，所以没有接管。"));
        var staging = string.Empty;
        IImportSession? session = null;
        try
        {
            IReadOnlyList<string> sources;
            Dictionary<string, PlacedFile> inside;
            if (mod.Parts.All(CanBeReadInPlace) && mod.Parts.Select(p => Path.GetFileName(p.Place)).Distinct(StringComparer.OrdinalIgnoreCase).Count() == mod.Parts.Count)
            {
                sources = [.. mod.Parts.Select(p => HandPlaced.Full(game, p.Place))];
                string Inside(HandPlacedMod part, HandPlacedFile file) => !IsFolder(part) ? Path.GetFileName(part.Place)
                    : (mod.Parts.Count == 1 ? string.Empty : Path.GetFileName(part.Place) + "/") + file.Path[(part.Place.Length + 1)..];
                inside = mod.Parts.SelectMany(p => p.Files.Select(f => new PlacedFile(p, f))).ToDictionary(f => Inside(f.Part, f.File), StringComparer.Ordinal);
            }
            else
            {
                // Scripts and logic mods are recognised by their folders, and one that is off has another name. Few of them are big.
                inside = AtTheirPlaces(mod.Parts);
                staging = await Enqueue(Tr("接管手动放的 Mod"), ct, _ => Task.FromResult(store.CreateStagingFolder()), publish: false).ConfigureAwait(false);
                var package = Path.Combine(staging, NameOfSource(mod.Parts[0]));
                foreach (var (path, file) in inside) await CopyFile(HandPlaced.Full(game, file.File.Path), InStaging(package, path), ct).ConfigureAwait(false);
                sources = [package];
                // A single pak is the package itself, as when it is dropped into the window.
                if (inside.Count == 1 && mod.Parts[0].Kind == HandPlacedKind.Pak && !IsLogicMod(mod.Parts[0]))
                {
                    var (path, file) = inside.Single();
                    sources = [InStaging(package, path)];
                    inside = new(StringComparer.Ordinal) { [Path.GetFileName(path)] = file };
                }
            }

            session = await BeginImport(sources, asNew: true, ct, asPlaced: a => AsPlaced(a, inside)).ConfigureAwait(false);
            var import = (ImportSession)session;
            import.Placed = inside;
            import.Staging = staging.Length > 0 ? staging : null;
            return session;
        }
        finally
        {
            if (session is null && staging.Length > 0) DeleteLeftovers(staging);
        }
    }

    /// <summary>A copy goes into the library. The old file is only deleted when the game is restored.</summary>
    private void RequireSpace(TakeOverMod mod)
    {
        var needed = mod.Parts.Sum(p => p.Size);
        if (FreeSpace(store.LibraryRoot) is { } free && free < needed)
            throw new ManagerException(Trf($"Mod 库所在的硬盘空间不够：需要 {Gigabytes(needed)} GB，只剩 {Gigabytes(free)} GB。可以先清理空间，再试一次。"));
    }

    /// <summary>Not every drive can tell; then copying reports a full one.</summary>
    private static long? FreeSpace(string folder)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static string Gigabytes(long bytes) => (bytes / 1073741824.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Big paks need not be copied twice. They keep their place in the folder, and their name is all that counts.</summary>
    private static bool CanBeReadInPlace(HandPlacedMod part) =>
        part is { Kind: HandPlacedKind.Pak, IsOff: false } && !IsLogicMod(part) && (part.IsWholeFolder || (!IsFolder(part) && part.Files.Count == 1));

    private static bool IsLogicMod(HandPlacedMod part) => part.Place.StartsWith(GameFolders.LogicMods + "/", StringComparison.OrdinalIgnoreCase);

    private static async Task CopyFile(string from, string to, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        await using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous);
        await input.CopyToAsync(output, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Soon this is the only copy. So the library has to have every file with this content, and every pak and script has to go into the game from
    /// there; otherwise the import is undone and says why.
    /// </summary>
    /// <returns>The checksums by <see cref="ModFile.LibraryPath"/>.</returns>
    private Dictionary<string, uint> RequireSame(ModPackage added, IReadOnlyDictionary<string, PlacedFile> inside, CancellationToken ct)
    {
        try
        {
            var installed = added.InstallFiles.Select(f => f.LibraryPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var checksums = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var (path, file) in inside)
            {
                ct.ThrowIfCancellationRequested();
                var works = file.Part.Kind == HandPlacedKind.Pak ? HandPlaced.IsPak(path) : HandPlaced.IsEntry(file.Part, file.File.Path);
                if (works && !installed.Contains(path)) throw new ManagerException(Trf($"管理器不知道 {Path.GetFileName(path)} 该怎么装，接管以后就用不了了，所以没有接管。"));
                if (!SameContent(HandPlaced.Full(_game!, file.File.Path), store.GetSourcePath(added, new ModFile(path, FileKind.Unknown, null, file.File.Size, false)), crc => checksums[path] = crc, out _, out _))
                    throw new ManagerException(Trf($"存进 Mod 库的 {Path.GetFileName(path)} 和游戏里的不一样，没有接管。可以再试一次。"));
                OnDisk(store.GetSourcePath(added, new ModFile(path, FileKind.Unknown, null, file.File.Size, false)));
            }
            return checksums;
        }
        catch
        {
            store.RemoveModIfUnchanged(added);
            throw;
        }
    }

    /// <summary>What was compared may only be in the memory of the computer yet, and the original can be deleted a minute later.</summary>
    private static void OnDisk(string path)
    {
        try { using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, 1); file.Flush(flushToDisk: true); }
        // A file that is read-only cannot be opened for this. The system writes it soon by itself.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
