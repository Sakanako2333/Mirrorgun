using System.Text;
using static RonMods.Archives.Tests.RarBuilder;

namespace RonMods.Archives.Tests;

/// <summary>
/// The rar files here are written by <see cref="RarBuilder"/> with the "store" method. They exercise the
/// container handling (names, flags, volumes, solid reading order, checks), not rar decompression.
/// </summary>
public sealed class RarTests : IDisposable
{
    private static readonly byte[] A = Bytes.Pattern(440, 1), B = Bytes.Pattern(200_000, 2), C = "中文内容\n"u8.ToArray();
    private readonly Sandbox _box = new();
    private readonly ArchiveService _service = new();

    public void Dispose() => _box.Dispose();

    private static byte[] Rar5(params byte[][] blocks) => Bytes.Concat([Signature5, .. blocks]);
    private static byte[] Rar4(params byte[][] blocks) => Bytes.Concat([Signature4, .. blocks]);

    [Fact]
    public async Task Extracts_a_rar5_archive()
    {
        var rar = _box.File("mod.rar", Rar5(Main5(), File5("Mods", [], directory: true), File5("Mods/a.pak", A), File5("Mods/中文 名字.pak", C), File5("readme.txt", B), File5("empty.txt", []), End5()));

        var (listing, files) = await _service.RoundTrip(_box.Destination, rar);

        Assert.Equal(["Mods/a.pak", "Mods/中文 名字.pak", "readme.txt", "empty.txt"], listing.Paths());
        Assert.Equal([440, 13, 200_000, 0], listing.Entries.Select(e => e.Size));
        Assert.Equal(A, files["Mods/a.pak"]);
        Assert.Equal(C, files["Mods/中文 名字.pak"]);
        Assert.Equal(B, files["readme.txt"]);
        Assert.Empty(files["empty.txt"]);
    }

    [Fact]
    public async Task Extracts_a_rar4_archive_with_unicode_and_gbk_names()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var rar = _box.File("mod.rar", Rar4(Main4(), File4("Mods", [], directory: true), File4(@"Mods\a.pak", A), File4(@"Mods\中文 名字.pak", C, unicodeName: true),
            File4("", B, rawName: Encoding.GetEncoding(936).GetBytes(@"汉化\国语.pak")), File4("empty.txt", []), End4()));

        var (listing, files) = await _service.RoundTrip(_box.Destination, rar);

