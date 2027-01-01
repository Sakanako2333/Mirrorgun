using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;
using RonMods.Contracts;

namespace RonMods.Library;

/// <summary>
/// library-move.json in the data folder, from before the first change until the new place is in the settings. Which of
/// the two folders is the library follows from the markers: the new one only gets its name when it is complete. A copy
/// becomes the library only when the settings name it: until then the old one is complete too, and other windows use it.
/// </summary>
internal sealed class LibraryMoveFile
{
    [JsonPropertyName("format")] public int Format { get; set; }
    [JsonPropertyName("from")] public string? From { get; set; }
    [JsonPropertyName("to")] public string? To { get; set; }
    [JsonPropertyName("libraryId")] public Guid LibraryId { get; set; }
    [JsonPropertyName("copied")] public bool Copied { get; set; }
    /// <summary>The old folder stays the library, and the copy is only there to be deleted.</summary>
    [JsonPropertyName("back")] public bool Back { get; set; }
    /// <summary>Written when the copy is complete.</summary>
    [JsonPropertyName("files")] public List<CopiedFile?>? Files { get; set; }
}

/// <summary>What tells without reading a file that nobody has touched it since. Programs can put the time back, but not the change time.</summary>
internal sealed record FileMark
{
    [JsonPropertyName("time")] public long Time { get; init; }
    /// <summary>Null when the drive does not keep it. Then the content has to be read.</summary>
    [JsonPropertyName("change")] public long? Change { get; init; }

    public static FileMark Of(SafeFileHandle file) => new() { Time = File.GetLastWriteTimeUtc(file).Ticks, Change = ChangeTime.Of(file) };
}

/// <summary>One file that a move copied.</summary>
internal sealed class CopiedFile
{
    [JsonPropertyName("path")] public string? Path { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
    [JsonPropertyName("old")] public FileMark? Old { get; set; }
    [JsonPropertyName("copy")] public FileMark? Copy { get; set; }

    private bool IsSame(FileStream stream, FileMark? mark) => stream.Length == Size
        && ((mark is { Change: not null } && FileMark.Of(stream.SafeFileHandle) == mark) || string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), Sha256, StringComparison.Ordinal));

    /// <summary>Whether the counterpart still is what was copied, without following any link. No when it cannot be read.</summary>
    public bool HasGoodCopy(string otherRoot, string relativePath, FileMark? mark)
    {
        try
        {
            if (HasLinkBetween(otherRoot, relativePath)) return false;
            var file = System.IO.Path.Combine(otherRoot, relativePath);
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.SequentialScan);
            return IsSame(stream, mark);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool HasLinkBetween(string root, string relativePath)
    {
        var current = root;
        if (SafeFolders.IsLink(current)) return true;
        var parts = relativePath.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        for (var i = 0; i < parts.Length; i++)
        {
            current = System.IO.Path.Combine(current, parts[i]);
            if (i == parts.Length - 1 ? SafeFolders.IsLink(new FileInfo(current)) : SafeFolders.IsLink(current))
                return true;
        }
        return false;
    }

    /// <returns>False when it is another file by now, or has other content. Then it is still there.</returns>
    public bool DeleteIfSame(string file, FileMark? mark)
    {
        // On Windows nobody can write to it from here on until it is gone.
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.SequentialScan);
        if (!IsSame(stream, mark)) return false;
        var info = new FileInfo(file);
        if (info.IsReadOnly) info.IsReadOnly = false;
        info.Delete();
        return true;
    }
}

public sealed partial class ModStore
{
    private const string MoveName = "library-move.json";
    private const string ProgramName = "Mirrorgun.exe";
    private LibraryMoveFile? _moveDone;
    /// <summary>Set together with <see cref="_moveDone"/>.</summary>
    private Dictionary<string, CopiedFile> _moveCopied = [];

    /// <summary>What reading everything does about library-move.json.</summary>
    private enum OpenMove
    {
        /// <summary>Nothing: settling needs the lock of the engine runs, which only the callers of Load and MoveLibrary hold.</summary>
        Leave,
        /// <summary>It was interrupted.</summary>
        Settle,
        /// <summary>It is the move that is running right now.</summary>
        GoOn,
    }

