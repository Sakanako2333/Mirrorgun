using Avalonia;
using Avalonia.Controls;

namespace RonMods.App;

/// <summary>Children side by side at their own width. When there is not enough room, the widest give way first.</summary>
public sealed class FittingRow : Panel
{
    private const double Gap = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        var shown = Children.Where(c => c.IsVisible).ToList();
        foreach (var child in shown) child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        var room = availableSize.Width - Gap * Math.Max(0, shown.Count - 1);
        if (shown.Sum(c => c.DesiredSize.Width) > room)
        {
            // From the narrowest: whatever a child does not need of its share is left for the wider ones.
            var left = shown.Count;
            foreach (var child in shown.OrderBy(c => c.DesiredSize.Width).ToList())
            {
                var width = Math.Min(child.DesiredSize.Width, Math.Max(0, Math.Floor(room / left)));
                child.Measure(new Size(width, availableSize.Height));
                room -= width;
                left--;
            }
        }
        return new Size(Math.Min(availableSize.Width, shown.Sum(c => c.DesiredSize.Width) + Gap * Math.Max(0, shown.Count - 1)),
            shown.Select(c => c.DesiredSize.Height).DefaultIfEmpty().Max());
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var left = 0.0;
        foreach (var child in Children.Where(c => c.IsVisible))
        {
            child.Arrange(new Rect(left, 0, child.DesiredSize.Width, finalSize.Height));
            left += child.DesiredSize.Width + Gap;
        }
        return finalSize;
    }
}
