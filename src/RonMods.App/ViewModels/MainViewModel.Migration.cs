using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.ViewModels;

/// <summary>
/// Mods that Vortex or the player has put into the game come into the library, and then the game is restored. In this order: the downloads of Vortex,
/// the purge in Vortex, what is left in the game by hand, the restore. Only at the beginning, see <see cref="ManagerState.CanMigrate"/>.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>See <see cref="IAppPaths.VortexFolders"/>.</summary>
    internal IReadOnlyList<string> VortexFolders { get; init; } = [];
    /// <summary>See <see cref="IAppPaths.OnlyInside"/>.</summary>
    internal string? VortexOnlyInside { get; init; }

    /// <summary>Both ways are offered in the menu.</summary>
    [ObservableProperty] private bool _canMigrate;
    /// <summary>Mods were brought over, and the game is not restored yet.</summary>
    [ObservableProperty] private bool _migrationWaits;
    /// <summary>What "continue" does. After an import of their own nothing can be taken over any more.</summary>
    [ObservableProperty] private string _migrationText = string.Empty;
    // On the page without mods, for those who have something to bring over.
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(OffersMigration))] private bool _offersVortex;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(OffersMigration))] private bool _offersTakeOver;
    public bool OffersMigration => OffersVortex || OffersTakeOver;
    /// <summary>
    /// The mods of Vortex are in the library, and others lie in the game that somebody put there by hand. The restore deletes them, so a page lies
    /// over the window until the player has taken them over or said that they are not needed.
    /// </summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsLocked))] private bool _asksForHandPlaced;
    [ObservableProperty] private string _handPlacedText = string.Empty;

    private void SyncMigration(ManagerState state)
    {
        CanMigrate = HasGame && state.CanMigrate;
        HandPlacedText = Trf($"从 Vortex 选的 Mod 已经存进 Mod 库。游戏里还有 {state.HandPlaced} 个不是 Mirrorgun 装的 pak 或脚本。");
        AsksForHandPlaced = CanMigrate && !IsVortexLocked && state.Settings.AsksForHandPlaced && state.HandPlaced > 0;
        MigrationWaits = HasGame && state.Settings.RestoreAfterMigration && !IsVortexLocked;
        MigrationText = CanMigrate ? Tr("接下来接管手动放的 Mod（有的话），再把游戏还原成原版。做完以后，再排好顺序、启用、应用。")
            : Tr("你自己导入过 Mod，所以不能再接管手动放的 Mod 了。接下来把游戏还原成原版，手动放的也会删掉，删之前会全部列出来。想留着的，请先把它们的 pak 或压缩包拖进来导入。");
        OffersVortex = CanMigrate && state.Mods.Count == 0 && VortexFolders.Any(VortexFolder.MayHaveDownloads);
        OffersTakeOver = CanMigrate && !IsVortexLocked && state.HandPlaced > 0 && state.Mods.Count == 0;
    }

    private bool MayMigrate() => CanEdit && CanMigrate;
    private bool MayTakeOver() => MayMigrate() && !IsVortexLocked;
    private bool MayGoOn() => CanEdit && MigrationWaits;
    private bool MayDecline() => MayTakeOver() && AsksForHandPlaced;

    /// <summary>The archives Vortex has downloaded are imported like any others. Nothing of Vortex is changed; the player purges it.</summary>
    [RelayCommand(CanExecute = nameof(MayMigrate))]
    private Task MigrateVortexAsync() => ExclusiveAsync(async () =>
    {
        if (State is not { Game: not null } state) return;
        VortexDownloads Look(string? folder, CancellationToken ct) => VortexFolder.Look(VortexFolders, folder, VortexRecords.In(state.Environment), ct, VortexOnlyInside);
        VortexDownloads? found = null;
        if (!await RunBusyAsync(Tr("正在查找 Vortex 的压缩包…"), Tr("没有读取成功"), true, async (_, ct) => found = await ReadInBackgroundAsync(() => Look(null, ct), ct)) || found is null) return;
        if (await _shell.ShowVortexAsync(found, folder => Task.Run(() => Look(folder, CancellationToken.None))) is not { Count: > 0 } archives) return;
        if (await BringOverAsync([.. archives.Select(a => new ImportJob(Texts.FileName(a), ct => _manager.BeginImportAsNewAsync(a, ct)) { IsMigration = true })],
            Tr("它们的压缩包还在 Vortex 的下载文件夹里，没有动。")) is not { HasSomething: true }) return;
        if (IsVortexLocked) ResultText = Append(ResultText, Tr("现在请在 Vortex 里清除部署（Purge），再回到这里继续。"));
        else await GoOnAsync();
    });

    /// <summary>Paks and scripts that were put into the game by hand become mods of the library.</summary>
    [RelayCommand(CanExecute = nameof(MayTakeOver))]
    private Task TakeOverAsync() => ExclusiveAsync(async () =>
    {
        if (await TakeOverCoreAsync(isStep: false)) await RestoreAsync();
    });

    [RelayCommand(CanExecute = nameof(MayGoOn))]
    private Task ContinueMigrationAsync() => ExclusiveAsync(GoOnAsync);

    /// <summary>They stay in the game until the restore, which names every one of them before it deletes them.</summary>
    [RelayCommand(CanExecute = nameof(MayDecline))]
    private Task DeclineHandPlacedAsync() => ExclusiveAsync(async () =>
    {
        if (await SettleHandPlacedAsync()) await RestoreAsync();
    });

    /// <summary>From here on the window is open again, whatever becomes of the restore.</summary>
    private async Task<bool> SettleHandPlacedAsync() => State?.Settings.AsksForHandPlaced != true
        || await GuardAsync(Tr("没有保存成功"), () => _manager.UpdateSettingsAsync(s => s with { AsksForHandPlaced = false }));

    private async Task GoOnAsync()
    {
        if (!CanMigrate || await TakeOverCoreAsync(isStep: true)) await RestoreAsync();
    }

    /// <summary>All of it, or nothing: when the player stops it, what has come in already goes again. What fails can be tried again or left out.</summary>
    /// <param name="aboutFailures">What becomes of those that are left out.</param>
    /// <returns>Null when it was stopped.</returns>
    private async Task<ImportRun?> BringOverAsync(IReadOnlyList<ImportJob> jobs, string aboutFailures)
    {
        var all = new ImportRun(State!.Mods.Select(m => m.Mod.Id).ToHashSet());
        while (jobs.Count > 0)
        {
            var run = new ImportRun(all.Before);
            var finished = await RunBusyAsync(Tr("正在读取…"), Tr("没有导入成功"), true, (progress, ct) => ImportEachAsync(jobs, run, progress, ct));
            all.Imported.AddRange(run.Imported);
            all.Tools.AddRange(run.Tools);
            all.Bundled.AddRange(run.Bundled);
            all.There.AddRange(run.There);
            all.Broken.AddRange(run.Broken);
            if (!finished) return await UndoAsync(all);
            if (run.Failures.Count == 0) break;
            var again = await _shell.ChooseAsync(Trf($"有 {run.Failures.Count} 个没有存进 Mod 库"), aboutFailures + "\n\n" + string.Join("\n\n", run.Failures.Select(f => f.Text)), Tr("再试一次"), Tr("不要它们，继续"));
            if (again is null) return await UndoAsync(all);
            jobs = again == true ? [.. run.Failures.Select(f => f.Job)] : [];
        }
        if (all.There.Count > 0) await _shell.ShowErrorAsync(Trf($"有 {all.There.Count} 个没有导入"), string.Join("\n\n", all.There));
        if (all.Broken.Count > 0) await _shell.ShowErrorAsync(Trf($"有 {all.Broken.Count} 个没有完整导入"), string.Join("\n\n", all.Broken));
        if (all.Imported.Count > 0)
        {
            ShowAll();
            SelectMods([.. all.Imported.Select(m => m.Id)]);
            ResultText = Trf($"已导入 {all.Imported.Count} 个 Mod，现在是停用的。");
        }
        foreach (var tool in all.Tools) ResultText = Append(ResultText, DescribeTool(tool));
        return all;
    }

    private async Task<ImportRun?> UndoAsync(ImportRun run)
    {
        if (run.Imported.Count + run.Tools.Count == 0) return null;
        IReadOnlyList<string> stay = [];
        if (!await GuardAsync(Tr("没有全部撤回"), async () => stay = await _manager.UndoMigrationAsync(run.Imported, [.. run.Tools, .. run.Bundled]))) return null;
        ResultText = stay.Count == 0 ? Tr("已取消，这次导入的都已经撤回，游戏里的文件没有动。")
            : Trf($"已取消，游戏里的文件没有动。有 {stay.Count} 个没能撤回（刚刚被改过，或者正被别的程序使用），还留在 Mod 库里：{string.Join(Tr("、"), stay)}。");
        return null;
    }

    /// <param name="isStep">On the way to the restore: with nothing there, or nothing ticked, it goes on.</param>
    /// <returns>True when the game may be restored now.</returns>
    private async Task<bool> TakeOverCoreAsync(bool isStep)
    {
        TakeOverPlan? plan = null;
        if (!await RunBusyAsync(Tr("正在查找手动放的 Mod…"), Tr("没有读取成功"), true, async (progress, ct) => plan = await _manager.PlanTakeOverAsync(progress, ct)) || plan is null) return false;
        if (plan.Unread.Count > 0 && plan.Mods.Count == 0)
            await _shell.ShowErrorAsync(Tr("有的文件夹没有检查到"), Tr("这些打不开、太深，或者是指向别处的链接，里面的 Mod 没有列出来：") + "\n\n" + string.Join('\n', plan.Unread.Select(p => p.Replace('/', '\\'))));
        if (plan.Mods.All(m => m.SameAs is not null))
        {
            if (!isStep && plan.Mods.Count == 0) ResultText = Tr("没有找到手动放进游戏的 pak 或脚本。");
            return (isStep || plan.Mods.Count > 0) && await SettleHandPlacedAsync();
        }
        if (await _shell.ShowTakeOverAsync(plan) is not { } mods) return false;
        // What does not come in would be gone after the restore, and there is no other copy.
        return (mods.Count == 0 || await BringOverAsync([.. mods.Select(m => new ImportJob(m.Name, ct => _manager.BeginTakeOverAsync(m, ct)) { IsMigration = true, Placed = m })],
            Tr("它们还在游戏里。接下来会把游戏还原成原版，到时候它们会被删掉，找不回来：")) is not null) && await SettleHandPlacedAsync();
    }

    private async Task RestoreAsync()
    {
        var result = await _shell.ShowFullResetAsync();
        SyncFromManager();
        ResultText = result is null && !MigrationWaits ? Tr("游戏还没有还原。以后想还原，可以在设置里点“还原成原版”。")
            : result is null ? Tr("游戏还没有还原。可以随时点“继续迁移”。")
            : MigrationWaits ? Tr("有文件没有删掉，游戏还不是原版。解决以后请点“继续迁移”再还原一次。")
            : result.Left > 0 ? Tr("有文件没有删掉，游戏还不是原版。解决以后，请在设置里再点一次“还原成原版”。")
            : !result.SteamStarted ? Tr("多余的文件都删掉了，但没能让 Steam 开始验证。请在 Steam 里右键游戏，选“属性”→“已安装文件”，点“验证游戏文件的完整性”。验证完，再排好顺序、启用需要的 Mod，然后点“应用”。")
            : Tr("迁移完成。等 Steam 验证完，再排好顺序、启用需要的 Mod，然后点“应用”。");
    }

    /// <summary>Applying now would put the mods into the game a second time, beside the old files.</summary>
    /// <returns>True when the player wants to restore the game first.</returns>
    private async Task<bool> GoesOnWithMigrationAsync()
    {
        if (!MigrationWaits || State is not { Preview.NeedsApply: true }) return false;
        var restore = await _shell.ChooseAsync(Tr("迁移还没有做完"), Tr("游戏还没有还原成原版，原来的 Mod 文件可能还在里面。现在应用的话，同一个 Mod 会有两份。"), Tr("先继续迁移"), Tr("仍然应用"));
        if (restore == true) await GoOnAsync();
        return restore != false;
    }
}
