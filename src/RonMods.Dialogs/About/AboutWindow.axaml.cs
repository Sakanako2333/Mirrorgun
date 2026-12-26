using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.About;

public sealed partial class AboutWindow : DialogWindow
{
    public AboutWindow() => InitializeComponent();

    public AboutWindow(AboutViewModel model) : this()
    {
        DataContext = model;
        model.CloseRequested += check => Close(check);
    }

    protected override Control? InitialFocus => CloseButton;

    protected override void OnEnter() => Close(false);

    protected override void OnEscape() => Close(false);
}
