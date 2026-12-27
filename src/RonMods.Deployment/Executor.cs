using System.Text;
using RonMods.Contracts;

namespace RonMods.Deployment;

/// <summary>The disk is not in the state the plan was made for. Message is Chinese and shown as is.</summary>
internal sealed class UnexpectedStateException(string message) : IOException(message);

internal sealed record PlaceResult(bool Linked, string? Sha256);

/// <param name="Missing">Moved files that are at neither end, with where they came from and went to.</param>
/// <param name="Left">Mod files of the interrupted run that stay in the game.</param>
internal sealed record Loss(List<(string From, string To)> Missing, List<string> Left);

/// <summary>Runs and undoes journal steps. Undo never trusts the journal alone: it looks at the disk and leaves anything it does not recognise.</summary>
internal sealed class Executor(IFileSystem fs, List<string> warnings)
{
    // FAT and exFAT round file times; only used for the one step that was in flight when a run stopped.
    private static readonly long TimeTolerance = TimeSpan.FromSeconds(2).Ticks;

    private const long HashLinksUpTo = 64L << 20;

    public PlaceResult? Run(JournalOp op, CancellationToken ct, Action<long>? copied = null)
    {
        switch (op.Kind)
        {
            case OpKind.MkDir:
                if (fs.Stat(op.To) is not { IsDirectory: true }) fs.CreateDirectory(op.To);
                return null;
            case OpKind.Move:
                if (fs.Stat(op.From!) is not { IsDirectory: false }) throw new FileNotFoundException(null, op.From);
                RequireUnchanged(op, op.From!);
                RequireAbsent(op.To);
                Move(op.From!, op.To, ct, copied);
                return null;
            case OpKind.Write:
                RequireAbsent(op.To);
                fs.WriteAtomic(op.To, Encoding.UTF8.GetBytes(op.Text!));
                return null;
            case OpKind.RmDir:
                if (fs.Stat(op.To) is not { IsDirectory: true }) return null;
                if (!fs.IsDirectoryEmpty(op.To)) throw new UnexpectedStateException(Trf($"文件夹里在操作过程中出现了别的文件：{op.To}")).ForPlayer();
                fs.RemoveDirectory(op.To);
                return null;
            case OpKind.Swap:
                return Swap(op, ct, copied);
            default:
                RequireAbsent(op.To);
                var temp = op.To + StateFiles.Temp;
                var result = Materialize(op, op.To, temp, ct, copied);
                if (!result.Linked) fs.Rename(temp, op.To);
                return Confirm(op, result, ct);
        }
    }

