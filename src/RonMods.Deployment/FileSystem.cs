using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Deployment;

internal sealed record FileStat(long Size, long MtimeTicks, bool IsDirectory, bool IsLink);

/// <summary>Thrown by <see cref="IFileSystem.Rename"/> when the two paths are on different volumes.</summary>
internal sealed class CrossVolumeException() : IOException("The paths are on different volumes.");

/// <summary>Reading a file is refused. Message is Chinese and shown as is.</summary>
internal sealed class UnreadableFileException(string path, Exception? inner = null) : IOException(Trf($"读不了 {path}，可能没有读取权限，也可能被杀毒软件拦住了"), inner)
{
    /// <summary>That another program holds the file is none: closing that program puts it right.</summary>
    public static bool IsReason(Exception error) => error is UnauthorizedAccessException || (error is IOException && (error.HResult & 0xFFFF) is 225 or 226);
}

/// <summary>
/// Every disk access of the engine goes through here, so tests can fail or "crash" at any call and simulate
/// Windows-only errors (sharing violation, access denied, disk full) on other systems.
/// </summary>
internal interface IFileSystem
{
    /// <summary>Null when nothing is at the path. Does not follow a link at the last segment.</summary>
    FileStat? Stat(string path);
    /// <summary>True when both paths are the same file on disk (hard links of each other).</summary>
    bool SameFile(string a, string b);
    /// <summary>The same, but throws when one of them cannot be opened now: then nobody knows, and "no" would be a guess.</summary>
    bool IsSameFile(string a, string b);
    /// <summary>Paths need not exist; the nearest existing parent is used.</summary>
    bool SameVolume(string a, string b);
    /// <summary>False when the drive or network share of this path is not connected now.</summary>
    bool VolumeIsThere(string path);
    long FreeSpace(string directory);
    IReadOnlyList<string> ListFiles(string directory);
    /// <summary>Files and folders directly inside. Does not look into sub folders.</summary>
    IReadOnlyList<string> ListChildren(string directory);
    bool IsDirectoryEmpty(string directory);
    string Hash(string path, CancellationToken ct);
    /// <summary>Null only when there is no such file. Throws when it cannot be read or looked at.</summary>
    byte[]? ReadAll(string path);
    /// <summary>
    /// The file cannot be opened for writing: on Windows a running program was loaded from it, or it is not allowed. False only
    /// when that is ruled out.
    /// </summary>
    bool MayBeInUse(string path);
    /// <summary>
    /// False when reading it is not allowed or a virus scanner keeps it from being read. Not when another program holds it, which closing
    /// that program ends.
    /// </summary>
    /// <param name="patient">Scanners refuse a new file for a moment; false = do not wait for that.</param>
    bool CanRead(string path, bool patient);

    void CreateDirectory(string path);
    void RemoveDirectory(string path);
    /// <summary>Never replaces an existing file. Never copies: throws <see cref="CrossVolumeException"/> instead.</summary>
    void Rename(string from, string to);
    /// <summary>Same folder only. Puts the file in the place of an existing one in one step: the target never disappears.</summary>
    void RenameOver(string from, string to);
    void Delete(string path);
    /// <summary>Only when it is still exactly this file. Nobody can write to it between the look and the end of it.</summary>
    /// <returns>False when it is not, and then it is still there.</returns>
    bool DeleteUnchanged(string path, long size, long mtimeTicks, long? change);
    void HardLink(string existing, string newPath);
    /// <summary>Writes a new file (fails when it exists), flushes it to disk, gives it the source's time. Returns the SHA-256.</summary>
    /// <param name="progress">Called with the number of bytes written since the last call.</param>
    string Copy(string from, string to, CancellationToken ct, Action<long>? progress = null);
    void WriteAtomic(string path, byte[] data);
    /// <summary>Writes a new file (fails when it exists) and flushes it to disk. Interrupted, it leaves a part of the file.</summary>
    void Write(string path, byte[] data);
    void Append(string path, string line, bool durable);
}

