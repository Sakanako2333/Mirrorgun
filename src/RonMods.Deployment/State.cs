using System.Text.Json;
using System.Text.Json.Serialization;
using RonMods.Contracts;

namespace RonMods.Deployment;

/// <summary>One file in the game or save folder that we put there.</summary>
/// <param name="MtimeTicks">Time of the installed file as read back after installing; with Size it tells whether the file is still ours.</param>
/// <param name="SourceMtimeTicks">Time of the library file when it was installed; tells whether the library file was replaced since.</param>
/// <param name="Linked">
/// Only read from records of 1.2.0 and earlier: a pak that is the library file itself, under a second name (hard link). It stays noted
/// until the next apply puts a copy in its place.
/// </param>
/// <param name="Sha256">Null when nobody knows it, as for large shared paks of 1.2.0.</param>
/// <param name="HasBackup">The file that was there before us is kept at the mirrored path below originals.</param>
/// <param name="Found">
/// The file was in the game before us and only has the same content. It is never deleted: when it has to leave, it is
/// set aside. False also for records written before this was noted. Set as well for a changed setting of the game that an update of the
/// game may have brought: whose it is cannot be told any more, so it is not deleted either.
/// </param>
/// <param name="FoundUnclear">
/// <paramref name="Found"/> is only a guess to be safe: the file came back from where an older version had kept it without a note. Such a
/// file goes with the mod when the player also wants the changed settings deleted.
/// </param>
/// <param name="Version">As in <see cref="DesiredFile.Version"/>. An older program does not write it back.</param>
internal sealed record ManifestEntry(
    TargetRoot Root, string RelativePath, Guid ModId, string ModName, string SourcePath, FileKind Kind,
    bool Linked, long Size, long MtimeTicks, long SourceMtimeTicks, string? Sha256, bool HasBackup, bool Found = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FoundUnclear = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Version = null)
{
    /// <summary>For <see cref="StoreIndexFile.Found"/>: null when nobody knows.</summary>
    [JsonIgnore] public bool? FoundNote => FoundUnclear ? null : Found;
}

internal sealed record DirRef(TargetRoot Root, string RelativePath);

internal sealed class Manifest
{
    /// <summary>
    /// 2 = has files of ronbank, which no program before 0.7.0 knows; 3 = of ReShade, its presets or shaders, unknown before 0.8.0;
    /// 4 = dlls of mods beside the game's exe, 5 = settings of the game, both unknown before 1.3.0.
    /// Everything else is still written as 1, so that a player who does not use these can go back to an older program.
    /// </summary>
    public const int CurrentVersion = 5;
    public int Version { get; set; } = 1;
    /// <summary>The transaction that wrote this file. Equal to the journal's id means that transaction is committed.</summary>
    public string? LastTxId { get; set; }
    public string? GameBuildId { get; set; }
    public List<ManifestEntry> Entries { get; set; } = [];
    /// <summary>
    /// On disk only, see <see cref="ForDisk"/>: the entries of <see cref="FileKind.BankLoader"/>. An older program reads
    /// the whole file before it looks at the version. A kind it does not know among Entries would make the records
    /// "damaged" for it, and then it forgets everything that is installed; a list it does not know is passed over.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ManifestEntry>? BankLoader { get; set; }
    /// <summary>In the same way: the entries of ReShade, its presets and shaders.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ManifestEntry>? ReShade { get; set; }
    /// <summary>In the same way: the entries of <see cref="FileKind.GameDll"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ManifestEntry>? GameDlls { get; set; }
    /// <summary>In the same way: the entries of <see cref="FileKind.GameConfig"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ManifestEntry>? GameConfigs { get; set; }
    /// <summary>Folders in the game or save folder that did not exist before we created them.</summary>
    public List<DirRef> CreatedDirs { get; set; } = [];
    /// <summary>Saves we installed that the game has rewritten since. They are the game's now; remembered only so that this is said once.</summary>
    public List<DirRef> HandedOver { get; set; } = [];
    /// <summary>Files of ours left in the game because the original they replaced could not be put back (backup unreachable).</summary>
    public List<DirRef> LeftInPlace { get; set; } = [];
    /// <summary>
    /// Files that were in a script folder (or beside UE4SS) before we first put something there. They are somebody
    /// else's and stay when our files leave; every other extra file there was made by the mod and leaves with it.
    /// </summary>
    public List<DirRef> FoundFiles { get; set; } = [];
    /// <summary>
    /// Library files that were written to through a file in the game folder that 1.2.0 or earlier shared with them. Not installed anywhere until the
    /// mod is imported again (the library file then has another size or time).
    /// </summary>
    public List<DamagedSource> DamagedSources { get; set; } = [];
    /// <summary>Ids of the <see cref="ResetTask"/>s that were carried out, for as long as the library still lists them. Nothing is deleted twice.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SettledSettings { get; set; }

