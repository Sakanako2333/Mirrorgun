using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public sealed class PakContentsTests
{
    private sealed class Reader : IPakReader
    {
        public int Reads { get; private set; }
        public string Hash { get; set; } = "old";
        public PakInfo Read(string filePath, CancellationToken ct) => throw new NotSupportedException();
        public IReadOnlyDictionary<long, PakMark> ReadMarks(string filePath, IReadOnlyCollection<long> offsets, CancellationToken ct)
        {
            Reads++;
            return offsets.Where(o => o < 100).ToDictionary(o => o, _ => new PakMark(5, 5, "", Hash));
        }
    }

    private static readonly DateTime Time = new(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
    private static readonly PakInfo Pak = new("a.pak", PakReadStatus.Ok, 11, "", ["A", "B"], null) { Entries = [new(10, 5, false), new(200, 5, false)] };

    [Fact]
    public void Everything_is_read_once_also_what_cannot_be_read()
    {
        var reader = new Reader();
        var contents = new PakContents(reader);
        contents.Saw("a.pak", 1000, Time);
        Assert.Null(contents.MarkOf(Pak, 0));
        Assert.Null(contents.MarkOf(Pak, 1));
        Assert.Null(contents.HashOf(Pak));
        contents.Learn(contents.Read(contents.Take()!, _ => "", CancellationToken.None));
        Assert.Equal("old", contents.MarkOf(Pak, 0)!.Value.Sha1);
        Assert.Null(contents.MarkOf(Pak, 1)!.Value.Sha1);
        Assert.Equal("", contents.HashOf(Pak));
        Assert.Null(contents.Take());
        // Only another size or time is a reason to look again.
        contents.Saw("a.pak", 1000, Time);
        Assert.NotNull(contents.MarkOf(Pak, 0));
        contents.Saw("a.pak", 1001, Time);
        Assert.Null(contents.MarkOf(Pak, 0));
        // A file that is gone is not asked for.
        contents.Lost("a.pak");
        contents.StartAsking();
        Assert.Null(contents.MarkOf(Pak, 0)!.Value.Sha1);
        Assert.Equal(-1, contents.SizeOf(Pak));
        Assert.Null(contents.Take());
    }

    [Fact(DisplayName = "坏了的话：正在比较时换了文件再点刷新，旧结果又写回来，不一样也说内容相同")]
    public void What_was_read_before_a_refresh_does_not_count_after_it()
    {
        var reader = new Reader();
        var contents = new PakContents(reader);
        contents.Saw("a.pak", 1000, Time);
        Assert.Null(contents.MarkOf(Pak, 0));
        var late = contents.Read(contents.Take()!, _ => "", CancellationToken.None);
        // The file is replaced by one of the same size and time, and the player says "look again".
        reader.Hash = "new";
        contents.ForgetAll();
        Assert.Null(contents.MarkOf(Pak, 0));
        contents.Learn(late);
        contents.StartAsking();
        Assert.Null(contents.MarkOf(Pak, 0));
        contents.Learn(contents.Read(contents.Take()!, _ => "", CancellationToken.None));
        Assert.Equal("new", contents.MarkOf(Pak, 0)!.Value.Sha1);
        Assert.Equal(2, reader.Reads);
    }
}
