using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RonMods.Contracts;
namespace RonMods.Library;

/// <summary>What a file looked like when this instance last read or wrote it; used to notice a second app instance.</summary>
internal readonly record struct FileStamp(bool Exists, long Length, DateTime WriteUtc)
{
    public static FileStamp Of(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? new FileStamp(true, info.Length, info.LastWriteTimeUtc) : default;
    }
}

internal static class AtomicFile
{
    public static string BackupPath(string path) => path + ".bak";

    /// <summary>
    /// Writes to a temp file, flushes it to disk, then swaps it in. The file that was current becomes the .bak.
    /// A crash leaves either the old or the new file, plus at most a stray .tmp that the next write overwrites.
    /// </summary>
    public static void Write(string path, byte[] content, Action<string>? fault, DiskRetry retry)
    {
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }
        fault?.Invoke("write:temp-written:" + Path.GetFileName(path));
        retry.File(() =>
        {
            fault?.Invoke("io:swap:" + Path.GetFileName(path));
            if (File.Exists(path)) File.Replace(temp, path, BackupPath(path));
            else File.Move(temp, path);
        });
    }

    /// <summary>Renames a damaged file so it is kept for inspection and no longer in the way. Returns the new path.</summary>
    public static string SetAside(string path, DiskRetry retry)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var target = $"{path}.damaged-{stamp}";
        for (var n = 2; File.Exists(target); n++) target = $"{path}.damaged-{stamp}-{n}";
        retry.File(() => File.Move(path, target));
        return target;
    }
}

/// <summary>When anything about a file last changed: content, times or attributes. Unlike the other times no ordinary program sets it.</summary>
internal static class ChangeTime
{
    /// <summary>Null when the drive has none (FAT, exFAT), and off Windows.</summary>
    public static long? Of(SafeFileHandle file) =>
        OperatingSystem.IsWindows() && GetFileInformationByHandleEx(file, 0, out var info, Marshal.SizeOf<FileBasicInfo>()) && info.Change > 0 ? info.Change : null;

    /// <summary>FILE_BASIC_INFO: 40 bytes with the padding at the end.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfo
    {
        public long Creation, LastAccess, LastWrite, Change;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out FileBasicInfo info, int size);
}

internal static class SafeFolders
{
    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), PathComparison);

    /// <summary>True for symbolic links and, on Windows, junctions and other reparse points.</summary>
    public static bool IsLink(FileSystemInfo info) =>
        (info.Attributes != (FileAttributes)(-1) && info.Attributes.HasFlag(FileAttributes.ReparsePoint)) || info.LinkTarget is not null;

    public static bool IsLink(string path) => IsLink(new DirectoryInfo(path));

    public static bool IsDirectChild(string path, string root)
    {
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        return parent is not null && SamePath(parent, root);
    }

    /// <summary>
    /// The only place that deletes folders recursively. Refuses anything that is not a real folder directly inside
    /// <paramref name="root"/>: deleting through a link would remove files that are not ours.
    /// </summary>
    public static void DeleteChild(string path, string root)
    {
        if (!IsDirectChild(path, root)) throw new InvalidOperationException(Trf($"拒绝删除：{path} 不在 {root} 里面。没有删除任何文件。")).ForPlayer();
        var info = new DirectoryInfo(path);
        if (!info.Exists) return;
        if (IsLink(info)) throw new InvalidOperationException(Trf($"拒绝删除：{path} 是一个链接，不是普通文件夹。没有删除任何文件。")).ForPlayer();
        if (OperatingSystem.IsWindows()) ClearReadOnly(info);
        info.Delete(recursive: true);
    }

    // Windows refuses to delete read-only files, and files extracted from some archives are read-only.
    private static void ClearReadOnly(DirectoryInfo folder)
    {
        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            if (IsLink(entry)) continue;
            if (entry is DirectoryInfo sub) ClearReadOnly(sub);
            else if (entry.Attributes.HasFlag(FileAttributes.ReadOnly)) entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }
}
