using Avalonia.Controls;
using Avalonia.Interactivity;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Media;
using RonMods.App.ViewModels;

namespace RonMods.App;

// Menus that list the groups. They are filled when they open, because the entries depend on the groups and on what
// is selected at that moment.
public sealed partial class MainWindow
{
    private void InitializeGroups()
    {
        _model.CloseGroupListRequested += () => GroupsButton.Flyout?.Hide();
        ModList.ContextMenu!.Opening += (_, _) => GroupMenu.ItemsSource = GroupTargets();
        // The sub menu needs an entry from the start, otherwise it is not a sub menu.
        GroupMenu.ItemsSource = GroupTargets();
    }

    /// <summary>
    /// Built anew for every click: a menu flyout that is given its entries while it opens does not lay them out.
    /// </summary>
    private void OnGroupMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var items = GroupTargets();
        if (_model.RemoveFromGroupCommand.CanExecute(null))
        {
            items.Add(new Separator());
            items.Add(new MenuItem { Header = Tr("移出分组"), Command = _model.RemoveFromGroupCommand });
        }
        new MenuFlyout { ItemsSource = items, Placement = PlacementMode.BottomEdgeAlignedLeft }.ShowAt(button);
    }

    private List<Control> GroupTargets()
    {
        List<Control> items = [new MenuItem { Header = Tr("新建分组…"), Command = _model.NewGroupCommand }];
        if (_model.Groups.Count == 0) return items;
        items.Add(new Separator());
        foreach (var group in _model.Groups)
        {
            var isIn = _model.SelectedRows.Count > 0 && _model.SelectedRows.All(r => ReferenceEquals(_model.GroupOf(r), group));
            items.Add(new MenuItem
            {
                // A text block instead of the plain string: menus take an underscore in a string for a shortcut mark.
                Header = new TextBlock { Text = group.Name, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis },
                Icon = isIn ? new Path { Classes = { "icon", "strong" }, Data = (Geometry)this.FindResource("IconCheck")!, Width = 12, Height = 12 } : null,
                Command = _model.AddToGroupCommand,
                CommandParameter = group,
            });
        }
        return items;
    }
}
