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
            Trf($"这些游戏原文件在游戏版本没变的情况下被改过：{names}。多半是有 Mod 直接覆盖了它们，或者文件被删掉了。"
            + $"停用 Mod 不会让它们恢复。想换回原来的文件，可以用“还原成原版”；如果刚刚在 Steam 里验证过游戏文件，点“没问题”就不再提示。"),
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
            // Whoever has just brought mods over goes on with this profile.
            if (empty && (IsVanillaName(before.Name) || store.Settings.RestoreAfterMigration)) return;
            var vanilla = VanillaProfile(before.Id);
            store.SetActiveProfile(vanilla.Id);
            op.Notices.Add(Trf($"已切换到方案“{vanilla.Name}”，你原来的方案“{before.Name}”没有变{(empty ? string.Empty : Tr("，切回去就能重新启用 Mod"))}。"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            op.Notices.Add(Trf($"Mod 已经从游戏里取出来，但没能切换到不带 Mod 的方案，下次应用或启动游戏会把它们重新装上。不想这样的话，请先停用它们：{Translate(ex, Tr("切换方案")).Message}"));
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

    private ExtraFiles FindExtraFiles(GameInstall game, IReadOnlySet<InstallTarget> managed) =>
        new(game, locator.OriginalFiles(game), locator.IsKnownToSteam(game), managed, [store.LibraryRoot, AppContext.BaseDirectory], Environment.ProcessPath);

    private FullResetPlan BuildResetPlan(GameInstall game, IDeploymentEngine engine)
    {
        var managed = engine.ManagedTargets;
        var originals = locator.OriginalFiles(game);
        var extra = FindExtraFiles(game, managed);
        // Covered by a file of ours now, and back in its place once that is out.
        var returning = engine.Preview([]).Steps.Where(s => s.Action == DeployAction.RestoreOriginal && s.Target.Root == TargetRoot.Game).Select(s => s.Target.RelativePath)
            .Where(p => originals is not null ? !originals.Contains(p) : p.StartsWith(GameFolders.VoiceMod + "/", StringComparison.OrdinalIgnoreCase) || p.StartsWith(GameFolders.Paks + "/", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith(RonbankPaths.ModBanks + "/", StringComparison.OrdinalIgnoreCase) || (p.StartsWith(GameFolders.Binaries + "/", StringComparison.OrdinalIgnoreCase) && !GameDllPaths.IsOfTheGame(Path.GetFileName(p))))
            .Concat(engine.StayingFiles.Where(t => t.Root == TargetRoot.Game).Select(t => t.RelativePath))
            .Except(extra.Files, StringComparer.OrdinalIgnoreCase).ToList();
        var notes = new List<string>();
        if (extra.Links.Count > 0) notes.Add(Trf($"这些文件夹是指向别处的链接，里面的东西没有检查，也不会删：{string.Join(Tr("、"), extra.Links.Select(l => l.Replace('/', '\\')))}。"));
        if (extra.Unread.Count > 0) notes.Add(Trf($"这些文件夹打不开，里面的内容没有检查到：{string.Join(Tr("、"), extra.Unread.Select(l => l.Replace('/', '\\')))}。"));
        if (!locator.IsKnownToSteam(game)) notes.Add(Tr("这份游戏不是 Steam 装在这里的，删错了没有办法补回来，所以分不清是不是游戏自带的文件都留着。"));
        if (extra.Files.Any(f => f.StartsWith(GameFolders.Paks + "/mod", StringComparison.OrdinalIgnoreCase) && IsModIo(f)))
            notes.Add(Tr("游戏内置的 Mod 菜单（mod.io）下载的 Mod 也会删掉。请同时在游戏的 Mod 菜单里取消订阅，否则可能又会下载回来。"));
        if (originals is null) notes.Add(Tr("读不到 Steam 的原版文件清单时，只检查平时放 Mod 的文件夹。放在别处的多余文件不会列出来，也不会删。"));
        var modified = _steamMayBeRepairing ? [] : watch.Check(game, managed);
        long SizeOf(string path) => StampOfExtra(engine, path)?.Size ?? 0;
        return new FullResetPlan(managed.Count, [.. extra.Files, .. returning], modified, notes)
        {
            Entries = [.. extra.Entries, .. returning.Select(r => new ExtraEntry(r, 1, SizeOf(r)))], KnowsOriginals = originals is not null, SteamRepairs = locator.IsKnownToSteam(game),
            KeepsProfile = store.Settings.RestoreAfterMigration && store.ActiveProfile.Enabled.Count == 0,
        };
    }

    private static bool IsModIo(string path) => path[(GameFolders.Paks.Length + 1)..].Split('/')[0].Replace(".", "", StringComparison.Ordinal).Equals("modio", StringComparison.OrdinalIgnoreCase);

    /// <summary>What the files looked like when they were last shown. There is no way back, so a file that was replaced since has to be seen again.</summary>
    private IReadOnlyDictionary<string, ExtraStamp?> _shownStamps = new Dictionary<string, ExtraStamp?>();

    /// <param name="Change">See <see cref="ChangeTime"/>. A program can put size and time back, but not this.</param>
    /// <param name="Source">Where it was. Coming back into its place in the game is a change too, and says nothing about the content.</param>
    private sealed record ExtraStamp(long Size, long Written, long? Change, string Source)
    {
        public bool IsSame(ExtraStamp? now) => now is not null && (Size, Written) == (now.Size, now.Written)
            && (Change is null || now.Change is null || Change == now.Change || !Source.Equals(now.Source, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Of the file that would be deleted: under one of ours it is the one that comes back.</summary>
    private ExtraStamp? StampOfExtra(IDeploymentEngine engine, string path) => SourceOfExtra(engine, path) is { } full && new FileInfo(full) is { Exists: true } file
        // Of a link it would be that of the file it leads to.
        ? new(file.Length, file.LastWriteTimeUtc.Ticks, (file.Attributes & FileAttributes.ReparsePoint) == 0 ? ChangeTime.Of(full) : null, full) : null;

    /// <param name="now">What is there, for the last look right before it is deleted.</param>
    private bool WasReplaced(IDeploymentEngine engine, string path, out ExtraStamp? now)
    {
        now = StampOfExtra(engine, path);
        return _shownStamps.TryGetValue(path, out var then) && (then is null ? now is not null : !then.IsSame(now));
    }

    private string? SourceOfExtra(IDeploymentEngine engine, string path)
    {
        if (path.EndsWith('/')) return null;
        var target = InstallTarget.Create(TargetRoot.Game, path);
        return engine.ManagedTargets.Contains(target) && !engine.StayingFiles.Contains(target) ? engine.BackupOf(target) : HandPlaced.Full(_game!, path);
    }

    public Task<FullResetPlan> PlanFullResetAsync(CancellationToken ct) => Enqueue(Tr("查看还原成原版会做什么"), ct, async op =>
    {
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        var plan = BuildResetPlan(_game!, engine);
        _shownStamps = plan.ExtraFiles.ToDictionary(f => f, f => StampOfExtra(engine, f), StringComparer.OrdinalIgnoreCase);
        return plan;
    }, publish: false);

    public Task<FullResetResult> FullResetAsync(IReadOnlyList<string> shown, IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("还原成原版"), ct, async op =>
    {
        ArgumentNullException.ThrowIfNull(shown);
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        RequireNotRunning(Tr("还原成原版"));
        RequireNoVortex(op, engine, Tr("还原成原版"));
        var game = _game!;
        var seen = new Dictionary<string, (long Size, long Written)>(StringComparer.Ordinal);
        RequireMigrated(engine, seen, Tr("什么都没有改动"), progress, ct);
        var agreed = shown.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plan = BuildResetPlan(game, engine);
        // The list was made for the confirmation, and there is no way back. What came in since then has not been agreed to.
        if (plan.ExtraFiles.Any(f => !agreed.Contains(f) || WasReplaced(engine, f, out _)))
            throw new ManagerException(Tr("游戏文件夹里的内容和刚才列出来的不一样了，什么都没有改动。请重新打开“还原成原版”，看一下新的列表再确认。"));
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
            throw new ManagerException(Trf($"第一步没有完成，取出本管理器安装的 Mod 时出错：{Translate(ex, Tr("取出 Mod")).Message}其他文件没有删，也没有让 Steam 验证游戏文件。"), ex);
        }

        if (op.Kept.Count == 0) ForgetDeployedBuild(op);

        // Looked at again: what our mods had covered is back in its place now. Only what the player has seen is deleted; whatever else came in stays and is told.
        RequireMigrated(engine, seen, plan.OurFiles > 0 ? Tr("只取出了本管理器安装的文件，其他的都没有删") : Tr("什么都没有删"), progress, ct);
        var again = FindExtraFiles(game, engine.ManagedTargets);
        var found = again.Files;
        // Taking ours out can take minutes, and all that time others can write here.
        var toDelete = new List<AgreedFile>();
        foreach (var file in found.Where(agreed.Contains))
            if (!WasReplaced(engine, file, out var now)) toDelete.Add(new AgreedFile(file, now?.Size, now?.Written, now?.Change));
        var extra = toDelete.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unseen = found.Where(f => !extra.Contains(f)).ToList();
        if (unseen.Count > 0)
            warnings.Add(Trf($"有 {unseen.Count} 个不属于原版的文件是刚刚出现或刚刚变过的，没有给你看过，所以没有删。想一起删掉，请再还原一次：") + "\n" + string.Join('\n', unseen.Take(20)));
        // They were in the list, and in the meantime their folder cannot be opened any more. Nobody could tell from the result that they are still there.
        var unreached = shown.Where(f => again.Unread.Any(u => u.Length == 0 || f.StartsWith(u + "/", StringComparison.OrdinalIgnoreCase)) && !extra.Contains(f)).ToList();
        if (unreached.Count > 0)
            warnings.Add(Trf($"有 {unreached.Count} 个列出来过的文件，所在的文件夹现在打不开，所以没有删：") + "\n" + string.Join('\n', unreached.Take(20)) + (unreached.Count > 20 ? "\n…" : string.Empty));
        DeletedFiles deleted;
        var done = op.Kept.Count > 0 ? Tr("本管理器安装的文件，能取出的已经从游戏里取出来了，Mod 库没有变") : plan.OurFiles > 0 ? Trf($"本管理器安装的 {plan.OurFiles} 个文件已经从游戏里取出来了，Mod 库没有变") : Tr("本管理器没有装在游戏里的文件");
        try
        {
            deleted = toDelete.Count == 0 ? new(0, []) : await engine.DeleteOthersAsync(toDelete, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            op.Notices.Add(Trf($"还原成原版已取消。{done}；不属于原版的文件可能已经删掉一部分，还没有让 Steam 验证游戏文件。需要时可以再做一次。"));
            throw;
        }
        catch (Exception ex)
        {
            throw new ManagerException(Trf($"还原成原版只完成了一部分。{done}。删除其他文件时出错：{Translate(ex, Tr("删除不属于原版的文件")).Message}还没有让 Steam 验证游戏文件，可以解决问题后再做一次。"), ex);
        }
        if (deleted.Left.Count > 0)
            warnings.Add(Trf($"有 {deleted.Left.Count} 个文件没有删掉，还在游戏里：") + "\n" + string.Join('\n', deleted.Left.Take(20)) + (deleted.Left.Count > 20 ? "\n…" : string.Empty));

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
        var stay = unseen.Count + unreached.Count + deleted.Left.Count;
        // With an old file still there the same mod would be in the game twice.
        if (store.Settings.RestoreAfterMigration && stay + op.Kept.Count == 0) SaveMigration(op, store.Settings with { RestoreAfterMigration = false, AsksForHandPlaced = false });
        Tick(op, op.Kept);
        RefreshSessionBaseline();
        return new FullResetResult(deleted.Count, started, warnings) { Left = stay };
    });

    public Task<CopiedFiles> CopyExtraFilesAsync(IReadOnlyList<string> files, IProgress<OperationProgress>? progress, CancellationToken ct) => Enqueue(Tr("复制要删掉的文件"), ct, async op =>
    {
        ArgumentNullException.ThrowIfNull(files);
        var engine = await RequireEngine(op, ct).ConfigureAwait(false);
        var left = new List<string>();
        var found = new List<(string Path, FileInfo File)>();
        // Each of them is copied or named. Under a file of ours it is the player's own that is wanted, the one that would be deleted.
        foreach (var file in files)
            if (!SafePath.TryNormalize(file.TrimEnd('/'), out var path, out var reason)) left.Add(Trf($"{file}：{reason}"));
            else if (file.EndsWith('/')) left.Add(Trf($"{path}：是一个链接，只会删掉链接，它指向的文件不动。"));
            else if (SourceOfExtra(engine, path) is not { } source || new FileInfo(source) is not { Exists: true } there) left.Add(Trf($"{path}：找不到它了，或者现在读不到。"));
            else if ((there.Attributes & FileAttributes.ReparsePoint) != 0) left.Add(Trf($"{path}：是一个链接，只会删掉链接，它指向的文件不动。"));
            else found.Add((path, there));
        var needed = found.Sum(f => f.File.Length);
        var folder = Path.Combine(locator.TempFolder, "Mirrorgun-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..12]);
        if (Directory.Exists(folder)) throw new ManagerException(Tr("临时文件夹里已经有同名的，没有复制。请再试一次。"));
        Directory.CreateDirectory(folder);
        var done = false;
        try
        {
            if (FreeSpace(folder) is { } free && free < needed)
                throw new ManagerException(Trf($"临时文件夹所在的硬盘空间不够：需要 {Gigabytes(needed)} GB，只剩 {Gigabytes(free)} GB，没有复制。可以先清理空间，或者自己把要留的复制到别的硬盘。"));
            var count = 0;
            foreach (var (index, (path, file)) in found.Index())
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new(Trf($"正在复制 {Path.GetFileName(path)}"), index, found.Count));
                var to = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    await CopyFile(file.FullName, to, ct).ConfigureAwait(false);
                    if (new FileInfo(to).Length != file.Length) throw new IOException(Tr("复制出来的大小不对。"));
                    File.SetLastWriteTimeUtc(to, file.LastWriteTimeUtc);
                    count++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    left.Add(ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33 ? Trf($"{path}：正被别的程序占用，没有复制。") : Trf($"{path}：{ex.Message}"));
                    // It was made just now, in a folder that is new.
                    try { File.Delete(to); } catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
                }
            }
            done = true;
            return new CopiedFiles(folder, count, left);
        }
        finally
        {
            // Half a copy would look like a whole one.
            if (!done) DeleteLeftovers(folder);
        }
    }, publish: false);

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
