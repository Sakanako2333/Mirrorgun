using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using RonMods.App.ViewModels;

namespace RonMods.App;

/// <summary>
/// The line between two captions. Drag it, or use the left and right arrow keys, to give the columns on one side more room; a double
/// click fits the column before it to what is in it. The width is reported as settled once, when the button or the key is let go.
/// </summary>
public sealed class ColumnSplitter : Border
{
    /// <summary>Wider than the line that is drawn, so that it can be hit.</summary>
    public const double HitWidth = 9;
    private const double KeyStep = 8;

    private IPointer? _pointer;
    private double _startX;
    private double[] _start = [];
    /// <summary>The key that is held down, and how often it was counted: also one drag.</summary>
    private Key? _key;
    private int _keySteps;

    public ColumnSplitter()
    {
        Background = Brushes.Transparent;
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
        Focusable = true;
        Child = new Border { Name = "line", HorizontalAlignment = HorizontalAlignment.Center };
    }

    private ListColumn Column => (ListColumn)Grid.GetColumn(this);
    private ColumnsPanel? Line => Parent as ColumnsPanel;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Line is not { Columns: { } columns } line) return;
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            Fit(columns, line);
            columns.Settle();
            return;
        }
        _pointer = e.Pointer;
        _startX = e.GetPosition(line).X;
        _start = columns.Measure(line.Bounds.Width);
        e.Pointer.Capture(this);
        PseudoClasses.Set(":dragging", true);
    }

    /// <summary>As wide as the longest of the lines that are on screen. The others are not there to be measured.</summary>
    private void Fit(ColumnLayout columns, ColumnsPanel line)
    {
        if (TopLevel.GetTopLevel(this) is not { } window) return;
        var widest = window.GetVisualDescendants().OfType<ColumnsPanel>().Where(p => ReferenceEquals(p.Columns, columns) && p.IsEffectivelyVisible).Max(p => p.ContentWidth(Column));
        columns.Resize(Column, Math.Ceiling(widest) + 4, line.Bounds.Width);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pointer is null || !ReferenceEquals(e.Pointer, _pointer) || Line is not { Columns: { } columns } line) return;
        // Measured in the header, not in this control, which moves along.
        columns.Drag(Column, e.GetPosition(line).X - _startX, _start, line.Bounds.Width);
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
        Line?.Columns?.Settle();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right) || Line is not { Columns: { } columns } line) return;
        e.Handled = true;
        if (_key != e.Key) (_key, _keySteps, _start) = (e.Key, 0, columns.Measure(line.Bounds.Width));
        _keySteps++;
        columns.Drag(Column, (e.Key == Key.Left ? -KeyStep : KeyStep) * _keySteps, _start, line.Bounds.Width);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key is not (Key.Left or Key.Right)) return;
        _key = null;
        Line?.Columns?.Settle();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _key = null;
        if (_pointer is null) Line?.Columns?.Settle();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ColumnSplitter owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Thumb;
    }
}
