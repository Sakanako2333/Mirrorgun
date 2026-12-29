using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace RonMods.App.Reading;

/// <summary>Text that can be selected, some parts of which are links. The links are plain text to the layout, so that long ones wrap like the rest.</summary>
internal sealed class LinkTextBlock : SelectableTextBlock
{
    private static readonly Cursor Hand = new(StandardCursorType.Hand), Beam = new(StandardCursorType.Ibeam);
    private Uri? _pressed;

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    public List<(int Start, int End, Uri Page)> Links { get; } = [];
    public Action<Uri>? Opened { get; set; }

    internal Uri? LinkAt(Point point)
    {
        if (Links.Count == 0) return null;
        var hit = TextLayout.HitTestPoint(point - new Point(Padding.Left, Padding.Top));
        return hit.IsInside ? Links.FirstOrDefault(l => hit.TextPosition >= l.Start && hit.TextPosition < l.End).Page : null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? LinkAt(e.GetPosition(this)) : null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Links.Count > 0) Cursor = LinkAt(e.GetPosition(this)) is null ? Beam : Hand;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var pressed = _pressed;
        _pressed = null;
        // Whoever drags over a link wants its words, not its page.
        if (pressed is not null && SelectionStart == SelectionEnd && pressed == LinkAt(e.GetPosition(this))) Opened?.Invoke(pressed);
    }
}
