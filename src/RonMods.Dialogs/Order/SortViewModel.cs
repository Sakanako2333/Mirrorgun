using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Order;

/// <summary>Asks which of two mods wins, for every two that change the same files, and shows at once what an answer means for the others.</summary>
public sealed partial class SortViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<OrderChoice>, OrderProposal> _plan;
    /// <summary>The newest first: that is the one that counts when two contradict each other.</summary>
    private List<OrderChoice> _choices = [];
    private OrderProposal _proposal;

    [ObservableProperty] private string _result = string.Empty;
    /// <summary>Said when an answer changed another pair as well.</summary>
    [ObservableProperty] private string _sideEffect = string.Empty;

    public SortViewModel(Func<IReadOnlyList<OrderChoice>, OrderProposal> plan, Func<Guid, string> nameOf)
    {
        _plan = plan;
        _proposal = plan([]);
        // What the player has to think about comes first. The rows keep their places while answers change.
        Pairs = [.. _proposal.Pairs.OrderBy(p => p.Reason switch { null => 0, OrderReason.LessCovered => 1, OrderReason.Hidden => 2, _ => 3 }).Select((p, i) => new SortPairViewModel(p, i, nameOf, Choose))];
        Message = Trf($"有 {Pairs.Count} 对启用的 Mod 改了同样的文件。同样的文件，游戏里只能用其中一个 Mod 的。请选择每一对里让谁生效；已经先按被盖住最少的方式选好。");
        Show();
    }

    public string Message { get; }
    public IReadOnlyList<SortPairViewModel> Pairs { get; }

    /// <summary>Null = cancelled.</summary>
    public event Action<SortDecision?>? CloseRequested;

    private void Choose(OrderChoice choice)
    {
        var before = _proposal;
        _choices = [choice, .. _choices.Where(c => c != choice && c != new OrderChoice(choice.Winner, choice.Loser))];
        _proposal = _plan(_choices);
        // An answer that the new one rules out is no answer any more.
        _choices = [.. _choices.Except(_proposal.Unmet)];
        var others = _proposal.Pairs.Count(p => (p.Loser, p.Winner) != (choice.Loser, choice.Winner) && !before.Pairs.Any(b => (b.Loser, b.Winner) == (p.Loser, p.Winner)));
        SideEffect = others > 0 ? Trf($"另外 {others} 对也跟着变了：几个 Mod 互相牵连时，不能每一对都单独决定。") : string.Empty;
        Show();
    }

    private void Show()
    {
        var pairs = _proposal.Pairs.ToDictionary(p => SortPairViewModel.KeyOf(p.Loser, p.Winner));
        // Two whose content turned out to be the same meanwhile are no pair any more. Whether anything has changed is asked again at the end.
        foreach (var row in Pairs)
            if (pairs.GetValueOrDefault(row.Key) is { } pair) row.Update(pair);
        var turned = _proposal.Pairs.Count(p => p.Turned);
        Result = turned == 0 ? Tr("和现在的顺序一样，不用调整。") : Trf($"和现在相比，有 {turned} 对会换过来。其他 Mod 的先后不变。");
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    private bool CanConfirm() => _proposal.Pairs.Any(p => p.Turned);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => CloseRequested?.Invoke(new SortDecision(_proposal, _choices));

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(null);
}

/// <summary>Two mods and which of them wins. They keep their places in the row.</summary>
public sealed partial class SortPairViewModel : ObservableObject
{
    private readonly Func<Guid, string> _nameOf;
    private readonly Action<OrderChoice> _choose;
    private readonly Guid _first, _second;
    private bool _updating;

    [ObservableProperty] private bool _firstWins;
    [ObservableProperty] private bool _secondWins;
    [ObservableProperty] private string _reason = string.Empty;
    [ObservableProperty] private string _covered = string.Empty;

    internal SortPairViewModel(OrderPair pair, int number, Func<Guid, string> nameOf, Action<OrderChoice> choose)
    {
        (_nameOf, _choose) = (nameOf, choose);
        // The one that wins now is the upper one, so that a proposed change is a mark further down.
        (_first, _second) = pair.Turned ? (pair.Loser, pair.Winner) : (pair.Winner, pair.Loser);
        Key = KeyOf(_first, _second);
        Group = $"pair-{number}";
        First = nameOf(_first);
        Second = nameOf(_second);
        Files = pair.Shared > pair.Examples.Count ? [.. pair.Examples, Trf($"……共 {pair.Shared} 个")] : pair.Examples;
    }

    internal (Guid, Guid) Key { get; }
    internal static (Guid, Guid) KeyOf(Guid a, Guid b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);

    public string Group { get; }
    public string First { get; }
    public string Second { get; }
    public string Now => Tr("现在生效");
    public IReadOnlyList<string> Files { get; }

    internal void Update(OrderPair pair)
    {
        _updating = true;
        FirstWins = pair.Winner == _first;
        SecondWins = !FirstWins;
        _updating = false;
        var (loser, winner) = (_nameOf(pair.Loser), _nameOf(pair.Winner));
        Reason = pair.Reason switch
        {
            OrderReason.Patch => Trf($"“{winner}”是补丁，要盖过原来的 Mod 才有用。"),
            OrderReason.Hidden => Trf($"“{winner}”的内容几乎都在另一个里面，不让它生效就等于没装。"),
            OrderReason.LessCovered => Tr("这样选，被盖住的内容最少。"),
            OrderReason.Chosen => Tr("按你选的。"),
            _ => pair.Turned ? Tr("受其他几对影响，跟着变了。") : Tr("两边差不多，看你喜欢哪一个。"),
        };
        Covered = pair.LoserFiles >= pair.Shared && pair.LoserFiles > 0
            ? Trf($"被盖住的：“{loser}”的 {pair.Shared} 个文件，它一共有 {pair.LoserFiles} 个。") : Trf($"被盖住的：“{loser}”的 {pair.Shared} 个文件。");
    }

    partial void OnFirstWinsChanged(bool value) { if (value && !_updating) _choose(new OrderChoice(_second, _first)); }
    partial void OnSecondWinsChanged(bool value) { if (value && !_updating) _choose(new OrderChoice(_first, _second)); }
}
