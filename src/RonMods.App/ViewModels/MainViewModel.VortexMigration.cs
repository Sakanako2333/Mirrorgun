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
        var found = new VortexMigration.Found([], [], []);
        if (!await RunBusyAsync(Tr("正在读取 Vortex 部署记录…"), Tr("没有读取成功"), true, async (_, ct) =>
            found = await Task.Run(() => VortexMigration.Scan(game, state.Environment, ct), ct))) return;

        var packages = found.Packages;
        var skipped = found.Unusable.Select(u => Trf($"{u.Source}：{u.Reason}")).ToList();
        var leftOut = found.LeftOut.Select(l => Trf($"{l.Source}：存档位置里只搬 pak，这些文件没有搬过来：{string.Join(Tr("、"), l.Files.Select(f => f.Replace('/', '\\')))}。")).ToList();
        if (packages.Count == 0)
        {
            skipped.AddRange(leftOut);
            if (skipped.Count > 0)
            {
                await ShowNotMigratedAsync(skipped);
                return;
            }
            ResultText = Tr("没有找到 Vortex 已部署的 Mod。请先在 Vortex 中部署，再回来刷新。");
            return;
        }

        var size = Texts.Size(packages.Sum(p => p.Files.Sum(f => f.Size)));
        var preview = string.Join('\n', packages.Take(10).Select(p => p.Source)) + (packages.Count > 10 ? "\n…" : "");
        if (skipped.Count > 0) preview += "\n\n" + Trf($"另有 {skipped.Count} 个来源的文件不完整或被改过，会跳过，最后列出原因。");
        var message = Trf($"找到 {packages.Count} 个来源，共 {size}。只复制已部署的文件，不会更改 Vortex 或游戏目录。新导入的 Mod 保持停用。\n\n{preview}\n\n迁移后请先核对文件，再在 Vortex 中清除部署（Purge），然后回来刷新并启用。");
        if (!await _shell.ConfirmAsync(Tr("从 Vortex 迁移"), message, Tr("复制到 Mod 库"), destructive: false)) return;

        skipped.AddRange(leftOut);
        var imported = new List<Guid>();
        var handled = 0;
        await RunBusyAsync(Tr("正在复制…"), Tr("没有导入成功"), true, async (progress, ct) =>
        {
            foreach (var package in packages)
            {
                ct.ThrowIfCancellationRequested();
                var name = package.Source;
                ReportBusy(Trf($"正在复制 {name}"), handled++, packages.Count);
                var temp = Directory.CreateTempSubdirectory("Mirrorgun-");
                try
                {
                    var folder = await Task.Run(() => VortexMigration.CopyAsync(package, temp.FullName, ct), ct);
                    await using var session = await _manager.BeginImportAsNewAsync(folder, ct);
                    var analysis = session.Analysis;
                    if ((analysis.IsLoaderOnly && session.CurrentLoader != null)
                        || (analysis.IsBankLoaderOnly && session.CurrentBankLoader != null)
                        || (analysis.IsReShadeOnly && session.CurrentReShade != null))
                    {
                        skipped.Add(Trf($"{name}：Mod 库里已经有 {ToolIn(analysis)}，没有替换。要换成这一份，请单独导入。"));
                        continue;
                    }
                    // Only the same content makes it the same mod. Names that differ in a number may be two weapons as well as two versions.
                    if (session.SameContent is { } same)
                    {
                        skipped.Add(Trf($"{name}：和 Mod 库里的“{same.Name}”内容完全相同，没有重复导入。"));
                        continue;
                    }
                    var simple = NeedsNoLook(session) && analysis.Loader == null
                        && !analysis.Issues.Any(i => i.Code == IssueCode.ContainsCode);
                    var decision = simple ? new ImportDecision(ImportChoices.Defaults(analysis), null)
                        : await _shell.ShowImportAsync(session);
                    if (decision == null)
                    {
                        skipped.Add(Trf($"{name}：你关掉了导入窗口，没有导入。"));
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
                finally
                {
                    // Only a copy: a file that a virus scanner still holds must not stop the mods after it.
                    try { temp.Delete(true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        });

        if (imported.Count > 0)
        {
            ShowAll();
            SelectMods(imported);
            ResultText = Append(ResultText, Trf($"已导入 {imported.Count} 项。请先核对文件，在 Vortex 中清除部署（Purge）后再启用。"));
        }
        if (skipped.Count > 0) await ShowNotMigratedAsync(skipped);
    });

    private Task ShowNotMigratedAsync(List<string> skipped) => _shell.ShowErrorAsync(Trf($"有 {skipped.Count} 项未迁移"), string.Join("\n\n", skipped));
}