    /// <summary>Mods whose files a run could not take away and left as they were, see <see cref="Contracts.KeptIn"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KeptIn? KeptIn { get; set; }

    /// <summary>The oldest format whose programs know this kind.</summary>
    private static int VersionOf(FileKind kind) => kind switch
    {
        FileKind.GameConfig => 5,
        FileKind.GameDll => 4,
        FileKind.ReShadeCore or FileKind.ReShadePreset or FileKind.ReShadeShader => 3,
        FileKind.BankLoader => 2,
        _ => 1,
    };

    public static int VersionFor(IEnumerable<ManifestEntry> entries) => entries.Select(e => VersionOf(e.Kind)).DefaultIfEmpty(1).Max();

    public Manifest ForDisk()
    {
        var copy = (Manifest)MemberwiseClone();
        List<ManifestEntry>? Of(int version) => Entries.Where(e => VersionOf(e.Kind) == version).ToList() is { Count: > 0 } some ? some : null;
        (copy.Version, copy.Entries, copy.BankLoader, copy.ReShade, copy.GameDlls, copy.GameConfigs) = (VersionFor(Entries), Of(1) ?? [], Of(2), Of(3), Of(4), Of(5));
        return copy;
    }
}

/// <param name="MtimeTicks">Time of the damaged library file when the damage was seen.</param>
internal sealed record DamagedSource(string Path, long Size, long MtimeTicks);

internal enum OpKind { MkDir, Move, Place, Swap, Write, RmDir }

/// <summary>
/// A step that can be undone by looking at the disk only.
/// MkDir: To. Move: From -> To (To does not exist before). Place: a copy of the library file From at To; in a journal of 1.2.0 or
/// earlier it can be the library file itself under a second name (hard link).
/// Swap: like Place, but To holds one of our files, which is replaced in one step and kept as To + ".ronmods-old".
/// Write: a small text file To with the content Text. RmDir: removes the empty folder To.
/// </summary>
internal sealed class JournalOp
{
    public OpKind Kind { get; set; }
    public string? From { get; set; }
    public string To { get; set; } = "";
    public long Size { get; set; }
    public long MtimeTicks { get; set; }
    /// <summary>The moved file is not ours; its progress marker is flushed to disk before the move.</summary>
    public bool Foreign { get; set; }
    /// <summary>
    /// For a move of an original into the backup folder. When undoing finds a different file back at From (Steam
    /// updated the game after a crash), that one is the current original and the backup goes here instead.
    /// For a move or swap of our own file: where the parked file goes when it turns out after the commit that
    /// somebody wrote to it, so that it must not be deleted.
    /// </summary>
    public string? AsideTo { get; set; }
    public string? Text { get; set; }
    /// <summary>
    /// Move and Swap of one of our files: its time when the plan was made, 0 = not checked. The file is deleted in
    /// the end, so a change made since (the player, the game, Steam) must stop the run.
    /// </summary>
    public long ExpectedMtimeTicks { get; set; }
    /// <summary>With ExpectedMtimeTicks: the size the file had when the plan was made. Null = not checked.</summary>
    public long? ExpectedSize { get; set; }
    /// <summary>Content the file must still have; for files where size and time are not proof enough. Null = not checked.</summary>
    public string? ExpectedSha256 { get; set; }
    /// <summary>Place and Swap of a file that somebody else may have one of at the same place: only this content is deleted when undoing. Null = size and time decide.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Sha256 { get; set; }
}

