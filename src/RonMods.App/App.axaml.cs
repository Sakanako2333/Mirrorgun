using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace RonMods.App;

public sealed partial class App : Application
{
    /// <summary>Builds the main window once the framework is up. Null in headless tests, which create their own windows.</summary>
    public Func<Window>? CreateMainWindow { get; init; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        AlignFluentWithTokens();
        // The Latin letters of the Chinese font are wide and set for Chinese text.
        if (Contracts.Language.IsEnglish) Resources["UiFont"] = new FontFamily("Segoe UI, Helvetica Neue, Microsoft YaHei UI, PingFang SC, sans-serif");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && CreateMainWindow is not null)
            desktop.MainWindow = CreateMainWindow();
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The stock Fluent controls (menus, text boxes, combo boxes, check boxes in dialogs) bring their own blue accent
    /// and their own greys. Feeding them the colours of RonMods.Ui/Theme.axaml keeps one palette on screen, and
    /// keeps every colour defined in that one file.
    /// </summary>
    private void AlignFluentWithTokens()
    {
        if (Styles.OfType<FluentTheme>().FirstOrDefault() is not { } fluent) return;
        var overrides = new ResourceDictionary();
        foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            if (Token("AccentBrush", variant) is not { } accent) continue;
            var palette = new ColorPaletteResources { Accent = accent.Color };
            if (Token("WindowBrush", variant) is { } window) palette.RegionColor = palette.AltHigh = window.Color;
            if (Token("PanelBrush", variant) is { } panel) palette.ChromeMedium = panel.Color;
            if (Token("RaisedBrush", variant) is { } raised) palette.ChromeMediumLow = raised.Color;
            if (Token("TextBrush", variant) is { } text) palette.BaseHigh = text.Color;
            if (Token("DangerBrush", variant) is { } danger) palette.ErrorText = danger.Color;
            fluent.Palettes[variant] = palette;

            // Fluent draws the tick of a checked box and the dot of a radio button in white, which does not show on
            // the light accent of the dark theme.
            if (Token("OnAccentBrush", variant) is not { } onAccent) continue;
            var keys = new ResourceDictionary();
            foreach (var key in OnAccentKeys) keys[key] = onAccent;
            foreach (var (key, token) in ControlKeys)
                if (Token(token, variant) is { } brush) keys[key] = brush;
            overrides.ThemeDictionaries[variant] = keys;
        }
        Resources.MergedDictionaries.Add(overrides);
    }

    private static readonly string[] OnAccentKeys =
    [
        "CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver", "CheckBoxCheckGlyphForegroundCheckedPressed",
        "CheckBoxCheckGlyphForegroundIndeterminate", "CheckBoxCheckGlyphForegroundIndeterminatePointerOver", "CheckBoxCheckGlyphForegroundIndeterminatePressed",
        "RadioButtonCheckGlyphFill", "RadioButtonCheckGlyphFillPointerOver", "RadioButtonCheckGlyphFillPressed",
    ];

    // Stock buttons and disabled boxes are mid grey blocks, which in the light theme weigh more than the primary button beside it.
    private static readonly (string Key, string Token)[] ControlKeys =
    [
        ("ButtonBackground", "RaisedBrush"), ("ButtonBackgroundPointerOver", "HoverBrush"), ("ButtonBackgroundPressed", "LineBrush"), ("ButtonBackgroundDisabled", "RaisedBrush"),
        ("ButtonBorderBrush", "LineBrush"), ("ButtonBorderBrushPointerOver", "LineBrush"), ("ButtonBorderBrushPressed", "LineBrush"), ("ButtonBorderBrushDisabled", "LineBrush"),
        ("TextControlBorderBrush", "FieldLineBrush"), ("TextControlBorderBrushPointerOver", "TextMutedBrush"), ("TextControlBackground", "PanelBrush"), ("TextControlBackgroundPointerOver", "PanelBrush"), ("TextControlBackgroundFocused", "PanelBrush"),
        ("TextControlPlaceholderForeground", "TextMutedBrush"), ("TextControlPlaceholderForegroundPointerOver", "TextMutedBrush"), ("TextControlPlaceholderForegroundFocused", "TextMutedBrush"),
        ("ComboBoxBorderBrush", "FieldLineBrush"), ("ComboBoxBorderBrushPointerOver", "TextMutedBrush"), ("ComboBoxBackground", "PanelBrush"), ("ComboBoxBackgroundPointerOver", "PanelBrush"),
        ("ComboBoxBackgroundDisabled", "RaisedBrush"), ("ComboBoxBorderBrushDisabled", "LineBrush"), ("TextControlBackgroundDisabled", "RaisedBrush"), ("TextControlBorderBrushDisabled", "LineBrush"),
    ];

    private ISolidColorBrush? Token(string key, ThemeVariant variant) =>
        TryGetResource(key, variant, out var value) ? value as ISolidColorBrush : null;
}
