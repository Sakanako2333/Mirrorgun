using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Nexus.Tests;

public sealed class GitHubMirrorTests : IDisposable
{
    private static readonly byte[] Zip = [.. Enumerable.Range(0, 120_000).Select(i => (byte)(i * 17))];
    private static readonly string Sha = Convert.ToHexStringLower(SHA256.HashData(Zip));
    private static readonly string[] TestMirrors = ["https://mirror1.test/", "https://mirror2.test/"];
    private static readonly ToolRelease Ue4ssRelease = new("UE4SS", "4.0.0", Ue4ssPaths.KnownFileName, Ue4ssPaths.KnownFileUrl, Sha, Zip.Length, IsKnown: true);
    private static readonly ToolRelease RonbankRelease = new("ronbank", "0.1.0", RonbankPaths.KnownFileName, RonbankPaths.KnownFileUrl, Sha, Zip.Length, IsKnown: true);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ronmods-mirror-tests", Guid.NewGuid().ToString("N"));
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public GitHubMirrorTests() => Directory.CreateDirectory(Path.Combine(_root, "program"));
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch (IOException) { } }

    private string ProgramDir => Path.Combine(_root, "program");
    private string TempDir => Path.Combine(_root, "temp");

    private sealed class Router(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            return respond(request, ct);
        }
    }

    private sealed class ProgressLog : IProgress<OperationProgress>
    {
        public List<string> Messages { get; } = [];
        public void Report(OperationProgress value) => Messages.Add(value.Message);
    }

    // ---- URL validation & route planning ----

    [Theory]
    [InlineData(null, true, null)]
    [InlineData("", true, null)]
    [InlineData("   ", true, null)]
    [InlineData("https://gh-proxy.com", true, "https://gh-proxy.com/")]
    [InlineData("https://gh-proxy.com/", true, "https://gh-proxy.com/")]
    [InlineData("  https://mirror.example.com/proxy  ", true, "https://mirror.example.com/proxy/")]
    [InlineData("https://mirror.example.com:8443/gh", true, "https://mirror.example.com:8443/gh/")]
    [InlineData("http://gh-proxy.com/", false, null)]
    [InlineData("ftp://gh-proxy.com/", false, null)]
    [InlineData("file:///C:/mirror/", false, null)]
    [InlineData("https://user:pass@gh-proxy.com/", false, null)]
    [InlineData("https://gh-proxy.com/?url=", false, null)]
    [InlineData("https://gh-proxy.com/#frag", false, null)]
    [InlineData("https://github.com/", false, null)]
    [InlineData("https://api.github.com/", false, null)]
    [InlineData("https://mirror.example.com:0/", false, null)]
    [InlineData("not a url", false, null)]
    public void Custom_mirror_normalization_enforces_https_and_prefix_rules(string? raw, bool valid, string? expected)
    {
        var ok = GitHubMirrors.TryNormalizeMirror(raw, out var normalized, out var error);
        Assert.Equal(valid, ok);
        Assert.Equal(expected, normalized);
        if (valid) Assert.Null(error);
        else Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Too_long_custom_mirror_is_refused()
    {
        var huge = "https://mirror.example.com/" + new string('a', GitHubMirrors.MaxMirrorUrlLength);
        Assert.False(GitHubMirrors.TryNormalizeMirror(huge, out var normalized, out var error));
        Assert.Null(normalized);
        Assert.Contains("太长", error);
    }

    [Fact]
    public void Route_planning_respects_mode_custom_priority_and_host_boundaries()
    {
        var github = new Uri("https://github.com/UE4SS-RE/RE-UE4SS/releases/download/v4.0.0/UE4SS_v4.0.0.zip");
        var custom = "https://custom.test";

        var auto = GitHubMirrors.Plan(github, new(GitHubMirrorMode.Auto, custom), TestMirrors);
        Assert.Equal([null, "https://custom.test/", "https://mirror1.test/", "https://mirror2.test/"], auto.Select(r => r.MirrorPrefix));

        var mirrorFirst = GitHubMirrors.Plan(github, new(GitHubMirrorMode.MirrorFirst, custom), TestMirrors);
        Assert.Equal(["https://custom.test/", "https://mirror1.test/", "https://mirror2.test/", null], mirrorFirst.Select(r => r.MirrorPrefix));

        var directOnly = GitHubMirrors.Plan(github, new(GitHubMirrorMode.DirectOnly, custom), TestMirrors);
        Assert.Equal([null], directOnly.Select(r => r.MirrorPrefix));

        // Deduplicates when custom equals a built-in mirror.
        var dedup = GitHubMirrors.Plan(github, new(GitHubMirrorMode.Auto, "https://MIRROR1.test"), TestMirrors);
        Assert.Equal([null, "https://mirror1.test/", "https://mirror2.test/"], dedup.Select(r => r.MirrorPrefix));

        // Non-github.com hosts never use GitHub mirrors, even in MirrorFirst mode.
        foreach (var nonGithub in new[]
        {
            new Uri("https://api.github.com/repos/UE4SS-RE/RE-UE4SS/releases/latest"),
            new Uri("https://reshade.me/downloads/ReShade_Setup_6.9.1.exe"),
            new Uri("https://hub.test/releases/latest/download/update.json"),
            new Uri("http://github.com/owner/repo/releases/download/v1/a.zip"),
            new Uri("https://github.com:8443/owner/repo/releases/download/v1/a.zip"),
        })
        {
            var plan = GitHubMirrors.Plan(nonGithub, new(GitHubMirrorMode.MirrorFirst, custom), TestMirrors);
            Assert.Equal([null], plan.Select(r => r.MirrorPrefix));
        }
    }

    // ---- UE4SS & ronbank fallback ----

    [Fact]
    public async Task Direct_failure_falls_back_to_mirror_and_verifies_sha256()
    {
        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal)) throw new HttpRequestException("blocked");
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip) });
            throw new InvalidOperationException("Unexpected route: " + url);
        });
        var progress = new ProgressLog();
        var downloader = new Ue4ssDownload(router, ProgramDir, Sha, TimeSpan.FromSeconds(5), () => new(GitHubMirrorMode.Auto), TestMirrors);

        var path = await downloader.FetchAsync(Ue4ssRelease, TempDir, progress, Ct);

        Assert.Equal(Zip, File.ReadAllBytes(path));
        Assert.Equal([Ue4ssPaths.KnownFileUrl, "https://mirror1.test/" + Ue4ssPaths.KnownFileUrl], router.Asked);
        Assert.Contains("正在通过镜像下载 UE4SS…", progress.Messages);
        Assert.Equal([path], Directory.GetFiles(TempDir));
    }

    [Fact]
    public async Task Tampered_or_oversized_mirror_is_discarded_and_next_mirror_succeeds()
    {
        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>tampered</html>") });
            if (url.StartsWith("https://mirror2.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip) });
            throw new InvalidOperationException("Unexpected route: " + url);
        });
        var downloader = new RonbankDownload(router, ProgramDir, Sha, TimeSpan.FromSeconds(5), () => new(GitHubMirrorMode.Auto), TestMirrors);

        var path = await downloader.FetchAsync(RonbankRelease, TempDir, null, Ct);

        Assert.Equal(Zip, File.ReadAllBytes(path));
        Assert.Equal([RonbankPaths.KnownFileUrl, "https://mirror1.test/" + RonbankPaths.KnownFileUrl, "https://mirror2.test/" + RonbankPaths.KnownFileUrl], router.Asked);
        Assert.Equal([path], Directory.GetFiles(TempDir));
    }

    [Fact]
    public async Task Mirror_first_tries_custom_then_builtin_then_falls_back_to_direct()
    {
        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });
        var downloader = new Ue4ssDownload(router, ProgramDir, Sha, TimeSpan.FromSeconds(5),
            () => new(GitHubMirrorMode.MirrorFirst, "https://custom.test"), TestMirrors);

        var path = await downloader.FetchAsync(Ue4ssRelease, TempDir, null, Ct);

        Assert.Equal(Zip, File.ReadAllBytes(path));
        Assert.Equal(
        [
            "https://custom.test/" + Ue4ssPaths.KnownFileUrl,
            "https://mirror1.test/" + Ue4ssPaths.KnownFileUrl,
            "https://mirror2.test/" + Ue4ssPaths.KnownFileUrl,
            Ue4ssPaths.KnownFileUrl,
        ], router.Asked);
    }

    [Fact]
    public async Task Direct_only_mode_never_contacts_any_mirror()
    {
        var router = new Router((_, _) => throw new HttpRequestException("offline"));
        var downloader = new Ue4ssDownload(router, ProgramDir, Sha, TimeSpan.FromSeconds(5), () => new(GitHubMirrorMode.DirectOnly, "https://custom.test"), TestMirrors);

        var error = await Assert.ThrowsAsync<ManagerException>(() => downloader.FetchAsync(Ue4ssRelease, TempDir, null, Ct));

        Assert.Contains("连不上 GitHub", error.Message);
        Assert.Equal([Ue4ssPaths.KnownFileUrl], router.Asked);
    }

    [Fact]
    public async Task User_cancellation_stops_immediately_without_trying_mirrors()
    {
        using var cts = new CancellationTokenSource();
        var router = new Router(async (_, ct) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        });
        var downloader = new Ue4ssDownload(router, ProgramDir, Sha, TimeSpan.FromSeconds(5), () => new(GitHubMirrorMode.Auto), TestMirrors);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => downloader.FetchAsync(Ue4ssRelease, TempDir, null, cts.Token));
        Assert.Single(router.Asked);
        Assert.Empty(Directory.GetFiles(TempDir));
    }

    [Fact]
    public async Task Https_to_http_downgrade_redirect_from_mirror_is_rejected_and_falls_back()
    {
        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
            {
                var downgraded = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Zip),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://downgraded.evil/file.zip"),
                };
                return Task.FromResult(downgraded);
            }
            if (url.StartsWith("https://mirror2.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip) });
            throw new HttpRequestException("blocked");
        });
        var downloader = new Ue4ssDownload(router, ProgramDir, Sha, TimeSpan.FromSeconds(5), () => new(GitHubMirrorMode.MirrorFirst), TestMirrors);

        var path = await downloader.FetchAsync(Ue4ssRelease, TempDir, null, Ct);

        Assert.Equal(Zip, File.ReadAllBytes(path));
        Assert.Equal(["https://mirror1.test/" + Ue4ssPaths.KnownFileUrl, "https://mirror2.test/" + Ue4ssPaths.KnownFileUrl], router.Asked);
    }

    [Fact]
    public async Task Latest_release_api_lookup_never_uses_mirrors_even_in_mirror_first_mode()
    {
        var router = new Router((_, _) => throw new HttpRequestException("api unreachable"));
        var downloader = new Ue4ssDownload(router, ProgramDir, Sha, TimeSpan.FromSeconds(5),
            () => new(GitHubMirrorMode.MirrorFirst, "https://custom.test"), TestMirrors);

        var error = await Assert.ThrowsAsync<ManagerException>(() => downloader.FindAsync(Ct, online: true));

        Assert.Contains("连不上 GitHub", error.Message);
        Assert.Equal(["https://api.github.com/repos/UE4SS-RE/RE-UE4SS/releases/latest"], router.Asked);
    }

    // ---- ReShade shaders & installer ----

    private static byte[] TextOf(string path) => Encoding.UTF8.GetBytes("shader:" + path);
    private static string ShaOf(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[] PackArchive(params (string Path, byte[] Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var data = zip.CreateEntry("repo-commit/" + path).Open();
                data.Write(content);
            }
        }
        return stream.ToArray();
    }

    [Fact]
    public async Task Reshade_standard_shaders_fall_back_when_mirror_returns_html_or_tampered_file()
    {
        ReShadeStandardFile[] standard =
        [
            new("Shaders/ReShade.fxh", TextOf("Shaders/ReShade.fxh").Length, ShaOf(TextOf("Shaders/ReShade.fxh"))),
            new("Textures/lut.png", TextOf("Textures/lut.png").Length, ShaOf(TextOf("Textures/lut.png"))),
        ];
        var tamperedLut = TextOf("Textures/lut.png");
        tamperedLut[0] ^= 0xFF;

        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://custom.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>proxy error</html>") });
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(PackArchive(("Shaders/ReShade.fxh", TextOf("Shaders/ReShade.fxh")), ("Textures/lut.png", tamperedLut))),
                });
            if (url.StartsWith("https://mirror2.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(PackArchive(("Shaders/ReShade.fxh", TextOf("Shaders/ReShade.fxh")), ("Textures/lut.png", TextOf("Textures/lut.png")))),
                });
            throw new HttpRequestException("blocked");
        });

        var setup = new ReShadeSetup(router, ProgramDir, "", "", TimeSpan.FromSeconds(5), standard,
            () => new(GitHubMirrorMode.MirrorFirst, "https://custom.test/"), TestMirrors);

        var result = await setup.FetchStandardAsync(TempDir, null, Ct);

        Assert.Equal(TextOf("Textures/lut.png"), File.ReadAllBytes(Path.Combine(result, "Textures", "lut.png")));
        Assert.Equal([result], Directory.GetFileSystemEntries(TempDir));
        Assert.Equal(
        [
            "https://custom.test/" + ReShadePaths.StandardUrl,
            "https://mirror1.test/" + ReShadePaths.StandardUrl,
            "https://mirror2.test/" + ReShadePaths.StandardUrl,
        ], router.Asked);
    }

    [Fact]
    public async Task Reshade_installer_on_reshade_me_never_uses_github_mirrors()
    {
        var router = new Router((_, _) => throw new HttpRequestException("offline"));
        var setup = new ReShadeSetup(router, ProgramDir, ShaOf([1]), ShaOf([1]), TimeSpan.FromSeconds(5), null,
            () => new(GitHubMirrorMode.MirrorFirst, "https://custom.test/"), TestMirrors);

        var error = await Assert.ThrowsAsync<ManagerException>(() => setup.FetchAsync(TempDir, null, Ct));

        Assert.Contains("reshade.me", error.Message);
        Assert.Equal([ReShadePaths.DownloadUrl], router.Asked);
    }

    private sealed class ResettingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("reset", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw new IOException("reset", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset));
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Mid_stream_socket_reset_and_silence_timeout_fall_back_to_next_route()
    {
        var router = new Router(async (req, ct) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ResettingStream()) };
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
            {
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException();
            }
            if (url.StartsWith("https://mirror2.test/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip) };
            throw new InvalidOperationException("Unexpected route: " + url);
        });
        var downloader = new Ue4ssDownload(router, ProgramDir, Sha, TimeSpan.FromMilliseconds(150), () => new(GitHubMirrorMode.Auto), TestMirrors);

        var path = await downloader.FetchAsync(Ue4ssRelease, TempDir, null, Ct);

        Assert.Equal(Zip, File.ReadAllBytes(path));
        Assert.Equal([Ue4ssPaths.KnownFileUrl, "https://mirror1.test/" + Ue4ssPaths.KnownFileUrl, "https://mirror2.test/" + Ue4ssPaths.KnownFileUrl], router.Asked);
    }

    [Fact]
    public async Task Reshade_shader_package_falls_back_when_first_mirror_has_wrong_hash()
    {
        var shader = TextOf("Shaders/Tint.fx");
        var badShader = shader.ToArray();
        badShader[0] ^= 0xFF;
        var package = new ReShadePackage("tint", "Tint", "someone/tint", new string('b', 40), 500,
            [new ReShadePackageFile("Shaders/Tint.fx", "Shaders/Tint/Tint.fx", shader.Length, ShaOf(shader))]);

        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(PackArchive(("Shaders/Tint.fx", badShader))) });
            if (url.StartsWith("https://mirror2.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(PackArchive(("Shaders/Tint.fx", shader))) });
            throw new InvalidOperationException("Unexpected route: " + url);
        });

        var setup = new ReShadeSetup(router, ProgramDir, "", "", TimeSpan.FromSeconds(5), null, () => new(GitHubMirrorMode.Auto), TestMirrors);
        var result = await setup.FetchPackageAsync(package, TempDir, null, Ct);

        Assert.Equal(shader, File.ReadAllBytes(Path.Combine(result, "Shaders", "Tint", "Tint.fx")));
        Assert.Equal([package.Url, "https://mirror1.test/" + package.Url, "https://mirror2.test/" + package.Url], router.Asked);
    }

    private sealed class PlainEofStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("tls eof");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw new IOException("tls eof");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Plain_tls_eof_io_exception_without_socket_inner_falls_back()
    {
        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new PlainEofStream()) });
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip) });
            throw new InvalidOperationException("Unexpected route: " + url);
        });
        var downloader = new Ue4ssDownload(router, ProgramDir, Sha, TimeSpan.FromSeconds(5), () => new(GitHubMirrorMode.Auto), TestMirrors);

        var path = await downloader.FetchAsync(Ue4ssRelease, TempDir, null, Ct);

        Assert.Equal(Zip, File.ReadAllBytes(path));
        Assert.Equal([Ue4ssPaths.KnownFileUrl, "https://mirror1.test/" + Ue4ssPaths.KnownFileUrl], router.Asked);
    }
}
