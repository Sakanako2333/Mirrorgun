using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>Where the game needs a file from a mod archive.</summary>
internal enum Place
{
    /// <summary>Version 1 must not put this file anywhere in the game or save folders.</summary>
    NotInstalled,
    /// <summary>Below the mod's own ordered folder in Paks/~mods. Target is the file name.</summary>
    ManagedPak,
    /// <summary>Target is relative to the "Ready Or Not" folder.</summary>
    GameFile,
    /// <summary>Target is relative to %LocalAppData%\ReadyOrNot.</summary>
    SaveFile,
}

/// <param name="Path">Entry name exactly as it is written into the zip.</param>
/// <param name="Kind">What the import dialog should call it; null where the contracts leave room.</param>
/// <param name="Target">See <see cref="Place"/>. "{character}" stands for the voice folder the player picks.</param>
internal sealed record ArchiveEntry(string Path, byte[] Data, FileKind? Kind, Place Place, string? Target = null)
{
    public string FileName => Path[(Path.LastIndexOfAny(['/', '\\']) + 1)..];

    /// <summary>For paks: the asset paths in the form of <see cref="PakInfo.AssetPaths"/>.</summary>
    public IReadOnlyList<string> Assets { get; init; } = [];
}

internal enum Damage
{
    None,
    /// <summary>Cut off before the central directory: nothing can be listed.</summary>
    Truncated,
    /// <summary>Listing works, unpacking the second entry fails.</summary>
    BrokenData,
}

/// <summary>A mod download as it would arrive from Nexus.</summary>
/// <param name="Purpose">One Chinese line for the person trying the sandbox by hand.</param>
internal sealed record ModArchive(string Key, string FileName, string Purpose, IReadOnlyList<ArchiveEntry> Entries)
{
    private static readonly DateTimeOffset EntryTime = new(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);

    public Damage Damage { get; init; }

    /// <summary>Null writes UTF-8 names with the language flag; otherwise names are written in this code page without it.</summary>
    public Encoding? NameEncoding { get; init; }

    /// <summary>Explicit folder entries, as many zip tools add them.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    public ArchiveEntry Entry(string pathEnd) =>
        Entries.Single(e => e.Path.EndsWith(pathEnd, StringComparison.Ordinal));

    public IEnumerable<ArchiveEntry> Installable => Entries.Where(e => e.Place != Place.NotInstalled);

    public byte[] ToZip()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true, NameEncoding))
        {
            foreach (var folder in Folders) zip.CreateEntry(folder.TrimEnd('/') + "/").LastWriteTime = EntryTime;
            foreach (var entry in Entries)
            {
                var zipEntry = zip.CreateEntry(entry.Path, CompressionLevel.Optimal);
                zipEntry.LastWriteTime = EntryTime;
                using var target = zipEntry.Open();
                target.Write(entry.Data);
            }
        }
        var bytes = stream.ToArray();
        return Damage switch
        {
            Damage.Truncated => bytes[..(bytes.Length * 3 / 5)],
            Damage.BrokenData => BreakSecondEntry(bytes),
            _ => bytes,
        };
    }

    /// <summary>Overwrites the start of the second entry's compressed data with a block type deflate does not have.</summary>
    private static byte[] BreakSecondEntry(byte[] zip)
    {
        var end = zip.AsSpan().LastIndexOf([(byte)'P', (byte)'K', (byte)5, (byte)6]);
        var central = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(end + 16));
        var firstNameLength = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(central + 28));
        var firstExtraLength = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(central + 30));
        var firstCommentLength = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(central + 32));
        var second = central + 46 + firstNameLength + firstExtraLength + firstCommentLength;
        var compressedSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(second + 20));
        var localHeader = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(second + 42));
        var data = localHeader + 30
            + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(localHeader + 26))
            + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(localHeader + 28));
        zip.AsSpan(data, Math.Min(compressedSize, 64)).Fill(0xFF);
        return zip;
    }
}
