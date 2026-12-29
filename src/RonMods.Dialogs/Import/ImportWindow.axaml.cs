using Avalonia.Controls;
using Avalonia.Interactivity;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Import;

public sealed partial class ImportWindow : DialogWindow
{
    private readonly ImportViewModel? _model;

    public ImportWindow() => InitializeComponent();

    public ImportWindow(ImportViewModel model) : this()
    {
        _model = model;
        DataContext = model;
        if (model.IsLoader) Title = Trf($"导入 {model.LoaderName}");
        model.CloseRequested += decision => Close(decision);
    }

    protected override Control? InitialFocus => _model switch
    {
        null => null,
        { IsLoader: true, AsksForTrust: true } => TrustBox,
        { IsLoader: true } => ImportButton,
        { IsNormal: false } => CancelButton,
        // Nothing is picked for the player, and a frame around one of the answers would look as if it were.
        { HasImportKinds: true } model => model.AddAsPatch ? PatchRadio : model.AddAsNew ? AddRadio : null,
        _ => NameBox,
    };

    // The name is usually accepted as it is; the caret at the end makes small corrections easy.
    protected override void OnInitialFocus()
    {
        if (NameBox.IsFocused) NameBox.CaretIndex = NameBox.Text?.Length ?? 0;
    }

    protected override void OnEnter()
    {
        if (_model is null) return;
        if (_model.IsNothingInstallable) Close(null);
        else if (_model.ImportCommand.CanExecute(null)) _model.ImportCommand.Execute(null);
    }

    protected override void OnEscape() => Close(null);

    /// <summary>The box only hands over; what was picked goes into the list above it.</summary>
    private void OnOtherModPicked(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { SelectedItem: UpdateTarget target } box) return;
        // Not while the box is still busy with its own list.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            box.SelectedIndex = -1;
            _model?.AddPatchTarget(target);
        });
    }

    private async void OnShowFiles(object? sender, RoutedEventArgs e)
    {
        if (_model is null) return;
        var window = new FileListWindow(_model.CreateFileList());
        window.PrepareFor(this);
        await window.ShowDialog(this);
    }
}
