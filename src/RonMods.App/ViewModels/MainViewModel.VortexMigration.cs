using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>See <see cref="IAppPaths.VortexFolders"/>.</summary>
    internal IReadOnlyList<string> VortexFolders { get; init; } = [];
    /// <summary>See <see cref="IAppPaths.OnlyInside"/>.</summary>
    internal string? VortexOnlyInside { get; init; }

    /// <summary>
    /// The archives Vortex has downloaded are imported like archives the player drops into the window. Nothing of Vortex is changed, and what it has
    /// in the game stays there until the player purges it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task MigrateVortexAsync() => ExclusiveAsync(async () =>
    {
        if (State is not { Game: not null } state) return;
        VortexDownloads Look(string? folder, CancellationToken ct) => VortexFolder.Look(VortexFolders, folder, VortexRecords.In(state.Environment), state.Mods.Select(m => m.Mod), ct, VortexOnlyInside);
        VortexDownloads? found = null;
        if (!await RunBusyAsync(Tr("正在查找 Vortex 的压缩包…"), Tr("没有读取成功"), true, async (_, ct) => found = await ReadInBackgroundAsync(() => Look(null, ct), ct)) || found is null) return;
        if (await _shell.ShowVortexAsync(found, folder => Task.Run(() => Look(folder, CancellationToken.None))) is not { Count: > 0 } archives) return;

        // What is there already is told as well, but nothing is wrong with it.
        var (there, skipped, broken) = (new List<string>(), new List<string>(), new List<string>());
        var left = archives.Count;
        var imported = new List<Guid>();
        var tools = new List<ModPackage>();
        var isDone = await RunBusyAsync(Tr("正在读取…"), Tr("没有导入成功"), true, async (progress, ct) =>
        {
            for (var i = 0; i < archives.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                left = archives.Count - i;
                var name = Texts.FileName(archives[i]);
                var position = archives.Count > 1 ? Trf($"（{i + 1}/{archives.Count}）") : string.Empty;
                ReportBusy(Trf($"正在读取 {name}{position}"), 0, 0);
                try
                {
                    await using var session = await _manager.BeginImportAsNewAsync(archives[i], ct);
                    var analysis = session.Analysis;
                    if ((analysis.IsLoaderOnly && session.CurrentLoader != null)
                        || (analysis.IsBankLoaderOnly && session.CurrentBankLoader != null)
                        || (analysis.IsReShadeOnly && session.CurrentReShade != null))
                    {
                        there.Add(Trf($"{name}：Mod 库里已经有 {ToolIn(analysis)}，没有替换。要换成这一份，请单独导入。"));
                        continue;
                    }
                    // Only the same content makes it the same mod. Names that differ in a number may be two weapons as well as two versions.
                    if (session.SameContent is { } same)
                    {
                        there.Add(Trf($"{name}：和 Mod 库里的“{same.Name}”内容完全相同，没有重复导入。"));
                        continue;
                    }
                    var isPlain = NeedsNoLook(session) && analysis.Loader is null && analysis.Issues.All(i => i.Code != IssueCode.ContainsCode);
                    var decision = isPlain ? new ImportDecision(ImportChoices.Defaults(analysis), null) : await _shell.ShowImportAsync(session);
                    if (decision == null)
                    {
                        skipped.Add(Trf($"{name}：你关掉了导入窗口，没有导入。"));
                        continue;
                    }
                    ReportBusy(Trf($"正在导入 {ToolIn(analysis) ?? decision.Choices.Name}{position}"), 0, 0);
                    var mod = await _manager.CommitImportAsync(session, decision.Choices with { ImportDisabled = true }, replaceModId: null, progress, ct);
                    if (ToolIn(analysis) is null) imported.Add(mod.Id);
                    else tools.Add(mod);
                    if (!session.KeptEverything || analysis.Issues.Any(i => i.Code == IssueCode.UnsafePathRejected)) broken.Add(Trf($"{name}：里面有文件坏了或者名字不能用，没有全部存进来。选中这个 Mod 能看到是哪些。"));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    skipped.Add(Trf($"{name}：{Describe(ex)}"));
                }
            }
        });

        if (imported.Count > 0)
        {
            ShowAll();
            SelectMods(imported);
            ResultText = Append(ResultText, Trf($"已导入 {imported.Count} 个 Mod，现在是停用的。"));
            // Whoever purges now should have everything. The archives stay in any case.
            if (!isDone || skipped.Count + broken.Count > 0) ResultText = Append(ResultText, isDone ? Tr("有的没有导入，或者不完整，请先看一下是哪些。") : Trf($"还有 {left} 个没有处理，可以再迁移一次。"));
            else ResultText = Append(ResultText, IsVortexLocked ? Tr("请在 Vortex 里清除部署（Purge），回到这里排好顺序、启用，再点“应用”。") : Tr("请排好顺序、启用，再点“应用”。"));
        }
        foreach (var tool in tools) ResultText = Append(ResultText, DescribeTool(tool));
        if (skipped.Count + there.Count > 0) await _shell.ShowErrorAsync(Trf($"有 {skipped.Count + there.Count} 个没有导入"), string.Join("\n\n", skipped.Concat(there)));
        if (broken.Count > 0) await _shell.ShowErrorAsync(Trf($"有 {broken.Count} 个没有完整导入"), string.Join("\n\n", broken));
    });
}
