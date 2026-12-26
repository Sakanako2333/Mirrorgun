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
        if (step == 0) return;
        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        scroll.Offset = scroll.Offset.WithY(Math.Clamp(scroll.Offset.Y + Math.Clamp(step, -AutoScrollZone, AutoScrollZone) * 0.6, 0, max));
        ShowDropMark();
    }

    private void ShowDropMark()
    {
        // Every row has the same height, so the gap follows from the scroll position without asking the containers,
        // which exist only for the rows on screen.
        var rowHeight = ModList.GetRealizedContainers().Select(c => c.Bounds.Height).FirstOrDefault(h => h > 0, 32);
        var offset = ModList.Scroll?.Offset.Y ?? 0;
        _dropIndex = (int)Math.Clamp(Math.Round((_dragPosition.Y + offset) / rowHeight), 0, _model.Rows.Count);
        Canvas.SetTop(DropMark, Math.Clamp(_dropIndex * rowHeight - offset - 1, 0, Math.Max(0, DragLayer.Bounds.Height - 2)));
        DropMark.Width = DragLayer.Bounds.Width;
        DropMark.IsVisible = true;
    }
}
