using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Groups;

/// <summary>An opened and completely checked pack. Only the hashes of the files are still to be compared.</summary>
internal sealed class PackReader : IDisposable
{
    private static string Damaged => Tr("这个分组文件没有下载完整或已经损坏，没有安装任何内容。请重新获取一份。");

    private readonly FileStream _stream;
    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries;
    private readonly List<List<string>> _hashes;

    public PackContents Contents { get; }

    private PackReader(FileStream stream, ZipArchive zip, Dictionary<string, ZipArchiveEntry> entries, PackContents contents, List<List<string>> hashes) =>
        (_stream, _zip, _entries, Contents, _hashes) = (stream, zip, entries, contents, hashes);

    public ZipArchiveEntry Entry(int mod, int file) => _entries[PackFormat.EntryName(mod, Contents.Mods[mod].Files[file].LibraryPath)];
    public string Hash(int mod, int file) => _hashes[mod][file];

    public void Dispose()
    {
        _zip.Dispose();
        _stream.Dispose();
    }

    public static async Task<PackReader> OpenAsync(string path, CancellationToken ct)
    {
        FileStream? stream = null;
        ZipArchive? zip = null;
        try
        {
            stream = OpenFile(path);
            if (!HasSaneDirectory(stream)) throw new ArchiveException(Damaged);
            zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

            var manifestEntry = zip.GetEntry(PackFormat.ManifestEntry) ?? throw NotAPack();
            var manifest = ParseManifest(await ReadSmallAsync(manifestEntry, PackFormat.MaxManifestSize, ct).ConfigureAwait(false));
            var contents = PackFormat.Validate(manifest);
            var entries = CheckEntries(zip, contents, stream.Length);
            var hashes = ParseHashes(await ReadSmallAsync(entries[PackFormat.HashesEntry], PackFormat.MaxHashesSize, ct).ConfigureAwait(false), contents);

            contents = contents with { Mods = [.. contents.Mods.Select((m, i) => m with { Hashes = hashes[i] })] };
            var reader = new PackReader(stream, zip, entries, contents, hashes);
            (stream, zip) = (null, null);
            return reader;
        }
        catch (PackRuleException e)
        {
            throw new ArchiveException(Trf($"这个分组文件不能使用：{e.Message}。没有安装任何内容，请向分享者重新要一份。"), e);
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or InvalidOperationException or EndOfStreamException or NotSupportedException)
        {
            throw new ArchiveException(Damaged, e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveException(Trf($"无法读取分组文件，没有安装任何内容。请确认文件还在，并且没有被其他程序占用。（{e.Message}）"), e);
        }
        finally
        {
            zip?.Dispose();
            if (stream is not null) await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Recognises a pack by its content, also when it was renamed to .zip.</summary>
    public static bool HasPackManifest(string path)
    {
        try
        {
            using var stream = OpenFile(path);
            if (!HasSaneDirectory(stream)) return false;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var entry = zip.GetEntry(PackFormat.ManifestEntry);
            if (entry is null || !IsPlain(entry) || entry.Length > PackFormat.MaxManifestSize) return false;
            using var content = entry.Open();
            using var document = JsonDocument.Parse(content);
            return IsOurFormat(document.RootElement);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private static FileStream OpenFile(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous);

    private static ArchiveException NotAPack() => new(Tr("这不是本软件导出的分组文件，没有安装任何内容。如果它是普通的 mod 压缩包，请用导入 mod 的方式添加。"));

    private static bool IsOurFormat(JsonElement root) => root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String && format.GetString() == PackFormat.FormatName;

    private static ManifestDto ParseManifest(byte[] json)
    {
        // The version is read on its own first: the rest of a newer manifest may have another shape.
        using (var document = JsonDocument.Parse(json))
        {
            if (!IsOurFormat(document.RootElement)) throw NotAPack();
            if (!document.RootElement.TryGetProperty("formatVersion", out var element) || element.ValueKind != JsonValueKind.Number
                || !element.TryGetInt32(out var version) || version < 1) throw PackFormat.Refuse(Tr("版本信息无法识别"));
            if (version > PackFormat.Version) throw new ArchiveException(Tr("这个分组文件由更新版本的本软件导出，当前版本无法读取，没有安装任何内容。请先升级本软件。"));
        }
        return JsonSerializer.Deserialize<ManifestDto>(json, PackFormat.Json) ?? throw new ArchiveException(Damaged);
    }

    private static List<List<string>> ParseHashes(byte[] json, PackContents contents)
    {
        var all = JsonSerializer.Deserialize<HashesDto>(json, PackFormat.Json)?.Sha256;
        if (all is null || all.Count != contents.Mods.Count) throw new ArchiveException(Damaged);
        var result = new List<List<string>>();
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i] is not { } hashes || hashes.Count != contents.Mods[i].Files.Count || hashes.Any(h => h is not { Length: 64 }))
                throw new ArchiveException(Damaged);
            result.Add([.. hashes.Select(h => h!)]);
        }
        return result;
    }

    private static Dictionary<string, ZipArchiveEntry> CheckEntries(ZipArchive zip, PackContents contents, long packSize)
    {
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long stored = 0;
        foreach (var entry in zip.Entries)
        {
            if (!entries.TryAdd(entry.FullName, entry)) throw PackFormat.Refuse(Trf($"里面有重复的文件：{entry.FullName}"));
            if (!IsPlain(entry)) throw PackFormat.Refuse(Trf($"里面有链接、加密或经过压缩的内容：{entry.FullName}"));
            // Entries that share their data would add up to more than the whole file.
            if (entry.Length < 0 || entry.Length > packSize - stored) throw PackFormat.Refuse(Tr("文件大小与实际内容不符"));
            stored += entry.Length;
        }

        var expected = 2;
        RequireEntry(entries, PackFormat.ManifestEntry);
        RequireEntry(entries, PackFormat.HashesEntry);
        for (var i = 0; i < contents.Mods.Count; i++)
        {
            foreach (var file in contents.Mods[i].Files)
            {
                if (RequireEntry(entries, PackFormat.EntryName(i, file.LibraryPath)).Length != file.Size)
                    throw PackFormat.Refuse(Trf($"文件大小与清单不符：{file.LibraryPath}"));
                expected++;
            }
        }
        if (entries.Count != expected) throw PackFormat.Refuse(Tr("里面有清单上没有的文件"));
        return entries;
    }

    private static ZipArchiveEntry RequireEntry(Dictionary<string, ZipArchiveEntry> entries, string name) =>
        entries.TryGetValue(name, out var entry) && entry.FullName == name ? entry : throw PackFormat.Refuse(Trf($"缺少文件：{name}"));

    /// <summary>A regular file, stored as it is. That also rules out zip bombs.</summary>
    private static bool IsPlain(ZipArchiveEntry entry)
    {
        const int reparsePoint = 0x400, directory = 0x10;
        var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
        return unixType is 0 or 0x8000 && (entry.ExternalAttributes & (reparsePoint | directory)) == 0
            && !entry.FullName.EndsWith('/') && !entry.IsEncrypted && entry.CompressedLength == entry.Length;
    }

    private static async Task<byte[]> ReadSmallAsync(ZipArchiveEntry entry, long limit, CancellationToken ct)
    {
        if (!IsPlain(entry) || entry.Length > limit) throw PackFormat.Refuse(Tr("文件清单过大或格式不对"));
        var bytes = new byte[entry.Length];
        await using var content = entry.Open();
        await content.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        if (await content.ReadAsync(new byte[1], ct).ConfigureAwait(false) != 0) throw new ArchiveException(Damaged);
        return bytes;
    }

    /// <summary>
    /// Looks at the end records of the zip before <see cref="ZipArchive"/> does, because that builds an object for
    /// every entry, however many there are. The directory has to end exactly where the end record starts, as it does
    /// in our packs, so its real size cannot be larger than it claims.
    /// </summary>
    private static bool HasSaneDirectory(FileStream stream)
    {
        const int endSize = 22, locatorSize = 20, end64Size = 56;
        if (stream.Length < endSize) return false;
        var endAt = stream.Length - endSize;
        var end = ReadAt(stream, endAt, endSize);
        if (BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054b50 || BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(20)) != 0) return false;
        ulong count = BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(10));
        ulong size = BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(12));
        ulong offset = BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(16));
        if (count == ushort.MaxValue || size == uint.MaxValue || offset == uint.MaxValue)
        {
            if (endAt < locatorSize + end64Size) return false;
            var locator = ReadAt(stream, endAt - locatorSize, locatorSize);
            endAt -= locatorSize + end64Size;
            if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != 0x07064b50 || BinaryPrimitives.ReadUInt64LittleEndian(locator.AsSpan(8)) != (ulong)endAt) return false;
            var end64 = ReadAt(stream, endAt, end64Size);
            if (BinaryPrimitives.ReadUInt32LittleEndian(end64) != 0x06064b50) return false;
            count = BinaryPrimitives.ReadUInt64LittleEndian(end64.AsSpan(32));
            size = BinaryPrimitives.ReadUInt64LittleEndian(end64.AsSpan(40));
            offset = BinaryPrimitives.ReadUInt64LittleEndian(end64.AsSpan(48));
        }
        stream.Position = 0;
        return count <= PackFormat.MaxFiles + 2 && size <= PackFormat.MaxDirectorySize && offset <= (ulong)endAt && offset + size == (ulong)endAt;
    }

    private static byte[] ReadAt(FileStream stream, long position, int count)
    {
        var bytes = new byte[count];
        stream.Position = position;
        stream.ReadExactly(bytes);
        return bytes;
    }
}
