using Avalonia.Markup.Xaml;
using RonMods.Contracts;

namespace RonMods.Ui;

/// <summary><c>Text="{l:Tr '确定'}"</c>: <see cref="Language.Tr"/> for XAML.</summary>
public sealed class TrExtension(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Language.Tr(text);
}

/// <summary>Column widths that depend on the length of the words in a language.</summary>
public sealed class ColumnsExtension : MarkupExtension
{
    public string Zh { get; set; } = string.Empty;
    public string En { get; set; } = string.Empty;
    public override object ProvideValue(IServiceProvider serviceProvider) => Avalonia.Controls.ColumnDefinitions.Parse(Language.IsEnglish ? En : Zh);
}
