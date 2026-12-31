using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>How long the first dialog may wait for the archive hash when nothing cheaper found a match.</summary>
    private static readonly TimeSpan HashWait = TimeSpan.FromMilliseconds(700);

    private sealed class ImportSession(IReadOnlyList<string> paths, ImportMatch match, IReadOnlyList<ModPackage> library,
        Task<string?> hash, CancellationTokenSource hashCancel) : IImportSession
    {
        public IReadOnlyList<string> SourcePaths => paths;
        public PackageAnalysis Analysis => match.Analysis;
        public Task<string?> Hash => hash;
        /// <summary>What to unpack: the paths, or what was taken out of an installer.</summary>
        public required IReadOnlyList<string> Readable { get; init; }
        /// <summary>Holds <see cref="Readable"/> when it is not the player's file.</summary>
        public string? Temporary { get; init; }
        public ModPackage? CurrentLoader { get; init; }
        public bool CanUseBundledLoader { get; init; }
        public ModPackage? KeptLoader { get; set; }
        /// <summary>Found in the archive, whatever the analysis makes of it.</summary>
        public FoundDll? RonbankDll { get; init; }
        public RonbankCheck? Ronbank { get; init; }
        public ModPackage? CurrentBankLoader { get; init; }
        /// <summary>As <see cref="RonbankDll"/>.</summary>
        public FoundDll? ReShadeDll { get; init; }
        public ReShadeCheck? ReShade { get; init; }
        public ModPackage? CurrentReShade { get; init; }
        /// <summary>The release of UE4SS or ronbank this was downloaded from. The file is the one GitHub published, and the player agreed to it.</summary>
        public ToolRelease? Release { get; set; }
        /// <summary>Folder with the standard shaders that were downloaded together with ReShade.</summary>
        public string? StandardShaders { get; set; }
        /// <summary>The same for shader packages.</summary>
        public IReadOnlyList<FetchedPackage> Packages { get; set; } = [];
        /// <summary>See <see cref="PackageListing.Ignored"/>.</summary>
        public IReadOnlyList<string> Ignored { get; init; } = [];
        /// <summary>See <see cref="ModFile.BundledScript"/>, by path in the archive.</summary>
        public IReadOnlyDictionary<string, BundledScriptState> BundledScripts { get; init; } = new Dictionary<string, BundledScriptState>();
        public bool KeptEverything { get; set; } = true;
        /// <summary>The mods.txt of the archive had to be read and could not be.</summary>
        public bool HasBrokenModsTxt { get; set; }
        public bool AddsOnly { get; init; }
        /// <summary>From the game folder: the files there, by path in the package.</summary>
        public IReadOnlyDictionary<string, PlacedFile>? Placed { get; set; }
        /// <summary>A copy of these files that was made for the import.</summary>
        public string? Staging { get; set; }
        public ModPackage? SameContent { get; init; }
        /// <summary>Which scripts run is not told by what lies beside them here: once the mod is on, all of them do.</summary>
        public bool RunsEveryScript { get; init; }
        /// <summary>What the files looked like when the player was shown what is in them, see <see cref="StampOf"/>.</summary>
        public string? Stamp { get; init; }
        /// <summary>For a mod in the library what the player changed in its settings.</summary>
        public Func<ModPackage, IReadOnlyList<string>>? FindChangedSettings { get; init; }
        private readonly Dictionary<Guid, IReadOnlyList<string>> _changed = [];
        public IReadOnlyList<string> ChangedSettings => FindChanged();
        public IReadOnlyList<string> FindChanged() => ExistingMod is { } mod ? FindChanged(mod) : [];
        private IReadOnlyList<string> FindChanged(ModPackage mod)
        {
            if (FindChangedSettings is not { } find) return [];
            lock (_changed) return _changed.TryGetValue(mod.Id, out var known) ? known : _changed[mod.Id] = find(mod);
        }
        public volatile bool Committed;
        public volatile bool Disposed;

        /// <summary>
        /// The same archive (by hash) wins over a look-alike. The hash of a big file may only arrive after the
        /// dialog is open, so this can change from null or a look-alike to the exact mod.
        /// </summary>
        public ModPackage? ExistingMod => SameArchive ?? match.Existing;
        public ExistingRelation Relation => SameArchive is null ? match.Relation : ExistingRelation.SameMod;
        public IReadOnlyDictionary<string, PatchedMod> PatchFor => match.PatchFor;
        public IReadOnlyList<VariantGroup> PatchVariants => match.PatchVariants;
        public IReadOnlyList<ModPackage> UpdateCandidates => [.. new[] { ExistingMod }.OfType<ModPackage>().Concat(match.Candidates).DistinctBy(m => m.Id)];
        public IReadOnlyList<ModPackage> Library => library;
        public required Func<ModPackage, IReadOnlyList<VariantGroup>> FindVariants { get; init; }
        public IReadOnlyList<VariantGroup> VariantsFor(ModPackage mod) => mod.Id == match.Existing?.Id ? Analysis.Variants : FindVariants(mod);
        public required Func<ModPackage, string> FindName { get; init; }
        public string NameAfterUpdate(ModPackage mod) => FindName(mod);
        public IReadOnlyList<string> ChangedSettingsOf(ModPackage mod) => FindChanged(mod);
        /// <summary>
        /// The files may be noted as a patch without the player saying so. Not when they take the place of a mod they looked like a patch for: then
        /// they are all there is of it.
        /// </summary>
        public bool MayNotePatch(ModPackage? updated) => updated is null || (updated.Id == ExistingMod?.Id && Relation == ExistingRelation.SameMod && !match.MayBeNewVersion);

        public async Task<ModPackage?> FindExistingAsync(CancellationToken ct)
        {
            await hash.WaitAsync(ct).ConfigureAwait(false);
            return ExistingMod;
        }

        private ModPackage? SameArchive =>
            !AddsOnly && hash.IsCompletedSuccessfully && hash.Result is { } sha ? library.FirstOrDefault(m => string.Equals(m.Source.Sha256, sha, StringComparison.OrdinalIgnoreCase)) : null;

        public async ValueTask DisposeAsync()
        {
            if (Disposed) return;
            Disposed = true;
            // Besides this nothing is on disk outside CommitImportAsync, which cleans up after itself.
            if (Temporary is not null) DeleteLeftovers(Temporary);
            if (Staging is not null) DeleteLeftovers(Staging);
            await hashCancel.CancelAsync().ConfigureAwait(false);
            await ((Task)hash).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            hashCancel.Dispose();
        }
    }

    private static async Task<string?> HashFile(string path, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The hash only helps to recognise a repeated import; listing reports a file that cannot be read.
            return null;
        }
    }

    /// <summary>
    /// Players unpack a download and then pick the files inside. Their names say nothing about Nexus, but the folder is
    /// still called like the download.
    /// </summary>
    private PackageAnalysis WithFolderName(string[] sources, PackageListing listing, PackageAnalysis analysis)
    {
        if (analysis.Source.NexusModId is not null || !sources.All(File.Exists)) return analysis;
        var folders = sources.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (folders is not [{ } folder] || Path.GetFileName(folder) is not { Length: > 0 } name) return analysis;
        var named = analyzer.Analyze(listing with { SourceName = name });
        return named.Source.NexusModId is null ? analysis : named;
    }

    /// <summary>A file or folder out of an unpacked download: the folder around it still has the name of the download.</summary>
    private static IEnumerable<string> NamesAround(string[] sources) =>
        sources.SelectMany(s => new[] { Path.GetFileName(s.TrimEnd('/', '\\')), Path.GetFileName(Path.GetDirectoryName(s.TrimEnd('/', '\\'))) }).OfType<string>().Where(n => n.Length > 0).Distinct();

    private ImportMatch Compare(string[] sources, PackageAnalysis analysis, IReadOnlyList<ModPackage> library, ModPackage? exact) =>
        ImportMatch.Find(analysis, library, store.ActiveProfile.Enabled, NamesAround(sources), ReadName, exact?.Id);

    private string ReadName(string file) => analyzer.Analyze(new PackageListing(file, [], [])).SuggestedName.Trim();

    /// <summary>
    /// The patch in the library that is this archive. The hash is only waited for when a patch came from a file of this name, because then the
    /// window has to start with what was picked for that patch and not with what suits its mod.
    /// </summary>
    private async Task<ModPackage?> SamePatch(PackageAnalysis analysis, IReadOnlyList<ModPackage> library, Task<string?> hash, CancellationToken ct)
    {
        var patches = library.Where(m => m.Source is { IsPatch: true, Sha256: not null }).ToList();
        if (!hash.IsCompleted && !patches.Any(m => m.Source.OriginalFileName is { Length: > 0 } file && ReadName(file).Equals(analysis.SuggestedName.Trim(), StringComparison.OrdinalIgnoreCase))) return null;
        return await hash.WaitAsync(ct).ConfigureAwait(false) is { } sha ? patches.FirstOrDefault(m => sha.Equals(m.Source.Sha256, StringComparison.OrdinalIgnoreCase)) : null;
    }

    public Task<IImportSession> BeginImportAsync(IReadOnlyList<string> paths, CancellationToken ct) => BeginImport(paths, asNew: false, ct);

    private Task<IImportSession> BeginImport(IReadOnlyList<string> paths, bool asNew, CancellationToken ct, Func<PackageAnalysis, PackageAnalysis>? asPlaced = null) => Enqueue<IImportSession>(Tr("读取要导入的文件"), ct, async _ =>
    {
        if (paths is null || paths.Count == 0) throw new ManagerException(Tr("没有选择要导入的文件。"));
        var sources = paths.ToArray();
        var stamp = StampOf(sources);
        var hashCancel = new CancellationTokenSource();
        // Starts now and runs next to listing and the dialog, so the commit rarely has to wait for it.
        var hash = sources.Length == 1 && File.Exists(sources[0])
            ? Task.Run(() => HashFile(sources[0], hashCancel.Token))
            : Task.FromResult<string?>(null);
        string? temporary = null;
        try
        {
            var readable = sources;
            if (UnpackSetup(sources) is { } setup) (temporary, readable) = (setup.Folder, [setup.Zip]);
            var listing = await archives.ListAsync(readable, ct).ConfigureAwait(false);
            if (temporary is not null) listing = listing with { SourceName = Path.GetFileName(sources[0]) };
            var ronbank = await FindDll(readable, listing, [RonbankPaths.DllName], RonbankPaths.MaxDllSize, RonbankHash, ct).ConfigureAwait(false);
            var (reShade, only32Bit) = await FindReShade(readable, listing, ct).ConfigureAwait(false);
            var presets = await FindPresets(readable, listing, ct).ConfigureAwait(false);
            listing = listing with { RonbankDll = ronbank?.Entry, ReShadeDll = reShade?.Entry, ReShadePresets = presets.Keys.ToHashSet(StringComparer.Ordinal) };
            var analysis = WithPage(sources, WithFolderName(sources, listing, analyzer.Analyze(listing)));
            if (only32Bit) analysis = Explain32Bit(analysis);
            if (asPlaced is not null) analysis = asPlaced(analysis);
            var library = Library();
            // Reading a big archive to its end takes a while, so only when it is the one thing that can tell.
            var isArchive = asNew && IsArchive(sources, analysis);
            var sha = isArchive && (analysis.Files.Any(f => f is { Crc: null, Size: > 0 }) || analysis.Issues.Any(i => i.Code == IssueCode.UnsafePathRejected)) && library.Any(m => m.Source.Sha256 is not null) ? await hash.WaitAsync(ct).ConfigureAwait(false) : null;
            var same = !asNew ? null : isArchive ? FindSameArchive(sha, analysis, library, ct) : FindSameContent(AsOnDisk(p => InSources(sources, p)), analysis, library, ct, all: asPlaced is not null);
            var match = asNew ? CompareAsNew(sources, analysis, library) : Compare(sources, analysis, library, await SamePatch(analysis, library, hash, ct).ConfigureAwait(false));
            if (MissingInPackage(match, presets, library) is { Length: > 0 } missing) match = match with { Analysis = match.Analysis with { Issues = [.. match.Analysis.Issues, .. missing] } };
            var bundled = ChangedBundledScripts(match.Analysis, readable);
            if (BundledScripts.Describe(bundled.Select(b => (b.Key, (BundledScriptState?)b.Value))) is { } changed)
                match = match with { Analysis = match.Analysis with { Issues = [.. match.Analysis.Issues, new AnalysisIssue(bundled.ContainsValue(BundledScriptState.Changed) ? IssueSeverity.Warning : IssueSeverity.Info, IssueCode.ChangesUe4ssScripts, changed, [.. bundled.Keys])] } };
            match = match with { Analysis = WithFreeFolder(match.Analysis, library, match.Relation == ExistingRelation.SameMod ? match.Existing : null, match.PatchFor.Count > 0) };
            if (match.Existing is null && !hash.IsCompleted && library.Any(m => m.Source.Sha256 is not null))
                await Task.WhenAny(hash, Task.Delay(HashWait, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var session = new ImportSession(sources, match, library, hash, hashCancel)
            {
                AddsOnly = asNew, SameContent = same, RunsEveryScript = asPlaced is not null,
                FindName = mod => ImportMatch.NameAfterUpdate(mod, match.Analysis, ReadName),
                FindVariants = mod => Compare(sources, analysis, library, mod).Analysis.Variants,
                FindChangedSettings = mod => [.. ChangedFilesOf(mod).Where(f => f is { IsSettings: true, WasThere: false }).Select(f => $"{f.Folder}/{f.Path}")],
                Stamp = stamp, Readable = readable, Ignored = listing.Ignored, BundledScripts = bundled, Temporary = temporary, CurrentLoader = store.Loader, CanUseBundledLoader = MayKeepBundledLoader(analysis),
                RonbankDll = ronbank, Ronbank = analysis.IsBankLoaderOnly && ronbank is not null ? CheckOf(ronbank.Sha256) : null, CurrentBankLoader = store.BankLoader,
                ReShadeDll = reShade, ReShade = analysis.IsReShadeOnly && reShade is not null ? ReShadeCheckOf(reShade.Sha256) : null, CurrentReShade = store.ReShade,
            };
            // Now, while nobody waits for it in the window.
            session.FindChanged();
            return session;
        }
        catch
        {
            if (temporary is not null) DeleteLeftovers(temporary);
            await hashCancel.CancelAsync().ConfigureAwait(false);
            await ((Task)hash).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            hashCancel.Dispose();
            throw;
        }
    }, publish: false);

    /// <summary>Size and time of every file. The window can stay open for long, and a file that was replaced meanwhile is one that nobody has looked at. Null when it cannot be told.</summary>
    private static string? StampOf(IReadOnlyList<string> paths)
    {
        try
        {
            // Gone is another matter, and unpacking says so.
            if (!paths.All(p => File.Exists(p) || Directory.Exists(p))) return null;
            var files = paths.SelectMany(p => Directory.Exists(p) ? new DirectoryInfo(p).EnumerateFiles("*", SearchOption.AllDirectories) : [new FileInfo(p)]);
            return string.Join('\n', files.Select(f => $"{f.FullName}|{f.Length}|{f.LastWriteTimeUtc.Ticks}").Order(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    private static void RequireUnchanged(ImportSession import)
    {
        if (import.Stamp is { } then && StampOf(import.SourcePaths) is { } now && now != then)
            throw new ManagerException(Trf($"“{Path.GetFileName(import.SourcePaths[0])}”在打开导入窗口之后被改动过，库没有改动。请重新导入，看过之后再决定。"));
    }

    public Task<ModPackage> CommitImportAsync(IImportSession session, ImportChoices choices, bool replaceExisting, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Commit(session, choices, import => !replaceExisting ? null
            : import.ExistingMod?.Id ?? throw new ManagerException(Tr("没有可以更新的同名 Mod，库没有改动。可以作为新 Mod 导入。")), progress, ct);

    public Task<ModPackage> CommitImportAsync(IImportSession session, ImportChoices choices, Guid? replaceModId, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Commit(session, choices, _ => replaceModId, progress, ct);

    private Task<ModPackage> Commit(IImportSession session, ImportChoices choices, Func<ImportSession, Guid?> toReplace, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Enqueue(Tr("导入 Mod"), ct, async op =>
        {
            if (session is not ImportSession import || import.Disposed || import.Committed)
                throw new ManagerException(Tr("这次导入已经结束，库没有改动。请重新选择文件导入。"));
            RequireLibrary();
            RequireUnchanged(import);
            if (choices.IsMigration)
            {
                RequireMigration();
                choices = choices with { ImportDisabled = true };
            }
            var analysis = import.Analysis;
            if (analysis.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Blocking) is { } blocking)
                throw new ManagerException(blocking.Message);

            if (analysis is { IsLoaderOnly: true, Loader: not null } or { IsBankLoaderOnly: true, BankLoader: not null } or { IsReShadeOnly: true, ReShade: not null })
            {
                var loaderHash = await import.Hash.WaitAsync(ct).ConfigureAwait(false);
                var loaderSource = analysis.Source with { Sha256 = loaderHash ?? analysis.Source.Sha256 };
                var kept = await (analysis switch
                {
                    { IsLoaderOnly: true, Loader: { } onlyLoader } => KeepLoader(op, import, onlyLoader, loaderSource, progress, ct),
                    { IsBankLoaderOnly: true, BankLoader: { } bankLoader } => KeepBankLoader(op, import, bankLoader, choices.TrustBankLoader, loaderSource, progress, ct),
                    _ => KeepReShade(op, import, analysis.ReShade!, choices.TrustReShade, loaderSource, progress, ct),
                }).ConfigureAwait(false);
                import.Committed = true;
                if (choices.IsMigration && store.Settings is not { RestoreAfterMigration: true, AsksForHandPlaced: true }) store.SaveSettings(store.Settings with { RestoreAfterMigration = true, AsksForHandPlaced = true });
                return kept;
            }

            // The window shows the same questions, see ImportViewModel.
            var isPatch = choices.AsPatch == true || (toReplace(import) is { } old && store.Mods.FirstOrDefault(m => m.Id == old) is { FollowsLanguage: true });
            if (isPatch && import.PatchVariants.Count > 0) analysis = analysis with { Variants = import.PatchVariants };
            if (toReplace(import) is null) analysis = WithFreeFolder(analysis, store.Mods, import.Relation == ExistingRelation.SameMod ? import.ExistingMod : null, isPatch || import.PatchFor.Count > 0);
            // The store keeps its own file under this name at the root of every mod folder. The one of the archive gets another, see MakeRoom.
            var resolved = analyzer.Resolve(analysis, choices).Where(f => !IsNameOfStore(f.LibraryPath))
                .Select(f => import.BundledScripts.TryGetValue(f.LibraryPath, out var state) ? f with { BundledScript = state } : f).ToArray();
            static bool Needed(ModFile f) => f.Selected && f.Target is not null && f.Kind.CanDeploy() && !IsLoader(f.Kind);
            var needed = resolved.Where(Needed).ToArray();
            // Without anything to install it is kept all the same. Only somebody who unticked everything can go back and tick something.
            var leftOut = ModChoices.LeftOut(analysis, choices);
            if (needed.Length == 0 && resolved.All(f => f.AskedPlace is null) && analysis.VoiceQuestions.All(q => q.SourcePaths.All(leftOut.Contains)) && analysis.Issues.All(i => i.Code != IssueCode.NothingInstallable))
                throw new ManagerException(Tr("按现在的选择，没有可以安装的文件，库没有改动。可以回到上一步换一种选择。"));
            // What is installed is settled here. Documents only come along to be read, see the extraction below.
            var documents = ModDocuments.ToKeep(resolved);
            // Only these go into the library; the rest stays listed as left out.
            var files = resolved.Select(f => Needed(f) || !f.Selected ? f : f with { Selected = false }).ToList();
            // What was not picked can be picked later, by every profile for itself.
            var plan = ModChoices.Plan(analysis, choices);
            var importId = Guid.NewGuid().ToString("N")[..8];
            // Neither does it take another import to say whose voice it is.
            var voices = VoiceGroups.Of(analysis, choices, plan, files, importId);
            if (plan.Groups.Count + voices.Count > 0)
            {
                files = [.. VoiceGroups.Kept([.. files.Select(f => !f.Selected && f.Target is not null && plan.InLibrary.Contains(f.LibraryPath) ? f with { Kept = true } : f)], voices)];
                needed = [.. files.Where(f => f.InLibrary)];
            }
            var questions = ModChoices.Of(plan, choices, importId);
            // Without a yes a dll goes into the library all the same, and the mod stays off until there is one. Nobody is asked about a dll that was
            // not picked, or has no place yet. That comes when it is, see ChooseConfigAsync and SettleAsync.
            var asksLater = !choices.TrustGameDll && files.Any(f => f is { InLibrary: true, Kind: FileKind.GameDll } || (f.AskedPlace is { } place && !GameConfigPaths.Fits(place)));

            ModPackage? existing = null;
            if (toReplace(import) is { } target)
            {
                existing = store.Mods.FirstOrDefault(m => m.Id == target)
                    ?? throw new ManagerException(Tr("要更新的 Mod 已经不在库里，库没有改动。可以作为新 Mod 导入。"));
                RequireNotExporting(existing, Tr("更新"));
                needed = [.. needed.Select(f => InFolderOf(existing, f, analysis))];
                files = [.. files.Select(f => InFolderOf(existing, f, analysis))];
            }
            var name = string.IsNullOrWhiteSpace(choices.Name) ? analysis.SuggestedName.Trim() : choices.Name.Trim();
            if (name.Length == 0) throw new ManagerException(Tr("名称不能为空，库没有改动。"));

            var sha = await import.Hash.WaitAsync(ct).ConfigureAwait(false);
            var source = analysis.Source with { Sha256 = sha ?? analysis.Source.Sha256 };
            source = existing is not null ? KeepLink(existing.Source, source) : source with { IsPatch = choices.AsPatch, PatchOf = choices.AsPatch == true ? choices.PatchOf : null, AlsoPatchOf = choices.AsPatch == true ? choices.AlsoPatchOf : [], PatchOfOnly = choices is { AsPatch: true, PatchOfOnly: true } };
            // Nobody was asked, or it was imported before 0.5.1.
            if (source.IsPatch is null && import.PatchFor.Count > 0 && import.MayNotePatch(existing)) source = source with { IsPatch = true };
            // What is asked before a mod is enabled is not asked here, so it stays off until then. An update goes on with the answers it has.
            var asWhole = new ModPackage(Guid.Empty, name, string.Empty, null, source, default, files, null);
            var keepsAnswer = existing is not null && KeepsAnswer(existing, asWhole);
            if (keepsAnswer && existing!.HasPlacedDlls) files = [.. (asWhole with { Choices = questions }).WithDlls(true).Files];
            if (asksLater && !(keepsAnswer && !existing!.Source.Untrusted)) source = source with { Untrusted = true };

            (var generated, questions) = await MissingEnabledFiles(import, files, questions, ct).ConfigureAwait(false);
            // One of that name that was left out would be a second entry for the same place.
            files.RemoveAll(f => generated.Any(g => string.Equals(g.LibraryPath, f.LibraryPath, StringComparison.OrdinalIgnoreCase)));
            files.AddRange(generated);
            files = [.. Ue4ssSettings.ForVersions(files, questions)];
            (questions, var reset) = NameVersions(existing, files, questions);

            var staging = store.CreateStagingFolder();
            var handedOver = false;
            try
            {
                // An update never takes a good version away for one that is not complete.
                (documents, var missing, var broken) = await Extract(import, staging, [.. needed.Where(f => f.Selected)], documents, mayLack: existing is null, progress, ct).ConfigureAwait(false);
                CheckExtracted(staging, [.. needed.Where(f => f.Selected && !broken.Contains(f.LibraryPath))]);
                RequireUnchanged(import);
                files.AddRange(MakeRoom(staging, analysis));
                import.KeptEverything = missing.Count == 0;
                // A version that is damaged cannot be switched to; the store leaves it out of the choices.
                files = [.. files.Select(f => f.Kept && missing.Contains(f.LibraryPath) ? f with { Kept = false } : broken.Contains(f.LibraryPath) ? f with { IsBroken = true } : f)];
                var readable = documents.Select(f => f.LibraryPath).ToHashSet(StringComparer.Ordinal);
                files = [.. files.Select(f => readable.Contains(f.LibraryPath) ? f with { Selected = true } : f)];
                foreach (var file in generated.Where(f => !File.Exists(InStaging(staging, f.LibraryPath)))) WriteGenerated(staging, file.LibraryPath, string.Empty);
                ct.ThrowIfCancellationRequested();
                if (existing is not null) RequireAgreed(existing, choices.AddedFilesToDelete, Tr("这次没有更新，什么都没有改动。请重新导入，看过之后再决定。"));
                op.Mutated = true;
                var version = ImportMatch.VersionOf(analysis);
                var id = existing?.Id ?? Guid.NewGuid();
                // Before the mod is there: when the program ends right after it, the next start must not take it for one the player has imported.
                var before = choices.IsMigration ? NoteMigrated(id, import.Placed is not null) : null;
                ModPackage mod;
                try
                {
                    mod = existing is null
                        ? store.AddMod(staging, name, version, source, files, !choices.ImportDisabled && store.Settings.EnableAfterImport && !asWhole.AsksFirst && !(source.Untrusted && asWhole.HasGameDll), questions, voices, id)
                        : store.ReplaceMod(existing.Id, staging, version, source, files, questions, reset, voices);
                    handedOver = true;
                    var checksums = import.Placed is { } placed ? RequireSame(mod, placed, ct)
                        : choices.IsMigration ? analysis.Files.Where(f => f.Crc is not null).DistinctBy(f => f.SourcePath).ToDictionary(f => f.SourcePath, f => f.Crc!.Value, StringComparer.Ordinal) : [];
                    if (choices.IsMigration) NoteContent(mod, checksums);
                }
                catch when (before is not null)
                {
                    ForgetMigrated(id, before);
                    throw;
                }
                import.Committed = true;
                var renamed = existing is null ? mod.Name : ImportMatch.NameAfterUpdate(existing, analysis, ReadName);
                // First of all: nothing else can bring them back, and what follows can fail.
                if (existing is not null) CarryChoices(op, existing, mod with { Name = renamed });
                if (keepsAnswer || renamed != mod.Name)
                {
                    name = renamed;
                    store.UpdateMod(mod with { Name = renamed, IsSettled = keepsAnswer || mod.IsSettled });
                    mod = store.Mods.First(m => m.Id == mod.Id);
                }
                // Off, so that switching it on asks. In other profiles it stays ticked and is blocked until then.
                if (existing is not null && store.ActiveProfile.Enabled.Contains(mod.Id) && mod.With(store.ActiveProfile.Choices.GetValueOrDefault(mod.Id)).NeedsTrust)
                    store.SaveProfile(store.ActiveProfile with { Enabled = store.ActiveProfile.Enabled.Where(id => id != mod.Id).ToHashSet() });
                static string Some(IReadOnlyList<string> paths) => string.Join(Tr("、"), paths.Take(3)) + (paths.Count > 3 ? "…" : string.Empty);
                if (broken.Count > 0)
                    op.Notices.Add(Trf($"“{name}”已经导入，但压缩包里有 {broken.Count} 个要装的文件坏了，解压不出来：{Some([.. broken.Order(StringComparer.Ordinal)])}。其余文件都存进了 Mod 库。这个 Mod 不完整，请重新下载，再导入一次。"));
                if (import.HasBrokenModsTxt)
                    op.Notices.Add(Trf($"“{name}”已经导入，但压缩包里的 {analysis.ModsTxtPath} 坏了，读不出来，所以按没有它处理。这些脚本可能没有打开，不会运行：{Some(ScriptsWithoutEnabledFile(files))}。请重新下载，再导入一次。"));
                missing = [.. missing.Where(p => !broken.Contains(p) && !(import.HasBrokenModsTxt && p == analysis.ModsTxtPath))];
                if (missing.Count > 0)
                    op.Notices.Add(Trf($"“{name}”已经导入，但压缩包里有 {missing.Count} 个用不上的文件解压不出来，没有存进 Mod 库：{Some(missing)}。外面的压缩包请先留着。"));
                if (choices.UseBundledLoader && import.CanUseBundledLoader && MayKeepBundledLoader(analysis))
                    await KeepBundledLoader(op, import, source, progress, ct).ConfigureAwait(false);
                return mod;
            }
            finally
            {
                if (!handedOver) DeleteLeftovers(staging);
            }
        });

    /// <summary>
    /// Everything in the archive goes into the library, to the place it has in the archive, whether it is of use or not. When a file that is
    /// not needed cannot be unpacked, the mod itself is imported all the same.
    /// </summary>
    /// <param name="mayLack">Also when needed files are damaged, even all of them. Only when nothing at all comes out of the archive it fails.</param>
    /// <returns>The documents that are there, what could not be unpacked, and which of that is needed.</returns>
    private async Task<(IReadOnlyList<ModFile> Documents, IReadOnlyList<string> Missing, IReadOnlySet<string> Broken)> Extract(ImportSession import, string staging, IReadOnlyList<ModFile> needed, IReadOnlyList<ModFile> documents, bool mayLack, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var all = import.Analysis.Files.Select(f => f.SourcePath).Concat(import.Ignored).ToHashSet(StringComparer.Ordinal);
        var paths = needed.Select(f => f.LibraryPath).ToHashSet(StringComparer.Ordinal);
        var broken = new HashSet<string>(StringComparer.Ordinal);
        ArchiveException? damage = null;
        try
        {
            await archives.ExtractAsync(import.Readable, all, staging, progress, ct).ConfigureAwait(false);
        }
        catch (ArchiveException ex) when (!ex.NoSpace && (all.Count > paths.Count || (mayLack && ex.IsDamaged && all.Count > 1)))
        {
            DeleteLeftovers(staging);
            try
            {
                await archives.ExtractAsync(import.Readable, paths, staging, progress, ct).ConfigureAwait(false);
            }
            catch (ArchiveException inner) when (mayLack && inner.IsDamaged)
            {
                damage = inner;
                DeleteLeftovers(staging);
                await ExtractWhatIsGood(import, staging, [.. paths], progress, ct, onlyDamage: true).ConfigureAwait(false);
                broken.UnionWith(needed.Where(f => !IsThere(staging, f)).Select(f => f.LibraryPath));
            }
            await ExtractWhatIsGood(import, staging, [.. all.Except(paths)], progress, ct).ConfigureAwait(false);
            if (damage is not null && !all.Any(p => File.Exists(InStaging(staging, p)))) ExceptionDispatchInfo.Throw(damage);
        }
        var sizes = import.Analysis.Files.ToDictionary(f => f.SourcePath, f => f.Size, StringComparer.Ordinal);
        var missing = all.Where(p => sizes.TryGetValue(p, out var size) ? !IsThere(staging, p, size) : !File.Exists(InStaging(staging, p))).Order(StringComparer.Ordinal).ToArray();
        return ([.. documents.Where(f => IsReadable(new FileInfo(InStaging(staging, f.LibraryPath)), f))], missing, broken);
    }

    /// <summary>The store writes its own file of this name, and the other two on the way to it.</summary>
    private static bool IsNameOfStore(string path) => new[] { "", ".tmp", ".bak" }.Any(end => path.Equals("ronmods-mod.json" + end, StringComparison.OrdinalIgnoreCase));

    /// <summary>What came with such a name is kept under another one.</summary>
    private static List<ModFile> MakeRoom(string staging, PackageAnalysis analysis)
    {
        var result = new List<ModFile>();
        foreach (var file in analysis.Files.Where(f => IsNameOfStore(f.SourcePath) && File.Exists(InStaging(staging, f.SourcePath))))
        {
            var end = file.SourcePath["ronmods-mod".Length..];
            var name = "ronmods-mod (author)" + end;
            for (var n = 2; File.Exists(InStaging(staging, name)); n++) name = $"ronmods-mod (author {n}){end}";
            File.Move(InStaging(staging, file.SourcePath), InStaging(staging, name));
            result.Add(new ModFile(name, FileKind.Unknown, null, file.Size, false));
        }
        return result;
    }

    /// <summary>A damaged file takes nothing else along: a part that cannot be unpacked is halved until only that file is left.</summary>
    /// <param name="onlyDamage">Any other reason is the same for all files, and is passed on.</param>
    private async Task ExtractWhatIsGood(ImportSession import, string staging, IReadOnlyList<string> paths, IProgress<OperationProgress>? progress, CancellationToken ct, bool onlyDamage = false)
    {
        if (paths.Count == 0) return;
        var part = store.CreateStagingFolder();
        try
        {
            await archives.ExtractAsync(import.Readable, paths.ToHashSet(StringComparer.Ordinal), part, progress, ct).ConfigureAwait(false);
            foreach (var path in paths.Where(p => File.Exists(InStaging(part, p))))
            {
                var to = InStaging(staging, path);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(InStaging(part, path), to);
            }
            return;
        }
        catch (ArchiveException ex) when (!ex.NoSpace && (ex.IsDamaged || !onlyDamage))
        {
            if (paths.Count == 1) return;
        }
        finally { DeleteLeftovers(part); }
        await ExtractWhatIsGood(import, staging, [.. paths.Take(paths.Count / 2)], progress, ct, onlyDamage).ConfigureAwait(false);
        await ExtractWhatIsGood(import, staging, [.. paths.Skip(paths.Count / 2)], progress, ct, onlyDamage).ConfigureAwait(false);
    }

    private static bool IsThere(string folder, ModFile file) => IsThere(folder, file.LibraryPath, file.Size);
    private static bool IsThere(string folder, string path, long size) => new FileInfo(InStaging(folder, path)) is { Exists: true } info && info.Length == size;

    /// <summary>Complete, and something to read. Settings that lie outside every script folder are not: they stay listed as left out, so that the player learns of them.</summary>
    private static bool IsReadable(FileInfo info, ModFile file)
    {
        try
        {
            return info is { Exists: true, LinkTarget: null } && info.Length == file.Size && !ModDocuments.IsData(file.LibraryPath, DocumentText.Decode(File.ReadAllBytes(info.FullName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another program holds it. One document less.
        }
        return false;
    }

    /// <summary>
    /// The archive has no script folder, so its name was only a guess. The mod's folder keeps its name: the player's
    /// settings lie in it.
    /// </summary>
    private static ModFile InFolderOf(ModPackage existing, ModFile file, PackageAnalysis analysis)
    {
        if (analysis.NamedScriptFolder is not { } guess || file.Target is not { } target || file.Kind != FileKind.Ue4ssMod) return file;
        if (existing.Ue4ss?.Folders is not [var folder] || folder == guess || Ue4ssPaths.ModFolder(target) != guess) return file;
        return file with { Target = InFolder(folder, target) };
    }

    private static InstallTarget InFolder(string folder, InstallTarget target) => InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{folder}/{Ue4ssPaths.PathInModFolder(target)}");

    /// <summary>
    /// The folder that was named after the archive is without the numbers at the end, so "AK 47" and "AK 12" would be the same one. When an
    /// unrelated mod has it, this one gets its name in full. A patch is meant for the folder there is.
    /// </summary>
    /// <param name="same">
    /// The mod this was recognised as. Also when it is added as another one it gets the folder that mod has: the same script twice under two names
    /// would run twice, under one name only one of them is installed.
    /// </param>
    private static PackageAnalysis WithFreeFolder(PackageAnalysis analysis, IEnumerable<ModPackage> library, ModPackage? same, bool isPatch)
    {
        if (isPatch || analysis.NamedScriptFolder is not { } guess) return analysis;
        if (same?.Ue4ss?.Folders is { } its && its.Contains(guess, StringComparer.OrdinalIgnoreCase)) return analysis;
        if (same?.Ue4ss?.Folders is [var folder]) return Named(folder, string.Empty);
        if (analysis.NamedScriptFolderInFull is not { } full) return analysis;
        var taken = library.SelectMany(m => m.Files).Where(f => f.Kind == FileKind.Ue4ssMod && f.Target is not null).Select(f => Ue4ssPaths.ModFolder(f.Target!)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return !taken.Contains(guess) || taken.Contains(full) ? analysis : Named(full, Trf($"另一个 Mod 已经用了脚本文件夹“{guess}”，所以这个 Mod 用完整的名字“{full}”。"));

        PackageAnalysis Named(string name, string why) => analysis with
        {
            NamedScriptFolder = name, NamedScriptFolderInFull = null,
            Files = [.. analysis.Files.Select(f => f.Kind == FileKind.Ue4ssMod && f.Target is { } target && Ue4ssPaths.ModFolder(target) == guess ? f with { Target = InFolder(name, target) } : f)],
            Issues = [.. analysis.Issues.Select(i => i.Code == IssueCode.ScriptFolderNamed ? i with { Message = why + i.Message.Replace($"“{guess}”", $"“{name}”", StringComparison.Ordinal) } : i)],
        };
    }

    /// <summary>
    /// Which scripts of UE4SS in the archive are neither the official ones nor those of our copy. In an archive without a UE4SS the author put them
    /// there on purpose; beside one that nobody knows they may be what that build comes with.
    /// </summary>
    private Dictionary<string, BundledScriptState> ChangedBundledScripts(PackageAnalysis analysis, string[] readable)
    {
        var result = new Dictionary<string, BundledScriptState>(StringComparer.Ordinal);
        var scripts = analysis.IsLoaderOnly || analysis.IsBankLoaderOnly || analysis.IsReShadeOnly ? [] : analysis.Files.Where(f => f.BundledScript is not null).ToList();
        if (scripts.Count == 0) return result;
        var ours = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (store.Loader is { } loader)
            foreach (var file in loader.InstallFiles) if (BundledScripts.PlaceOf(file.Target!) is { } place) ours[place] = store.GetSourcePath(loader, file);
        foreach (var file in scripts)
        {
            // A folder comes without checksums.
            var crc = file.Crc ?? (readable is [var folder] && Directory.Exists(folder) ? CrcOf(InStaging(folder, file.SourcePath)) : null);
            if (crc is { } known && (BundledScripts.IsOfficial(file.BundledScript!, file.Size, known) || (ours.TryGetValue(file.BundledScript!, out var own) && CrcOf(own) == known))) continue;
            result[file.SourcePath] = crc is null || analysis.Loader is { Version: null } ? BundledScriptState.Unclear : BundledScriptState.Changed;
        }
        return result;

        static uint? CrcOf(string path)
        {
            try { return BundledScripts.Crc32(File.ReadAllBytes(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>What the library has one copy of, for all mods. The one in a mod's archive is never used.</summary>
    private static bool IsLoader(FileKind kind) => kind is FileKind.Ue4ssCore or FileKind.BankLoader or FileKind.ReShadeCore;

    private static void CheckExtracted(string staging, IReadOnlyList<ModFile> needed)
    {
        var root = Path.GetFullPath(staging);
        foreach (var file in needed)
        {
            if (!SafePath.TryNormalize(file.LibraryPath, out var relative, out var reason))
                throw new ManagerException(Trf($"压缩包里有不安全的路径，已经停止导入，库没有改动：{reason}"));
            var info = new FileInfo(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!info.Exists || (file.Size > 0 && info.Length != file.Size))
                throw new ManagerException(Trf($"解压出来的文件不完整：{file.LibraryPath}。库没有改动。压缩包可能已经损坏，可以重新下载后再导入。"));
        }
    }

    private static void DeleteLeftovers(string staging)
    {
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only temporary files. Often runs while the real failure is already on its way to the user; that one must not be replaced.
        }
    }
}
