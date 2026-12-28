using System.Net;
using System.Net.Sockets;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Nexus.Tests;

public sealed class NexusDownloadTests : IDisposable, INexusLogins
{
    private static readonly byte[] Zip = [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7))];
    private const string Name = "Better Vests 3063 1.2 2026-12-04T18-47Z 8Xjir3Hba.zip";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ronmods-nxm-tests", Guid.NewGuid().ToString("N"));
    private readonly Server _api = new(), _files = new();
    private readonly ManualClock _clock = new();
    private NexusLogin? _login = new("the-token", false, 42);
    private long? _free = long.MaxValue;

    public NexusDownloadTests()
    {
        _api.Answers["/v1/games/readyornot/mods/3063/files/777/download_link.json"] = () => Json("""[{"URI":"https://one.example/a b/file.zip?md5=x&expires=1"},{"URI":"https://two.example/file.zip"}]""");
        _api.Answers["/v1/games/readyornot/mods/3063/files/777.json"] = () => Json($$"""{"file_name":"{{Name}}","size_kb":195,"size_in_bytes":{{Zip.Length}}}""");
        _files.Answers["one.example"] = _files.Answers["two.example"] = () => Bytes(Zip);
    }

    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }

    public Task<NexusLogin?> GetAsync(CancellationToken ct) => Task.FromResult(_login);

    /// <summary>Answers by path or by host.</summary>
    private sealed class Server : HttpMessageHandler
    {
        public Dictionary<string, Func<HttpResponseMessage>> Answers { get; } = [];
        public List<HttpRequestMessage> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request);
            var uri = request.RequestUri!;
            return Task.FromResult((Answers.GetValueOrDefault(uri.AbsolutePath) ?? Answers.GetValueOrDefault(uri.Host) ?? (() => new(HttpStatusCode.NotFound)))());
        }
    }

    private sealed class Stream(byte[] first, Exception? end) : MemoryStream(first)
    {
        // Otherwise the content would work out its length and announce it.
        public override bool CanSeek => false;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var read = await base.ReadAsync(buffer, ct);
            if (read > 0) return read;
            if (end is not null) throw end;
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    private sealed class Steps(Action<OperationProgress>? then = null) : IProgress<OperationProgress>
    {
        public List<OperationProgress> All { get; } = [];
        public void Report(OperationProgress value) { All.Add(value); then?.Invoke(value); }
    }

    private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Bytes(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    private static HttpResponseMessage Broken(byte[] first, Exception? end) => new(HttpStatusCode.OK) { Content = new StreamContent(new Stream(first, end)) };

    private NxmLink Link(string? key = "k+1", long? user = 42, int lasts = 60) =>
        new(3063, 777, key, key is null ? null : _clock.Now.ToUnixTimeSeconds() + lasts, user);

    private NexusDownloads New(double silence = 5) => new(this, _api, _files, _clock, TimeSpan.FromSeconds(silence), _ => _free);
    private Task<string> Fetch(NxmLink? link = null, IProgress<OperationProgress>? progress = null, double silence = 5, CancellationToken? ct = null) =>
        New(silence).FetchAsync(link ?? Link(), _folder, progress, ct ?? TestContext.Current.CancellationToken);

    private async Task<NexusException> Fails(NexusError error, NxmLink? link = null, double silence = 5)
    {
        var e = await Assert.ThrowsAsync<NexusException>(() => Fetch(link, silence: silence));
        Assert.Equal(error, e.Error);
        Assert.Empty(Directory.Exists(_folder) ? Directory.GetFileSystemEntries(_folder) : []);
        return e;
    }

    /// <param name="sizes">The part of the answer that tells the size, e.g. <c>,"size_kb":195</c>.</param>
    private void Describe(string sizes) => _api.Answers["/v1/games/readyornot/mods/3063/files/777.json"] = () => Json($$"""{"file_name":"{{Name}}"{{sizes}}}""");

    private void Refuse(HttpStatusCode code) => _api.Answers["/v1/games/readyornot/mods/3063/files/777/download_link.json"] = () => new(code);

    [Fact]
    public async Task The_file_arrives_under_its_own_name()
    {
        var steps = new Steps();
        var path = await Fetch(progress: steps);
        Assert.Equal(Path.Combine(_folder, "3063-777", Name), path);
        Assert.Equal(Zip, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));
        Assert.Equal($"正在下载 {Name}…", steps.All[^1].Message);
        Assert.Equal((Zip.Length, Zip.Length), (steps.All[^1].Done, steps.All[^1].Total));
        Assert.Equal($"?key=k%2B1&expires={Link().Expires}", _api.Asked[0].RequestUri!.Query);
        Assert.Equal("https://one.example/a%20b/file.zip?md5=x&expires=1", _files.Asked.Single().RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task Only_Nexus_itself_sees_the_login()
    {
        await Fetch();
        _login = new("my-key", true, null);
        await Fetch();
        Assert.Equal(["Bearer the-token", "Bearer the-token", "", ""], _api.Asked.Select(r => r.Headers.Authorization?.ToString() ?? ""));
        Assert.Equal(["my-key", "my-key"], _api.Asked.SelectMany(r => r.Headers.TryGetValues("apikey", out var keys) ? keys : []));
        Assert.All(_api.Asked, r => Assert.Equal(["Mirrorgun"], r.Headers.GetValues("Application-Name")));
        Assert.All(_api.Asked, r => Assert.Equal("api.nexusmods.com", r.RequestUri!.Host));
        Assert.All(_files.Asked, r => Assert.True(r.Headers.Authorization is null && !r.Headers.Contains("apikey")));
    }

    [Fact]
    public async Task Without_a_login_or_with_another_account_nothing_is_asked()
    {
        Assert.Contains("同一个账号", (await Fails(NexusError.WrongAccount, Link(user: 43))).Message);
        _login = null;
        Assert.Contains("登录", (await Fails(NexusError.LoginNeeded)).Message);
        Assert.Empty(_api.Asked);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, NexusError.LoginNeeded)]
    [InlineData(HttpStatusCode.NotFound, NexusError.NotFound)]
    [InlineData(HttpStatusCode.Gone, NexusError.LinkExpired)]
    [InlineData(HttpStatusCode.BadRequest, NexusError.WrongAccount)]
    [InlineData(HttpStatusCode.TooManyRequests, NexusError.RateLimited)]
    [InlineData(HttpStatusCode.BadGateway, NexusError.Server)]
    [InlineData(HttpStatusCode.Redirect, NexusError.Server)]
    public async Task Every_refusal_is_explained(HttpStatusCode code, NexusError error)
    {
        Refuse(code);
        await Fails(error);
        Assert.Empty(_files.Asked);
    }

    [Fact]
    public async Task An_old_link_and_a_missing_key_are_told_apart()
    {
        Refuse(HttpStatusCode.BadRequest);
        await Fails(NexusError.LinkExpired, Link(lasts: -1));
        Refuse(HttpStatusCode.Forbidden);
        await Fails(NexusError.PremiumOnly, Link(key: null));
        await Fails(NexusError.Server);
        Assert.Equal("", _api.Asked[1].RequestUri!.Query);
    }

    [Fact]
    public async Task A_clock_that_is_wrong_stops_nobody() => Assert.True(File.Exists(await Fetch(Link(lasts: -9999))));

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("<html>")]
    [InlineData("""[{"URI":"http://one.example/file.zip"},{"URI":7},{}, 3]""")]
    public async Task Answers_that_make_no_sense_are_refused(string answer)
    {
        _api.Answers["/v1/games/readyornot/mods/3063/files/777/download_link.json"] = () => Json(answer);
        await Fails(NexusError.Server);
        Assert.Empty(_files.Asked);
    }

    [Theory]
    [InlineData("../../evil.zip")]
    [InlineData("..\\\\evil.zip")]
    [InlineData("C:evil.zip")]
    [InlineData("sub/evil.zip")]
    [InlineData("CON.zip")]
    [InlineData("")]
    public async Task A_name_never_leads_out_of_the_folder(string name)
    {
        _api.Answers["/v1/games/readyornot/mods/3063/files/777.json"] = () => Json($$"""{"file_name":"{{name}}"}""");
        Assert.Equal(Path.Combine(_folder, "3063-777", "nexus-3063-777.zip"), await Fetch());
    }

    [Fact]
    public async Task The_next_server_helps_while_nothing_has_arrived()
    {
        _files.Answers["one.example"] = () => new(HttpStatusCode.ServiceUnavailable);
        Assert.Equal(Zip, File.ReadAllBytes(await Fetch()));
        _files.Answers["one.example"] = () => throw new HttpRequestException("no route");
        Assert.Equal(Zip, File.ReadAllBytes(await Fetch()));
        Assert.Equal(4, _files.Asked.Count);
        _files.Answers["two.example"] = () => new(HttpStatusCode.Forbidden);
        Assert.Contains("403", (await Assert.ThrowsAsync<NexusException>(() => Fetch())).Message);
    }

    [Fact]
    public async Task A_broken_download_leaves_nothing_and_does_not_start_again_by_itself()
    {
        foreach (var end in new Exception[] { new HttpIOException(HttpRequestError.ResponseEnded), new IOException("reset", new SocketException()) })
        {
            _files.Answers["one.example"] = () => Broken(Zip[..5000], end);
            Assert.Contains("断开", (await Fails(NexusError.Offline)).Message);
        }
        _files.Answers["one.example"] = () => Broken(Zip[..5000], null);
        Assert.Contains("太久没有回应", (await Fails(NexusError.Offline, silence: 0.2)).Message);
        Assert.All(_files.Asked, r => Assert.Equal("one.example", r.RequestUri!.Host));
    }

    [Fact]
    public async Task A_file_of_another_size_is_not_taken()
    {
        _files.Answers["one.example"] = () => Bytes(Zip[..^1]);
        Assert.Contains("不完整", (await Fails(NexusError.Offline)).Message);
        // Nexus rounds the other number, so that one proves nothing.
        _api.Answers["/v1/games/readyornot/mods/3063/files/777.json"] = () => Json($$"""{"file_name":"{{Name}}","size_kb":190,"size_in_bytes":null}""");
        Assert.True(File.Exists(await Fetch()));
    }

    [Fact]
    public async Task More_than_the_exact_size_is_stopped_and_not_called_a_full_disk()
    {
        // Announced: nothing is written, and the other server is asked too.
        _files.Answers["one.example"] = _files.Answers["two.example"] = () => Bytes([.. Zip, 0]);
        var steps = new Steps();
        var e = await Assert.ThrowsAsync<NexusException>(() => Fetch(progress: steps));
        Assert.Equal(NexusError.Offline, e.Error);
        Assert.Contains("比 Nexus 标明的大", e.Message);
        Assert.DoesNotContain("空间不够", e.Message);
        Assert.All(steps.All, s => Assert.Equal(0, s.Done));
        Assert.Equal(["one.example", "two.example"], _files.Asked.Select(r => r.RequestUri!.Host));
        Assert.Empty(Directory.GetFileSystemEntries(_folder));
        // Not announced: it is noticed on the way, so it does not start again. A server that never ends would run into the silence otherwise.
        _files.Asked.Clear();
        _files.Answers["one.example"] = () => Broken([.. Zip, 0], null);
        Assert.Contains("比 Nexus 标明的大", (await Fails(NexusError.Offline)).Message);
        Assert.Equal("one.example", _files.Asked.Single().RequestUri!.Host);
    }

    [Fact]
    public async Task The_next_server_helps_when_the_first_announces_too_much()
    {
        _files.Answers["one.example"] = () => Bytes([.. Zip, 0]);
        Assert.Equal(Zip, File.ReadAllBytes(await Fetch()));
        Assert.Equal(["one.example", "two.example"], _files.Asked.Select(r => r.RequestUri!.Host));
        Assert.Single(Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(195)] // 1024 bytes, rounded down
    [InlineData(196)] // 1024 bytes, rounded up
    [InlineData(200)] // 1000 bytes
    public async Task A_rounded_size_lets_the_right_file_through_and_stops_a_far_bigger_one(int kb)
    {
        Describe($",\"size_kb\":{kb}");
        Assert.Equal(Zip, File.ReadAllBytes(await Fetch()));
        Directory.Delete(_folder, recursive: true);
        var big = new byte[3 << 20];
        foreach (var answer in new Func<HttpResponseMessage>[] { () => Bytes(big), () => Broken(big, null) })
        {
            _files.Answers["one.example"] = _files.Answers["two.example"] = answer;
            Assert.Contains("比 Nexus 标明的大", (await Fails(NexusError.Offline)).Message);
        }
    }

    [Fact]
    public async Task Without_a_size_only_the_free_space_counts()
    {
        Describe("");
        var big = new byte[3 << 20];
        _files.Answers["one.example"] = () => Bytes(big);
        Assert.Equal(big.Length, new FileInfo(await Fetch()).Length);
    }

    [Fact]
    public async Task A_disk_that_is_smaller_than_the_limit_is_still_called_full()
    {
        // The rounded size fits, the file itself does not.
        Describe(",\"size_kb\":190");
        _free = Zip.Length - 1;
        Assert.Contains("空间不够", (await Fails(NexusError.NotSaved)).Message);
        _files.Answers["one.example"] = () => Broken(Zip, null);
        Assert.Contains("空间不够", (await Fails(NexusError.NotSaved)).Message);
        Assert.All(_files.Asked, r => Assert.Equal("one.example", r.RequestUri!.Host));
    }

    [Fact]
    public async Task A_full_disk_is_noticed_before_and_during_the_download()
    {
        _free = Zip.Length - 1;
        Assert.Contains("空间不够", (await Fails(NexusError.NotSaved)).Message);
        Assert.Empty(_files.Asked);
        _api.Answers["/v1/games/readyornot/mods/3063/files/777.json"] = () => Json($$"""{"file_name":"{{Name}}"}""");
        Assert.Contains("空间不够", (await Fails(NexusError.NotSaved)).Message);
        // The server may not say how much there is.
        _files.Answers["one.example"] = () => Broken(Zip, new HttpIOException(HttpRequestError.ResponseEnded));
        Assert.Contains("空间不够", (await Fails(NexusError.NotSaved)).Message);
        Assert.Equal(2, _files.Asked.Count);
        _files.Answers["one.example"] = () => Bytes(Zip);
        _free = null;
        Assert.True(File.Exists(await Fetch()));
    }

    [Fact]
    public async Task Cancelling_removes_the_part_and_keeps_an_earlier_download()
    {
        var path = await Fetch();
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Fetch(progress: new Steps(s => { if (s.Done > 0) cancel.Cancel(); }), ct: cancel.Token));
        Assert.Equal([path], Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));
        Assert.Equal(Zip, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task A_folder_that_cannot_be_written_is_said()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_folder)!);
        File.WriteAllText(_folder, "a file");
        try { Assert.Equal(NexusError.NotSaved, (await Assert.ThrowsAsync<NexusException>(() => Fetch())).Error); }
        finally { File.Delete(_folder); }
    }
}
