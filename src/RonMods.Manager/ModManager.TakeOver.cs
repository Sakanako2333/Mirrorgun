using RonMods.Contracts;

namespace RonMods.Manager;

// Paks and script folders that were put into the game by hand become mods of the library. First everything is copied and compared, and only then
// the old files leave the game folder, to where they can be put back from. Whatever goes wrong before that costs nothing.
public sealed partial class ModManager
{
    public Task<TakeOverPlan> PlanTakeOverAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("查看手动放的 Mod"), ct, async op =>
    {
        RequireLibrary();
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        RequireNoVortex(op, engine, Tr("接管手动放的 Mod"));
        var game = _game!;
        var found = new HandPlaced(game, engine.ManagedTargets);
        var library = Library();
        var mods = new List<HandPlacedMod>();
        foreach (var mod in found.Mods)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new(Tr("正在和 Mod 库比较…"), mods.Count, found.Mods.Count));
            var analysis = analyzer.Analyze(new PackageListing(NameOfSource(mod), [.. mod.Files.Select(f => new PackageEntry(HandPlaced.SwitchedOn(f.Path), f.Size))], []));
            var paths = mod.Files.ToDictionary(f => HandPlaced.SwitchedOn(f.Path), f => HandPlaced.Full(game, f.Path), StringComparer.Ordinal);
            var name = mod is { Kind: HandPlacedKind.Pak } && !IsFolder(mod) && analysis.SuggestedName.Trim() is { Length: > 0 } better ? better : mod.Name;
            mods.Add(mod with { Name = name, SameAs = FindSameContent(p => paths[p], analysis, library, ct)?.Name });
        }
        var taken = mods.SelectMany(m => m.Files).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsLeft(string path)
        {
            if (!path.EndsWith('/')) return !taken.Contains(path);
            try { return Directory.EnumerateFiles(HandPlaced.Full(game, path), "*", SearchOption.AllDirectories).Any(f => !taken.Contains(Path.GetRelativePath(game.RootPath, f).Replace(Path.DirectorySeparatorChar, '/'))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
        return new TakeOverPlan(mods, [.. BuildResetPlan(game, engine).ForeignFiles.Where(IsLeft)]) { Unread = found.Unread };
    }, publish: false);

    private static bool IsFolder(HandPlacedMod mod) => mod.Files.All(f => f.Path != mod.Place);

    /// <summary>A pak is called like its file, as when it is dropped into the window.</summary>
    private static string NameOfSource(HandPlacedMod mod) => IsFolder(mod) ? mod.Name : Path.GetFileName(HandPlaced.SwitchedOn(mod.Place));

    public async Task<TakeOverResult> TakeOverAsync(IReadOnlyList<TakeOverMod> mods, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mods);
        await Enqueue(Tr("接管手动放的 Mod"), ct, async op =>
        {
            RequireLibrary();
            await RequireTakeOver(op, ct).ConfigureAwait(false);
            RequireSpace(mods);
        }).ConfigureAwait(false);

        var added = new List<Guid>();
        var kept = new List<TakeOverMod>();
        var failed = new List<string>();
        var known = 0;
        try
        {
            foreach (var (index, mod) in mods.Index())
            {
                ct.ThrowIfCancellationRequested();
                var label = Trf($"正在存入 {mod.Name}（{index + 1}/{mods.Count}）");
                progress?.Report(new(label, 0, 0));
                try
                {
                    if (await TakeIn(mod, progress is null ? null : new Relabelled(progress, label), ct).ConfigureAwait(false) is { } id) added.Add(id);
                    else known++;
                    kept.Add(mod);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed.Add(Trf($"{mod.Name}：{Translate(ex, Tr("接管手动放的 Mod")).Message}"));
                }
            }
        }
        catch (OperationCanceledException)
        {
            return new(added, 0, failed, []) { Cancelled = true };
        }
        progress?.Report(new(Tr("正在把原来的文件移到一边…"), 0, 0));
        var notMoved = kept.Count == 0 ? [] : await Enqueue(Tr("把原来的文件移到一边"), CancellationToken.None, op => MoveAside(op, kept, progress)).ConfigureAwait(false);
        return new(added, known, failed, notMoved);
    }

    private async Task<IDeploymentEngine> RequireTakeOver(Op op, CancellationToken ct)
    {
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        RequireNotRunning(Tr("接管手动放的 Mod"));
        RequireNoVortex(op, engine, Tr("接管手动放的 Mod"));
        return engine;
    }

    /// <summary>A copy goes into the library, and the old files go there as well when that is another drive.</summary>
    private void RequireSpace(IReadOnlyList<TakeOverMod> mods)
    {
        var parts = mods.SelectMany(m => m.Parts).ToList();
        var library = Path.GetFullPath(store.LibraryRoot);
        var moves = OperatingSystem.IsWindows() && !string.Equals(Path.GetPathRoot(library), Path.GetPathRoot(Path.GetFullPath(_game!.RootPath)), StringComparison.OrdinalIgnoreCase);
        var needed = parts.Where(p => p.SameAs is null).Sum(p => p.Size) + (moves ? parts.Sum(p => p.Size) : 0);
        long free;
        try { free = new DriveInfo(Path.GetPathRoot(library)!).AvailableFreeSpace; }
        // Not every drive can tell. Copying reports a full one.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return; }
        if (free < needed)
            throw new ManagerException(Trf($"Mod 库所在的硬盘空间不够：需要 {Gigabytes(needed)} GB，只剩 {Gigabytes(free)} GB。什么都没有改动。可以少选一些，或者先清理空间。"));

        static string Gigabytes(long bytes) => (bytes / 1073741824.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---- into the library ----

    /// <returns>The new mod; null when the library has the very same one already.</returns>
    private async Task<Guid?> TakeIn(TakeOverMod mod, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var game = _game!;
        if (mod.Parts.Any(p => !HandPlaced.IsAsSeen(game, p))) throw new ManagerException(Tr("它的文件在你选择之后变过，没有接管。请重新打开这个窗口再看一次。"));
        if (TakeOverMod.Clash(mod.Parts) is { } twice) throw new ManagerException(Trf($"里面有两个 {twice}，在游戏里会放到同一个位置，不能绑在一起，所以没有接管。请把它们分开。"));
        var staging = string.Empty;
        try
        {
            IReadOnlyList<string> sources;
            // Where each file lies in the package, and so in the library.
            Dictionary<string, HandPlacedFile> inside;
            if (mod.Parts.All(CanBeReadInPlace) && mod.Parts.Select(p => Path.GetFileName(p.Place)).Distinct(StringComparer.OrdinalIgnoreCase).Count() == mod.Parts.Count)
            {
                sources = [.. mod.Parts.Select(p => HandPlaced.Full(game, p.Place))];
                inside = mod.Parts.SelectMany(p => p.Files.Select(f => (File: f, Path: !IsFolder(p) ? Path.GetFileName(p.Place) : (mod.Parts.Count == 1 ? string.Empty : Path.GetFileName(p.Place) + "/") + f.Path[(p.Place.Length + 1)..])))
                    .ToDictionary(f => f.Path, f => f.File, StringComparer.Ordinal);
            }
            else
            {
                // Scripts and logic mods are recognised by their folders, and one that is off has another name. Few of them are big.
                inside = mod.Parts.SelectMany(p => p.Files).DistinctBy(f => HandPlaced.SwitchedOn(f.Path), StringComparer.OrdinalIgnoreCase).ToDictionary(f => HandPlaced.SwitchedOn(f.Path), StringComparer.Ordinal);
                if (inside.Count != mod.Parts.Sum(p => p.Files.Count)) throw new InvalidOperationException("Two files of one place.");
                staging = await Enqueue(Tr("接管手动放的 Mod"), ct, _ => Task.FromResult(store.CreateStagingFolder()), publish: false).ConfigureAwait(false);
                var package = Path.Combine(staging, NameOfSource(mod.Parts[0]));
                foreach (var (path, file) in inside) await CopyFile(HandPlaced.Full(game, file.Path), InStaging(package, path), ct).ConfigureAwait(false);
                sources = [package];
                // A single pak is the package itself, as when it is dropped into the window.
                if (inside.Count == 1 && mod.Parts[0].Kind == HandPlacedKind.Pak && !IsLogicMod(mod.Parts[0]))
                {
                    var (path, file) = inside.Single();
                    sources = [InStaging(package, path)];
                    inside = new(StringComparer.Ordinal) { [Path.GetFileName(path)] = file };
                }
            }

            await using var session = await BeginImport(sources, asNew: true, ct, everyScript: true).ConfigureAwait(false);
            if (session.SameContent is not null) return null;
            var choices = ImportChoices.Defaults(session.Analysis);
            var stored = await CommitImportAsync(session, choices with
            {
                Name = mod.Name,
                ImportDisabled = true,
                UseBundledLoader = false,
                // They were all in the game together, so nobody has to choose between them.
                SelectedOptions = session.Analysis.Variants.ToDictionary(v => v.Id, IReadOnlySet<string> (v) => v.Mode == SelectionMode.AnyNumber ? v.Options.Select(o => o.Id).ToHashSet()
                    : choices.SelectedOptions[v.Id] is { Count: 1 } one ? one : new HashSet<string> { v.Options[0].Id }),
            }, replaceModId: null, progress, ct).ConfigureAwait(false);
            try
            {
                if (await Enqueue(Tr("核对存进 Mod 库的文件"), ct, _ => Task.FromResult(WhatIsMissing(stored.Id, mod, inside, ct)), publish: false).ConfigureAwait(false) is { } problem)
                    throw new ManagerException(problem);
            }
            catch
            {
                await RemoveModAsync(stored.Id, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            return stored.Id;
        }
        finally
        {
            if (staging.Length > 0) DeleteLeftovers(staging);
        }
    }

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

    /// <summary>Why the files may not leave the game: null when the library has every one of them, and each part of the mod can be installed from there.</summary>
    private string? WhatIsMissing(Guid id, TakeOverMod mod, Dictionary<string, HandPlacedFile> inside, CancellationToken ct)
    {
        var package = FindMod(id);
        foreach (var (path, file) in inside)
        {
            ct.ThrowIfCancellationRequested();
            if (!SameContent(HandPlaced.Full(_game!, file.Path), store.GetSourcePath(package, new ModFile(path, FileKind.Unknown, null, file.Size, false))))
                return Trf($"存进 Mod 库的 {Path.GetFileName(path)} 和游戏里的不一样，没有接管。可以再试一次。");
        }
        var installed = package.InstallFiles.Select(f => f.LibraryPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var places = inside.ToDictionary(f => f.Value.Path, f => f.Key, StringComparer.Ordinal);
        return mod.Parts.FirstOrDefault(p => !p.Files.Any(f => installed.Contains(places[f.Path]))) is { } part
            ? Trf($"管理器认不出 {part.Name} 该怎么装，接管以后就用不了了，所以没有接管。") : null;
    }

    // ---- out of the game ----

    private async Task<IReadOnlyList<string>> MoveAside(Op op, IReadOnlyList<TakeOverMod> mods, IProgress<OperationProgress>? progress)
    {
        var problems = new List<string>();
        void Stays(TakeOverMod mod, string why) => problems.Add(Trf($"{mod.Name}：{why}"));
        IDeploymentEngine engine;
        try { engine = await RequireTakeOver(op, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            foreach (var mod in mods) Stays(mod, Translate(ex, Tr("把原来的文件移到一边")).Message);
            return problems;
        }
        var ready = new List<TakeOverMod>();
        foreach (var mod in mods)
            if (mod.Parts.All(p => HandPlaced.IsAsSeen(_game!, p))) ready.Add(mod);
            else Stays(mod, Tr("游戏里的文件在存进 Mod 库之后又变过，所以留在原处。"));
        if (ready.Count == 0) return problems;
        op.Mutated = true;
        try
        {
            // Together, so that there is one entry to put back and not one for each.
            await engine.SetAsideAsync(TargetsOf(ready), progress, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ready.Count > 1)
        {
            // One file that is in use must not keep all the others in the game.
            foreach (var mod in ready)
            {
                try { await engine.SetAsideAsync(TargetsOf([mod]), progress, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception one) when (one is not OperationCanceledException) { Stays(mod, Translate(one, Tr("把原来的文件移到一边")).Message); }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Stays(ready[0], Translate(ex, Tr("把原来的文件移到一边")).Message);
        }
        return problems;
    }

    private static InstallTarget[] TargetsOf(IEnumerable<TakeOverMod> mods) =>
        [.. mods.SelectMany(m => m.Parts).SelectMany(p => p.IsWholeFolder ? [p.Place] : p.Files.Select(f => f.Path)).Select(p => InstallTarget.Create(TargetRoot.Game, p))];

    private sealed class Relabelled(IProgress<OperationProgress> inner, string label) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => inner.Report(value with { Message = label });
    }
}
