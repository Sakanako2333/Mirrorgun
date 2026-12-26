using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;

namespace RonMods.Dialogs.Tests;

internal static class DevTools
{
    /// <summary>Lists Fluent theme resources whose key matches the pattern, with their dark and light values.</summary>
    public static int Keys(string pattern)
    {
        var regex = new Regex(pattern);
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestApp));
        session.Dispatch(() =>
        {
            var keys = new SortedSet<string>(StringComparer.Ordinal);
            Walk(Application.Current!.Styles[0], keys, 0);
            foreach (var key in keys.Where(k => regex.IsMatch(k)))
            {
                Application.Current.TryGetResource(key, ThemeVariant.Dark, out var dark);
                Application.Current.TryGetResource(key, ThemeVariant.Light, out var light);
                Console.WriteLine($"{key,-58} D: {Show(dark),-34} L: {Show(light)}");
            }
        }, CancellationToken.None).GetAwaiter().GetResult();
        return 0;
    }

    private static void Walk(object? node, SortedSet<string> keys, int depth)
    {
        if (node is null || depth > 12) return;
        switch (node)
        {
            case IResourceDictionary dictionary:
                foreach (var key in dictionary.Keys) keys.Add(key as string ?? "{" + key + "}");
                foreach (var merged in dictionary.MergedDictionaries) Walk(merged, keys, depth + 1);
                foreach (var themed in dictionary.ThemeDictionaries.Values) Walk(themed, keys, depth + 1);
                break;
            case Styles styles:
                Walk(styles.Resources, keys, depth + 1);
                foreach (var child in styles) Walk(child, keys, depth + 1);
                break;
            case StyleBase style:
                Walk(style.Resources, keys, depth + 1);
                foreach (var child in style.Children) Walk(child, keys, depth + 1);
                break;
            case ResourceInclude include:
                Walk(include.Loaded, keys, depth + 1);
                break;
        }
    }

    private static string Show(object? value) => value switch
    {
        ISolidColorBrush brush => $"brush {brush.Color} op={brush.Opacity}",
        Color color => $"color {color}",
        null => "null",
        _ => value.GetType().Name + " " + value,
    };
}
