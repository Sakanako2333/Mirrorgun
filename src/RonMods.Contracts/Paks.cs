namespace RonMods.Contracts;

public enum PakReadStatus { Ok, NotAPak, UnsupportedVersion, EncryptedIndex, Damaged }

/// <param name="AssetPaths">
/// Full virtual paths (mount point + file name) normalised to start at the project, e.g.
/// "ReadyOrNot/Content/ReadyOrNot/Assets/X.uasset". '/' separators, original case.
/// </param>
public sealed record PakInfo(string FilePath, PakReadStatus Status, int Version, string MountPoint, IReadOnlyList<string> AssetPaths, string? Error);

public interface IPakReader
{
    /// <summary>Reads only the footer and index. Never throws for bad content; reports it in the status.</summary>
    PakInfo Read(string filePath, CancellationToken ct);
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
}

public interface IConflictDetector
{
    /// <param name="desired">Everything the active profile wants to install, in load order.</param>
    ConflictReport Detect(IReadOnlyList<DesiredFile> desired, IReadOnlyList<MountedPak> paks);
}

/// <summary>Models which pak wins when several contain the same asset.</summary>
public interface IPakPriority
{
    /// <summary>Lowest priority first. Must reproduce Unreal Engine 5.3's rules for paks found at startup.</summary>
    IReadOnlyList<MountedPak> Sort(IEnumerable<MountedPak> paks);
}
