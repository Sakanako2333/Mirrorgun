using System.Text;
using RonMods.Contracts;

namespace RonMods.Archives.Tests;

public sealed class ZipTests : IDisposable
{
    private static readonly Encoding Gbk = CodePage(936);
    private readonly Sandbox _box = new();
    private readonly ArchiveService _service = new();

    public void Dispose() => _box.Dispose();

    private static Encoding CodePage(int id)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(id);
    }

    private static ZipBuilder.Entry Raw(byte[] name, byte[] data, int flags = 0) => new() { Name = name, Data = data, Flags = flags };

    [Fact]
    public async Task Extracts_deflated_and_stored_files_and_ignores_folders_and_junk()
    {
        var pak = Bytes.Pattern(300_000);
        var zip = _box.File("Forest House-1235-1-0.zip", new ZipBuilder()
            .Add("Mods/", [], deflate: false)
            .Add("Mods/pakchunk99-Forest_P.pak", pak)
            .Add("Mods/stored.bank", Bytes.Pattern(5000, 2), deflate: false)
            .Add("Mods/empty.txt", [])
            .Add("__MACOSX/Mods/._pakchunk99-Forest_P.pak", [1, 2, 3])
            .Add("Mods/.DS_Store", [1])
            .Add("Mods/Thumbs.db", [1])
            .Add("desktop.ini", [1])
            .Build());

        var (listing, files) = await _service.RoundTrip(_box.Destination, zip);

        Assert.Equal("Forest House-1235-1-0.zip", listing.SourceName);
        Assert.Equal([new("Mods/pakchunk99-Forest_P.pak", 300_000) { Crc = Bytes.Crc(pak) }, new("Mods/stored.bank", 5000) { Crc = Bytes.Crc(Bytes.Pattern(5000, 2)) }, new PackageEntry("Mods/empty.txt", 0)], listing.Entries);
        Assert.Empty(listing.Rejected);
        Assert.Equal(3, files.Count);
        Assert.Equal(pak, files["Mods/pakchunk99-Forest_P.pak"]);
        Assert.Equal(Bytes.Pattern(5000, 2), files["Mods/stored.bank"]);
        Assert.Empty(files["Mods/empty.txt"]);
    }

    [Fact]
    public async Task Extracts_only_the_requested_entries()
    {
        var zip = _box.File("a.zip", new ZipBuilder().Add("one.pak", [1]).Add("sub/two.pak", [2, 2]).Add("three.pak", [3]).Build());

        await _service.Extract(zip, _box.Destination, "sub/two.pak");

        Assert.Equal(["sub/two.pak"], Run.Tree(_box.Destination).Keys);
    }

    [Fact]
    public async Task Paths_that_leave_the_destination_are_rejected_and_never_written()
    {
        var zip = _box.File("slip.zip", new ZipBuilder()
            .Add("good.pak", [1, 2, 3])
            .Add("../evil.txt", [9])
            .Add("Mods/../../evil2.txt", [9])
            .Add("/abs.txt", [9])
            .Add("C:/Windows/evil.dll", [9])
            .Add(@"Mods\..\..\evil3.txt", [9])
            .Add(@"\\server\share\evil4.txt", [9])
            .Add("Mods/CON.pak", [9])
            .Add("Mods/trailing. /x.pak", [9])
            .Add("Mods/a?b.pak", [9])
            .Add(@"Mods\back\slash.pak", [4])
            .Build());

        var (listing, files) = await _service.RoundTrip(_box.Destination, zip);

        Assert.Equal(["good.pak", "Mods/back/slash.pak"], listing.Paths());
        Assert.Equal(9, listing.Rejected.Count);
        Assert.All(listing.Rejected, r => Assert.False(string.IsNullOrWhiteSpace(r.Reason)));
        Assert.Contains(listing.Rejected, r => r.RawPath == "../evil.txt" && r.Reason.Contains("跳出"));
        Assert.Equal(["Mods/back/slash.pak", "good.pak"], files.Keys.Order(StringComparer.Ordinal));
        // Everything inside the sandbox is either the input or the destination.
        Assert.Equal(["in", "out"], Directory.EnumerateFileSystemEntries(_box.Root).Select(Path.GetFileName).Order());
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(_box.Root)!, "evil*"));
    }

    [Fact]
    public async Task Asking_for_a_rejected_or_unknown_entry_fails_without_creating_the_destination()
    {
        var zip = _box.File("slip.zip", new ZipBuilder().Add("good.pak", [1]).Add("../evil.txt", [9]).Build());

        var error = await Run.Fails(() => _service.Extract(zip, _box.Destination, "good.pak", "../evil.txt"));

        Assert.Contains("../evil.txt", error.Message);
        Run.AssertNothingWritten(_box);
    }

    [Fact]
    public async Task The_name_in_the_central_directory_decides_where_a_file_goes()
    {
        // Some scanners read the local header and some the central directory; a hostile zip makes them differ.
        var zip = _box.File("mismatch.zip", new ZipBuilder().Add(new ZipBuilder.Entry { Name = "safe.pak"u8.ToArray(), LocalName = "../evil.exe"u8.ToArray(), Data = [1, 2] }).Build());

        var (listing, files) = await _service.RoundTrip(_box.Destination, zip);

        Assert.Equal(["safe.pak"], listing.Paths());
        Assert.Equal(["safe.pak"], files.Keys);
        Assert.Equal(["in", "out"], Directory.EnumerateFileSystemEntries(_box.Root).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task Gbk_names_without_the_utf8_flag_are_decoded_and_extracted_under_the_listed_names()
    {
        var zip = _box.File("汉化.zip", new ZipBuilder()
            .Add(Raw(Gbk.GetBytes("汉化补丁/中文语音包.pak"), [1]))
            .Add(Raw(Gbk.GetBytes("汉化补丁/说明.txt"), [2]))
            .Add(Raw("plain/ascii.pak"u8.ToArray(), [3]))
            .Add(Raw(Encoding.UTF8.GetBytes("utf8无标志/文件.pak"), [4]))
            .Add(Raw(Encoding.UTF8.GetBytes("utf8有标志/文件.pak"), [5], flags: 0x800))
            .Build());

        var (listing, files) = await _service.RoundTrip(_box.Destination, zip);

        string[] expected = ["汉化补丁/中文语音包.pak", "汉化补丁/说明.txt", "plain/ascii.pak", "utf8无标志/文件.pak", "utf8有标志/文件.pak"];
        Assert.Equal(expected, listing.Paths());
        Assert.Empty(listing.Rejected);
        Assert.Equal(expected.Order(StringComparer.Ordinal), files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal([1], files["汉化补丁/中文语音包.pak"]);
    }

    [Fact]
    public async Task A_gbk_character_whose_second_byte_is_a_backslash_is_not_split_into_folders()
    {
        // 乗 is 0x81 0x5C in GBK.
        var zip = _box.File("a.zip", new ZipBuilder().Add(Raw(Gbk.GetBytes("乗/a.pak"), [1])).Build());

        var listing = await _service.List(zip);

        Assert.Equal(["乗/a.pak"], listing.Paths());
    }

    [Fact]
    public async Task Russian_dos_names_are_not_turned_into_chinese()
    {
        var zip = _box.File("ru.zip", new ZipBuilder().Add(Raw(CodePage(866).GetBytes("Привет/мод.pak"), [1])).Build());

        var listing = await _service.List(zip);

        Assert.Equal(["Привет/мод.pak"], listing.Paths());
    }

    [Fact]
    public async Task Names_that_differ_only_in_case_keep_the_first_and_reject_the_second()
    {
        var zip = _box.File("case.zip", new ZipBuilder()
            .Add("Mods/Weapons.bank", [1])
            .Add("mods/WEAPONS.BANK", [2, 2])
            .Add("Mods/other.pak", [3])
            .Add("MODS/weapons.bank/inside.txt", [4])
            .Add("Mods/Other.pak/", [], deflate: false)
            .Add("Mods", [5])
            .Build());

        var (listing, files) = await _service.RoundTrip(_box.Destination, zip);

        Assert.Equal(["Mods/Weapons.bank", "Mods/other.pak"], listing.Paths());
        Assert.Equal(["mods/WEAPONS.BANK", "MODS/weapons.bank/inside.txt", "Mods"], listing.Rejected.Select(r => r.RawPath));
        Assert.Contains("大小写", listing.Rejected[0].Reason);
        Assert.Equal([1], files["Mods/Weapons.bank"]);
        Assert.Equal(2, files.Count);
    }

    [Fact]
    public async Task Symbolic_links_inside_a_zip_are_rejected()
    {
        var zip = _box.File("link.zip", new ZipBuilder()
            .Add("real.pak", [1])
            .Add(new ZipBuilder.Entry { Name = "link.pak"u8.ToArray(), Data = "/etc/passwd"u8.ToArray(), Deflate = false, MadeBy = (3 << 8) | 20, ExternalAttributes = 0xA1FFu << 16 })
            .Add(new ZipBuilder.Entry { Name = "junction"u8.ToArray(), Data = [1], ExternalAttributes = 0x420 })
            .Build());

        var (listing, files) = await _service.RoundTrip(_box.Destination, zip);

        Assert.Equal(["real.pak"], listing.Paths());
        Assert.Equal(["link.pak", "junction"], listing.Rejected.Select(r => r.RawPath));
        Assert.All(listing.Rejected, r => Assert.Contains("链接", r.Reason));
        Assert.Equal(["real.pak"], files.Keys);
    }

    [Fact]
    public async Task A_password_protected_zip_is_reported_as_such()
    {
        var zip = _box.File("secret.zip", new ZipBuilder().Add("Mods/", [], deflate: false).Add(Raw("enc.pak"u8.ToArray(), new byte[40], flags: 1)).Build());

        var error = await Run.Fails(() => _service.List(zip));

        Assert.Contains("密码", error.Message);
        Assert.False(error.IsDamaged);
        Assert.Contains("secret.zip", error.Message);
    }

    [Fact]
    public async Task Single_protected_entries_are_rejected_and_the_rest_stays_usable()
    {
        var zip = _box.File("mixed.zip", new ZipBuilder().Add("readme.txt", [1]).Add(Raw("enc.pak"u8.ToArray(), new byte[40], flags: 1)).Build());

        var (listing, files) = await _service.RoundTrip(_box.Destination, zip);

        Assert.Equal(["readme.txt"], listing.Paths());
        Assert.Contains("密码", Assert.Single(listing.Rejected).Reason);
        Assert.Equal(["readme.txt"], files.Keys);
    }

    [Fact]
    public async Task Folder_entries_written_with_backslashes_do_not_block_their_files()
    {
        var zip = _box.File("win.zip", new ZipBuilder().Add(@"Mods\", [], deflate: false).Add(@"Mods\Sub\", [], deflate: false).Add(@"Mods\Sub\a.pak", [1]).Build());

        var listing = await _service.List(zip);

        Assert.Equal(["Mods/Sub/a.pak"], listing.Paths());
        Assert.Empty(listing.Rejected);
    }

    [Fact]
    public async Task Names_too_long_for_windows_are_rejected_and_paths_too_deep_fail_cleanly()
    {
        // Longer than the 32767 characters that Windows can handle at all; .NET itself has no 260 limit.
        var deep = string.Join('/', Enumerable.Repeat(new string('d', 200), 170)) + "/a.pak";
        var zip = _box.File("long.zip", new ZipBuilder().Add("ok.pak", [1]).Add(new string('n', 300) + ".pak", [2]).Add(deep, [3]).Build());

        var listing = await _service.List(zip);
        var error = await Run.Fails(() => _service.Extract(zip, _box.Destination, "ok.pak", deep));

        Assert.Equal(["ok.pak", deep], listing.Paths());
        Assert.Contains("255", Assert.Single(listing.Rejected).Reason);
        Assert.Contains("路径太长", error.Message);
        Run.AssertNothingWritten(_box);
    }

    [Fact]
    public async Task An_entry_that_unpacks_to_more_than_it_declares_stops_the_extraction()
    {
        // 20 MB of zeros that claim to be 1000 bytes: the shape of a decompression bomb.
        var zip = _box.File("bomb.zip", new ZipBuilder().Add("ok.pak", [1]).Add(new ZipBuilder.Entry { Name = "small.pak"u8.ToArray(), Data = new byte[20_000_000], DeclaredSize = 1000 }).Build());
        var listing = await _service.List(zip);
        Assert.Equal(1000, listing.Entries[1].Size);

        var error = await Run.Fails(() => _service.Extract(zip, _box.Destination, "ok.pak", "small.pak"));

        Assert.Contains("small.pak", error.Message);
        Assert.Contains("已经删除", error.Message);
        Run.AssertNothingWritten(_box);
    }

    [Theory]
    [InlineData("shorter than declared")]
    [InlineData("wrong checksum")]
    [InlineData("wrong checksum, stored")]
    public async Task A_damaged_entry_fails_and_leaves_nothing_behind(string what)
    {
        var name = "bad.pak"u8.ToArray();
        var entry = what switch
        {
            "shorter than declared" => new ZipBuilder.Entry { Name = name, Data = Bytes.Pattern(3000), DeclaredSize = 100_000 },
            "wrong checksum" => new ZipBuilder.Entry { Name = name, Data = Bytes.Pattern(3000), Crc = 0x12345678 },
            _ => new ZipBuilder.Entry { Name = name, Data = Bytes.Pattern(3000), Crc = 0x12345678, Deflate = false },
        };
        var zip = _box.File("damaged.zip", new ZipBuilder().Add("good.pak", Bytes.Pattern(50_000)).Add(entry).Build());

        var error = await Run.Fails(() => _service.Extract(zip, _box.Destination, "good.pak", "bad.pak"));

        Assert.Contains("损坏", error.Message);
        Run.AssertNothingWritten(_box);
    }

    [Fact]
    public async Task Corrupted_compressed_data_fails_and_leaves_nothing_behind()
    {
        var bytes = new ZipBuilder().Add("a.pak", Bytes.Pattern(200_000)).Add("b.pak", Bytes.Pattern(1000, 3)).Build();
        bytes.AsSpan(60, 40).Fill(0xFF);
        var zip = _box.File("corrupt.zip", bytes);

        var error = await Run.Fails(() => _service.Extract(zip, _box.Destination, "a.pak", "b.pak"));

        Assert.Contains("损坏", error.Message);
        Run.AssertNothingWritten(_box);
    }

    [Fact]
    public async Task A_truncated_download_is_reported_as_damaged()
    {
        var bytes = new ZipBuilder().Add("a.pak", Bytes.Pattern(200_000)).Add("b.pak", Bytes.Pattern(100_000, 3), deflate: false).Build();
        var zip = _box.File("half.zip", bytes[..(bytes.Length / 2)]);

        var error = await Run.Fails(() => _service.List(zip));

        Assert.Contains("损坏", error.Message);
        Assert.Contains("没有写入任何文件", error.Message);
    }

    [Theory]
    [InlineData("<html><body>404 Not Found</body></html>")]
    [InlineData("")]
    public async Task A_file_that_only_has_an_archive_extension_is_not_an_archive(string content)
    {
        foreach (var name in (string[])["page.zip", "page.7z", "page.rar"])
        {
            var path = _box.File(name, Encoding.ASCII.GetBytes(content));

            var error = await Run.Fails(() => _service.List(path));

            Assert.Contains("不是 zip、7z 或 rar 压缩包", error.Message);
            Assert.Contains(name, error.Message);
        }
    }

    [Fact]
    public async Task An_empty_zip_lists_nothing()
    {
        var listing = await _service.List(_box.File("empty.zip", new ZipBuilder().Build()));

        Assert.Empty(listing.Entries);
        Assert.Empty(listing.Rejected);
    }

    [Fact]
    public async Task Cancelling_during_extraction_removes_the_destination()
    {
        var zip = _box.File("big.zip", new ZipBuilder().Add("first.pak", Bytes.Pattern(1_000_000)).Add("big.pak", Bytes.Pattern(20_000_000), deflate: false).Add("last.pak", [1]).Build());
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Run.Ct);
        // The first report arrives when the first file is started, so the cancellation lands in the middle of the work.
        var progress = new RecordingProgress { OnReport = _ => cancel.Cancel() };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ExtractAsync([zip], new HashSet<string> { "first.pak", "big.pak", "last.pak" }, _box.Destination, progress, cancel.Token));

        Assert.All(progress.Reports, r => Assert.InRange(r.Done, 0, 1_000_000));
        Run.AssertNothingWritten(_box);
    }

    [Fact]
    public void Cancelling_in_the_middle_of_a_file_stops_within_one_buffer()
    {
        using var cancel = new CancellationTokenSource();
        var source = new CancellingStream(length: 50_000_000, cancelAfter: 3_000_000, cancel);
        var extraction = new Extraction(Destination.Prepare(_box.Destination), new ProgressMeter(null, source.Length), "big.zip", new Watch(cancel.Token));

        Assert.ThrowsAny<OperationCanceledException>(() => extraction.Write(source, new PlanItem("big.pak", source.Length, 0), null, mayHoldMore: true));

        Assert.InRange(source.Position, 3_000_000, 3_000_000 + (256 * 1024));
    }

    private sealed class CancellingStream(long length, long cancelAfter, CancellationTokenSource cancel) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get; set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = (int)Math.Min(count, length - Position);
            Position += read;
            if (Position >= cancelAfter) cancel.Cancel();
            return read;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_token_that_is_already_cancelled_does_nothing()
    {
        var zip = _box.File("a.zip", new ZipBuilder().Add("a.pak", [1]).Build());
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ListAsync([zip], cancel.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _service.ExtractAsync([zip], new HashSet<string> { "a.pak" }, _box.Destination, null, cancel.Token));
        Run.AssertNothingWritten(_box);
    }

    [Fact]
    public async Task Progress_counts_bytes_up_to_the_total_without_flooding()
    {
        var builder = new ZipBuilder();
        var names = new HashSet<string>();
        long total = 0;
        for (var i = 0; i < 3000; i++)
        {
            var data = Bytes.Pattern(2000 + (i % 700), i);
            builder.Add($"VO_MOD/SWATJudge/line_{i:0000}.ogg", data);
            names.Add($"VO_MOD/SWATJudge/line_{i:0000}.ogg");
            total += data.Length;
        }
        var zip = _box.File("voice.zip", builder.Build());
        var progress = new RecordingProgress();

        await _service.ExtractAsync([zip], names, _box.Destination, progress, Run.Ct);

        var reports = progress.Reports;
        Assert.Equal(3000, Run.Tree(_box.Destination).Count);
        Assert.All(reports, r => Assert.Equal(total, r.Total));
        Assert.Equal(reports.Select(r => r.Done).Order(), reports.Select(r => r.Done));
        Assert.Equal(total, reports[^1].Done);
        Assert.All(reports, r => Assert.False(string.IsNullOrWhiteSpace(r.Message)));
        // One report per file would be 3000; the UI needs a few per second.
        Assert.InRange(reports.Count, 2, 300);
    }
}
