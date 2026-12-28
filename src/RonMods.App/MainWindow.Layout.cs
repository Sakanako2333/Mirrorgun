using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RonMods.App.ViewModels;
using RonMods.Contracts;

namespace RonMods.App;

// Who gets the width of the window. The list always comes first: while a mod is looked at in a narrow window, the side bar
// steps back to a bar of icons, whose menus hold the same lists.
public sealed partial class MainWindow
{
    private const double RailBelow = 1160;
    private const double RailWidth = 52;
    // The entries at the bottom are longer words in English.
    private static double SidebarWidth => Language.IsEnglish ? 236 : 212;

    private void InitializeLayout()
    {
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.ShowDetail) or nameof(MainViewModel.ShowWorkspace)) ArrangeForWidth();
        };
        ArrangeForWidth();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty && _model is not null) ArrangeForWidth();
    }

    private void ArrangeForWidth()
    {
        var width = ClientSize.Width;
        DetailPanel.Width = Math.Clamp(Math.Round(width * 0.27), 290, 400);
        var rail = width < RailBelow && _model.ShowDetail && _model.ShowWorkspace;
        Sidebar.Width = rail ? RailWidth : SidebarWidth;
        if (rail == RailButtons.IsVisible) return;

        Sidebar.Classes.Set("rail", rail);
        RailButtons.IsVisible = rail;
        SidebarLists.IsVisible = !rail;
        // One box that moves, not two that would have to agree.
        var (from, to) = rail ? (SidebarProfile, ToolbarProfile) : (ToolbarProfile, SidebarProfile);
        from.Child = null;
        to.Child = ProfilePanel;
        ToolbarProfile.IsVisible = rail;
        SidebarProfile.IsVisible = !rail;
        if (rail) return;
        foreach (var button in new[] { FilterRailButton, GroupsButton, TagsButton }) button.Flyout?.Hide();
    }

    private void OnCloseDetail(object? sender, RoutedEventArgs e)
    {
        var index = _model.Selection.SelectedIndex;
        _model.ClearSelectionCommand.Execute(null);
        // The button is gone now; the keyboard goes on in the list.
        if (_model.Rows.Count > 0) FocusRow(index, NavigationMethod.Pointer);
    }
}
