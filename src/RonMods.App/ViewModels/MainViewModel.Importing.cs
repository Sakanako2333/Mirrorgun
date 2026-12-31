using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.ViewModels;

// What is imported can be archives and files the player picks, the downloads of Vortex, or what lies in the game. All go the same way: read it, ask
// what has to be asked, store it, tell what came of it.
public sealed partial class MainViewModel
{
    private sealed record ImportJob(string Name, Func<CancellationToken, Task<IImportSession>> BeginAsync)
    {
        /// <summary>The one file it is; that can be a group file.</summary>
        public string? Pack { get; init; }
        /// <summary>The player has just said what these are. A window for each of thirty would only be clicked away.</summary>
        public bool IsQuiet { get; init; }
        /// <summary>From Vortex or from the game folder, see <see cref="ManagerState.CanMigrate"/>.</summary>
        public bool IsMigration { get; init; }
        /// <summary>From the game folder: it works there, so there is nothing to ask.</summary>
        public TakeOverMod? Placed { get; init; }
    }

    private sealed class ImportRun(IReadOnlySet<Guid> before)
    {
        public List<ModPackage> Imported { get; } = [];
        public List<ModPackage> Tools { get; } = [];
        /// <summary>UE4SS that came in with a mod. Nobody is told about it, but it goes again with the mod.</summary>
        public List<ModPackage> Bundled { get; } = [];
        public List<PackImportResult> Packs { get; } = [];
        public List<(ImportJob Job, string Text)> Failures { get; } = [];
        /// <summary>Of a migration: what the library has already.</summary>
        public List<string> There { get; } = [];
        /// <summary>Of a migration: imported, but not all of it.</summary>
        public List<string> Broken { get; } = [];
        public HashSet<Guid> ToEnable { get; } = [];
        public bool KeptEverything { get; set; } = true;
        public IReadOnlySet<Guid> Before => before;
        public bool HasSomething => Imported.Count + Tools.Count + There.Count > 0;
    }

    /// <summary>One after another. One that cannot be read does not stop the ones after it.</summary>
    private async Task ImportEachAsync(IReadOnlyList<ImportJob> jobs, ImportRun run, IProgress<OperationProgress> progress, CancellationToken ct)
    {
        foreach (var (index, job) in jobs.Index())
        {
            ct.ThrowIfCancellationRequested();
            var position = jobs.Count > 1 ? Trf($"（{index + 1}/{jobs.Count}）") : string.Empty;
            ReportBusy(Trf($"正在读取 {job.Name}{position}"), 0, 0);
            IImportSession? session = null;
            try
            {
                if (job.Pack is { } file && !job.IsMigration && await ReadInBackgroundAsync(() => _manager.IsPack(file), ct))
                {
                    if (await ImportPackAsync(file, position, progress, ct) is { } pack) run.Packs.Add(pack);
                    continue;
                }
                session = await job.BeginAsync(ct);
                if (job.IsMigration && WhatIsThere(job, session) is { } there)
                {
                    run.There.Add(there);
                    continue;
                }
                if (await DecideAsync(job, session, ct) is not { } decision)
                {
                    if (job.IsMigration) run.Failures.Add((job, Trf($"{job.Name}：你关掉了导入窗口，没有导入。")));
                    continue;
                }
                ReportBusy(Trf($"正在导入 {ToolIn(session.Analysis) ?? decision.Choices.Name}{position}"), 0, 0);
                var result = await _manager.CommitImportAsync(session, decision.Choices, decision.ReplaceModId, progress, ct);
                var rejected = session.Analysis.Issues.Any(i => i.Code == IssueCode.UnsafePathRejected);
                // The tools are no mods: there is no row to show for them.
                if (result.Id == IModStore.LoaderId || result.Id == IModStore.BankLoaderId || result.Id == IModStore.ReShadeId) run.Tools.Add(result);
                else
                {
                    run.Imported.Add(result);
                    if (!run.Before.Contains(result.Id) && !decision.Choices.ImportDisabled && State?.Settings.EnableAfterImport != false) run.ToEnable.Add(result.Id);
                }
                if (session.KeptLoader is { } loader) run.Bundled.Add(loader);
                run.KeptEverything &= session.KeptEverything && !rejected;
                if (job.IsMigration && (!session.KeptEverything || rejected)) run.Broken.Add(Trf($"{job.Name}：里面有文件坏了或者名字不能用，没有全部存进来。选中这个 Mod 能看到是哪些。"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                run.Failures.Add((job, Trf($"{job.Name}：{Describe(ex)}")));
            }
            finally
            {
                if (session is not null) await session.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Only the same content makes it the same mod. Names that differ in a number may be two weapons as well as two versions. A tool is never replaced
    /// by the one another manager has used.
    /// </summary>
    private static string? WhatIsThere(ImportJob job, IImportSession session)
    {
        var analysis = session.Analysis;
        if ((analysis.IsLoaderOnly && session.CurrentLoader is not null) || (analysis.IsBankLoaderOnly && session.CurrentBankLoader is not null) || (analysis.IsReShadeOnly && session.CurrentReShade is not null))
            return Trf($"{job.Name}：Mod 库里已经有 {ToolIn(analysis)}，没有替换。要换成这一份，请单独导入。");
        return session.SameContent is { } same ? Trf($"{job.Name}：和 Mod 库里的“{same.Name}”内容完全相同，没有重复导入。") : null;
    }

    /// <returns>Null when the player closed the window.</returns>
    private async Task<ImportDecision?> DecideAsync(ImportJob job, IImportSession session, CancellationToken ct)
    {
        if (job.IsMigration)
        {
            var analysis = session.Analysis;
            var isPlain = NeedsNoLook(session) && analysis.Loader is null && analysis.Issues.All(i => i.Code != IssueCode.ContainsCode);
            var chosen = job.Placed is { } placed ? new ImportDecision(ImportChoices.Defaults(analysis) with { Name = placed.Name, UseBundledLoader = false }, null)
                : isPlain ? new ImportDecision(ImportChoices.Defaults(analysis), null) : await _shell.ShowImportAsync(session);
            return chosen is null ? null : new ImportDecision(chosen.Choices with { IsMigration = true, ImportDisabled = true }, null);
        }
        ImportDecision? decision;
        Guid? seen;
        do
        {
            var quiet = job.IsQuiet && NeedsNoLook(session);
            decision = quiet ? new ImportDecision(ImportChoices.Defaults(session.Analysis), null) : await _shell.ShowImportAsync(session);
            // The window asks again by itself when another mod was recognised while it was open.
            seen = quiet ? null : session.ExistingMod?.Id;
        }
        // Of a big archive it may only turn out now that it is in the library. Whether to update is never settled without the player.
        while (decision is not null && ToolIn(session.Analysis) is null && await session.FindExistingAsync(ct) is { } found && found.Id != seen);
        return decision is null ? null : await AgreeToUpdateAsync(decision, ct);
    }
}
