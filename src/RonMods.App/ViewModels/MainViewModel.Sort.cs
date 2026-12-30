using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

public sealed partial class MainViewModel
{
    private bool CanSort() => CanReorder;
    private bool CanUndoSort() => CanReorder && State?.CanUndoSort == true;

    /// <summary>Finds the mods that change the same files and asks which of them win.</summary>
    [RelayCommand(CanExecute = nameof(CanSort))]
    private Task SortAsync() => ExclusiveAsync(async () =>
    {
        await WaitForLightOpsAsync();
        // Nobody is asked about what turns out to be the same a moment later.
        if (State is { Conflicts.Comparing: true })
        {
            await Task.WhenAny(_manager.ComparingAsync(), Task.Delay(TimeSpan.FromSeconds(1)));
            if (_manager.State is { } now) ApplyState(now);
        }
        if (State is not { } state) return;
        if (_manager.PlanOrder([]).Pairs.Count == 0)
        {
            ResultText = Tr("启用的 Mod 之间没有靠顺序决定的覆盖，不用排序。");
            return;
        }
        var names = state.Mods.ToDictionary(r => r.Mod.Id, r => r.Mod.Name);
        if (await _shell.ShowSortAsync(_manager.PlanOrder, id => names.GetValueOrDefault(id, "?")) is not { } decision) return;
        string? changed = null;
        var done = await GuardAsync(Tr("没有调整成功"), async () =>
        {
            try { await _manager.SortAsync(decision.Proposal, decision.Choices); }
            catch (PlanChangedException ex) { changed = ex.Message; }
        });
        if (done) ResultText = changed ?? Trf($"顺序已经调整，点“应用”后在游戏里生效。想换回来，点上方的“{DirectionText}”，再选“撤销自动排序”。");
    });

    [RelayCommand(CanExecute = nameof(CanUndoSort))]
    private Task UndoSortAsync() => ExclusiveAsync(async () =>
    {
        if (await GuardAsync(Tr("没有撤销成功"), _manager.UndoSortAsync)) ResultText = Tr("已经换回排序之前的顺序。");
    });
}
