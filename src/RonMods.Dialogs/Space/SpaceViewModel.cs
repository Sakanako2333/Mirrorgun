using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Space;

/// <summary>What takes how much space. Only shows it: what can be deleted is deleted where it is explained.</summary>
public sealed partial class SpaceViewModel(IModManager manager) : ObservableObject
{
    private CancellationTokenSource? _cancel;
    private List<SpaceRow> _all = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult), nameof(HasFailure))]
    private bool _isLooking;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult), nameof(HasFailure))]
    private string? _failure;
    [ObservableProperty] private string _search = string.Empty;
    [ObservableProperty] private string _totalText = string.Empty;
    [ObservableProperty] private string _drivesText = string.Empty;
    [ObservableProperty] private IReadOnlyList<SpaceFact> _facts = [];
    [ObservableProperty] private bool _isIncomplete;

    public bool HasFailure => !IsLooking && Failure is not null;
    public bool HasResult => !IsLooking && Failure is null && Facts.Count > 0;
    public IReadOnlyList<SpaceRow> Rows { get; private set; } = [];
    public bool IsEmpty => Rows.Count == 0;
    public string EmptyText => _all.Count == 0 ? Tr("Mod 库里还没有 Mod。") : Tr("没有找到。");

    /// <summary>The mod to select in the list; null = just closed.</summary>
    public event Action<Guid?>? CloseRequested;

    partial void OnSearchChanged(string value) => ShowRows();

    public async Task LoadAsync()
    {
        using var cancel = _cancel = new CancellationTokenSource();
        IsLooking = true;
        try
        {
            // A disk that hangs does not keep the window open.
            Show(await manager.MeasureSpaceAsync(cancel.Token).WaitAsync(cancel.Token));
            Failure = null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception e)
        {
            // Nobody else could handle it; an unhandled one would end the program.
            Failure = e is ManagerException ? e.Message : Trf($"出现了意外的问题：{e.Message}");
        }
        finally
        {
            _cancel = null;
            IsLooking = false;
        }
    }

    private void Show(SpaceUse use)
    {
        TotalText = Trf($"一共 {Format.Size(use.Total)}");
        DrivesText = use.Drives.Count == 0 ? string.Empty : string.Join(Tr("，"), use.Drives.Select(d => Trf($"{d.Root} 还剩 {Format.Size(d.Free)}")));
        List<SpaceFact> facts =
        [
            new(Tr("Mod 库"), Format.Size(use.InLibrary), Trf($"{Format.Count(use.Mods.Count)} 个 Mod 和工具（UE4SS 等）解压后的全部文件，包括没有启用的。")),
            new(Tr("装进游戏的"), Format.Size(use.InGame), Tr("现在放在游戏文件夹里的那一份。停用并应用后就不占了。")),
        ];
        if (use.Originals > 0) facts.Add(new(Tr("游戏原文件的备份"), Format.Size(use.Originals), Tr("被 Mod 换掉的原文件，停用 Mod 时放回去。请不要自己删。")));
        if (use.Kept > 0) facts.Add(new(Tr("保管着的旧文件和设置"), Format.Size(use.Kept), Tr("在“设置”里能看到是哪些，不需要的可以在那里删。")));
        if (use.Other > 0) facts.Add(new(Tr("Mod 库文件夹里的其他文件"), Format.Size(use.Other), Tr("程序的记录、没清掉的临时文件，或者你自己放进去的。")));
        Facts = facts;
        IsIncomplete = use.IsIncomplete;
        _all = [.. use.Mods.OrderByDescending(m => m.Total).ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).Select(m => new SpaceRow(m, id => CloseRequested?.Invoke(id)))];
        ShowRows();
    }

    private void ShowRows()
    {
        var text = Search.Trim();
        Rows = [.. _all.Where(r => r.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))];
        foreach (var name in new[] { nameof(Rows), nameof(IsEmpty), nameof(EmptyText) }) OnPropertyChanged(name);
    }

    public void Stop() => _cancel?.Cancel();

    [RelayCommand] private void Close() => CloseRequested?.Invoke(null);
}

public sealed record SpaceFact(string Name, string Size, string Note);

public sealed partial class SpaceRow(ModSpace mod, Action<Guid> select)
{
    public string Name => mod.Name;
    public string Total { get; } = Format.Size(mod.Total);
    public string Detail { get; } = mod.Game > 0 ? Trf($"库里 {Format.Size(mod.Library)}，游戏里 {Format.Size(mod.Game)}") : Trf($"库里 {Format.Size(mod.Library)}，没有装进游戏");

    [RelayCommand] private void Select() => select(mod.Id);
}
