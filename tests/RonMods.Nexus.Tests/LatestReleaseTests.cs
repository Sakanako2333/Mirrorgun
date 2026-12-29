using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Nexus.Tests;

/// <summary>Answers like GitHub: what the newest release is, and its files.</summary>
internal sealed class GitHub : HttpMessageHandler
{
    public sealed record Asset(string Name, byte[] Content) { public string? Digest { get; init; } = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Content)); }

    public string Tag { get; set; } = "v4.0.0";
    public List<Asset> Assets { get; } = [];
    public bool IsPrerelease { get; set; }
    public string DownloadHost { get; set; } = "https://github.com";
    public List<string> Asked { get; } = [];
    public List<string> Agents { get; } = [];
    /// <summary>Runs first; null = the usual answer.</summary>
    public Func<string, CancellationToken, Task<HttpResponseMessage>?> Answer { get; set; } = (_, _) => null;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var address = request.RequestUri!.AbsoluteUri;
        Asked.Add(address);
        Agents.Add(request.Headers.UserAgent.ToString());
        if (Answer(address, ct) is { } own) return await own;
        if (address.StartsWith("https://api.github.com/", StringComparison.Ordinal)) return Of(new StringContent(Describe()));
        return Assets.FirstOrDefault(a => address.EndsWith("/" + a.Name, StringComparison.Ordinal)) is { } asset ? Of(new ByteArrayContent(asset.Content)) : new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    public static HttpResponseMessage Of(HttpContent content) => new(HttpStatusCode.OK) { Content = content };

    private string Describe() => JsonSerializer.Serialize(new
    {
        tag_name = Tag, name = "Release " + Tag, draft = false, prerelease = IsPrerelease, body = "what is new",
        assets = Assets.Select(a => new { name = a.Name, size = a.Content.Length, digest = a.Digest, browser_download_url = $"{DownloadHost}/owner/repo/releases/download/{Tag}/{a.Name}" }),
    });
}

public sealed class LatestReleaseTests : IDisposable
{
    private static readonly byte[] Known = [.. Enumerable.Range(0, 300_000).Select(i => (byte)(i * 7))];
    private static readonly byte[] New = [.. Enumerable.Range(0, 310_000).Select(i => (byte)(i * 13))];
    private static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ronmods-latest-tests", Guid.NewGuid().ToString("N"));
    private readonly GitHub _server = new();

    public LatestReleaseTests() => Directory.CreateDirectory(Path.Combine(_root, "program"));
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Temp => Path.Combine(_root, "temp");
    private string Beside(string name) => Path.Combine(_root, "program", name);
    private Ue4ssDownload Ue4ss(double silence = 5) => new(_server, Path.Combine(_root, "program"), Sha(Known), TimeSpan.FromSeconds(silence));
    private RonbankDownload Ronbank() => new(_server, Path.Combine(_root, "program"), Sha(Known), TimeSpan.FromSeconds(5));

    private void Has(string tag, params (string Name, byte[] Content)[] files)
    {
        _server.Tag = tag;
        _server.Assets.Clear();
        _server.Assets.AddRange(files.Select(f => new GitHub.Asset(f.Name, f.Content)));
    }

    [Fact]
    public async Task The_known_version_is_found_among_the_files_for_developers_and_fetched()
    {
        Has("v4.0.0", ("zDEV-UE4SS_v4.0.0.zip", New), ("zCustomGameConfigs.zip", New), ("UE4SS_v4.0.0.zip", Known), ("zMapGenBP.zip", New));
        var release = await Ue4ss().FindAsync(Ct);
        Assert.Equal(("UE4SS", "4.0.0", "UE4SS_v4.0.0.zip", Sha(Known), (long)Known.Length, true), (release.Name, release.Version, release.FileName, release.Sha256, release.Size, release.IsKnown));
        Assert.Equal(["https://api.github.com/repos/UE4SS-RE/RE-UE4SS/releases/latest"], _server.Asked);

        var path = await Ue4ss().FetchAsync(release, Temp, null, Ct);
        Assert.Equal("UE4SS_v4.0.0.zip", Path.GetFileName(path));
        Assert.Equal(Known, File.ReadAllBytes(path));
        Assert.All(_server.Agents, a => Assert.Matches(@"^Mirrorgun/[\d.]+$", a));
    }

    [Fact]
    public async Task A_newer_version_is_marked_as_one_that_nobody_tried()
    {
        Has("v4.1.0", ("UE4SS_v4.1.0.zip", New), ("zDEV-UE4SS_v4.1.0.zip", Known));
        var release = await Ue4ss().FindAsync(Ct);
        Assert.Equal(("4.1.0", false), (release.Version, release.IsKnown));
        Assert.Contains("4.1.0", release.Question());
        Assert.Equal(New, File.ReadAllBytes(await Ue4ss().FetchAsync(release, Temp, null, Ct)));

        Has("v0.2.0", ("ronbank-0.2.0.zip", Known), ("ronbank-loader-0.2.0.zip", New));
        release = await Ronbank().FindAsync(Ct);
        Assert.Equal(("ronbank", "0.2.0", "ronbank-loader-0.2.0.zip", false), (release.Name, release.Version, release.FileName, release.IsKnown));
        Assert.Equal("https://api.github.com/repos/nhorowitz570/RONBANK/releases/latest", _server.Asked[^1]);
    }

