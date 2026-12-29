using RonMods.Contracts;

namespace RonMods.Archives;

/// <summary>Reads zip, 7z and rar archives, folders and loose files. Writes only below the destination it is given.</summary>
public sealed class ArchiveService : IArchiveService
{
    private readonly Func<string, long?> _freeSpace;

    public ArchiveService() : this(DiskSpace.Free) { }

    /// <param name="freeSpace">Free bytes on the disk that holds the given folder, or null when unknown.</param>
    internal ArchiveService(Func<string, long?> freeSpace) => _freeSpace = freeSpace;

    /// <summary>Set by the last extraction; lets tests see that solid 7z blocks were read in one pass.</summary>
    internal (int BlocksOpened, bool SlowPath) LastSevenZipRun { get; private set; }

    public bool CanOpen(string path)
    {
        try { return !string.IsNullOrWhiteSpace(path) && SourceResolver.CanOpen(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public Task<PackageListing> ListAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var watch = new Watch(ct);
        var nothingWritten = Tr("没有写入任何文件。");
        // SharpCompress is fastest and most reliable through its synchronous API, so the work runs on a pool thread.
        return Supervise(() => Translate(() =>
        {
            var source = SourceResolver.Resolve(paths);
            if (source is LooseSource loose)
            {
                using (watch.Io()) return new LooseFiles(loose).BuildPlan(watch).ToListing(source.Name);
            }
            using var archive = OpenedArchive.Open((ArchiveSource)source, watch);
            return archive.BuildPlan().ToListing(source.Name);
        }, paths, nothingWritten), watch, paths, () => { }, () => nothingWritten);
    }

    public Task ExtractAsync(IReadOnlyList<string> paths, IReadOnlySet<string> entries, string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(destination);
        var watch = new Watch(ct);
        var state = new ExtractState();
        return Supervise<object?>(() => { Extract(paths, entries, destination, progress, watch, state); return null; }, watch, paths, state.Remove, state.WhatHappened);
    }

    /// <summary>Shared between the worker and its supervisor, which cleans up if the worker never comes back.</summary>
    private sealed class ExtractState
    {
        private readonly Lock _gate = new();
        private bool _cleanedUp = true;

        public Destination? Target { get; set; }

        public void Remove()
        {
            lock (_gate)
            {
                if (Target is not null) _cleanedUp = Target.Remove();
            }
        }

        public string WhatHappened() => _cleanedUp ? Tr("已解压出的部分已经删除。") : Trf($"已解压出的部分没能删除干净，可以手动删除“{Target?.Root}”。");
    }

    private Task<T> Supervise<T>(Func<T> work, Watch watch, IReadOnlyList<string> paths, Action onAbandon, Func<string> whatHappenedToFiles)
    {
        var name = paths.Count > 0 ? SourceResolver.NameOf(paths[0]) : string.Empty;
        return Supervisor.Run(work, watch, onAbandon, () =>
        {
            var failure = Failure.Damaged(name);
            return new ArchiveException(failure.What + whatHappenedToFiles() + failure.Advice);
        }, StallLimit, CancelGrace);
    }

    internal TimeSpan StallLimit { get; init; } = Supervisor.DefaultStallLimit;
    internal TimeSpan CancelGrace { get; init; } = Supervisor.DefaultCancelGrace;

    private void Extract(IReadOnlyList<string> paths, IReadOnlySet<string> entries, string destination, IProgress<OperationProgress>? progress, Watch watch, ExtractState state)
    {
        try
        {
            Translate<object?>(() =>
            {
                var source = SourceResolver.Resolve(paths);
                using var archive = source is ArchiveSource a ? OpenedArchive.Open(a, watch) : null;
                var loose = source is LooseSource l ? new LooseFiles(l) : null;
                // Reading folders and plain files is disk work only; it may be slow but it cannot run in circles.
                using var io = loose is not null ? watch.Io() : default(Watch.IoScope?);
                var plan = archive?.BuildPlan() ?? loose!.BuildPlan(watch);

                var wanted = plan.Items.Concat(plan.Ignored).Where(i => entries.Contains(i.Path)).OrderBy(i => i.Index).ToList();
                if (wanted.Count != entries.Count)
                {
                    var known = plan.Items.Concat(plan.Ignored).Select(i => i.Path).ToHashSet(StringComparer.Ordinal);
                    throw Failure.SourceChanged(source.Name, entries.FirstOrDefault(e => !known.Contains(e)) ?? string.Empty);
                }

                var target = state.Target = Destination.Prepare(destination);
                var needed = wanted.Sum(w => w.Size);
                if (_freeSpace(target.Root) is { } free && free < needed) throw Failure.DiskFull(target.Root, needed, free);

                var meter = new ProgressMeter(progress, archive?.BytesToProcess(wanted) ?? needed);
                var extraction = new Extraction(target, meter, source.Name, watch);
                if (archive is not null)
                {
                    try { archive.Extract(wanted, extraction); }
                    finally { LastSevenZipRun = (archive.SevenZipBlocksOpened, archive.SevenZipUsedSlowPath); }
                }
                else
                {
                    loose!.Extract(wanted, extraction);
                }
                watch.Check();
                meter.Finish();
                return null;
            }, paths, state.WhatHappened, state.Remove);
        }
        catch (Exception ex) when (ex is not ArchiveException)
        {
            // Cancellation, and anything unforeseen: nothing half-written may stay behind either way.
            state.Remove();
            throw;
        }
    }

    private static T Translate<T>(Func<T> action, IReadOnlyList<string> paths, string whatHappenedToFiles) => Translate(action, paths, () => whatHappenedToFiles, () => { });

    /// <summary>Everything that leaves this module is either a cancellation or an <see cref="ArchiveException"/> with a full message.</summary>
    private static T Translate<T>(Func<T> action, IReadOnlyList<string> paths, Func<string> whatHappenedToFiles, Action cleanUp)
    {
        try
        {
            return action();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Failure failure)
        {
            cleanUp();
            throw new ArchiveException(failure.Complete ? failure.What : failure.What + whatHappenedToFiles() + failure.Advice, failure.InnerException)
                { NoSpace = failure.Kind == FailureKind.NoSpace, IsDamaged = failure.Kind is FailureKind.Damaged or FailureKind.DamagedEntry };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            cleanUp();
            var failure = Failure.FromRead(ex, (ex as FileNotFoundException)?.FileName ?? paths.FirstOrDefault() ?? string.Empty);
            throw new ArchiveException(failure.What + whatHappenedToFiles() + failure.Advice, ex) { NoSpace = failure.Kind == FailureKind.NoSpace };
        }
    }
}

internal static class DiskSpace
{
    public static long? Free(string folder)
    {
        try
        {
            // Windows wants the drive; elsewhere any path on the file system will do.
            var name = OperatingSystem.IsWindows() ? Path.GetPathRoot(Path.GetFullPath(folder)) : folder;
            return string.IsNullOrEmpty(name) ? null : new DriveInfo(name).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
