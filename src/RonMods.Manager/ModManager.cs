using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>The facade the UI talks to. Every public call becomes one queued operation.</summary>
public sealed partial class ModManager(
    IGameLocator locator,
    IEnvironmentInspector inspector,
    IArchiveService archives,
    IPackageAnalyzer analyzer,
    IPakReader pakReader,
    IPakPriority pakPriority,
    IConflictDetector conflictDetector,
    ILoadOrderPlanner planner,
    IModStore store,
    IDeploymentEngineFactory engines,
    IGroupStore groups,
    IModPackService packs,
    INexusClient nexus,
    IStockFileWatch watch,
    IUe4ssDownload? ue4ssDownload = null,
    IRonbankDownload? ronbankDownload = null,
    IGameLogs? logs = null,
    IReShadeSetup? reShadeSetup = null,
    INexusDownloads? nexusDownloads = null) : IModManager
{
    private readonly object _gate = new();
    private Task _tail = Task.CompletedTask;
    private volatile ManagerState? _state;

    // Everything below is only touched from inside a queued operation, so it needs no locking.
    private bool _started;
    private GameInstall? _game;
    private IDeploymentEngine? _engine;
    private string? _engineLibrary;
    private bool _needsRecovery;
    private string? _recoveryError;
    /// <summary>An interrupted run has to be put right, but the game is running and its files must not be touched.</summary>
    private bool _recoveryWaits;

    /// <summary>What Vortex left in the game folder while that is why recovery waits, else null.</summary>
    private EnvironmentReport? _recoveryWaitsForVortex;

    public ManagerState? State => _state;
    public event EventHandler<ManagerState>? StateChanged;

    /// <summary>Per-operation scratch data.</summary>
    private sealed class Op
    {
        /// <summary>Set before the first write, so that a failure afterwards still publishes what is really there.</summary>
        public bool Mutated;
        /// <summary>Shown once, in the state this operation produces.</summary>
        public List<string> Notices { get; } = [];
        public ManagerState? Final;
        /// <summary>See <see cref="ManagerState.KeptInGame"/>.</summary>
        public List<Guid> Kept { get; } = [];
    }

    private Task<T> Enqueue<T>(string what, CancellationToken ct, Func<Op, Task<T>> body, bool publish = true, bool needsStart = true) =>
        EnqueueFrom(SynchronizationContext.Current, what, ct, body, publish, needsStart);

    /// <param name="context">Of the original caller; after an await outside the queue the current one is no longer it.</param>
    private Task<T> EnqueueFrom<T>(SynchronizationContext? context, string what, CancellationToken ct, Func<Op, Task<T>> body, bool publish = true, bool needsStart = true)
    {
        lock (_gate)
        {
            // Chaining on the previous task (instead of a semaphore) is what guarantees call order.
            var run = RunAfter(_tail, () => Execute(what, ct, body, publish, needsStart, context));
            _tail = run;
            return run;
        }
    }

    private Task Enqueue(string what, CancellationToken ct, Func<Op, Task> body) =>
        Enqueue<bool>(what, ct, async op => { await body(op).ConfigureAwait(false); return true; });

    private Task Enqueue(string what, Action<Op> body) =>
        Enqueue<bool>(what, CancellationToken.None, op => { body(op); return Task.FromResult(true); });

    /// <summary>Work that may take long and must not hold up the queue. It must not touch the stores or the engine.</summary>
    private static async Task<T> Outside<T>(string what, CancellationToken ct, Func<Task<T>> work)
    {
        try
        {
            return await Task.Run(work, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            throw Translate(ex, what);
        }
    }

    private static async Task<T> RunAfter<T>(Task previous, Func<Task<T>> work)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return await Task.Run(work).ConfigureAwait(false);
    }

    private async Task<T> Execute<T>(string what, CancellationToken ct, Func<Op, Task<T>> body, bool publish, bool needsStart, SynchronizationContext? context)
    {
        var op = new Op();
        try
        {
            ct.ThrowIfCancellationRequested();
            if (needsStart && !_started) throw new ManagerException(_startError ?? Tr("程序还没有完成启动，稍等一下再试。什么都没有改动。"));
            var result = await body(op).ConfigureAwait(false);
            // A read-only operation may still have had to finish an interrupted run first.
            if (publish || op.Mutated)
            {
                // Start and Refresh return the state, so they have built it already.
                op.Final ??= StateAfter(op);
                Publish(op.Final, context);
            }
            return result;
        }
        catch (Exception ex)
        {
            // The store reports "another window changed the files" (or a file in use) this way: what we hold in
            // memory may be stale, so read it again before showing anything.
            var reloaded = ex is IOException && _started && Reload(op.Notices);
            // The store or the game folder may have changed before the failure; show what is really there now.
            if ((op.Mutated || reloaded) && op.Final is null && _started) Publish(StateAfter(op), context);
            if (ex is OperationCanceledException or PlanChangedException or ModsLeftOutException) throw;
            var translated = Translate(ex, what);
            throw reloaded ? new ManagerException(translated.Message.TrimEnd('。', '.') + Tr("。列表已经按磁盘上的内容重新读取，请看一下再操作一次。"), ex) : translated;
        }
    }

    private ManagerState StateAfter(Op op) => BuildState(op.Notices, CancellationToken.None) with { KeptInGame = [.. op.Kept.Distinct()], OperationNotices = [.. op.Notices.Distinct()] };

    private void Publish(ManagerState state, SynchronizationContext? context)
    {
        _state = state;
        if (StateChanged is { } handler)
        {
            if (context is null) handler(this, state);
            else context.Post(_ => handler(this, state), null);
        }
        CompareLater(context);
    }

    private string? _startError;

    private bool Reload(List<string> notices)
    {
        try
        {
            LoadStores(notices);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Without trustworthy data nothing may run: applying an empty library would take every mod out of the game.
            _started = false;
            _startError = Translate(ex, Tr("重新读取 Mod 库")).Message + Tr("请重新打开程序。");
            return false;
        }
    }

    private void LoadStores(List<string> notices)
    {
        store.LibraryMoved = engines.FollowMovedLibrary;
        // A move that was interrupted is settled now: that rewrites records and deletes a folder, so no other window may be at work.
        using (store.MoveUnfinished ? engines.HoldGameFolders(CancellationToken.None) : null) store.Load();
        notices.AddRange(store.LoadWarnings);
        LoadGroups(notices);
    }

    /// <summary>The other modules write their messages for the user, in Chinese or marked; framework messages are neither.</summary>
    private static bool WrittenForUser(Exception ex) => ex.IsForPlayer() || ex.Message.Any(c => c is >= '\u4e00' and <= '\u9fff');

    private static ManagerException Translate(Exception ex, string what) => ex switch
    {
        ManagerException known => known,
        DeploymentException or ArchiveException or ImportChoiceException or NexusException => new ManagerException(ex.Message, ex),
        _ when WrittenForUser(ex) => new ManagerException(ex.Message, ex),
        UnauthorizedAccessException => new ManagerException(Trf($"{what}时没有权限读写文件，这次操作没有完成：{ex.Message}。可以关掉正在占用这些文件的程序后再试。"), ex),
        IOException => new ManagerException(Trf($"{what}时读写文件出错，这次操作没有完成：{ex.Message}。可以检查磁盘空间、关掉正在占用这些文件的程序后再试。"), ex),
        _ => new ManagerException(Trf($"{what}时出了没有预料到的问题，这次操作没有完成。可以再试一次；如果还是不行，请把这段信息发给开发者：{ex.Message}"), ex),
    };

    private static bool SamePath(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return string.IsNullOrWhiteSpace(a) && string.IsNullOrWhiteSpace(b);
        static string Normal(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
        return string.Equals(Normal(a), Normal(b), StringComparison.OrdinalIgnoreCase);
    }

    private ModPackage FindMod(Guid id) =>
        store.Mods.FirstOrDefault(m => m.Id == id) ?? throw new ManagerException(Tr("找不到这个 Mod，它可能已经被删除。什么都没有改动。"));

    // ---- game, engine, recovery ----

    private void UseGame(GameInstall? game, List<string> notices)
    {
        if (!SamePath(_game?.RootPath, game?.RootPath)) ClearSessionBaseline();
        _game = game;
        if (game is not null) _unreachableGame = null;
        if (game is null)
        {
            _engine = null;
            _engineLibrary = null;
            _needsRecovery = false;
            _recoveryError = null;
            _recoveryWaits = false;
            _recoveryWaitsForVortex = null;
            return;
        }
        EnsureEngine(notices);
    }

    private void EnsureEngine(List<string>? notices)
    {
        if (_game is null) return;
        var library = store.LibraryRoot;
        if (_engine is not null && SamePath(_engineLibrary, library) && SamePath(_engineRoot, _game.RootPath) && _engineBuild == _game.BuildId) return;
        _engine = null;
        try
        {
            _engine = engines.Create(_game, library);
            _engineLibrary = library;
            _engineRoot = _game.RootPath;
            _engineBuild = _game.BuildId;
            _needsRecovery = true;
            _recoveryError = null;
        }
        catch (Exception ex) when (notices is not null && ex is not OperationCanceledException)
        {
            notices.Add(Trf($"没能准备好对游戏目录的读写，所以暂时不能应用或还原 Mod，游戏目录没有被改动：{ex.Message}"));
        }
    }

    private string? _engineRoot;
    /// <summary>Steam may update the game while the program is open, and from then on changed files may be the game's.</summary>
    private string? _engineBuild;

    /// <summary>Must run before anything else looks at or writes to the game folder through the engine.</summary>
    private async Task Recover(Op op, CancellationToken ct)
    {
        if (_engine is null || !_needsRecovery) return;
        _recoveryWaits = false;
        _recoveryWaitsForVortex = null;
        try
        {
            if (_engine.HasInterruptedRun)
            {
                // The records of a run that did not end say little, and to find Vortex they are not needed.
                var environment = inspector.Inspect(_game!, store.Settings, NothingManaged);
                if (VortexRecords.Lock(VortexRecords.In(environment), store.Settings))
                {
                    _recoveryWaitsForVortex = new([.. environment.Findings.Where(f => f.Kind == EnvironmentFindingKind.VortexManaged)], []);
                    return;
                }
                if (locator.IsGameRunning())
                {
                    _recoveryWaits = true;
                    return;
                }
            }
            var result = await _engine.RecoverAsync(ct).ConfigureAwait(false);
            _needsRecovery = false;
            _recoveryError = null;
            if (result is null) return;
            op.Mutated = true;
            op.Notices.Add(Tr("上一次改动游戏目录时程序被意外中断，现在已经自动处理。请看一下列表里哪些 Mod 还没有应用。"));
            op.Notices.AddRange(result.Warnings);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _recoveryError = ex.Message;
        }
    }

    private string RecoveryMessage => _recoveryWaitsForVortex is not null
        ? Tr("上一次改动游戏目录时程序被意外中断，还没有处理完，而 Vortex 装的 Mod 还在游戏里。管理器先不动游戏目录里的任何文件。请先在 Vortex 里清除部署（Purge），再点“刷新”，会接着处理。")
        : _recoveryWaits
        ? Tr("上一次改动游戏目录时程序被意外中断，还没有处理完，而游戏现在正在运行。为了不影响正在运行的游戏，管理器先不动游戏目录里的任何文件。请先退出游戏，再点“刷新”。")
        : Trf($"现在还不能改动游戏目录，因为启动时的检查没有完成：{_recoveryError?.TrimEnd('。', '.')}。处理好之后点“刷新”。");

    private async Task<IDeploymentEngine> RequireEngine(Op op, CancellationToken ct)
    {
        if (_unreachableGame is not null) throw new ManagerException(UnreachableMessage(_unreachableGame) + Tr("什么都没有改动。"));
        if (_game is null)
            throw new ManagerException(Tr("还没有找到游戏的安装位置，所以不能改动游戏目录。请先在设置里选择 Ready or Not 的安装文件夹。"));
        // To the engine a drive that is not connected would look like a game folder without any of our files.
        if (locator.FromFolder(_game.RootPath) is null)
            throw new ManagerException(Trf($"现在读不到游戏文件夹：{_game.RootPath}。什么都没有改动。如果它在移动硬盘上，请先接好硬盘；如果游戏被移动或卸载了，请在设置里重新选择文件夹。"));
        EnsureEngine(null);
        await Recover(op, ct).ConfigureAwait(false);
        if (_needsRecovery) throw new ManagerException(RecoveryMessage);
        _engine!.Settings = SettingsNow();
        _engine.LeaveAlone = LeaveAlone.Nothing;
        return _engine;
    }

    public bool IsGameRunning => locator.IsGameRunning();

    /// <summary>Looks at the disk: Vortex may have deployed since the window was drawn. See <see cref="VortexRecords"/>.</summary>
    private void RequireNoVortex(Op op, IDeploymentEngine engine, string action)
    {
        var environment = inspector.Inspect(_game!, store.Settings, engine.ManagedTargets);
        if (!VortexRecords.Lock(VortexRecords.In(environment), store.Settings)) return;
        // Nothing was changed, but the window has to learn of it.
        op.Mutated = true;
        throw new ManagerException(Trf($"Vortex 装的 Mod 还在游戏里，现在不能{action}。游戏目录没有被改动。请先在 Vortex 里清除部署（Purge）再试。"));
    }

    private void RequireNotRunning(string action)
    {
        if (locator.IsGameRunning())
            throw new ManagerException(Trf($"游戏正在运行，现在不能{action}。游戏目录没有被改动，请先退出游戏再试。"));
    }
}