internal sealed class RealFileSystem : IFileSystem
{
    /// <summary>
    /// Flush every written file to the physical disk, so that a power failure right after a commit cannot leave a
    /// file with the right size and no content. On only where the product runs: on macOS (development) each flush is
    /// a full drive flush and takes tens of milliseconds.
    /// </summary>
    public bool Durable { get; init; } = OperatingSystem.IsWindows();

    /// <summary>
    /// Antivirus, the search indexer and Explorer's preview hold files for a moment on Windows; such a lock is gone
    /// before the user could do anything about it.
    /// </summary>
    public bool RetryLocks { get; init; } = OperatingSystem.IsWindows();
    public Action<int> Sleep { get; init; } = Thread.Sleep;

    private void Retrying(Action action) => LockRetry.Run(action, RetryLocks, Sleep);

    /// <summary>For opening files: a program that was just closed or killed holds them a moment longer, and scanners look into new ones.</summary>
    private T Retrying<T>(Func<T> open)
    {
        T result = default!;
        LockRetry.Run(() => result = open(), RetryLocks, Sleep);
        return result;
    }

    public FileStat? Stat(string path)
    {
        var info = new FileInfo(path);
        var attributes = info.Attributes;
        if ((int)attributes == -1) return null;
        var isDirectory = attributes.HasFlag(FileAttributes.Directory);
        return new FileStat(isDirectory ? 0 : info.Length, info.LastWriteTimeUtc.Ticks, isDirectory, attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    public bool SameFile(string a, string b)
    {
        try
        {
            return Native.FileId(a) is { } x && Native.FileId(b) is { } y && x == y;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    public bool IsSameFile(string a, string b)
    {
        Native.Id Id(string path) => Retrying(() => Native.FileId(path)) ?? throw new IOException($"Cannot be identified: {path}");
        return Id(a) == Id(b);
    }

    public bool SameVolume(string a, string b)
    {
        if (OperatingSystem.IsWindows())
            return string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
        try
        {
            return Native.FileId(ExistingParent(a)) is { } x && Native.FileId(ExistingParent(b)) is { } y && x.Volume == y.Volume;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    public bool VolumeIsThere(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return Directory.Exists(Path.GetPathRoot(full));
        // Drives on macOS are folders below /Volumes that disappear with the drive.
        var parts = full.Split('/');
        return parts is not ["", "Volumes", _, ..] || Directory.Exists($"/Volumes/{parts[2]}");
    }

    public long FreeSpace(string directory)
    {
        try
        {
            var full = Path.GetFullPath(directory);
            return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(full)! : ExistingParent(full)).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return long.MaxValue; // unknown: do not block, a full disk still rolls back cleanly
        }
    }

    public IReadOnlyList<string> ListFiles(string directory) =>
        Directory.Exists(directory) ? Directory.GetFiles(directory, "*", SearchOption.AllDirectories) : [];

    public IReadOnlyList<string> ListChildren(string directory) =>
        Directory.Exists(directory) ? Directory.GetFileSystemEntries(directory) : [];

    public bool IsDirectoryEmpty(string directory) => !Directory.EnumerateFileSystemEntries(directory).Any();

    public string Hash(string path, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input = Retrying(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan));
        Pump(input, null, sha, ct);
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    public byte[]? ReadAll(string path)
    {
        try
        {
            return Retrying(() => File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException || (e is UnauthorizedAccessException && Directory.Exists(path)))
        {
            // File.Exists would say "no" to a file or folder we have no access to as well.
            return null;
        }
    }

    public bool CanRead(string path, bool patient)
    {
        void Open() { using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0); }
        try
        {
            if (patient) Retrying(Open);
            else Open();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return !UnreadableFileException.IsReason(e);
        }
    }

    public bool MayBeInUse(string path)
    {
        try
        {
            // Windows refuses to write to the file of a loaded dll, whatever is shared. Scanners only read.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 0);
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public void RemoveDirectory(string path) => Directory.Delete(path, recursive: false);

    public void Rename(string from, string to) => Retrying(() => RenameOnce(from, to));

    public void RenameOver(string from, string to) => Retrying(() => File.Move(from, to, overwrite: true));

    private void RenameOnce(string from, string to)
    {
        if (OperatingSystem.IsWindows())
        {
            var before = Durable ? SmallFile(from) : null;
            // No MOVEFILE_COPY_ALLOWED: a move across volumes must fail so the caller can do a verified copy.
            if (!Native.MoveFileExW(Native.Long(from), Native.Long(to), Durable ? Native.MoveFileWriteThrough : 0))
                throw Native.FromWin32(Marshal.GetLastPInvokeError(), to);
            if (before is { } file) KeepTime(to, file.Stat, file.Content);
            return;
        }
        if (Stat(to) is not null) throw new IOException($"The file exists: {to}", unchecked((int)0x80070050));
        if (Native.rename(from, to) != 0) throw Native.FromErrno(Marshal.GetLastPInvokeError(), to);
    }

    /// <summary>
    /// Some computers (seen with Windows 11 26H2 and Acronis) give a file a new time when it is renamed. It was so for files of up
    /// to 4096 bytes with a second name, renamed with "write through". The time tells whether somebody changed the file.
    /// </summary>
    private const int SmallFileSize = 4096;

    private (FileStat Stat, byte[] Content)? SmallFile(string path)
    {
        if (Stat(path) is not { IsDirectory: false, IsLink: false, Size: > 0 and <= SmallFileSize } stat) return null;
        try { return (stat, File.ReadAllBytes(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Only while the content is the same: a real change keeps its new time and is noticed. Without success the new time stays, which is the safe side.</summary>
    internal void KeepTime(string path, FileStat before, byte[] content)
    {
        try
        {
            if (Stat(path) is { IsDirectory: false } now && now.MtimeTicks != before.MtimeTicks && now.Size == before.Size && File.ReadAllBytes(path).AsSpan().SequenceEqual(content))
                File.SetLastWriteTimeUtc(path, new DateTime(before.MtimeTicks, DateTimeKind.Utc));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Delete(string path) => Retrying(() => DeleteOnce(path));

    public bool DeleteUnchanged(string path, long size, long mtimeTicks, long? change) => Retrying(() =>
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (RandomAccess.GetLength(file) != size || File.GetLastWriteTimeUtc(file).Ticks != mtimeTicks || (change is not null && ChangeTime.Of(path) != change)) return false;
        DeleteOnce(path);
        return true;
    });

    private static void DeleteOnce(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new FileInfo(path);
            if (info.Exists && info.IsReadOnly) info.IsReadOnly = false; // Windows refuses to delete read-only files
        }
        File.Delete(path);
    }

    public void HardLink(string existing, string newPath)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!Native.CreateHardLinkW(Native.Long(newPath), Native.Long(existing), IntPtr.Zero))
                throw Native.FromWin32(Marshal.GetLastPInvokeError(), newPath);
        }
        else if (Native.link(existing, newPath) != 0)
        {
            throw Native.FromErrno(Marshal.GetLastPInvokeError(), newPath);
        }
    }

    public string Copy(string from, string to, CancellationToken ct, Action<long>? progress = null)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        DateTime time;
        using (var input = Retrying(() => new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan)))
        {
            time = File.GetLastWriteTimeUtc(from);
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 0,
                PreallocationSize = input.Length, // a full disk fails here, before gigabytes are written
            };
            using var output = new FileStream(to, options);
            Pump(input, output, sha, ct, progress);
            output.Flush(Durable);
        }
        Retrying(() => File.SetLastWriteTimeUtc(to, time));
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    public void WriteAtomic(string path, byte[] data)
    {
        var temp = path + ".tmp";
        using (var output = Retrying(() => new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None)))
        {
            output.Write(data);
            output.Flush(Durable);
        }
        Retrying(() => File.Move(temp, path, overwrite: true));
    }

    public void Write(string path, byte[] data)
    {
        using var output = Retrying(() => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None));
        output.Write(data);
        output.Flush(Durable);
    }

    public void Append(string path, string line, bool durable)
    {
        using var output = Retrying(() => new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read));
        output.Write(System.Text.Encoding.ASCII.GetBytes(line + "\n"));
        output.Flush(durable && Durable);
    }

    private static void Pump(Stream input, Stream? output, IncrementalHash sha, CancellationToken ct, Action<long>? progress = null)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, read);
                output?.Write(buffer, 0, read);
                progress?.Invoke(read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string ExistingParent(string path)
    {
        var current = Path.GetFullPath(path);
        while (!Directory.Exists(current) && !File.Exists(current))
        {
            var parent = Path.GetDirectoryName(current);
            if (parent is null) break;
            current = parent;
        }
        return current;
    }
}

internal static class LockRetry
{
    /// <summary>Two seconds in all.</summary>
    public static readonly int[] DelaysMs = [50, 100, 150, 250, 350, 500, 600];

    public static void Run(Action action, bool enabled, Action<int> sleep)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception e) when (enabled && attempt < DelaysMs.Length && IsShortLock(e))
            {
                sleep(DelaysMs[attempt]);
            }
        }
    }

