using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>Paks and scripts that were put into the game by hand become mods of the library.</summary>
    [RelayCommand(CanExecute = nameof(CanPickFiles))]
    private Task TakeOverAsync() => ExclusiveAsync(async () =>
    {
        TakeOverPlan? plan = null;
        if (!await RunBusyAsync(Tr("正在查找手动放的 Mod…"), Tr("没有读取成功"), true, async (progress, ct) => plan = await _manager.PlanTakeOverAsync(progress, ct)) || plan is null) return;
        if (plan.Mods.Count == 0)
        {
            ResultText = Tr("没有找到手动放进游戏的 pak 或脚本。") + (plan.Others.Count > 0 ? Tr("找到了其他手动放的文件，例如 UE4SS、ReShade 或语音，它们不能接管，没有动。") : string.Empty);
            if (plan.Unread.Count > 0)
                await _shell.ShowErrorAsync(Tr("有的文件夹没有检查到"), Tr("这些打不开、太深，或者是指向别处的链接，里面的 Mod 没有列出来：") + "\n\n" + string.Join('\n', plan.Unread.Select(p => p.Replace('/', '\\'))));
            return;
        }
        if (await _shell.ShowTakeOverAsync(plan) is not { Count: > 0 } mods) return;

        TakeOverResult? result = null;
        if (!await RunBusyAsync(Tr("正在接管…"), Tr("没有接管成功"), true, async (progress, ct) => result = await _manager.TakeOverAsync(mods, progress, ct)) || result is null) return;
        if (result.Added.Count > 0)
        {
            ShowAll();
            SelectMods(result.Added);
        }
        ResultText = result.Cancelled
            ? result.Added.Count == 0 ? Tr("已取消，什么都没有改动。") : Trf($"已取消。有 {result.Added.Count} 个 Mod 已经存进 Mod 库，但游戏里的文件都没有移动。再接管一次，会只移走已经存好的。")
            : string.Concat(
                result.Added.Count > result.StillInGame ? Trf($"已接管 {result.Added.Count - result.StillInGame} 个 Mod，现在是停用的。请排好顺序、启用，再点“应用”。") : string.Empty,
                result.StillInGame > 0 ? Trf($"有 {result.StillInGame} 个只存进了 Mod 库，原来的文件还在游戏里。") : string.Empty,
                result.OnlyMoved > 0 ? Trf($"有 {result.OnlyMoved} 个和 Mod 库里的内容相同，只移走了游戏里的那份。") : string.Empty,
                result.CanBePutBack ? Tr("原来的文件可以在设置里放回游戏。") : string.Empty);
        if (result.Failed.Count > 0)
            await _shell.ShowErrorAsync(Trf($"有 {result.Failed.Count} 个没有接管"), Tr("它们的文件没有动，还在游戏里：") + "\n\n" + string.Join("\n\n", result.Failed));
        if (result.NotMoved.Count > 0)
            await _shell.ShowErrorAsync(Trf($"有 {result.NotMoved.Count} 个没有移走"), Tr("它们已经存进 Mod 库，但原来的文件还在游戏里，仍然会生效。解决以后再接管一次，会只移走这些文件：") + "\n\n" + string.Join("\n\n", result.NotMoved));
    });
}
