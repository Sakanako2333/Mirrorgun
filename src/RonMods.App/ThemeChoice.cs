using Avalonia;
using Avalonia.Styling;
using RonMods.App.ViewModels;

namespace RonMods.App;

/// <summary>Dark or light for the whole program, dialogs included.</summary>
internal static class ThemeChoice
{
    public static void Show(string? theme)
    {
        if (Application.Current is { } app)
            app.RequestedThemeVariant = theme switch { MainViewModel.Dark => ThemeVariant.Dark, MainViewModel.Light => ThemeVariant.Light, _ => ThemeVariant.Default };
    }
}
