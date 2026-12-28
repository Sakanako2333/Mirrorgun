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

    private async Task<ProgramRelease> FetchAsync()
    {
        var updates = Updates();
        await updates.CheckAsync(Ct);
        return await updates.DownloadAsync(null, Ct);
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
        Assert.Equal("0.6.1", (await updates.CheckAsync(Ct))!.Version);
        Assert.False(updates.IsCheckDue);
        Assert.Equal(new ProgramRelease("0.6.1", "新功能"), updates.Available);
        // Only looked at: nothing of the program came, and it is still offered after a restart without asking again.
        Assert.Null(updates.Ready);
        Assert.Equal(2, _hub.Agents.Count);
        Assert.Equal("0.6.1", Updates().Available!.Version);

        await updates.DownloadAsync(null, Ct);
        Assert.Equal("新功能", updates.Ready!.Notes);
        AssertOldProgram();
        Assert.All(_hub.Agents, a => Assert.Equal("Mirrorgun/0.6.0", a));
        // Not downloaded twice, and a start alone does not install it.
        var asked = _hub.Agents.Count;
        await Updates().DownloadAsync(null, Ct);
        Assert.Equal(asked, _hub.Agents.Count);
        Assert.Equal(UpdateStart.Nothing, Swap(Greets).OnStart([]));
        AssertOldProgram();
        Assert.NotNull(Updates().Ready);

        Assert.True(Swap(Greets).Install());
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
        Assert.Null(Updates("0.6.1").Available);
        _clock.Now += TimeSpan.FromDays(1);
        Assert.True(Updates("0.6.1").IsCheckDue);
        Assert.Null(await Updates("0.6.1").CheckAsync(Ct));
    }

    [Fact(DisplayName = "新版打不开时换回旧版，并且不再自动装它")]
    public async Task A_version_that_does_not_start_is_taken_back()
    {
        Publish("0.6.1", Release("0.6.1"));
        await FetchAsync();
        Assert.False(Swap((_, _) => null).Install());
        AssertOldProgram();
        Assert.Equal("0.6.1", Swap(Greets).OnStart([]).TakenBack);
        Assert.Equal(UpdateStart.Nothing, Swap(Greets).OnStart([]));
        // Not offered again by itself, only to somebody who asks for it.
        _clock.Now += TimeSpan.FromDays(2);
        var updates = Updates();
        Assert.Equal("0.6.1", (await updates.CheckAsync(Ct))!.Version);
        Assert.Null(updates.Available);
        await updates.DownloadAsync(null, Ct);
        Assert.True(Swap(Greets).Install());
    }

    /// <summary>What lies there can be read but not deleted, until this is disposed.</summary>
    private static IDisposable Hold(string folder)
    {
        if (OperatingSystem.IsWindows()) return new Held([.. Directory.GetFiles(folder).Select(f => new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read))], null);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new Held([], folder);
    }

    private sealed class Held(FileStream[] files, string? folder) : IDisposable
    {
        public void Dispose()
        {
            foreach (var file in files) file.Dispose();
            if (folder is not null && !OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact(DisplayName = "打不开的新版没能删掉时也不再提示，下次启动再删；用户自己要再试还是可以")]
    public async Task A_failed_version_that_is_still_there_is_not_offered()
    {
        var release = Release("0.6.1");
        Publish("0.6.1", release);
        await FetchAsync();
        var waiting = Path.Combine(Data, "update", "waiting");
        using (Hold(waiting))
        {
            Assert.False(Swap((_, _) => null).Install());
            Assert.Equal("0.6.1", Swap(Greets).OnStart([]).TakenBack);
            Assert.Null(Updates().Ready);
            Assert.Equal(UpdateStart.Nothing, Swap(Greets).OnStart([]));
            Assert.Null(Updates().Ready);
            Assert.True(File.Exists(Path.Combine(waiting, "Mirrorgun.exe")));
            // "Check for updates" takes what is there, and it goes on waiting after a start.
            await FetchAsync();
            Swap(Greets).OnStart([]);
            Assert.Equal("0.6.1", Updates().Ready?.Version);
            Assert.False(Swap((_, _) => null).Install("0.6.1"));
        }
        Assert.True(Directory.Exists(waiting));
        Assert.Equal("0.6.1", Swap(Greets).OnStart([]).TakenBack);
        Assert.False(Directory.Exists(waiting));
        Assert.Null(Updates().Ready);
        // The same with the package dropped on the window.
        var zip = Path.Combine(_root, "Mirrorgun-0.6.1.zip");
        File.WriteAllBytes(zip, release.Zip);
        await Updates().TakePackageAsync(zip, Ct);
        Swap(Greets).OnStart([]);
        Assert.Equal("0.6.1", Updates().Ready?.Version);
        Assert.True(Swap(Greets).Install("0.6.1"));
        Assert.Equal("program 0.6.1", File.ReadAllText(Exe));
    }

    [Fact(DisplayName = "一个窗口装新版没成功，另一个早就开着的窗口也不再提示它")]
    public async Task A_window_that_is_open_drops_a_version_that_another_one_tried()
    {
        Publish("0.6.1", Release("0.6.1"));
        await FetchAsync();
        var open = Updates();
        Assert.Equal("0.6.1", open.Ready?.Version);
        Assert.False(Swap((_, _) => null).Install("0.6.1"));
        Assert.Null(open.Ready);
        // The player can still ask for it there.
        await open.CheckAsync(Ct);
        await open.DownloadAsync(null, Ct);
        Assert.Equal("0.6.1", open.Ready?.Version);
    }

    [Fact(DisplayName = "旧程序还没换回来、或者下载别的版本没成功时，也不会又提示打不开的那个")]
    public async Task A_failed_version_is_not_offered_while_other_things_go_wrong()
    {
        Publish("0.6.1", Release("0.6.1"));
        await FetchAsync();
        using (Hold(Path.Combine(Data, "update", "waiting")))
        {
            Assert.False(Swap((program, _) => { File.Delete(program); Directory.CreateDirectory(program); File.WriteAllText(Path.Combine(program, "held"), ""); return null; }).Install());
            Assert.Equal("0.6.1", Swap(Greets).OnStart([]).TakenBack);
            Assert.Null(Updates().Ready);
            Directory.Delete(Exe, true);
            Swap(Greets).OnStart([]);
            AssertOldProgram();
            // Asking for 0.6.2 is not asking for 0.6.1 again.
            Publish("0.6.2", Release("0.6.2"));
            await Assert.ThrowsAsync<ManagerException>(FetchAsync);
            Assert.Null(Updates().Ready);
        }
        Swap(Greets).OnStart([]);
        await FetchAsync();
        Assert.Equal("0.6.2", Updates().Ready?.Version);
    }

    [Fact(DisplayName = "打不开的版本之后又有新的，照常提示")]
    public async Task The_next_version_is_offered_again()
    {
        Publish("0.6.1", Release("0.6.1"));
        await FetchAsync();
        Assert.False(Swap((_, _) => null).Install());
        Publish("0.6.2", Release("0.6.2"));
        var updates = Updates();
        await updates.CheckAsync(Ct);
        Assert.Equal("0.6.2", updates.Available!.Version);
        await updates.DownloadAsync(null, Ct);
        Assert.True(Swap(Greets).Install());
        Assert.Equal("program 0.6.2", File.ReadAllText(Exe));
    }

    [Fact(DisplayName = "新版一启动就退出时，不用等满时间就换回")]
    public async Task A_version_that_ends_at_once_is_taken_back()
    {
        Publish("0.6.1", Release("0.6.1"));
        await FetchAsync();
        var swap = Swap((_, _) => Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd" : "/bin/sh", OperatingSystem.IsWindows() ? "/c exit 3" : "-c \"exit 3\"") { UseShellExecute = false, CreateNoWindow = true }));
        Assert.False(swap.Install());
        Assert.Equal("0.6.1", Swap(Greets).OnStart([]).TakenBack);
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
        var error = await Assert.ThrowsAsync<ManagerException>(async () => { await updates.CheckAsync(Ct); await updates.DownloadAsync(null, Ct); });
        Assert.EndsWith("程序没有变化，可以以后再试。", error.Message);
        Assert.Null(updates.Ready);
        Assert.False(Swap(Greets).Install());
        AssertOldProgram();
        var folder = new DirectoryInfo(Path.Combine(Data, "update"));
        Assert.True(!folder.Exists || folder.GetDirectories("incoming*").Length == 0);
    }

    [Fact(DisplayName = "记下来的“有新版”被人改过，就当没有")]
    public async Task A_remembered_version_that_was_changed_is_not_offered()
    {
        Publish("0.6.1", Release("0.6.1"));
        await Updates().CheckAsync(Ct);
        var file = Path.Combine(Data, "update", "found", "update.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("0.6.1", "0.9.9"));
        Assert.Null(Updates().Available);
        await Assert.ThrowsAsync<ManagerException>(() => Updates().DownloadAsync(null, Ct));
    }

    [Fact(DisplayName = "放在那里等着的新版被人改过，就不装")]
    public async Task A_waiting_version_that_was_changed_is_not_installed()
    {
        Publish("0.6.1", Release("0.6.1"));
        await FetchAsync();
        File.WriteAllText(Path.Combine(Data, "update", "waiting", "Mirrorgun.exe"), "program 0.6.X");
        Assert.Null(Updates().Ready);
        Assert.False(Swap(Greets).Install());
        AssertOldProgram();
    }

    [Theory(DisplayName = "旧版本和同一个版本不会装")]
    [InlineData("0.6.0"), InlineData("0.5.9")]
    public async Task Never_an_older_version(string version)
    {
        var release = Release(version);
        Publish(version, release);
        Assert.Null(await Updates().CheckAsync(Ct));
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
        Assert.True(Swap(Greets).Install());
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
        await Assert.ThrowsAsync<ManagerException>(FetchAsync);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
        AssertOldProgram();
        _hub.Trouble = null;
        Assert.NotNull(await FetchAsync());
    }

    [Fact(DisplayName = "新版打不开、文件又被占着换不回来时，旧程序留着，下次再换回")]
    public async Task The_old_program_is_kept_until_it_is_back()
    {
        Publish("0.6.1", Release("0.6.1"));
        await FetchAsync();
        // A folder in the program's place stands for a file that something holds.
        var swap = Swap((program, _) => { File.Delete(program); Directory.CreateDirectory(program); File.WriteAllText(Path.Combine(program, "held"), ""); return null; });
        Assert.False(swap.Install());
        var old = Path.Combine(Folder, "Mirrorgun.old.exe");
        Assert.Equal(old, swap.Usable);
        Assert.Equal("0.6.1", Swap(Greets).OnStart([]).TakenBack);
        Assert.Equal("program 0.6.0", File.ReadAllText(old));
        Directory.Delete(Exe, true);
        File.WriteAllText(Exe, "program 0.6.1");
        // The new one starts after all, but only its open window proves it: until then nothing is thrown away.
        var late = Swap(Greets, "0.6.1");
        late.OnStart([]);
        Assert.True(File.Exists(old));
        // It did not: the old one, started by hand, takes its place again.
        Assert.Equal("0.6.1", Swap(Greets).OnStart([]).TakenBack);
        AssertOldProgram();
    }

    [Fact(DisplayName = "0.6.0 不会自己装上 0.7.0 留下的新版；只装用户确认过的那个版本")]
    public async Task What_waits_is_out_of_reach_of_the_old_program_and_only_the_agreed_version_goes_in()
    {
        Publish("0.6.1", Release("0.6.1"));
        await FetchAsync();
        Assert.False(Directory.Exists(Path.Combine(Data, "update", "ready")));
        Assert.False(Swap(Greets).Install("0.6.2"));
        AssertOldProgram();
        // Another window fetched a newer one: what the player agreed to is fetched again, not replaced silently.
        Publish("0.6.2", Release("0.6.2"));
        await FetchAsync();
        Publish("0.6.1", Release("0.6.1"));
        Assert.Equal("0.6.1", (await FetchAsync()).Version);
        Assert.True(Swap(Greets).Install("0.6.1"));
        Assert.Equal("program 0.6.1", File.ReadAllText(Exe));
    }

    [Fact(DisplayName = "从 0.6.0 更新过来时，能说出更新了什么，旧的文件夹随后清掉")]
    public async Task Coming_from_the_program_that_used_the_old_folder()
    {
        Publish("0.6.1", Release("0.6.1"));
        await FetchAsync();
        var old = Path.Combine(Data, "update", "ready");
        Directory.Move(Path.Combine(Data, "update", "waiting"), old);
        var start = Swap(Greets, "0.6.1").OnStart(["--updated", Path.Combine(_root, "hello")]);
        Assert.Equal("新功能", start.Installed!.Notes);
        Swap(Greets, "0.6.1").OnStart([]);
        Assert.False(Directory.Exists(old));
    }

    [Fact(DisplayName = "更新成功后旧程序还没清掉时，要打开的是新的")]
    public void An_old_program_that_is_only_left_over_is_not_started()
    {
        File.WriteAllText(Path.Combine(Folder, "Mirrorgun.old.exe"), "program 0.5.9");
        Assert.Equal(Exe, Swap(Greets).Usable);
    }

    [Fact(DisplayName = "找到过的新版被撤下后，不再提示")]
    public void What_was_found_is_forgotten_when_it_is_gone()
    {
        var folder = new UpdateFolder(Path.Combine(Data, "update"), PublicKey);
        var release = Release("0.6.1");
        folder.WriteFound((release.Json, release.Signature));
        Assert.Equal("0.6.1", folder.ReadFound()!.Version);
        folder.WriteFound(null);
        Assert.Null(folder.ReadFound());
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