    /// <summary>The library file as a link at <paramref name="linkAt"/>, or else as a finished copy at <paramref name="copyAt"/>.</summary>
    private PlaceResult Materialize(JournalOp op, string linkAt, string copyAt, CancellationToken ct, Action<long>? copied)
    {
        var source = fs.Stat(op.From!);
        if (source is null || source.IsDirectory || source.Size != op.Size || source.MtimeTicks != op.MtimeTicks)
            throw new UnexpectedStateException(Trf($"mod 库里的文件在操作过程中被改动或删除了：{op.From}")).ForPlayer();
        if (op.Link)
        {
            try
            {
                fs.HardLink(op.From!, linkAt);
                return new PlaceResult(true, null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Linking is an optimisation (FAT/exFAT cannot, some folders forbid it); a copy always works.
            }
        }
        if (fs.Stat(copyAt) is not null) fs.Delete(copyAt);
        var sha = fs.Copy(op.From!, copyAt, ct, copied);
        if (fs.Stat(copyAt)?.Size != op.Size) throw new FileNotFoundException(null, op.To);
        return new PlaceResult(false, sha);
    }

    /// <summary>
    /// Replaces one of our files by the new one without a moment in which the target is missing: the old file gets a
    /// second name, then the new one is renamed over the target.
    /// </summary>
    private PlaceResult Swap(JournalOp op, CancellationToken ct, Action<long>? copied)
    {
        if (fs.Stat(op.To) is not { IsDirectory: false }) throw new FileNotFoundException(null, op.To);
        RequireUnchanged(op, op.To);
        var fresh = op.To + StateFiles.New;
        var old = op.To + StateFiles.Old;
        if (fs.Stat(fresh) is not null) fs.Delete(fresh);
        RequireAbsent(old);
        var result = Materialize(op, fresh, fresh, ct, copied);
        // Copying can take minutes; the file that is about to lose its name must still be the one that was planned for.
        RequireUnchanged(op, op.To);
        try
        {
            fs.HardLink(op.To, old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // No hard links on this volume: the target is missing for the moment between the two renames.
            fs.Rename(op.To, old);
        }
        fs.RenameOver(fresh, op.To);
        return Confirm(op, result, ct);
    }

    private PlaceResult Confirm(JournalOp op, PlaceResult result, CancellationToken ct)
    {
        var (linked, sha) = result;
        // Antivirus may quarantine a file the moment it appears.
        if (fs.Stat(op.To)?.Size != op.Size) throw new FileNotFoundException(null, op.To);
        // A link is the library file itself: only a recorded hash can later tell a mere change of time from new content.
        // Large files are left out so that installing a 3 GB map stays instant; for them any change of size or time counts.
        if (linked && op.Size <= HashLinksUpTo) sha = fs.Hash(op.From!, ct);
        return new PlaceResult(linked, sha);
    }

    private void RequireAbsent(string path)
    {
        if (fs.Stat(path) is not null) throw new UnexpectedStateException(Trf($"这个位置在操作过程中出现了别的文件：{path}")).ForPlayer();
    }

    private void RequireUnchanged(JournalOp op, string path)
    {
        if (!HasExpectation(op) || IsAsExpected(op, fs.Stat(path), path)) return;
        throw new UnexpectedStateException(Trf($"文件在操作过程中被改动了：{path}。它可能是游戏、Steam 或编辑器刚写的，所以没有动它。请先关闭游戏、Steam 的更新和编辑器再试")).ForPlayer();
    }

    private static bool HasExpectation(JournalOp op) => op.ExpectedMtimeTicks != 0 || op.ExpectedSize is not null || op.ExpectedSha256 is not null;

    private bool IsAsExpected(JournalOp op, FileStat? stat, string path) =>
        stat is { IsDirectory: false } &&
        (op.ExpectedMtimeTicks == 0 || stat.MtimeTicks == op.ExpectedMtimeTicks) &&
        (op.ExpectedSize is null || stat.Size == op.ExpectedSize) &&
        (op.ExpectedSha256 is null || fs.Hash(path, CancellationToken.None) == op.ExpectedSha256);

    /// <summary>Our own files that wait under their ".ronmods-old" name to be deleted, with the step that says what each must still be.</summary>
    private static IEnumerable<(string Path, JournalOp Op)> Parked(Journal journal)
    {
        var doomed = journal.Cleanup.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var op in journal.Ops)
        {
            if (!HasExpectation(op)) continue;
            var parked = op.Kind == OpKind.Swap ? op.To + StateFiles.Old : op.Kind == OpKind.Move ? op.To : null;
            if (parked is not null && doomed.Contains(parked)) yield return (parked, op);
        }
    }

    /// <summary>
    /// Last look before the commit: a file that was written to after its step checked it (through a handle that was
    /// already open, or during the copy) must not be deleted. Throwing here undoes the run and puts it back.
    /// </summary>
    public void RequireParkedUnchanged(Journal journal)
    {
        foreach (var (parked, op) in Parked(journal))
        {
            if (fs.Stat(parked) is not { } stat || IsAsExpected(op, stat, parked)) continue;
            var original = op.Kind == OpKind.Swap ? op.To : op.From!;
            throw new UnexpectedStateException(Trf($"文件在操作过程中被改动了：{original}。它可能是游戏、Steam 或编辑器刚写的，所以没有删除它。请先关闭游戏、Steam 的更新和编辑器再试")).ForPlayer();
        }
    }

    /// <summary>Rename, or across volumes: copy, read the copy back and compare, then delete the source.</summary>
    private void Move(string from, string to, CancellationToken ct, Action<long>? copied = null)
    {
        try
        {
            fs.Rename(from, to);
            return;
        }
        catch (CrossVolumeException)
        {
        }
        var temp = to + StateFiles.Temp;
        if (fs.Stat(temp) is not null) fs.Delete(temp);
        var sha = fs.Copy(from, temp, ct, copied);
        if (fs.Stat(temp)?.Size != fs.Stat(from)?.Size || fs.Hash(temp, ct) != sha)
        {
            fs.Delete(temp);
            throw new IOException(Trf($"复制后核对内容不一致：{to}")).ForPlayer();
        }
        fs.Rename(temp, to);
        fs.Delete(from);
    }

    /// <summary>Safe to call for a step that never ran, ran half, or was already undone.</summary>
    /// <param name="strict">
    /// An earlier step of the run uses the same path, so by now the place may hold the file that step moved back.
    /// Size and time are not enough then: only the content says whether it is the file this step placed.
    /// </param>
    public void Undo(JournalOp op, bool strict = false)
    {
        DeleteTemp(op.To + StateFiles.Temp);
        switch (op.Kind)
        {
            case OpKind.MkDir:
                if (fs.Stat(op.To) is { IsDirectory: true, IsLink: false } && fs.IsDirectoryEmpty(op.To)) fs.RemoveDirectory(op.To);
                break;

            case OpKind.Place:
            {
                var target = fs.Stat(op.To);
                if (target is null || target.IsDirectory) break;
                if (IsProvenOurs(op, target) && (!strict || op.Sha256 is not null || HasPlacedContent(op))) fs.Delete(op.To);
                else warnings.Add(Trf($"撤回时发现 {op.To} 不是管理器放进去的文件，已保留。"));
                break;
            }

            case OpKind.Write:
                DeleteTemp(op.To + ".tmp"); // left by a stop inside WriteAtomic
                if (fs.ReadAll(op.To) is { } written && written.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(op.Text!))) fs.Delete(op.To);
                break;

            case OpKind.RmDir:
                if (fs.Stat(op.To) is null) fs.CreateDirectory(op.To);
                break;

            case OpKind.Swap:
            {
                DeleteTemp(op.To + StateFiles.New);
                var old = op.To + StateFiles.Old;
                var parked = fs.Stat(old);
                if (parked is null || parked.IsDirectory) break;
                var target = fs.Stat(op.To);
                if (target is null) fs.Rename(old, op.To);
                // Stopped between the second name and the rename: the target is still the old file.
                else if (target.Size == parked.Size && fs.SameFile(op.To, old)) fs.Delete(old);
                else if (!target.IsDirectory && IsProvenOurs(op, target)) fs.RenameOver(old, op.To);
                else
                {
                    fs.Delete(old);
                    warnings.Add(Trf($"上次操作中断之后，{op.To} 被别的程序换成了另一个文件，现在的文件原样保留。"));
                }
                break;
            }

            case OpKind.Move:
            {
                DeleteTemp(op.From + StateFiles.Temp);
                var from = fs.Stat(op.From!);
                var to = fs.Stat(op.To);
                if (from is null && to is null) RequireReachable(op);
                if (to is null || to.IsDirectory) break;
                if (from is null)
                {
                    Move(op.To, op.From!, CancellationToken.None);
                }
                else if (!from.IsDirectory && from.Size == to.Size &&
                         (fs.SameFile(op.From!, op.To) || fs.Hash(op.From!, CancellationToken.None) == fs.Hash(op.To, CancellationToken.None)))
                {
                    // Stopped between "copied" and "source deleted" of a move across volumes: the source is intact.
                    fs.Delete(op.To);
                }
                else if (!op.Foreign && (op.To.EndsWith(StateFiles.Old, StringComparison.Ordinal) || op.To.EndsWith(StateFiles.Moving, StringComparison.Ordinal)))
                {
                    // One of our own files, parked; meanwhile another program put a file in its place. That one
                    // stays (it shows up as a changed file), and ours cannot go back, so it goes.
                    fs.Delete(op.To);
                    warnings.Add(Trf($"上次操作中断之后，{op.From} 被别的程序换成了另一个文件，现在的文件原样保留。"));
                }
                else if (op.AsideTo is not null)
                {
                    // A backup nobody will remember must not be found later and taken for the original.
                    if (fs.Stat(op.AsideTo) is not null) throw new UnexpectedStateException(Trf($"这个位置已经有文件了：{op.AsideTo}")).ForPlayer();
                    fs.CreateDirectory(Path.GetDirectoryName(op.AsideTo)!);
                    Move(op.To, op.AsideTo, CancellationToken.None);
                    warnings.Add(Trf($"上次操作中断之后，{op.From} 被换成了别的文件：可能是游戏更新或 Steam 验证了文件，也可能是手动复制进来的。管理器把现在这个文件当作原文件，原样保留；当时已经挪走的旧文件另存到了 {op.AsideTo}。如果现在这个其实不是游戏的原文件，用“还原成原版”可以换回真正的原文件。"));
                }
                else
                {
                    warnings.Add(Trf($"撤回时发现 {op.From} 和 {op.To} 都存在而且内容不同，两个都保留了。"));
                }
                break;
            }
        }
    }

