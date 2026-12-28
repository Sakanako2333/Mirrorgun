using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.ViewModels;

public sealed partial class MainViewModel
{
    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task MigrateVortexAsync() => ExclusiveAsync(async () =>
    {
        if (State is not { Game: { } game } state) return;
        VortexMigration.ScanResult scan = new([], []);
        if (!await RunBusyAsync(Tr("正在读取 Vortex 部署记录…"), Tr("没有读取成功"), true, async (_, ct) =>
            scan = await Task.Run(() => VortexMigration.Scan(game, state.Environment, ct), ct))) return;

        var packages = scan.Packages;
        var skipped = scan.Skipped.ToList();
        Task ShowSkippedAsync() => _shell.ShowErrorAsync(Trf($"有 {skipped.Count} 项未迁移"), string.Join("\n\n", skipped));
        if (packages.Count == 0)
        {
            if (skipped.Count > 0) await ShowSkippedAsync();
            else ResultText = Tr("没有找到 Vortex 已部署的 mod。请先在 Vortex 中部署，再回来刷新。");
            return;
        }

        var size = Texts.Size(packages.Sum(p => p.Files.Sum(f => f.Size)));
        var preview = string.Join('\n', packages.Take(10).Select(p => p.Source)) + (packages.Count > 10 ? "\n…" : "");
        var message = Trf($"找到 {packages.Count} 个来源，共 {size}。只复制已部署的文件，不会更改 Vortex 或游戏目录。新导入的 mod 保持停用。\n\n{preview}\n\n迁移后请先核对文件，再在 Vortex 中清除部署（Purge），然后回来刷新并启用。");
        if (skipped.Count > 0) message += Trf($"\n另有 {skipped.Count} 个来源的文件缺失、无法读取或已被修改，将跳过这些来源。");
        if (!await _shell.ConfirmAsync(Tr("从 Vortex 迁移"), message, Tr("复制到 mod 库"), destructive: false)) return;

        var imported = new List<Guid>();
        await RunBusyAsync(Tr("正在复制…"), Tr("没有导入成功"), true, async (progress, ct) =>
        {
            for (var i = 0; i < packages.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var package = packages[i];
                var name = package.Source;
                ReportBusy(Trf($"正在复制 {name}"), i, packages.Count);
                var temp = Directory.CreateTempSubdirectory("Mirrorgun-");
                try
                {
                    var folder = await Task.Run(() => VortexMigration.CopyAsync(package, temp.FullName, ct), ct);
                    await using var session = await _manager.BeginImportAsync([folder], ct);
                    var analysis = session.Analysis;
                    if ((session.ExistingMod != null && session.Relation == ExistingRelation.SameMod)
                        || (analysis.IsLoaderOnly && session.CurrentLoader != null)
                        || (analysis.IsBankLoaderOnly && session.CurrentBankLoader != null)
                        || (analysis.IsReShadeOnly && session.CurrentReShade != null))
                    {
                        skipped.Add(Trf($"{name}：库中已有相似的 mod，请单独导入以更新。"));
                        continue;
                    }
                    var simple = NeedsNoLook(session) && analysis.Loader == null
                        && !analysis.Issues.Any(i => i.Code == IssueCode.ContainsCode);
                    var decision = simple ? new ImportDecision(ImportChoices.Defaults(analysis), null)
                        : await _shell.ShowImportAsync(session);
                    if (decision == null || decision.ReplaceModId != null)
                    {
                        skipped.Add(Trf($"{name}：已跳过，迁移不会替换库中的 mod。"));
                        continue;
                    }
                    var choices = decision.Choices with { ImportDisabled = true };
                    var mod = await _manager.CommitImportAsync(session, choices, replaceModId: null, progress, ct);
                    imported.Add(mod.Id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    skipped.Add(Trf($"{name}：{Describe(ex)}"));
                }
                finally { temp.Delete(true); }
            }
        });

        if (imported.Count > 0)
        {
            ShowAll();
            SelectMods(imported);
            ResultText = Append(ResultText, Trf($"已导入 {imported.Count} 项。请先核对文件，在 Vortex 中清除部署（Purge）后再启用。"));
        }
        if (skipped.Count > 0)
            await ShowSkippedAsync();
    });
}
