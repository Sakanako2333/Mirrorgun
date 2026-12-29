using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

/// <summary>One line of the group list beside the mods. Lives as long as the group does.</summary>
public sealed partial class GroupViewModel : ObservableObject
{
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private int _memberCount;
    [ObservableProperty] private string _countText = string.Empty;
    /// <summary>What a click on the name does, after the counts for which the line has no room.</summary>
    [ObservableProperty] private string _tip = string.Empty;
    [ObservableProperty] private bool _isOn;
    [ObservableProperty] private bool _isPartial;
    [ObservableProperty] private bool _canSwitch;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _switchName = string.Empty;
    [ObservableProperty] private string _switchTip = string.Empty;

    internal GroupViewModel(ModGroup group, Func<GroupViewModel, Task> toggle, Action<GroupViewModel> show,
        Func<GroupViewModel, Task> rename, Func<GroupViewModel, Task> export, Func<GroupViewModel, Task> dissolve)
    {
        Id = group.Id;
        Group = group;
        _name = group.Name;
        ToggleCommand = new AsyncRelayCommand(() => toggle(this), () => CanSwitch);
        ShowCommand = new RelayCommand(() => show(this));
        RenameCommand = new AsyncRelayCommand(() => rename(this), () => CanEdit);
        ExportCommand = new AsyncRelayCommand(() => export(this), () => CanSwitch);
        DissolveCommand = new AsyncRelayCommand(() => dissolve(this), () => CanEdit);
    }

    public Guid Id { get; }
    public ModGroup Group { get; private set; }
    public GroupSwitch Switch { get; private set; }

    /// <summary>Members that are really in the library, in load order.</summary>
    internal IReadOnlyList<ModRowViewModel> Members { get; private set; } = [];

    private bool CanEdit { get; set; }

    /// <summary>All or nothing in one press; from "partly on" it goes to on, so that a press never switches working mods off by surprise.</summary>
    public IAsyncRelayCommand ToggleCommand { get; }
    public IRelayCommand ShowCommand { get; }
    public IAsyncRelayCommand RenameCommand { get; }
    public IAsyncRelayCommand ExportCommand { get; }
    public IAsyncRelayCommand DissolveCommand { get; }

    internal void Update(ModGroup group)
    {
        Group = group;
        Name = group.Name;
    }

    /// <summary>Counted from the rows on screen, so that it is right while a click is still on its way to the manager.</summary>
    internal void Count(IReadOnlyList<ModRowViewModel> members, bool canEdit)
    {
        Members = members;
        MemberCount = members.Count;
        CanEdit = canEdit;
        var on = members.Count(m => m.IsEnabled);
        Switch = members.Count == 0 ? GroupSwitch.Empty : on == 0 ? GroupSwitch.Off : on == members.Count ? GroupSwitch.On : GroupSwitch.Partial;
        IsOn = Switch == GroupSwitch.On;
        IsPartial = Switch == GroupSwitch.Partial;
        CountText = Switch switch
        {
            GroupSwitch.Empty => Tr("还没有 Mod"),
            GroupSwitch.On => Trf($"{Texts.Count(members.Count)} 个 Mod，全部启用"),
            GroupSwitch.Off => Trf($"{Texts.Count(members.Count)} 个 Mod，都没有启用"),
            _ => Trf($"{Texts.Count(members.Count)} 个 Mod，启用了 {Texts.Count(on)} 个"),
        };
        Tip = Trf($"{Name}\n{CountText}。点一下只看这一组，再点一下或点“全部”就退出");
        SwitchName = Trf($"{Name}，{CountText}");
        SwitchTip = Switch switch
        {
            GroupSwitch.On => Tr("停用整个分组"),
            GroupSwitch.Empty => Tr("分组里还没有 Mod"),
            _ => Tr("启用整个分组"),
        };
        CanSwitch = canEdit && members.Count > 0;
        ToggleCommand.NotifyCanExecuteChanged();
        RenameCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        DissolveCommand.NotifyCanExecuteChanged();
    }
}
