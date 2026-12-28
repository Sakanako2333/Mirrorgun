using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// One mod as an ordinary zip, for people without this program. Several go into a group file.
public sealed partial class MainViewModel
{
    public const string ZipExtension = ".zip";

    private bool CanExportMod() => CanEdit && CanRenameSelected();

    [RelayCommand(CanExecute = nameof(CanExportMod))]
    private Task ExportSelectedAsync() => ExclusiveAsync(async () =>
    {
        if (_selectedRows is not [var row]) return;
        var mod = row.Row.Mod;
        ModExportPlan plan;
        try { plan = await ReadInBackgroundAsync(() => _manager.PlanModExport(mod.Id), CancellationToken.None); }
        catch (ManagerException ex)
        {
            await _shell.ShowErrorAsync(Tr("不能导出"), ex.Message);
            return;
        }
        if (await _shell.ShowModExportAsync(mod, plan) is not { } decision) return;
        if (await _shell.PickZipDestinationAsync(plan.FileName) is not { } path) return;
        if (await RunBusyAsync(Trf($"正在导出 {mod.Name}"), Tr("没有导出成功"), cancellable: true, (progress, ct) => _manager.ExportModAsync(mod.Id, decision.Language, path, progress, ct)))
            ResultText = Trf($"已导出“{mod.Name}”：{path}");
    });
}