internal sealed class Journal
{
    /// <summary>The higher one of the manifests before and after the run, see <see cref="Manifest.VersionFor"/>.</summary>
    public int Version { get; set; } = 1;
    public string TxId { get; set; } = "";
    /// <summary>
    /// There was a manifest when the run began. When it is missing afterwards, it was lost, and with it the answer to whether the run was
    /// committed. False also in journals of 1.2.0 and earlier, which did not note it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HadRecords { get; set; }
    public List<JournalOp> Ops { get; set; } = [];
    /// <summary>Our own replaced or removed files, parked under a temporary name; deleted once committed.</summary>
    public List<string> Cleanup { get; set; } = [];
    /// <summary>Folders we created that are no longer needed; removed after commit when empty. Deepest first.</summary>
    public List<string> RemoveDirs { get; set; } = [];
    /// <summary>Backup folders that may be empty after commit. Deepest first.</summary>
    public List<string> PruneDirs { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Manifest))]
[JsonSerializable(typeof(Journal))]
[JsonSerializable(typeof(SetAsideManifest))]
[JsonSerializable(typeof(StoreIndex))]
internal sealed partial class StateJson : JsonSerializerContext;

/// <summary>&lt;library&gt;/set-aside/&lt;id&gt;/manifest.json; the files themselves are below files/ with their path in the game folder.</summary>
internal sealed class SetAsideManifest
{
    public const int CurrentVersion = 1;
    public int Version { get; set; } = CurrentVersion;
    public string Id { get; set; } = "";
    /// <summary>The game folder they came from; several game folders can share one library.</summary>
    public string GameId { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public List<string> Files { get; set; } = [];
    /// <summary>Folders that were moved as a whole, so that empty ones come back too.</summary>
    public List<string> Dirs { get; set; } = [];
    public long TotalSize { get; set; }
}

/// <summary>Damaged: read, but not what we wrote. Unreadable: the read itself failed (locked, drive error), so the content is unknown.</summary>
internal enum LoadStatus { Missing, Ok, Damaged, Newer, Unreadable }

internal static class StateFiles
{
    public const string Temp = ".ronmods-tmp";
    /// <summary>One of our own files on its way out; deleted after commit.</summary>
    public const string Old = ".ronmods-old";
    /// <summary>One of our own files on its way to another target.</summary>
    public const string Moving = ".ronmods-mv";
    /// <summary>The replacement for one of our files, before it takes its place.</summary>
    public const string New = ".ronmods-new";