    public LibraryMoved? LibraryMoved { get; set; }
    public bool MoveUnfinished => File.Exists(DataFile(MoveName));

    /// <summary>Tests have one drive only.</summary>
    internal bool AlwaysCopy { get; set; }

    private string? BesideProgram => _paths.ProgramFolder is { } folder ? LibraryLocation.Full(Path.Combine(folder, LibraryLocation.SubFolderName)) : null;
    /// <summary>Named after the library, because it is deleted without asking: a folder of somebody else must never have this name.</summary>
    private static string Unfinished(string to, Guid libraryId) => $"{to}.moving-{libraryId:N}";

    /// <summary>As versions up to 1.2.0 called it. Ours only when it has the marker of this library.</summary>
    private static string? OldUnfinished(string to, Guid libraryId) => to + ".moving" is var folder && LibraryLocation.ReadMarker(folder).Id == libraryId ? folder : null;
    private static bool SameDrive(string a, string b) => string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);

    public LibraryMoveOffer? MoveOffer
    {
        get
        {
            if (!_loaded || !_ready || BesideProgram is not { } to || SafeFolders.SamePath(to, _libraryRoot)) return null;
            if (_paths.ProgramFolderProblem(_settings.GameRoot) is not null || LibraryLocation.IsInside(to, _libraryRoot) || LibraryLocation.IsInside(_libraryRoot, to)) return null;
            if (LibraryLocation.ReadMarker(to).Exists || !LibraryLocation.IsMissingOrEmpty(to)) return null;
            var same = !AlwaysCopy && SameDrive(_libraryRoot, to);
            var parent = Path.GetDirectoryName(_libraryRoot);
            var kind = SafeFolders.SamePath(_libraryRoot, LibraryLocation.Full(_paths.LegacyLibraryRoot(_settings.GameRoot))) ? (same ? LibraryMoveKind.Automatic : LibraryMoveKind.Ask)
                // The new version was unpacked somewhere else, and the mods stayed with the old one.
                : parent is not null && File.Exists(Path.Combine(parent, ProgramName)) ? LibraryMoveKind.Ask
                : LibraryMoveKind.Possible;
            if (_settings.LibraryStaysAt is { } stays && SafeFolders.SamePath(stays, _libraryRoot)) kind = LibraryMoveKind.Possible;
            return new LibraryMoveOffer(kind, _libraryRoot, to, same, _mods.Sum(m => SizeOnDisk(m)));
        }
    }

    public void MoveLibrary(string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var storeLock = Begin(SettingsName, LibraryName, ProfilesName);
        RequireLibrary();
        var from = _libraryRoot;
        var to = LibraryLocation.Full(destination);
        if (SafeFolders.SamePath(from, to)) return;
        if (_libraryId is not { } id) throw new InvalidOperationException(Tr("Mod 库的标记文件读不出来，所以没有搬，文件没有动。请点“刷新”后再试。")).ForPlayer();
        if (LibraryLocation.IsInside(to, from) || LibraryLocation.IsInside(from, to))
            throw new InvalidOperationException(Trf($"新位置 {to} 和现在的 Mod 库互相包含，所以没有搬，文件没有动。")).ForPlayer();
        if (!SafeFolders.SamePath(LibraryLocation.Resolve(to, _settings.GameRoot, _paths.GameLocalAppData, _paths.OnlyInside, out var marker), to) || marker.Exists)
            throw new InvalidOperationException(Trf($"{to} 里已经有别的文件，所以没有搬，文件没有动。")).ForPlayer();

        var copy = AlwaysCopy || !SameDrive(from, to);
        if (copy) RequireSpace(from, to);
        Dispose(); // the staging lock would keep the folder in its place
        var note = new LibraryMoveFile { Format = StoreFormat.Current, From = from, To = to, LibraryId = id, Copied = copy };
        WriteMove(note);
        try
        {
            Fault?.Invoke("move:noted");
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            // An empty folder of that name is in the way of a rename.
            LibraryLocation.DeleteEmpty(to);
            if (copy)
            {
                note.Files = CopyLibrary(from, Unfinished(to, id), progress, ct);
                WriteMove(note);
                Fault?.Invoke("move:copied");
                MoveFolder(Unfinished(to, id), to);
            }
            else MoveFolder(from, to);
            Fault?.Invoke("move:moved");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            ForgetMove(note);
            LoadLocked();
            if (e is OperationCanceledException or InvalidOperationException) throw;
            throw new IOException(Trf($"Mod 库没有搬成，还在原来的位置 {from}：{e.Message} 可以关掉正在使用这些文件的程序后再试。"), e).ForPlayer();
        }
        try { LoadLocked(OpenMove.GoOn); }
        // An IOException makes the manager load again. If this window went on with a copy that the settings do not name, the next start would delete what it put there.
        catch (UnauthorizedAccessException e) { throw new IOException(e.Message, e); }
    }

    private void RequireSpace(string from, string to)
    {
        long free;
        try { free = new DriveInfo(Path.GetPathRoot(to)!).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return; }
        var needed = Files(from).Sum(f => f.Length) + (1L << 30);
        if (free < needed)
            throw new InvalidOperationException(Trf($"{Path.GetPathRoot(to)} 的空间不够：需要大约 {needed >> 30} GB，现在剩 {free >> 30} GB。Mod 库没有搬，文件没有动。")).ForPlayer();
    }

    /// <summary>What has to come along: everything but half-unpacked archives and what is being deleted.</summary>
    private static IEnumerable<FileInfo> Files(string root) => new DirectoryInfo(root).EnumerateFileSystemInfos()
        .Where(e => e.Name is not ("staging" or "trash"))
        .SelectMany(e => e is DirectoryInfo folder
            ? SafeFolders.IsLink(folder) ? throw new IOException(Trf($"{folder.FullName} 是一个链接，不是普通文件夹。")) : folder.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false })
            : [(FileInfo)e]);

    private List<CopiedFile?> CopyLibrary(string from, string to, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (Directory.Exists(to)) SafeFolders.DeleteChild(to, Path.GetDirectoryName(to)!);
        var files = Files(from).ToList();
        var total = files.Sum(f => f.Length);
        long done = 0;
        var copied = new List<CopiedFile?>();
        var buffer = new byte[1 << 20];
        foreach (var folder in new DirectoryInfo(from).EnumerateDirectories("*", SearchOption.AllDirectories).Where(d => !IsTemporary(from, d.FullName)))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder.FullName)));
        Directory.CreateDirectory(to);
        foreach (var file in files)
        {
            Fault?.Invoke("move:file");
            var target = Path.Combine(to, Path.GetRelativePath(from, file.FullName));
            byte[] expected;
            FileMark old;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                old = FileMark.Of(input.SafeFileHandle);
                for (int read; (read = input.Read(buffer)) > 0;)
                {
                    ct.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                    progress?.Report(new OperationProgress(Tr("正在把 Mod 库复制到程序旁边…"), done += read, total));
                }
                output.Flush(flushToDisk: true);
                expected = hash.GetHashAndReset();
            }
            // Read back: the old one is deleted in the end.
            long size;
            using (var written = File.OpenRead(target))
            {
                size = written.Length;
                if (!SHA256.HashData(written).AsSpan().SequenceEqual(expected)) throw new IOException(Trf($"{target} 复制后的内容和原来的不一样，目标硬盘可能有问题。"));
            }
            // Whether an installed file is up to date is told by the time of the file here.
            File.SetLastWriteTimeUtc(target, new DateTime(old.Time, DateTimeKind.Utc));
            using var copy = File.OpenHandle(target);
            copied.Add(new CopiedFile { Path = Path.GetRelativePath(from, file.FullName), Size = size, Sha256 = Convert.ToHexStringLower(expected), Old = old, Copy = FileMark.Of(copy) });
        }
        return copied;
    }

    private static bool IsTemporary(string root, string path) => Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)[0] is "staging" or "trash";

    private void WriteMove(LibraryMoveFile move) =>
        AtomicFile.Write(DataFile(MoveName), JsonSerializer.SerializeToUtf8Bytes(move, StoreJsonContext.Readable.LibraryMoveFile), null, Retry);

    private LibraryMoveFile? ReadMove()
    {
        try
        {
            var file = File.Exists(DataFile(MoveName)) ? JsonSerializer.Deserialize(File.ReadAllBytes(DataFile(MoveName)), StoreJsonContext.Readable.LibraryMoveFile) : null;
            return file is { From: { } from, To: { } to } && Path.IsPathFullyQualified(from) && Path.IsPathFullyQualified(to) && MayUse(from) && MayUse(to) && file.LibraryId != Guid.Empty ? file : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    private void ForgetMove(LibraryMoveFile move)
    {
        try
        {
            foreach (var folder in new[] { Unfinished(move.To!, move.LibraryId), OldUnfinished(move.To!, move.LibraryId) }.OfType<string>().Where(Directory.Exists))
            {
                File.Delete(Path.Combine(folder, LibraryLocation.MarkerFileName));
                SafeFolders.DeleteChild(folder, Path.GetDirectoryName(move.To!)!);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { /* wiped before the next copy */ }
        DeleteMoveFile();
    }

    /// <summary>
    /// Before the library is looked for: goes on or back with an interrupted move, and notices when the player moved the
    /// program folder with the library in it.
    /// </summary>
    private void FollowMove(OpenMove openMove, ref AppSettings settings, Guid? recordedId, List<string> warnings, ref bool settingsDirty)
    {
        _moveDone = null;
        if (ReadMove() is { } move)
        {
            if (openMove == OpenMove.Leave) return;
            var last = ReadPointer()?.Path;
            // It is written after the settings. So they named the copy once, and these are older ones that were read because the current ones are lost.
            // The old folder may be cleaned up half by now, and the copy is the library.
            if (openMove == OpenMove.Settle && !move.Back && last is not null && SafeFolders.SamePath(last, move.To!) && settings.LibraryRoot is { } older && SafeFolders.SamePath(older, move.From!))
            {
                settings = settings with { LibraryRoot = LibraryLocation.Full(move.To!) };
                settingsDirty = true;
            }
            var named = settings.LibraryRoot ?? last;
            // Once it is on the way back the marker of the copy may be gone already.
            if (openMove == OpenMove.Settle && (named is null || !SafeFolders.SamePath(named, move.To!))
                && (move.Back ? MayBe(move.To!, move.LibraryId) || !LibraryLocation.ReadMarker(move.To!).Exists : move.Copied && MayBe(move.To!, move.LibraryId) && MayBe(move.From!, move.LibraryId)))
            {
                if (settings.LibraryRoot is null)
                {
                    settings = settings with { LibraryRoot = LibraryLocation.Full(move.From!) };
                    settingsDirty = true;
                }
                GoBack(move, warnings);
                return;
            }
            if (!move.Back && LibraryLocation.ReadMarker(move.To!).Id == move.LibraryId)
            {
                Follow(move.From!, move.To!, move.Copied, warnings);
                settings = settings with { LibraryRoot = LibraryLocation.Full(move.To!), LibraryStaysAt = null };
                settingsDirty = true;
                _moveDone = move;
                // Now, before anything in the new library is tidied up. Whether the new files are still good is looked at when the old ones are deleted.
                _moveCopied = move.Copied ? CopiedBy(move) : [];
                return;
            }
            ForgetMove(move);
        }
        if (BesideProgram is not { } beside) return;

        var pointer = ReadPointer();
        var known = settings.LibraryRoot ?? pointer?.Path;
        var here = LibraryLocation.ReadMarker(beside);
        var id = recordedId ?? pointer?.Id;
        if (known is not null && !SafeFolders.SamePath(known, beside) && here.Id is { } found && found == id && !LibraryLocation.ReadMarker(known).Exists)
        {
            Follow(LibraryLocation.Full(known), beside, !SameDrive(known, beside), warnings);
            settings = settings with { LibraryRoot = beside };
            settingsDirty = true;
            return;
        }
        // Nobody chose this place, so it is not in the settings of older versions.
        if (settings.LibraryRoot is null && !here.Exists && LibraryLocation.Full(_paths.LegacyLibraryRoot(settings.GameRoot)) is var legacy
            && (pointer is null || SafeFolders.SamePath(pointer.Value.Path, legacy)) && MayUse(legacy) && LibraryLocation.ReadMarker(legacy).Exists)
        {
            settings = settings with { LibraryRoot = legacy };
            settingsDirty = true;
        }
    }

    /// <summary>Also when its marker cannot be read just now.</summary>
    private static bool MayBe(string folder, Guid libraryId) => LibraryLocation.ReadMarker(folder) is { Exists: true } marker && (marker.Id is null || marker.Id == libraryId);

    /// <summary>
    /// The copy is complete, but the program ended before the settings named it. The old folder stays the library: another window
    /// may have put originals or mods into it since. What cannot be done now is tried again by the next Load.
    /// </summary>
    private void GoBack(LibraryMoveFile move, List<string> warnings)
    {
        // From here on the copy is never taken for the library, not even while the drive with the old folder is away.
        if (!move.Back)
        {
            move.Back = true;
            WriteMove(move);
        }
        // Away now. The copy may be all that is left.
        if (!MayBe(move.From!, move.LibraryId)) return;
        // The files in the old folder are still the ones that the game shares.
        if (!Follow(move.To!, move.From!, copied: false, warnings)) return;
        Fault?.Invoke("move:back");
        var copy = LibraryLocation.Full(move.To!);
        var kept = new List<string>();
        try
        {
            if (Directory.Exists(copy))
            {
                var marker = LibraryLocation.ReadMarker(copy);
                if (marker is { Exists: true, Id: null }) return;
                // Without the marker it is done already, or this is another folder. Nothing in it is deleted then.
                if (!marker.Exists) kept.AddRange(Directory.EnumerateFiles(copy, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(copy, f)));
                // What the old folder no longer has intact is not deleted here either: this may be the only good copy.
                else if (!DeleteCopied(copy, copy, move.From!, old: false, CopiedBy(move), kept)) return;
                DeleteMarker(copy, "move:copy-marker-gone");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; /* something in it is open */ }
        if (kept.Count > 0) warnings.Add(Trf($"上次搬 Mod 库没有搬完，Mod 库还在原来的位置 {move.From}。没搬完的文件夹 {copy} 里有 {kept.Count} 个文件不是搬过去的、后来改过，或者原来的位置里已经没有了，所以没有删除，例如：{Some(kept)}。"));
        ForgetMove(move);
    }

    private bool Follow(string from, string to, bool copied, List<string> warnings)
    {
        try
        {
            LibraryMoved?.Invoke(from, to, copied);
            return true;
        }
        // Installed files are then recognised by their content and only need another "apply".
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warnings.Add(Trf($"Mod 库换了位置，但安装记录没能一起更新（{e.Message}）。如果有 Mod 显示“待更新”，点一次“应用”就好。")); return false; }
    }

    /// <summary>
    /// Copying takes minutes, and all that time the player can put files into the old folder or change some. Only what is in this list,
    /// and still as it was then, may be deleted. By the path below the library.
    /// </summary>
    private static Dictionary<string, CopiedFile> CopiedBy(LibraryMoveFile move) =>
        (move.Files?.OfType<CopiedFile>() ?? Compare(move.From!, move.To!))
            .Where(f => f.Path is not null && new FileInfo(Path.Combine(move.To!, f.Path)) is { Exists: true } copy && copy.Length == f.Size)
            .DistinctBy(f => f.Path, StringComparer.Ordinal).ToDictionary(f => f.Path!, StringComparer.Ordinal);

    /// <summary>For a move that an older version began: it kept no list.</summary>
    private static List<CopiedFile> Compare(string from, string to)
    {
        var same = new List<CopiedFile>();
        try
        {
            foreach (var file in Files(from))
            {
                var path = Path.GetRelativePath(from, file.FullName);
                try
                {
                    var copy = new FileInfo(Path.Combine(to, path));
                    if (copy.Exists && copy.Length == file.Length && HashOf(file.FullName) is var hash && hash == HashOf(copy.FullName)) same.Add(new CopiedFile { Path = path, Size = file.Length, Sha256 = hash });
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* stays */ }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* what was not looked at stays */ }
        return same;
    }

    private static string HashOf(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>Last of all: until then it is the proof that this is the folder of the move, and not another one that has its path by now.</summary>
    private void DeleteMarker(string root, string step)
    {
        File.Delete(Path.Combine(root, LibraryLocation.MarkerFileName));
        Fault?.Invoke(step);
        if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
    }

    /// <summary>Deletes what the move copied, file by file, and the folders that are empty then. Leaves the marker, see <see cref="DeleteMarker"/>.</summary>
    /// <param name="otherRoot">The library that stays: each file there must still be intact before the counterpart here is deleted.</param>
    /// <param name="old">The folder it was copied from. Otherwise the copy.</param>
    /// <param name="kept">Gets the files that are not from the move, or not as it left them.</param>
    /// <returns>False when something could not be looked at or deleted.</returns>
    private bool DeleteCopied(string root, string folder, string otherRoot, bool old, Dictionary<string, CopiedFile> copied, List<string> kept)
    {
        var all = true;
        var info = new DirectoryInfo(folder);
        foreach (var entry in info.EnumerateFileSystemInfos().ToList())
        {
            var path = Path.GetRelativePath(root, entry.FullName);
            if (path == LibraryLocation.MarkerFileName) continue;
            try
            {
                if (SafeFolders.IsLink(entry)) kept.Add(path);
                else if (entry is DirectoryInfo)
                {
                    if (old && IsTemporary(root, entry.FullName)) SafeFolders.DeleteChild(entry.FullName, folder);
                    else all &= DeleteCopied(root, entry.FullName, otherRoot, old, copied, kept);
                }
                else if (!copied.TryGetValue(path, out var known)
                    // Right before each one, not once for all: what is deleted here may be the only good one, and with a big library this takes a while.
                    || !known.HasGoodCopy(otherRoot, path, old ? known.Copy : known.Old)
                    || !known.DeleteIfSame(entry.FullName, old ? known.Old : known.Copy)) kept.Add(path);
                else Fault?.Invoke("move:deleted");
            }
            // Gone by itself.
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { all = false; }
        }
        // Not recursive: what comes into it now is not lost either.
        if (!info.EnumerateFileSystemInfos().Any()) info.Delete();
        return all;
    }

    private static string Some(List<string> paths) => string.Join(Tr("、"), paths.Take(3));

    /// <summary>The new place is in the settings now; the old folder is not needed any more. Interrupted, it is gone on with by the next Load.</summary>
    private void FinishMove(List<string> warnings)
    {
        if (_moveDone is not { } move) return;
        _moveDone = null;
        Fault?.Invoke("move:saved");
        // Without a copy the folder itself went to the new place.
        if (move.Copied && !SafeFolders.SamePath(move.From!, _libraryRoot) && Directory.Exists(move.From))
        {
            var from = LibraryLocation.Full(move.From!);
            var marker = LibraryLocation.ReadMarker(from);
            var kept = new List<string>();
            var all = false;
            try
            {
                if (marker.Id == move.LibraryId)
                {
                    var deleted = DeleteCopied(from, from, _libraryRoot, old: true, _moveCopied, kept);
                    // Also when something is left: nothing may take the remains for a library.
                    DeleteMarker(from, "move:marker-gone");
                    all = deleted;
                }
                else if (marker.Id is not null) all = true; // another library by now
                // Interrupted at the very end, or another folder: not touched, unless there is nothing in it.
                else if (!marker.Exists && !Directory.EnumerateFileSystemEntries(from).Any())
                {
                    Directory.Delete(from);
                    all = true;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            if (kept.Count > 0) warnings.Add(Trf($"Mod 库已经搬到 {move.To}。旧文件夹 {from} 里还有 {kept.Count} 个文件在新的 Mod 库里没有，或者和那里的不一样，留在原处没有删除，例如：{Some(kept)}。它们是搬的时候新加的，两边有一边改过的，或者是链接。需要的话，请自己复制过去。"));
            if (!all) warnings.Add(Trf($"Mod 库已经搬好，但旧文件夹 {from} 里有些内容没能检查或删除。自己删掉它之前，请先看看里面有没有你放进去的或改过的文件。"));
        }
        _moveCopied = [];
        DeleteMoveFile();
    }

    private void DeleteMoveFile()
    {
        File.Delete(DataFile(MoveName));
        TryDeleteFile(AtomicFile.BackupPath(DataFile(MoveName)));
    }
}
