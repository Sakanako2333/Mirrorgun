namespace RonMods.Contracts;

/// <summary>The program's own log files and its note about the last crash, for the settings. The logs of the game that are kept for the health check are not among them.</summary>
public interface IProgramLogs
{
    /// <summary>What <see cref="Clear"/> would delete: every file but the one that is written to now.</summary>
    (int Files, long Size) Old { get; }

    /// <summary>Deletes them for good.</summary>
    /// <returns>How many are gone; another program may hold one.</returns>
    int Clear();
}
