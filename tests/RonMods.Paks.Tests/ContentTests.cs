using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Paks.Tests;

/// <summary>Whether what two paks have in common is the same, without unpacking it.</summary>
public sealed class ContentTests : IDisposable
{
    private const string Gun = "ReadyOrNot/Content/Weapons/SK_Gun";
    private readonly TempFolder _temp = new();
    private readonly PakReader _reader = new();
    private readonly ConflictDetector _detector = new(new PakPriority());
    private static readonly byte[] One = [.. Enumerable.Range(0, 300).Select(i => (byte)i)];
    private static readonly byte[] Other = [.. One.Reverse()];

    public void Dispose() => _temp.Dispose();

    /// <summary>Reads at once what the manager reads later.</summary>
    private sealed class Contents(PakReader reader) : IPakContents
    {
        public bool NotYet { get; set; }
        public int Asked { get; private set; }

        public PakMark? MarkOf(PakInfo pak, int index)
        {
            Asked++;
            if (NotYet) return null;
            var offset = pak.Entries[index].Offset;
            return reader.ReadMarks(pak.FilePath, [offset], CancellationToken.None).TryGetValue(offset, out var mark) ? mark : default;
        }

        public int Hashed { get; private set; }
        public long SizeOf(PakInfo pak) => new FileInfo(pak.FilePath) is { Exists: true } file ? file.Length : -1;
        public string? HashOf(PakInfo pak)
        {
            Hashed++;
            return NotYet ? null : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pak.FilePath)));
        }
    }

    private MountedPak Pak(int mod, string name, params PakFileSpec[] files) => Pak(mod, name, new PakBuilder(), files);

    private MountedPak Pak(int mod, string name, PakBuilder builder, params PakFileSpec[] files)
    {
        foreach (var file in files) builder.Add(file);
        return new MountedPak(mod == 0 ? null : Make.Id(mod), name, $"{Make.Mods}{mod:D4}-{name}/{name}.pak", _reader.Read(builder.WriteTo(_temp.Path, $"{mod}-{name}.pak"), CancellationToken.None));
    }

    private ConflictReport Detect(params MountedPak[] paks) => _detector.Detect([], paks, new Contents(_reader));

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5), InlineData(7), InlineData(8), InlineData(8, true), InlineData(9), InlineData(10), InlineData(11), InlineData(12)]
    public void Size_and_hash_of_every_file_are_found_in_every_version(int version, bool early = false)
    {
        var builder = new PakBuilder { Version = version, EarlyVersion8 = early }
            .Add(new PakFileSpec("A/plain.uasset", Data: One))
            .Add(new PakFileSpec("A/zlib.uasset", Compressed: true, Data: Other, Size: 5000))
            .Add(new PakFileSpec("B/oodle.uasset", Compressed: true, Method: 2, Data: Other, Size: 6000))
            .Add(new PakFileSpec("B/wide.uasset", Data: One, Wide: true))
            .Add(new PakFileSpec("B/apart.uasset", Data: Other, Packed: false))
            .Add(new PakFileSpec("B/gone.uasset", Deleted: true));
        var path = builder.WriteTo(_temp.Path);
        var info = _reader.Read(path, CancellationToken.None);
        Assert.Equal(PakReadStatus.Ok, info.Status);
        Assert.Equal(info.AssetPaths.Count, info.Entries.Count);

        var marks = _reader.ReadMarks(path, [.. info.Entries.Select(e => e.Offset)], CancellationToken.None);
        PakMark Of(string name)
        {
            var entry = info.Entries[info.AssetPaths.ToList().FindIndex(p => p.EndsWith(name, StringComparison.Ordinal))];
            Assert.Equal(builder.OffsetOf(name), entry.Offset);
            Assert.False(entry.Encrypted);
            Assert.Equal(entry.Size, marks[entry.Offset].Size);
            return marks[entry.Offset];
        }

        static string Hash(byte[] data) => Convert.ToHexStringLower(SHA1.HashData(data));
        Assert.Equal(new PakMark(300, 300, "", Hash(One)), Of("A/plain.uasset"));
        Assert.Equal(new PakMark(5000, 300, version < 8 ? "#1" : "zlib", Hash(Other)), Of("A/zlib.uasset"));
        Assert.Equal(new PakMark(6000, 300, version < 8 ? "#2" : "oodle", Hash(Other)), Of("B/oodle.uasset"));
        Assert.Equal(new PakMark(300, 300, "", Hash(One)), Of("B/wide.uasset"));
        Assert.Equal(new PakMark(300, 300, "", Hash(Other)), Of("B/apart.uasset"));
    }

    [Fact]
    public void Records_that_make_no_sense_cost_only_the_comparison()
    {
        var path = new PakBuilder().Add(new PakFileSpec(Gun + ".uasset", Data: One)).Add("ReadyOrNot/Content/Other.uasset").WriteTo(_temp.Path);
        var bytes = File.ReadAllBytes(path);
        var info = _reader.Read(path, CancellationToken.None);
        Assert.Equal(2, info.AssetPaths.Count);
        // The packed record of a file without data says "offset 0 with 8 bytes", and there is nothing like a record.
        Assert.DoesNotContain(info.Entries, e => e.Offset >= bytes.Length);
        Assert.Empty(_reader.ReadMarks(path, [-1, bytes.Length, long.MaxValue], CancellationToken.None));
        Assert.Empty(_reader.ReadMarks(Path.Combine(_temp.Path, "not there.pak"), [0], CancellationToken.None));
        File.WriteAllBytes(path, One);
        Assert.Empty(_reader.ReadMarks(path, [0], CancellationToken.None));
    }

    public static TheoryData<string, AssetMatch> Pairs() => new()
    {
        { "the same", AssetMatch.Same },
        { "the same, compressed", AssetMatch.Same },
        { "the same in a pak of another version", AssetMatch.Same },
        { "another size", AssetMatch.Different },
        { "another size, encrypted", AssetMatch.Different },
        { "as long, not compressed", AssetMatch.Different },
        { "as long, compressed", AssetMatch.Unsure },
        { "compressed in one only", AssetMatch.Unsure },
        { "compressed in another way", AssetMatch.Unsure },
        { "encrypted", AssetMatch.Unsure },
        { "no hash", AssetMatch.Unsure },
        { "record says something else", AssetMatch.Unsure },
    };

    [Theory, MemberData(nameof(Pairs))]
    public void Two_copies_are_the_same_different_or_nobody_knows(string what, AssetMatch expected)
    {
        const string name = Gun + ".uasset";
        var plain = new PakFileSpec(name, Data: One);
        var zlib = new PakFileSpec(name, Compressed: true, Data: One, Size: 5000);
        var (a, b) = what switch
        {
            "the same" or "the same in a pak of another version" => (plain, plain with { Wide = true }),
            "the same, compressed" => (zlib, zlib),
            "another size" => (plain, plain with { Data = [.. One, 1] }),
            "another size, encrypted" => (plain with { Encrypted = true }, plain with { Encrypted = true, Data = [.. One, 1] }),
            "as long, not compressed" => (plain, plain with { Data = Other }),
            "as long, compressed" => (zlib, zlib with { Data = Other }),
            "compressed in one only" => (plain with { Data = new byte[5000] }, zlib),
            "compressed in another way" => (zlib, zlib with { Method = 2 }),
            "encrypted" => (plain with { Encrypted = true }, plain with { Encrypted = true }),
            "no hash" => (plain with { NoHash = true }, plain with { NoHash = true }),
            _ => (plain, plain),
        };
        var (first, second) = (Pak(1, "A", a), Pak(2, "B", new PakBuilder { Version = what.Contains("version") ? 5 : 11 }, b));
        if (what == "record says something else") second = second with { Info = second.Info with { Entries = [second.Info.Entries[0] with { Offset = 3 }] } };
        var conflict = Assert.Single(Detect(first, second).Conflicts);
        Assert.Equal([expected, AssetMatch.Same], conflict.Matches);
        Assert.Equal(expected == AssetMatch.Same, conflict.IsSame);
        Assert.Equal([name], conflict.Items);
    }

    [Theory(DisplayName = "坏了的话：贴图一样、模型不一样的资源被说成内容相同，玩家不知道自己的 mod 被盖住了")]
    [InlineData(".uexp", true, AssetMatch.Different), InlineData(".uexp", false, AssetMatch.Different), InlineData(".UEXP", null, AssetMatch.Same)]
    public void All_files_of_an_asset_have_to_be_the_same(string part, bool? changed, AssetMatch expected)
    {
        PakFileSpec[] ours = [new(Gun + ".uasset", Data: One), new(Gun + ".uexp", Data: One)];
        PakFileSpec[] theirs = changed == false ? [ours[0]] : [new(Gun + part, Data: changed == true ? Other : One), ours[0]];
        Assert.Equal(expected, Assert.Single(Detect(Pak(1, "A", ours), Pak(2, "B", theirs)).Conflicts).Matches[0]);
    }

    [Fact]
    public void What_is_the_same_and_what_is_not_are_told_apart_the_worst_first()
    {
        PakFileSpec File(string name, byte[] data, bool packed = false) => new($"ReadyOrNot/Content/{name}.uasset", Compressed: packed, Data: data, Size: packed ? 5000 : null);
        var report = Detect(Pak(1, "A", File("Same1", One), File("Unsure", One, true), File("Different", One), File("Same2", Other), File("Mine", One)),
            Pak(2, "B", File("Same1", One), File("Unsure", Other, true), File("Different", Other), File("Same2", Other)));
        Assert.Equal([AssetMatch.Different, AssetMatch.Unsure, AssetMatch.Same], report.Conflicts.Select(c => c.Matches[0]));
        Assert.Equal([1, 1, 2], report.Conflicts.Select(c => c.Items.Count));
        Assert.Equal((5, 4), (report.Contents[Make.Id(1)], report.Contents[Make.Id(2)]));
        // For a count it is one conflict, without what is the same.
        Assert.Equal(["ReadyOrNot/Content/Different.uasset", "ReadyOrNot/Content/Unsure.uasset"], Assert.Single(report.Worthwhile()).Items);
    }

    [Fact]
    public void Each_of_several_mods_is_compared_with_the_one_that_wins()
    {
        PakFileSpec File(byte[] data) => new(Gun + ".uasset", Data: data);
        var conflict = Assert.Single(Detect(Pak(1, "A", File(One)), Pak(2, "B", File(Other)), Pak(3, "C", File(One))).Conflicts);
        Assert.Equal([AssetMatch.Same, AssetMatch.Different, AssetMatch.Same], conflict.Matches);
        Assert.False(conflict.IsSame);
        Assert.True(conflict.IsSameAsWinner(0) && !conflict.IsSameAsWinner(1));
        Assert.Equal([2, 1, 2], conflict.Copies);
        // Two that both lose can be the same too.
        conflict = Assert.Single(Detect(Pak(1, "A", File(One)), Pak(2, "B", File(One)), Pak(3, "C", File(Other))).Conflicts);
        Assert.Equal([AssetMatch.Different, AssetMatch.Different, AssetMatch.Same], conflict.Matches);
        Assert.Equal([1, 1, 2], conflict.Copies);
    }

    [Fact]
    public void Of_several_paks_of_one_mod_the_highest_counts()
    {
        PakFileSpec File(byte[] data) => new(Gun + ".uasset", Data: data);
        // The mod replaces its own old file. What it would bring is what the winner has.
        var low = Pak(1, "a", File(Other));
        var high = Pak(1, "b", File(One)) with { GameRelativePath = Make.Mods + "0001-A/b_P.pak" };
        low = low with { GameRelativePath = Make.Mods + "0001-A/a_P.pak" };
        var winner = Pak(2, "c", File(One)) with { GameRelativePath = Make.Mods + "0002-B/c_P.pak" };
        Assert.True(Assert.Single(Detect(low, high, winner).Conflicts).IsSame);
    }

    [Theory(DisplayName = "坏了的话：一个 mod 把模型和贴图分在两个 pak 里，只比了其中一个，不一样也说内容相同")]
    [InlineData(null, AssetMatch.Different), InlineData(false, AssetMatch.Different), InlineData(true, AssetMatch.Same)]
    public void The_paks_of_a_mod_are_compared_together(bool? sameExport, AssetMatch expected)
    {
        MountedPak In(int mod, string name, PakFileSpec file) => Pak(mod, name, file) with { GameRelativePath = $"{Make.Mods}{mod:D4}-M/{name}.pak" };
        var (header, export) = (new PakFileSpec(Gun + ".uasset", Data: One), new PakFileSpec(Gun + ".uexp", Data: One));
        List<MountedPak> paks = [In(1, "a1_P", export), In(1, "a2_P", header), In(2, "b2_P", header)];
        // The other mod has it in a lower pak of its own, or not at all.
        if (sameExport is { } same) paks.Add(In(2, "b1_P", export with { Data = same ? One : Other }));
        var conflicts = Detect([.. paks]).Conflicts;
        Assert.All(conflicts, c => Assert.All(c.Participants.Index().Where(p => p.Item.ModId == Make.Id(1)), p => Assert.Equal(expected, c.Matches[p.Index])));
        Assert.NotEmpty(conflicts);
    }

    [Fact]
    public void One_file_that_is_different_is_enough_whatever_is_not_known_of_the_others()
    {
        PakFileSpec[] With(byte[] data) => [new(Gun + ".uasset", Data: data), new(Gun + ".uexp", Data: One, Encrypted: true)];
        Assert.Equal(AssetMatch.Different, Assert.Single(Detect(Pak(1, "A", With(One)), Pak(2, "B", With(Other))).Conflicts).Matches[0]);
        Assert.Equal(AssetMatch.Unsure, Assert.Single(Detect(Pak(1, "A", With(One)), Pak(2, "B", With(One))).Conflicts).Matches[0]);
    }

    [Fact(DisplayName = "坏了的话：很多 mod 改了同样的文件时，每点一下都要卡很久")]
    public void Many_mods_with_the_same_files_are_compared_quickly()
    {
        // 200 mods that all have the same 300 files, each with its own content; and paks that cannot be read, all of one size.
        var paths = Enumerable.Range(0, 300).Select(i => $"ReadyOrNot/Content/Shared/A{i}.uasset").ToArray();
        MountedPak[] paks = [.. Enumerable.Range(1, 200).Select(n => Make.Pak($"{Make.Mods}{n:D4}-M/m.pak", Make.Id(n), paths)).Select((p, n) => p with { Info = p.Info with { FilePath = $"{n}", Entries = [.. paths.Select((_, i) => new PakEntry(i, 1000, false))] } })];
        var contents = new Unlike();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var report = _detector.Detect([], paks, contents);
        Assert.Equal(300, report.Conflicts.Sum(c => c.Items.Count));
        Assert.All(report.Conflicts, c => Assert.Equal(200, c.Copies.Distinct().Count()));
        Assert.True(clock.Elapsed.TotalSeconds < 3, $"{clock.Elapsed.TotalSeconds:0.0} s");
        TestContext.Current.TestOutputHelper?.WriteLine($"200 mods with the same 300 files: {clock.ElapsedMilliseconds} ms");

        paks = [.. Enumerable.Range(1, 300).Select(n => new MountedPak(Make.Id(n), $"M{n}", $"{Make.Mods}{n:D4}-M/m.pak", new PakInfo($"{n}", PakReadStatus.EncryptedIndex, 11, "", [], "")))];
        contents = new Unlike();
        Assert.Equal(299, _detector.Detect([], paks, contents).Conflicts.Count);
        Assert.Equal(300, contents.Hashed);
        // One alone is not read at all, also when it was put there by hand.
        contents = new Unlike();
        Assert.False(_detector.Detect([], [paks[0] with { ModId = null }], contents).Comparing);
        Assert.Equal(0, contents.Hashed);
    }

    private sealed class Unlike : IPakContents
    {
        public int Hashed { get; private set; }
        public PakMark? MarkOf(PakInfo pak, int index) => new PakMark(1000, 1000, "", $"{pak.FilePath}/{index}");
        public long SizeOf(PakInfo pak) => 5;
        public string? HashOf(PakInfo pak) { Hashed++; return "same"; }
    }

    [Fact]
    public void Until_the_contents_are_read_everything_counts_as_not_known()
    {
        var (a, b) = (Pak(1, "A", new PakFileSpec(Gun + ".uasset", Data: One)), Pak(2, "B", new PakFileSpec(Gun + ".uasset", Data: One)));
        var contents = new Contents(_reader) { NotYet = true };
        var before = _detector.Detect([], [a, b], contents);
        Assert.True(before.Comparing);
        Assert.Equal(AssetMatch.Unsure, Assert.Single(before.Conflicts).Matches[0]);
        Assert.Equal(2, contents.Asked);
        contents.NotYet = false;
        Assert.False(_detector.Detect([], [a, b], contents).Comparing);

        // What the sizes tell is told at once.
        var bigger = Pak(3, "C", new PakFileSpec(Gun + ".uasset", Data: [.. One, 1]));
        contents = new Contents(_reader) { NotYet = true };
        var sizes = _detector.Detect([], [a, bigger], contents);
        Assert.Equal((false, 0, AssetMatch.Different), (sizes.Comparing, contents.Asked, Assert.Single(sizes.Conflicts).Matches[0]));
        // As before for those who do not ask.
        Assert.Empty(Assert.Single(_detector.Detect([], [a, b]).Conflicts).Matches);
    }

    [Theory]
    [InlineData(true), InlineData(false)]
    public void Two_paks_that_cannot_be_read_are_only_known_to_be_the_same_when_they_are_one_file(bool same)
    {
        var builder = new PakBuilder { EncryptedIndex = true };
        var a = Pak(1, "A", builder, new PakFileSpec(Gun + ".uasset", Data: One));
        var b = Pak(2, "B", new PakBuilder { EncryptedIndex = true }, new PakFileSpec(Gun + ".uasset", Data: same ? One : Other));
        var report = Detect(a, b);
        Assert.Equal(2, report.Unreadable.Count);
        if (!same) Assert.Empty(report.Conflicts);
        else
        {
            var conflict = Assert.Single(report.Conflicts);
            Assert.True(conflict.IsSame);
            Assert.Equal(["B.pak"], conflict.Items);
            Assert.Equal([Make.Id(1), Make.Id(2)], conflict.Participants.Select(p => p.ModId));
        }
        Assert.True(_detector.Detect([], [a, b], new Contents(_reader) { NotYet = true }).Comparing);
    }
}
