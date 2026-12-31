using System.Buffers.Binary;
using System.Diagnostics;
using RonMods.Contracts;

namespace RonMods.Paks.Tests;

public sealed class PakReaderTests : IDisposable
{
    private static readonly string[] SampleFiles =
    [
        "ReadyOrNot/Content/Mods/Gun/SK_Gun.uasset",
        "ReadyOrNot/Content/Mods/Gun/SK_Gun.uexp",
        "ReadyOrNot/Content/Mods/Gun/T_Gun.ubulk",
        "ReadyOrNot/Content/Maps/Level.umap",
        "ReadyOrNot/AssetRegistry.bin",
    ];

    private readonly TempFolder _temp = new();
    private readonly PakReader _reader = new();

    public void Dispose() => _temp.Dispose();

    public static TheoryData<int, bool> Versions()
    {
        var data = new TheoryData<int, bool>();
        for (var version = 1; version <= 12; version++) data.Add(version, false);
        data.Add(8, true);
        return data;
    }

    private PakInfo Read(PakBuilder builder) => _reader.Read(builder.WriteTo(_temp.Path), TestContext.Current.CancellationToken);

    private PakInfo Read(byte[] bytes)
    {
        var path = Path.Combine(_temp.Path, "bytes.pak");
        File.WriteAllBytes(path, bytes);
        return _reader.Read(path, TestContext.Current.CancellationToken);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public void Lists_files_of_every_supported_version(int version, bool earlyVersion8)
    {
        var info = Read(new PakBuilder { Version = version, EarlyVersion8 = earlyVersion8 }.Add(SampleFiles));

        Assert.Equal(PakReadStatus.Ok, info.Status);
        Assert.Null(info.Error);
        Assert.Equal(version, info.Version);
        Assert.Equal("../../../", info.MountPoint);
        Assert.Equal(SampleFiles.Order(), info.AssetPaths.Order());
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public void Steps_over_compressed_entries(int version, bool earlyVersion8)
    {
        var builder = new PakBuilder { Version = version, EarlyVersion8 = earlyVersion8 };
        builder.Files.Add(new PakFileSpec("A/First.uasset", Compressed: true, Packed: false));
        builder.Files.Add(new PakFileSpec("A/Second.uasset", Packed: false));
        builder.Files.Add(new PakFileSpec("B/Third.uasset", Compressed: true));

        var info = Read(builder);

        Assert.Equal(PakReadStatus.Ok, info.Status);
        Assert.Equal(["A/First.uasset", "A/Second.uasset", "B/Third.uasset"], info.AssetPaths.Order());
    }

    [Theory]
    [InlineData("../../../", "ReadyOrNot/Content/Mods/X.uasset")]
    [InlineData("../../../ReadyOrNot/", "Content/Mods/X.uasset")]
    [InlineData("../../../ReadyOrNot/Content/Mods/", "X.uasset")]
    [InlineData("../../../ReadyOrNot/Content/Mods", "X.uasset")]
    [InlineData("..\\..\\..\\ReadyOrNot\\Content\\", "Mods\\X.uasset")]
    [InlineData("../../../ReadyOrNot//Content/./Other/../", "/Mods/X.uasset")]
    public void Same_asset_gets_the_same_path_for_every_mount_point(string mountPoint, string name)
    {
        foreach (var version in new[] { 3, 8, 11 })
        {
            var info = Read(new PakBuilder { Version = version, MountPoint = mountPoint }.Add(name));

            Assert.Equal(PakReadStatus.Ok, info.Status);
            Assert.Equal(["ReadyOrNot/Content/Mods/X.uasset"], info.AssetPaths);
            Assert.Equal(mountPoint, info.MountPoint);
        }
    }

    [Fact]
    public void A_mount_point_the_game_cannot_resolve_does_not_look_like_a_normal_one()
    {
        var info = Read(new PakBuilder { MountPoint = "../../" }.Add("ReadyOrNot/Content/X.uasset"));

        Assert.Equal(PakReadStatus.Ok, info.Status);
        Assert.Equal(["../../ReadyOrNot/Content/X.uasset"], info.AssetPaths);
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(11, false)]
    [InlineData(12, false)]
    [InlineData(12, true)]
    public void Reads_names_that_are_not_ascii(int version, bool utf8)
    {
        var info = Read(new PakBuilder { Version = version, Utf8Names = utf8, MountPoint = "../../../ReadyOrNot/Content/模组/" }.Add("贴图/枪.uasset", "Ünïcode.uasset"));

        Assert.Equal(PakReadStatus.Ok, info.Status);
        Assert.Equal(["ReadyOrNot/Content/模组/Ünïcode.uasset", "ReadyOrNot/Content/模组/贴图/枪.uasset"], info.AssetPaths.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(9)]
    [InlineData(11)]
    [InlineData(12)]
    public void Delete_records_are_not_files_of_the_pak(int version)
    {
        var builder = new PakBuilder { Version = version };
        builder.Files.Add(new PakFileSpec("Game/Kept.uasset"));
        builder.Files.Add(new PakFileSpec("Game/Removed.uasset", Deleted: true));
        builder.Files.Add(new PakFileSpec("Game/AlsoKept.uasset", Packed: false));

        var info = Read(builder);

        Assert.Equal(PakReadStatus.Ok, info.Status);
        Assert.Equal(["Game/AlsoKept.uasset", "Game/Kept.uasset"], info.AssetPaths.Order());
    }

    /// <summary>Byte by byte, so that the reader is not only checked against what the builder makes of it.</summary>
    [Theory(DisplayName = "坏了的话：游戏升级到虚幻 5.7 以后，新 mod 的 pak 全都说已损坏，也不检查冲突")]
    [InlineData(5, "a.pak", true)]
    [InlineData(6, "a.pak\0", false)]
    [InlineData(0, "", false)]
    [InlineData(-5, "a.pak", false)]
    [InlineData(int.MaxValue, "a.pak", false)]
    public void In_version_12_the_length_of_a_file_name_counts_no_terminator(int length, string name, bool isGood)
    {
        var built = new PakBuilder { Version = 12 }.Add("F/a.pak").Build();
        byte[] expected = [1, 0, 0, 0, 3, 0, 0, 0, (byte)'F', (byte)'/', 0, 1, 0, 0, 0, 5, 0, 0, 0, .. "a.pak"u8, 0, 0, 0, 0];
        Assert.Equal(expected, built.Bytes.AsSpan(built.DirectoryOffset, built.DirectorySize).ToArray());
        BinaryPrimitives.WriteInt32LittleEndian(built.Bytes.AsSpan(built.DirectoryOffset + 15), length);
        // The terminator takes the first byte of what follows, which is 0 here anyway.
        System.Text.Encoding.ASCII.GetBytes(name).CopyTo(built.Bytes, built.DirectoryOffset + 19);

        var info = Read(built.Bytes);

        Assert.Equal(isGood ? PakReadStatus.Ok : PakReadStatus.Damaged, info.Status);
        Assert.Equal(isGood ? ["F/a.pak"] : [], info.AssetPaths);
    }

    [Fact]
    public void Many_names_of_one_letter_are_not_too_many_for_the_block()
    {
        string[] names = [.. "0123456789abcdefghijklmnopqrstuvwxyz".Select(c => c.ToString())];
        foreach (var version in new[] { 11, 12 }) Assert.Equal(names, Read(new PakBuilder { Version = version }.Add(names)).AssetPaths.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Empty_pak_is_ok_and_has_no_files()
    {
        foreach (var version in new[] { 3, 11, 12 })
        {
            var info = Read(new PakBuilder { Version = version });
            Assert.Equal(PakReadStatus.Ok, info.Status);
            Assert.Empty(info.AssetPaths);
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(11)]
    public void Encrypted_index_is_reported_not_guessed(int version)
    {
        var info = Read(new PakBuilder { Version = version, EncryptedIndex = true }.Add(SampleFiles));

        Assert.Equal(PakReadStatus.EncryptedIndex, info.Status);
        Assert.Equal(version, info.Version);
        Assert.Empty(info.AssetPaths);
        Assert.False(string.IsNullOrWhiteSpace(info.Error));
    }

    [Theory]
    [InlineData(13)]
    [InlineData(27)]
    public void Newer_version_is_reported_with_its_number(int version)
    {
        var info = Read(new PakBuilder { Version = version }.Add(SampleFiles));

        Assert.Equal(PakReadStatus.UnsupportedVersion, info.Status);
        Assert.Equal(version, info.Version);
        Assert.Contains(version.ToString(), info.Error);
    }

    [Fact]
    public void Newer_version_with_a_longer_footer_is_still_recognised_as_a_pak()
    {
        var bytes = new PakBuilder { Version = 14 }.Add(SampleFiles).Build().Bytes;
        var info = Read([.. bytes, .. new byte[40]]);

        Assert.Equal(PakReadStatus.UnsupportedVersion, info.Status);
        Assert.Equal(14, info.Version);
    }

    [Fact]
    public void Frozen_index_and_missing_directory_index_are_unsupported()
    {
        var frozen = Read(new PakBuilder { Version = 9, FrozenIndex = true }.Add(SampleFiles));
        var noNames = Read(new PakBuilder { Version = 11, WithDirectoryIndex = false, WithPathHashIndex = false }.Add(SampleFiles));

        Assert.Equal(PakReadStatus.UnsupportedVersion, frozen.Status);
        Assert.Equal(PakReadStatus.UnsupportedVersion, noNames.Status);
        Assert.NotEqual(frozen.Error, noNames.Error);
    }

    [Fact]
    public void Works_without_a_path_hash_index()
    {
        var info = Read(new PakBuilder { Version = 11, WithPathHashIndex = false }.Add(SampleFiles));

        Assert.Equal(PakReadStatus.Ok, info.Status);
        Assert.Equal(SampleFiles.Length, info.AssetPaths.Count);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(11)]
    public void Index_that_does_not_match_its_hash_is_damaged(int version)
    {
        var built = new PakBuilder { Version = version }.Add(SampleFiles).Build();
        built.Bytes[built.IndexOffset + 6] ^= 0x01;

        var info = Read(built.Bytes);

        Assert.Equal(PakReadStatus.Damaged, info.Status);
        Assert.Empty(info.AssetPaths);
    }

    [Fact]
    public void Wrong_hash_of_the_directory_block_alone_does_not_hide_the_files()
    {
        var built = new PakBuilder { Version = 11 }.Add(SampleFiles).Build();
        // The stored hash of the directory block sits in the primary index behind offset and size.
        var needle = new byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(needle, built.DirectoryOffset);
        BinaryPrimitives.WriteInt64LittleEndian(needle.AsSpan(8), built.DirectorySize);
        var at = built.Bytes.AsSpan(built.IndexOffset, built.IndexSize).IndexOf(needle);
        Assert.True(at > 0);
        built.Bytes[built.IndexOffset + at + 16] ^= 0xFF;
        built.FixIndexHash();

        var info = Read(built.Bytes);

        Assert.Equal(PakReadStatus.Ok, info.Status);
        Assert.Equal(SampleFiles.Length, info.AssetPaths.Count);
    }

    [Fact]
    public void Files_that_are_not_paks_are_reported_without_throwing()
    {
        var random = new byte[5000];
        new Random(7).NextBytes(random);
        var folder = Directory.CreateDirectory(Path.Combine(_temp.Path, "folder.pak")).FullName;
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(PakReadStatus.NotAPak, Read([]).Status);
        Assert.Equal(PakReadStatus.NotAPak, Read([1, 2, 3]).Status);
        Assert.Equal(PakReadStatus.NotAPak, Read("PK\u0003\u0004 this is a zip, not a pak"u8.ToArray()).Status);
        Assert.Equal(PakReadStatus.NotAPak, Read(random).Status);
        Assert.Equal(PakReadStatus.Damaged, _reader.Read(Path.Combine(_temp.Path, "missing.pak"), ct).Status);
        Assert.Equal(PakReadStatus.Damaged, _reader.Read(folder, ct).Status);
        Assert.False(string.IsNullOrWhiteSpace(_reader.Read(folder, ct).Error));
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public void Truncated_at_any_length_is_never_ok(int version, bool earlyVersion8)
    {
        var bytes = new PakBuilder { Version = version, EarlyVersion8 = earlyVersion8, DataBytes = 8 }.Add(SampleFiles).Build().Bytes;
        var path = Path.Combine(_temp.Path, "cut.pak");
        for (var length = 0; length < bytes.Length; length++)
        {
            File.WriteAllBytes(path, bytes[..length]);
            var fromEnd = _reader.Read(path, TestContext.Current.CancellationToken);
            Assert.True(fromEnd.Status is PakReadStatus.NotAPak or PakReadStatus.Damaged or PakReadStatus.UnsupportedVersion, $"cut to {length}: {fromEnd.Status}");
            Assert.Empty(fromEnd.AssetPaths);

            // A download that lost its beginning keeps the footer, but every offset is off.
            if (length == 0) continue;
            File.WriteAllBytes(path, bytes[length..]);
            var fromStart = _reader.Read(path, TestContext.Current.CancellationToken);
            Assert.NotEqual(PakReadStatus.Ok, fromStart.Status);
            Assert.Empty(fromStart.AssetPaths);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(11)]
    [InlineData(12)]
    public void Giant_counts_are_damage_and_cost_no_memory(int version)
    {
        var path = Path.Combine(_temp.Path, "giant.pak");
        var cases = new List<byte[]>();
        var mustBeDamaged = new List<byte[]>();
        if (version < 10)
        {
            foreach (var claimed in new[] { int.MaxValue, 50_000_000, SampleFiles.Length + 1, -1, int.MinValue })
            {
                mustBeDamaged.Add(new PakBuilder { Version = version, ClaimedFileCount = claimed }.Add(SampleFiles).Build().Bytes);
            }
        }

        // Every int32 in the index and in the directory block replaced by a huge value, one at a time, with the
        // hash corrected so the value really reaches the parser.
        var clean = new PakBuilder { Version = version }.Add(SampleFiles).Build();
        foreach (var (start, size) in new[] { (clean.IndexOffset, clean.IndexSize), (clean.DirectoryOffset, clean.DirectorySize) })
        {
            for (var at = start; at + 4 <= start + size; at++)
            {
                foreach (var value in new[] { int.MaxValue, int.MinValue, 0x7FFF_FFF0, -2 })
                {
                    var bytes = (byte[])clean.Bytes.Clone();
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), value);
                    (clean with { Bytes = bytes }).FixIndexHash();
                    cases.Add(bytes);
                }
            }
        }

        // The counts and lengths the parser acts on: length of the mount point, and for the directory block the
        // number of folders, the length of the first folder name and its number of files.
        var targets = new List<int> { clean.IndexOffset };
        if (version >= 10) targets.AddRange([clean.DirectoryOffset, clean.DirectoryOffset + 4, clean.DirectoryOffset + 4 + 4 + "ReadyOrNot/Content/Mods/Gun/".Length + 1]);
        foreach (var at in targets)
        {
            foreach (var value in new[] { int.MaxValue, int.MinValue, 100_000, -100_000 })
            {
                var bytes = (byte[])clean.Bytes.Clone();
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), value);
                (clean with { Bytes = bytes }).FixIndexHash();
                mustBeDamaged.Add(bytes);
            }
        }

        // Index offset and size in the footer.
        foreach (var value in new[] { long.MaxValue, long.MinValue, -1L, 1L << 40, 0L })
        {
            for (var field = 0; field < 2; field++)
            {
                var bytes = (byte[])clean.Bytes.Clone();
                BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(clean.IndexHashOffset - 16 + field * 8), value);
                cases.Add(bytes);
            }
        }

        _reader.Read(new PakBuilder { Version = version }.Add(SampleFiles).WriteTo(_temp.Path, "warmup.pak"), TestContext.Current.CancellationToken);
        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var bytes in mustBeDamaged)
        {
            File.WriteAllBytes(path, bytes);
            var info = _reader.Read(path, TestContext.Current.CancellationToken);
            Assert.Equal(PakReadStatus.Damaged, info.Status);
            Assert.Empty(info.AssetPaths);
        }

        // Many of the blanket replacements hit bytes nobody interprets (hashes, sizes of file data), so the file
        // may still read fine; what counts is that none of them makes the reader allocate or list more.
        foreach (var bytes in cases)
        {
            File.WriteAllBytes(path, bytes);
            var info = _reader.Read(path, TestContext.Current.CancellationToken);
            Assert.True(info.AssetPaths.Count <= SampleFiles.Length);
        }

        var perCase = (GC.GetAllocatedBytesForCurrentThread() - before) / (cases.Count + mustBeDamaged.Count);
        Assert.True(perCase < 256 * 1024, $"{perCase} bytes allocated per file");
    }

    [Fact]
    public void Three_thousand_random_mutations_never_throw()
    {
        var random = new Random(20261223);
        var seeds = new List<BuiltPak>();
        foreach (var (version, early) in new[] { (1, false), (3, false), (7, false), (8, true), (8, false), (9, false), (11, false), (12, false) })
        {
            var builder = new PakBuilder { Version = version, EarlyVersion8 = early, DataBytes = 16, MountPoint = "../../../ReadyOrNot/Content/" };
            builder.Add(SampleFiles).Add("模组/文件.uasset");
            builder.Files.Add(new PakFileSpec("Gone.uasset", Deleted: version >= 6));
            builder.Files.Add(new PakFileSpec("Big.uasset", Compressed: version >= 3, Packed: false));
            seeds.Add(builder.Build());
        }

        var path = Path.Combine(_temp.Path, "fuzz.pak");
        var statuses = new Dictionary<PakReadStatus, int>();
        var clock = Stopwatch.StartNew();
        for (var round = 0; round < 3000; round++)
        {
            var seed = seeds[round % seeds.Count];
            var bytes = (byte[])seed.Bytes.Clone();
            var changes = random.Next(1, 4);
            for (var c = 0; c < changes; c++)
            {
                // Aim most changes at the index and the footer, where they are parsed.
                var at = random.Next(4) == 0 ? random.Next(bytes.Length) : random.Next(seed.IndexOffset, bytes.Length);
                switch (random.Next(4))
                {
                    case 0: bytes[at] = (byte)random.Next(256); break;
                    case 1: bytes[at] ^= (byte)(1 << random.Next(8)); break;
                    case 2: bytes[at] = 0xFF; if (at + 3 < bytes.Length) { bytes[at + 1] = 0xFF; bytes[at + 2] = 0xFF; bytes[at + 3] = 0x7F; } break;
                    default: bytes[at] = 0; break;
                }
            }

            // Without a matching hash nearly everything would stop at the hash check.
            if (round % 4 != 0) (seed with { Bytes = bytes }).FixIndexHash();
            if (round % 97 == 0) bytes = bytes[..random.Next(bytes.Length)];

            File.WriteAllBytes(path, bytes);
            var info = _reader.Read(path, TestContext.Current.CancellationToken);

            statuses[info.Status] = statuses.GetValueOrDefault(info.Status) + 1;
            Assert.True(Enum.IsDefined(info.Status));
            Assert.NotNull(info.AssetPaths);
            Assert.True(info.AssetPaths.Count <= 16);
            Assert.Equal(info.Status == PakReadStatus.Ok, info.Error is null);
            if (info.Status != PakReadStatus.Ok) Assert.Empty(info.AssetPaths);
        }

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"took {clock.Elapsed}");
        // The mutations must reach both the accepting and the rejecting paths to mean anything.
        Assert.True(statuses.GetValueOrDefault(PakReadStatus.Ok) > 100, string.Join(", ", statuses));
        Assert.True(statuses.GetValueOrDefault(PakReadStatus.Damaged) > 300, string.Join(", ", statuses));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(11)]
    public void Fifty_thousand_files_behind_three_gigabytes_are_read_quickly(int version)
    {
        var builder = new PakBuilder { Version = version, MountPoint = "../../../ReadyOrNot/Content/" };
        for (var i = 0; i < 50_000; i++) builder.Files.Add(new PakFileSpec($"Mods/BigPack/Folder{i / 100:D3}/Meshes/SM_Asset_{i:D5}.uasset"));
        var path = builder.WriteSparseTo(_temp.Path, 3L * 1024 * 1024 * 1024);
        Assert.True(new FileInfo(path).Length > 3L * 1024 * 1024 * 1024);

        _reader.Read(path, TestContext.Current.CancellationToken);
        var clock = Stopwatch.StartNew();
        var info = _reader.Read(path, TestContext.Current.CancellationToken);
        clock.Stop();

        Assert.Equal(PakReadStatus.Ok, info.Status);
        Assert.Equal(50_000, info.AssetPaths.Count);
        Assert.Contains("ReadyOrNot/Content/Mods/BigPack/Folder499/Meshes/SM_Asset_49999.uasset", info.AssetPaths);
        // Typically well under 50 ms; the bound leaves room for a busy build machine.
        Assert.True(clock.ElapsedMilliseconds < 1000, $"took {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Reads_a_pak_another_program_holds_open()
    {
        var path = new PakBuilder().Add(SampleFiles).WriteTo(_temp.Path, "open.pak");
        using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        Assert.Equal(PakReadStatus.Ok, _reader.Read(path, TestContext.Current.CancellationToken).Status);
    }

    [Fact]
    public void Cancellation_is_the_only_exception()
    {
        var path = new PakBuilder().Add(SampleFiles).WriteTo(_temp.Path);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() => _reader.Read(path, cancelled.Token));
    }

    [Fact]
    public void Control_characters_in_names_are_damage()
    {
        var info = Read(new PakBuilder { Version = 11 }.Add("Game/Bad\u0001Name.uasset"));

        Assert.Equal(PakReadStatus.Damaged, info.Status);
    }
}
