using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.VisualTree;
using RonMods.Contracts;

namespace RonMods.Tests.Shared;

/// <summary>What can go wrong in a window that was made for Chinese and shows English. Set RONMODS_LANG=en for the gallery.</summary>
internal static partial class EnglishCheck
{
    [GeneratedRegex(@"[\u3000-\u303f\u3400-\u9fff\uff01-\uff5e]")] private static partial Regex Cjk();
    [GeneratedRegex(@"[a-z”)}][.;:][A-Z“][a-z ]|\S  +\S|[ ][.,;:]( |$)|\b1 (mods|files|paks|groups|updates|changes|folders|archives)\b|^ ")] private static partial Regex Joined();

    public static IEnumerable<string> Problems(Window window)
    {
        if (!Language.IsEnglish) yield break;
        foreach (var block in window.GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0))
        {
            var text = block.Text ?? block.Inlines?.Text ?? string.Empty;
            if (text.Length == 0) continue;
            var shown = text.Length > 90 ? text[..90] + "…" : text;
            if (Cjk().IsMatch(text)) yield return $"Chinese: {shown}";
            if (Joined().Match(text) is { Success: true } joined) yield return $"pieces (“{joined.Value}”): {text}";
            if (block.TextLayout.TextLines.Any(l => l.HasCollapsed)) yield return $"cut: {shown}";
            else if (block.TextLayout.Width > block.Bounds.Width + 1.5) yield return $"too wide by {block.TextLayout.Width - block.Bounds.Width:0}: {shown}";
        }
    }

    public static void Report(string name, Window window)
    {
        foreach (var problem in Problems(window).Distinct()) Console.WriteLine($"  EN {name}: {problem.ReplaceLineEndings("\\n")}");
    }
}
