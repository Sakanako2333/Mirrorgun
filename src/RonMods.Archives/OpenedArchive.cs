using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Archives.Zip;
using SharpCompress.Common.Rar;
using SharpCompress.Common.SevenZip;
using SharpCompress.IO;
using SharpCompress.Readers;

namespace RonMods.Archives;

/// <summary>One zip, 7z or rar (all its volumes) opened for reading.</summary>
internal sealed class OpenedArchive : IDisposable
{
    private readonly ArchiveSource _source;
    private readonly List<GuardedStream> _streams = [];
    private readonly Watch _watch;
    private bool? _crcUsable;
    private IArchive? _archive;
    private List<IArchiveEntry>? _entries;

    /// <summary>How many solid 7z blocks were opened by the last extraction. One per block is the point of <see cref="ExtractSevenZip"/>.</summary>
    internal int SevenZipBlocksOpened { get; private set; }

    /// <summary>True when 7z had to fall back to opening every file separately, which is correct but very slow.</summary>
    internal bool SevenZipUsedSlowPath { get; private set; }

    /// <summary>No zip or rar entry header is shorter than this.</summary>
    private const int MinHeaderSize = 16;

    private long TotalLength { get; set; }

    private OpenedArchive(ArchiveSource source, Watch watch) => (_source, _watch) = (source, watch);

