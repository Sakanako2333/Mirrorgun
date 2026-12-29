using System.Diagnostics.CodeAnalysis;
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
    /// <summary>From the line to where it was taken hold of.</summary>
    private double _hold;
    /// <summary>The widths in the course of a drag, or while a key is held down, not rounded; null = none is going on.</summary>
    private double[]? _widths;
    /// <summary>What the columns needed when it began. Rows do not scroll by during a drag.</summary>
    private double[] _content = [];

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
        Begin(columns, line);
        _hold = e.GetPosition(line).X - Edge(_widths);
        e.Pointer.Capture(this);
        PseudoClasses.Set(":dragging", true);
    }

    private void Fit(ColumnLayout columns, ColumnsPanel line)
    {
        if (TopLevel.GetTopLevel(this) is { } window) columns.Resize(Column, ColumnsPanel.ContentWidths(window, columns)[(int)Column], line.Bounds.Width);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pointer is null || !ReferenceEquals(e.Pointer, _pointer) || Line is not { Columns: { } columns } line) return;
        // Measured in the header, not in this control, which moves along.
        Move(columns, line, widths => e.GetPosition(line).X - _hold - Edge(widths));
    }

    /// <summary>Where the line stands.</summary>
    private double Edge(double[] widths) => widths.Take((int)Column + 1).Sum();

    [MemberNotNull(nameof(_widths))]
    private void Begin(ColumnLayout columns, ColumnsPanel line)
    {
        _widths = columns.Measure(line.Bounds.Width);
        _content = ColumnsPanel.ContentWidths(TopLevel.GetTopLevel(this) ?? (Visual)line, columns);
    }

    private void Move(ColumnLayout columns, ColumnsPanel line, Func<double[], double> by)
    {
        // The list itself may have changed in the meantime.
        if (_widths is null || Math.Abs(_widths.Sum() - line.Bounds.Width) > 0.5) Begin(columns, line);
        _widths = columns.Drag(Column, by(_widths), _widths, _content, line.Bounds.Width);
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
        _widths = null;
        PseudoClasses.Set(":dragging", false);
        if (ReferenceEquals(pointer.Captured, this)) pointer.Capture(null);
        Line?.Columns?.Settle();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right) || Line is not { Columns: { } columns } line) return;
        e.Handled = true;
        // During a drag the mouse decides.
        if (_pointer is null) Move(columns, line, _ => e.Key == Key.Left ? -KeyStep : KeyStep);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (_pointer is not null || e.Key is not (Key.Left or Key.Right)) return;
        _widths = null;
        Line?.Columns?.Settle();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (_pointer is not null) return;
        _widths = null;
        Line?.Columns?.Settle();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(ColumnSplitter owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Thumb;
    }
}
