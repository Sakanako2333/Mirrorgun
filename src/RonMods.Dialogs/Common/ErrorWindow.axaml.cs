using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Common;

public sealed partial class ErrorWindow : DialogWindow
{
    private readonly ErrorViewModel? _model;

    public ErrorWindow() => InitializeComponent();

    public ErrorWindow(ErrorViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += Close;
    }

    protected override Control? InitialFocus => CloseButton;

    protected override void OnEnter() => _model?.CloseCommand.Execute(null);
}
