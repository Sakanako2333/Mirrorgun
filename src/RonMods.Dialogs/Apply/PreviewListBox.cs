using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RonMods.Dialogs.Apply;

/// <summary>Rows open and close with a click or Space, and with Right / Left as in a tree.</summary>
public sealed class PreviewListBox : ListBox
{
    public PreviewListBox()
    {
        Tapped += OnTapped;
        // Tunnelling, because the row itself already uses Space to select.
        AddHandler(KeyDownEvent, OnTunnelKeyDown, RoutingStrategies.Tunnel);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    private ApplyPreviewViewModel? Model => DataContext as ApplyPreviewViewModel;

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        // The link inside a notice toggles by itself; doing it twice would cancel out.
        if (e.Source is Visual visual && visual.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
        if (RowOf(e.Source) is GroupRow row) Model?.Toggle(row);
    }

    private void OnTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.None && e.Source is ListBoxItem && Model is { } model && RowOf(e.Source) is { } row)
        {
            switch (e.Key)
            {
                case Key.Space when model.Toggle(row):
                    e.Handled = true;
                    break;
                case Key.Right or Key.Left when row is GroupRow group:
                    model.SetExpanded(group, e.Key == Key.Right);
                    e.Handled = true;
                    break;
            }
        }
    }

    private static PreviewRow? RowOf(object? source) => (source as StyledElement)?.DataContext as PreviewRow;
}
