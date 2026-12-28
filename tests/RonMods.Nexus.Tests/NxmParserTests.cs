using RonMods.Contracts;

namespace RonMods.Nexus.Tests;

public sealed class NxmParserTests
{
    [Fact]
    public void The_link_of_the_button_is_read()
    {
        var link = NxmParser.Parse("nxm://readyornot/mods/3160/files/34567?key=aB-c_9&expires=1798500000&user_id=42");
        Assert.Equal(new NxmLink(3160, 34567, "aB-c_9", 1798500000, 42), link);
        Assert.Equal(link, NxmParser.Parse("  NXM://ReadyOrNot/Mods/3160/Files/34567/?user_id=42&placement=mod_page&position=3&expires=1798500000&key=aB-c_9 "));
        Assert.Equal("a+b/c=", NxmParser.Parse("nxm://readyornot/mods/1/files/2?key=a%2Bb%2Fc%3D&expires=5")!.Key);
    }

    [Fact]
    public void Premium_members_need_no_key_and_half_of_it_is_worth_nothing()
    {
        Assert.Equal(new NxmLink(1, 2, null, null, null), NxmParser.Parse("nxm://readyornot/mods/1/files/2"));
        Assert.Equal(new NxmLink(1, 2, null, null, 7), NxmParser.Parse("nxm://readyornot/mods/1/files/2?key=abc&user_id=7"));
        Assert.Equal(new NxmLink(1, 2, null, null, null), NxmParser.Parse("nxm://readyornot/mods/1/files/2?expires=5"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nxm://skyrimspecialedition/mods/1/files/2?key=a&expires=5")]
    [InlineData("nxm://readyornot/collections/abc/revisions/3")]
    [InlineData("nxm://oauth/callback?code=abc")]
    [InlineData("nxm://premium")]
    [InlineData("https://readyornot/mods/1/files/2")]
    [InlineData("nxm://readyornot/mods/1")]
    [InlineData("nxm://readyornot/mods/1/files/2/more")]
    [InlineData("nxm://readyornot/mods/0/files/2")]
    [InlineData("nxm://readyornot/mods/-1/files/2")]
    [InlineData("nxm://readyornot/mods/1/files/2x")]
    [InlineData("nxm://readyornot/mods/99999999999/files/2")]
    [InlineData("nxm://readyornot/mods/1/files/../../../evil")]
    [InlineData("nxm://someone@readyornot/mods/1/files/2")]
    [InlineData("nxm://readyornot:81/mods/1/files/2")]
    [InlineData("nxm://readyornot/mods/1/files/2?key=a b&expires=5")]
    [InlineData("nxm://readyornot/mods/1/files/2?key=a%0D%0Ab&expires=5")]
    [InlineData("nxm://readyornot/mods/1/files/2?key=a&key=b&expires=5")]
    [InlineData("nxm://readyornot/mods/1/files/2?key=a&expires=soon")]
    [InlineData("nxm://readyornot/mods/1/files/2?user_id=1&user_id=2")]
    public void Anything_else_is_not_ours(string? text) => Assert.Null(NxmParser.Parse(text));

    [Fact]
    public void Endless_links_are_not_read() =>
        Assert.Null(NxmParser.Parse("nxm://readyornot/mods/1/files/2?expires=5&key=" + new string('a', 300)));
}
