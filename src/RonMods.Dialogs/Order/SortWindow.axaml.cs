using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Order;

public sealed partial class SortWindow : DialogWindow
{
    private readonly SortViewModel? _model;

    public SortWindow() => InitializeComponent();

    public SortWindow(SortViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += decision => Close(decision);
    }

    protected override Control? InitialFocus => _model?.ConfirmCommand.CanExecute(null) == true ? ConfirmButton : CancelButton;

    protected override void OnEnter()
    {
        if (_model?.ConfirmCommand.CanExecute(null) == true) _model.ConfirmCommand.Execute(null);
    }

    protected override void OnEscape() => Close(null);
}
