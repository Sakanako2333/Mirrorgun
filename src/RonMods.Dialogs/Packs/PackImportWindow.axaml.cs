using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Packs;

public sealed partial class PackImportWindow : DialogWindow
{
    private readonly PackImportViewModel? _model;

    public PackImportWindow() => InitializeComponent();

    public PackImportWindow(PackImportViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += decision => Close(decision);
    }

    protected override Control? InitialFocus => NameBox;

    protected override void OnInitialFocus() => NameBox.CaretIndex = NameBox.Text?.Length ?? 0;

    protected override void OnEnter()
    {
        if (_model?.ImportCommand.CanExecute(null) == true) _model.ImportCommand.Execute(null);
    }

    protected override void OnEscape() => Close(null);
}
