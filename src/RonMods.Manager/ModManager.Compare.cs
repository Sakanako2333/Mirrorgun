using System.Security.Cryptography;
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
                var answer = await Task.Run(() => _contents.Read(asked, HashOfFile, CancellationToken.None)).ConfigureAwait(false);
                question = await EnqueueFrom(context, Tr("比较 pak 的内容"), CancellationToken.None, op =>
                {
                    _contents.Learn(answer);
                    if (_state is not { } state || _conflictsAgain is null)
                    {
                        _isComparing = false;
                        return Task.FromResult<PakContents.Question?>(null);
                    }
                    // A state that came in between has asked for the same once more.
                    _contents.StartAsking();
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

    /// <summary>
    /// For a state that is not published, but reported from. Only what is quick to read: the queue waits for it. Whole files are left to the
    /// comparison in the background; without them a pak that cannot be looked into is in no conflict.
    /// </summary>
    private ManagerState Compared(ManagerState state, CancellationToken ct)
    {
        while (_conflictsAgain is { } again && _contents.Take() is { Marks.Count: > 0 } question)
        {
            ct.ThrowIfCancellationRequested();
            _contents.Learn(_contents.Read(question with { Hashes = [] }, HashOfFile, ct));
            var conflicts = again();
            state = state with { Conflicts = conflicts, Mods = NameConflicts(state.Mods, conflicts) };
        }
        return state;
    }

    private static string HashOfFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return string.Empty; }
    }

    /// <summary>A patch that lost its paks to those of its mod has lost nothing when they are the same.</summary>
    private ModConflict WithSamePaks(ModConflict conflict, IReadOnlyList<ReplacedPak> replaced, Func<string, PakInfo> read, ref bool comparing)
    {
        if (conflict is not { PatchLost: true, Kind: ConflictKind.SameTarget, Participants: [{ ModId: { } patch }, { ModId: { } mod }] }) return conflict;
        var same = true;
        // All of them are looked at, so that everything is asked for at once.
        foreach (var pak in replaced.Where(r => r.Old.ModId == patch && r.By.ModId == mod))
        {
            var both = new[] { pak.Old, pak.By }.Select(f => new MountedPak(f.ModId, f.ModName, $"{GameFolders.ManagedPaks}/{(f == pak.Old ? "0001-a" : "0002-b")}/{Path.GetFileName(f.SourcePath)}", read(f.SourcePath))).ToArray();
            var report = conflictDetector.Detect([], pakPriority.Sort(both), _contents);
            comparing |= report.Comparing;
            var shared = report.Conflicts.Where(c => c.IsSame).Sum(c => c.Items.Count);
            // Without names a pak is only known to be the same as a whole.
            var isWhole = report.Conflicts is [{ IsSame: true, Items: [var only] }] && only.EndsWith(".pak", StringComparison.OrdinalIgnoreCase);
            same &= isWhole || shared > 0 && report.Conflicts.All(c => c.IsSame) && shared >= Math.Max(report.Contents.GetValueOrDefault(patch), report.Contents.GetValueOrDefault(mod));
        }
        return same ? conflict with { Matches = [AssetMatch.Same, AssetMatch.Same], Copies = [1, 1] } : conflict;
    }
}
