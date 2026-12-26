using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Apply;

public sealed partial class ApplyPreviewWindow : DialogWindow
{
    private readonly ApplyPreviewViewModel? _model;

    public ApplyPreviewWindow() => InitializeComponent();

    public ApplyPreviewWindow(ApplyPreviewViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += result => Close(result);
        if (model.HasRows)
        {
            // Fixed height: opening a group must scroll inside the list, not resize the window.
            MinHeight = 300;
            Height = 540;
        }
        else
        {
            SizeToContent = SizeToContent.Height;
            CanResize = false;
        }
    }

    protected override Control? InitialFocus => _model is { CanApply: true } ? ApplyButton : CancelButton;

    protected override void OnEnter()
    {
        if (_model is { CanApply: true }) Close(true);
        else Close(false);
    }

    protected override void OnEscape() => Close(false);
}