    public static OpenedArchive Open(ArchiveSource source, Watch watch)
    {
        if (source.Problem is not null) throw source.Problem;
        var opened = new OpenedArchive(source, watch);
        try
        {
            foreach (var volume in source.Volumes)
            {
                try { opened._streams.Add(new GuardedStream(new FileStream(volume, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024), watch)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw Failure.FromRead(ex, volume); }
            }
            // Every legitimate pass over an archive reads it about once; several times its size without any output is a loop.
            opened.TotalLength = opened._streams.Sum(s => s.Length);
            watch.Allowance = (4 * opened.TotalLength) + (4 * 1024 * 1024);
            opened.Guard(() =>
            {
                var options = new ReaderOptions { LeaveStreamOpen = true, ArchiveEncoding = NameDecoder.CreateEncoding() };
                var streams = opened._streams;
                if (source.Kind == ArchiveKind.Zip) ZipPrecheck.Validate(streams[0], watch.Check);
                opened._archive = source.Kind switch
                {
                    ArchiveKind.Zip => ZipArchive.Open(streams[0], options),
                    ArchiveKind.SevenZip => streams.Count == 1 ? SevenZipArchive.Open(streams[0], options) : SevenZipArchive.Open(streams.Cast<Stream>(), options),
                    _ => streams.Count == 1 ? RarArchive.Open(streams[0], options) : RarArchive.Open(streams.Cast<Stream>(), options),
                };
                opened._entries = [];
                // Zip and rar give every entry its own header and its own packed bytes, so neither the number
                // of entries nor their packed sizes can add up to more than the file. Checked while the
                // entries are still being read: a header that sends the library in circles yields the same
                // entry again and again, and each round can cost as much memory as the entry claims to need.
                var separate = source.Kind != ArchiveKind.SevenZip;
                var mostEntries = Math.Min(Plan.MaxEntries, separate ? (opened.TotalLength / MinHeaderSize) + 1 : Plan.MaxEntries);
                long packed = 0;
                foreach (var entry in opened._archive.Entries)
                {
                    watch.Check();
                    if (opened._entries.Count >= mostEntries)
                        throw mostEntries == Plan.MaxEntries ? Failure.TooManyEntries(source.Name, Plan.MaxEntries) : Failure.Damaged(source.Name);
                    if (separate && !entry.IsDirectory && entry.IsComplete && (packed += Math.Max(0, entry.CompressedSize)) > opened.TotalLength) throw Failure.Damaged(source.Name);
                    opened._entries.Add(entry);
                }
            });
            return opened;
        }
        catch
        {
            opened.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        try { _archive?.Dispose(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* a broken archive must not hide the real error */ }
        foreach (var stream in _streams) stream.Dispose();
    }

    public Plan BuildPlan()
    {
        var plan = new Plan();
        Guard(() =>
        {
            var entries = _entries!;
            FindOutAboutCrc();
            var keys = entries.Select(e => e.Key ?? string.Empty).ToList();
            // 7z stores names as UTF-16, there is nothing to guess.
            IReadOnlyList<string> names = _source.Kind == ArchiveKind.SevenZip ? keys : NameDecoder.Decode(keys);
            var withData = 0;
            var locked = new List<string>();
            for (var i = 0; i < entries.Count; i++)
            {
                _watch.Check();
                var entry = entries[i];
                if (entry.IsDirectory || entry is SevenZipArchiveEntry { IsAnti: true }) continue;
                if (!entry.IsComplete) throw Failure.MissingVolumes(_source.Name);
                var size = entry.Size;
                // Some Windows tools write folder entries with a backslash, which the library takes for files.
                if (size == 0 && names[i].EndsWith('\\')) continue;
                if (size > 0) withData++;
                // SharpCompress reports stream-less (empty) 7z files as encrypted.
                if (entry.IsEncrypted && !(_source.Kind == ArchiveKind.SevenZip && size == 0)) locked.Add(names[i]);
                else if (LinkReason(entry) is { } reason) plan.Reject(names[i], reason);
                else plan.Add(names[i], size, i, StatedCrc(entry));
            }
            // Without a password a protected rar or zip still "extracts", as noise. Those entries are never offered.
            if (locked.Count > 0 && locked.Count >= withData) throw Failure.Password(_source.Name);
            foreach (var name in locked) plan.Reject(name, Tr("设置了密码，无法解压"));
        });
        return plan;
    }

    /// <summary>Links are never created: they are the classic way to make a later entry land outside the destination.</summary>
    private static string? LinkReason(IArchiveEntry entry)
    {
        var link = Tr("是符号链接或硬链接，为了安全没有解压");
        const int reparsePoint = 0x400;
        if (!string.IsNullOrEmpty(entry.LinkTarget)) return link;
        var attributes = entry.Attrib ?? 0;
        switch (entry)
        {
            case RarEntry rar:
                if (rar.IsRedir || IsUnixLink(attributes)) return link;
                // Unix modes use the top four bits for the file type; without them these are Windows attributes.
                return (attributes & 0xF000) == 0 && (attributes & reparsePoint) != 0 ? link : null;
            case SevenZipEntry sevenZip:
                // 7-Zip on Unix keeps the mode in the high half and marks that with bit 15.
                var extended = sevenZip.ExtendedAttrib ?? attributes;
                if ((extended & 0x8000) != 0 && IsUnixLink(extended >>> 16)) return link;
                return (extended & reparsePoint) != 0 ? link : null;
            default:
                // Zip: Unix mode in the high half of the external attributes, DOS attributes in the low byte.
                if (IsUnixLink(attributes >>> 16)) return link;
                return (attributes & reparsePoint) != 0 ? link : null;
        }

        static bool IsUnixLink(int mode) => (mode & 0xF000) == 0xA000;
    }

    public long BytesToProcess(IReadOnlyList<PlanItem> wanted)
    {
        var chosen = wanted.ToDictionary(w => w.Index);
        return Guard(() => _source.Kind switch
        {
            ArchiveKind.SevenZip => SevenZipBlocks(chosen).Sum(b => b.Members.Take(b.LastWanted + 1).Sum(m => m.Size)),
            ArchiveKind.Rar when IsSolidRar() => SizesUpToLast(chosen),
            _ => wanted.Sum(w => w.Size),
        });
    }

    public void Extract(IReadOnlyList<PlanItem> wanted, Extraction extraction)
    {
        var chosen = wanted.ToDictionary(w => w.Index);
        Guard(() =>
        {
            FindOutAboutCrc();
            switch (_source.Kind)
            {
                case ArchiveKind.SevenZip: ExtractSevenZip(chosen, extraction); break;
                case ArchiveKind.Rar when IsSolidRar(): ExtractSolidRar(chosen, extraction); break;
                default: ExtractEachEntry(chosen, extraction); break;
            }
        });
    }

    /// <summary>Zip and ordinary rar: every entry is compressed on its own and can be opened directly.</summary>
    private void ExtractEachEntry(Dictionary<int, PlanItem> chosen, Extraction extraction)
    {
        foreach (var (index, item) in chosen.OrderBy(c => c.Key))
        {
            var entry = _entries![index];
            if (item.Size == 0 && _source.Kind != ArchiveKind.Zip) { extraction.WriteEmpty(item); continue; }
            using var stream = entry.OpenEntryStream();
            extraction.Write(stream, item, ExpectedCrc(entry), mayHoldMore: true);
        }
    }

    private bool IsSolidRar() => _archive is RarArchive { IsSolid: true };

    private long SizesUpToLast(Dictionary<int, PlanItem> chosen)
    {
        if (chosen.Count == 0) return 0;
        var last = chosen.Keys.Max();
        return _entries!.Take(last + 1).Where(e => !e.IsDirectory).Sum(e => e.Size);
    }

    /// <summary>
    /// Solid rar: each file needs the decoder state left by the ones before it, so the archive is read once
    /// from the start and unwanted files are decoded and dropped.
    /// </summary>
    private void ExtractSolidRar(Dictionary<int, PlanItem> chosen, Extraction extraction)
    {
        if (chosen.Count == 0) return;
        var last = chosen.Keys.Max();
        using var reader = _archive!.ExtractAllEntries();
        for (var index = 0; index <= last; index++)
        {
            if (!reader.MoveToNextEntry() || reader.Entry.Key != _entries![index].Key) throw Failure.Damaged(_source.Name);
            if (reader.Entry.IsDirectory) continue;
            using var stream = reader.OpenEntryStream();
            if (chosen.TryGetValue(index, out var item)) extraction.Write(stream, item, ExpectedCrc(_entries[index]), mayHoldMore: true);
            else extraction.Skip(stream, _entries[index].Size);
        }
    }

    /// <summary>A 7z block ("folder"): files compressed together as one stream, in this order.</summary>
    private sealed record SevenZipBlock(List<(int Index, long Size)> Members, int LastWanted);

    private List<SevenZipBlock> SevenZipBlocks(Dictionary<int, PlanItem> chosen)
    {
        // SharpCompress marks every file of a block except the first as IsSolid. Files without data belong
        // to no block but get the same marks, so a zero-length file has to be opened to tell which it is.
        var blocks = new List<List<(int Index, long Size)>>();
        for (var i = 0; i < _entries!.Count; i++)
        {
            var entry = _entries[i];
            if (entry.IsDirectory) continue;
            var size = entry.Size;
            if (!entry.IsSolid)
            {
                if (size == 0)
                {
                    using var probe = entry.OpenEntryStream();
                    if (ReferenceEquals(probe, Stream.Null)) continue;
                }
                blocks.Add([]);
            }
            else if (size == 0) continue;
            if (blocks.Count == 0) throw Failure.Damaged(_source.Name);
            blocks[^1].Add((i, size));
        }
        return blocks
            .Select(members => new SevenZipBlock(members, members.FindLastIndex(m => m.Size > 0 && chosen.ContainsKey(m.Index))))
            .Where(block => block.LastWanted >= 0)
            .ToList();
    }

    /// <summary>
    /// SharpCompress 1.0 restarts decompression of the whole block for every file it is asked for, which
    /// makes a solid archive with thousands of files take hours. Here the block's stream is taken from
    /// under the first file's stream and read straight through once.
    /// </summary>
    private void ExtractSevenZip(Dictionary<int, PlanItem> chosen, Extraction extraction)
    {
        SevenZipBlocksOpened = 0;
        SevenZipUsedSlowPath = false;
        foreach (var item in chosen.Values.Where(i => i.Size == 0)) extraction.WriteEmpty(item);

        foreach (var block in SevenZipBlocks(chosen))
        {
            using var first = _entries![block.Members[0].Index].OpenEntryStream();
            SevenZipBlocksOpened++;
            if (first is not SharpCompressStream { Stream: { } blockStream })
            {
                SevenZipUsedSlowPath = true;
                ExtractEachEntry(block.Members.Where(m => m.Size > 0 && chosen.ContainsKey(m.Index)).ToDictionary(m => m.Index, m => chosen[m.Index]), extraction);
                continue;
            }
            for (var m = 0; m <= block.LastWanted; m++)
            {
                var (index, size) = block.Members[m];
                if (size == 0) continue;
                if (chosen.TryGetValue(index, out var item)) extraction.Write(blockStream, item, ExpectedCrc(_entries[index]), mayHoldMore: false);
                else extraction.Skip(blockStream, size);
            }
        }
    }

    /// <summary>Has to come before any entry is opened: the check moves the read position of the volumes.</summary>
    private void FindOutAboutCrc() => _crcUsable ??= _source.Kind != ArchiveKind.Rar || !Rar5Hashes.MayBePresent(_streams, _watch.Token);

    /// <summary>For the listing. Zero counts as "not stated": some tools leave the field empty.</summary>
    private uint? StatedCrc(IArchiveEntry entry) => ExpectedCrc(entry) is { } crc and not 0 ? crc : null;

    private uint? ExpectedCrc(IArchiveEntry entry)
    {
        // With a BLAKE2sp hash there is no CRC to compare. The hash itself is not verified (it would need an
        // own BLAKE2sp implementation); such files are checked by their size only.
        if (_crcUsable != true) return null;
        long crc;
        try { crc = entry.Crc; }
        catch (Exception ex) when (ex is ArgumentNullException or InvalidOperationException) { return null; }
        // 7z and rar report "no CRC stored" as zero.
        return crc == 0 && _source.Kind != ArchiveKind.Zip ? null : (uint)crc;
    }

    private void Guard(Action action) => Guard<object?>(() => { action(); return null; });

    private T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception ex) when (ex is not (Failure or OperationCanceledException))
        {
            if (!_source.Confirmed) throw Failure.NotAnArchive(_source.Name, ex);
            var failure = Failure.FromArchive(ex, _source.Name, _source.Volumes[0]);
            // A set with its last parts missing looks exactly like a damaged archive from the inside.
            throw _source.IsVolumeSet && failure is Failure { Kind: FailureKind.Damaged } ? Failure.MissingVolumes(_source.Name, null, ex) : failure;
        }
    }
}
