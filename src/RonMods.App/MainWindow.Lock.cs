using Avalonia.Input;
using Avalonia.Threading;
using RonMods.App.ViewModels;

namespace RonMods.App;

// The page that lies over everything while mods from Vortex are in the game. The title bar belongs to Windows and is not covered.
public sealed partial class MainWindow
{
    private void InitializeLock() => _model.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName != nameof(MainViewModel.IsVortexLocked)) return;
        if (_model.IsVortexLocked)
        {
            StopRowDrag();
            DropOverlay.IsVisible = false;
        }
        // What had the focus is out of reach now. After the layout, because what has just appeared cannot take it yet.
        Dispatcher.UIThread.Post(() =>
        {
            if (_model.IsVortexLocked) CheckVortexButton.Focus(NavigationMethod.Pointer);
            else if (!IsKeyboardFocusWithin && _model.Rows.Count > 0) FocusRow(_model.Selection.SelectedIndex, NavigationMethod.Pointer);
        }, DispatcherPriority.Background);
    };
}
