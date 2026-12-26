using RonMods.Contracts;

namespace RonMods.Nexus.Tests;

public sealed class LinkTests : NexusTest
{
    [Theory]
    [InlineData("https://www.nexusmods.com/readyornot/mods/123", 123, null)]
    [InlineData("  http://nexusmods.com/readyornot/mods/123/  \n", 123, null)]
    [InlineData("https://www.nexusmods.com/games/readyornot/mods/123", 123, null)]
    [InlineData("HTTPS://WWW.NexusMods.com/ReadyOrNot/Mods/123", 123, null)]
    [InlineData("https://www.nexusmods.com/readyornot/mods/123?tab=files&file_id=456", 123, 456L)]
    [InlineData("https://www.nexusmods.com/readyornot/mods/123?FILE_ID=456&tab=files&nmm=1#top", 123, 456L)]
    [InlineData("https://www.nexusmods.com/readyornot/mods/123/some/more?tab=posts", 123, null)]
    public void Reads_addresses_of_the_game(string text, int modId, long? fileId) =>
        Assert.Equal(new NexusLink(modId, fileId), NewClient().ParseLink(text));

    [Theory]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("www.nexusmods.com/readyornot/mods/123")]
    [InlineData("https://www.nexusmods.com/skyrim/mods/123")]
    [InlineData("https://www.nexusmods.com/readyornot/mods/")]
    [InlineData("https://www.nexusmods.com/readyornot/mods/0")]
    [InlineData("https://www.nexusmods.com/readyornot/mods/-5")]
    [InlineData("https://www.nexusmods.com/readyornot/mods/12a")]
    [InlineData("https://www.nexusmods.com/readyornot/mods/99999999999")]
    [InlineData("https://www.nexusmods.com/readyornot/mods/123?file_id=abc")]
    [InlineData("https://www.nexusmods.com/readyornot/mods/123?file_id=1&file_id=2")]
    [InlineData("https://www.nexusmods.com/readyornot/collections/123")]
    [InlineData("https://www.nexusmods.com.example.org/readyornot/mods/123")]
    [InlineData("https://user@www.nexusmods.com/readyornot/mods/123")]
    [InlineData("https://www.nexusmods.com:8080/readyornot/mods/123")]
    [InlineData("https://www.nexusmods.com/readyornot/mods/123 https://www.nexusmods.com/readyornot/mods/124")]
    [InlineData("nxm://readyornot/mods/123/files/456?key=a&expires=1")]
    [InlineData("file:///readyornot/mods/123")]
    public void Refuses_everything_else(string text) => Assert.Null(NewClient().ParseLink(text));

    [Fact]
    public void File_page_can_be_read_back()
    {
        var client = NewClient();
        Assert.Equal("https://www.nexusmods.com/readyornot/mods/5?tab=files", client.GetFilePage(5, null).AbsoluteUri);
        Assert.Equal("https://www.nexusmods.com/readyornot/mods/5?tab=files&file_id=7", client.GetFilePage(5, 7).AbsoluteUri);
        Assert.Equal(new NexusLink(5, 7), client.ParseLink(client.GetFilePage(5, 7).AbsoluteUri));
    }
}