        Assert.Equal(["Mods/a.pak", "Mods/中文 名字.pak", "汉化/国语.pak", "empty.txt"], listing.Paths());
        Assert.Equal(A, files["Mods/a.pak"]);
        Assert.Equal(C, files["Mods/中文 名字.pak"]);
        Assert.Equal(B, files["汉化/国语.pak"]);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(4)]
    public async Task A_solid_archive_is_read_in_order_and_gives_the_right_file(int version)
    {
        var rar = _box.File("solid.rar", version == 5
            ? Rar5(Main5(solid: true), File5("a.pak", A), File5("dir", [], directory: true), File5("b.pak", B, solid: true), File5("c.pak", C, solid: true), File5("d.pak", A, solid: true), End5())
            : Rar4(Main4(solid: true), File4("a.pak", A), File4("dir", [], directory: true), File4("b.pak", B, solid: true), File4("c.pak", C, solid: true), File4("d.pak", A, solid: true), End4()));
        var progress = new RecordingProgress();

        await _service.ExtractAsync([rar], new HashSet<string> { "c.pak" }, _box.Destination, progress, Run.Ct);

        Assert.Equal(C, Assert.Single(Run.Tree(_box.Destination)).Value);
        // a and b had to be read to reach c; d is not touched.
        Assert.Equal(A.Length + B.Length + C.Length, progress.Reports[^1].Total);
        Assert.Equal(progress.Reports[^1].Total, progress.Reports[^1].Done);

        var (_, all) = await _service.RoundTrip(Path.Combine(_box.Root, "out2"), rar);
        Assert.Equal(B, all["b.pak"]);
        Assert.Equal(A, all["d.pak"]);
    }

    [Fact]
    public async Task Rar5_escapes_links_and_collisions_are_rejected()
    {
        var rar = _box.File("evil.rar", Rar5(Main5(),
            File5("good.pak", A),
            File5("../escape.txt", B),
            File5("/abs.txt", B),
            File5("C:/drive.txt", B),
            File5("symlink.pak", [], unix: true, attributes: 0xA1FF, extra: Redirect5(1, "/etc/passwd")),
            File5("hardlink.pak", [], extra: Redirect5(4, "good.pak")),
            File5("copy.pak", [], extra: Redirect5(5, "good.pak")),
            File5("junction", [], directory: true, extra: Redirect5(3, @"C:\Windows", directory: true)),
            File5("GOOD.PAK", C),
            File5(@"dir\back.pak", C),
            End5()));

        var (listing, files) = await _service.RoundTrip(_box.Destination, rar);

        // A backslash is no separator in rar 5. On Windows the library replaces it, like WinRAR does.
        Assert.Equal(["good.pak", OperatingSystem.IsWindows() ? "dir-back.pak" : "dir/back.pak"], listing.Paths());
        Assert.Equal(["../escape.txt", "/abs.txt", "C:/drive.txt", "symlink.pak", "hardlink.pak", "copy.pak", "GOOD.PAK"], listing.Rejected.Select(r => r.RawPath.Replace('\\', '/')));
        Assert.Equal(3, listing.Rejected.Count(r => r.Reason.Contains("链接")));
        Assert.Equal(A, files["good.pak"]);
        Assert.Equal(["in", "out"], Directory.EnumerateFileSystemEntries(_box.Root).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Rar4_escapes_and_unix_links_are_rejected()
    {
        var rar = _box.File("evil.rar", Rar4(Main4(), File4("good.pak", A), File4(@"..\escape.txt", B), File4(@"\abs.txt", B), File4(@"C:\drive.txt", B),
            File4("link.pak", "/etc/passwd"u8.ToArray(), host: 3, attributes: 0xA1FF), End4()));

        var listing = await _service.List(rar);

        Assert.Equal(["good.pak"], listing.Paths());
        Assert.Equal(4, listing.Rejected.Count);
        Assert.Contains("链接", listing.Rejected[^1].Reason);
    }

    [Theory]
    [InlineData("rar5 file")]
    [InlineData("rar5 headers")]
    [InlineData("rar4 file")]
    [InlineData("rar4 headers")]
    public async Task Password_protection_is_reported_as_such(string what)
    {
        var bytes = what switch
        {
            "rar5 file" => Rar5(Main5(), File5("secret.pak", A, extra: Encryption5()), End5()),
            "rar5 headers" => Bytes.Concat(Signature5, EncryptedHeaders5(), Bytes.Pattern(64, 5)),
            "rar4 file" => Rar4(Main4(), File4("secret.pak", A, flags: 0x04, salt: [0, 1, 2, 3, 4, 5, 6, 7]), End4()),
            _ => Bytes.Concat(Signature4, Main4(password: true), Bytes.Pattern(64, 5)),
        };

        var error = await Run.Fails(() => _service.List(_box.File("secret.rar", bytes)));

        Assert.Contains("密码", error.Message);
        Assert.False(error.IsDamaged);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(4)]
    public async Task A_wrong_checksum_fails_and_leaves_nothing_behind(int version)
    {
        var rar = _box.File("bad.rar", version == 5
            ? Rar5(Main5(), File5("ok.pak", A), File5("bad.pak", B, crc: 0x12345678), End5())
            : Rar4(Main4(), File4("ok.pak", A), File4("bad.pak", B, crc: 0x12345678), End4()));

        var error = await Run.Fails(() => _service.Extract(rar, _box.Destination, "ok.pak", "bad.pak"));

        Assert.Contains("bad.pak", error.Message);
        Assert.Contains("损坏", error.Message);
        Run.AssertNothingWritten(_box);
    }

    [Fact]
    public async Task A_truncated_archive_is_reported_as_damaged()
    {
        var bytes = Rar5(Main5(), File5("a.pak", B), File5("b.pak", B), End5());

        var error = await Run.Fails(async () =>
        {
            var path = _box.File("cut.rar", bytes[..^150_000]);
            var listing = await _service.List(path);
            await _service.ExtractAsync([path], listing.Paths().ToHashSet(), _box.Destination, null, Run.Ct);
        });

        Assert.Contains("损坏", error.Message);
        Run.AssertNothingWritten(_box);
    }

    private (string Part1, string Part2) Rar5Volumes(string baseName = "set")
    {
        byte[] head = B[..80_000], tail = B[80_000..];
        var part1 = _box.File($"{baseName}.part1.rar", Rar5(Main5(volume: true), File5("a.pak", A), File5("big.pak", B, storedData: head, headerFlags: 0x10, crc: Bytes.Crc(head)), End5(more: true)));
        var part2 = _box.File($"{baseName}.part2.rar", Rar5(Main5(volume: true, volumeNumber: 1), File5("big.pak", B, storedData: tail, headerFlags: 0x08), File5("c.pak", C), End5()));
        return (part1, part2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rar5_volumes_work_whichever_part_is_dropped(bool dropSecond)
    {
        var (part1, part2) = Rar5Volumes();

        var (listing, files) = await _service.RoundTrip(_box.Destination, dropSecond ? part2 : part1);

        Assert.Equal("set.part1.rar", listing.SourceName);
        Assert.Equal(["a.pak", "big.pak", "c.pak"], listing.Paths());
        Assert.Equal(B.Length, listing.Entries[1].Size);
        Assert.Equal(A, files["a.pak"]);
        Assert.Equal(B, files["big.pak"]);
        Assert.Equal(C, files["c.pak"]);
    }

    [Fact]
    public async Task Rar5_volumes_dropped_together_are_one_archive()
    {
        var (part1, part2) = Rar5Volumes();

        var listing = await _service.List(part2, part1);

        Assert.Equal(["a.pak", "big.pak", "c.pak"], listing.Paths());
    }

    [Fact]
    public async Task Old_style_rar4_volumes_work()
    {
        byte[] head = B[..80_000], tail = B[80_000..];
        var first = _box.File("set.rar", Rar4(Main4(volume: true, first: true), File4("a.pak", A), File4("big.pak", B, storedData: head, flags: 0x02, crc: Bytes.Crc(head)), End4(more: true)));
        var second = _box.File("set.r00", Rar4(Main4(volume: true), File4("big.pak", B, storedData: tail, flags: 0x01), File4("c.pak", C), End4()));

        var (listing, files) = await _service.RoundTrip(_box.Destination, second);
        var again = await _service.List(first);

        Assert.Equal("set.rar", listing.SourceName);
        Assert.Equal(["a.pak", "big.pak", "c.pak"], listing.Paths());
        Assert.Equal(listing.Paths(), again.Paths());
        Assert.Equal(B, files["big.pak"]);
        Assert.Equal(C, files["c.pak"]);
    }

    [Fact]
    public async Task Missing_volumes_are_named()
    {
        var (part1, part2) = Rar5Volumes();
        File.Move(part2, Path.Combine(Path.GetDirectoryName(part2)!, "set.part3.rar"));
        var lonelyFirst = Rar5Volumes("alone").Part1;
        File.Delete(Path.Combine(Path.GetDirectoryName(lonelyFirst)!, "alone.part2.rar"));

        var gap = await Run.Fails(() => _service.List(part1));
        var noSecond = await Run.Fails(() => _service.List(lonelyFirst));

        Assert.Contains("set.part2.rar", gap.Message);
        Assert.Contains("分卷", noSecond.Message);
        Assert.Contains("同一个文件夹", noSecond.Message);
    }
}
