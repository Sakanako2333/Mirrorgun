using Avalonia.Input;
using Avalonia.Threading;
using RonMods.App.ViewModels;

namespace RonMods.App;

// The page that lies over everything while mods from Vortex are in the game, or while those put in by hand wait for a decision. The title bar belongs to Windows and is not covered.
public sealed partial class MainWindow
{
    private void InitializeLock() => _model.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName is not nameof(MainViewModel.IsVortexLocked) and not nameof(MainViewModel.AsksForHandPlaced)) return;
        if (_model.IsLocked)
        {
            StopRowDrag();
            DropOverlay.IsVisible = false;
        }
        // What had the focus is out of reach now. After the layout, because what has just appeared cannot take it yet.
        Dispatcher.UIThread.Post(() =>
        {
            if (_model.IsVortexLocked) CheckVortexButton.Focus(NavigationMethod.Pointer);
            else if (_model.AsksForHandPlaced) TakeOverHereButton.Focus(NavigationMethod.Pointer);
            else if (!IsKeyboardFocusWithin && _model.Rows.Count > 0) FocusRow(_model.Selection.SelectedIndex, NavigationMethod.Pointer);
        }, DispatcherPriority.Background);
    };
}
