using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace RonMods.Contracts;

/// <summary>
/// The texts of the program are written in Chinese where they are used; <see cref="Tr"/> and <see cref="Trf"/> look up
/// the English ones in Texts/en/*.json by the Chinese text. The language is chosen once, before the first window:
/// texts already shown do not change. tools/texts finds texts without <c>Tr</c> and without a translation.
/// </summary>
public static class Language
{
    public const string Chinese = "zh", EnglishCode = "en";
    private static IReadOnlyDictionary<string, string>? _english;
    private static readonly ConcurrentDictionary<string, bool> Unknown = new(StringComparer.Ordinal);

    static Language() => Use(Environment.GetEnvironmentVariable("RONMODS_LANG"));

    public static bool IsEnglish => _english is not null;

    /// <summary>Texts asked for that have no translation; they were shown in Chinese.</summary>
    public static IReadOnlyCollection<string> Missing => Unknown.Keys.ToArray();

    /// <summary>"zh", "en", or null for the language of the system: Chinese on a Chinese one, English on every other.</summary>
    public static string FromSystem => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == Chinese ? Chinese : EnglishCode;

    /// <param name="code">"en" is English, everything else Chinese.</param>
    public static void Use(string? code) => _english = code == EnglishCode ? _english ?? Load() : null;

    /// <summary>A fixed text. Braces stay as they are, for a StringFormat in XAML.</summary>
    public static string Tr(string text) => _english is null ? text : Find(text) ?? text;

    /// <summary>A text with values in it: <c>Trf($"共 {n} 个")</c> has the key "共 {0} 个".</summary>
    public static string Trf(TranslatedText text) => _english is null ? text.ToString() : Find(text.Key) is { } found ? Fill(found, text.Values) : text.ToString();

    /// <summary>The same with the culture for numbers and dates.</summary>
    public static string Trf(IFormatProvider culture, [InterpolatedStringHandlerArgument(nameof(culture))] TranslatedText text) => Trf(text);

    private static string? Find(string key)
    {
        if (_english!.TryGetValue(key, out var found)) return found;
        Unknown.TryAdd(key, true);
        return null;
    }

    /// <summary>Adds a sentence to a message. English needs a space between them, Chinese does not.</summary>
    public static string Append(string before, string text) =>
        IsEnglish && before.Length > 0 && text.Length > 0 && !char.IsWhiteSpace(before[^1]) && !char.IsWhiteSpace(text[0]) ? $"{before} {text}" : before + text;

    /// <summary><c>{0}</c> is a value, <c>{0|file|files}</c> the first word when the value is 1 and the second otherwise, <c>{{</c> a brace.</summary>
    internal static string Fill(string template, IReadOnlyList<string> values)
    {
        if (template.AsSpan().IndexOfAny('{', '}') < 0) return template;
        var result = new StringBuilder(template.Length + 32);
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c is not ('{' or '}')) { result.Append(c); continue; }
            if (i + 1 < template.Length && template[i + 1] == c) { result.Append(c); i++; continue; }
            var end = template.IndexOf('}', i);
            var parts = template[(i + 1)..end].Split('|');
            var value = values[int.Parse(parts[0], CultureInfo.InvariantCulture)];
            result.Append(parts.Length == 1 ? value : value == "1" ? parts[1] : parts[2]);
            i = end;
        }
        return result.ToString();
    }

    private static Dictionary<string, string> Load()
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal);
        var assembly = typeof(Language).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("en.", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            foreach (var (key, value) in JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!) all[key] = value;
        }
        return all;
    }
}

/// <summary>Collects an interpolated string both as finished Chinese text and as key with separate values.</summary>
[InterpolatedStringHandler]
public sealed class TranslatedText(int literalLength, int formattedCount, IFormatProvider? culture = null)
{
    private readonly StringBuilder _text = new(literalLength + 16 * formattedCount), _key = new(literalLength + 4 * formattedCount);
    private readonly List<string> _values = new(formattedCount);

    internal string Key => _key.ToString();
    internal IReadOnlyList<string> Values => _values;

    public void AppendLiteral(string value)
    {
        _text.Append(value);
        _key.Append(value.Replace("{", "{{").Replace("}", "}}"));
    }

    public void AppendFormatted<T>(T value) => AppendFormatted(value, 0, null);
    public void AppendFormatted<T>(T value, string? format) => AppendFormatted(value, 0, format);
    public void AppendFormatted<T>(T value, int alignment) => AppendFormatted(value, alignment, null);

    public void AppendFormatted<T>(T value, int alignment, string? format)
    {
        var text = (value is IFormattable f ? f.ToString(format, culture) : value?.ToString()) ?? string.Empty;
        if (alignment != 0) text = alignment > 0 ? text.PadLeft(alignment) : text.PadRight(-alignment);
        _text.Append(text);
        _key.Append(CultureInfo.InvariantCulture, $"{{{_values.Count}}}");
        _values.Add(text);
    }

    public override string ToString() => _text.ToString();
}
