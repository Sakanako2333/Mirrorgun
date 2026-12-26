using Avalonia;
using Avalonia.Controls;
using RonMods.App.ViewModels;

namespace RonMods.App;

// Turning the list round: what the player was looking at stays where it is on the screen.
public sealed partial class MainWindow
{
    private (ModRowViewModel Row, double Top)? _keptRow;

    private void InitializeDirection()
    {
        _model.PropertyChanging += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.HighestPriorityFirst)) _keptRow = RowToKeep();
        };
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.HighestPriorityFirst)) PutBack(_keptRow);
        };
    }

    private double RowHeight() => ModList.GetRealizedContainers().Select(c => c.Bounds.Height).FirstOrDefault(h => h > 0, 32);

    /// <summary>
    /// A selected row in view comes first, otherwise the row in the middle. Null at the very top: whoever looks at the start
    /// of the list wants to see the start of the turned one as well.
    /// </summary>
    private (ModRowViewModel, double)? RowToKeep()
    {
        StopRowDrag();
        if (ModList.Scroll is not { } scroll || _model.Rows.Count == 0) return null;
        var (height, offset, view) = (RowHeight(), scroll.Offset.Y, scroll.Viewport.Height);
        double Top(int index) => index * height - offset;
        foreach (var index in _model.Selection.SelectedIndexes.Order())
            if (Top(index) > -height / 2 && Top(index) < view - height / 2) return (_model.Rows[index], Top(index));
        if (offset < 1) return null;
        var middle = Math.Clamp((int)((offset + view / 2) / height), 0, _model.Rows.Count - 1);
        return (_model.Rows[middle], Top(middle));
    }

    private void PutBack((ModRowViewModel Row, double Top)? kept)
    {
        _keptRow = null;
        ModList.UpdateLayout();
        if (ModList.Scroll is not { } scroll) return;
        var index = kept is { } k ? _model.Rows.IndexOf(k.Row) : -1;
        var wanted = index < 0 ? 0 : index * RowHeight() - kept!.Value.Top;
        // From the row count: the extent of a virtualised list is an estimate until it has been laid out again.
        var last = Math.Max(0, _model.Rows.Count * RowHeight() - scroll.Viewport.Height);
        scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(wanted, 0, last));
    }
}
