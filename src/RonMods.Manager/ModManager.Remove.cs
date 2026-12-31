using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>What is kept for UE4SS, ronbank and ReShade lies in folders of these names. A script mod that is called the same shares it.</summary>
    private static readonly HashSet<string> StoresOfTools = new(StringComparer.OrdinalIgnoreCase) { "UE4SS", "ronbank-loader", "reshade-loader" };

    public Task RemoveModAsync(Guid modId, CancellationToken ct) => RemoveModAsync(modId, [], ct);

    public Task<IReadOnlyList<string>> ListAddedFilesAsync(Guid modId, CancellationToken ct) => Enqueue(Tr("查看 Mod 库里的文件"), ct, _ => Task.FromResult(store.AddedFiles(modId)), publish: false);

    /// <summary>Asked again where they would be deleted: the player may have put one there after answering.</summary>
    private void RequireAgreed(ModPackage mod, IReadOnlyCollection<string> agreed, string consequence)
    {
        if (store.AddedFiles(mod.Id).Except(agreed, StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } unseen)
            throw new ManagerException(Trf($"“{mod.Name}”在 Mod 库的文件夹里有压缩包里没有的文件（{unseen.Replace('/', '\\')}），可能是你自己放的。{consequence}"));
    }

    public Task RemoveModAsync(Guid modId, IReadOnlyCollection<string> added, CancellationToken ct) => Enqueue(Tr("删除 Mod"), ct, async op =>
    {
        var mod = FindMod(modId);
        RequireNotExporting(mod, Tr("删除"));
        RequireLibrary();
        RequireAgreed(mod, added, Tr("这次没有移除，什么都没有改动。请再点一次“移除”，看过之后再决定。"));
        // Without its game folder nobody can tell whether the mod is still installed there.
        if (_unreachableGame is not null) throw new ManagerException(UnreachableMessage(_unreachableGame) + Trf($"所以现在不能删除“{mod.Name}”，什么都没有改动。"));
        if (_game is not null)
        {
            var engine = await RequireEngine(op, ct).ConfigureAwait(false);
            if (engine.ManagedOwners.Values.Contains(mod.Id))
            {
                RequireNotRunning(Tr("删除已经装进游戏的 Mod"));
                RequireNoVortex(op, engine, Tr("删除已经装进游戏的 Mod"));
                ct.ThrowIfCancellationRequested();
                var lost = LostBackups(engine, mod.Id);
                op.Mutated = true;
                DeploymentResult result;
                try { result = await engine.RemoveModAsync(mod.Id, null, ct).ConfigureAwait(false); }
                catch (DeploymentException ex) when (ex.Taken is { Stuck: { } path }) { throw NotRemoved(op, mod, path); }
                op.Notices.AddRange(result.Warnings);
                AddLostBackups(op, lost);
            }
            else if (IsEnabled(mod.Id) && Unrecorded(engine, mod.Id) > 0)
            {
                // It may be one of them, and once it has left the library nothing would ever take its files out again.
                throw new ManagerException(Trf($"游戏里有一些 Mod 文件没有安装记录，“{mod.Name}”可能就在其中，现在删除会把它的文件留在游戏里。什么都没有改动。请先点“应用”补上记录，再删除。"));
            }
        }
        // Taking it out of the game can take minutes.
        if (op.Mutated) RequireAgreed(mod, added, Tr("它已经从游戏里取出来了，Mod 库里的没有动。请再点一次“移除”，看过之后再决定。"));
        op.Mutated = true;
        store.RemoveMod(mod.Id);
        ForgetInGroups(mod.Id, op.Notices);
        await DeleteSettingsOf(mod, op).ConfigureAwait(false);
    });

    /// <summary>
    /// The mod is gone by now, so nothing in here may fail the removal or be cancelled half way: what cannot be deleted stays where the
    /// settings window lists it.
    /// </summary>
    private async Task DeleteSettingsOf(ModPackage mod, Op op)
    {
        if (_game is null || !ModVersions.KeepsSettings(mod)) return;
        try
        {
            var engine = await RequireEngine(op, CancellationToken.None).ConfigureAwait(false);
            foreach (var stored in engine.StoredPlayerFiles.Where(s => ModVersions.IsOf(mod, s.Folder)))
            {
                if (IsOfAnother(mod.Id, stored.Folder))
                {
                    op.Notices.Add(Trf($"“{mod.Name}”的脚本文件夹 {stored.Folder} 还有别的 Mod 或工具在用，所以改过的设置没有删除。需要的话，可以在“设置”里清除。"));
                    continue;
                }
                IReadOnlyList<string> spared;
                try { spared = await engine.DeletePlayerFilesOfModAsync(stored.Folder, CancellationToken.None).ConfigureAwait(false); }
                catch (DeploymentException ex)
                {
                    // The other folders have nothing to do with it.
                    op.Notices.Add(NotDeleted(mod, ex));
                    continue;
                }
                // Taking the mod out has just announced where they are kept.
                op.Notices.RemoveAll(n => n.Contains(stored.Location, StringComparison.Ordinal));
                if (spared.Count > 0 && GameConfigPaths.IsStoreFolder(stored.Folder)) op.Notices.Add(Trf($"“{mod.Name}”的 {string.Join(Tr("、"), spared)} 可能是游戏自己的文件（例如游戏更新带来的），所以没有删除，收在 {stored.Location}。"));
                else if (spared.Count > 0) op.Notices.Add(Trf($"{stored.Folder} 里的 {string.Join(Tr("、"), spared)} 在装“{mod.Name}”之前就已经在游戏里，所以没有删除，收在 {stored.Location}。"));
            }
        }
        catch (Exception ex) when (ex is ManagerException or DeploymentException or IOException or UnauthorizedAccessException)
        {
            op.Notices.Add(NotDeleted(mod, ex));
        }
    }

    private static string NotDeleted(ModPackage mod, Exception error) => Trf($"“{mod.Name}”已经移除，但改过的设置没有删除成功：{error.Message}");
}
