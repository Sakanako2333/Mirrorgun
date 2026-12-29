namespace RonMods.Contracts;

/// <summary>Reads .zip/.7z/.rar, a folder, or loose files. Never writes outside the destination it is given.</summary>
public interface IArchiveService
{
    /// <summary>True for a folder, a supported archive, or a file that can be imported by itself (.pak, .bank, ...).</summary>
    bool CanOpen(string path);

    /// <summary>Several loose files dropped together become one listing.</summary>
    Task<PackageListing> ListAsync(IReadOnlyList<string> paths, CancellationToken ct);

    /// <summary>
    /// Extracts only <paramref name="entries"/> (paths from the listing) below <paramref name="destination"/>,
    /// keeping their relative paths. The destination must not exist or be empty. On failure or cancellation the
    /// partly written destination is removed.
    /// </summary>
    Task ExtractAsync(IReadOnlyList<string> paths, IReadOnlySet<string> entries, string destination, IProgress<OperationProgress>? progress, CancellationToken ct);
}

/// <summary>User-presentable archive failure (damaged, password protected, unsupported, disk full). Message is Chinese.</summary>
public sealed class ArchiveException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Nothing is wrong with the archive: the drive is full.</summary>
    public bool NoSpace { get; init; }

    /// <summary>The content is damaged, and maybe only that of some files. False when all of it is out of reach: a password, a missing volume, a file that is in use.</summary>
    public bool IsDamaged { get; init; }
}

/// <param name="Total">0 when unknown.</param>
public sealed record OperationProgress(string Message, long Done, long Total);
