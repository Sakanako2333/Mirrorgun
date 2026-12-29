using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Common;

public sealed partial class ConfirmWindow : DialogWindow
{
    private readonly ConfirmViewModel? _model;

    public ConfirmWindow() => InitializeComponent();

    public ConfirmWindow(ConfirmViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += result => Close(result);
    }

    /// <summary>Below the message, for what is more than plain text.</summary>
    public Control? Details
    {
        get => DetailsHost.Content as Control;
        init => (DetailsHost.Content, DetailsHost.IsVisible) = (value, value is not null);
    }

    protected override Control? InitialFocus => _model is { Destructive: true } ? CancelButton : ConfirmButton;

    protected override void OnEnter() => _model?.PressEnter();

    protected override void OnEscape() => Close(false);
}
