using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    public Task<ManagerState> StartAsync(CancellationToken ct) => Enqueue(Tr("启动"), ct, async op =>
    {
        // Runs again when the user lets the program look for the game once more.
        try
        {
            LoadStores(op.Notices);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _started = false;
            _startError = Translate(ex, Tr("读取 mod 库")).Message;
            throw;
        }
        FillInDownloadNames();
        LoadKnownUpdates();
        _steamMayBeRepairing = false;
        ResolveGame(op);
        _ = KeepLogs();
        // Recovery comes before the first Preview/Inspect, so nothing reads a half-finished game folder.
        await Recover(op, ct).ConfigureAwait(false);
        _started = true;
        _startError = null;
        await MoveLibraryByItself(op, ct).ConfigureAwait(false);
        return Finish(op, ct);
    }, needsStart: false);

    public Task<ManagerState> RefreshAsync(CancellationToken ct) => Enqueue(Tr("刷新"), ct, async op =>
    {
        _steamMayBeRepairing = false;
        LookForLibrary(op);
        if (_game is null) ResolveGame(op);
        else LookAgain(op, _game.RootPath);
        EnsureEngine(op.Notices);
        await Recover(op, ct).ConfigureAwait(false);
        return Finish(op, ct);
    });

    // Start and Refresh return the state, so they build it themselves; Execute publishes op.Final.
    private ManagerState Finish(Op op, CancellationToken ct) => op.Final = BuildState(op.Notices, ct);

    private void ResolveGame(Op op)
    {
        var saved = store.Settings.GameRoot;
        var game = string.IsNullOrWhiteSpace(saved) ? null : Guard(op.Notices, Tr("读取保存的游戏文件夹"), () => locator.FromFolder(saved));
        game ??= Guard(op.Notices, Tr("查找游戏"), locator.Detect);
        if (!string.IsNullOrWhiteSpace(saved) && !SamePath(saved, game?.RootPath) && HasInstalledFiles(saved))
        {
            FollowOrWait(op, saved, game);
            return;
        }
        if (game is not null && !SamePath(saved, game.RootPath))
        {
            var root = game.RootPath;
            Guard(op.Notices, Tr("保存游戏文件夹的位置"), () => { SaveSettings(op, store.Settings with { GameRoot = root }); return (string?)root; });
        }
        UseGame(game, op.Notices);
    }

    // ---- list edits: only the store changes, the game folder waits for Apply ----

    public Task SetEnabledAsync(IReadOnlyCollection<Guid> modIds, bool enabled) => Enqueue(Tr("启用或停用 mod"), op =>
    {
        var mods = store.Mods.ToArray();
        var known = mods.Select(m => m.Id).ToHashSet();
        if (modIds.Any(id => !known.Contains(id))) throw new ManagerException(Tr("选中的 mod 里有已经被删除的，什么都没有改动。请在刷新后的列表里重新选择。"));
        var profile = Normalize(store.ActiveProfile, mods);
        var set = profile.Enabled.ToHashSet();
        if (enabled) set.UnionWith(modIds); else set.ExceptWith(modIds);
        op.Mutated = true;
        store.SaveProfile(profile with { Enabled = set });
    });

    public Task SetOrderAsync(IReadOnlyList<Guid> order) => Enqueue(Tr("调整顺序"), op =>
    {
        var mods = store.Mods.ToArray();
        // A list made from an older state may miss new mods or still name removed ones: keep what is valid.
        var profile = Normalize(store.ActiveProfile with { Order = order }, mods);
        op.Mutated = true;
        store.SaveProfile(profile);
    });

    /// <summary>The last sorting in this session: which profile, the order before and the one it made.</summary>
    private (Guid Profile, IReadOnlyList<Guid> Before, IReadOnlyList<Guid> After)? _sorted;

    private bool CanUndoSort(Profile active) => _sorted is { } last && last.Profile == active.Id && last.After.SequenceEqual(active.Order);

    public OrderProposal PlanOrder(IReadOnlyList<OrderChoice> choices) =>
        OrderAdvisor.Propose(_state ?? throw new ManagerException(Tr("程序还没有完成启动，稍等一下再试。什么都没有改动。")), choices);

    public Task SortAsync(OrderProposal seen, IReadOnlyList<OrderChoice> choices) => Enqueue(Tr("自动排序"), op =>
    {
        var now = OrderAdvisor.Propose(_state!, choices);
        if (now.ProfileId != seen.ProfileId || !now.Before.SequenceEqual(seen.Before) || !now.Order.SequenceEqual(seen.Order))
            throw new PlanChangedException(Tr("mod 列表在这期间有变化，顺序没有改动。请重新点“自动排序”。"));
        var profile = Normalize(store.ActiveProfile with { Order = now.Order }, store.Mods.ToArray());
        op.Mutated = true;
        store.SaveProfile(profile);
        _sorted = (profile.Id, now.Before, profile.Order);
    });

    public Task UndoSortAsync() => Enqueue(Tr("撤销自动排序"), op =>
    {
        var active = store.ActiveProfile;
        if (_sorted is not { } last || !CanUndoSort(active)) throw new ManagerException(Tr("排序之后顺序又变过，不能撤销了。现在的顺序没有改动。"));
        op.Mutated = true;
        store.SaveProfile(active with { Order = last.Before });
        _sorted = null;
    });

    public Task RenameModAsync(Guid modId, string name) => Enqueue(Tr("重命名 mod"), op =>
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) throw new ManagerException(Tr("名称不能为空，原来的名称没有改动。"));
        var mod = FindMod(modId);
        if (mod.Name == trimmed) return;
        op.Mutated = true;
        store.UpdateMod(mod with { Name = trimmed });
    });

    public Task SetNotesAsync(Guid modId, string? notes) => Enqueue(Tr("保存备注"), op =>
    {
        var mod = FindMod(modId);
        op.Mutated = true;
        store.UpdateMod(mod with { Notes = string.IsNullOrWhiteSpace(notes) ? null : notes });
    });

    // ---- writing to the game folder ----

    public Task ApplyAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => Apply(null, progress, ct);

    public Task ApplyAsync(ManagerState seen, IProgress<OperationProgress>? progress, CancellationToken ct) => Apply(seen, progress, ct);

    private Task Apply(ManagerState? seen, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Enqueue(Tr("应用 mod"), ct, op => ApplyCore(op, Tr("应用 mod"), seen, progress, ct));

    public Task ApplyAndLaunchAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => ApplyAndLaunch(null, progress, ct);

    public Task ApplyAndLaunchAsync(ManagerState seen, IProgress<OperationProgress>? progress, CancellationToken ct) => ApplyAndLaunch(seen, progress, ct);

    private Task ApplyAndLaunch(ManagerState? seen, IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("启动游戏"), ct, async op =>
    {
        // Before applying: that may take UE4SS out of the game, and its log with it.
        await Task.WhenAny(KeepLogs(), Task.Delay(KeepWait, ct)).ConfigureAwait(false);
        var applied = await ApplyCore(op, Tr("启动游戏"), seen, progress, ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested) throw applied ? new LaunchCancelledException() : new OperationCanceledException(ct);
        try
        {
            locator.Launch();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ManagerException(Trf($"mod 已经应用好，但没能通过 Steam 启动游戏：{ex.Message}。可以自己从 Steam 启动。"), ex);
        }
    });

    /// <returns>True when something was changed in the game.</returns>
    private async Task<bool> ApplyCore(Op op, string action, ManagerState? seen, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        // Its files would look missing, and every mod with them.
        RequireLibrary();
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        RequireNotRunning(action);
        _game = locator.FromFolder(_game!.RootPath) ?? _game;
        // Before anything is worked out, so that a plan made from older records is never carried out.
        var records = engine.RecordsVersion;
        var wanted = Want(engine);
        var files = engine.Preview(wanted.Files);
        var preview = WithNextPreset(files, engine, wanted);
        var newPresets = preview.Steps.Any(s => s.Action == DeployAction.Add && ReShadePaths.FitsMod(FileKind.ReShadePreset, s.Target));
        if (seen is not null && WhatIsNew(seen, wanted, preview) is { } news)
        {
            op.Mutated = true;
            throw new PlanChangedException(Trf($"{news}这次什么都没有改动。请看一下现在的列表，确认后再试一次。"));
        }
        // Another preset alone is no work for the engine's run.
        if (files.NeedsApply)
        {
            ct.ThrowIfCancellationRequested();
            op.Mutated = true;
            try
            {
                var result = await engine.ApplyAsync(wanted.Files, records, progress, ct).ConfigureAwait(false);
                op.Notices.AddRange(result.Warnings);
            }
            catch (RecordsChangedException)
            {
                throw new PlanChangedException(Tr("另一个管理器窗口刚刚改动了游戏里的 mod，所以这次什么都没有改动。请看一下现在的列表，确认后再试一次。"));
            }
        }
        var chosen = ChoosePreset(op, engine, wanted, newPresets);
        if (store.Settings.LastDeployedBuildId != _game.BuildId)
        {
            op.Mutated = true;
            RememberDeployedBuild(op);
        }
        return files.NeedsApply || (chosen && preview.NextPreset is not null);
    }

    private void RememberDeployedBuild(Op op)
    {
        try
        {
            store.SaveSettings(store.Settings with { LastDeployedBuildId = _game!.BuildId });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The mods are in the game, so this must not look like a failed apply or keep the game from starting.
            // After another window saved something the store has to be read again; that window may have noted the build too.
            if (ex is IOException && Reload(op.Notices) && store.Settings.LastDeployedBuildId == _game!.BuildId) return;
            op.Notices.Add(Tr("mod 已经应用好，只是没能记下现在的游戏版本。游戏更新以后，可能不会提醒你 mod 需要检查。"));
        }
    }

    /// <summary>
    /// What this plan would do that <paramref name="seen"/> did not show; null when the user knows it all. Less to do than
    /// shown, or a file that is only added again, is no reason to ask: nothing gets lost by it.
    /// </summary>
    private string? WhatIsNew(ManagerState seen, Wanted wanted, DeploymentPreview preview)
    {
        if (!SamePath(seen.Game?.RootPath, _game!.RootPath)) return Tr("游戏文件夹已经换了。");

        var knownBlocks = seen.Mods.Where(r => r is { Enabled: true, Blocked: not null } && r.Blocked.Reason != BlockReason.NothingToInstall).Select(r => r.Mod.Id).ToHashSet();
        var blocked = store.Mods.Where(m => wanted.Blocks.ContainsKey(m.Id) && !knownBlocks.Contains(m.Id)).Select(m => $"“{m.Name}”").ToArray();
        if (blocked.Length > 0) return Trf($"{string.Join(Tr("、"), blocked)}现在装不进游戏，和刚才显示的不一样。");

        var knownSkips = seen.Preview.Skipped.Select(s => s.Target).ToHashSet();
        if (preview.Skipped.FirstOrDefault(s => IsDamaged(s) && !knownSkips.Contains(s.Target)) is { } left) return Trf($"有文件现在不能安装。{left.Reason}");

        var knownDrift = seen.Preview.Drifted.Select(d => (d.Target, d.Kind)).ToHashSet();
        if (preview.Drifted.FirstOrDefault(d => !knownDrift.Contains((d.Target, d.Kind))) is { } drifted)
            return Trf($"游戏里的文件在这期间被改动过（{Path.GetFileName(drifted.Target.RelativePath)}）。");

        var knownPlayerFiles = seen.Preview.PlayerFiles.Where(f => f.Action == PlayerFileAction.Outdated).ToHashSet();
        if (preview.PlayerFiles.FirstOrDefault(f => f.Action == PlayerFileAction.Outdated && !knownPlayerFiles.Contains(f)) is { } outdated)
            return Trf($"你改过的 {outdated.Folder}/{outdated.Path} 会被新版本换下来，刚才没有显示。");

        if (preview.NextPreset is { } preset && !preset.Equals(seen.Preview.NextPreset, StringComparison.OrdinalIgnoreCase))
            return Trf($"默认的画面预设会换成 {preset}，刚才没有显示。");

        var knownSteps = seen.Preview.Steps.Select(s => (s.Action, s.Target, s.ModId, s.BacksUpOriginal)).ToHashSet();
        var written = seen.Preview.Steps.Where(s => s.Action is DeployAction.Add or DeployAction.Update or DeployAction.Replace).Select(s => (s.Target, s.ModId)).ToHashSet();
        return preview.Steps.All(s => knownSteps.Contains((s.Action, s.Target, s.ModId, s.BacksUpOriginal))
            || (s is { Action: DeployAction.Add, BacksUpOriginal: false } && written.Contains((s.Target, s.ModId)))) ? null : Tr("要做的改动和刚才显示的不一样。");
    }

    public Task RestoreAllAsync(IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("移除所有 mod"), ct, async op =>
    {
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        RequireNotRunning(Tr("还原游戏"));
        ct.ThrowIfCancellationRequested();
        var lost = LostBackups(engine, null);
        // Without ours, folders the player put beside our script mods stay but do nothing.
        var ourLayouts = Enum.GetValues<Ue4ssLayout>().Where(l => engine.ManagedTargets.Contains(Ue4ssChoice.Dll(l))).ToArray();
        op.Mutated = true;
        op.Notices.AddRange((await engine.RestoreAllAsync(progress, ct).ConfigureAwait(false)).Warnings);
        // Counted afterwards, against the profile that was installed: what is still there now was really left behind.
        var unrecorded = Unrecorded(engine);
        var idle = ourLayouts.SelectMany(ScriptFolders).ToArray();
        if (idle.Length > 0)
            op.Notices.Add(Trf($"这些脚本 mod 不是管理器安装的，仍然留在游戏里：{string.Join(Tr("、"), idle)}。UE4SS 已经取出，所以它们现在不会运行。"));
        var unsure = new List<string>();
        if (HasUnrecorded(engine, store.Loader, [.. Enum.GetValues<Ue4ssLayout>().Select(Ue4ssChoice.Dll)])) unsure.Add(LoaderName);
        if (HasUnrecorded(engine, store.BankLoader, InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll))) unsure.Add(BankLoaderName);
        if (HasUnrecorded(engine, store.ReShade, InstallTarget.Create(TargetRoot.Game, ReShadePaths.Dll))) unsure.Add(ReShadeName);
        foreach (var name in unsure)
            op.Notices.Add(Trf($"{name} 还在游戏里。没有它的安装记录，分不清是管理器装的还是你自己放的，所以没有取出来。想把它也移出去，可以用“还原成原版”。"));
        ForgetDeployedBuild(op);
        SwitchToVanilla(op);
        AddLostBackups(op, lost);
        if (unrecorded > 0)
            op.Notices.Add(Trf($"游戏里还有 {unrecorded} 个 mod 文件没有安装记录，所以没有取出来。想把它们也清掉，可以用“还原成原版”。"));
    });

    // ---- profiles ----

    private string ValidProfileName(string name, Guid? self)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) throw new ManagerException(Tr("方案名称不能为空，什么都没有改动。"));
        if (store.Profiles.Any(p => p.Id != self && string.Equals(p.Name.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
            throw new ManagerException(Trf($"已经有一个叫“{trimmed}”的方案，什么都没有改动。请换一个名称。"));
        return trimmed;
    }

    private Profile FindProfile(Guid id) =>
        store.Profiles.FirstOrDefault(p => p.Id == id) ?? throw new ManagerException(Tr("找不到这个方案，它可能已经被删除。什么都没有改动。"));

    public Task SwitchProfileAsync(Guid profileId) => Enqueue(Tr("切换方案"), op =>
    {
        var profile = FindProfile(profileId);
        if (store.ActiveProfile.Id == profile.Id) return;
        op.Mutated = true;
        store.SetActiveProfile(profile.Id);
    });

    public Task<Profile> CreateProfileAsync(string name, bool copyCurrent) => Enqueue(Tr("新建方案"), CancellationToken.None, op =>
    {
        var valid = ValidProfileName(name, null);
        op.Mutated = true;
        return Task.FromResult(store.CreateProfile(valid, copyCurrent ? store.ActiveProfile.Id : null));
    });

    public Task RenameProfileAsync(Guid profileId, string name) => Enqueue(Tr("重命名方案"), op =>
    {
        var profile = FindProfile(profileId);
        var valid = ValidProfileName(name, profile.Id);
        if (profile.Name == valid) return;
        op.Mutated = true;
        store.SaveProfile(profile with { Name = valid });
    });

    public Task DeleteProfileAsync(Guid profileId) => Enqueue(Tr("删除方案"), op =>
    {
        var profile = FindProfile(profileId);
        var other = store.Profiles.FirstOrDefault(p => p.Id != profile.Id)
            ?? throw new ManagerException(Tr("这是最后一个方案，不能删除。什么都没有改动。"));
        op.Mutated = true;
        if (store.ActiveProfile.Id == profile.Id) store.SetActiveProfile(other.Id);
        store.DeleteProfile(profile.Id);
    });

    // ---- settings ----

    public Task SetGameFolderAsync(string folder) => Enqueue(Tr("更换游戏文件夹"), CancellationToken.None, async op =>
    {
        var install = (string.IsNullOrWhiteSpace(folder) ? null : locator.FromFolder(folder))
            ?? throw new ManagerException(Tr("这个文件夹里没有找到 Ready or Not，设置没有改动。请选择 Steam 库里的“Ready Or Not”文件夹（里面有 ReadyOrNot 子文件夹）。"));
        // The records of a moved game must not follow it with a library that another window has moved away.
        LookForLibrary(op);
        var old = _game?.RootPath ?? store.Settings.GameRoot;
        if (!string.IsNullOrWhiteSpace(old) && !SamePath(old, install.RootPath)) await LeaveGameFolder(op, old, install).ConfigureAwait(false);
        op.Mutated = true;
        if (!SamePath(store.Settings.GameRoot, install.RootPath)) SaveSettings(op, store.Settings with { GameRoot = install.RootPath });
        UseGame(install, op.Notices);
        await Recover(op, CancellationToken.None).ConfigureAwait(false);
        return true;
    });

    public Task UpdateSettingsAsync(Func<AppSettings, AppSettings> change) => Enqueue(Tr("保存设置"), CancellationToken.None, async op =>
    {
        var current = store.Settings;
        // These three are changed only through their own operations.
        var next = change(current) with { GameRoot = current.GameRoot, ActiveProfileId = current.ActiveProfileId, LastDeployedBuildId = current.LastDeployedBuildId };
        var libraryMoves = !SamePath(next.LibraryRoot, current.LibraryRoot) && !SamePath(next.LibraryRoot, store.LibraryRoot);
        if (libraryMoves) await RequireLibraryCanChange(op).ConfigureAwait(false);
        SaveSettings(op, next);
        EnsureEngine(op.Notices);
        await Recover(op, CancellationToken.None).ConfigureAwait(false);
        return true;
    });
}
