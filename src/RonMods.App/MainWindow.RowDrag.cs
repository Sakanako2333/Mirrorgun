using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RonMods.App.ViewModels;

namespace RonMods.App;

// Dragging rows by their grip. Done with pointer capture instead of system drag and drop, so that it cannot be
// confused with files dropped on the window and never leaves the list.
public sealed partial class MainWindow
{
    private const double DragThreshold = 4;
    private const double AutoScrollZone = 28;

    private readonly DispatcherTimer _autoScroll = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private IReadOnlyList<ModRowViewModel> _draggedRows = [];
    private IPointer? _dragPointer;
    private Point _dragStart;
    private Point _dragPosition;
    private int _dropIndex;

    private bool IsDraggingRows => _draggedRows.Count > 0;

    private void InitializeRowDrag()
    {
        _autoScroll.Tick += (_, _) => AutoScroll();
        ModList.PointerMoved += OnDragMoved;
        ModList.PointerReleased += OnDragReleased;
        ModList.PointerCaptureLost += (_, _) => StopRowDrag();
    }

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_model.CanReorder || e.KeyModifiers != KeyModifiers.None || !e.GetCurrentPoint(ModList).Properties.IsLeftButtonPressed) return;
        if (sender is not Control { DataContext: ModRowViewModel row } grip) return;

        // A selected row drags the whole selection; any other row becomes the selection first.
        if (!_model.SelectedRows.Contains(row)) _model.SelectOnly(row);
        if (!_model.CanMoveSelection) return;
        grip.FindAncestorOfType<ListBoxItem>()?.Focus(NavigationMethod.Pointer);
        _dragPointer = e.Pointer;
        _dragStart = _dragPosition = e.GetPosition(ModList);
        e.Pointer.Capture(ModList);
        e.Handled = true;
    }

    private void OnDragMoved(object? sender, PointerEventArgs e)
    {
        if (_dragPointer is null || !ReferenceEquals(e.Pointer, _dragPointer)) return;
        _dragPosition = e.GetPosition(ModList);
        if (!IsDraggingRows)
        {
            if (Math.Abs(_dragPosition.Y - _dragStart.Y) < DragThreshold) return;
            _draggedRows = _model.SelectedRows;
            foreach (var row in _draggedRows) row.IsDragSource = true;
            _autoScroll.Start();
        }
        ShowDropMark();
    }

    private void OnDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragPointer is null || !ReferenceEquals(e.Pointer, _dragPointer)) return;
        var dropped = IsDraggingRows;
        if (dropped)
        {
            _dragPosition = e.GetPosition(ModList);
            ShowDropMark();
        }
        var index = _dropIndex;
        StopRowDrag();
        e.Handled = true;
        if (dropped) _ = _model.MoveSelectionToAsync(index);
    }

    private void StopRowDrag()
    {
        _autoScroll.Stop();
        DropMark.IsVisible = false;
        foreach (var row in _draggedRows) row.IsDragSource = false;
        _draggedRows = [];
        var pointer = _dragPointer;
        _dragPointer = null;
        if (pointer is not null && ReferenceEquals(pointer.Captured, ModList)) pointer.Capture(null);
    }

    private void AutoScroll()
    {
        if (!IsDraggingRows || ModList.Scroll is not { } scroll) return;
        var height = ModList.Bounds.Height;
        var step = _dragPosition.Y < AutoScrollZone ? _dragPosition.Y - AutoScrollZone
            : _dragPosition.Y > height - AutoScrollZone ? _dragPosition.Y - (height - AutoScrollZone) : 0;
        // A row taken at the edge and dragged away from it: not the other way first.
        if ((step < 0 && _dragPosition.Y >= _dragStart.Y) || (step > 0 && _dragPosition.Y <= _dragStart.Y)) return;
        if (step == 0) return;
        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        scroll.Offset = scroll.Offset.WithY(Math.Clamp(scroll.Offset.Y + Math.Clamp(step, -AutoScrollZone, AutoScrollZone) * 0.6, 0, max));
        ShowDropMark();
    }

    private void ShowDropMark()
    {
        // After scrolling the rows are only in their new places once they were laid out.
        ModList.UpdateLayout();
        // From the rows as they are on screen: the list control only estimates where rows are that it has not built, so
        // the scroll position does not say which row is where.
        var rows = ModList.GetRealizedContainers().Select(c => (Index: ModList.IndexFromContainer(c), Row: c))
            .Where(r => r.Index >= 0 && r.Row.IsVisible && r.Row.Bounds.Height > 0)
            .Select(r => (r.Index, Top: r.Row.TranslatePoint(default, ModList)?.Y ?? double.NaN, r.Row.Bounds.Height))
            .Where(r => r.Top + r.Height > 0 && r.Top < ModList.Bounds.Height).OrderBy(r => r.Index).ToList();
        if (rows.Count == 0) return;
        var below = rows.FindIndex(r => _dragPosition.Y < r.Top + r.Height / 2);
        _dropIndex = below < 0 ? rows[^1].Index + 1 : rows[below].Index;
        var line = below < 0 ? rows[^1].Top + rows[^1].Height : rows[below].Top;
        Canvas.SetTop(DropMark, Math.Clamp(line - 1, 0, Math.Max(0, DragLayer.Bounds.Height - 2)));
        DropMark.Width = DragLayer.Bounds.Width;
        DropMark.IsVisible = true;
    }
}
