using Avalonia.Controls;
using Avalonia.Platform.Storage;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Reset;

public sealed partial class FullResetWindow : DialogWindow
{
    private readonly FullResetViewModel? _model;

    public FullResetWindow() => InitializeComponent();

    public FullResetWindow(FullResetViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += Close;
        model.OpenFolder = async folder =>
        {
            // The path is on screen as well.
            try { if (Directory.Exists(folder)) await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder)); }
            catch (Exception) { }
        };
        model.PropertyChanged += (_, e) =>
        {
            // The button that had the focus is gone after every step.
            if (e.PropertyName == nameof(FullResetViewModel.Phase) && model.CanClose)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => CloseButton.Focus(), Avalonia.Threading.DispatcherPriority.Background);
        };
    }

    protected override Control? InitialFocus => CloseButton;

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_model is not null) await _model.LoadAsync();
    }

    // Deleting other people's files is never what a stray Enter does.
    protected override void OnEnter() => Close();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // Only the player's own closing is held back, never a shutdown.
        if (_model is { CanClose: false } && e.CloseReason == WindowCloseReason.WindowClosing) e.Cancel = true;
    }
}
