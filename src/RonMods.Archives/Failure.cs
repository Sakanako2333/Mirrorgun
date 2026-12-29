using SharpCompress.Common;

namespace RonMods.Archives;

internal enum FailureKind
{
    Other,
    Damaged,
    /// <summary>One file in the archive; the others may be fine.</summary>
    DamagedEntry,
    NoSpace,
}

/// <summary>
/// A failure the user can understand. The sentence about what happened to the files is added at the very
/// end, because only the caller knows whether anything had been written and whether it could be removed.
/// </summary>
internal sealed class Failure(string what, string advice, Exception? inner = null) : Exception(what, inner)
{
    public string What { get; } = what;
    public string Advice { get; } = advice;

    public FailureKind Kind { get; init; }

    /// <summary>The message is complete as it is (it already says what happened to the files).</summary>
    public bool Complete { get; init; }


    public static Failure NotFound(string path) =>
        new(Trf($"找不到“{path}”，它可能已被移动或删除。"), Tr("请确认文件还在，然后重试。"));

    public static Failure Password(string name, Exception? inner = null) =>
        new(Trf($"“{name}”设置了密码，无法读取。"), Tr("请先用 7-Zip 之类的工具输入密码解压，再把解压出的文件夹拖进来。"), inner);

    public static Failure Damaged(string name, Exception? inner = null) =>
        new(Trf($"“{name}”已损坏，或者用了本程序不支持的压缩方式。"), Tr("可以重新下载。如果别的解压工具能正常打开它，可以先用 7-Zip 之类的工具解压，再把解压出的文件夹拖进来。"), inner) { Kind = FailureKind.Damaged };

    public static Failure DamagedEntry(string name, string entry, string detail) =>
        new(Trf($"“{name}”里的“{entry}”{detail}，压缩包已损坏或者是被故意做坏的。"), Tr("请重新下载，不要使用这个文件。")) { Kind = FailureKind.DamagedEntry };

    public static Failure NotAnArchive(string name, Exception? inner = null) =>
        new(Trf($"“{name}”不是 zip、7z 或 rar 压缩包，可能是下载不完整，或者保存下来的其实是网页。"), Tr("请重新下载。"), inner);

    public static Failure MissingVolumes(string name, string? missing = null, Exception? inner = null) =>
        new(missing is null ? Trf($"“{name}”是分卷压缩包，但分卷不齐，或者其中有损坏的。") : Trf($"“{name}”是分卷压缩包，缺少“{missing}”。"),
            Tr("请把所有分卷下载完并放在同一个文件夹里，然后重试。"), inner);

    public static Failure SplitZip(string name) =>
        new(Trf($"“{name}”是分卷的 zip 压缩包，本程序不能直接读取。"), Tr("请用 7-Zip 之类的工具解压，再把解压出的文件夹拖进来。"));

    public static Failure TooManyEntries(string name, int limit) =>
        new(Trf($"“{name}”里的文件超过 {limit} 个，不像是正常的 Mod。"), Tr("如果确实需要，可以先用 7-Zip 之类的工具解压，再把解压出的文件夹拖进来。"));

    public static Failure DiskFull(string folder, long needed, long? free, Exception? inner = null) =>
        new(free is null
                ? Trf($"磁盘空间不足，无法写入“{folder}”。")
                : Trf($"磁盘空间不足：需要 {Size(needed)}，“{folder}”所在的磁盘只剩 {Size(free.Value)}。"),
            Tr("请清理出足够的空间后重试。"), inner) { Kind = FailureKind.NoSpace };

    public static Failure InUse(string path, Exception? inner = null) =>
        new(Trf($"“{path}”正被其他程序占用，可能还没有下载完，或者正被别的程序打开。"), Tr("请等下载完成、关闭占用它的程序后重试。"), inner);

