using CommunityToolkit.Mvvm.Input;

namespace RonMods.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>Notes are the player's own words, so they only go along when that is ticked here.</summary>
    /// <returns>Null = cancelled, otherwise whether the file gets the notes.</returns>
    private Task<bool?> ConfirmExportAsync(string title, string message) => _shell.ConfirmWithOptionAsync(title, message, Tr("选择保存位置…"), destructive: false,
        Tr("带上备注"), Tr("你给这些 Mod 写的备注，拿到文件的人能看到。不勾的话，文件里没有备注。"));

    private bool CanExportProfile() => CanEdit && _allRows.Any(r => r.IsEnabled);

    /// <summary>What is switched on in this profile, as a file for a friend: the quickest way to hand on a whole set-up.</summary>
    [RelayCommand(CanExecute = nameof(CanExportProfile))]
    private Task ExportProfileAsync() => ExclusiveAsync(async () =>
    {
        if (State is not { } state) return;
        var profile = state.ActiveProfile;
        var mods = state.Mods.Where(r => r.Enabled).Select(r => r.Mod).ToList();
        if (mods.Count == 0) return;
        var message = Trf($"把方案“{profile.Name}”里启用的 {Texts.Count(mods.Count)} 个 Mod（共 {Texts.Size(mods.Sum(m => m.TotalSize))}）按现在的顺序存成一个文件，只有本管理器能导入。没启用的不会带上。\n" +
            $"对方导入后会得到一个同名的分组。发给别人之前，请先确认 Mod 作者允许转发。");
        var scripts = mods.Count(m => m.Ue4ss is { Folders.Count: > 0 });
        if (scripts > 0) message += Trf($"\n其中 {Texts.Count(scripts)} 个含脚本。不会带上 UE4SS 和你改过的脚本设置，对方要自己准备 UE4SS。");
        var dlls = mods.Count(m => m.HasGameDll);
        if (dlls > 0) message += Trf($"\n其中 {Texts.Count(dlls)} 个带有放在游戏程序旁边的 dll。对方要用 Mirrorgun 1.3.5 或更新的版本才能导入。");
        if (await ConfirmExportAsync(Tr("导出方案"), message) is not { } withNotes) return;
        var path = await _shell.PickPackDestinationAsync(PackFileName(profile.Name));
        if (path is null) return;
        IReadOnlyList<string> leftOut = [];
        if (!await RunBusyAsync(Trf($"正在导出 {profile.Name}"), Tr("没有导出成功"), cancellable: true, async (progress, ct) => leftOut = await _manager.ExportProfileAsync(profile.Id, path, progress, ct, withNotes))) return;
        ResultText = Trf($"已导出方案“{profile.Name}”：{path}");
        if (leftOut.Count > 0)
            await _shell.ShowErrorAsync(Tr("有 Mod 没有带上"), Trf($"方案已经导出，但这些 Mod 没有能装进游戏的文件，或者文件不完整、被改过，没有放进去：{string.Join(Tr("、"), leftOut.Select(n => $"“{n}”"))}。文件不完整或被改过的，重新导入之后可以再导出一次。"));
    });
}
