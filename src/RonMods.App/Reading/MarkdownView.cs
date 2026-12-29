using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace RonMods.App.Reading;

/// <summary>Shows Markdown with its headings, lists and tables. What cannot be laid out is shown as it was written, never left out.</summary>
public sealed class MarkdownView : Decorator
{
    /// <summary>Far more than any guide has. Every part is a control of its own, so an endless one would make the window stand still.</summary>
    private const int MaxParts = 4000;
    private const double Line = 22;

    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<MarkdownView, string?>(nameof(Text));
    /// <summary>Gets the <see cref="Uri"/> of a link that was clicked.</summary>
    public static readonly StyledProperty<ICommand?> LinkCommandProperty = AvaloniaProperty.Register<MarkdownView, ICommand?>(nameof(LinkCommand));

    private int _parts;
    private string _source = string.Empty;

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public ICommand? LinkCommand { get => GetValue(LinkCommandProperty); set => SetValue(LinkCommandProperty, value); }

    /// <summary>The text was too much or too tangled and is shown as it was written.</summary>
    internal bool IsPlain { get; private set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty) Show(Text ?? string.Empty);
    }

    private void Show(string text)
    {
        (_source, _parts, IsPlain) = (text, 0, false);
        if (text.Length == 0) { Child = null; return; }
        try { Child = Blocks(MarkdownText.Parse(text), 12); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            IsPlain = true;
            Child = Plain(text);
        }
    }

    private static SelectableTextBlock Plain(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = Line };

    private StackPanel Blocks(IEnumerable<Block> blocks, double spacing)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var block in blocks)
            if (Of(block) is { } control) panel.Children.Add(control);
        return panel;
    }

    private Control? Of(Block block)
    {
        if (++_parts > MaxParts) throw new InvalidOperationException("Too many parts.");
        return block switch
        {
            LinkReferenceDefinitionGroup or LinkReferenceDefinition => null,
            HeadingBlock heading => Heading(heading),
            ParagraphBlock paragraph => Words(paragraph.Inline),
            ListBlock list => List(list),
            QuoteBlock quote => Framed(Blocks(quote, 8), new Thickness(3, 0, 0, 0), new Thickness(12, 2, 0, 2), null),
            Table table => TableOf(table),
            CodeBlock code => Code(code.Lines.ToString()),
            ThematicBreakBlock => Framed(null, new Thickness(0, 1, 0, 0), default, null),
            _ => Plain(block.Span is { Start: >= 0, IsEmpty: false } span && span.End < _source.Length ? _source.Substring(span.Start, span.Length) : string.Empty),
        };
    }

    private LinkTextBlock Heading(HeadingBlock heading)
    {
        var text = Words(heading.Inline);
        text.FontSize = heading.Level switch { 1 => 22, 2 => 18, 3 => 16, _ => 14 };
        text.LineHeight = Math.Round(text.FontSize * 1.5);
        text.FontWeight = FontWeight.SemiBold;
        // Nearer to what it stands over than to what is before it.
        text.Margin = new Thickness(0, heading.Level <= 2 ? 10 : 4, 0, heading.Level <= 2 ? -2 : -6);
        return text;
    }

    private StackPanel List(ListBlock list)
    {
        var panel = new StackPanel { Spacing = list.IsLoose ? 8 : 3 };
        var number = int.TryParse(list.OrderedStart, out var first) ? first : 1;
        foreach (var item in list.OfType<ListItemBlock>())
        {
            var isTask = item.Count > 0 && item[0] is ParagraphBlock { Inline.FirstChild: Markdig.Extensions.TaskLists.TaskList };
            var line = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto) { MinWidth = isTask ? 0 : 24 }, new ColumnDefinition(GridLength.Star)] };
            if (!isTask)
                line.Children.Add(new TextBlock { Text = list.IsOrdered ? $"{number}{list.OrderedDelimiter}" : "•", LineHeight = Line, Margin = new Thickness(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top });
            number++;
            var content = Blocks(item, list.IsLoose ? 8 : 3);
            Grid.SetColumn(content, 1);
            line.Children.Add(content);
            panel.Children.Add(line);
        }
        return panel;
    }

    private Border Code(string text)
    {
        var block = Plain(text);
        block.FontSize = 13;
        block.LineHeight = 20;
        block[!TextBlock.FontFamilyProperty] = new DynamicResourceExtension("MonoFont");
        return Framed(block, new Thickness(1), new Thickness(12, 8), "RaisedBrush");
    }

    private Border TableOf(Table table)
    {
        var rows = table.OfType<TableRow>().ToList();
        var columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        var grid = new Grid();
        for (var c = 0; c < columns; c++)
        {
            // Long cells get more of the room, but no column all of it.
            var longest = rows.Where(r => r.Count > c).Max(r => r[c].Descendants<LiteralInline>().Sum(l => l.Content.Length));
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(Math.Clamp(longest, 6, 40), GridUnitType.Star)));
        }
        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < rows[r].Count; c++)
            {
                if (rows[r][c] is not TableCell cell) continue;
                var content = Blocks(cell, 4);
                if (rows[r].IsHeader) TextElement.SetFontWeight(content, FontWeight.SemiBold);
                var frame = Framed(content, new Thickness(c == 0 ? 0 : 1, r == 0 ? 0 : 1, 0, 0), new Thickness(10, 5), rows[r].IsHeader ? "RaisedBrush" : null);
                frame.CornerRadius = default;
                Grid.SetRow(frame, r);
                Grid.SetColumn(frame, c);
                grid.Children.Add(frame);
            }
        }
        var whole = Framed(grid, new Thickness(1), default, null);
        whole.ClipToBounds = true;
        return whole;
    }

    private static Border Framed(Control? child, Thickness lines, Thickness padding, string? ground)
    {
        var frame = new Border { Child = child, BorderThickness = lines, Padding = padding, CornerRadius = new CornerRadius(lines.IsUniform ? 4 : 0) };
        frame[!Border.BorderBrushProperty] = new DynamicResourceExtension("LineBrush");
        if (ground is not null) frame[!Border.BackgroundProperty] = new DynamicResourceExtension(ground);
        return frame;
    }

    // ---- words -----------------------------------------------------------------------------------------------

    private LinkTextBlock Words(ContainerInline? inlines)
    {
        var block = new LinkTextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = Line, Opened = page => { if (LinkCommand?.CanExecute(page) == true) LinkCommand.Execute(page); } };
        var length = 0;
        if (inlines is not null) Add(block, inlines, default, ref length);
        return block;
    }

    private readonly record struct Look(bool Bold, bool Italic, bool Struck, Uri? Page);

    private void Add(LinkTextBlock block, ContainerInline inlines, Look look, ref int length)
    {
        foreach (var inline in inlines)
        {
            if (++_parts > MaxParts * 10) throw new InvalidOperationException("Too many parts.");
            switch (inline)
            {
                case LinkInline { IsImage: true } image:
                    Put(block, MarkdownText.ImageWords(image), look with { Italic = true }, false, ref length);
                    break;
                case LinkInline link:
                    Add(block, link, look with { Page = MarkdownText.PageOf(link.Url) }, ref length);
                    break;
                case AutolinkInline auto:
                    Put(block, auto.Url, look with { Page = auto.IsEmail ? null : MarkdownText.PageOf(auto.Url) }, false, ref length);
                    break;
                case EmphasisInline { DelimiterChar: '~' } struck:
                    Add(block, struck, look with { Struck = true }, ref length);
                    break;
                case EmphasisInline emphasis:
                    Add(block, emphasis, emphasis.DelimiterCount >= 2 ? look with { Bold = true } : look with { Italic = true }, ref length);
                    break;
                case ContainerInline container:
                    Add(block, container, look, ref length);
                    break;
                default:
                    Put(block, MarkdownText.Leaf(inline), look, inline is CodeInline, ref length);
                    break;
            }
        }
    }

    private static void Put(LinkTextBlock block, string text, Look look, bool code, ref int length)
    {
        if (text.Length == 0) return;
        var run = new Run(text);
        if (look.Bold) run.FontWeight = FontWeight.Bold;
        if (look.Italic) run.FontStyle = FontStyle.Italic;
        if (look.Struck) run.TextDecorations = TextDecorations.Strikethrough;
        if (code)
        {
            run[!TextElement.FontFamilyProperty] = new DynamicResourceExtension("MonoFont");
            run[!TextElement.BackgroundProperty] = new DynamicResourceExtension("RaisedBrush");
        }
        if (look.Page is { } page)
        {
            run[!TextElement.ForegroundProperty] = new DynamicResourceExtension("AccentBrush");
            run.TextDecorations = TextDecorations.Underline;
            block.Links.Add((length, length + text.Length, page));
        }
        (block.Inlines ??= []).Add(run);
        length += text.Length;
    }
}
