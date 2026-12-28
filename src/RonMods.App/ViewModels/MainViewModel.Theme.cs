using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace RonMods.App.ViewModels;

public sealed partial class MainViewModel
{
    public const string Dark = "dark", Light = "light";

    /// <summary>Puts "dark", "light" or null (as Windows has it) on the screen.</summary>
    public Action<string?> ShowTheme { get; init; } = _ => { };

    /// <summary>What is on the screen now; the window keeps it up to date, also when Windows changes.</summary>
    [ObservableProperty] private bool _isDark;

    private string? _theme;
    private bool _savingTheme;

    private void SyncTheme(string? theme)
    {
        // While the button's own choice is on its way to the disk, the state still has the old one.
        if (_savingTheme || theme == _theme) return;
        ShowTheme(_theme = theme);
    }

    [RelayCommand]
    private async Task ToggleThemeAsync()
    {
        ShowTheme(_theme = IsDark ? Light : Dark);
        if (State is null) return;
        _savingTheme = true;
        var theme = _theme;
        try { await RunLightAsync(() => _manager.UpdateSettingsAsync(s => s with { Theme = theme }), Tr("没有记住深浅色")); }
        finally { _savingTheme = false; }
    }
}
