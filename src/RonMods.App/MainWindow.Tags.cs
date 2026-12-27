using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using RonMods.App.ViewModels;
using Path = Avalonia.Controls.Shapes.Path;

namespace RonMods.App;

// Menus that put tags on the selected mods; built when they open, like those of the groups.
public sealed partial class MainWindow
{
    private void InitializeTags()
    {
        _model.CloseTagListRequested += () => TagsButton.Flyout?.Hide();
        ModList.ContextMenu!.Opening += (_, _) => TagMenu.ItemsSource = TagTargets();
        TagMenu.ItemsSource = TagTargets();
    }

    private void OnTagMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) new MenuFlyout { ItemsSource = TagTargets(), Placement = PlacementMode.BottomEdgeAlignedLeft }.ShowAt(button);
    }

    private List<Control> TagTargets()
    {
        List<Control> items = [new MenuItem { Header = Tr("新建标签…"), Command = _model.NewTagCommand }];
        if (_model.Tags.Count == 0) return items;
        items.Add(new Separator());
        foreach (var tag in _model.Tags)
        {
            var has = _model.SelectionHas(tag);
            var item = new MenuItem
            {
                Header = new TextBlock { Text = tag.Name, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis },
                // A tick for all, a dash for some.
                Icon = has is null ? null : new Path { Classes = { "icon", "strong" }, Data = (Geometry)this.FindResource(has.Value ? "IconCheck" : "IconMinus")!, Width = 12, Height = 12 },
                Command = _model.ToggleTagCommand,
                CommandParameter = tag,
            };
            ToolTip.SetTip(item, has switch { true => Tr("选中的都有。点一下去掉"), false => Tr("选中的有一部分有。点一下全部加上"), null => null });
            items.Add(item);
        }
        return items;
    }
}
