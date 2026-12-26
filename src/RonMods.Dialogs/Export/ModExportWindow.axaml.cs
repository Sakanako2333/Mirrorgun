using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Export;

public sealed partial class ModExportWindow : DialogWindow
{
    private readonly ModExportViewModel? _model;

    public ModExportWindow() => InitializeComponent();

    public ModExportWindow(ModExportViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += decision => Close(decision);
    }

    protected override Control? InitialFocus => _model is { MustChoose: true } ? LanguageBox : ConfirmButton;

    protected override void OnEnter()
    {
        if (_model?.ConfirmCommand.CanExecute(null) == true) _model.ConfirmCommand.Execute(null);
    }

    protected override void OnEscape() => Close(null);
}
