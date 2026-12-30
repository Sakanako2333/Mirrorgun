using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.TakeOver;

public sealed partial class TakeOverWindow : DialogWindow
{
    private readonly TakeOverViewModel? _model;

    public TakeOverWindow() => InitializeComponent();

    public TakeOverWindow(TakeOverViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += mods => Close(mods);
    }

    protected override Control? InitialFocus => SelectAllButton;

    protected override void OnEscape() => Close(null);
}
