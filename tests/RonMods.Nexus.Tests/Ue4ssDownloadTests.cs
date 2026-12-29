using System.Net;
using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Nexus.Tests;

public sealed class Ue4ssDownloadTests : IDisposable
{
    private static readonly byte[] Zip = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7))];
    private static readonly string Sha = Convert.ToHexStringLower(SHA256.HashData(Zip));
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ronmods-ue4ss-tests", Guid.NewGuid().ToString("N"));
    private readonly Server _server = new();

    public Ue4ssDownloadTests() => Directory.CreateDirectory(Path.Combine(_root, "program"));
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Server : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        public Func<CancellationToken, Task<HttpResponseMessage>> Answer { get; set; } = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip) });
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Asked.Add(request.RequestUri!.AbsoluteUri); return Answer(ct); }
    }

    // What LatestReleaseTests has GitHub say.
    private static readonly ToolRelease Release = new("UE4SS", "4.0.0", Ue4ssPaths.KnownFileName, Ue4ssPaths.KnownFileUrl, Sha, Zip.Length, IsKnown: true);

    private Task<string> Fetch(CancellationToken? ct = null, IProgress<OperationProgress>? progress = null, double silence = 5) =>
        new Ue4ssDownload(_server, Path.Combine(_root, "program"), Sha, TimeSpan.FromSeconds(silence)).FetchAsync(Release, Path.Combine(_root, "temp"), progress, ct ?? TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_official_file_is_fetched_and_checked()
    {
        var path = await Fetch();
        Assert.Equal(Zip, File.ReadAllBytes(path));
        Assert.Equal("UE4SS_v4.0.0.zip", Path.GetFileName(path));
        Assert.Equal(["https://github.com/UE4SS-RE/RE-UE4SS/releases/download/v4.0.0/UE4SS_v4.0.0.zip"], _server.Asked);
    }

    [Fact]
    public async Task Any_other_file_is_refused()
    {
        _server.Answer = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>login</html>") });
        Assert.Contains("不一致", (await Assert.ThrowsAsync<ManagerException>(() => Fetch())).Message);
    }

    [Fact]
    public async Task Not_reaching_GitHub_is_said_in_plain_words_and_soon()
    {
        _server.Answer = _ => throw new HttpRequestException("no route");
        Assert.Contains("连不上 GitHub", (await Assert.ThrowsAsync<ManagerException>(() => Fetch())).Message);
        _server.Answer = async ct => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); };
        var error = await Assert.ThrowsAsync<ManagerException>(() => Fetch(silence: 0.1));
        Assert.Contains("没有回应", error.Message);
        Assert.Contains("UE4SS_v4.0.0.zip", error.Message);
        using var cancel = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Fetch(cancel.Token));
    }

    [Fact]
    public async Task A_good_copy_beside_the_program_needs_no_connection_and_a_wrong_one_is_ignored()
    {
        var beside = Path.Combine(_root, "program", Ue4ssPaths.KnownFileName);
        File.WriteAllBytes(beside, Zip);
        Assert.Equal(Zip, File.ReadAllBytes(await Fetch()));
        Assert.Empty(_server.Asked);
        File.WriteAllText(beside, "something else");
        await Fetch();
        Assert.Single(_server.Asked);
    }

    [Fact]
    public void The_address_the_name_and_the_checksum_are_of_one_release()
    {
        var release = Ue4ssPaths.KnownReleases[0];
        Assert.Equal(Ue4ssPaths.KnownFileName, $"UE4SS_v{release.Version}.zip");
        Assert.EndsWith($"/v{release.Version}/{Ue4ssPaths.KnownFileName}", Ue4ssPaths.KnownFileUrl);
        Assert.Equal(64, release.ZipSha256!.Length);
    }
}
