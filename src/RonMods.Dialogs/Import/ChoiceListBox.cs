using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RonMods.Dialogs.Import;

/// <summary>
/// List of check rows for a collection. The list selection is only the keyboard cursor; Space or a click toggles
/// the row, so that the checked state lives in the view model alone and survives virtualisation.
/// </summary>
public sealed class ChoiceListBox : ListBox
{
    public ChoiceListBox()
    {
        Tapped += (_, e) => Toggle(e.Source);
        // Tunnelling, because the row itself already uses Space to select.
        AddHandler(KeyDownEvent, OnTunnelKeyDown, RoutingStrategies.Tunnel);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    private void OnTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && Toggle(e.Source))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.A && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && DataContext is MultiChoiceGroupViewModel group)
        {
            group.SelectAllCommand.Execute(null);
            e.Handled = true;
        }
    }

    private bool Toggle(object? source)
    {
        if (DataContext is not MultiChoiceGroupViewModel group) return false;
        if ((source as StyledElement)?.DataContext is not VariantOptionViewModel option) return false;
        group.Toggle(option);
        return true;
    }
}
