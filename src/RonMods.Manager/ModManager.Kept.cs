using RonMods.Contracts;

namespace RonMods.Manager;

// Old files that lie in the library because nobody but the player may delete them. See also PutBackAsync in ModManager.Reset.cs.
public sealed partial class ModManager
{
    public Task PutBackSupersededAsync(string id, IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("放回被换下来的文件"), ct, async op =>
    {
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        RequireNotRunning(Tr("把文件放回游戏"));
        RequireNoVortex(op, engine, Tr("把文件放回游戏"));
        ct.ThrowIfCancellationRequested();
        op.Mutated = true;
        op.Notices.AddRange((await engine.PutBackSupersededAsync(id, progress, ct).ConfigureAwait(false)).Warnings);
    });

    // Nothing in the game changes, so it may be running.
    public Task DeleteSetAsideAsync(string setAsideId, IReadOnlyCollection<string> added, CancellationToken ct) => DeleteKept(engine => engine.DeleteSetAsideAsync(setAsideId, added, ct), ct);

    public Task<IReadOnlyList<string>> ListAddedToSetAsideAsync(string setAsideId, CancellationToken ct) => Enqueue(Tr("读取移出游戏的文件"), ct, async op =>
        (await RequireEngine(op, ct).ConfigureAwait(false)).AddedToSetAside(setAsideId), publish: false);

    public Task DeleteSupersededAsync(string id, IReadOnlyCollection<string> seen, CancellationToken ct) => DeleteKept(engine => engine.DeleteSupersededAsync(id, seen, ct), ct);

    private Task DeleteKept(Func<IDeploymentEngine, Task> delete, CancellationToken ct) => Enqueue(Tr("删除留下的旧文件"), ct, async op =>
    {
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        op.Mutated = true;
        await delete(engine).ConfigureAwait(false);
    });
}
