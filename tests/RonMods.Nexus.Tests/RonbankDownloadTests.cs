using System.Net;
using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Nexus.Tests;

/// <summary>What ronbank does not share with <see cref="Ue4ssDownloadTests"/>: which file it is, and what it is called.</summary>
public sealed class RonbankDownloadTests : IDisposable
{
    private static readonly byte[] Zip = [.. Enumerable.Range(0, 155_076).Select(i => (byte)(i * 11))];
    private static readonly string Sha = Convert.ToHexStringLower(SHA256.HashData(Zip));
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ronmods-ronbank-tests", Guid.NewGuid().ToString("N"));
    private readonly Server _server = new();

    public RonbankDownloadTests() => Directory.CreateDirectory(Path.Combine(_root, "program"));
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Server : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        public byte[] Answer { get; set; } = Zip;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Answer) });
        }
    }

    private sealed class Texts : IProgress<OperationProgress>
    {
        public List<string> All { get; } = [];
        public void Report(OperationProgress value) => All.Add(value.Message);
    }

    private static readonly ToolRelease Release = new("ronbank", "0.1.0", RonbankPaths.KnownFileName, RonbankPaths.KnownFileUrl, Sha, Zip.Length, IsKnown: true);

    private Task<string> Fetch(IProgress<OperationProgress>? progress = null) =>
        new RonbankDownload(_server, Path.Combine(_root, "program"), Sha, TimeSpan.FromSeconds(5)).FetchAsync(Release, Path.Combine(_root, "temp"), progress, TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_known_release_is_fetched_from_GitHub()
    {
        var progress = new Texts();
        var path = await Fetch(progress);
        Assert.Equal(Zip, File.ReadAllBytes(path));
        Assert.Equal("ronbank-loader-0.1.0.zip", Path.GetFileName(path));
        Assert.Equal(["https://github.com/nhorowitz570/RONBANK/releases/download/v0.1.0/ronbank-loader-0.1.0.zip"], _server.Asked);
        Assert.Contains("正在下载 ronbank…", progress.All);
    }

    [Fact]
    public async Task Another_file_or_a_much_too_big_one_is_refused()
    {
        foreach (var answer in new[] { [.. Zip, 0], new byte[(8 << 20) + 1] })
        {
            _server.Answer = answer;
            var error = (await Assert.ThrowsAsync<ManagerException>(() => Fetch())).Message;
            Assert.Contains("不一致", error);
            Assert.Contains("ronbank 没有下载成功", error);
            Assert.Contains("ronbank-loader-0.1.0.zip", error);
            Assert.DoesNotContain("UE4SS", error);
        }
    }

    [Fact]
    public async Task A_good_copy_beside_the_program_needs_no_connection()
    {
        File.WriteAllText(Path.Combine(_root, "program", Ue4ssPaths.KnownFileName), "another tool");
        File.WriteAllBytes(Path.Combine(_root, "program", RonbankPaths.KnownFileName), Zip);
        Assert.Equal(Zip, File.ReadAllBytes(await Fetch()));
        Assert.Empty(_server.Asked);
    }

    [Fact]
    public void The_address_the_name_and_the_checksum_are_of_one_release()
    {
        var release = RonbankPaths.KnownReleases[0];
        Assert.Equal(RonbankPaths.KnownFileName, $"ronbank-loader-{release.Version}.zip");
        Assert.EndsWith($"/v{release.Version}/{RonbankPaths.KnownFileName}", RonbankPaths.KnownFileUrl);
        Assert.Equal(64, release.ZipSha256.Length);
        _ = new RonbankDownload();
    }
}
