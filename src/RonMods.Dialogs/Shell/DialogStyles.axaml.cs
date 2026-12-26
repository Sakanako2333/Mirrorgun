using Avalonia.Markup.Xaml;
using Avalonia.Styling;

namespace RonMods.Dialogs.Shell;

/// <summary>Styles shared by every dialog; added per window so that the application needs no extra setup.</summary>
public sealed partial class DialogStyles : Styles
{
    public DialogStyles() => AvaloniaXamlLoader.Load(this);
}