    public static bool IsReserved(string path) =>
        path.EndsWith(Temp, StringComparison.OrdinalIgnoreCase) || path.EndsWith(Old, StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(Moving, StringComparison.OrdinalIgnoreCase) || path.EndsWith(New, StringComparison.OrdinalIgnoreCase);

    public static byte[] Serialize(Manifest manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest.ForDisk(), StateJson.Default.Manifest);
    public static byte[] Serialize(Journal journal) => JsonSerializer.SerializeToUtf8Bytes(journal, StateJson.Default.Journal);
    public static string Serialize(StoreIndex index) => JsonSerializer.Serialize(index, StateJson.Default.StoreIndex);
    public static string Serialize(SetAsideManifest manifest) => JsonSerializer.Serialize(manifest, StateJson.Default.SetAsideManifest);

    /// <summary>Null when missing, unreadable or not ours to read.</summary>
    public static SetAsideManifest? LoadSetAside(IFileSystem fs, string path)
    {
        try
        {
            var data = fs.ReadAll(path);
            if (data is null) return null;
            var manifest = JsonSerializer.Deserialize(data, StateJson.Default.SetAsideManifest);
            if (manifest is null || manifest.Version != SetAsideManifest.CurrentVersion || manifest.Files is null || manifest.Dirs is null) return null;
            if (manifest.Files.Concat(manifest.Dirs).Any(f => !SafePath.TryNormalize(f, out var normalized, out _) || normalized != f)) return null;
            return manifest;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static (Manifest Manifest, LoadStatus Status) LoadManifest(IFileSystem fs, string path)
    {
        byte[]? data;
        try { data = fs.ReadAll(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (new Manifest(), LoadStatus.Unreadable); }
        return ParseManifest(data);
    }

    public static (Manifest Manifest, LoadStatus Status) ParseManifest(byte[]? data)
    {
        if (data is null) return (new Manifest(), LoadStatus.Missing);
        try
        {
            var manifest = JsonSerializer.Deserialize(data, StateJson.Default.Manifest);
            if (manifest is null || manifest.Version < 1 || manifest.Entries is null || manifest.CreatedDirs is null) return (new Manifest(), LoadStatus.Damaged);
            if (manifest.Version > Manifest.CurrentVersion) return (new Manifest(), LoadStatus.Newer);
            (manifest.Entries, manifest.BankLoader, manifest.ReShade, manifest.GameDlls, manifest.GameConfigs) =
                ([.. manifest.Entries, .. manifest.BankLoader ?? [], .. manifest.ReShade ?? [], .. manifest.GameDlls ?? [], .. manifest.GameConfigs ?? []], null, null, null, null);
            if (manifest.KeptIn is { } kept && (kept.Run is null || kept.Mods is null || kept.Numbered is null)) manifest.KeptIn = null;
            manifest.HandedOver ??= [];
            manifest.LeftInPlace ??= [];
            manifest.FoundFiles ??= [];
            manifest.DamagedSources ??= [];
            if (manifest.DamagedSources.Any(d => d is null || d.Path is null)) return (new Manifest(), LoadStatus.Damaged);
            if (manifest.HandedOver.Concat(manifest.LeftInPlace).Concat(manifest.FoundFiles).Any(r => r is null || !Enum.IsDefined(r.Root) ||
                    !SafePath.TryNormalize(r.RelativePath, out var clean, out _) || clean != r.RelativePath)) return (new Manifest(), LoadStatus.Damaged);
            var seen = new HashSet<string>();
            foreach (var entry in manifest.Entries)
            {
                if (entry is null || entry.SourcePath is null || entry.ModName is null || entry.Size < 0 ||
                    !SafePath.TryNormalize(entry.RelativePath, out var normalized, out _) || normalized != entry.RelativePath ||
                    !Enum.IsDefined(entry.Root) || !seen.Add(InstallTarget.Create(entry.Root, entry.RelativePath).Key))
                    return (new Manifest(), LoadStatus.Damaged);
            }
            foreach (var dir in manifest.CreatedDirs)
            {
                if (dir is null || dir.RelativePath is null || !Enum.IsDefined(dir.Root) ||
                    (dir.RelativePath.Length > 0 && (!SafePath.TryNormalize(dir.RelativePath, out var normalized, out _) || normalized != dir.RelativePath)))
                    return (new Manifest(), LoadStatus.Damaged);
            }
            return (manifest, LoadStatus.Ok);
        }
        catch (JsonException)
        {
            return (new Manifest(), LoadStatus.Damaged);
        }
    }

    public static (Journal? Journal, LoadStatus Status) LoadJournal(IFileSystem fs, string path)
    {
        var data = fs.ReadAll(path);
        if (data is null) return (null, LoadStatus.Missing);
        try
        {
            var journal = JsonSerializer.Deserialize(data, StateJson.Default.Journal);
            if (journal is null || journal.Version < 1 || string.IsNullOrEmpty(journal.TxId) || journal.Ops is null ||
                journal.Cleanup is null || journal.RemoveDirs is null || journal.PruneDirs is null) return (null, LoadStatus.Damaged);
            if (journal.Version > Manifest.CurrentVersion) return (null, LoadStatus.Newer);
            foreach (var op in journal.Ops)
            {
                if (op is null || !Enum.IsDefined(op.Kind) || !Path.IsPathFullyQualified(op.To) ||
                    (op.AsideTo is not null && !Path.IsPathFullyQualified(op.AsideTo)) ||
                    (op.Kind is OpKind.Move or OpKind.Place or OpKind.Swap && (op.From is null || !Path.IsPathFullyQualified(op.From))) ||
                    (op.Kind == OpKind.Write && op.Text is null))
                    return (null, LoadStatus.Damaged);
            }
            if (journal.Cleanup.Concat(journal.RemoveDirs).Concat(journal.PruneDirs).Any(p => p is null || !Path.IsPathFullyQualified(p)))
                return (null, LoadStatus.Damaged);
            // Cleanup deletes files: only ever names that are ours by construction.
            if (journal.Cleanup.Any(p => !p.EndsWith(Old, StringComparison.Ordinal))) return (null, LoadStatus.Damaged);
            return (journal, LoadStatus.Ok);
        }
        catch (JsonException)
        {
            return (null, LoadStatus.Damaged);
        }
    }
}
