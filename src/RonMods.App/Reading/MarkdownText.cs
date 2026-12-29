using System.Text;
using Markdig;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace RonMods.App.Reading;

/// <summary>Markdown as it is read here. HTML has no meaning and stays the text that it is; nothing is ever loaded.</summary>
internal static class MarkdownText
{
    private const int PreviewSource = 8000;

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables().UseTaskLists().UseAutoLinks()
        .UseEmphasisExtras(Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Strikethrough)
        .DisableHtml().Build();

    public static bool IsMarkdown(string path) => Path.GetExtension(path).ToLowerInvariant() is ".md" or ".markdown";

    /// <exception cref="ArgumentException">Nested deeper than anybody writes by hand.</exception>
    public static MarkdownDocument Parse(string text) => Markdown.Parse(text, Pipeline);

    /// <summary>The words of the beginning without the marks, for the few lines beside the list.</summary>
    public static string Beginning(string text)
    {
        var source = text.Length > PreviewSource ? text[..PreviewSource] : text;
        try
        {
            var result = new StringBuilder();
            foreach (var leaf in Parse(source).Descendants<LeafBlock>())
            {
                if (leaf is LinkReferenceDefinition or ThematicBreakBlock) continue;
                result.Append(leaf.Inline is { } inline ? Words(inline) : leaf.Lines.ToString()).Append('\n');
            }
            return result.ToString();
        }
        catch (ArgumentException) { return source; }
    }

    public static string Words(ContainerInline inlines)
    {
        var result = new StringBuilder();
        foreach (var inline in inlines)
            result.Append(inline switch
            {
                LinkInline { IsImage: true } image => ImageWords(image),
                ContainerInline container => Words(container),
                _ => Leaf(inline),
            });
        return result.ToString();
    }

    public static string ImageWords(LinkInline image) => Words(image).Trim() is { Length: > 0 } words ? Trf($"[图片：{words}]") : Tr("[图片]");

    public static string Leaf(Inline inline) => inline switch
    {
        LiteralInline literal => literal.Content.ToString(),
        CodeInline code => code.Content,
        AutolinkInline auto => auto.Url,
        HtmlEntityInline entity => entity.Transcoded.ToString(),
        // Authors press Enter where a new line should begin; Markdown itself would join the lines.
        LineBreakInline => "\n",
        TaskList task => task.Checked ? "☑" : "☐",
        HtmlInline html => html.Tag,
        _ => string.Empty,
    };

    /// <summary>The address behind a link when it is a page that a browser may be sent to; null for files, mail, places in the text and the like.</summary>
    public static Uri? PageOf(string? address)
    {
        if (address is null or { Length: 0 or > 2048 } || !Uri.TryCreate(address, UriKind.Absolute, out var page)) return null;
        return page.Scheme is "http" or "https" && page.UserInfo.Length == 0 && page.Host.Length > 0 ? page : null;
    }

    /// <summary>The whole address for reading. A name with letters that only look like Latin ones shows as what it is (xn--…).</summary>
    public static string Shown(Uri page) => new UriBuilder(page) { Host = page.IdnHost }.Uri.AbsoluteUri;
}
