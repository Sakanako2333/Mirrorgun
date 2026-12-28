namespace RonMods.Contracts;

/// <summary>What a Nexus address points to.</summary>
public sealed record NexusLink(int ModId, long? FileId);

public sealed record NexusMod(int ModId, string Name, string? Version, string? Author, string? Summary, DateTimeOffset UpdatedAt, bool Available);

public enum NexusFileCategory { Main, Update, Optional, Miscellaneous, Old, Archived, Removed, Unknown }

/// <param name="GroupId">Usually versions of one file, but some authors put different parts into one group.</param>
public sealed record NexusFile(long FileId, int ModId, string Name, string? Version, NexusFileCategory Category, DateTimeOffset UploadedAt, long Size, long? GroupId, string? FileName);

public enum UpdateStatus
{
    /// <summary>Not linked to a Nexus page.</summary>
    NotLinked,
    UpToDate,
    UpdateAvailable,
    /// <summary>The page has newer files, but we cannot tell which one replaces ours. The user should look.</summary>
    MaybeNewer,
    /// <summary>The page was hidden or deleted.</summary>
    PageGone,
}

/// <param name="Current">Null with <see cref="UpdateStatus.UpToDate"/>: the installed file was not recognised, there is only nothing newer. Do not call that up to date.</param>
/// <param name="Candidate">Set for <see cref="UpdateStatus.UpdateAvailable"/>.</param>
public sealed record UpdateInfo(Guid ModId, UpdateStatus Status, NexusFile? Current, NexusFile? Candidate, DateTimeOffset CheckedAt);

/// <summary>
/// Reads public Nexus data. There is no account, no API key and no downloading: the user downloads in the browser
/// and drops the file into the manager.
/// </summary>
public interface INexusClient
{
    /// <summary>
    /// Accepts https://www.nexusmods.com/readyornot/mods/123(?tab=files&amp;file_id=456) and /games/readyornot/mods/123.
    /// Null for anything else, including other games.
    /// </summary>
    NexusLink? ParseLink(string text);

    Task<NexusMod?> GetModAsync(int modId, CancellationToken ct);
    Task<IReadOnlyList<NexusFile>> GetFilesAsync(int modId, CancellationToken ct);

    /// <summary>Checks all linked mods with as few requests as possible.</summary>
    Task<IReadOnlyList<UpdateInfo>> CheckUpdatesAsync(IReadOnlyList<ModPackage> mods, CancellationToken ct);

    /// <summary>What earlier checks found, also before a restart. Reads only the saved answers, never the network.</summary>
    IReadOnlyList<UpdateInfo> GetKnownUpdates(IReadOnlyList<ModPackage> mods) => [];

    /// <summary>Files tab of the mod, on the given file when known. Opened in the browser for the download.</summary>
    Uri GetFilePage(int modId, long? fileId);
}

public enum NexusError
{
    Offline, NotFound, RateLimited, Server,
    /// <summary>The rest only happens with downloads.</summary>
    LoginNeeded, WrongAccount, LinkExpired, PremiumOnly, NotSaved,
}

/// <summary>Message is Chinese and can be shown as it is.</summary>
public sealed class NexusException(NexusError error, string message, Exception? inner = null) : Exception(message, inner)
{
    public NexusError Error { get; } = error;
}

/// <summary>Answer to a pasted address.</summary>
/// <param name="InLibrary">The mod with this Nexus id that is already in the library.</param>
/// <param name="FilePage">Where the user downloads it by hand.</param>
public sealed record NexusLookup(NexusLink Link, NexusMod Mod, ModPackage? InLibrary, Uri FilePage);