    public static Failure PathTooLong(string path, Exception? inner = null) =>
        new(Trf($"路径太长，Windows 无法创建“{path}”。"), Tr("请把 Mod 库放到更短的路径下（例如 D:\\RonMods），或者先解压并把里面的文件夹名改短，再拖进来。"), inner);

    public static Failure AccessDenied(string path, Exception? inner = null) =>
        new(Trf($"没有权限访问“{path}”。"), Tr("请检查这个位置是否只读，或者是否被安全软件拦截，然后重试。"), inner);

    public static Failure ReadFailed(string path, Exception inner) =>
        new(Trf($"读取“{path}”时出错：{inner.Message}"), Tr("请检查磁盘或网络位置是否正常，然后重试。"), inner);

    public static Failure WriteFailed(string path, Exception inner) =>
        new(Trf($"写入“{path}”时出错：{inner.Message}"), Tr("请检查磁盘是否正常，然后重试。"), inner);

    public static Failure SourceChanged(string name, string entry) =>
        new(Trf($"在“{name}”里找不到要解压的“{entry}”，它可能在导入过程中被改动了。"), Tr("请重新导入。"));

    public static Failure DestinationNotEmpty(string folder) =>
        new(Trf($"目标文件夹“{folder}”里已经有文件，为了不覆盖它们，没有写入任何内容，原有文件没有改动。请换一个空文件夹后重试。"), string.Empty) { Complete = true };

    /// <summary>Anything thrown while SharpCompress reads an archive. It reports bad input with many exception types.</summary>
    public static Exception FromArchive(Exception ex, string name, string path)
    {
        switch (ex)
        {
            case Failure or OperationCanceledException:
                return ex;
            case CryptographicException:
                return Password(name, ex);
            case IncompleteArchiveException or MultiVolumeExtractionException or MultipartStreamRequiredException:
                return MissingVolumes(name, null, ex);
            case UnauthorizedAccessException:
                return AccessDenied(path, ex);
            case IOException io when IsSharingViolation(io):
                return InUse(path, ex);
        }
        var message = ex.Message;
        if (message.Contains("password", StringComparison.OrdinalIgnoreCase)) return Password(name, ex);
        if (message.Contains("Multi-part", StringComparison.OrdinalIgnoreCase) || message.Contains("new volume", StringComparison.OrdinalIgnoreCase))
            return MissingVolumes(name, null, ex);
        return Damaged(name, ex);
    }

    public static Failure FromRead(Exception ex, string path) => ex switch
    {
        FileNotFoundException or DirectoryNotFoundException => NotFound(path),
        UnauthorizedAccessException or System.Security.SecurityException => AccessDenied(path, ex),
        PathTooLongException => PathTooLong(path, ex),
        IOException io when IsSharingViolation(io) => InUse(path, ex),
        _ => ReadFailed(path, ex),
    };

    public static Failure FromWrite(Exception ex, string path, long needed) => ex switch
    {
        PathTooLongException => PathTooLong(path, ex),
        // On Windows a path over the limit can also surface as "directory not found".
        DirectoryNotFoundException when path.Length >= 248 => PathTooLong(path, ex),
        UnauthorizedAccessException or System.Security.SecurityException => AccessDenied(path, ex),
        IOException io when IsDiskFull(io) => DiskFull(Path.GetDirectoryName(path) ?? path, needed, null, ex),
        IOException io when IsSharingViolation(io) => InUse(path, ex),
        _ => WriteFailed(path, ex),
    };

    private static bool IsSharingViolation(IOException ex) =>
        OperatingSystem.IsWindows() && (ex.HResult & 0xFFFF) is 32 or 33;

    private static bool IsDiskFull(IOException ex) => OperatingSystem.IsWindows()
        ? (ex.HResult & 0xFFFF) is 0x70 or 0x27
        : ex.HResult == 28; // ENOSPC on Linux and macOS

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.#} KB",
        _ => Trf($"{bytes} 字节"),
    };
}
