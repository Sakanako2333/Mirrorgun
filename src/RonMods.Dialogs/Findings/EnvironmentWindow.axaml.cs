using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Findings;

public sealed partial class EnvironmentWindow : DialogWindow
{
    public EnvironmentWindow() => InitializeComponent();

    public EnvironmentWindow(EnvironmentViewModel model) : this()
    {
        DataContext = model;
        model.CloseRequested += Close;
    }

    protected override Control? InitialFocus => CloseButton;

    protected override void OnEnter() => Close();
}
