using Avalonia.Controls;
using Avalonia.Threading;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Health;

public sealed partial class HealthWindow : DialogWindow
{
    private readonly HealthViewModel? _model;

    public HealthWindow() => InitializeComponent();

    public HealthWindow(HealthViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += mod => Close(mod);
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(HealthViewModel.IsChecking)) return;
            // The button that had the focus is gone.
            Dispatcher.UIThread.Post(() => (model.IsChecking ? StopButton : CloseButton).Focus(), DispatcherPriority.Background);
            if (!model.IsChecking) Body.ScrollToHome();
        };
    }

    protected override Control? InitialFocus => _model is { IsChecking: true } ? StopButton : CloseButton;

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_model is not null) await _model.CheckCommand.ExecuteAsync(null);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _model?.CancelCommand.Execute(null);
    }

    protected override void OnEnter() => Close(null);

    protected override void OnEscape() => Close(null);
}
