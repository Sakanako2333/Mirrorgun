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

    /// <summary>On a small screen the list is what has to stay in sight.</summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        RemarksScroll.MaxHeight = Math.Clamp(e.NewSize.Height - 360, 64, 260);
    }

    protected override Control? InitialFocus => SelectAllButton;

    protected override void OnEscape() => Close(null);
}
