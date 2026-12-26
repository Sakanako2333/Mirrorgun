using Avalonia.Controls;
using Avalonia.Interactivity;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Import;

public sealed partial class FileListWindow : DialogWindow
{
    public FileListWindow() => InitializeComponent();

    public FileListWindow(FileListViewModel model) : this() => DataContext = model;

    protected override Control? InitialFocus => CloseButton;

    protected override void OnEnter() => Close();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
