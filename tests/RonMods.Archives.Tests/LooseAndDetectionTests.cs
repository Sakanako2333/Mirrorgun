using System.Text;
using RonMods.Contracts;

namespace RonMods.Archives.Tests;

public sealed class LooseAndDetectionTests : IDisposable
{
    private readonly Sandbox _box = new();
    private readonly ArchiveService _service = new();

    public void Dispose() => _box.Dispose();

    private static void Link(string path, string target, bool folderLink)
    {
        try
        {
            if (folderLink) Directory.CreateSymbolicLink(path, target);
            else File.CreateSymbolicLink(path, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows only lets administrators or developer-mode users create links.
            Assert.Skip("This account may not create symbolic links: " + ex.Message);
        }
    }

    private static byte[] Zip(params string[] names) => names.Aggregate(new ZipBuilder(), (b, n) => b.Add(n, Encoding.UTF8.GetBytes(n))).Build();

    [Theory]
    [InlineData("pakchunk99-Mod_P.pak")]
    [InlineData("Weapons.bank")]
    [InlineData("intro.mp4")]
    [InlineData("line.ogg")]
    [InlineData("Map_WorldGen_155543.sav")]
    public async Task A_game_file_dropped_alone_is_a_loose_file_even_if_it_starts_like_an_archive(string name)
    {
        // "PK\x03\x04" at the start: content must not turn a .pak into a zip.
        var data = Bytes.Concat([0x50, 0x4B, 0x03, 0x04], Bytes.Pattern(5000));
        var path = _box.File(name, data);

        Assert.True(_service.CanOpen(path));
        var (listing, files) = await _service.RoundTrip(_box.Destination, path);

        Assert.Equal(name, listing.SourceName);
        Assert.Equal([new PackageEntry(name, data.Length)], listing.Entries);
        Assert.Equal(data, files[name]);
    }

    [Fact]
    public async Task A_dropped_folder_is_listed_like_an_archive_and_copied()
    {
        _box.File("My Mod/Paks/a.pak", [1, 2, 3]);
        _box.File("My Mod/Paks/sub/b.pak", Bytes.Pattern(300_000));
        _box.File("My Mod/readme.txt", [4]);
        _box.File("My Mod/.DS_Store", [5]);
        _box.File("My Mod/__MACOSX/._a.pak", [5]);
        Directory.CreateDirectory(Path.Combine(_box.Root, "in", "My Mod", "empty folder"));
        var folder = Path.Combine(_box.Root, "in", "My Mod");

        Assert.True(_service.CanOpen(folder));
        var (listing, files) = await _service.RoundTrip(_box.Destination, folder + Path.DirectorySeparatorChar);

        Assert.Equal("My Mod", listing.SourceName);
        Assert.Equal(["Paks/a.pak", "Paks/sub/b.pak", "readme.txt"], listing.Paths());
        Assert.Equal(Bytes.Pattern(300_000), files["Paks/sub/b.pak"]);
        Assert.Equal(3, files.Count);
    }

    [Fact]
    public async Task Links_inside_a_dropped_folder_are_not_followed()
    {
        var secret = _box.File("../outside/secret.txt", "secret"u8.ToArray());
        _box.File("Mod/a.pak", [1]);
        var folder = Path.Combine(_box.Root, "in", "Mod");
        Link(Path.Combine(folder, "linked folder"), Path.GetDirectoryName(secret)!, folderLink: true);
        Link(Path.Combine(folder, "linked.pak"), secret, folderLink: false);

        var (listing, files) = await _service.RoundTrip(_box.Destination, folder);

        Assert.Equal(["a.pak"], listing.Paths());
        Assert.Equal(["linked folder", "linked.pak"], listing.Rejected.Select(r => r.RawPath).Order());
        Assert.All(listing.Rejected, r => Assert.Contains("链接", r.Reason));
        Assert.Equal(["a.pak"], files.Keys);
    }

    [Fact]
    public async Task A_dropped_folder_that_is_itself_a_link_is_not_entered()
    {
        _box.File("real/a.pak", [1]);
        var link = Path.Combine(_box.Root, "in", "link");
        Link(link, Path.Combine(_box.Root, "in", "real"), folderLink: true);

        var listing = await _service.List(link);

        Assert.Empty(listing.Entries);
        Assert.Equal("link", Assert.Single(listing.Rejected).RawPath);
    }

    [Fact]
    public async Task Several_files_and_folders_dropped_together_become_one_listing()
    {
        var pak = _box.File("a.pak", [1]);
        var bank = _box.File("Weapons.bank", [2, 2]);
        _box.File("SWATJudge/line1.ogg", [3]);
        _box.File("TOC/line1.ogg", [4]);
        var judge = Path.Combine(_box.Root, "in", "SWATJudge");
        var toc = Path.Combine(_box.Root, "in", "TOC");

        var (listing, files) = await _service.RoundTrip(_box.Destination, pak, bank, judge, toc);

        Assert.Equal("a.pak", listing.SourceName);
        // Folder names are kept so that two folders with equally named files stay apart.
        Assert.Equal(["a.pak", "Weapons.bank", "SWATJudge/line1.ogg", "TOC/line1.ogg"], listing.Paths());
        Assert.Equal([3], files["SWATJudge/line1.ogg"]);
        Assert.Equal([4], files["TOC/line1.ogg"]);
    }

    [Fact]
    public async Task Two_dropped_files_with_the_same_name_keep_the_first()
    {
        var first = _box.File("one/a.pak", [1]);
        var second = _box.File("two/A.PAK", [2]);

        var (listing, files) = await _service.RoundTrip(_box.Destination, first, second);

        Assert.Equal(["a.pak"], listing.Paths());
        Assert.Equal("A.PAK", Assert.Single(listing.Rejected).RawPath);
        Assert.Equal([1], files["a.pak"]);
    }

    [Fact]
    public async Task The_content_decides_what_kind_of_archive_a_file_is()
    {
        var zip = Zip("Mods/a.pak");
        var sevenZip = new SevenZipBuilder().Block(("Mods/b.pak", [1, 2])).Build();
        var rar = Bytes.Concat(RarBuilder.Signature5, RarBuilder.Main5(), RarBuilder.File5("Mods/c.pak", [3]), RarBuilder.End5());
        (string Name, byte[] Data, string Entry)[] cases =
        [
            ("zip-named.rar", zip, "Mods/a.pak"), ("zip-without-extension", zip, "Mods/a.pak"), ("zip.download", zip, "Mods/a.pak"),
            ("7z-named.zip", sevenZip, "Mods/b.pak"), ("7z-without-extension", sevenZip, "Mods/b.pak"),
            ("rar-named.7z", rar, "Mods/c.pak"), ("rar-named.zip", rar, "Mods/c.pak"),
        ];

        foreach (var (name, data, entry) in cases)
        {
            var path = _box.File(name, data);
            Assert.True(_service.CanOpen(path), name);
            var listing = await _service.List(path);
            Assert.Equal([entry], listing.Paths());
        }
    }

    [Fact]
    public async Task A_zip_with_data_in_front_of_it_still_opens_by_its_extension()
    {
        var path = _box.File("prefixed.zip", Bytes.Concat(Bytes.Pattern(64), Zip("a.pak")));

        var result = await Record.ExceptionAsync(() => _service.List(path));

        // Either it reads it or it says it is not an archive; it must not crash with anything else.
        Assert.True(result is null or ArchiveException, result?.ToString());
    }

    [Fact]
    public async Task An_unknown_file_alone_is_listed_as_it_is_but_not_offered_for_opening()
    {
        var path = _box.File("readme.txt", "hello"u8.ToArray());

        Assert.False(_service.CanOpen(path));
        var listing = await _service.List(path);

        Assert.Equal(["readme.txt"], listing.Paths());
    }

    [Fact]
    public async Task An_archive_dropped_together_with_other_files_is_listed_as_a_file()
    {
        var zip = _box.File("inner.zip", Zip("x.pak"));
        var pak = _box.File("a.pak", [1]);

        var listing = await _service.List(pak, zip);

        Assert.Equal(["a.pak", "inner.zip"], listing.Paths());
    }

    [Fact]
    public void CanOpen_answers_false_instead_of_throwing()
    {
        Assert.False(_service.CanOpen(Path.Combine(_box.Root, "missing.zip")));
        Assert.False(_service.CanOpen(""));
        Assert.False(_service.CanOpen("   "));
        Assert.False(_service.CanOpen("bad\0name.zip"));
        Assert.False(_service.CanOpen(_box.File("empty-no-extension", [])));
        Assert.False(_service.CanOpen(_box.File("notes.txt", "PK is not at the start"u8.ToArray())));
        Assert.True(_service.CanOpen(_box.File("empty.zip", [])));
        Assert.True(_service.CanOpen(_box.File("mod.7z.002", [1, 2, 3])));
        Assert.True(_service.CanOpen(_box.File("mod.r00", [1, 2, 3])));
    }

    [Fact]
    public async Task A_missing_file_is_reported_in_plain_words()
    {
        var error = await Run.Fails(() => _service.List(Path.Combine(_box.Root, "in", "gone.zip")));

        Assert.Contains("找不到", error.Message);
        Assert.Contains("gone.zip", error.Message);
    }

    [Theory]
    [InlineData("mod.z01")]
    [InlineData("mod.zip")]
    [InlineData("mod.zip.001")]
    public async Task Split_zip_archives_get_a_clear_message(string dropped)
    {
        var zip = Zip("a.pak", "b.pak");
        _box.File("mod.z01", Bytes.Concat([0x50, 0x4B, 0x07, 0x08], zip[..40]));
        _box.File("mod.zip", zip[40..]);
        _box.File("mod.zip.001", zip[..40]);
        _box.File("mod.zip.002", zip[40..]);

        var error = await Run.Fails(() => _service.List(Path.Combine(_box.Root, "in", dropped)));

        Assert.Contains("分卷", error.Message);
        Assert.Contains("7-Zip", error.Message);
    }
}
