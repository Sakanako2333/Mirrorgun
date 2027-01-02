using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Updates.Tests;

public sealed class UpdateMirrorTests : IDisposable
{
    private const string GitHubReleases = "https://github.com/Sakanako2333/Mirrorgun/releases";
    private static readonly string[] TestMirrors = ["https://mirror1.test/", "https://mirror2.test/"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ronmods-update-mirrors", Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private string Data => Path.Combine(_root, "data");
    private string Folder => Path.Combine(_root, "program");
    private string PublicKey => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public UpdateMirrorTests()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "Mirrorgun.exe"), "program 1.8.0");
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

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

    private (byte[] Json, byte[] Signature, byte[] Zip) MakeRelease(string version, ECDsa? signKey = null, byte[]? exeInZip = null)
    {
        var exe = Encoding.UTF8.GetBytes("program " + version);
        byte[] json = [], sig = [], zip = [];
        foreach (var size in new long[] { 0, -1 })
        {
            var all = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version,
                size = exe.Length,
                sha256 = Convert.ToHexStringLower(SHA256.HashData(exe)),
                packageSize = size < 0 ? zip.Length : size,
                notesZh = "更新说明",
                notesEn = "Release notes",
            });
            var signature = Encoding.ASCII.GetBytes(Convert.ToBase64String((signKey ?? _key).SignData(all, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)));
            (json, sig) = (all, signature);
            if (size < 0) break;
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, data) in new[] { ("Mirrorgun.exe", exeInZip ?? exe), ("update.json", all), ("update.json.sig", signature) })
                {
                    using var entry = archive.CreateEntry("Mirrorgun/" + name).Open();
                    entry.Write(data);
                }
            }
            zip = stream.ToArray();
        }
        return (json, sig, zip);
    }

    private ProgramUpdates CreateUpdates(HttpMessageHandler handler, Func<GitHubMirrorOptions> options, string address = GitHubReleases) =>
        new(Data, Folder, UpdateStart.Nothing, handler, address, PublicKey, Version.Parse("1.8.0"), TimeProvider.System, TimeSpan.FromMilliseconds(400), options, TestMirrors);

    [Fact]
    public async Task Check_falls_back_to_mirror_and_rejects_forged_signature_on_first_mirror()
    {
        var valid = MakeRelease("1.8.1");
        var forged = MakeRelease("1.8.1", signKey: _otherKey);

        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal)) throw new HttpRequestException("blocked");
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
            {
                var body = url.EndsWith(".sig", StringComparison.Ordinal) ? forged.Signature : forged.Json;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
            }
            if (url.StartsWith("https://mirror2.test/", StringComparison.Ordinal))
            {
                var body = url.EndsWith(".sig", StringComparison.Ordinal) ? valid.Signature : valid.Json;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
            }
            throw new InvalidOperationException("Unexpected URL: " + url);
        });

        var updates = CreateUpdates(router, () => new(GitHubMirrorMode.Auto));
        var found = await updates.CheckAsync(Ct);

        Assert.Equal("1.8.1", found?.Version);
        Assert.Contains("https://github.com/Sakanako2333/Mirrorgun/releases/latest/download/update.json", router.Asked);
        Assert.Contains("https://mirror1.test/https://github.com/Sakanako2333/Mirrorgun/releases/latest/download/update.json", router.Asked);
        Assert.Contains("https://mirror2.test/https://github.com/Sakanako2333/Mirrorgun/releases/latest/download/update.json", router.Asked);
    }

    [Fact]
    public async Task Download_falls_back_when_first_mirror_has_tampered_exe_inside_zip()
    {
        var valid = MakeRelease("1.8.1");
        var tampered = MakeRelease("1.8.1", exeInZip: Encoding.UTF8.GetBytes("evil exe"));

        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("/update.json", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid.Json) });
            if (url.EndsWith("/update.json.sig", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid.Signature) });
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(tampered.Zip) });
            if (url.StartsWith("https://mirror2.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid.Zip) });
            throw new InvalidOperationException("Unexpected URL: " + url);
        });

        var progress = new ProgressLog();
        var updates = CreateUpdates(router, () => new(GitHubMirrorMode.Auto));
        await updates.CheckAsync(Ct);
        var ready = await updates.DownloadAsync(progress, Ct);

        Assert.Equal("1.8.1", ready.Version);
        Assert.Equal("1.8.1", updates.Ready?.Version);
        Assert.Contains("正在通过镜像下载新版本 1.8.1…", progress.Messages);
    }

    [Fact]
    public async Task Mirror_first_uses_custom_mirror_first_and_direct_only_never_uses_mirrors()
    {
        var valid = MakeRelease("1.8.1");
        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://custom.test/", StringComparison.Ordinal))
            {
                var body = url.EndsWith(".sig", StringComparison.Ordinal) ? valid.Signature : valid.Json;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
            }
            throw new HttpRequestException("blocked");
        });

        var mirrorFirst = CreateUpdates(router, () => new(GitHubMirrorMode.MirrorFirst, "https://custom.test"));
        Assert.Equal("1.8.1", (await mirrorFirst.CheckAsync(Ct))?.Version);
        Assert.All(router.Asked, url => Assert.StartsWith("https://custom.test/", url));

        router.Asked.Clear();
        var directOnly = CreateUpdates(router, () => new(GitHubMirrorMode.DirectOnly, "https://custom.test"));
        await Assert.ThrowsAsync<ManagerException>(() => directOnly.CheckAsync(Ct));
        Assert.Equal([$"{GitHubReleases}/latest/download/update.json"], router.Asked);
    }

    [Fact]
    public async Task Custom_update_host_override_is_never_wrapped_by_github_mirrors()
    {
        var router = new Router((_, _) => throw new HttpRequestException("offline"));
        var updates = CreateUpdates(router, () => new(GitHubMirrorMode.MirrorFirst, "https://custom.test"), address: "https://staging.example.test/releases");

        await Assert.ThrowsAsync<ManagerException>(() => updates.CheckAsync(Ct));
        Assert.Equal(["https://staging.example.test/releases/latest/download/update.json"], router.Asked);
    }

    [Fact]
    public async Task Check_cancellation_stops_immediately_without_trying_mirrors()
    {
        using var cts = new CancellationTokenSource();
        var router = new Router(async (_, ct) =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        });
        var updates = CreateUpdates(router, () => new(GitHubMirrorMode.Auto));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updates.CheckAsync(cts.Token));
        Assert.Single(router.Asked);
    }

    [Fact]
    public async Task Https_downgrade_redirect_is_refused_and_falls_back()
    {
        var valid = MakeRelease("1.8.1");
        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(valid.Json),
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://downgraded.evil/update.json"),
                });
            }
            if (url.StartsWith("https://mirror2.test/", StringComparison.Ordinal))
            {
                var body = url.EndsWith(".sig", StringComparison.Ordinal) ? valid.Signature : valid.Json;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
            }
            throw new HttpRequestException("blocked");
        });

        var updates = CreateUpdates(router, () => new(GitHubMirrorMode.MirrorFirst));
        Assert.Equal("1.8.1", (await updates.CheckAsync(Ct))?.Version);
        Assert.Contains("https://mirror1.test/https://github.com/Sakanako2333/Mirrorgun/releases/latest/download/update.json", router.Asked);
        Assert.Contains("https://mirror2.test/https://github.com/Sakanako2333/Mirrorgun/releases/latest/download/update.json", router.Asked);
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
    public async Task Mid_stream_socket_reset_falls_back_in_check_and_download_and_is_not_misreported_as_disk_error()
    {
        var valid = MakeRelease("1.8.1");
        var allReset = new Router((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ResettingStream()) }));
        var failed = await Assert.ThrowsAsync<ManagerException>(() => CreateUpdates(allReset, () => new(GitHubMirrorMode.DirectOnly)).CheckAsync(Ct));
        Assert.Contains("断开", failed.Message);
        Assert.DoesNotContain("保存更新文件时出错", failed.Message);

        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new ResettingStream()) });
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
            {
                var body = url.EndsWith(".zip", StringComparison.Ordinal) ? valid.Zip
                    : url.EndsWith(".sig", StringComparison.Ordinal) ? valid.Signature : valid.Json;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
            }
            throw new InvalidOperationException("Unexpected URL: " + url);
        });

        var updates = CreateUpdates(router, () => new(GitHubMirrorMode.Auto));
        Assert.Equal("1.8.1", (await updates.CheckAsync(Ct))?.Version);
        Assert.Equal("1.8.1", (await updates.DownloadAsync(null, Ct)).Version);
    }

    [Fact]
    public async Task Stale_mirror_does_not_erase_already_discovered_newer_signed_release()
    {
        var newer = MakeRelease("1.8.2");
        var stale = MakeRelease("1.8.0");
        var directOnline = true;

        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
            {
                if (!directOnline) throw new HttpRequestException("blocked");
                var body = url.EndsWith(".sig", StringComparison.Ordinal) ? newer.Signature : newer.Json;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
            }
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal) || url.StartsWith("https://mirror2.test/", StringComparison.Ordinal))
            {
                var body = url.EndsWith(".sig", StringComparison.Ordinal) ? stale.Signature : stale.Json;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
            }
            throw new InvalidOperationException("Unexpected URL: " + url);
        });

        var updates = CreateUpdates(router, () => new(GitHubMirrorMode.Auto));
        Assert.Equal("1.8.2", (await updates.CheckAsync(Ct))?.Version);

        // Next check: direct is unreachable, mirrors serve stale signed 1.8.0 -> must preserve 1.8.2!
        directOnline = false;
        var rechecked = await updates.CheckAsync(Ct);
        Assert.Equal("1.8.2", rechecked?.Version);
        Assert.Equal("1.8.2", updates.Available?.Version);
    }

    [Fact]
    public async Task Download_rejects_oversized_content_length_upfront_and_honors_user_cancellation()
    {
        var valid = MakeRelease("1.8.1");
        var bodyRead = false;
        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("/update.json", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid.Json) });
            if (url.EndsWith("/update.json.sig", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid.Signature) });
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
            {
                var msg = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                msg.Content.Headers.ContentLength = valid.Zip.Length + 10_000;
                return Task.FromResult(msg);
            }
            if (url.StartsWith("https://mirror2.test/", StringComparison.Ordinal))
            {
                bodyRead = true;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid.Zip) });
            }
            throw new HttpRequestException("blocked");
        });

        var updates = CreateUpdates(router, () => new(GitHubMirrorMode.MirrorFirst));
        await updates.CheckAsync(Ct);
        Assert.Equal("1.8.1", (await updates.DownloadAsync(null, Ct)).Version);
        Assert.True(bodyRead);

        // Download cancellation must abort on first route without falling back.
        using var cts = new CancellationTokenSource();
        var cancelRouter = new Router(async (req, ct) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("/update.json", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid.Json) };
            if (url.EndsWith("/update.json.sig", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid.Signature) };
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        });
        var updates2 = new ProgramUpdates(Path.Combine(_root, "data2"), Folder, UpdateStart.Nothing, cancelRouter, GitHubReleases, PublicKey, Version.Parse("1.8.0"), TimeProvider.System, TimeSpan.FromMilliseconds(400), () => new(GitHubMirrorMode.Auto), TestMirrors);
        await updates2.CheckAsync(Ct);
        cancelRouter.Asked.Clear();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updates2.DownloadAsync(null, cts.Token));
        Assert.Single(cancelRouter.Asked);
    }

    private sealed class PlainEofStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("unexpected eof");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw new IOException("unexpected eof");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Plain_tls_eof_io_exception_falls_back_in_check_and_download()
    {
        var valid = MakeRelease("1.8.1");
        var allEof = new Router((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new PlainEofStream()) }));
        var failed = await Assert.ThrowsAsync<ManagerException>(() => CreateUpdates(allEof, () => new(GitHubMirrorMode.DirectOnly)).CheckAsync(Ct));
        Assert.Contains("断开", failed.Message);
        Assert.DoesNotContain("保存更新文件时出错", failed.Message);

        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new PlainEofStream()) });
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
            {
                var body = url.EndsWith(".zip", StringComparison.Ordinal) ? valid.Zip
                    : url.EndsWith(".sig", StringComparison.Ordinal) ? valid.Signature : valid.Json;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
            }
            throw new InvalidOperationException("Unexpected URL: " + url);
        });

        var updates = CreateUpdates(router, () => new(GitHubMirrorMode.Auto));
        Assert.Equal("1.8.1", (await updates.CheckAsync(Ct))?.Version);
        Assert.Equal("1.8.1", (await updates.DownloadAsync(null, Ct)).Version);
    }

    private static byte[] ForgeZipUncompressedSize(byte[] zip, string entryName, uint forgedSize)
    {
        var copy = zip.ToArray();
        var nameBytes = Encoding.ASCII.GetBytes(entryName);
        for (var i = 0; i <= copy.Length - 46 - nameBytes.Length; i++)
        {
            // Central directory file header signature: 0x02014b50
            if (copy[i] == 0x50 && copy[i + 1] == 0x4B && copy[i + 2] == 0x01 && copy[i + 3] == 0x02)
            {
                var nameLen = BitConverter.ToUInt16(copy, i + 28);
                if (nameLen == nameBytes.Length && copy.AsSpan(i + 46, nameLen).SequenceEqual(nameBytes))
                    BitConverter.TryWriteBytes(copy.AsSpan(i + 24, 4), forgedSize);
            }
        }
        return copy;
    }

    private static byte[] ForgeZipCompressionMethod(byte[] zip, string entryName, ushort method)
    {
        var copy = zip.ToArray();
        var nameBytes = Encoding.ASCII.GetBytes(entryName);
        for (var i = 0; i <= copy.Length - 30 - nameBytes.Length; i++)
        {
            if (copy[i] == 0x50 && copy[i + 1] == 0x4B && copy[i + 2] == 0x03 && copy[i + 3] == 0x04)
            {
                var nameLen = BitConverter.ToUInt16(copy, i + 26);
                if (nameLen == nameBytes.Length && copy.AsSpan(i + 30, nameLen).SequenceEqual(nameBytes))
                    BitConverter.TryWriteBytes(copy.AsSpan(i + 8, 2), method);
            }
            if (i <= copy.Length - 46 - nameBytes.Length && copy[i] == 0x50 && copy[i + 1] == 0x4B && copy[i + 2] == 0x01 && copy[i + 3] == 0x02)
            {
                var nameLen = BitConverter.ToUInt16(copy, i + 28);
                if (nameLen == nameBytes.Length && copy.AsSpan(i + 46, nameLen).SequenceEqual(nameBytes))
                    BitConverter.TryWriteBytes(copy.AsSpan(i + 10, 2), method);
            }
        }
        return copy;
    }

    [Fact]
    public async Task Forged_header_zip_bomb_and_unsupported_compression_fall_back_to_next_mirror()
    {
        var valid = MakeRelease("1.8.1");
        var exeBytes = Encoding.UTF8.GetBytes("program 1.8.1");

        // Build a zip whose inner update.json decompresses to > 64 KiB despite a forged 100-byte header.
        byte[] bombZip;
        using (var ms = new MemoryStream())
        {
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var e = archive.CreateEntry("Mirrorgun/Mirrorgun.exe", CompressionLevel.Optimal).Open()) e.Write(exeBytes);
                using (var e = archive.CreateEntry("Mirrorgun/update.json", CompressionLevel.Optimal).Open()) e.Write(new byte[ReleaseInfo.MaxBytes + 4096]);
                using (var e = archive.CreateEntry("Mirrorgun/update.json.sig", CompressionLevel.Optimal).Open()) e.Write(valid.Signature);
            }
            bombZip = ForgeZipUncompressedSize(ms.ToArray(), "Mirrorgun/update.json", 100);
        }
        // Pad bombZip to match valid.Zip.Length if smaller? No, valid.PackageSize is checked against downloaded bytes <= PackageSize + 1;
        // make sure bombZip.Length <= valid.Zip.Length by checking, or use a ReleaseInfo whose packageSize accommodates bombZip.
        // Instead, construct a valid release with a slightly larger exe so valid.Zip.Length >= bombZip.Length, or test via exact forged-method zip too.
        var unsupportedZip = ForgeZipCompressionMethod(valid.Zip, "Mirrorgun/Mirrorgun.exe", 99);
        Assert.True(bombZip.Length <= valid.Zip.Length, $"Expected bombZip ({bombZip.Length}) <= valid.Zip ({valid.Zip.Length})");

        var router = new Router((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("/update.json", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid.Json) });
            if (url.EndsWith("/update.json.sig", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid.Signature) });
            if (url.StartsWith("https://custom.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bombZip) });
            if (url.StartsWith("https://mirror1.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(unsupportedZip) });
            if (url.StartsWith("https://mirror2.test/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(valid.Zip) });
            throw new HttpRequestException("blocked");
        });

        var updates = CreateUpdates(router, () => new(GitHubMirrorMode.MirrorFirst, "https://custom.test/"));
        await updates.CheckAsync(Ct);
        var ready = await updates.DownloadAsync(null, Ct);

        Assert.Equal("1.8.1", ready.Version);
        Assert.Contains("https://custom.test/" + GitHubReleases + "/download/v1.8.1/Mirrorgun-1.8.1-win-x64.zip", router.Asked);
        Assert.Contains("https://mirror1.test/" + GitHubReleases + "/download/v1.8.1/Mirrorgun-1.8.1-win-x64.zip", router.Asked);
        Assert.Contains("https://mirror2.test/" + GitHubReleases + "/download/v1.8.1/Mirrorgun-1.8.1-win-x64.zip", router.Asked);
    }
}
