using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Space;

public sealed partial class SpaceWindow : DialogWindow
{
    private readonly SpaceViewModel? _model;

    public SpaceWindow() => InitializeComponent();

    public SpaceWindow(SpaceViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += mod => Close(mod);
    }

    protected override Control? InitialFocus => CloseButton;

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_model is not null) await _model.LoadAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _model?.Stop();
    }

    protected override void OnEscape() => Close(null);
}
