using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>Reads the disk each time. The store alone knows whether the right library is there and has been read.</summary>
    private bool LibraryMissing => store.LibraryProblem is not null;

    private static string RestoreWithoutLibrary =>
        Tr("现在读不到 Mod 库，游戏原文件的备份也在里面。这时还原，被替换过的音频和视频会留着 Mod 的版本，要靠 Steam 验证文件才能换回。如果 Mod 库在移动硬盘上，建议先接好硬盘再还原。");

    private void RequireLibrary()
    {
        if (store.LibraryProblem is { } problem) throw new ManagerException(problem + Tr("这次什么都没有改动。"));
    }

    /// <summary>The store uses a library that is back, or that another window has moved, only after reading it again.</summary>
    private void LookForLibrary(Op op)
    {
        var left = engines.LibraryLeft(store.LibraryRoot);
        if (!left && !LibraryMissing) return;
        LoadStores(op.Notices);
        op.Mutated = true;
        // The engine refuses to work since the move. It is made again even if the settings name the same folder.
        if (left) _engineLibrary = null;
    }

    public Task MoveLibraryAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("搬 Mod 库"), ct, async op =>
    {
        RequireLibrary();
        RequireNotRunning(Tr("搬 Mod 库"));
        if (_needsRecovery || engines.HasInterruptedRuns) throw InterruptedRun();
        if (store.MoveOffer is not { } offer) throw new ManagerException(Tr("现在不能把 Mod 库搬到程序旁边：那里已经有别的文件，或者程序所在的文件夹不适合。文件没有动。"));
        await MoveLibraryTo(op, offer, progress, ct).ConfigureAwait(false);
    });

    private static ManagerException InterruptedRun() => new(Tr("上一次改动游戏目录还没有处理完，Mod 库现在不能搬。请先点“刷新”。"));

    private async Task MoveLibraryTo(Op op, LibraryMoveOffer offer, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        // Originals that another window puts into the library while it is copied would be deleted with the old folder.
        using (engines.HoldGameFolders(ct))
        {
            // That window may have been stopped in the middle of its run since this was asked.
            if (engines.HasInterruptedRuns) throw InterruptedRun();
            op.Mutated = true;
            store.MoveLibrary(offer.To, progress, ct);
        }
        op.Notices.AddRange(store.LoadWarnings);
        LoadGroups(op.Notices);
        EnsureEngine(op.Notices);
        await Recover(op, CancellationToken.None).ConfigureAwait(false);
        op.Notices.Add(Trf($"Mod 库已经搬到程序旁边：{store.LibraryRoot}。以后移动程序时，整个文件夹一起移动就行。"));
    }

    /// <summary>
    /// Up to 0.5.3 the library lay somewhere the player never chose. On the same drive it follows the program at the
    /// first start, at no cost; anything that speaks against it leaves it for the next start.
    /// </summary>
    private async Task MoveLibraryByItself(Op op, CancellationToken ct)
    {
        if (store.MoveOffer is not { Kind: LibraryMoveKind.Automatic } offer || _needsRecovery || engines.HasInterruptedRuns || locator.IsGameRunning()) return;
        try { await MoveLibraryTo(op, offer, null, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is DeploymentException or ManagerException) { /* another window is changing a game folder; nothing was moved */ }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { op.Notices.Add(ex.Message); }
    }

    public Task AdoptLibraryAsync() => Enqueue(Tr("改用现在的 Mod 库"), op =>
    {
        // The right one may be back since the question was asked.
        if (!store.IsOtherLibrary)
        {
            LookForLibrary(op);
            return;
        }
        op.Mutated = true;
        store.AdoptLibrary();
        ClearSessionBaseline();
        op.Notices.AddRange(store.LoadWarnings);
        LoadGroups(op.Notices);
    });

    /// <summary>
    /// A new library folder, and sometimes a new game folder, makes the store switch to another library and read
    /// everything again. The engine follows by itself, because it is always made for the root the store reports.
    /// </summary>
    private void SaveSettings(Op op, AppSettings settings)
    {
        var before = store.LibraryRoot;
        op.Mutated = true;
        store.SaveSettings(settings);
        if (SamePath(before, store.LibraryRoot)) return;
        ClearSessionBaseline();
        op.Notices.AddRange(store.LoadWarnings);
        LoadGroups(op.Notices);
    }

    /// <summary>
    /// Whether another folder can be the library is up to the store. Only it cannot know that originals which the
    /// installed mods replaced are waiting in the current one.
    /// </summary>
    private async Task RequireLibraryCanChange(Op op)
    {
        // Nothing to protect: the backups cannot be reached here anyway, and the new place may be where they are now.
        if (LibraryMissing) return;
        if (_unreachableGame is not null)
            throw new ManagerException(UnreachableMessage(_unreachableGame) + Tr("它们的原文件备份在现在的 Mod 库里，所以设置没有改动。"));
        if (_game is not null && (await RequireEngine(op, CancellationToken.None).ConfigureAwait(false)).ManagedTargets.Count > 0)
            throw new ManagerException(Tr("游戏里还装着 Mod，它们的原文件备份在现在的 Mod 库里，设置没有改动。请先点“移除所有 Mod”，再更换 Mod 库的位置。"));
    }
}
