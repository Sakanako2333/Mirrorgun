using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Nexus.Tests;

/// <summary>Taking the dll out of the installer, and what the download does not share with the others.</summary>
public sealed class ReShadeSetupTests : IDisposable
{
    private static readonly byte[] Dll = [.. Encoding.ASCII.GetBytes("MZ " + ReShadePaths.ContentMark), .. Enumerable.Range(0, 60_000).Select(i => (byte)(i * 13))];
    private static readonly string DllSha = Sha(Dll);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ronmods-reshade-tests", Guid.NewGuid().ToString("N"));
    private readonly Server _server = new();

    public ReShadeSetupTests() => Directory.CreateDirectory(Path.Combine(_root, "program"));
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Server : HttpMessageHandler
    {
        public List<HttpRequestMessage> Asked { get; } = [];
        public Func<HttpResponseMessage> Answer { get; set; } = () => throw new HttpRequestException("no route");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request);
            return Task.FromResult(Answer());
        }
    }

    private sealed class Texts : IProgress<OperationProgress>
    {
        public List<string> All { get; } = [];
        public void Report(OperationProgress value) => All.Add(value.Message);
    }

    private static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static byte[] Zip(string name = ReShadePaths.DllInSetup, byte[]? dll = null)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (entry, content) in new[] { ("ReShade32.dll", new byte[500]), (name, dll ?? Dll), ("ReShade64.json", "{}"u8.ToArray()) })
            {
                using var data = zip.CreateEntry(entry).Open();
                data.Write(content);
            }
        return stream.ToArray();
    }

    /// <summary>As the real one: a program, the zip, and a signature after it.</summary>
    private static byte[] Setup(byte[] zip, int program = 9000, int signature = 8200) =>
        [.. "MZ"u8, .. Enumerable.Range(2, program - 2).Select(i => (byte)(i % 251)), .. zip, .. Enumerable.Repeat((byte)0x30, signature)];

    private string Write(string name, byte[] content)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private string? Unpack(byte[] content) => new ReShadeSetup().Unpack(Write("ReShade_Setup_7.0.0.exe", content), Path.Combine(_root, "temp"));

    private static readonly ReShadeStandardFile[] Standard = [Known("Shaders/ReShade.fxh"), Known("Textures/lut.png")];
    private static byte[] TextOf(string path) => Encoding.UTF8.GetBytes("content of " + path);
    private static ReShadeStandardFile Known(string path) => new(path, TextOf(path).Length, Sha(TextOf(path)));

    private static byte[] StandardZip(params (string Path, byte[] Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, content) in files)
            {
                using var data = zip.CreateEntry("reshade-shaders-abc/" + path).Open();
                data.Write(content);
            }
        return stream.ToArray();
    }

    private Task<string> FetchStandard() => new ReShadeSetup(_server, Path.Combine(_root, "program"), "", "", TimeSpan.FromSeconds(5), Standard).FetchStandardAsync(Path.Combine(_root, "temp"), null, TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_standard_shaders_are_taken_out_of_the_archive_one_by_one()
    {
        _server.Answer = () => new(HttpStatusCode.OK) { Content = new ByteArrayContent(StandardZip(("README.md", "x"u8.ToArray()), ("Shaders/ReShade.fxh", TextOf("Shaders/ReShade.fxh")), ("Shaders/Evil.fx", "x"u8.ToArray()), ("Textures/lut.png", TextOf("Textures/lut.png")))) };
        var folder = await FetchStandard();
        Assert.Equal(Standard.Select(f => f.Path), Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        Assert.Equal(TextOf("Shaders/ReShade.fxh"), File.ReadAllBytes(Path.Combine(folder, "Shaders", "ReShade.fxh")));
        Assert.Equal(ReShadePaths.StandardUrl, Assert.Single(_server.Asked).RequestUri!.ToString());
        Assert.StartsWith("Mirrorgun/", _server.Asked[0].Headers.UserAgent.ToString());
    }

    [Fact]
    public async Task Changed_or_missing_standard_shaders_are_refused()
    {
        var bad = TextOf("Textures/lut.png");
        bad[0] ^= 1;
        foreach (var body in new[] { StandardZip(("Shaders/ReShade.fxh", TextOf("Shaders/ReShade.fxh"))), StandardZip(("Shaders/ReShade.fxh", TextOf("Shaders/ReShade.fxh")), ("Textures/lut.png", bad)), "no zip"u8.ToArray() })
        {
            _server.Answer = () => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
            Assert.Contains("不一致", (await Assert.ThrowsAsync<ManagerException>(FetchStandard)).Message);
        }
        _server.Answer = () => throw new HttpRequestException("no route");
        Assert.Contains("GitHub", (await Assert.ThrowsAsync<ManagerException>(FetchStandard)).Message);
    }

    [Fact]
    public async Task A_package_is_taken_out_by_its_list_and_checked()
    {
        ReShadePackageFile File(string source, string path) => new(source, path, TextOf(source).Length, Sha(TextOf(source)));
        var package = new ReShadePackage("tint", "Tint by Someone", "someone/tint", new string('a', 40), 500, [File("Shaders/Tint.fx", "Shaders/Tint/Tint.fx"), File("Textures/a/lut.png", "Textures/Tint/a/lut.png")]);
        var folder = Path.Combine(_root, "temp");
        Task<string> Fetch() => new ReShadeSetup(_server, Path.Combine(_root, "program"), "", "", TimeSpan.FromSeconds(5)).FetchPackageAsync(package, folder, null, TestContext.Current.CancellationToken);
        _server.Answer = () => new(HttpStatusCode.OK) { Content = new ByteArrayContent(StandardZip(("Shaders/Tint.fx", TextOf("Shaders/Tint.fx")), ("tool.exe", "x"u8.ToArray()), ("Textures/a/lut.png", TextOf("Textures/a/lut.png")))) };
        var result = await Fetch();
        Assert.Equal(["Shaders/Tint/Tint.fx", "Textures/Tint/a/lut.png"], Directory.GetFiles(result, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(result, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        Assert.Equal([result], Directory.GetFileSystemEntries(folder));
        Assert.Equal($"https://github.com/someone/tint/archive/{new string('a', 40)}.zip", Assert.Single(_server.Asked).RequestUri!.ToString());

        _server.Answer = () => new(HttpStatusCode.OK) { Content = new ByteArrayContent(StandardZip(("Shaders/Tint.fx", TextOf("Shaders/Tint.fX")), ("Textures/a/lut.png", TextOf("Textures/a/lut.png")))) };
        Assert.Contains("Tint by Someone", (await Assert.ThrowsAsync<ManagerException>(Fetch)).Message);
    }

    private static void HasOnlyTheDll(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = Assert.Single(zip.Entries);
        Assert.Equal("ReShade64.dll", entry.FullName);
        using var data = entry.Open();
        using var copy = new MemoryStream();
        data.CopyTo(copy);
        Assert.Equal(Dll, copy.ToArray());
    }

    [Fact]
    public void The_dll_is_taken_out_of_the_installer()
    {
        var path = Unpack(Setup(Zip()));
        Assert.Equal("ReShade_Setup_7.0.0.zip", Path.GetFileName(path));
        HasOnlyTheDll(path!);
        HasOnlyTheDll(Unpack(Setup(Zip(), signature: 0))!);
    }

    [Fact]
    public void An_installer_whose_zip_counts_from_the_start_of_the_program_is_read_too()
    {
        var zip = Zip();
        const int program = 9000;
        var end = zip.AsSpan().LastIndexOf("PK\x05\x06"u8);
        var list = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(end + 16));
        BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(end + 16), (uint)(list + program));
        for (var at = list; at < end;)
        {
            var place = zip.AsSpan(at + 42);
            BinaryPrimitives.WriteUInt32LittleEndian(place, BinaryPrimitives.ReadUInt32LittleEndian(place) + program);
            at += 46 + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(at + 28)) + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(at + 30)) + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(at + 32));
        }
        HasOnlyTheDll(Unpack(Setup(zip, program))!);
    }

    [Fact]
    public void What_is_no_installer_of_ReShade_gives_nothing()
    {
        var good = Setup(Zip());
        Assert.Null(Unpack([]));
        Assert.Null(Unpack("MZ just a program"u8.ToArray()));
        Assert.Null(Unpack(Setup("no zip in here"u8.ToArray())));
        Assert.Null(Unpack(Setup(Zip("other.dll"))));
        Assert.Null(Unpack(Setup(Zip(dll: []))));
        Assert.Null(Unpack(good[..^9000]));
        // Damaged inside the dll's data.
        var broken = good.ToArray();
        broken.AsSpan(9000 + 700, 3000).Fill(0xFF);
        Assert.Null(Unpack(broken));
        Assert.Empty(Directory.Exists(Path.Combine(_root, "temp")) ? Directory.GetFiles(Path.Combine(_root, "temp")) : []);
    }

    [Fact]
    public void A_dll_that_unpacks_to_far_more_than_any_ReShade_is_not_taken() =>
        Assert.Null(Unpack(Setup(Zip(dll: new byte[ReShadePaths.MaxDllSize + 1]))));

    [Fact]
    public void A_file_that_cannot_be_read_is_not_called_a_wrong_one() =>
        Assert.ThrowsAny<IOException>(() => new ReShadeSetup().Unpack(Path.Combine(_root, "gone.exe"), _root));

    private Task<string> Fetch(byte[] setup, string? dllSha = null, IProgress<OperationProgress>? progress = null) =>
        new ReShadeSetup(_server, Path.Combine(_root, "program"), Sha(setup), dllSha ?? DllSha, TimeSpan.FromSeconds(5)).FetchAsync(Path.Combine(_root, "temp"), progress, TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_known_release_is_fetched_from_its_site()
    {
        var setup = Setup(Zip());
        _server.Answer = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(setup) };
        var progress = new Texts();
        var path = await Fetch(setup, progress: progress);
        HasOnlyTheDll(path);
        Assert.Equal("ReShade_Setup_6.9.1.zip", Path.GetFileName(path));
        var request = Assert.Single(_server.Asked);
        Assert.Equal("https://reshade.me/downloads/ReShade_Setup_6.9.1.exe", request.RequestUri!.AbsoluteUri);
        Assert.StartsWith("Mirrorgun/", request.Headers.UserAgent.ToString());
        Assert.Contains("正在下载 ReShade…", progress.All);
    }

    [Fact]
    public async Task Another_installer_or_another_dll_in_it_is_refused()
    {
        var setup = Setup(Zip());
        _server.Answer = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([.. setup, 0]) };
        var error = (await Assert.ThrowsAsync<ManagerException>(() => Fetch(setup))).Message;
        Assert.Contains("不一致", error);
        Assert.Contains("ReShade_Setup_6.9.1.exe，不用运行，直接拖进来", error);
        _server.Answer = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(setup) };
        Assert.Contains("不一致", (await Assert.ThrowsAsync<ManagerException>(() => Fetch(setup, Sha([1])))).Message);
    }

    [Fact]
    public async Task Not_reaching_the_site_names_the_site()
    {
        var error = (await Assert.ThrowsAsync<ManagerException>(() => Fetch([1]))).Message;
        Assert.Contains("现在连不上 reshade.me", error);
        Assert.DoesNotContain("GitHub", error);
    }

    [Fact]
    public async Task A_good_copy_beside_the_program_needs_no_connection()
    {
        var setup = Setup(Zip());
        File.WriteAllBytes(Path.Combine(_root, "program", ReShadePaths.DownloadName), setup);
        HasOnlyTheDll(await Fetch(setup));
        Assert.Empty(_server.Asked);
    }

    [Fact]
    public void The_address_the_name_and_the_checksums_are_of_one_release()
    {
        var release = ReShadePaths.KnownReleases[0];
        Assert.Equal(ReShadePaths.DownloadName, $"ReShade_Setup_{release.Version}.exe");
        Assert.EndsWith("/" + ReShadePaths.DownloadName, ReShadePaths.DownloadUrl);
        Assert.Equal((64, 64), (release.DllSha256.Length, release.SetupSha256.Length));
    }
}
