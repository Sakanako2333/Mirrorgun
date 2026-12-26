using Avalonia.Controls;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Nexus;

public sealed partial class NexusModWindow : DialogWindow
{
    private readonly NexusModViewModel? _model;

    public NexusModWindow() => InitializeComponent();

    public NexusModWindow(NexusModViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        model.CloseRequested += decision => Close(decision);
    }

    protected override Control? InitialFocus => _model is { IsAvailable: true } ? OpenButton : CancelButton;

    protected override void OnEnter()
    {
        if (_model is { IsAvailable: true }) _model.OpenPageCommand.Execute(null);
        else Close(null);
    }

    protected override void OnEscape() => Close(null);
}
