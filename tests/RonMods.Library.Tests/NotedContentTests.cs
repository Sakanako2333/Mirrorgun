using RonMods.Contracts;

namespace RonMods.Library.Tests;

/// <summary>What is noted about the files of a mod decides whether the only other copy may be deleted.</summary>
public sealed class NotedContentTests : Sandbox
{
    private static uint Crc(string content)
    {
        var crc = new Crc32();
        crc.Append(System.Text.Encoding.UTF8.GetBytes(content));
        return crc.Value;
    }

    private (ModStore Store, ModPackage Mod, ModFile Pak, string Path) Noted(uint? crc)
    {
        var store = Open();
        var mod = Add(store, "One", content: "pak-data");
        var pak = mod.Files.Single(f => f.LibraryPath == "a.pak");
        store.NoteContent(mod, crc is { } known ? new Dictionary<string, uint> { ["a.pak"] = known } : new Dictionary<string, uint>());
        return (store, mod, pak, store.GetSourcePath(mod, pak));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Other_content_of_the_same_size_is_noticed_and_the_right_one_is_good_again(bool restart)
    {
        var (store, mod, pak, path) = Noted(Crc("pak-data"));
        if (restart) { store.Dispose(); store = Open(); }
        Assert.True(store.HasNotedContent(mod, pak, TestContext.Current.CancellationToken));
        File.WriteAllText(path, "PAK-data");
        Assert.False(store.HasNotedContent(mod, pak, TestContext.Current.CancellationToken));
        File.WriteAllText(path, "pak-data-and-more");
        Assert.False(store.HasNotedContent(mod, pak, TestContext.Current.CancellationToken));
        File.WriteAllText(path, "pak-data");
        Assert.True(store.HasNotedContent(mod, pak, TestContext.Current.CancellationToken));
        File.Delete(path);
        Assert.False(store.HasNotedContent(mod, pak, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void One_that_cannot_be_read_is_not_good()
    {
        var (store, mod, pak, path) = Noted(Crc("pak-data"));
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            if (OperatingSystem.IsWindows()) Assert.False(store.HasNotedContent(mod, pak, TestContext.Current.CancellationToken));
        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(path, UnixFileMode.None);
        Assert.False(store.HasNotedContent(mod, pak, TestContext.Current.CancellationToken));
    }

    /// <summary>An archive need not say it. Then it is as before: only the size counts.</summary>
    [Fact]
    public void Without_a_checksum_the_size_counts()
    {
        var (store, mod, pak, path) = Noted(null);
        File.WriteAllText(path, "PAK-data");
        Assert.True(store.HasNotedContent(mod, pak, TestContext.Current.CancellationToken));
        File.WriteAllText(path, "short");
        Assert.False(store.HasNotedContent(mod, pak, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("forgotten")]
    [InlineData("damaged")]
    [InlineData("another mod")]
    public void Nothing_noted_is_not_the_same_as_good(string why)
    {
        var (store, mod, pak, _) = Noted(Crc("pak-data"));
        var note = Assert.Single(Directory.GetFiles(Data("migrated")));
        if (why == "forgotten")
        {
            store.ForgetNotedContent();
            Assert.False(Directory.Exists(Data("migrated")));
        }
        else if (why == "damaged")
        {
            File.WriteAllText(note, "{ \"format\": 1, \"files\": [");
            store = Open();
        }
        else
        {
            mod = Add(store, "Two");
            pak = mod.Files.Single(f => f.LibraryPath == "a.pak");
        }
        Assert.Null(store.HasNotedContent(mod, pak, TestContext.Current.CancellationToken));
    }

    /// <summary>The choices of every profile are brought along right after the update. That fails when another window has changed the profiles, and then they are gone.</summary>
    [Fact]
    public void A_mod_is_not_replaced_when_the_profiles_were_changed_elsewhere()
    {
        var store = Open();
        var mod = Add(store, "One");
        var other = Open();
        other.CreateProfile("From the other window", null);
        var (folder, files) = Stage(store, ("a.pak", "newer"));
        Assert.Throws<IOException>(() => store.ReplaceMod(mod.Id, folder, "2.0", NoSource, files));
        Assert.Equal("pak-data", File.ReadAllText(store.GetSourcePath(mod, mod.Files.Single(f => f.LibraryPath == "a.pak"))));
        Assert.Equal("1.0", Assert.Single(Open().Mods).Version);
    }
}
