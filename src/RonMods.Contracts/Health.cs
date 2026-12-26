namespace RonMods.Contracts;

/// <summary>Good is listed too: the player wants to see what was looked at.</summary>
public enum HealthLevel { Good, Info, Warning, Problem }

public enum HealthArea
{
    /// <summary>The game itself: version, changed original files, files of others.</summary>
    Game,
    /// <summary>Whether what we installed is still there and the library is complete.</summary>
    Installed,
    /// <summary>The mods: not installed, probably without effect, conflicts.</summary>
    Mods,
    /// <summary>UE4SS and ronbank.</summary>
    Tools,
    /// <summary>What the logs say about the last time the game ran.</summary>
    LastRun,
}

/// <param name="Message">What was found, what it means, what the player can do. In the language of the program, no jargon.</param>
/// <param name="Details">File names, log lines; shown on demand.</param>
public sealed record HealthItem(HealthArea Area, HealthLevel Level, string Message, IReadOnlyList<string> Details)
{
    /// <summary>Set when it is about one mod, so that the window can lead there.</summary>
    public Guid? ModId { get; init; }
}

/// <summary>A look at everything at once. Made on request, changes nothing and sends nothing.</summary>
/// <param name="Items">Worst first inside each area.</param>
/// <param name="ForSharing">
/// Plain text for a friend or an AI: versions, the mods in order with version and Nexus id, conflicts, the items, and the
/// interesting log lines. Without notes, user name, computer name, and with %USERPROFILE% instead of the home folder.
/// </param>
public sealed record HealthReport(DateTimeOffset At, IReadOnlyList<HealthItem> Items, string ForSharing)
{
    /// <summary>What the logs point at, best evidence first; empty when they point at nothing. Shown above everything else.</summary>
    public IReadOnlyList<HealthSuspect> Suspects { get; init; } = [];
}

public enum SuspectConfidence
{
    /// <summary>Only the time or a weak trace fits. Always worded as a guess.</summary>
    Possible,
    /// <summary>The log names the mod's own file.</summary>
    Likely,
}

/// <param name="ModId">Null when it is not one of the mods in the list: UE4SS, ronbank, another tool, the graphics driver.</param>
/// <param name="Problem">What seems to be wrong, in words a player understands.</param>
/// <param name="Evidence">Why: "in the last run", "in 3 of 4 crashes", ...</param>
/// <param name="Advice">The next thing to try.</param>
/// <param name="Lines">The log lines behind it.</param>
public sealed record HealthSuspect(Guid? ModId, string Name, SuspectConfidence Confidence, string Problem, string Evidence, string Advice, IReadOnlyList<string> Lines);

/// <summary>What the logs of the game folder say. Reads only; anything missing or unreadable is null or empty.</summary>
public interface IGameLogs
{
    GameLogs Read(GameInstall game, CancellationToken ct);
}

/// <param name="Crashes">Newest first, at most 10.</param>
public sealed record GameLogs(Ue4ssLog? Ue4ss, RonbankLog? Ronbank, IReadOnlyList<GameCrash> Crashes)
{
    public static readonly GameLogs None = new(null, null, []);
}

/// <param name="At">When the log was last written: the end of that run.</param>
/// <param name="StartedMods">Folder names of the script mods that were started.</param>
/// <param name="Errors">Lines that report a real failure, without the time stamp, equal ones once, at most 50. Many normal lines contain the word "error".</param>
public sealed record Ue4ssLog(DateTimeOffset At, string? Version, IReadOnlyList<string> StartedMods, IReadOnlyList<Ue4ssError> Errors);

/// <param name="ModFolder">The script folder the line is about, when it names one.</param>
public sealed record Ue4ssError(string? ModFolder, string Line);

/// <param name="Loaded">Banks that play, as ronbank names them ("ModBanks\Gun.bank").</param>
/// <param name="Failed">Banks that do not, with the line that says so.</param>
public sealed record RonbankLog(DateTimeOffset At, IReadOnlyList<string> Loaded, IReadOnlyList<(string Bank, string Line)> Failed);

/// <param name="Message">The game's own error message; may be empty.</param>
/// <param name="AfterSeconds">How long the game had been running; 0 while it was still starting. Null when unknown.</param>
/// <param name="Stack">Module of each frame, innermost first, as written ("ReadyOrNotSteam-Win64-Shipping", "UE4SS", "main", "KERNEL32").</param>
/// <param name="Signature">The same for crashes in the same place of the program: modules and offsets of the innermost frames.</param>
/// <param name="OutOfMemory">The game says so itself.</param>
public sealed record GameCrash(DateTimeOffset At, string Message, int? AfterSeconds, IReadOnlyList<string> Stack, string Signature, bool OutOfMemory);
