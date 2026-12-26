using System.Diagnostics;
using RonMods.Contracts;
using static RonMods.Archives.Tests.RarBuilder;

namespace RonMods.Archives.Tests;

/// <summary>Input that made SharpCompress loop, crawl or allocate, and the guards against the whole class.</summary>
public sealed class HostileInputTests : IDisposable
{
    private readonly Sandbox _box = new();
    private readonly ArchiveService _service = new();

    public void Dispose() => _box.Dispose();

    /// <summary>
    /// A 512 byte rar whose only file claims more packed data than the file holds. The library wraps the
    /// position of the "next" header around the file length; chosen so that it lands on the same header
    /// again (offset 20), it lists the same entry for ever.
    /// </summary>
    private static byte[] RarThatPointsBackAtItself(uint packedSize)
    {
        const int dataStart = 7 + 13 + 32 + 15;
        Assert.Equal(20u, (dataStart + packedSize) % 512);
        var bytes = Bytes.Concat(Signature4, Main4(), File4(@"Mods\common.pak", Bytes.Pattern(512 - dataStart), declaredPackedSize: packedSize, declaredSize: 476_184_576));
        Assert.Equal(512, bytes.Length);
        return bytes;
    }

    [Theory]
    [InlineData((512u * 1000) - 47)] // more packed data than the file has: caught at the first entry
    [InlineData(465u)]               // fits once, so only the repetition gives it away
    public async Task A_rar_header_that_leads_back_to_itself_does_not_hang(uint packedSize)
    {
        var rar = _box.File("loop.rar", RarThatPointsBackAtItself(packedSize));
        var clock = Stopwatch.StartNew();

        var listError = await Run.Fails(() => _service.List(rar));
        var extractError = await Run.Fails(() => _service.Extract(rar, _box.Destination, "Mods/common.pak"));

        Assert.Contains("损坏", listError.Message);
        Assert.Contains("损坏", extractError.Message);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 5000);
        Run.AssertNothingWritten(_box);
    }

    [Fact]
    public async Task A_zip_end_record_with_impossible_numbers_is_refused_at_once()
    {
        // Entry count, directory size and directory offset all 0xFF..: the library spends about 14 s on this without reading.
        var bytes = new ZipBuilder().Add("a.pak", Bytes.Pattern(5000)).Build();
        bytes.AsSpan(bytes.Length - 14, 12).Fill(0xFF);
        var clock = Stopwatch.StartNew();

        var error = await Run.Fails(() => _service.List(_box.File("end.zip", bytes)));

        Assert.Contains("损坏", error.Message);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 3000);
    }

    [Fact]
    public async Task A_zip_entry_whose_two_headers_disagree_about_its_packed_size_is_refused_at_once()
    {
        // The library believes the header in front of the data and then computes for about 12 s.
        var zip = _box.File("local.zip", new ZipBuilder().Add("ok.pak", [1]).Add(new ZipBuilder.Entry { Name = "a.pak"u8.ToArray(), Data = Bytes.Pattern(5000), LocalPackedSize = 0xEA00002F }).Build());
        var clock = Stopwatch.StartNew();

        var error = await Run.Fails(() => _service.List(zip));

        Assert.Contains("损坏", error.Message);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 3000);
    }

    [Fact]
    public async Task Zips_with_sizes_after_the_data_and_zip64_records_still_open()
    {
        // What the checks above must not reject: streamed entries (sizes zero in the local header) and zip64.
        var path = _box.File("made-by-dotnet.zip", []);
        using (var file = new FileStream(path, FileMode.Create))
        using (var zip = new System.IO.Compression.ZipArchive(new WriteOnly(file), System.IO.Compression.ZipArchiveMode.Create))
        {
            for (var i = 0; i < 3; i++)
            {
                using var entry = zip.CreateEntry($"Mods/file{i}.pak").Open();
                entry.Write(Bytes.Pattern(70_000, i));
            }
        }

        var (listing, files) = await _service.RoundTrip(_box.Destination, path);

        Assert.Equal(3, listing.Entries.Count);
        Assert.Equal(Bytes.Pattern(70_000, 2), files["Mods/file2.pak"]);
    }

    /// <summary>Makes System.IO.Compression write data descriptors, as it does for network streams.</summary>
    private sealed class WriteOnly(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }

    [Fact]
    public async Task Rar5_files_with_a_blake2_hash_are_not_judged_by_their_crc_field()
    {
        // With "BLAKE2 checksum" WinRAR still fills the CRC32 field, but not with the CRC of the data.
        var data = Bytes.Pattern(40_000);
        var rar = _box.File("blake2.rar", Bytes.Concat(Signature5, Main5(),
            File5("exe/test.pak", data, crc: 0xF6821169, extra: Blake2Hash5(Bytes.Pattern(32, 9))),
            File5("empty", [], directory: true, extra: Blake2Hash5(Bytes.Pattern(32, 8))),
            File5("readme.txt", [1, 2, 3], crc: 0x7AB49BA4, extra: Blake2Hash5(Bytes.Pattern(32, 7))),
            End5()));

        var (listing, files) = await _service.RoundTrip(_box.Destination, rar);

        Assert.Equal(["exe/test.pak", "readme.txt"], listing.Paths());
        Assert.Equal(data, files["exe/test.pak"]);
        Assert.Equal([1, 2, 3], files["readme.txt"]);
    }

    [Fact]
    public void The_blake2_record_is_found_only_where_there_is_one()
    {
        byte[] With(params byte[][] blocks) => Bytes.Concat([Signature5, Main5(), .. blocks, End5()]);
        var plain = With(File5("a.pak", [1]), File5("link", [], extra: Redirect5(4, "a.pak")));
        var hashed = With(File5("a.pak", [1]), File5("b.pak", [2], extra: Bytes.Concat(Redirect5(5, "a.pak"), Blake2Hash5(new byte[32]))));
        var rar4 = Bytes.Concat(Signature4, Main4(), File4("a.pak", [1]), End4());

        Assert.False(Rar5Hashes.MayBePresent([new MemoryStream(plain)], Run.Ct));
        Assert.True(Rar5Hashes.MayBePresent([new MemoryStream(plain), new MemoryStream(hashed)], Run.Ct));
        Assert.False(Rar5Hashes.MayBePresent([new MemoryStream(rar4)], Run.Ct));
        // Unreadable headers: no claim that a CRC is there.
        Assert.True(Rar5Hashes.MayBePresent([new MemoryStream(plain[..^20])], Run.Ct));
        Assert.True(Rar5Hashes.MayBePresent([new MemoryStream(Bytes.Concat(Signature5, Bytes.Pattern(200, 3)))], Run.Ct));
    }

    /// <summary>
    /// The cause behind all of these, shown on the library itself: a position past the end of a small file
    /// makes its SourceStream count towards it in steps of the file length. Unguarded, each of these
    /// takes 12 to 40 seconds (or for ever, in the rar case).
    /// </summary>
    [Theory]
    [InlineData("zip directory offset")]
    [InlineData("zip local packed size")]
    [InlineData("rar packed size")]
    public void A_position_far_outside_a_small_file_is_stopped_inside_the_library(string what)
    {
        var tinyZip = new ZipBuilder().Add(new ZipBuilder.Entry { Name = "a.pak"u8.ToArray(), Data = Bytes.Pattern(40), Deflate = false, LocalPackedSize = what == "zip local packed size" ? 0xEA000028 : null }).Build();
        if (what == "zip directory offset") tinyZip.AsSpan(tinyZip.Length - 5, 3).Fill(0xFF);
        var path = _box.File("tiny.bin", what.StartsWith("zip") ? tinyZip : RarThatPointsBackAtItself((512u * 8_000_000) - 47));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Run.Ct);
        cancel.CancelAfter(TimeSpan.FromSeconds(10));
        using var stream = new GuardedStream(new FileStream(path, FileMode.Open, FileAccess.Read), new Watch(cancel.Token));
        var options = new SharpCompress.Readers.ReaderOptions { LeaveStreamOpen = true };
        var clock = Stopwatch.StartNew();

        Assert.Throws<InvalidDataException>(void () =>
        {
            using SharpCompress.Archives.IArchive archive = what.StartsWith("zip")
                ? SharpCompress.Archives.Zip.ZipArchive.Open(stream, options)
                : SharpCompress.Archives.Rar.RarArchive.Open(stream, options);
            foreach (var entry in archive.Entries.Take(5))
            {
                using var data = entry.OpenEntryStream();
                data.CopyTo(Stream.Null);
            }
        });

        Assert.InRange(clock.ElapsedMilliseconds, 0, 3000);
    }

    [Fact]
    public void Reading_in_circles_without_output_is_stopped_by_the_stream_guard()
    {
        var path = _box.File("data.bin", Bytes.Pattern(1000));
        var watch = new Watch(default) { Allowance = 10_000 };
        using var stream = new GuardedStream(new FileStream(path, FileMode.Open, FileAccess.Read), watch);
        var buffer = new byte[100];

        // A loop that keeps going back and reading the same bytes, as a broken header can cause.
        var rereads = 0;
        Assert.Throws<InvalidDataException>(void () =>
        {
            while (true) { stream.Position = 20; stream.ReadExactly(buffer); rereads++; }
        });
        Assert.InRange(rereads, 50, 100);

        // Output in between means the reading led somewhere: no limit then.
        watch.Progress();
        for (var i = 0; i < 1000; i++) { stream.Position = 20; stream.ReadExactly(buffer); watch.Progress(); }

        // Reading at the end over and over, and pointing outside the file.
        stream.Position = stream.Length;
        Assert.Throws<InvalidDataException>(void () => { while (true) _ = stream.Read(buffer, 0, buffer.Length); });
        watch.Progress();
        Assert.Throws<InvalidDataException>(() => stream.Position = stream.Length + 1);
        Assert.Throws<InvalidDataException>(() => stream.Seek(-1, SeekOrigin.Begin));
    }

    [Fact]
    public void Every_stream_access_notices_cancellation()
    {
        var path = _box.File("data.bin", Bytes.Pattern(1000));
        using var cancel = new CancellationTokenSource();
        using var stream = new GuardedStream(new FileStream(path, FileMode.Open, FileAccess.Read), new Watch(cancel.Token));
        _ = stream.ReadByte();

        cancel.Cancel();

        Assert.Throws<OperationCanceledException>(() => stream.ReadByte());
        Assert.Throws<OperationCanceledException>(() => stream.Seek(0, SeekOrigin.Begin));
    }

    [Fact]
    public async Task A_worker_that_computes_for_ever_without_touching_anything_is_given_up()
    {
        using var release = new ManualResetEventSlim();
        var watch = new Watch(default);
        var abandoned = false;
        var clock = Stopwatch.StartNew();

        var error = await Assert.ThrowsAsync<ArchiveException>(() => Supervisor.Run<int>(
            () => { release.Wait(TimeSpan.FromSeconds(20)); return 1; }, watch, () => abandoned = true, () => new ArchiveException("stalled"),
            stallLimit: TimeSpan.FromMilliseconds(300), cancelGrace: TimeSpan.FromSeconds(30)));
        release.Set();

        Assert.Equal("stalled", error.Message);
        Assert.True(abandoned);
        Assert.InRange(clock.ElapsedMilliseconds, 250, 5000);
        // Whatever the worker does afterwards, it is cut off at its next stream access.
        Assert.Throws<OperationCanceledException>(watch.Check);
    }

    [Fact]
    public async Task A_cancelled_worker_that_does_not_react_releases_the_caller_after_the_grace_period()
    {
        using var release = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        var watch = new Watch(cancel.Token);
        var clock = Stopwatch.StartNew();

        var run = Supervisor.Run<int>(() => { release.Wait(TimeSpan.FromSeconds(20)); return 1; }, watch, () => { }, () => new ArchiveException("stalled"),
            stallLimit: TimeSpan.FromSeconds(30), cancelGrace: TimeSpan.FromMilliseconds(300));
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        release.Set();
        Assert.InRange(clock.ElapsedMilliseconds, 250, 5000);
    }

    [Fact]
    public async Task Waiting_for_a_slow_disk_is_not_mistaken_for_a_stall()
    {
        var watch = new Watch(default);

        var result = await Supervisor.Run(() =>
        {
            using (watch.Io()) Thread.Sleep(700);
            return 42;
        }, watch, () => Assert.Fail("abandoned"), () => new ArchiveException("stalled"), stallLimit: TimeSpan.FromMilliseconds(200), cancelGrace: TimeSpan.FromSeconds(30));

        Assert.Equal(42, result);
    }
}