    /// <summary>Quietly taking the version this program knows would not be what the button says.</summary>
    [Fact]
    public async Task Whatever_is_missing_is_an_error_and_nothing_is_downloaded()
    {
        async Task Refused(string because, Action arrange)
        {
            Has("v4.1.0", ("UE4SS_v4.1.0.zip", New));
            (_server.IsPrerelease, _server.DownloadHost, _server.Answer) = (false, "https://github.com", (_, _) => null);
            arrange();
            _server.Asked.Clear();
            var error = (await Assert.ThrowsAsync<ManagerException>(() => Ue4ss(0.2).FindAsync(Ct))).Message;
            Assert.Contains(because, error);
            Assert.Contains(Ue4ssPaths.DownloadName, error);
            Assert.Contains("直接拖进来", error);
            Assert.All(_server.Asked, a => Assert.StartsWith("https://api.github.com/", a));
        }

        void Without(string? digest) => _server.Assets[0] = _server.Assets[0] with { Digest = digest };
        await Refused("校验值", () => Without(null));
        await Refused("校验值", () => Without("md5:0123"));
        await Refused("校验值", () => Without("sha256:0123"));
        await Refused("没有找到", () => Has("v4.1.0", ("zDEV-UE4SS_v4.1.0.zip", New), ("source.zip", New)));
        await Refused("没有找到", () => Has("v4.1.0"));
        await Refused("没有找到", () => Has("v4.1.0", ("UE4SS_v4.1.0-a.zip", New), ("UE4SS_v4.1.0-b.zip", Known)));
        await Refused("不是正式版", () => _server.IsPrerelease = true);
        await Refused("不是同一个文件", () => Has("v4.0.0", ("UE4SS_v4.0.0.zip", New)));
        await Refused("看不懂", () => _server.DownloadHost = "https://example.com");
        await Refused("看不懂", () => _server.Tag = "../../x");
        await Refused("看不懂", () => _server.Answer = (_, _) => Task.FromResult(GitHub.Of(new StringContent("<html>login</html>"))));
        await Refused("看不懂", () => _server.Answer = (_, _) => Task.FromResult(GitHub.Of(new StringContent("[]"))));
        await Refused("403", () => _server.Answer = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)));
        await Refused("连不上 GitHub", () => _server.Answer = (_, _) => throw new HttpRequestException("no route"));
        await Refused("没有回应", () => _server.Answer = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); });
    }

    [Fact]
    public async Task One_file_with_an_unusual_name_is_enough()
    {
        Has("v4.1.0", ("UE4SS_v4.1.0-hotfix.zip", New), ("zDEV-UE4SS_v4.1.0.zip", Known));
        Assert.Equal("UE4SS_v4.1.0-hotfix.zip", (await Ue4ss().FindAsync(Ct)).FileName);
    }

    [Fact]
    public async Task A_file_with_other_content_than_published_is_refused()
    {
        Has("v4.1.0", ("UE4SS_v4.1.0.zip", New));
        var release = await Ue4ss().FindAsync(Ct);
        foreach (var content in new[] { Known, [.. New, 1], [.. New[..^1], 0] })
        {
            _server.Assets[0] = new("UE4SS_v4.1.0.zip", content);
            var error = (await Assert.ThrowsAsync<ManagerException>(() => Ue4ss().FetchAsync(release, Temp, null, Ct))).Message;
            Assert.Contains("不一致", error);
        }
    }

    [Fact]
    public async Task The_known_file_beside_the_program_needs_no_connection()
    {
        _server.Answer = (_, _) => throw new HttpRequestException("no route");
        File.WriteAllBytes(Beside("UE4SS_v4.0.0.zip"), Known);
        File.WriteAllBytes(Beside("ronbank-loader-0.1.0.zip"), Known);
        var release = await Ue4ss().FindAsync(Ct);
        Assert.Equal(("4.0.0", true), (release.Version, release.IsKnown));
        Assert.Equal(Known, File.ReadAllBytes(await Ue4ss().FetchAsync(release, Temp, null, Ct)));
        Assert.Equal(Known, File.ReadAllBytes(await Ronbank().FetchAsync(await Ronbank().FindAsync(Ct), Temp, null, Ct)));
        Assert.Empty(_server.Asked);
        // Whoever checks for something newer must not be told that this is all there is.
        await Assert.ThrowsAsync<ManagerException>(() => Ue4ss().FindAsync(Ct, online: true));
        Assert.Single(_server.Asked);

        File.WriteAllText(Beside("UE4SS_v4.0.0.zip"), "something else");
        await Assert.ThrowsAsync<ManagerException>(() => Ue4ss().FindAsync(Ct));
    }

    /// <summary>GitHub can often be reached when its big files cannot. What the file must be is known by then.</summary>
    [Fact]
    public async Task A_newer_file_beside_the_program_is_not_downloaded_again()
    {
        Has("v4.1.0", ("UE4SS_v4.1.0.zip", New));
        File.WriteAllBytes(Beside("UE4SS_v4.1.0.zip"), New);
        var release = await Ue4ss().FindAsync(Ct);
        Assert.False(release.IsKnown);
        Assert.Equal(New, File.ReadAllBytes(await Ue4ss().FetchAsync(release, Temp, null, Ct)));
        Assert.Single(_server.Asked);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("nightly", true)]
    [InlineData("3.0.1", true)]
    [InlineData("3.9", true)]
    [InlineData("4.0.0", false)]
    [InlineData("4.0", false)]
    [InlineData("v4.0.0", false)]
    [InlineData("4.0.1-rc1", false)]
    [InlineData("4.10.0", false)]
    [InlineData("99999999999.0", true)]
    public void Only_a_version_that_is_certainly_not_older_needs_no_replacement(string? own, bool mayBeOlder) => Assert.Equal(mayBeOlder, ToolVersions.MayBeOlder(own, "4.0.0"));

    [Fact]
    public void The_ronbank_from_Nexus_is_newer_than_the_one_on_GitHub() =>
        Assert.False(ToolVersions.MayBeOlder(RonbankPaths.KnownReleases[1].Version, RonbankPaths.KnownReleases[0].Version));
}
