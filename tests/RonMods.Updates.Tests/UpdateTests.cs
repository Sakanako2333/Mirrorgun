using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RonMods.Contracts;
using RonMods.Updates;

namespace RonMods.Updates.Tests;

/// <summary>A GitHub, a program folder and a data folder of its own, and a key of its own.</summary>
public sealed class UpdateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ronmods-updates", Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly GitHub _hub = new();
    private readonly Clock _clock = new();
    private string Data => Path.Combine(_root, "data");
    private string Folder => Path.Combine(_root, "program 程序");
    private string Exe => Path.Combine(Folder, "Mirrorgun.exe");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public UpdateTests()
    {
        Directory.CreateDirectory(Folder);
        Directory.CreateDirectory(Path.Combine(Folder, "Library"));
        File.WriteAllText(Exe, "program 0.6.0");
        File.WriteAllText(Path.Combine(Folder, "Library", "mine.txt"), "mods");
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string PublicKey => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
    private ProgramUpdates Updates(string current = "0.6.0", UpdateStart? start = null) =>
        new(Data, Folder, start ?? UpdateStart.Nothing, _hub, "https://hub.test/releases", PublicKey, Version.Parse(current), _clock, TimeSpan.FromMilliseconds(400));
    private ProgramSwap Swap(Func<string, string, Process?> start, string current = "0.6.0") => new(Data, Folder, PublicKey, Version.Parse(current), start, TimeSpan.FromSeconds(1));

    private (byte[] Json, byte[] Signature, byte[] Zip) Release(string version, string? program = null, ECDsa? key = null, string? claimed = null, byte[]? inZip = null)
    {
        var exe = Encoding.UTF8.GetBytes(program ?? "program " + version);
        byte[] json = [], signature = [], zip = [];
        // The size of the package is part of the file that lies in the package: published as 0 inside.
        foreach (var size in new long[] { 0, -1 })
        {
            var all = JsonSerializer.SerializeToUtf8Bytes(new { version = claimed ?? version, size = exe.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(exe)), packageSize = size < 0 ? zip.Length : size, notesZh = "新功能", notesEn = "News" });
            var sig = Encoding.ASCII.GetBytes(Convert.ToBase64String((key ?? _key).SignData(all, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)));
            (json, signature) = (all, sig);
            if (size < 0) break;
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
                foreach (var (name, data) in new[] { ("Mirrorgun.exe", inZip ?? exe), ("update.json", all), ("update.json.sig", sig), ("Guide.txt", "x"u8.ToArray()) })
                {
                    using var e = archive.CreateEntry("Mirrorgun/" + name).Open();
                    e.Write(data);
                }
            zip = stream.ToArray();
        }
        return (json, signature, zip);
    }

    private void Publish(string version, (byte[] Json, byte[] Signature, byte[] Zip) r)
    {
        _hub.Files["https://hub.test/releases/latest/download/update.json"] = r.Json;
        _hub.Files["https://hub.test/releases/latest/download/update.json.sig"] = r.Signature;
        _hub.Files[$"https://hub.test/releases/download/v{version}/Mirrorgun-{version}-win-x64.zip"] = r.Zip;
    }

    private static Process? Greets(string program, string hello) { File.WriteAllText(hello, "hi"); return null; }

    private void AssertOldProgram()
    {
        Assert.Equal("program 0.6.0", File.ReadAllText(Exe));
        Assert.Equal(["Library", "Mirrorgun.exe"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName).Order());
        Assert.Equal("mods", File.ReadAllText(Path.Combine(Folder, "Library", "mine.txt")));
    }

    [Fact(DisplayName = "从检查到换上新版，mod 库不动")]
    public async Task From_the_check_to_the_new_version()
    {
        Publish("0.6.1", Release("0.6.1"));
        var updates = Updates();
        Assert.True(updates.IsCheckDue);
        Assert.Equal("0.6.1", (await updates.CheckAsync(null, Ct))!.Version);
        Assert.Equal("新功能", updates.Ready!.Notes);
        Assert.False(updates.IsCheckDue);
        AssertOldProgram();
        Assert.All(_hub.Agents, a => Assert.Equal("Mirrorgun/0.6.0", a));
        // Known already: not downloaded twice, and still there after a restart.
        var asked = _hub.Agents.Count;
        await Updates().CheckAsync(null, Ct);
        Assert.Equal(asked + 2, _hub.Agents.Count);

        Assert.True(Swap(Greets).OnStart([]).Exit);
        Assert.Equal("program 0.6.1", File.ReadAllText(Exe));
        Assert.Equal("program 0.6.0", File.ReadAllText(Path.Combine(Folder, "Mirrorgun.old.exe")));
        Assert.Equal("mods", File.ReadAllText(Path.Combine(Folder, "Library", "mine.txt")));

        var hello = Path.Combine(_root, "hello");
        var next = Swap(Greets, "0.6.1");
        var start = next.OnStart(["--updated", hello]);
        Assert.Equal(new ProgramRelease("0.6.1", "新功能"), start.Installed);
        Assert.False(File.Exists(hello));
        next.SayHello();
        Assert.True(File.Exists(hello));
        // The next ordinary start tidies up and has nothing to say.
        Assert.Equal(UpdateStart.Nothing, Swap(Greets, "0.6.1").OnStart([]));
        Assert.Equal(["Library", "Mirrorgun.exe"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName).Order());
        Assert.Null(Updates("0.6.1").Ready);
        _clock.Now += TimeSpan.FromDays(1);
        Assert.True(Updates("0.6.1").IsCheckDue);
        Assert.Null(await Updates("0.6.1").CheckAsync(null, Ct));
    }

    [Fact(DisplayName = "新版打不开时换回旧版，并且不再自动装它")]
    public async Task A_version_that_does_not_start_is_taken_back()
    {
        Publish("0.6.1", Release("0.6.1"));
        await Updates().CheckAsync(null, Ct);
        var tries = 0;
        var start = Swap((_, _) => { tries++; return null; }).OnStart([]);
        Assert.False(start.Exit);
        Assert.Equal("0.6.1", start.TakenBack);
        AssertOldProgram();
        Assert.Equal(UpdateStart.Nothing, Swap((_, _) => { tries++; return null; }).OnStart([]));
        Assert.Equal(1, tries);
        _clock.Now += TimeSpan.FromDays(2);
        Assert.Null(await Updates().CheckAsync(null, Ct));
        // The next one is tried again.
        Publish("0.6.2", Release("0.6.2"));
        Assert.Equal("0.6.2", (await Updates().CheckAsync(null, Ct))!.Version);
        Assert.True(Swap(Greets).OnStart([]).Exit);
    }

    [Fact(DisplayName = "新版一启动就退出时，不用等满时间就换回")]
    public async Task A_version_that_ends_at_once_is_taken_back()
    {
        Publish("0.6.1", Release("0.6.1"));
        await Updates().CheckAsync(null, Ct);
        var start = Swap((_, _) => Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd" : "/bin/sh", OperatingSystem.IsWindows() ? "/c exit 3" : "-c \"exit 3\"") { UseShellExecute = false, CreateNoWindow = true })).OnStart([]);
        Assert.Equal("0.6.1", start.TakenBack);
        AssertOldProgram();
    }

    public static TheoryData<string> Wrong => new() { "key", "json", "program", "other version", "zip", "too big", "missing zip", "missing info" };

    [Theory(DisplayName = "不是作者发布的、被改过的、不完整的，一律不装"), MemberData(nameof(Wrong))]
    public async Task What_the_author_did_not_publish_is_never_installed(string what)
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var good = Release("0.6.1");
        var release = what switch
        {
            "key" => Release("0.6.1", key: other),
            "json" => good with { Json = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(good.Json).Replace("0.6.1", "0.9.9")) },
            "program" => good with { Zip = Release("0.6.1", inZip: "program 6.6.6"u8.ToArray()).Zip },
            "other version" => good with { Zip = Release("0.6.0").Zip },
            "zip" => good with { Zip = good.Zip[..(good.Zip.Length / 2)] },
            "too big" => good with { Zip = [.. good.Zip, .. new byte[100_000]] },
            _ => good,
        };
        Publish("0.6.1", release);
        if (what == "missing zip") _hub.Files.Remove("https://hub.test/releases/download/v0.6.1/Mirrorgun-0.6.1-win-x64.zip");
        if (what == "missing info") _hub.Files.Clear();
        var updates = Updates();
        var error = await Assert.ThrowsAsync<ManagerException>(() => updates.CheckAsync(null, Ct));
        Assert.EndsWith("程序没有变化，可以以后再试。", error.Message);
        Assert.Null(updates.Ready);
        Assert.Equal(UpdateStart.Nothing, Swap(Greets).OnStart([]));
        AssertOldProgram();
        Assert.False(Directory.Exists(Path.Combine(Data, "update", "incoming")));
    }

    [Fact(DisplayName = "放在那里等着的新版被人改过，就不装")]
    public async Task A_waiting_version_that_was_changed_is_not_installed()
    {
        Publish("0.6.1", Release("0.6.1"));
        await Updates().CheckAsync(null, Ct);
        File.WriteAllText(Path.Combine(Data, "update", "ready", "Mirrorgun.exe"), "program 0.6.X");
        Assert.Null(Updates().Ready);
        Assert.False(Swap(Greets).OnStart([]).Exit);
        AssertOldProgram();
    }

    [Theory(DisplayName = "旧版本和同一个版本不会装")]
    [InlineData("0.6.0"), InlineData("0.5.9")]
    public async Task Never_an_older_version(string version)
    {
        var release = Release(version);
        Publish(version, release);
        Assert.Null(await Updates().CheckAsync(null, Ct));
        var zip = Path.Combine(_root, "Mirrorgun.zip");
        File.WriteAllBytes(zip, release.Zip);
        Assert.True(Updates().IsPackage(zip));
        Assert.Null(await Updates().TakePackageAsync(zip, Ct));
    }

    [Fact(DisplayName = "连不上 GitHub 的人把压缩包拖进来也能更新")]
    public async Task A_package_from_the_player()
    {
        var zip = Path.Combine(_root, "Mirrorgun模组管理器0.6.1.zip");
        File.WriteAllBytes(zip, Release("0.6.1").Zip);
        var updates = Updates();
        Assert.True(updates.IsPackage(zip));
        Assert.Equal("0.6.1", (await updates.TakePackageAsync(zip, Ct))!.Version);
        Assert.True(Swap(Greets).OnStart([]).Exit);
        Assert.Empty(_hub.Agents);
        // A mod that is only called like it goes on as a mod.
        var mod = Path.Combine(_root, "Mirrorgun skin.zip");
        using (var archive = ZipFile.Open(mod, ZipArchiveMode.Create)) archive.CreateEntry("a_P.pak");
        Assert.False(updates.IsPackage(mod));
    }

    [Theory(DisplayName = "断网和卡住都会停下来，不会一直等")]
    [InlineData("offline"), InlineData("silent"), InlineData("cut")]
    public async Task Network_trouble(string kind)
    {
        Publish("0.6.1", Release("0.6.1"));
        _hub.Trouble = kind;
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAsync<ManagerException>(() => Updates().CheckAsync(null, Ct));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
        AssertOldProgram();
        _hub.Trouble = null;
        Assert.NotNull(await Updates().CheckAsync(null, Ct));
    }

    [Fact(DisplayName = "两次改名之间断电，手动打开旧的那个就能恢复")]
    public void Power_cut_between_the_renames()
    {
        File.Move(Exe, Path.Combine(Folder, "Mirrorgun.old.exe"));
        File.WriteAllText(Path.Combine(Folder, "Mirrorgun.new.exe"), "half");
        Swap(Greets).OnStart([]);
        Assert.Equal("program 0.6.0", File.ReadAllText(Exe));
        Swap(Greets).OnStart([]);
        AssertOldProgram();
    }

    [Fact(DisplayName = "打好的发布文件能被程序接受（没有打包时跳过）")]
    public void The_release_that_was_built_is_accepted()
    {
        var folder = Environment.GetEnvironmentVariable("RONMODS_RELEASE");
        Assert.SkipWhen(folder is null, "RONMODS_RELEASE is not set");
        var info = ReleaseInfo.Read(File.ReadAllBytes(Path.Combine(folder!, "update.json")), File.ReadAllBytes(Path.Combine(folder!, "update.json.sig")), ReleaseInfo.PublicKey);
        Assert.NotNull(info);
        var zip = new FileInfo(Path.Combine(folder!, info.PackageName));
        Assert.Equal(info.PackageSize, zip.Length);
        Assert.True(new UpdateFolder(Path.Combine(Data, "update"), ReleaseInfo.PublicKey).Take(zip.FullName, info, Ct));
    }

    [Fact(DisplayName = "程序文件夹不能写时说明原因")]
    public void Folder_that_cannot_be_written()
    {
        Assert.Null(Updates().CannotReplace);
        var gone = new ProgramUpdates(Data, Path.Combine(_root, "nowhere"), UpdateStart.Nothing, _hub, "https://hub.test", PublicKey, new Version(0, 6, 0), _clock, TimeSpan.FromSeconds(1));
        Assert.Contains("不能写入", gone.CannotReplace);
        AssertOldProgram();
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class GitHub : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public List<string> Agents { get; } = [];
        public string? Trouble { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Agents.Add(request.Headers.UserAgent.ToString());
            if (Trouble == "offline") throw new HttpRequestException("no network");
            if (Trouble == "silent") await Task.Delay(Timeout.Infinite, ct);
            if (!Files.TryGetValue(request.RequestUri!.AbsoluteUri, out var bytes)) return new HttpResponseMessage(HttpStatusCode.NotFound);
            var cut = Trouble == "cut" && request.RequestUri.AbsoluteUri.EndsWith(".zip", StringComparison.Ordinal);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = cut ? new StreamContent(new Cut(bytes)) : new ByteArrayContent(bytes) };
        }

        private sealed class Cut(byte[] bytes) : MemoryStream(bytes[..(bytes.Length / 2)])
        {
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
                Position == Length ? throw new HttpIOException(HttpRequestError.ResponseEnded) : base.ReadAsync(buffer, ct);
        }
    }
}
