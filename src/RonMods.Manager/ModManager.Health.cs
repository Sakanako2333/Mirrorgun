using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>
    /// The queue is held only for the look at the state; the logs and the library are read beside it. Nothing is published,
    /// and it works while the game runs.
    /// </summary>
    public async Task<HealthReport> CheckHealthAsync(CancellationToken ct)
    {
        var facts = await Enqueue(Tr("游戏体检"), ct, _ => Task.FromResult(TakeFacts(ct)), publish: false).ConfigureAwait(false);
        return await Outside(Tr("游戏体检"), ct, () =>
        {
            var seen = facts with { Logs = facts.State.Game is { } game && logs is not null ? logs.Read(game, ct) : null };
            return Task.FromResult(HealthCheck.Run(seen, ct));
        }).ConfigureAwait(false);
    }

    private HealthFacts TakeFacts(CancellationToken ct)
    {
        // The game may have been updated since the start. Only this look needs to know; the state stays as it is.
        var before = _game;
        ManagerState state;
        try
        {
            if (before is not null) _game = locator.FromFolder(before.RootPath) ?? before;
            state = BuildState([], ct);
        }
        finally
        {
            _game = before;
        }
        ct.ThrowIfCancellationRequested();

        var facts = new HealthFacts(state, DateTimeOffset.Now)
        {
            LibraryProblem = store.LibraryProblem,
            GameRuns = locator.IsGameRunning(),
            StockCompared = !_steamMayBeRepairing && state.Game?.BuildId is not null,
        };
        if (state.Game is null) return facts with { NotLookedAt = _unreachableGame is null ? null : UnreachableMessage(_unreachableGame) };
        if (_engine is not { } engine) return facts with { NotLookedAt = Tr("没能准备好对游戏文件夹的读取，所以没有检查装进去的文件。") };
        if (_needsRecovery) return facts with { NotLookedAt = RecoveryMessage };

        var problems = new List<string>();
        var owners = Guard(problems, Tr("读取已安装的 mod 文件记录"), () => engine.ManagedOwners);
        var drift = Guard(problems, Tr("比较游戏目录和当前配置"), engine.CheckDrift);
        // The preview of "take everything out" names every original that is kept for one of our files.
        var originals = Guard(problems, Tr("比较游戏目录和当前配置"), () =>
            engine.Preview([]).Steps.Where(s => s.Action == DeployAction.RestoreOriginal).Select(s => s.Target).ToHashSet());
        if (owners is null || drift is null || originals is null) return facts with { NotLookedAt = problems[0] };
        originals.UnionWith(drift.Where(d => d.Kind == DriftKind.BackupMissing).Select(d => d.Target));
        return facts with
        {
            Usable = true,
            Owners = owners,
            Drift = drift,
            Originals = originals,
            Library = facts.LibraryProblem is not null ? [] : state.Mods.Where(r => r.Enabled)
                .SelectMany(r => r.Mod.InstallFiles.Select(f => new LibraryFile(r.Mod, f, store.GetSourcePath(r.Mod, f)))).ToArray(),
        };
    }
}
