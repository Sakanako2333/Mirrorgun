using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>Only touched from inside a queued operation, like everything it is used with.</summary>
    private readonly PakContents _contents = new(pakReader);
    /// <summary>Looks at the conflicts of the last state once more, now that more is known about the contents.</summary>
    private Func<ConflictReport>? _conflictsAgain;
    private volatile bool _isComparing;
    private volatile Task _comparing = Task.CompletedTask;

    public Task ComparingAsync() => _comparing;

    /// <summary>
    /// What the last state would like to know of the paks is read outside the queue. Until then its conflicts look as if everything were different;
    /// a second state follows, in which only they have changed.
    /// </summary>
    private void CompareLater(SynchronizationContext? context)
    {
        // One at a time: the one that is running looks for more when it is done.
        if (_isComparing || _contents.Take() is not { } question) return;
        _isComparing = true;
        _comparing = CompareAsync(question, context);
    }

    private async Task CompareAsync(PakContents.Question? question, SynchronizationContext? context)
    {
        try
        {
            while (question is not null)
            {
                var asked = question;
                var answer = await Task.Run(() => _contents.Read(asked, SameFiles, CancellationToken.None)).ConfigureAwait(false);
                question = await EnqueueFrom(context, Tr("比较 pak 的内容"), CancellationToken.None, op =>
                {
                    _contents.Learn(answer);
                    if (_state is not { } state || _conflictsAgain is null)
                    {
                        _isComparing = false;
                        return Task.FromResult<PakContents.Question?>(null);
                    }
                    var conflicts = _conflictsAgain();
                    op.Mutated = true;
                    op.Final = state with { Conflicts = conflicts, Mods = NameConflicts(state.Mods, conflicts) };
                    var more = _contents.Take();
                    _isComparing = more is not null;
                    return Task.FromResult(more);
                }, publish: false).ConfigureAwait(false);
            }
        }
        // Then the conflicts stay as they are shown, which is on the safe side.
        catch (Exception ex) when (ex is ManagerException or IOException or UnauthorizedAccessException) { _isComparing = false; }
    }

    /// <summary>Unlike <see cref="SameContent(string, string)"/> outside the queue, so it must not note anything.</summary>
    private static bool SameFiles(string a, string b)
    {
        try
        {
            using var first = Open(a);
            using var second = Open(b);
            if (first.Length != second.Length) return false;
            var (left, right) = (new byte[1 << 20], new byte[1 << 20]);
            while (true)
            {
                var read = first.ReadAtLeast(left, left.Length, throwOnEndOfStream: false);
                if (second.ReadAtLeast(right, right.Length, throwOnEndOfStream: false) != read || !left.AsSpan(0, read).SequenceEqual(right.AsSpan(0, read))) return false;
                if (read < left.Length) return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }

        static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
    }

    /// <summary>A patch that lost its paks to those of its mod has lost nothing when they are the same.</summary>
    private ModConflict WithSamePaks(ModConflict conflict, IReadOnlyList<ReplacedPak> replaced, Func<string, PakInfo> read)
    {
        if (conflict is not { PatchLost: true, Kind: ConflictKind.SameTarget, Participants: [{ ModId: { } patch }, { ModId: { } mod }] }) return conflict;
        var same = true;
        // All of them are looked at, so that everything is asked for at once.
        foreach (var pak in replaced.Where(r => r.Old.ModId == patch && r.By.ModId == mod))
        {
            var both = new[] { pak.Old, pak.By }.Select(f => new MountedPak(f.ModId, f.ModName, $"{GameFolders.ManagedPaks}/{(f == pak.Old ? "0001-a" : "0002-b")}/{Path.GetFileName(f.SourcePath)}", read(f.SourcePath))).ToArray();
            var report = conflictDetector.Detect([], pakPriority.Sort(both), _contents);
            var shared = report.Conflicts.Where(c => c.IsSame).Sum(c => c.Items.Count);
            same &= shared > 0 && report.Conflicts.All(c => c.IsSame) && shared >= report.Contents.GetValueOrDefault(patch);
        }
        return same ? conflict with { Matches = [AssetMatch.Same, AssetMatch.Same] } : conflict;
    }
}