    /// <summary>Size and time of the library file, or the library file itself. Link identity alone is not enough (file ids can collide across volumes).</summary>
    private bool IsWhatWePlaced(JournalOp op, FileStat target) =>
        target.Size == op.Size &&
        (Math.Abs(target.MtimeTicks - op.MtimeTicks) <= TimeTolerance || (fs.Stat(op.From!)?.Size == op.Size && fs.SameFile(op.To, op.From!)));

    private bool IsProvenOurs(JournalOp op, FileStat target) =>
        IsWhatWePlaced(op, target) && (op.Sha256 is null || fs.Hash(op.To, CancellationToken.None) == op.Sha256);

    /// <summary>For a place that an earlier step also used: the same bytes as the library file, not just its size and time.</summary>
    private bool HasPlacedContent(JournalOp op)
    {
        if (fs.SameFile(op.To, op.From!)) return true;
        if (fs.Stat(op.From!) is not { IsDirectory: false } source)
            throw new UnexpectedStateException(Trf($"无法确认 {op.To} 是不是管理器放进去的那一份，因为 mod 库里的 {op.From} 现在读不到（mod 库所在的磁盘可能没有接上）。这个文件原样保留，没有删除；请接上磁盘后重新打开管理器")).ForPlayer();
        return source.Size == fs.Stat(op.To)?.Size && fs.Hash(op.To, CancellationToken.None) == fs.Hash(op.From!, CancellationToken.None);
    }

