using RonMods.Contracts;

namespace RonMods.Manager;

// Paks and script folders that were put into the game by hand become mods of the library. First everything is copied and compared, and only then
// the old files leave the game folder, to where they can be put back from. Whatever goes wrong before that costs nothing.
public sealed partial class ModManager
{
    /// <summary>One file with the part it belongs to. The key it is kept by is its place in the package, and so in the library.</summary>
    private sealed record PlacedFile(HandPlacedMod Part, HandPlacedFile File);

    /// <summary>What is in the library for a mod that may leave the game.</summary>
    /// <param name="Files">As they were when they were compared, full path and stamp. Another window can change the library meanwhile.</param>
    private sealed record Stored(TakeOverMod Mod, Guid Id, bool IsNew, IReadOnlyList<(string Path, long Size, long Written)> Files);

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
            var (analysis, inside) = Analyse([mod]);
            var name = mod is { Kind: HandPlacedKind.Pak } && !IsFolder(mod) && analysis.SuggestedName.Trim() is { Length: > 0 } better ? better : mod.Name;
            var same = FindSameContent(AsOnDisk(p => HandPlaced.Full(game, inside[p].File.Path)), analysis, library, ct, all: true);
            mods.Add(mod with { Name = name, SameAs = same?.Name, SameAsId = same?.Id });
        }
        FindBound(mods, library, ct);
        var taken = mods.SelectMany(m => m.Files).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsLeft(string path)
        {
            if (!path.EndsWith('/')) return !taken.Contains(path);
            try { return Directory.EnumerateFiles(HandPlaced.Full(game, path), "*", SearchOption.AllDirectories).Any(f => !taken.Contains(Path.GetRelativePath(game.RootPath, f).Replace(Path.DirectorySeparatorChar, '/'))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
        return new TakeOverPlan(mods, [.. BuildResetPlan(game, engine).ForeignFiles.Where(IsLeft)]) { Unread = found.Unread };
    }, publish: false);

    /// <summary>
    /// Several that were bound and stored as one mod before the player stopped. Each of them alone is not the same as it, but together they are.
    /// </summary>
    private void FindBound(List<HandPlacedMod> mods, IReadOnlyList<ModPackage> library, CancellationToken ct)
    {
        foreach (var package in library)
        {
            var parts = mods.Index().Where(m => m.Item.SameAsId is null && m.Item.Files.Where(f => !HandPlaced.IsJunk(f.Path)).All(f => package.Files.Any(p => p.Size == f.Size && p.LibraryPath.EndsWith("/" + Path.GetFileName(HandPlaced.SwitchedOn(m.Item, f.Path)), StringComparison.OrdinalIgnoreCase)
                || p.LibraryPath.Equals(Path.GetFileName(HandPlaced.SwitchedOn(m.Item, f.Path)), StringComparison.OrdinalIgnoreCase)))).ToList();
            if (parts.Count < 2 || TakeOverMod.Clash(parts.Select(p => p.Item)) is not null) continue;
            var (analysis, inside) = Analyse([.. parts.Select(p => p.Item)]);
            if (FindSameContent(AsOnDisk(p => HandPlaced.Full(_game!, inside[p].File.Path)), analysis, [package], ct, all: true) is null) continue;
            foreach (var (index, part) in parts) mods[index] = part with { SameAs = package.Name, SameAsId = package.Id, IsPartOfSame = true };
        }
    }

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

    public async Task<TakeOverResult> TakeOverAsync(IReadOnlyList<TakeOverMod> mods, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mods);
        await Enqueue(Tr("接管手动放的 Mod"), ct, async op =>
        {
            RequireLibrary();
            await RequireTakeOver(op, ct).ConfigureAwait(false);
            RequireSpace(mods);
        }).ConfigureAwait(false);

        var stored = new List<Stored>();
        var failed = new List<string>();
        TakeOverResult Stopped() => new([.. stored.Where(s => s.IsNew).Select(s => s.Id)], 0, failed, []) { Cancelled = true };
        try
        {
            foreach (var (index, mod) in mods.Index())
            {
                ct.ThrowIfCancellationRequested();
                var label = Trf($"正在存入 {mod.Name}（{index + 1}/{mods.Count}）");
                progress?.Report(new(label, 0, 0));
                try
                {
                    stored.Add(await TakeIn(mod, progress is null ? null : new Relabelled(progress, label), ct).ConfigureAwait(false));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed.Add(Trf($"{mod.Name}：{Translate(ex, Tr("接管手动放的 Mod")).Message}"));
                }
            }
            progress?.Report(new(Tr("正在把原来的文件移到一边…"), 0, 0));
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) { return Stopped(); }

        List<(Stored Mod, string Why)> stay = [];
        try
        {
            if (stored.Count > 0) stay = await Enqueue(Tr("把原来的文件移到一边"), ct, op => MoveAside(op, stored, progress, ct)).ConfigureAwait(false);
        }
        // The engine has undone what it had begun.
        catch (OperationCanceledException) { return Stopped(); }
        var stays = stay.Select(s => s.Mod).ToHashSet();
        return new([.. stored.Where(s => s.IsNew).Select(s => s.Id)], stored.Count(s => !s.IsNew && !stays.Contains(s)), failed, [.. stay.Select(s => Trf($"{s.Mod.Mod.Name}：{s.Why}"))])
        {
            CanBePutBack = stays.Count < stored.Count, StillInGame = stays.Count(s => s.IsNew),
        };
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

    private async Task<Stored> TakeIn(TakeOverMod mod, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var game = _game!;
        if (mod.Parts.Any(p => !HandPlaced.IsAsSeen(game, p))) throw new ManagerException(Tr("它的文件在你选择之后变过，没有接管。请重新打开这个窗口再看一次。"));
        if (TakeOverMod.Clash(mod.Parts) is { } twice) throw new ManagerException(Trf($"里面有两个 {twice}，在一个 Mod 里只能装其中一个，所以没有接管。"));
        var staging = string.Empty;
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

            await using var session = await BeginImport(sources, asNew: true, ct, asPlaced: a => AsPlaced(a, inside)).ConfigureAwait(false);
            if (session.SameContent is { } same)
                return await Enqueue(Tr("核对存进 Mod 库的文件"), ct, _ => Task.FromResult(Compared(mod, same, inside, isNew: false, ct)), publish: false).ConfigureAwait(false);
            var added = await CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { Name = mod.Name, ImportDisabled = true, UseBundledLoader = false }, replaceModId: null, progress, ct).ConfigureAwait(false);
            try
            {
                return await Enqueue(Tr("核对存进 Mod 库的文件"), ct, op =>
                {
                    var stored = Compared(mod, added, inside, isNew: true, ct);
                    string[] folders = [.. mod.Parts.Where(p => p.Kind == HandPlacedKind.Script).Select(p => p.Name)];
                    if (folders.Length > 0)
                    {
                        op.Mutated = true;
                        store.UpdateMod(FindMod(added.Id) with { SettingsReset = SettingsReset.ForTakenOver(folders) });
                    }
                    return Task.FromResult(stored);
                }, publish: false).ConfigureAwait(false);
            }
            catch
            {
                // Only the import is undone. Removing a mod would also delete the settings that are kept for a script of this name.
                await Enqueue(Tr("接管手动放的 Mod"), CancellationToken.None, op => { op.Mutated = true; return Task.FromResult(store.RemoveModIfUnchanged(added)); }).ConfigureAwait(false);
                throw;
            }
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

    /// <summary>The library has every file with this content, and every pak and script goes into the game from there. Otherwise it says why not.</summary>
    private Stored Compared(TakeOverMod mod, ModPackage package, IReadOnlyDictionary<string, PlacedFile> inside, bool isNew, CancellationToken ct)
    {
        // As the profile has it, which is how it was compared before.
        package = Library().FirstOrDefault(m => m.Id == package.Id) ?? FindMod(package.Id);
        var installed = package.InstallFiles.Select(f => f.LibraryPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = new List<(string, long, long)>();
        // One that was there before may have another order of folders, and has been compared already.
        var places = isNew ? inside.Keys.ToDictionary(p => p, p => p, StringComparer.Ordinal)
            : Match(AsOnDisk(p => HandPlaced.Full(_game!, inside[p].File.Path)), AsPlaced(analyzer.Analyze(new PackageListing(NameOfSource(mod.Parts[0]), [.. inside.Where(f => !HandPlaced.IsJunk(f.Key)).Select(f => new PackageEntry(f.Key, f.Value.File.Size))], [])), inside).Files, package, all: true, ct)
                ?.ToDictionary(m => m.Key, m => m.Value.LibraryPath, StringComparer.Ordinal) ?? throw new ManagerException(Tr("Mod 库里的文件刚刚变过，没有接管。可以再试一次。"));
        foreach (var (path, file) in inside)
        {
            ct.ThrowIfCancellationRequested();
            if (!places.TryGetValue(path, out var place)) continue; // left by an operating system
            var full = store.GetSourcePath(package, new ModFile(place, FileKind.Unknown, null, file.File.Size, false));
            if (isNew && !SameContent(HandPlaced.Full(_game!, file.File.Path), full))
                throw new ManagerException(Trf($"存进 Mod 库的 {Path.GetFileName(path)} 和游戏里的不一样，没有接管。可以再试一次。"));
            var now = new FileInfo(full);
            files.Add((full, now.Length, now.LastWriteTimeUtc.Ticks));
            var works = file.Part.Kind == HandPlacedKind.Pak ? HandPlaced.IsPak(path) : HandPlaced.IsEntry(file.Part, file.File.Path);
            if (works && !installed.Contains(place)) throw new ManagerException(Trf($"管理器不知道 {Path.GetFileName(path)} 该怎么装，接管以后就用不了了，所以没有接管。"));
        }
        return new(mod, package.Id, isNew, files);
    }

    // ---- out of the game ----

    private async Task<List<(Stored, string)>> MoveAside(Op op, IReadOnlyList<Stored> mods, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var stay = new List<(Stored, string)>();
        IDeploymentEngine engine;
        try { engine = await RequireTakeOver(op, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var why = Translate(ex, Tr("把原来的文件移到一边")).Message;
            return [.. mods.Select(m => (m, why))];
        }
        var ready = new List<Stored>();
        foreach (var mod in mods)
            if (!mod.Files.All(IsStillThere)) stay.Add((mod, Tr("Mod 库里的那份刚刚被改过或删掉了，所以游戏里的文件留在原处。")));
            else if (!mod.Mod.Parts.All(p => HandPlaced.IsAsSeen(_game!, p))) stay.Add((mod, Tr("游戏里的文件在存进 Mod 库之后又变过，所以留在原处。")));
            else if (InUse(mod) is { } held) stay.Add((mod, Trf($"{held} 正被别的程序占用。请关掉占用它的程序，再接管一次。")));
            else ready.Add(mod);
        if (ready.Count == 0) return stay;
        op.Mutated = true;
        // Together, so that there is one entry to put back and not one for each.
        try { await Move(ready).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException && ready.Count > 1)
        {
            // Whatever is wrong with one of them must not keep all the others in the game.
            var gone = new List<string>();
            foreach (var mod in ready)
            {
                if (!mod.Files.All(IsStillThere))
                {
                    stay.Add((mod, Tr("Mod 库里的那份刚刚被改过或删掉了，所以游戏里的文件留在原处。")));
                    continue;
                }
                try { gone.Add((await Move([mod]).ConfigureAwait(false)).Id); }
                catch (OperationCanceledException)
                {
                    // Cancelled means that nothing has left the game. What cannot go back is where it can be put back from later.
                    foreach (var id in gone)
                        try { await engine.PutBackAsync(id, null, CancellationToken.None).ConfigureAwait(false); }
                        catch (Exception back) when (back is not OperationCanceledException) { op.Notices.Add(Trf($"取消以后，有的文件没能放回游戏：{Translate(back, Tr("把文件放回游戏")).Message}可以在设置里再放一次。")); }
                    throw;
                }
                catch (Exception one) { stay.Add((mod, Translate(one, Tr("把原来的文件移到一边")).Message)); }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            stay.Add((ready[0], Translate(ex, Tr("把原来的文件移到一边")).Message));
        }
        return stay;

        // The engine compares once more, right before it moves them.
        Task<SetAsideEntry> Move(IReadOnlyList<Stored> which)
        {
            var parts = which.SelectMany(m => m.Mod.Parts).ToList();
            return engine.SetAsideAsync([.. parts.SelectMany(p => p.IsWholeFolder ? [p.Place] : p.Files.Select(f => f.Path)).Select(p => InstallTarget.Create(TargetRoot.Game, p))], [.. parts.SelectMany(p => p.Files)], progress, ct);
        }

        static bool IsStillThere((string Path, long Size, long Written) file) => new FileInfo(file.Path) is { Exists: true } now && now.Length == file.Size && now.LastWriteTimeUtc.Ticks == file.Written;
    }

    /// <summary>Only Windows keeps an open file from being moved. Asked beforehand, the others still go together.</summary>
    private string? InUse(Stored mod)
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var file in mod.Mod.Parts.SelectMany(p => p.Files))
        {
            try { using var _ = new FileStream(HandPlaced.Full(_game!, file.Path), FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Path.GetFileName(file.Path); }
        }
        return null;
    }

    private sealed class Relabelled(IProgress<OperationProgress> inner, string label) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => inner.Report(value with { Message = label });
    }
}
