using RonMods.Contracts;
using RonMods.Nexus;

namespace RonMods.Online.Tests;

/// <summary>
/// The real way of a download, by hand: RONMODS_NEXUS_KEY is the developer's own key, RONMODS_NXM_LINK the address behind
/// "Mod Manager Download" on the page of a small file, copied within its few hours. Without them it is left out.
/// </summary>
public sealed class NexusDownloadTests : INexusLogins
{
    private static string? Key => Environment.GetEnvironmentVariable("RONMODS_NEXUS_KEY");

    public Task<NexusLogin?> GetAsync(CancellationToken ct) => Task.FromResult(Key is { Length: > 0 } key ? new NexusLogin(key, true, null) : null);

    [Fact(DisplayName = "用真实的 nxm 链接能下载")]
    public async Task A_real_link_works()
    {
        var text = Environment.GetEnvironmentVariable("RONMODS_NXM_LINK");
        Assert.SkipUnless(Key is { Length: > 0 } && text is { Length: > 0 }, "Needs RONMODS_NEXUS_KEY and RONMODS_NXM_LINK.");
        var downloads = new NexusDownloads(this);
        var link = downloads.ParseLink(text);
        Assert.NotNull(link);
        var folder = Directory.CreateTempSubdirectory("mirrorgun-online-").FullName;
        try { Assert.True(new FileInfo(await downloads.FetchAsync(link, folder, null, TestContext.Current.CancellationToken)).Length > 0); }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