    /// <summary>
    /// The moved file is at neither end. When one of the two folders cannot be seen either (the drive with the mod
    /// library is unplugged), the file is most likely there, and saying "undone" would forget it for good.
    /// </summary>
    private void RequireReachable(JournalOp op)
    {
        foreach (var path in new[] { op.To, op.From! })
        {
            var folder = Path.GetDirectoryName(path);
            if (folder is null || fs.Stat(folder) is { IsDirectory: true }) continue;
            throw new UnexpectedStateException(Trf($"现在读不到文件夹 {folder}（它所在的磁盘可能没有接上，或者文件夹被移走了）。上次操作把 {op.From} 挪到了 {op.To}，看不到那边就无法把它放回原处。管理器没有再改动任何文件；请接上磁盘后重新打开管理器")).ForPlayer();
        }
        if (op.Foreign) warnings.Add(Trf($"撤回时发现 {op.From} 既不在原处，也不在 {op.To}，可能已经被别的程序删除，管理器无法放回。"));
    }

    // ---------- the library was deleted while a run was interrupted ----------

    /// <summary>
    /// Deleted, as opposed to out of sight: the drive is there, and so is a plain folder further up. A link further up
    /// may lead to a drive that is not connected, so that is never taken for "deleted".
    /// </summary>
    private bool IsGone(string folder)
    {
        if (!fs.VolumeIsThere(folder)) return false;
        for (var dir = folder; dir is not null; dir = Path.GetDirectoryName(dir))
            if (fs.Stat(dir) is { } stat) return dir != folder && stat is { IsDirectory: true, IsLink: false };
        return false;
    }

