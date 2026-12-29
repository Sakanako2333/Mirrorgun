namespace RonMods.Archives.Tests;

public sealed class SevenZipTests : IDisposable
{
    private static readonly byte[] A = Bytes.Pattern(440, 1), B = Bytes.Pattern(300_000, 2), C = "中文内容\n"u8.ToArray(), D = Bytes.Pattern(570, 4);
    private readonly Sandbox _box = new();
    private readonly ArchiveService _service = new();

    public void Dispose() => _box.Dispose();

    [Theory]
    [InlineData("solid-lzma1.7z")]
    [InlineData("solid-lzma2.7z")]
    public async Task Extracts_a_real_solid_archive_completely(string fixture)
    {
        var (listing, files) = await _service.RoundTrip(_box.Destination, Fixture.PathOf(fixture));

        var expected = Fixture.Expected();
        Assert.Equal(fixture, listing.SourceName);
        Assert.Empty(listing.Rejected);
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), listing.Paths().Order(StringComparer.Ordinal));
        Assert.All(listing.Entries, e => Assert.Equal(expected[e.Path].Length, e.Size));
        Assert.Equal(expected.Count, files.Count);
        Assert.All(expected, e => Assert.Equal(e.Value, files[e.Key]));
        Assert.Equal((1, false), _service.LastSevenZipRun);
    }

    [Fact]
    public async Task Extracts_a_real_ppmd_archive()
    {
        var (_, files) = await _service.RoundTrip(_box.Destination, Fixture.PathOf("solid-ppmd.7z"));

        var expected = Fixture.Expected(voiceOnly: true);
        Assert.Equal(expected.Count, files.Count);
        Assert.All(expected, e => Assert.Equal(e.Value, files[e.Key]));
    }

    [Fact]
    public async Task Picking_a_few_files_out_of_a_solid_block_reads_the_block_once()
    {
        var expected = Fixture.Expected();
        string[] wanted = ["Mods/VO/line_003.ogg", "Mods/VO/line_058.ogg", "说明/读我.txt", "empty.txt"];
        var progress = new RecordingProgress();

        await _service.ExtractAsync([Fixture.PathOf("solid-lzma2.7z")], wanted.ToHashSet(), _box.Destination, progress, Run.Ct);

        var files = Run.Tree(_box.Destination);
        Assert.Equal(wanted.Order(StringComparer.Ordinal), files.Keys.Order(StringComparer.Ordinal));
        Assert.All(wanted, w => Assert.Equal(expected[w], files[w]));
        // One decompression pass, not one per file: this is what keeps a 3000-file voice pack from taking hours.
        Assert.Equal((1, false), _service.LastSevenZipRun);
        // Data in front of a wanted file has to be decompressed too, and counts as work to do.
        Assert.True(progress.Reports[^1].Total > wanted.Sum(w => expected[w].Length));
        Assert.Equal(progress.Reports[^1].Total, progress.Reports[^1].Done);
    }

    [Fact]
    public async Task Handles_several_blocks_empty_files_and_folder_entries()
    {
        var archive = _box.File("blocks.7z", new SevenZipBuilder()
            .Block(("f1/a.pak", A), ("f1/b.pak", B))
            .Block(("f2/c.pak", C), ("f2/d.pak", D))
            .EmptyFile("e1.txt").EmptyFile("f1/e2.txt").Folder("f1").Folder("emptyFolder")
            .Build());

        var (listing, files) = await _service.RoundTrip(_box.Destination, archive);

        Assert.Equal(["f1/a.pak", "f1/b.pak", "f2/c.pak", "f2/d.pak", "e1.txt", "f1/e2.txt"], listing.Paths());
        Assert.Equal(A, files["f1/a.pak"]);
        Assert.Equal(B, files["f1/b.pak"]);
        Assert.Equal(C, files["f2/c.pak"]);
        Assert.Equal(D, files["f2/d.pak"]);
        Assert.Empty(files["e1.txt"]);
        Assert.Empty(files["f1/e2.txt"]);
        Assert.Equal((2, false), _service.LastSevenZipRun);
    }

    [Fact]
    public async Task Only_the_blocks_that_hold_wanted_files_are_opened()
    {
        var archive = _box.File("blocks.7z", new SevenZipBuilder().Block(("f1/a.pak", A), ("f1/b.pak", B)).Block(("f2/c.pak", C), ("f2/d.pak", D)).Build());

        await _service.Extract(archive, _box.Destination, "f2/d.pak");

        Assert.Equal(D, Assert.Single(Run.Tree(_box.Destination)).Value);
        Assert.Equal((1, false), _service.LastSevenZipRun);
    }

    [Fact]
    public async Task A_zero_length_file_at_the_start_of_a_block_does_not_shift_the_files_after_it()
    {
        // The library's "first file of a block" mark sits on the zero-length file here.
        var archive = _box.File("zero.7z", new SevenZipBuilder()
            .Block(("zero.txt", []), ("a.pak", A))
            .EmptyFile("nostream.txt")
            .Block(("zero2.txt", []), ("b.pak", B), ("mid.txt", []), ("c.pak", C))
            .Build());

        var (listing, files) = await _service.RoundTrip(_box.Destination, archive);

        Assert.Equal(7, listing.Entries.Count);
        Assert.Equal(A, files["a.pak"]);
        Assert.Equal(B, files["b.pak"]);
        Assert.Equal(C, files["c.pak"]);
        Assert.Empty(files["zero.txt"]);
        Assert.Empty(files["zero2.txt"]);
        Assert.Empty(files["mid.txt"]);
        Assert.Empty(files["nostream.txt"]);
    }

    [Fact]
    public async Task Unsafe_paths_links_and_case_collisions_are_rejected()
    {
        var archive = _box.File("evil.7z", new SevenZipBuilder()
            .Block(new SevenZipBuilder.File("Mods/good.pak", A),
                new SevenZipBuilder.File("../escape.txt", C),
                new SevenZipBuilder.File(@"Mods\..\..\bslash.pak", C),
                new SevenZipBuilder.File("C:/evil.txt", C),
                new SevenZipBuilder.File("Mods/GOOD.PAK", C),
                new SevenZipBuilder.File("Mods/unixlink.pak", "/etc/passwd"u8.ToArray(), 0xA1FF8020),
                new SevenZipBuilder.File("Mods/winlink.pak", [1], 0x420),
                new SevenZipBuilder.File("Mods/last.pak", D))
            .Build());

        var (listing, files) = await _service.RoundTrip(_box.Destination, archive);

        Assert.Equal(["Mods/good.pak", "Mods/last.pak"], listing.Paths());
        Assert.Equal(6, listing.Rejected.Count);
        Assert.Equal(2, listing.Rejected.Count(r => r.Reason.Contains("链接")));
        Assert.Equal(A, files["Mods/good.pak"]);
        Assert.Equal(D, files["Mods/last.pak"]);
        Assert.Equal(["in", "out"], Directory.EnumerateFileSystemEntries(_box.Root).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task A_password_protected_archive_is_reported_as_such()
    {
        var archive = _box.File("secret.7z", new SevenZipBuilder().Block(("secret.pak", new byte[64])).EmptyFile("empty.txt").Encrypted().Build());

        var error = await Run.Fails(() => _service.List(archive));

        Assert.Contains("密码", error.Message);
        Assert.False(error.IsDamaged);
    }

    [Fact]
    public async Task An_archive_without_password_may_contain_empty_files()
    {
        // The library flags stream-less files as encrypted; that must not be mistaken for a password.
        var listing = await _service.List(_box.File("plain.7z", new SevenZipBuilder().Block(("a.pak", A)).EmptyFile("empty.txt").Build()));

        Assert.Equal(["a.pak", "empty.txt"], listing.Paths());
    }

    [Fact]
    public async Task Changed_data_is_caught_by_the_checksum_and_nothing_stays_behind()
    {
        var archive = _box.File("flipped.7z", new SevenZipBuilder().Block(("a.pak", A), ("b.pak", B))
            .TamperData(packed => { packed[A.Length + 1000] ^= 0xFF; return packed; }).Build());

        var error = await Run.Fails(() => _service.Extract(archive, _box.Destination, "a.pak", "b.pak"));

        Assert.Contains("b.pak", error.Message);
        Assert.Contains("损坏", error.Message);
        Run.AssertNothingWritten(_box);
    }

    [Fact]
    public async Task A_truncated_archive_is_reported_as_damaged()
    {
        var bytes = new SevenZipBuilder().Block(("a.pak", A), ("b.pak", B)).Build();

        var error = await Run.Fails(() => _service.List(_box.File("cut.7z", bytes[..^40])));

        Assert.Contains("损坏", error.Message);
    }

    [Fact]
    public async Task Garbage_after_a_valid_signature_is_reported_as_damaged()
    {
        byte[] bytes = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, .. Bytes.Pattern(300, 9)];

        var error = await Run.Fails(() => _service.List(_box.File("garbage.7z", bytes)));

        Assert.Contains("损坏", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_split_archive_works_whichever_part_is_dropped(int dropped)
    {
        var bytes = new SevenZipBuilder().Block(("Mods/a.pak", A), ("Mods/b.pak", B), ("readme.txt", C)).Build();
        var third = bytes.Length / 3;
        string[] parts =
        [
            _box.File("mod.7z.001", bytes[..third]),
            _box.File("mod.7z.002", bytes[third..(2 * third)]),
            _box.File("mod.7z.003", bytes[(2 * third)..]),
        ];

        var (listing, files) = await _service.RoundTrip(_box.Destination, parts[dropped]);

        Assert.Equal("mod.7z.001", listing.SourceName);
        Assert.Equal(["Mods/a.pak", "Mods/b.pak", "readme.txt"], listing.Paths());
        Assert.Equal(B, files["Mods/b.pak"]);
        Assert.Equal(C, files["readme.txt"]);
    }

    [Fact]
    public async Task All_parts_dropped_together_are_one_archive()
    {
        var bytes = new SevenZipBuilder().Block(("Mods/a.pak", A), ("Mods/b.pak", B)).Build();
        var half = bytes.Length / 2;
        var first = _box.File("mod.7z.001", bytes[..half]);
        var second = _box.File("mod.7z.002", bytes[half..]);

        var listing = await _service.List(second, first);

        Assert.Equal(["Mods/a.pak", "Mods/b.pak"], listing.Paths());
    }

    [Fact]
    public async Task A_split_archive_whose_last_part_is_missing_says_so()
    {
        var bytes = new SevenZipBuilder().Block(("Mods/a.pak", A), ("Mods/b.pak", B)).Build();

        var error = await Run.Fails(() => _service.List(_box.File("mod.7z.001", bytes[..(bytes.Length / 2)])));

        Assert.Contains("分卷", error.Message);
    }

    [Fact]
    public async Task A_split_archive_with_a_missing_part_says_so()
    {
        var bytes = new SevenZipBuilder().Block(("Mods/a.pak", A), ("Mods/b.pak", B)).Build();
        var third = bytes.Length / 3;
        _box.File("mod.7z.001", bytes[..third]);
        var last = _box.File("mod.7z.003", bytes[(2 * third)..]);
        var orphan = _box.File("other.7z.002", bytes[third..(2 * third)]);

        var cut = await Run.Fails(() => _service.List(last));
        var missingFirst = await Run.Fails(() => _service.List(orphan));

        Assert.Contains("分卷", cut.Message);
        Assert.Contains("mod.7z.002", cut.Message);
        Assert.Contains("分卷", missingFirst.Message);
        Assert.Contains("other.7z.001", missingFirst.Message);
    }
}
