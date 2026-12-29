using System.Text;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

/// <summary>One document of the selected mod. There is always the whole text; the narrow panel shows <see cref="Preview"/>.</summary>
/// <param name="Title">What the list of documents shows: the path as far as it differs from the others, and the language.</param>
public sealed record DocumentViewModel(string Title, string Path, string Text, string Preview)
{
    private const int MaxPreview = 700;

    /// <summary>What of it is not shown here, and why; empty when all of it is. The button to open the file stands beside this.</summary>
    public string Missing { get; init; } = string.Empty;
    public bool IsCut => Missing.Length > 0;
    /// <summary>Has marks for headings, lists and the like, see <see cref="Reading.MarkdownView"/>.</summary>
    public bool IsMarkdown => Text.Length > 0 && Reading.MarkdownText.IsMarkdown(Path);
    public bool HasText => Text.Length > 0 || Preview.Length > 0;

    public static IReadOnlyList<DocumentViewModel> Of(IReadOnlyList<ModDocument> documents)
    {
        // Most archives have one folder around everything, which tells nothing.
        var common = documents.Count == 0 ? 0 : documents[0].Path.LastIndexOf('/') + 1;
        while (common > 0 && !documents.All(d => d.Path.StartsWith(documents[0].Path[..common], StringComparison.OrdinalIgnoreCase)))
            common = common < 2 ? 0 : documents[0].Path.LastIndexOf('/', common - 2) + 1;
        return [.. documents.Select(d =>
        {
            var name = d.Path[common..];
            var title = documents.Count > 1 && d.Language is { } language ? Trf($"{name}（{ModLanguage.DisplayName(language)}）") : name;
            if (documents.Count > 1) title += d.Limit != DocumentLimit.None ? Tr("（没有显示）") : d.Shortened ? Tr("（没有显示完）") : string.Empty;
            return new DocumentViewModel(title, d.Path, d.Shortened ? d.Text + Tr("\n\n（太长了，后面的没有显示。）") : d.Text, Beginning(Reading.MarkdownText.IsMarkdown(d.Path) ? Reading.MarkdownText.Beginning(d.Text) : d.Text))
            {
                Missing = d.Limit switch
                {
                    DocumentLimit.TooLarge => Trf($"“{name}”超过 1 MB，这里不显示。"),
                    DocumentLimit.TooMany => Trf($"这里最多显示 {ModDocuments.MaxCount} 份说明，“{name}”没有显示。"),
                    _ => d.Shortened ? Trf($"“{name}”太长，这里只显示前面的部分。") : string.Empty,
                },
            };
        })];
    }

    /// <summary>The first lines that say something: guides like to start with a frame of ==== and empty lines.</summary>
    private static string Beginning(string text)
    {
        var result = new StringBuilder();
        foreach (var part in text.AsSpan().EnumerateLines())
        {
            var line = part.Trim();
            var says = false;
            foreach (var c in line) says |= char.IsLetterOrDigit(c);
            if (!says) continue;
            if (result.Length > 0) result.Append('\n');
            result.Append(line);
            if (result.Length > MaxPreview) break;
        }
        return result.ToString();
    }
}