    private bool FolderIsThere(string path) => fs.Stat(Path.GetDirectoryName(path)!) is { IsDirectory: true };

    /// <summary>What an ordinary undo cannot bring back or would delete the last copy of. Null when it can do its job.</summary>
    public Loss? FindLoss(IEnumerable<JournalOp> started, string libraryRoot)
    {
        var loss = new Loss([], []);
        var stuck = false;
        var libraryIsGone = IsGone(libraryRoot);
        // Only there: folders missing in the game may have been removed by the run itself, and undoing makes them again.
        bool GoneFromLibrary(string file) => file.StartsWith(libraryRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && IsGone(Path.GetDirectoryName(file)!);
        foreach (var op in started)
        {
            if (op.Kind == OpKind.Move)
            {
                var (from, to) = (fs.Stat(op.From!), fs.Stat(op.To));
                if (from is not null) continue;
                var fromIsGone = GoneFromLibrary(op.From!);
                if (to is null && (fromIsGone || GoneFromLibrary(op.To))) loss.Missing.Add((op.From!, op.To));
                // An original that was already put back: it stays in the game, there is no backup folder to return it to.
                else if (to is not null) stuck |= fromIsGone;
            }
            else if (libraryIsGone && op.Kind is OpKind.Place or OpKind.Swap && fs.Stat(op.To) is { IsDirectory: false } target && IsWhatWePlaced(op, target))
            {
                loss.Left.Add(op.To);
            }
        }
        return stuck || loss.Missing.Count > 0 || loss.Left.Count > 0 ? loss : null;
    }

    /// <summary>
    /// Undo for a run whose library was deleted. A file that is somewhere is moved back when its place is empty;
    /// apart from half-written copies and second names of a file nothing is deleted.
    /// </summary>
    public void UndoWithoutLibrary(JournalOp op)
    {
        switch (op.Kind)
        {
            case OpKind.MkDir or OpKind.Write:
                Undo(op);
                break;
            case OpKind.RmDir:
                break; // what was in it is gone; an empty voice folder would mute its character
            case OpKind.Place:
                DeleteTemp(op.To + StateFiles.Temp);
                break;
            case OpKind.Swap:
            {
                DeleteTemp(op.To + StateFiles.New);
                var old = op.To + StateFiles.Old;
                if (fs.Stat(old) is not { IsDirectory: false }) break;
                if (fs.Stat(op.To) is null) fs.Rename(old, op.To);
                else if (fs.SameFile(op.To, old)) fs.Delete(old);
                break;
            }
            case OpKind.Move:
                DeleteTemp(op.To + StateFiles.Temp);
                DeleteTemp(op.From + StateFiles.Temp);
                if (fs.Stat(op.To) is not { IsDirectory: false } to || !FolderIsThere(op.From!)) break;
                var from = fs.Stat(op.From!);
                if (from is null) Move(op.To, op.From!, CancellationToken.None);
                else if (!from.IsDirectory && from.Size == to.Size &&
                         (fs.SameFile(op.From!, op.To) || fs.Hash(op.From!, CancellationToken.None) == fs.Hash(op.To, CancellationToken.None))) fs.Delete(op.To);
                break;
        }
    }

    private void DeleteTemp(string temp)
    {
        if (fs.Stat(temp) is { IsDirectory: false }) fs.Delete(temp);
    }

    /// <summary>
    /// A parked file that is not what we parked. When it cannot be moved out of the game folder it stays; the next
    /// change at that place tries again (Planner.FreeName).
    /// </summary>
    private void KeepParked(string path, string? to)
    {
        var why = Tr("换下来的旧文件在改动生效之后又被别的程序改写了，所以没有删除");
        try
        {
            if (to is not null && fs.Stat(to) is null)
            {
                fs.CreateDirectory(Path.GetDirectoryName(to)!);
                Move(path, to, CancellationToken.None);
                warnings.Add(Trf($"{path[..^StateFiles.Old.Length]} {why}，移到了 {to}。确认不需要后可以手动删除。"));
                return;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        warnings.Add(Trf($"{path[..^StateFiles.Old.Length]} {why}，留在了 {path}。确认不需要后可以手动删除。"));
    }

    /// <summary>After commit. Can be repeated.</summary>
    public void Cleanup(Journal journal)
    {
        var parked = new Dictionary<string, JournalOp>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, op) in Parked(journal)) parked[path] = op;
        foreach (var path in journal.Cleanup)
        {
            if (fs.Stat(path) is not { IsDirectory: false } stat) continue;
            if (!parked.TryGetValue(path, out var op) || IsAsExpected(op, stat, path)) fs.Delete(path);
            else KeepParked(path, op.AsideTo);
        }
        // Before the folders we created: script folders are among these, and they lie inside those.
        foreach (var dir in journal.PruneDirs)
            if (fs.Stat(dir) is { IsDirectory: true, IsLink: false } && fs.IsDirectoryEmpty(dir)) fs.RemoveDirectory(dir);
        string? reported = null;
        foreach (var dir in journal.RemoveDirs)
        {
            if (fs.Stat(dir) is not { IsDirectory: true, IsLink: false }) continue;
            if (fs.IsDirectoryEmpty(dir)) fs.RemoveDirectory(dir);
            // Deepest first: the folders above the one that holds the other files stay for the same reason.
            else if (reported is null || !reported.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                warnings.Add(Trf($"文件夹 {reported = dir} 是管理器建的，但里面还有别的文件，所以保留了。"));
        }
    }
}

internal static class Messages
{
    /// <summary>What went wrong, in words a player understands. No trailing punctuation.</summary>
    public static string Describe(Exception error, string? path)
    {
        var file = path is null ? Tr("文件") : Trf($"文件 {path}");
        switch (error)
        {
            case DeploymentException or UnexpectedStateException:
                return error.Message.TrimEnd('。', '.');
            case OperationCanceledException:
                return Tr("操作已取消");
            case UnauthorizedAccessException:
                return Trf($"没有权限写入{file}。它可能是只读的、被杀毒软件拦住了，或者所在位置需要管理员权限");
            case PathTooLongException:
                return Trf($"路径太长，Windows 无法写入{file}。可以把游戏或 mod 库移到更短的路径下");
            case FileNotFoundException or DirectoryNotFoundException:
                return Trf($"{file}刚写入就不见了，或者中途被拿走了，可能是杀毒软件把它删除或隔离了。可以把游戏文件夹加入杀毒软件的排除列表后再试");
            case IOException io:
                return (io.HResult & 0xFFFF) switch
                {
                    32 or 33 => Trf($"{file}正被别的程序占用（游戏、Steam 或其他 mod 工具可能还开着）。请关闭后再试"),
                    39 or 112 => Trf($"磁盘空间不够，写不下{file}。请腾出空间后再试"),
                    225 or 226 => Trf($"{file}被杀毒软件拦住了。可以把游戏文件夹加入杀毒软件的排除列表后再试"),
                    206 => Trf($"路径太长，Windows 无法写入{file}"),
                    _ => Trf($"读写{file}时出错（{io.Message}）"),
                };
            default:
                return Trf($"处理{file}时出错（{error.Message}）");
        }
    }

    public static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, bytes >> 20)} MB";
}
