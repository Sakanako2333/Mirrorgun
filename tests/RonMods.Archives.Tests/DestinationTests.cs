using RonMods.Contracts;

namespace RonMods.Archives.Tests;

public sealed class DestinationTests : IDisposable
{
    private readonly Sandbox _box = new();
    private readonly ArchiveService _service = new();

    public void Dispose() => _box.Dispose();

    private string GoodZip() => _box.File("good.zip", new ZipBuilder().Add("Mods/a.pak", Bytes.Pattern(1000)).Add("b.pak", [1]).Build());
    private string BadZip() => _box.File("bad.zip", new ZipBuilder().Add("Mods/a.pak", Bytes.Pattern(1000)).Add(new ZipBuilder.Entry { Name = "b.pak"u8.ToArray(), Data = [1], Crc = 1 }).Build());

    [Fact]
    public async Task A_destination_that_holds_files_is_refused_and_left_untouched()
    {
        Directory.CreateDirectory(Path.Combine(_box.Destination, "keep"));
        File.WriteAllText(Path.Combine(_box.Destination, "keep", "mine.txt"), "mine");

        var error = await Run.Fails(() => _service.Extract(GoodZip(), _box.Destination, "b.pak"));

        Assert.Contains("已经有文件", error.Message);
        Assert.Equal(["keep/mine.txt"], Run.Tree(_box.Destination).Keys);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(_box.Destination, "keep", "mine.txt")));
    }

    [Fact]
    public async Task A_destination_that_is_a_file_is_refused_and_left_untouched()
    {
        File.WriteAllText(_box.Destination, "mine");

        await Run.Fails(() => _service.Extract(GoodZip(), _box.Destination, "b.pak"));

        Assert.Equal("mine", File.ReadAllText(_box.Destination));
    }

    [Fact]
    public async Task An_existing_empty_destination_is_used_and_emptied_again_on_failure()
    {
        Directory.CreateDirectory(_box.Destination);

        await _service.Extract(GoodZip(), _box.Destination, "Mods/a.pak", "b.pak");
        Assert.Equal(2, Run.Tree(_box.Destination).Count);

        var second = Directory.CreateDirectory(Path.Combine(_box.Root, "second")).FullName;
        await Run.Fails(() => _service.Extract(BadZip(), second, "Mods/a.pak", "b.pak"));
        Assert.True(Directory.Exists(second));
        Assert.Empty(Directory.EnumerateFileSystemEntries(second));
    }

    [Fact]
    public async Task Extracting_nothing_creates_an_empty_destination()
    {
        await _service.Extract(GoodZip(), _box.Destination);

        Assert.Empty(Directory.EnumerateFileSystemEntries(_box.Destination));
    }

    [Fact]
    public async Task Too_little_free_space_is_noticed_before_anything_is_written()
    {
        string? asked = null;
        var service = new ArchiveService(folder => { asked = folder; return 500; });

        var error = await Run.Fails(() => service.Extract(GoodZip(), _box.Destination, "Mods/a.pak", "b.pak"));

        Assert.Contains("磁盘空间不足", error.Message);
        Assert.Contains("500 字节", error.Message);
        Assert.Equal(Path.GetFullPath(_box.Destination), asked);
        Run.AssertNothingWritten(_box);
    }

    [Fact]
    public async Task Unknown_free_space_does_not_block_and_the_real_disk_reports_a_number()
    {
        await new ArchiveService(_ => null).Extract(GoodZip(), _box.Destination, "b.pak");

        Assert.Single(Run.Tree(_box.Destination));
        Assert.True(DiskSpace.Free(_box.Root) > 0);
    }

    [Fact]
    public async Task A_source_that_cannot_be_read_any_more_fails_cleanly()
    {
        _box.File("Mod/a.pak", Bytes.Pattern(1000));
        var b = _box.File("Mod/b.pak", Bytes.Pattern(2000));
        var folder = Path.GetDirectoryName(b)!;
        var listing = await _service.List(folder);
        File.Delete(b);

        var error = await Run.Fails(() => _service.ExtractAsync([folder], listing.Paths().ToHashSet(), _box.Destination, null, Run.Ct));

        Assert.Contains("b.pak", error.Message);
        Run.AssertNothingWritten(_box);
    }

    [Fact]
    public async Task Listing_and_extraction_messages_say_what_happened_to_the_files()
    {
        var listError = await Run.Fails(() => _service.List(_box.File("cut.zip", [0x50, 0x4B, 0x03, 0x04, 1, 2, 3])));
        var extractError = await Run.Fails(() => _service.Extract(BadZip(), _box.Destination, "Mods/a.pak", "b.pak"));

        Assert.Contains("没有写入任何文件", listError.Message);
        Assert.Contains("已解压出的部分已经删除", extractError.Message);
        Assert.DoesNotContain("!", listError.Message + extractError.Message);
        Assert.DoesNotContain("！", listError.Message + extractError.Message);
        Assert.IsType<ArchiveException>(extractError);
    }
}

public sealed class NameDecoderTests
{
    private static string[] Decode(int codePage, params string[] names)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var encoding = SharpCompress.Common.ArchiveEncodingExtensions.GetDecoder(NameDecoder.CreateEncoding());
        var keys = names.Select(n => System.Text.Encoding.GetEncoding(codePage).GetBytes(n)).Select(b => encoding(b, 0, b.Length, SharpCompress.Common.EncodingType.Default)).ToList();
        return NameDecoder.Decode(keys);
    }

    [Theory]
    [InlineData(936, "汉化补丁/武器音效.bank", "说明.txt")]
    [InlineData(936, "乗/a.pak", "plain.txt")]
    [InlineData(936, "繁體中文語音/說明.txt", "a.pak")]
    [InlineData(866, "Привет/мод.pak", "readme.txt")]
    [InlineData(1251, "Русская озвучка/Звуки оружия.bank", "readme.txt")]
    [InlineData(65001, "中文/ユニコード/Привет.pak", "x")]
    [InlineData(437, "plain/ascii only.pak", "x")]
    public void Names_come_back_as_they_were_written(int codePage, string first, string second)
    {
        Assert.Equal([first, second], Decode(codePage, first, second));
    }

    [Fact]
    public void The_same_names_always_decode_the_same_way()
    {
        var once = Decode(936, "汉化/中文名.pak", "readme.txt", "音效/枪声.bank");
        var twice = Decode(936, "汉化/中文名.pak", "readme.txt", "音效/枪声.bank");

        Assert.Equal(once, twice);
    }

    [Fact]
    public void Bytes_that_fit_no_expected_code_page_still_give_a_usable_name()
    {
        var decoder = SharpCompress.Common.ArchiveEncodingExtensions.GetDecoder(NameDecoder.CreateEncoding());
        byte[] bytes = [0x61, 0xFF, 0x80, 0x2E, 0x70, 0x61, 0x6B];

        var name = Assert.Single(NameDecoder.Decode([decoder(bytes, 0, bytes.Length, SharpCompress.Common.EncodingType.Default)]));

        Assert.Equal(7, name.Length);
        Assert.StartsWith("a", name);
        Assert.EndsWith(".pak", name);
        Assert.DoesNotContain(name, char.IsSurrogate);
    }
}
