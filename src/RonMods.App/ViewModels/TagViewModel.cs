using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RonMods.App.ViewModels;

/// <summary>One line of the tag list beside the mods. Lives as long as some mod has the tag.</summary>
public sealed partial class TagViewModel : ObservableObject
{
    [ObservableProperty] private string _name;
    [ObservableProperty] private int _count;
    [ObservableProperty] private string _tip = string.Empty;
    /// <summary>The list shows only mods with this tag.</summary>
    [ObservableProperty] private bool _isSelected;

    internal TagViewModel(string name, Action<TagViewModel> show, IAsyncRelayCommand<TagViewModel> rename, IAsyncRelayCommand<TagViewModel> delete)
    {
        _name = name;
        ShowCommand = new RelayCommand(() => show(this));
        RenameCommand = rename;
        DeleteCommand = delete;
    }

    public IRelayCommand ShowCommand { get; }
    public IAsyncRelayCommand<TagViewModel> RenameCommand { get; }
    public IAsyncRelayCommand<TagViewModel> DeleteCommand { get; }

    internal void Update(string name, int count)
    {
        Name = name;
        Count = count;
        Tip = Trf($"{name}\n{Texts.Count(count)} 个 Mod。点一下只看它们；选几个标签时，只显示同时带有这些标签的 Mod");
    }
}
