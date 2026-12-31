using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.FolderImport;

public sealed partial class FolderWindow : DialogWindow
{
    public FolderWindow() => InitializeComponent();

    public FolderWindow(FolderViewModel model) : this()
    {
        DataContext = model;
        model.CloseRequested += decision => Close(decision);
    }

    protected override Control? InitialFocus => ImportButton;

    protected override void OnEscape() => Close(null);
}
