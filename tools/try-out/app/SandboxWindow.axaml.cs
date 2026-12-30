using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace RonMods.SandboxTool;

internal sealed partial class SandboxWindow : Window
{
    private readonly SandboxViewModel _model;
    private readonly DispatcherTimer _timer;

    public SandboxWindow(SandboxViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => model.Refresh());
        Opened += (_, _) => _timer.Start();
        Closed += (_, _) => { _timer.Stop(); model.Dispose(); };
        // The answer is what somebody waits for, not where they had scrolled to.
        model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SandboxViewModel.Result)) Body.ScrollToHome(); };
    }

    private async void OnOpenGame(object? sender, RoutedEventArgs e) => await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(_model.GameFolder));

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (_model.Result is { } result && Clipboard is { } clipboard) await clipboard.SetTextAsync(result.ToString());
    }
}
