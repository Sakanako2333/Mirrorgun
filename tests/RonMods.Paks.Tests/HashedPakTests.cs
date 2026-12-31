using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Paks.Tests;

/// <summary>Paks without a list of names, such as those of AsteriaRedOne: what they share with others is found by the hashes of the paths.</summary>
public sealed class HashedPakTests : IDisposable
{
    private const string Root = "ReadyOrNot/Content/";
    private readonly TempFolder _temp = new();
    private readonly PakReader _reader = new();
    private readonly IConflictDetector _detector = new ConflictDetector(new PakPriority());
    private int _files;

    public void Dispose() => _temp.Dispose();

    private sealed class Contents(PakReader reader) : IPakContents
    {
        public PakMark? MarkOf(PakInfo pak, int index) => reader.ReadMarks(pak.FilePath, [pak.Entries[index].Offset], CancellationToken.None).TryGetValue(pak.Entries[index].Offset, out var mark) ? mark : default(PakMark);
        public long SizeOf(PakInfo pak) => new FileInfo(pak.FilePath).Length;
        public string? HashOf(PakInfo pak) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pak.FilePath)));
    }

    private MountedPak Pak(int mod, bool named, Func<string, bool>? keeps, params PakFileSpec[] files) => Pak(mod, new PakBuilder { WithDirectoryIndex = named, KeepsName = keeps }, files);

    private MountedPak Pak(int mod, PakBuilder builder, params PakFileSpec[] files)
    {
        foreach (var file in files) builder.Add(file);
        var name = $"p{++_files}";
        return new MountedPak(mod == 0 ? null : Make.Id(mod), name, $"{Make.Mods}{mod:D4}-m/{name}.pak", _reader.Read(builder.WriteTo(_temp.Path, name + ".pak"), CancellationToken.None));
    }

    private static PakFileSpec File_(string name, string content = "same", bool packed = true, bool wide = false) => new(name, Data: System.Text.Encoding.UTF8.GetBytes(content), Packed: packed, Wide: wide);
    private ConflictReport Detect(params MountedPak[] paks) => _detector.Detect([], paks, new Contents(_reader));
    private static string[] Shown(ConflictReport report) => [.. report.Conflicts.Select(c => $"{string.Join('<', c.Participants.Select(p => p.DisplayName))} {string.Join(',', c.Matches)} {string.Join(',', c.Items)}")];

    [Fact(DisplayName = "坏了的话：没有保存文件名的 pak 和别的 Mod 抢文件，却查不出来")]
    public void What_it_shares_is_found_with_name_content_and_winner()
    {
        PakFileSpec[] files = [File_(Root + "Guns/M4.uasset"), File_(Root + "Guns/M4.uexp", "other"), File_(Root + "VO/a.ogg", packed: false), File_(Root + "Own/x.uasset"), File_(Root + "Guns/Big.uasset", wide: true)];
        var other = Pak(2, true, null, File_(Root + "guns/m4.uasset"), File_(Root + "guns/m4.uexp", "mine!"), File_(Root + "VO/a.ogg"), File_(Root + "Guns/Big.uasset"), File_(Root + "Else/y.uasset"));
        var bare = Pak(1, false, null, files);
        Assert.Equal((PakReadStatus.Ok, 0, 5), (bare.Info.Status, bare.Info.AssetPaths.Count, bare.Info.Hashes!.Count));
        var report = Detect(bare, other);
        Assert.Empty(report.Unreadable);
        Assert.Empty(report.PartlyKnown);
        // The very same as with names.
        _files = 0;
        Directory.Delete(_temp.Path, true);
        Directory.CreateDirectory(_temp.Path);
        var otherAgain = Pak(2, true, null, File_(Root + "guns/m4.uasset"), File_(Root + "guns/m4.uexp", "mine!"), File_(Root + "VO/a.ogg"), File_(Root + "Guns/Big.uasset"), File_(Root + "Else/y.uasset"));
        Assert.Equal(Shown(Detect(Pak(1, true, null, files), otherAgain)).Select(s => s.Replace("p1", "?").Replace("p2", "?").ToUpperInvariant()), Shown(report).Select(s => s.Replace("p1", "?").Replace("p2", "?").ToUpperInvariant()));
        Assert.Equal(2, report.Conflicts.Count);
        Assert.Equal(5, report.Contents[Make.Id(1)]);
    }

    [Theory]
    [InlineData("../../../")]
    [InlineData("../../../ReadyOrNot/Content/")]
    [InlineData("../../../ReadyOrNot/Content/Guns/")]
    public void Wherever_it_is_mounted(string mount)
    {
        var inside = (Root + "Guns/M4.uasset")[(mount.Length - "../../../".Length)..];
        var bare = Pak(1, new PakBuilder { WithDirectoryIndex = false, MountPoint = mount }, File_(inside));
        var conflict = Assert.Single(Detect(bare, Pak(2, true, null, File_(Root + "Guns/M4.uasset"), File_("ReadyOrNot/Config/M4.uasset"))).Conflicts);
        Assert.Equal([Root + "Guns/M4.uasset"], conflict.Items);
    }

    [Fact]
    public void A_part_the_other_pak_lacks_makes_them_different()
    {
        var bare = Pak(1, false, null, File_(Root + "M4.uasset"), File_(Root + "M4.uexp"));
        Assert.Equal([AssetMatch.Different, AssetMatch.Same], Assert.Single(Detect(bare, Pak(2, true, null, File_(Root + "M4.uasset"))).Conflicts).Matches);
        // And when they have no file in common, but the same asset.
        Assert.Equal([Root + "M4.uasset"], Assert.Single(Detect(Pak(1, false, null, File_(Root + "M4.uasset")), Pak(2, true, null, File_(Root + "M4.uexp"))).Conflicts).Items);
    }

    [Fact]
    public void Two_without_a_list_are_compared_by_the_names_one_of_them_kept()
    {
        static bool Sounds(string name) => name.EndsWith(".ogg", StringComparison.Ordinal);
        var one = Pak(1, false, Sounds, File_(Root + "a.ogg"), File_(Root + "M4.uasset"));
        var two = Pak(2, false, Sounds, File_(Root + "a.ogg", "another"), File_(Root + "M4.uasset"), File_(Root + "b.ogg"));
        var report = Detect(one, two);
        Assert.Equal([Root + "a.ogg"], Assert.Single(report.Conflicts).Items);
        // That both have M4 nobody can know, so it is said that there may be more.
        Assert.Equal([one.Info.FilePath, two.Info.FilePath], report.PartlyKnown.Select(p => p.FilePath));

        // With all names kept there is nothing left to say.
        Assert.Empty(Detect(Pak(1, false, _ => true, File_(Root + "a.ogg")), two).PartlyKnown);
        // Paks of one mod are no conflict.
        Assert.Empty(Detect(Pak(3, false, Sounds, File_(Root + "a.ogg")), Pak(3, false, Sounds, File_(Root + "a.ogg", "x"))).Conflicts);
    }

    [Fact]
    public void A_name_that_one_finds_counts_for_every_other_pak_as_well()
    {
        var bare = Pak(1, false, null, File_(Root + "M4.uasset"), File_(Root + "AK.uasset"));
        var report = Detect(bare, Pak(2, true, null, File_(Root + "M4.uasset", "two")), Pak(3, true, null, File_(Root + "M4.uasset", "three")), Pak(0, true, null, File_(Root + "AK.uasset", "by hand")));
        Assert.Equal([2, 3], report.Conflicts.Select(c => c.Participants.Count).Order());
    }

    [Fact]
    public void The_same_pak_in_two_mods_is_said_once()
    {
        PakFileSpec[] files = [File_(Root + "a.ogg"), File_(Root + "M4.uasset")];
        var conflict = Assert.Single(Detect(Pak(1, false, n => n.EndsWith(".ogg", StringComparison.Ordinal), files), Pak(2, false, n => n.EndsWith(".ogg", StringComparison.Ordinal), files)).Conflicts);
        Assert.True(conflict.IsSame);
        Assert.EndsWith(".pak", Assert.Single(conflict.Items));
    }

    [Theory]
    [InlineData(10, false, true)]
    [InlineData(12, false, true)]
    [InlineData(11, true, true)]
    [InlineData(11, false, false)]
    public void What_is_not_understood_is_still_called_unread(int version, bool wrong, bool withHashes)
    {
        var pak = Pak(1, new PakBuilder { Version = version, WithDirectoryIndex = false, KeepsName = _ => true, WrongHashes = wrong, WithPathHashIndex = withHashes }, File_(Root + "M4.uasset"));
        Assert.Equal((PakReadStatus.UnsupportedVersion, (PakHashes?)null), (pak.Info.Status, pak.Info.Hashes));
        Assert.Contains("没有保存文件名", pak.Info.Error);
        Assert.Single(Detect(pak, Pak(2, true, null, File_(Root + "M4.uasset"))).Unreadable);
    }

    /// <summary>Any file can be damaged, and none may stop the program or make it read somewhere else.</summary>
    [Fact]
    public void Damage_never_throws()
    {
        var builder = new PakBuilder { WithDirectoryIndex = false, KeepsName = n => n.EndsWith(".ogg", StringComparison.Ordinal) };
        foreach (var i in Enumerable.Range(0, 12)) builder.Add(File_($"{Root}F{i % 3}/f{i}.{(i % 2 == 0 ? "ogg" : "uasset")}", packed: i % 4 != 1));
        var built = builder.Build();
        var named = Pak(2, true, null, [.. Enumerable.Range(0, 12).Select(i => File_($"{Root}F{i % 3}/f{i}.{(i % 2 == 0 ? "ogg" : "uasset")}"))]);
        var random = new Random(5);
        var path = Path.Combine(_temp.Path, "damaged.pak");
        for (var round = 0; round < 300; round++)
        {
            var damaged = built with { Bytes = [.. built.Bytes] };
            for (var n = random.Next(1, 5); n > 0; n--) damaged.Bytes[random.Next(built.IndexOffset, built.Bytes.Length - 221)] = (byte)random.Next(256);
            damaged.FixIndexHash();
            File.WriteAllBytes(path, damaged.Bytes);
            var info = _reader.Read(path, CancellationToken.None);
            var pak = new MountedPak(Make.Id(1), "damaged", $"{Make.Mods}0001-m/damaged.pak", info);
            Detect(pak, named, pak with { ModId = Make.Id(3), Info = _reader.Read(path, CancellationToken.None) });
        }
    }

    [Fact]
    public void A_file_that_was_replaced_since_it_was_read_does_not_stop_the_others()
    {
        var bare = Pak(1, false, null, File_(Root + "M4.uasset"));
        var gone = Pak(3, false, null, File_(Root + "M4.uasset"));
        File.Delete(gone.Info.FilePath);
        Assert.Equal(["p1", "p3"], Assert.Single(_detector.Detect([], [bare, gone, Pak(2, true, null, File_(Root + "M4.uasset", "x"))]).Conflicts).Participants.Select(p => p.DisplayName));
    }
}
