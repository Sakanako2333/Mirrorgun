using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using RonMods.App.ViewModels;

namespace RonMods.App;

/// <summary>
/// Lays out one line of the main list, the captions as well as the rows. Children say with Grid.Column where they belong;
/// a <see cref="ColumnSplitter"/> stands on the right edge of its column.
/// </summary>
public sealed class ColumnsPanel : Panel
{
    public static readonly StyledProperty<ColumnLayout?> ColumnsProperty = AvaloniaProperty.Register<ColumnsPanel, ColumnLayout?>(nameof(Columns));

    private ColumnLayout? _watched;

    static ColumnsPanel() => AffectsMeasure<ColumnsPanel>(ColumnsProperty);

    public ColumnLayout? Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ColumnsProperty && this.IsAttachedToVisualTree()) Watch(Columns);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Watch(Columns);
        InvalidateMeasure();
    }

    // The layout lives as long as the window; rows come and go.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Watch(null);
    }

    private void Watch(ColumnLayout? layout)
    {
        if (_watched is not null) _watched.Changed -= OnWidthsChanged;
        _watched = layout;
        if (_watched is not null) _watched.Changed += OnWidthsChanged;
    }

    // Arranging too: a child whose own size stays the same may still have to move.
    private void OnWidthsChanged()
    {
        InvalidateMeasure();
        InvalidateArrange();
    }

    /// <summary>What every column needs to show the longest of the lines that are on screen. The others are not there to be measured.</summary>
    public static double[] ContentWidths(Visual root, ColumnLayout columns)
    {
        var lines = root.GetVisualDescendants().OfType<ColumnsPanel>().Where(p => ReferenceEquals(p.Columns, columns) && p.IsEffectivelyVisible).ToList();
        // A little more, or the last letter is cut off where the text falls between two pixels.
        return [.. Enum.GetValues<ListColumn>().Select(c => Math.Ceiling(lines.Select(l => l.ContentWidth(c)).DefaultIfEmpty(0).Max()) + 4)];
    }

    /// <summary>What the column needs to show everything in this line.</summary>
    public double ContentWidth(ListColumn column)
    {
        var width = 0.0;
        foreach (var child in Children.Where(c => c is not ColumnSplitter && c.IsVisible && Grid.GetColumn(c) == (int)column))
        {
            child.Measure(Size.Infinity);
            width = Math.Max(width, child.DesiredSize.Width);
        }
        InvalidateMeasure();
        return width;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Columns is not { } columns) return default;
        var widths = columns.Measure(availableSize.Width);
        var height = 0.0;
        foreach (var child in Children)
        {
            // Out of sight is out of the way of the Tab key, too.
            if (child is ColumnSplitter) child.Focusable = widths[Grid.GetColumn(child)] > 0;
            child.Measure(new Size(child is ColumnSplitter ? ColumnSplitter.HitWidth : widths[Grid.GetColumn(child)], availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : widths.Sum(), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Columns is not { } columns) return finalSize;
        var widths = columns.Measure(finalSize.Width);
        foreach (var child in Children)
        {
            var column = Grid.GetColumn(child);
            if (widths[column] <= 0)
            {
                // Left out in a narrow list. Without room the text would be drawn over its neighbour.
                child.Arrange(new Rect(-10_000, 0, child.DesiredSize.Width, finalSize.Height));
                continue;
            }
            var left = widths.Take(column).Sum();
            child.Arrange(child is ColumnSplitter
                ? new Rect(left + widths[column] - Math.Floor(ColumnSplitter.HitWidth / 2), 0, ColumnSplitter.HitWidth, finalSize.Height)
                : new Rect(left, 0, widths[column], finalSize.Height));
        }
        return finalSize;
    }
}
