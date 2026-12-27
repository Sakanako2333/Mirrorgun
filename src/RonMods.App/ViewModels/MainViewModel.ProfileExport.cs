using CommunityToolkit.Mvvm.Input;

namespace RonMods.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool CanExportProfile() => CanEdit && _allRows.Any(r => r.IsEnabled);

    /// <summary>What is switched on in this profile, as a file for a friend: the quickest way to hand on a whole set-up.</summary>
    [RelayCommand(CanExecute = nameof(CanExportProfile))]
    private Task ExportProfileAsync() => ExclusiveAsync(async () =>
    {
        if (State is not { } state) return;
        var profile = state.ActiveProfile;
        var mods = state.Mods.Where(r => r.Enabled).Select(r => r.Mod).ToList();
        if (mods.Count == 0) return;
        var message = Trf($"把方案“{profile.Name}”里启用的 {Texts.Count(mods.Count)} 个 mod（共 {Texts.Size(mods.Sum(m => m.TotalSize))}）按现在的顺序存成一个文件，只有本管理器能导入。没启用的不会带上。\n" +
            $"对方导入后会得到一个同名的分组。文件里有 mod 本身和你写的备注。发给别人之前，请先确认 mod 作者允许转发。");
        var scripts = mods.Count(m => m.HasCode);
        if (scripts > 0) message += Trf($"\n其中 {Texts.Count(scripts)} 个含脚本。不会带上 UE4SS 和你改过的脚本设置，对方要自己准备 UE4SS。");
        if (!await _shell.ConfirmAsync(Tr("导出方案"), message, Tr("选择保存位置…"), destructive: false)) return;
        var path = await _shell.PickPackDestinationAsync(PackFileName(profile.Name));
        if (path is null) return;
        IReadOnlyList<string> leftOut = [];
        if (!await RunBusyAsync(Trf($"正在导出 {profile.Name}"), Tr("没有导出成功"), cancellable: true, async (progress, ct) => leftOut = await _manager.ExportProfileAsync(profile.Id, path, progress, ct))) return;
        ResultText = Trf($"已导出方案“{profile.Name}”：{path}");
        if (leftOut.Count > 0)
            await _shell.ShowErrorAsync(Tr("有 mod 没有带上"), Trf($"方案已经导出，但这些 mod 的文件不完整，没有放进去：{string.Join(Tr("、"), leftOut.Select(n => $"“{n}”"))}。重新导入它们之后，可以再导出一次。"));
    });
}
