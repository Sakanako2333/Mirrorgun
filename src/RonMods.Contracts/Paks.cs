namespace RonMods.Contracts;

public enum PakReadStatus { Ok, NotAPak, UnsupportedVersion, EncryptedIndex, Damaged }

/// <param name="AssetPaths">
/// Full virtual paths (mount point + file name) normalised to start at the project, e.g.
/// "ReadyOrNot/Content/ReadyOrNot/Assets/X.uasset". '/' separators, original case.
/// </param>
public sealed record PakInfo(string FilePath, PakReadStatus Status, int Version, string MountPoint, IReadOnlyList<string> AssetPaths, string? Error)
{
    /// <summary>One for each of <see cref="AssetPaths"/>, or empty when nothing is known about them.</summary>
    public IReadOnlyList<PakEntry> Entries { get; init; } = [];

    /// <summary>Set when the pak does not say how all of its files are called. <see cref="AssetPaths"/> is empty then; what it shares with others can be found all the same.</summary>
    public PakHashes? Hashes { get; init; }
}

/// <summary>The files of a pak without their names. Only what has read it can do something with it.</summary>
public abstract class PakHashes
{
    public abstract int Count { get; }
}

public interface IPakReader
{
    /// <summary>Reads only the footer and index. Never throws for bad content; reports it in the status.</summary>
    PakInfo Read(string filePath, CancellationToken ct);

    /// <summary>Reads what stands in front of the data of some files; the data itself is not read. Never throws for bad content: what cannot be read is left out.</summary>
    /// <param name="offsets">See <see cref="PakEntry.Offset"/>.</param>
    IReadOnlyDictionary<long, PakMark> ReadMarks(string filePath, IReadOnlyCollection<long> offsets, CancellationToken ct) => new Dictionary<long, PakMark>();
}

/// <summary>A pak as the engine sees it.</summary>
/// <param name="GameRelativePath">Relative to the game root, e.g. "ReadyOrNot/Content/Paks/~mods/001-Foo/x_P.pak".</param>
public sealed record MountedPak(Guid? ModId, string DisplayName, string GameRelativePath, PakInfo Info);

public enum ConflictKind
{
    /// <summary>Two mods write the same file (e.g. Weapons.bank). Only the later one is installed.</summary>
    SameTarget,
    /// <summary>Two paks contain the same asset. The higher-priority one wins.</summary>
    SameAsset,
    /// <summary>The last one is a patch for the first and replaces its paks of the same name; the old ones are not in the game. Works as intended.</summary>
    Patch,
    /// <summary>The first one cannot work beside the last, so nothing of it is installed (<see cref="BlockReason.Conflict"/>).</summary>
    NotTogether,
}

/// <param name="Participants">Lowest priority first; the last one wins. ModId is null for paks not managed by us.</param>
/// <param name="Items">Asset paths, or the single target path for <see cref="ConflictKind.SameTarget"/>
/// (the folder when two mods bring a UE4SS script folder of the same name), pak names for <see cref="ConflictKind.Patch"/>, or for that and
/// <see cref="ConflictKind.NotTogether"/> targets of files and script folders.</param>
/// <param name="DecidedByFileName">
/// True when the winner follows from the pak file names (_P, _1_P, ...), so changing the mod order does not change it.
/// </param>
public sealed record ModConflict(ConflictKind Kind, IReadOnlyList<ConflictParticipant> Participants, IReadOnlyList<string> Items, bool DecidedByFileName)
{
    /// <summary>The first one is a patch for the last, and does not count because of its lower priority.</summary>
    public bool PatchLost { get; init; }

    /// <summary>
    /// How the <see cref="Items"/> of each participant compare with those of the winner, one for each of <see cref="Participants"/>. Empty when
    /// they were not compared. Conflicts between the same paks are split by it.
    /// </summary>
    public IReadOnlyList<AssetMatch> Matches { get; init; } = [];

    /// <summary>
    /// Which participants have the same <see cref="Items"/> among themselves: those with the same number. One for each of <see cref="Participants"/>,
    /// or empty when they were not compared.
    /// </summary>
    public IReadOnlyList<int> Copies { get; init; } = [];

    /// <summary>Whoever wins, the game gets the same. Nothing the player has to know about, let alone do.</summary>
    public bool IsSame => Matches.Count > 0 && Matches.Count == Participants.Count && Matches.All(m => m == AssetMatch.Same);

    /// <summary>Whether this participant loses nothing to the winner.</summary>
    public bool IsSameAsWinner(int participant) => participant < Matches.Count && Matches[participant] == AssetMatch.Same;
}

public sealed record ConflictParticipant(Guid? ModId, string DisplayName, string FilePath);

/// <param name="Unreadable">Paks whose content could not be checked, so conflicts may be missing.</param>
public sealed record ConflictReport(IReadOnlyList<ModConflict> Conflicts, IReadOnlyList<PakInfo> Unreadable)
{
    /// <summary>
    /// How much each mod brings, counted like <see cref="ModConflict.Items"/>: an asset once, a file with a fixed place once, a script
    /// folder that several mods have once. A mod with a pak that could not be read is missing.
    /// </summary>
    public IReadOnlyDictionary<Guid, int> Contents { get; init; } = new Dictionary<Guid, int>();

    /// <summary>
    /// Paks without all of their names (<see cref="PakInfo.Hashes"/>), in use together with another one like that. They were compared with everything
    /// else, but what only these two share may not be known.
    /// </summary>
    public IReadOnlyList<PakInfo> PartlyKnown { get; init; } = [];

    /// <summary>Contents are still being read, so more of them may turn out to be the same.</summary>
    public bool Comparing { get; init; }

    /// <summary>What there is to tell in a count or a list: without what is the same anyway, and one entry for the same paks however they compare.</summary>
    public IReadOnlyList<ModConflict> Worthwhile() =>
        [.. Conflicts.Where(c => !c.IsSame).GroupBy(c => c.Kind != ConflictKind.SameAsset ? (object)c : string.Join('\n', c.Participants.Select(p => $"{p.ModId}|{p.FilePath}")))
            .Select(g => g.Skip(1).Any() ? g.First() with { Items = [.. g.SelectMany(c => c.Items)], Copies = [],
                Matches = g.All(c => c.Matches.Count == c.Participants.Count) ? [.. g.First().Participants.Select((_, i) => g.Min(c => c.Matches[i]))] : [] } : g.First())];
}

public interface IConflictDetector
{
    /// <param name="desired">Everything the active profile wants to install, in load order.</param>
    ConflictReport Detect(IReadOnlyList<DesiredFile> desired, IReadOnlyList<MountedPak> paks);

    /// <param name="contents">To tell what is only there twice from what is different.</param>
    ConflictReport Detect(IReadOnlyList<DesiredFile> desired, IReadOnlyList<MountedPak> paks, IPakContents contents) => Detect(desired, paks);
}

/// <summary>Models which pak wins when several contain the same asset.</summary>
public interface IPakPriority
{
    /// <summary>Lowest priority first. Must reproduce Unreal Engine 5.3's rules for paks found at startup.</summary>
    IReadOnlyList<MountedPak> Sort(IEnumerable<MountedPak> paks);
}
