using RonMods.Contracts;
using static RonMods.Archives.Tests.RarBuilder;

namespace RonMods.Archives.Tests;

/// <summary>The checksum in the listing tells whether two files of an archive are the same, without unpacking them.</summary>
public sealed class ChecksumTests : IDisposable
{
    private static readonly byte[] A = Bytes.Pattern(440, 1), B = Bytes.Pattern(440, 2);
    private readonly Sandbox _box = new();
    private readonly ArchiveService _service = new();

    public void Dispose() => _box.Dispose();

    private static uint?[] Crcs(PackageListing listing) => listing.Entries.Select(e => e.Crc).ToArray();

    [Theory]
    [InlineData("zip")]
    [InlineData("7z")]
    [InlineData("solid 7z")]
    [InlineData("rar5")]
    [InlineData("solid rar5")]
    [InlineData("rar4")]
    public async Task The_checksum_in_the_header_is_in_the_listing(string kind)
    {
        var bytes = kind switch
        {
            "zip" => new ZipBuilder().Add("a.fx", A).Add("b.fx", B, deflate: false).Add("c.fx", A).Build(),
            "7z" => new SevenZipBuilder().Block(("a.fx", A)).Block(("b.fx", B)).Block(("c.fx", A)).Build(),
            "solid 7z" => new SevenZipBuilder().Block(("a.fx", A), ("b.fx", B), ("c.fx", A)).Build(),
            "rar4" => Bytes.Concat(Signature4, Main4(), File4("a.fx", A), File4("b.fx", B), File4("c.fx", A), End4()),
            _ => Bytes.Concat(Signature5, Main5(solid: kind.StartsWith("solid")), File5("a.fx", A), File5("b.fx", B, solid: kind.StartsWith("solid")), File5("c.fx", A, solid: kind.StartsWith("solid")), End5()),
        };

        // Reading the headers for it must not get in the way of unpacking.
        var (listing, files) = await _service.RoundTrip(_box.Destination, _box.File("mod." + kind.Split(' ')[^1].TrimEnd('4', '5'), bytes));

        Assert.Equal([Bytes.Crc(A), Bytes.Crc(B), Bytes.Crc(A)], Crcs(listing));
        Assert.Equal(B, files["b.fx"]);
        Assert.Equal(A, files["c.fx"]);
    }

    [Fact]
    public async Task Real_archives_state_the_checksum_of_what_is_in_them()
    {
        var expected = Fixture.Expected();
        var listing = await _service.List(Fixture.PathOf("solid-lzma2.7z"));
        Assert.All(listing.Entries, e => Assert.Equal(e.Size == 0 ? null : Bytes.Crc(expected[e.Path]), e.Crc));
    }

    [Fact]
    public async Task Zero_and_empty_files_have_none()
    {
        var zip = await _service.List(_box.File("a.zip", new ZipBuilder().Add(new ZipBuilder.Entry { Name = "a.fx"u8.ToArray(), Data = A, Crc = 0 }).Add("empty.fx", []).Build()));
        Assert.Equal([null, null], Crcs(zip));
        var rar = await _service.List(_box.File("a.rar", Bytes.Concat(Signature5, Main5(), File5("a.fx", A, crc: 0), File5("empty.fx", []), End5())));
        Assert.Equal([null, null], Crcs(rar));
        var sevenZip = await _service.List(_box.File("a.7z", new SevenZipBuilder().Block(("a.fx", A)).EmptyFile("empty.fx").Build()));
        Assert.Equal([Bytes.Crc(A), null], Crcs(sevenZip));
    }

    [Fact]
    public async Task The_field_of_a_rar_with_another_kind_of_hash_is_not_taken_for_one()
    {
        var rar = _box.File("a.rar", Bytes.Concat(Signature5, Main5(), File5("a.fx", A, crc: 0x12345678, extra: Blake2Hash5(new byte[32])), End5()));
        Assert.Equal([null], Crcs(await _service.List(rar)));
    }

    [Fact]
    public async Task Folders_and_loose_files_have_none()
    {
        var file = _box.File("Mod/a.fx", A);
        Assert.Equal([null], Crcs(await _service.List(Path.GetDirectoryName(file)!)));
        var pak = _box.File("b.pak", B);
        Assert.Equal([null], Crcs(await _service.List(pak)));
    }
}