    /// <summary>ERROR_ACCESS_DENIED, ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION.</summary>
    private static bool IsShortLock(Exception e) =>
        e is UnauthorizedAccessException ||
        (e is IOException io and not CrossVolumeException && (uint)io.HResult >> 16 == 0x8007 && (io.HResult & 0xFFFF) is 5 or 32 or 33);
}

internal static class Native
{
    public const int MoveFileWriteThrough = 0x8;

    public readonly record struct Id(ulong Volume, ulong File);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CreateHardLinkW(string newFile, string existingFile, IntPtr securityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool MoveFileExW(string from, string to, int flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out ByHandleFileInformation information);

    /// <summary>BY_HANDLE_FILE_INFORMATION: 52 bytes. The three FILETIMEs are pairs of 32-bit values, so nothing is padded.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct ByHandleFileInformation
    {
        public uint Attributes;
        public uint CreationLow, CreationHigh, LastAccessLow, LastAccessHigh, LastWriteLow, LastWriteHigh;
        public uint VolumeSerialNumber, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("libc", SetLastError = true)]
    public static extern int link(string existing, string newPath);

    [DllImport("libc", SetLastError = true)]
    public static extern int rename(string from, string to);

    [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
    private static extern int stat(string path, byte[] buffer);

    // Intel macOS keeps the old 32-bit inode layout under the plain name.
    [DllImport("libc", EntryPoint = "stat$INODE64", SetLastError = true)]
    private static extern int stat_inode64(string path, byte[] buffer);

    /// <summary>Null when the file cannot be opened or read.</summary>
    public static Id? FileId(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(handle, out var info)
                ? new Id(info.VolumeSerialNumber, ((ulong)info.IndexHigh << 32) | info.IndexLow)
                : null;
        }
        var buffer = new byte[512];
        var intelMac = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
        if ((intelMac ? stat_inode64(path, buffer) : stat(path, buffer)) != 0) return null;
        // struct stat: macOS has a 32-bit st_dev, Linux a 64-bit one; st_ino is at offset 8 on both.
        var volume = OperatingSystem.IsMacOS() ? BitConverter.ToUInt32(buffer, 0) : BitConverter.ToUInt64(buffer, 0);
        return new Id(volume, BitConverter.ToUInt64(buffer, 8));
    }

    public static string Long(string path) =>
        path.Length < 248 || path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;

    public static Exception FromWin32(int error, string path) => error switch
    {
        17 => new CrossVolumeException(),
        2 => new FileNotFoundException(null, path),
        3 => new DirectoryNotFoundException(path),
        5 => new UnauthorizedAccessException(path),
        206 => new PathTooLongException(path),
        _ => new IOException(new Win32Exception(error).Message, unchecked((int)0x80070000 | error)),
    };

    public static Exception FromErrno(int errno, string path) => errno switch
    {
        18 => new CrossVolumeException(),
        2 => new FileNotFoundException(null, path),
        1 or 13 => new UnauthorizedAccessException(path),
        28 or 69 or 122 => new IOException("No space left on device.", unchecked((int)0x80070070)),
        36 or 63 => new PathTooLongException(path),
        17 => new IOException($"The file exists: {path}", unchecked((int)0x80070050)),
        _ => new IOException($"errno {errno}: {path}"),
    };
}
