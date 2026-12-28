using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace RonMods.Dialogs.Shell;

/// <summary>
/// Makes the Fluent controls inside a dialog use the app's accent instead of the system one. Without it check boxes,
/// radio buttons, focused text boxes and progress bars are drawn in the Windows accent colour, which may be blue or
/// even red next to the olive primary button. Neutral surfaces (buttons, fields, drop-downs) are mapped to the app's
/// tokens for the same reason: Fluent's own are pure black, pure white and translucent greys.
/// </summary>
internal static class ThemeBridge
{
    // Glyphs that Fluent draws in white on top of the accent; the dark theme's accent is too light for white.
    private static readonly string[] OnAccentKeys =
    [
        "CheckBoxCheckGlyphForegroundChecked",
        "CheckBoxCheckGlyphForegroundCheckedPointerOver",
        "CheckBoxCheckGlyphForegroundCheckedPressed",
        "CheckBoxCheckGlyphForegroundIndeterminate",
        "CheckBoxCheckGlyphForegroundIndeterminatePointerOver",
        "CheckBoxCheckGlyphForegroundIndeterminatePressed",
        "RadioButtonCheckGlyphFill",
        "RadioButtonCheckGlyphFillPointerOver",
        "RadioButtonCheckGlyphFillPressed",
    ];

    private static readonly (string FluentKey, string Token)[] SurfaceKeys =
    [
        ("ButtonBackground", "RaisedBrush"),
        ("ButtonBackgroundPointerOver", "HoverBrush"),
        ("ButtonBackgroundPressed", "LineBrush"),
        ("ButtonBackgroundDisabled", "RaisedBrush"),
        ("ButtonBorderBrush", "LineBrush"),
        ("ButtonBorderBrushPointerOver", "TextMutedBrush"),
        ("ButtonBorderBrushPressed", "TextMutedBrush"),
        ("ButtonBorderBrushDisabled", "LineBrush"),
        ("ButtonForeground", "TextBrush"),
        ("ButtonForegroundPointerOver", "TextBrush"),
        ("ButtonForegroundPressed", "TextBrush"),
        ("ButtonForegroundDisabled", "TextMutedBrush"),
        ("TextControlBackground", "PanelBrush"),
        ("TextControlBackgroundPointerOver", "PanelBrush"),
        ("TextControlBackgroundFocused", "PanelBrush"),
        ("TextControlBackgroundDisabled", "RaisedBrush"),
        ("TextControlBorderBrush", "FieldLineBrush"),
        ("TextControlBorderBrushPointerOver", "TextMutedBrush"),
        ("TextControlBorderBrushDisabled", "LineBrush"),
        ("TextControlForeground", "TextBrush"),
        ("TextControlPlaceholderForeground", "TextMutedBrush"),
        ("TextControlPlaceholderForegroundPointerOver", "TextMutedBrush"),
        ("TextControlPlaceholderForegroundFocused", "TextMutedBrush"),
        ("TextControlForegroundPointerOver", "TextBrush"),
        ("TextControlForegroundFocused", "TextBrush"),
        ("TextControlForegroundDisabled", "TextMutedBrush"),
        ("ComboBoxBackground", "PanelBrush"),
        ("ComboBoxBackgroundPointerOver", "PanelBrush"),
        ("ComboBoxBackgroundPressed", "RaisedBrush"),
        ("ComboBoxBackgroundDisabled", "RaisedBrush"),
        ("ComboBoxBorderBrush", "FieldLineBrush"),
        ("ComboBoxBorderBrushPointerOver", "TextMutedBrush"),
        ("ComboBoxBorderBrushPressed", "TextBrush"),
        ("ComboBoxBorderBrushDisabled", "LineBrush"),
        ("ComboBoxForeground", "TextBrush"),
        ("ComboBoxForegroundDisabled", "TextMutedBrush"),
        ("ComboBoxDropDownBackground", "PanelBrush"),
        ("ComboBoxDropDownBorderBrush", "LineBrush"),
        ("ComboBoxItemForeground", "TextBrush"),
        ("ComboBoxItemForegroundPointerOver", "TextBrush"),
        ("ComboBoxItemBackgroundPointerOver", "HoverBrush"),
        ("ComboBoxItemBackgroundSelected", "AccentSoftBrush"),
        ("ComboBoxItemBackgroundSelectedPointerOver", "AccentSoftBrush"),
        ("ComboBoxItemForegroundSelected", "TextBrush"),
        ("ComboBoxItemForegroundSelectedPointerOver", "TextBrush"),
        ("ToolTipBackground", "RaisedBrush"),
        ("ToolTipForeground", "TextBrush"),
        ("ToolTipBorderBrush", "LineBrush"),
    ];

    public static void Attach(Window window)
    {
        var app = Application.Current;
        if (app is null) return;

        // A window-level FluentTheme is the supported way to give Fluent a palette; resources of this instance
        // are found before the application's, and only the accent family differs.
        var fluent = new FluentTheme();
        foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            var palette = new ColorPaletteResources();
            var any = false;
            if (TryColor(app, "AccentBrush", variant, out var accent)) { palette.Accent = accent; any = true; }
            if (TryColor(app, "DangerBrush", variant, out var danger)) { palette.ErrorText = danger; any = true; }
            if (any) fluent.Palettes[variant] = palette;
        }
        window.Styles.Add(fluent);

        ApplyTokens(window);
        window.ActualThemeVariantChanged += (_, _) => ApplyTokens(window);
    }

    private static void ApplyTokens(Window window)
    {
        if (Application.Current is not { } app) return;
        foreach (var key in OnAccentKeys) Map(key, "OnAccentBrush");
        foreach (var (key, token) in SurfaceKeys) Map(key, token);

        void Map(string key, string token)
        {
            if (app.TryGetResource(token, window.ActualThemeVariant, out var value) && value is IBrush brush) window.Resources[key] = brush;
        }
    }

    private static bool TryColor(Application app, string key, ThemeVariant variant, out Color color)
    {
        if (app.TryGetResource(key, variant, out var value) && value is ISolidColorBrush brush)
        {
            color = brush.Color;
            return true;
        }
        color = default;
        return false;
    }
}
