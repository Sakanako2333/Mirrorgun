namespace RonMods.Contracts;

/// <summary>What the button "Mod Manager Download" on a Nexus page hands over: nxm://readyornot/mods/1/files/2?key=…&amp;expires=…&amp;user_id=….</summary>
/// <param name="Key">Lets members without Premium download this one file for a short time. Null together with <paramref name="Expires"/>.</param>
/// <param name="Expires">Unix time in seconds.</param>
/// <param name="UserId">The account that is logged in on the web page.</param>
public sealed record NxmLink(int ModId, long FileId, string? Key, long? Expires, long? UserId)
{
    /// <summary>Without the key and the account, because this text ends up in the log.</summary>
    public override string ToString() => FormattableString.Invariant($"Nexus {ModId}/{FileId}");
}

/// <summary>Proves to Nexus who asks.</summary>
/// <param name="Secret">An OAuth access token, or the personal key of a developer.</param>
/// <param name="IsPersonalKey">Nexus allows these for testing only, never in a published program.</param>
/// <param name="UserId">Null when not known.</param>
public sealed record NexusLogin(string Secret, bool IsPersonalKey, long? UserId)
{
    public override string ToString() => IsPersonalKey ? "personal key" : "token";
}

public interface INexusLogins
{
    /// <summary>A login that is valid now. Null when the player is not logged in.</summary>
    Task<NexusLogin?> GetAsync(CancellationToken ct);
}

public interface INexusDownloads
{
    /// <summary>Null for everything that is not one file of a Ready or Not mod: other games, collections, damaged links.</summary>
    NxmLink? ParseLink(string? text);

    /// <summary>
    /// Downloads the file into a folder of its own below <paramref name="folder"/> and returns its path. It has the name it
    /// has on Nexus, which tells the import what it is. Nothing is left behind when it fails or is cancelled.
    /// </summary>
    /// <exception cref="NexusException">The message says what the player can do.</exception>
    Task<string> FetchAsync(NxmLink link, string folder, IProgress<OperationProgress>? progress, CancellationToken ct);
}

/// <summary>
/// The program that opens the links of "Mod Manager Download". Windows knows only one for all games, so links of other games
/// are passed on to the program that had them before.
/// </summary>
public interface INexusLinks
{
    bool IsOn { get; }

    /// <exception cref="ManagerException">Windows did not accept it.</exception>
    void TurnOn();

    /// <summary>Gives the links back to the program that had them. Does nothing when another one has taken them meanwhile.</summary>
    /// <exception cref="ManagerException">Windows did not accept it.</exception>
    void TurnOff();
}
