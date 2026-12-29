using System.Globalization;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Library.Tests;

/// <summary>The other tests run in Chinese, the default. These never switch the language, which is one for the whole process.</summary>
public sealed class LanguageTests : Sandbox
{
    [Theory]
    [InlineData("{0} {0|file|files}", "1", "1 file")]
    [InlineData("{0} {0|file|files}", "0", "0 files")]
    [InlineData("{0} {0|file|files}", "1,234", "1,234 files")]
    [InlineData("a {{b}} {0}", "{1}", "a {b} {1}")]
    [InlineData("nothing", "x", "nothing")]
    public void Translations_are_filled_in(string template, string value, string expected) => Assert.Equal(expected, Language.Fill(template, [value]));

    [Fact]
    public void The_chinese_text_is_what_the_interpolated_string_would_be()
    {
        var (n, size, name, nothing) = (1234, 1.5, "a{b}", (string?)null);
        Assert.Equal($"共 {n:N0} 个 {{x}} {size,8:F2}|{name,-6}|{nothing}", Language.Trf($"共 {n:N0} 个 {{x}} {size,8:F2}|{name,-6}|{nothing}"));
        Assert.Equal("1,5", Language.Trf(CultureInfo.GetCultureInfo("de-DE"), $"{size}"));
        var parts = new TranslatedText(0, 0);
        parts.AppendLiteral("共 {"); parts.AppendFormatted(n, "N0"); parts.AppendLiteral("}"); parts.AppendFormatted(name);
        Assert.Equal("共 {{{0}}}{1}", parts.Key);
    }

    [Fact]
    public void Every_translation_can_be_filled_in()
    {
        var assembly = typeof(Language).Assembly;
        var values = Enumerable.Range(0, 20).Select(i => $"<{i}>").ToArray();
        foreach (var file in assembly.GetManifestResourceNames().Where(n => n.StartsWith("en.", StringComparison.Ordinal)))
            foreach (var (key, text) in JsonSerializer.Deserialize<Dictionary<string, string>>(assembly.GetManifestResourceStream(file)!)!)
                Assert.False(string.IsNullOrEmpty(Language.Fill(text, values)), key);
    }

    [Fact]
    public void The_language_is_kept_and_can_be_read_before_the_store_is_opened()
    {
        Assert.Null(ModStore.ReadLanguage(Paths.DataRoot));
        var store = Open();
        Assert.Null(ModStore.ReadLanguage(Paths.DataRoot));
        store.SaveSettings(store.Settings with { Language = "en" });
        Assert.Equal("en", ModStore.ReadLanguage(Paths.DataRoot));
        Assert.Equal("en", Open().Settings.Language);
        File.WriteAllText(Data("settings.json"), "{ broken");
        Assert.Null(ModStore.ReadLanguage(Paths.DataRoot));
    }

    [Fact]
    public void How_the_window_looks_is_kept()
    {
        Assert.Null(ModStore.ReadTheme(Paths.DataRoot));
        Assert.Null(ModStore.ReadWindow(Paths.DataRoot));
        var store = Open();
        store.SaveSettings(store.Settings with { Theme = "dark", HighestPriorityFirst = true, ColumnWidths = new Dictionary<string, double> { ["name"] = 212.5 } });
        Assert.Equal("dark", ModStore.ReadTheme(Paths.DataRoot));
        var again = Open().Settings;
        Assert.Equal(("dark", true, 212.5), (again.Theme, again.HighestPriorityFirst, again.ColumnWidths!["name"]));
    }
}
