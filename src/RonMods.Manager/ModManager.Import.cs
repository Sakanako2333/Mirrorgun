using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>How long the first dialog may wait for the archive hash when nothing cheaper found a match.</summary>
    private static readonly TimeSpan HashWait = TimeSpan.FromMilliseconds(700);

    private sealed class ImportSession(IReadOnlyList<string> paths, ImportMatch match, IReadOnlyList<ModPackage> library,
        Task<string?> hash, CancellationTokenSource hashCancel, ModPackage? currentLoader, bool canUseBundledLoader, FoundRonbank? ronbank, ModPackage? currentBankLoader) : IImportSession
    {
        public IReadOnlyList<string> SourcePaths => paths;
        public PackageAnalysis Analysis => match.Analysis;
        public Task<string?> Hash => hash;
        public ModPackage? CurrentLoader => currentLoader;
        public bool CanUseBundledLoader => canUseBundledLoader;
        public FoundRonbank? FoundRonbank => ronbank;
        public RonbankCheck? Ronbank => match.Analysis.IsBankLoaderOnly ? ronbank?.Check : null;
        public ModPackage? CurrentBankLoader => currentBankLoader;
        public volatile bool Committed;
        public volatile bool Disposed;

        /// <summary>
        /// The same archive (by hash) wins over a look-alike. The hash of a big file may only arrive after the
        /// dialog is open, so this can change from null or a look-alike to the exact mod.
        /// </summary>
        public ModPackage? ExistingMod => SameArchive ?? match.Existing;
        public ExistingRelation Relation => SameArchive is null ? match.Relation : ExistingRelation.SameMod;
        public IReadOnlyDictionary<string, PatchedMod> PatchFor => match.PatchFor;

        private ModPackage? SameArchive =>
            hash.IsCompletedSuccessfully && hash.Result is { } sha ? library.FirstOrDefault(m => string.Equals(m.Source.Sha256, sha, StringComparison.OrdinalIgnoreCase)) : null;

        public async ValueTask DisposeAsync()
        {
            // Nothing is on disk outside CommitImportAsync, which cleans up after itself.
            if (Disposed) return;
            Disposed = true;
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

    private ImportMatch Compare(string[] sources, PackageAnalysis analysis, IReadOnlyList<ModPackage> library) =>
        ImportMatch.Find(analysis, library, store.ActiveProfile.Enabled, NamesAround(sources), name => analyzer.Analyze(new PackageListing(name, [], [])).SuggestedName.Trim());

    public Task<IImportSession> BeginImportAsync(IReadOnlyList<string> paths, CancellationToken ct) => Enqueue<IImportSession>(Tr("读取要导入的文件"), ct, async _ =>
    {
        if (paths is null || paths.Count == 0) throw new ManagerException(Tr("没有选择要导入的文件。"));
        var sources = paths.ToArray();
        var hashCancel = new CancellationTokenSource();
        // Starts now and runs next to listing and the dialog, so the commit rarely has to wait for it.
        var hash = sources.Length == 1 && File.Exists(sources[0])
            ? Task.Run(() => HashFile(sources[0], hashCancel.Token))
            : Task.FromResult<string?>(null);
        try
        {
            var listing = await archives.ListAsync(sources, ct).ConfigureAwait(false);
            var ronbank = await FindRonbank(sources, listing, ct).ConfigureAwait(false);
            listing = listing with { RonbankDll = ronbank?.Entry };
            var analysis = WithFolderName(sources, listing, analyzer.Analyze(listing));
            var library = store.Mods.ToArray();
            var match = Compare(sources, analysis, library);
            if (match.Existing is null && !hash.IsCompleted && library.Any(m => m.Source.Sha256 is not null))
                await Task.WhenAny(hash, Task.Delay(HashWait, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new ImportSession(sources, match, library, hash, hashCancel, store.Loader, MayKeepBundledLoader(analysis), ronbank, store.BankLoader);
        }
        catch
        {
            await hashCancel.CancelAsync().ConfigureAwait(false);
            await ((Task)hash).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            hashCancel.Dispose();
            throw;
        }
    }, publish: false);

    public Task<ModPackage> CommitImportAsync(IImportSession session, ImportChoices choices, bool replaceExisting, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Commit(session, choices, import => !replaceExisting ? null
            : import.ExistingMod?.Id ?? throw new ManagerException(Tr("没有可以更新的同名 mod，库没有改动。可以作为新 mod 导入。")), progress, ct);

    public Task<ModPackage> CommitImportAsync(IImportSession session, ImportChoices choices, Guid? replaceModId, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Commit(session, choices, _ => replaceModId, progress, ct);

    private Task<ModPackage> Commit(IImportSession session, ImportChoices choices, Func<ImportSession, Guid?> toReplace, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Enqueue(Tr("导入 mod"), ct, async op =>
        {
            if (session is not ImportSession import || import.Disposed || import.Committed)
                throw new ManagerException(Tr("这次导入已经结束，库没有改动。请重新选择文件导入。"));
            RequireLibrary();
            var analysis = import.Analysis;
            if (analysis.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Blocking) is { } blocking)
                throw new ManagerException(blocking.Message);

            if (analysis is { IsLoaderOnly: true, Loader: not null } or { IsBankLoaderOnly: true, BankLoader: not null })
            {
                var loaderHash = await import.Hash.WaitAsync(ct).ConfigureAwait(false);
                var loaderSource = analysis.Source with { Sha256 = loaderHash ?? analysis.Source.Sha256 };
                var kept = await (analysis is { IsLoaderOnly: true, Loader: { } onlyLoader }
                    ? KeepLoader(op, import, onlyLoader, loaderSource, progress, ct)
                    : KeepBankLoader(op, import, analysis.BankLoader!, choices.TrustBankLoader, loaderSource, progress, ct)).ConfigureAwait(false);
                import.Committed = true;
                return kept;
            }

            // The store keeps its own file under this name at the root of every mod folder.
            var resolved = analyzer.Resolve(analysis, choices).Where(f => !string.Equals(f.LibraryPath, "ronmods-mod.json", StringComparison.OrdinalIgnoreCase)).ToArray();
            static bool Needed(ModFile f) => f.Selected && f.Target is not null && f.Kind.CanDeploy() && f.Kind is not (FileKind.Ue4ssCore or FileKind.BankLoader);
            var needed = resolved.Where(Needed).ToArray();
            if (needed.Length == 0)
                throw new ManagerException(Tr("按现在的选择，没有可以安装的文件，库没有改动。可以回到上一步换一种选择。"));
            // Only installable files go into the library; the rest stays listed as left out, so that
            // "Selected" always means "this file is in the library".
            var files = resolved.Select(f => Needed(f) || !f.Selected ? f : f with { Selected = false }).ToList();

            ModPackage? existing = null;
            if (toReplace(import) is { } target)
            {
                existing = store.Mods.FirstOrDefault(m => m.Id == target)
                    ?? throw new ManagerException(Tr("要更新的 mod 已经不在库里，库没有改动。可以作为新 mod 导入。"));
                RequireNotExporting(existing, Tr("更新"));
                needed = [.. needed.Select(f => InFolderOf(existing, f, analysis))];
                files = [.. files.Select(f => InFolderOf(existing, f, analysis))];
            }
            var name = string.IsNullOrWhiteSpace(choices.Name) ? analysis.SuggestedName.Trim() : choices.Name.Trim();
            if (name.Length == 0) throw new ManagerException(Tr("名称不能为空，库没有改动。"));

            var sha = await import.Hash.WaitAsync(ct).ConfigureAwait(false);
            var source = analysis.Source with { Sha256 = sha ?? analysis.Source.Sha256 };
            source = existing is not null ? KeepLink(existing.Source, source) : source with { IsPatch = choices.AsPatch };
            // Nobody was asked, or it was imported before 0.5.1.
            if (source.IsPatch is null && import.PatchFor.Count > 0) source = source with { IsPatch = true };

            var generated = await MissingEnabledFiles(import, needed, ct).ConfigureAwait(false);
            // One of that name that was left out would be a second entry for the same place.
            files.RemoveAll(f => generated.Any(g => string.Equals(g.LibraryPath, f.LibraryPath, StringComparison.OrdinalIgnoreCase)));
            files.AddRange(generated);

            var staging = store.CreateStagingFolder();
            var handedOver = false;
            try
            {
                await archives.ExtractAsync(import.SourcePaths, needed.Select(f => f.LibraryPath).ToHashSet(StringComparer.Ordinal), staging, progress, ct).ConfigureAwait(false);
                CheckExtracted(staging, needed);
                foreach (var file in generated) WriteGenerated(staging, file.LibraryPath, string.Empty);
                ct.ThrowIfCancellationRequested();
                op.Mutated = true;
                var mod = existing is null
                    ? store.AddMod(staging, name, analysis.SuggestedVersion, source, files, store.Settings.EnableAfterImport)
                    : store.ReplaceMod(existing.Id, staging, analysis.SuggestedVersion, source, files);
                handedOver = true;
                import.Committed = true;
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
    /// The archive has no script folder, so its name was only a guess. The mod's folder keeps its name: the player's
    /// settings lie in it.
    /// </summary>
    private static ModFile InFolderOf(ModPackage existing, ModFile file, PackageAnalysis analysis)
    {
        if (analysis.NamedScriptFolder is not { } guess || file.Target is not { } target || file.Kind != FileKind.Ue4ssMod) return file;
        if (existing.Ue4ss?.Folders is not [var folder] || folder == guess || Ue4ssPaths.ModFolder(target) != guess) return file;
        return file with { Target = InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{folder}/{Ue4ssPaths.PathInModFolder(target)}") };
    }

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
            // Runs while the real failure is already on its way to the user; that one must not be replaced.
        }
    }
}
