using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>
    /// Set by a full reset, until the next start or refresh. Steam then replaces files at its own pace and does not
    /// tell when it is done, so comparing them would only raise false alarms.
    /// </summary>
    private bool _steamMayBeRepairing;

    // ---- changed game files ----

    private IReadOnlyList<string> ModifiedGameFiles(GameInstall game, IReadOnlySet<InstallTarget> managed, List<string> notices) =>
        CompareGameFiles(game, managed, notices).Changed;

    private StockCheck CompareGameFiles(GameInstall game, IReadOnlySet<InstallTarget> managed, List<string> notices)
    {
        var check = _steamMayBeRepairing ? new([], StockNotCompared.SteamRepairs)
            : Guard(notices, Tr("检查游戏原文件"), () => watch.Compare(game, managed)) ?? new([], StockNotCompared.Unreadable);
        _stockNotCompared = check.NotCompared;
        return check;
    }

    /// <summary>Of the last look, for the health check.</summary>
    private StockNotCompared _stockNotCompared = StockNotCompared.Unreadable;

    private static EnvironmentFinding ModifiedFinding(GameInstall game, IReadOnlyList<string> files)
    {
        var names = string.Join(Tr("、"), files.Take(3).Select(f => f[(f.LastIndexOf('/') + 1)..])) + (files.Count > 3 ? Trf($" 等 {files.Count} 个") : string.Empty);
        return new EnvironmentFinding(EnvironmentFindingKind.GameFilesModified, IssueSeverity.Warning,
            Trf($"这些游戏原文件在游戏版本没变的情况下被改过：{names}。多半是有 mod 直接覆盖了它们，或者文件被删掉了。"
            + $"停用 mod 不会让它们恢复。想换回原来的文件，可以用“还原成原版”；如果刚刚在 Steam 里验证过游戏文件，点“没问题”就不再提示。"),
            files.Select(f => Path.Combine(game.RootPath, f.Replace('/', Path.DirectorySeparatorChar))).ToArray());
    }

    public Task AcceptGameFilesAsync() => Enqueue(Tr("确认游戏文件"), CancellationToken.None, async op =>
    {
        var engine = await RequireEngine(op, CancellationToken.None).ConfigureAwait(false);
        watch.Accept(_game!, engine.ManagedTargets);
        _steamMayBeRepairing = false;
        return true;
    });

    // ---- shared by restore, removal and reset ----

    /// <summary>Nothing of ours is in the game any more, so there is nothing a game update could have outdated.</summary>
    private void ForgetDeployedBuild(Op op)
    {
        if (store.Settings.LastDeployedBuildId is null) return;
        try
        {
            store.SaveSettings(store.Settings with { LastDeployedBuildId = null });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Costs at most a needless hint after the next game update; the game is restored all the same.
            op.Notices.Add(Trf($"游戏已经还原，只是设置没有保存成功：{Translate(ex, Tr("保存设置")).Message}"));
            if (ex is IOException) Reload(op.Notices);
        }
    }

    /// <summary>
    /// The profile that is active now would put every mod back with the next launch. One without mods is left as well,
    /// because the confirmation names the profile that will be active. The game is already restored, so a failure here
    /// is only a notice.
    /// </summary>
    private void SwitchToVanilla(Op op)
    {
        try
        {
            var before = store.ActiveProfile;
            var empty = Normalize(before, store.Mods).Enabled.Count == 0;
            if (empty && IsVanillaName(before.Name)) return;
            var vanilla = VanillaProfile(before.Id);
            store.SetActiveProfile(vanilla.Id);
            op.Notices.Add(Trf($"已切换到方案“{vanilla.Name}”，你原来的方案“{before.Name}”没有变{(empty ? string.Empty : Tr("，切回去就能重新启用 mod"))}。"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            op.Notices.Add(Trf($"mod 已经从游戏里取出来，但没能切换到不带 mod 的方案，下次应用或启动游戏会把它们重新装上。不想这样的话，请先停用它们：{Translate(ex, Tr("切换方案")).Message}"));
            if (ex is IOException) Reload(op.Notices);
        }
    }

    private static bool IsVanillaName(string name) => IModManager.VanillaProfileNames.Any(vanilla =>
        name.Trim() is var trimmed && (trimmed == vanilla
            || (trimmed.StartsWith(vanilla + " ", StringComparison.Ordinal) && int.TryParse(trimmed.AsSpan(vanilla.Length + 1), out _))));

    /// <summary>One in which the user enabled mods is a selection to keep, whatever it is called.</summary>
    private Profile VanillaProfile(Guid active)
    {
        for (var number = 1; ; number++)
        {
            var name = number == 1 ? IModManager.VanillaProfileName : $"{IModManager.VanillaProfileName} {number}";
            if (store.Profiles.FirstOrDefault(p => string.Equals(p.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)) is not { } found)
                return store.CreateProfile(name, null);
            if (found.Id != active && Normalize(found, store.Mods).Enabled.Count == 0) return found;
        }
    }

    /// <summary>Asked before files are taken out, because the records of the missing backups are gone afterwards.</summary>
    /// <param name="modId">Null for all mods.</param>
    private static int LostBackups(IDeploymentEngine engine, Guid? modId)
    {
        try
        {
            var owners = engine.ManagedOwners;
            return engine.CheckDrift().Count(d => d.Kind == DriftKind.BackupMissing && (modId is null || (owners.TryGetValue(d.Target, out var owner) && owner == modId)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only decides about an extra hint. The operation itself reports what is wrong.
            return 0;
        }
    }

    private static void AddLostBackups(Op op, int count)
    {
        if (count > 0)
            op.Notices.Add(Trf($"有 {count} 个游戏原文件的备份找不到了，游戏里这几个文件还不是原来的样子。想换回原来的文件，可以用“还原成原版”，它会让 Steam 重新下载这些文件。"));
    }

    private bool IsEnabled(Guid modId) => store.ActiveProfile.Enabled.Contains(modId);

    /// <param name="modId">Counts only the files of this mod. Changes that are pending for others say nothing about it.</param>
    private int Unrecorded(IDeploymentEngine engine, Guid? modId = null)
    {
        try
        {
            var files = Want(engine).Files.Where(f => modId is null || f.ModId == modId).ToArray();
            // To the engine an empty list means "remove everything".
            return modId is not null && files.Length == 0 ? 0 : engine.Preview(files).Unrecorded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A mod that cannot be placed or whose files are gone; restoring and removing must stay possible.
            return 0;
        }
    }

    // ---- full reset ----

    private FullResetPlan BuildResetPlan(GameInstall game, IDeploymentEngine engine)
    {
        var managed = engine.ManagedTargets;
        var environment = inspector.Inspect(game, store.Settings, managed);
        var returning = engine.Preview([]).Steps.Where(s => s.Action == DeployAction.RestoreOriginal).Select(s => s.Target);
        var foreign = new ForeignFiles(game, environment, managed, returning, engine.StayingFiles);
        var modified = _steamMayBeRepairing ? [] : watch.Check(game, managed);
        return new FullResetPlan(managed.Count, foreign.Files, modified, foreign.LeftAlone);
    }

    public Task<FullResetPlan> PlanFullResetAsync(CancellationToken ct) => Enqueue(Tr("查看还原成原版会做什么"), ct, async op =>
    {
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        return BuildResetPlan(_game!, engine);
    }, publish: false);

    public Task<FullResetResult> FullResetAsync(IReadOnlyList<string> setAside, IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("还原成原版"), ct, async op =>
    {
        ArgumentNullException.ThrowIfNull(setAside);
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        RequireNotRunning(Tr("还原成原版"));
        RequireNoVortex(op, engine, Tr("还原成原版"));
        var game = _game!;
        var selected = setAside.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var plan = BuildResetPlan(game, engine);
        // The list was made for the confirmation; only what is still true of it may be moved.
        if (selected.Except(plan.ForeignFiles, StringComparer.OrdinalIgnoreCase).Any())
            throw new ManagerException(Tr("游戏文件夹里的内容和刚才列出来的不一样了，什么都没有改动。请重新打开“还原成原版”，看一下新的列表再确认。"));
        var targets = selected.Select(p => InstallTarget.Create(TargetRoot.Game, p)).ToArray();
        ct.ThrowIfCancellationRequested();

        op.Mutated = true;
        var warnings = new List<string>();
        try
        {
            warnings.AddRange((await TakeAllOut(op, engine, progress, ct).ConfigureAwait(false)).Warnings);
            op.Notices.AddRange(warnings);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ManagerException(Trf($"第一步没有完成，取出本管理器安装的 mod 时出错：{Translate(ex, Tr("取出 mod")).Message}其他 mod 文件没有移动，也没有让 Steam 验证游戏文件。"), ex);
        }

        if (op.Kept.Count == 0) ForgetDeployedBuild(op);

        SetAsideEntry? entry = null;
        if (targets.Length > 0)
        {
            var done = op.Kept.Count > 0 ? Tr("本管理器安装的文件，能取出的已经从游戏里取出来了，mod 库没有变") : plan.OurFiles > 0 ? Trf($"本管理器安装的 {plan.OurFiles} 个文件已经从游戏里取出来了，mod 库没有变") : Tr("本管理器没有装在游戏里的文件");
            try
            {
                entry = await engine.SetAsideAsync(targets, progress, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                op.Notices.Add(Trf($"还原成原版已取消。{done}；其他 mod 文件没有移动，也没有让 Steam 验证游戏文件。"));
                throw;
            }
            catch (Exception ex)
            {
                throw new ManagerException(Trf($"还原成原版只完成了一部分。{done}。移动其他 mod 文件时出错：{Translate(ex, Tr("移动其他 mod 文件")).Message}还没有让 Steam 验证游戏文件，可以解决问题后再做一次。"), ex);
            }
        }

        // From here on Steam may change any game file.
        _steamMayBeRepairing = true;
        try
        {
            watch.RecordAgainLater(game);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add(Trf($"Steam 修复文件之后，可能还会提示游戏原文件被改过，那时点“没问题”就可以：{ex.Message}"));
        }

        var started = true;
        try
        {
            locator.VerifyFiles();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            started = false;
            if (WrittenForUser(ex)) warnings.Add(ex.Message);
        }
        SwitchToVanilla(op);
        Tick(op, op.Kept);
        return new FullResetResult(entry, started, warnings);
    });

    public Task PutBackAsync(string setAsideId, IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("放回移出的文件"), ct, async op =>
    {
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        RequireNotRunning(Tr("把文件放回游戏"));
        RequireNoVortex(op, engine, Tr("把文件放回游戏"));
        if (engine.SetAside.All(e => e.Id != setAsideId)) throw new ManagerException(Tr("找不到这批移出的文件，它们可能已经放回去了。什么都没有改动。"));
        ct.ThrowIfCancellationRequested();
        op.Mutated = true;
        var result = await engine.PutBackAsync(setAsideId, progress, ct).ConfigureAwait(false);
        op.Notices.AddRange(result.Warnings);
    });
}
