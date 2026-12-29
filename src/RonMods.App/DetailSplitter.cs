using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace RonMods.App;

/// <summary>
/// The gap between the list and the detail panel. Drag it, or use the left and right arrow keys, to give one of them more room; a double click
/// goes back to the designed width.
/// </summary>
public sealed class DetailSplitter : Border
{
    private const double KeyStep = 16;
    private IPointer? _pointer;
    private double _startX;

    public DetailSplitter()
    {
        Background = Brushes.Transparent;
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
        Focusable = true;
        Child = new Border { Name = "line", HorizontalAlignment = HorizontalAlignment.Center };
    }

    /// <summary>A drag or a key press begins. What follows is counted from here, so that dragging back undoes it.</summary>
    public event Action? Started;
    /// <summary>To the left is negative.</summary>
    public event Action<double>? Moved;
    public event Action? Ended;
    public event Action? ResetWanted;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || TopLevel.GetTopLevel(this) is not { } window) return;
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            ResetWanted?.Invoke();
            return;
        }
        _pointer = e.Pointer;
        // Measured in the window, not in this control, which moves along.
        _startX = e.GetPosition(window).X;
        e.Pointer.Capture(this);
        PseudoClasses.Set(":dragging", true);
        Started?.Invoke();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pointer is not null && ReferenceEquals(e.Pointer, _pointer) && TopLevel.GetTopLevel(this) is { } window) Moved?.Invoke(e.GetPosition(window).X - _startX);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pointer is null || !ReferenceEquals(e.Pointer, _pointer)) return;
        e.Handled = true;
        EndDrag();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    private void EndDrag()
    {
        if (_pointer is not { } pointer) return;
        _pointer = null;
        PseudoClasses.Set(":dragging", false);
        if (ReferenceEquals(pointer.Captured, this)) pointer.Capture(null);
        Ended?.Invoke();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right)) return;
        e.Handled = true;
        Started?.Invoke();
        Moved?.Invoke(e.Key == Key.Left ? -KeyStep : KeyStep);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key is Key.Left or Key.Right) Ended?.Invoke();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(DetailSplitter owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Thumb;
    }
}
