using Avalonia.Controls;
using Avalonia.Input;

namespace RonMods.Ui;

/// <summary>
/// A combo box whose answer only changes when somebody picks one from the open list. The ordinary one takes the next answer when the wheel turns
/// above it or an arrow key or a letter is pressed, also while it is closed. Someone who only wants to scroll on then updates
/// another mod than the one they read about, and its files are gone.
/// </summary>
public class ChoiceBox : ComboBox
{
    protected override Type StyleKeyOverride => typeof(ComboBox);

    // Not handled, so the window scrolls as it does beside the box.
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (IsDropDownOpen) base.OnPointerWheelChanged(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!IsDropDownOpen && !e.Handled && e.KeyModifiers == KeyModifiers.None && e.Key is (Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End))
        {
            // In a box to type in these four belong to the text.
            if (IsEditable && e.Key is not (Key.Up or Key.Down)) return;
            if (e.Key is Key.Up or Key.Down) IsDropDownOpen = true;
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (IsDropDownOpen || IsEditable) base.OnTextInput(e);
    }
}
