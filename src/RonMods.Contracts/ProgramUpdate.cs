namespace RonMods.Contracts;

/// <param name="Notes">What is new, in the language of the program; may be empty.</param>
public sealed record ProgramRelease(string Version, string Notes);

/// <summary>
/// New versions of this program itself. Only what carries the author's signature is ever started. Nothing here touches
/// mods, the library or the game.
/// </summary>
public interface IProgramUpdates
{
    string CurrentVersion { get; }

    /// <summary>Newer than this version, as far as is known. Nothing of it was downloaded; that takes the player's click.</summary>
    ProgramRelease? Available => null;

    /// <summary>Downloaded and checked. Installed only with <see cref="InstallAfterExit"/>, never by itself.</summary>
    ProgramRelease? Ready { get; }

    /// <summary>Set for the first start of a new version.</summary>
    ProgramRelease? JustInstalled { get; }

    /// <summary>The version that did not start and was taken back; null when there is none to tell about.</summary>
    string? TakenBack { get; }

    /// <summary>Why the program cannot replace itself (folder not writable); null when it can.</summary>
    string? CannotReplace { get; }

    /// <summary>At most once a day, whatever the answer was.</summary>
    bool IsCheckDue { get; }

    /// <summary>
    /// Looks for a newer version and sets <see cref="Available"/>. Downloads nothing but its description. Null when this one is
    /// the newest. Also returns a version that did not start here once, which <see cref="Available"/> leaves out: the player asked.
    /// </summary>
    /// <exception cref="ManagerException">Offline, or what came is not right. Nothing was changed.</exception>
    Task<ProgramRelease?> CheckAsync(CancellationToken ct);

    /// <summary>Downloads the version found by <see cref="CheckAsync"/>; it is <see cref="Ready"/> then.</summary>
    /// <exception cref="ManagerException">Offline, or what came is not right. Nothing was changed.</exception>
    Task<ProgramRelease> DownloadAsync(IProgress<OperationProgress>? progress, CancellationToken ct);

    /// <summary>A package of this program, as published. Looks into the zip.</summary>
    bool IsPackage(string path);

    /// <summary>The same as <see cref="DownloadAsync"/> with a package the player has, for those who cannot reach GitHub.</summary>
    /// <returns>Null when it is not newer than this version.</returns>
    Task<ProgramRelease?> TakePackageAsync(string path, CancellationToken ct);

    /// <summary>The program that is about to close starts the new version.</summary>
    bool InstallAfterExit { get; set; }
}
