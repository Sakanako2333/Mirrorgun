using RonMods.Contracts;
using RonMods.Library;

namespace RonMods.Library.Tests;

public class FolderNameTests
{
    private static string Create(string name, string? archive = null, int? nexus = null, params string[] taken) =>
        FolderNames.Create(name, new ModSource(archive, null, nexus, null, null), Guid.Parse("0123abcd-0000-0000-0000-000000000000"),
            c => taken.Contains(c, StringComparer.OrdinalIgnoreCase));

    [Theory]
    [InlineData("Better Guns", "Better-Guns")]
    [InlineData("  M4A1 -- Block II (v2.1)  ", "M4A1-Block-II-v2.1")]
    [InlineData("Café Müller", "Cafe-Muller")]
    [InlineData("a/b\\c:d*e?f", "a-b-c-d-e-f")]
    [InlineData("...hidden...", "hidden")]
    [InlineData("CON", "mod-CON")]
    [InlineData("aux.pak", "mod-aux.pak")]
    public void Name_with_latin_text_becomes_a_safe_ascii_folder(string name, string expected) => Assert.Equal(expected, Create(name));

    [Fact]
    public void Chinese_only_name_falls_back_to_archive_name_then_nexus_id_then_mod_id()
    {
        Assert.Equal("Realistic-Ballistics-1234-1-0", Create("真实弹道", "C:\\Downloads\\Realistic Ballistics-1234-1-0.zip"));
        Assert.Equal("nexus-4321", Create("真实弹道", "真实弹道.zip", nexus: 4321));
        Assert.Equal("mod-0123abcd", Create("真实弹道", "真实弹道.zip"));
        // Two stray characters are not a usable name either.
        Assert.Equal("mod-0123abcd", Create("真实弹道 v2"));
    }

    [Fact]
    public void Long_names_are_cut_to_40_and_stay_valid()
    {
        var name = Create(new string('a', 39) + ". trailing words that do not fit");
        Assert.True(name.Length <= FolderNames.MaxLength);
        Assert.True(FolderNames.IsValid(name));
        Assert.False(name.EndsWith('.'));
    }

    [Fact]
    public void Taken_names_get_a_number_and_case_does_not_make_them_different()
    {
        Assert.Equal("Better-Guns-2", Create("Better Guns", taken: "better-guns"));
        Assert.Equal("Better-Guns-3", Create("Better Guns", taken: ["BETTER-GUNS", "Better-Guns-2"]));
        var longName = new string('x', 60);
        var numbered = Create(longName, taken: new string('x', 40));
        Assert.Equal(40, numbered.Length);
        Assert.EndsWith("-2", numbered);
    }

    [Theory]
    [InlineData("Better-Guns", true)]
    [InlineData("a", true)]
    [InlineData("", false)]
    [InlineData("..", false)]
    [InlineData("a/b", false)]
    [InlineData("a\\b", false)]
    [InlineData("name.", false)]
    [InlineData(".hidden", false)]
    [InlineData("真实弹道", false)]
    [InlineData("has space", false)]
    [InlineData("NUL", false)]
    [InlineData("com1.txt", false)]
    [InlineData("C:", false)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false)]
    public void Only_short_plain_names_are_accepted_from_files(string name, bool valid) => Assert.Equal(valid, FolderNames.IsValid(name));
}
