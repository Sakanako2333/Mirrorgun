using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Common;

public sealed partial class PromptWindow : DialogWindow
{
    private readonly PromptViewModel? _model;

    public PromptWindow() => InitializeComponent();

    public PromptWindow(PromptViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += result => Close(result);
    }

    protected override Control? InitialFocus => Input;

    // The usual case is replacing the proposed text, so it starts selected.
    protected override void OnInitialFocus() => Input.SelectAll();

    protected override void OnEnter() => _model?.PressEnter();

    protected override void OnEscape() => Close(null);
}
