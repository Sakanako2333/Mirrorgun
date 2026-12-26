using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    public Task RemoveModAsync(Guid modId, CancellationToken ct) => Enqueue(Tr("删除 mod"), ct, async op =>
    {
        var mod = FindMod(modId);
        RequireNotExporting(mod, Tr("删除"));
        RequireLibrary();
        // Without its game folder nobody can tell whether the mod is still installed there.
        if (_unreachableGame is not null) throw new ManagerException(UnreachableMessage(_unreachableGame) + Trf($"所以现在不能删除“{mod.Name}”，什么都没有改动。"));
        if (_game is not null)
        {
            var engine = await RequireEngine(op, ct).ConfigureAwait(false);
            if (engine.ManagedOwners.Values.Contains(mod.Id))
            {
                RequireNotRunning(Tr("删除已经装进游戏的 mod"));
                ct.ThrowIfCancellationRequested();
                var lost = LostBackups(engine, mod.Id);
                op.Mutated = true;
                var result = await engine.RemoveModAsync(mod.Id, null, ct).ConfigureAwait(false);
                op.Notices.AddRange(result.Warnings);
                AddLostBackups(op, lost);
            }
            else if (IsEnabled(mod.Id) && Unrecorded(engine, mod.Id) > 0)
            {
                // It may be one of them, and once it has left the library nothing would ever take its files out again.
                throw new ManagerException(Trf($"游戏里有一些 mod 文件没有安装记录，“{mod.Name}”可能就在其中，现在删除会把它的文件留在游戏里。什么都没有改动。请先点“应用”补上记录，再删除。"));
            }
        }
        op.Mutated = true;
        store.RemoveMod(mod.Id);
        ForgetInGroups(mod.Id, op.Notices);
    });
}
