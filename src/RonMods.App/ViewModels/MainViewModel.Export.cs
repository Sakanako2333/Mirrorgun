using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// One mod as a zip with what its own archive had. Nothing is asked: that is what the library has. Several go into a group file.
public sealed partial class MainViewModel
{
    public const string ZipExtension = ".zip";

    [RelayCommand(CanExecute = nameof(CanRenameSelected))]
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
        if (await _shell.PickZipDestinationAsync(plan.FileName) is not { } path) return;
        if (await RunBusyAsync(Trf($"正在导出 {mod.Name}"), Tr("没有导出成功"), cancellable: true, (progress, ct) => _manager.ExportWholeModAsync(mod.Id, path, progress, ct)))
            ResultText = plan.Whole is { Missing: > 0 } whole
                ? Trf($"已导出“{mod.Name}”：{path}\n原压缩包里有 {Texts.Count(whole.Missing)} 个文件不在 Mod 库里，所以 zip 里没有。")
                : Trf($"已导出“{mod.Name}”：{path}");
    });
}
