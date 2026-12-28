using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class NexusDownloadTests : TestBase
{
    private static readonly NxmLink Link = new(111, 222, "key", 5, 7);
    private string Folder => Path.Combine(W.Root, "nexus");

    private async Task<ModPackage> Import(string path)
    {
        await using var session = await M.BeginImportAsync([path], Ct);
        return await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
    }

    [Fact]
    public async Task What_was_downloaded_is_linked_to_its_page_and_file()
    {
        await Start();
        (W.Analyzer.NexusId, W.Analyzer.NexusVersion) = (111, "1.0");
        var path = await M.DownloadFromNexusAsync(Link, null, Ct);
        var mod = await Import(path);
        Assert.Equal((111, 222L, "1.0"), (mod.Source.NexusModId, mod.Source.NexusFileId, mod.Source.NexusVersion));

        // The name says something else: what was read from it belongs to another page.
        W.Analyzer.NexusId = 999;
        var second = await Import(await M.DownloadFromNexusAsync(Link with { FileId = 333 }, null, Ct));
        Assert.Equal((111, 333L, (string?)null), (second.Source.NexusModId, second.Source.NexusFileId, second.Source.NexusVersion));
    }

    [Fact]
    public async Task The_file_stays_until_it_is_discarded_and_only_our_own_can_be()
    {
        await Start();
        var path = await M.DownloadFromNexusAsync(Link, null, Ct);
        await Import(path);
        Assert.True(File.Exists(path));
        var foreign = W.Archive("foreign.zip", ("b.pak", "x"));
        M.DiscardDownload(foreign);
        Assert.True(File.Exists(foreign));
        M.DiscardDownload(path);
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
        // Dropped in by hand from now on, it is a file like any other.
        W.Analyzer.NexusId = null;
        Assert.Null((await Import(foreign)).Source.NexusModId);
    }

    [Fact]
    public async Task Forgotten_downloads_go_after_a_week()
    {
        await Start();
        var (old, recent) = (Directory.CreateDirectory(Path.Combine(Folder, "1-1")), Directory.CreateDirectory(Path.Combine(Folder, "1-2")));
        old.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-8);
        recent.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-6);
        await M.DownloadFromNexusAsync(Link, null, Ct);
        Assert.Equal(["1-2", "111-222"], Directory.GetDirectories(Folder).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task What_Nexus_says_reaches_the_player()
    {
        await Start();
        Assert.NotNull(M.ParseDownloadLink("ours"));
        Assert.Null(M.ParseDownloadLink("other"));
        W.DownloadFailure = new NexusException(NexusError.LinkExpired, "链接已经过期");
        Assert.Equal("链接已经过期", (await Assert.ThrowsAsync<ManagerException>(() => M.DownloadFromNexusAsync(Link, null, Ct))).Message);
    }
}
