using System.Text.Json;
using System.Text.Json.Serialization;
using RonMods.Contracts;

namespace RonMods.Library;

/// <summary>
/// migrated/&lt;id of the mod&gt;.json in the data folder: what is in the files of a mod that was brought over from another place. The old files are
/// deleted some time later, and reading many gigabytes again only for that would take long.
/// </summary>
internal sealed class NotedMod
{
    [JsonPropertyName("format")] public int Format { get; set; }
    [JsonPropertyName("files")] public List<NotedFile?>? Files { get; set; }
}

internal sealed class NotedFile
{
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    /// <summary>Null when nobody knew it. Then only the size counts.</summary>
    [JsonPropertyName("crc32"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public uint? Crc { get; set; }
    [JsonPropertyName("mark"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public FileMark? Mark { get; set; }
}

public sealed partial class ModStore
{
    private const string NotedFolder = "migrated";
    private readonly Dictionary<Guid, Dictionary<string, NotedFile>> _noted = [];

    private string NotedName(Guid id) => Path.Combine(DataFile(NotedFolder), $"{id:N}.json");

    private static FileStream OpenToRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.SequentialScan);

    public void NoteContent(ModPackage mod, IReadOnlyDictionary<string, uint> checksums)
    {
        ArgumentNullException.ThrowIfNull(mod);
        ArgumentNullException.ThrowIfNull(checksums);
        Fault?.Invoke("note:started");
        var files = new List<NotedFile?>();
        foreach (var file in mod.Files.Where(f => !f.Generated && !f.IsBroken))
        {
            if (new FileInfo(GetSourcePath(mod, file)) is not { Exists: true } there) continue;
            using var stream = OpenToRead(there.FullName);
            files.Add(new NotedFile { Path = file.LibraryPath, Size = stream.Length, Crc = checksums.TryGetValue(file.LibraryPath, out var crc) ? crc : null, Mark = FileMark.Of(stream.SafeFileHandle) });
        }
        Directory.CreateDirectory(DataFile(NotedFolder));
        _noted.Remove(mod.Id);
        AtomicFile.Write(NotedName(mod.Id), JsonSerializer.SerializeToUtf8Bytes(new NotedMod { Format = StoreFormat.Current, Files = files }, StoreJsonContext.Readable.NotedMod), Fault, Retry);
    }

    public bool? HasNotedContent(ModPackage mod, ModFile file, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(mod);
        ArgumentNullException.ThrowIfNull(file);
        if (!NotedAbout(mod.Id).TryGetValue(file.LibraryPath, out var noted)) return null;
        try
        {
            using var stream = OpenToRead(GetSourcePath(mod, file));
            if (stream.Length != noted.Size) return false;
            if (noted.Crc is not { } crc || (noted.Mark is { Change: not null } mark && FileMark.Of(stream.SafeFileHandle) == mark)) return true;
            var now = new Crc32();
            var buffer = new byte[1 << 20];
            while (stream.Read(buffer) is > 0 and var read)
            {
                ct.ThrowIfCancellationRequested();
                now.Append(buffer.AsSpan(0, read));
            }
            return now.Value == crc;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public void ForgetNotedContent()
    {
        _noted.Clear();
        // Left behind it does no harm: no other mod ever has this id.
        try { if (Directory.Exists(DataFile(NotedFolder))) SafeFolders.DeleteChild(DataFile(NotedFolder), _paths.DataRoot); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    private Dictionary<string, NotedFile> NotedAbout(Guid id)
    {
        if (_noted.TryGetValue(id, out var known)) return known;
        var files = new Dictionary<string, NotedFile>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(NotedName(id)) && JsonSerializer.Deserialize(File.ReadAllBytes(NotedName(id)), StoreJsonContext.Readable.NotedMod) is { } read)
                foreach (var file in read.Files ?? [])
                    if (file is { Path: { } path }) files[path] = file;
        }
        // The same as if nothing had been noted.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { files.Clear(); }
        return _noted[id] = files;
    }
}
