namespace RonMods.Contracts;

/// <summary>
/// Mods that are switched on and off together. A mod is in at most one group. A group stores no state of its own:
/// whether it is on, off or partly on follows from its members in the active profile, so members can still be
/// switched one by one. Groups are shared by all profiles.
/// </summary>
public sealed record ModGroup(Guid Id, string Name, IReadOnlyList<Guid> ModIds);

public enum GroupSwitch { Empty, Off, Partial, On }

/// <summary>Persists groups in &lt;DataRoot&gt;/groups.json: atomic writes, previous version kept, damaged files set aside.</summary>
public interface IGroupStore
{
    IReadOnlyList<ModGroup> Groups { get; }
    IReadOnlyList<string> LoadWarnings { get; }

    /// <param name="knownMods">Ids not in this set are left out of <see cref="Groups"/>, but only removed from disk by the next save.</param>
    void Load(IReadOnlySet<Guid> knownMods);
    ModGroup Create(string name, IReadOnlyList<Guid> modIds);
    void Rename(Guid groupId, string name);
    /// <summary>Moves the mods out of any other group.</summary>
    void AddMods(Guid groupId, IReadOnlyCollection<Guid> modIds);
    void RemoveMods(IReadOnlyCollection<Guid> modIds);
    /// <summary>Removes the group only; its mods stay.</summary>
    void Delete(Guid groupId);
}

/// <summary>One mod inside a pack file.</summary>
public sealed record PackMod(string Name, string? Version, ModSource Source, string? Notes, IReadOnlyList<ModFile> Files)
{
    /// <summary>
    /// The files because of which the sender's program keeps the mod, or a part of it, out of the game (<see cref="ModFile.Refused"/>). They are
    /// not in the pack, only their names: without them the rest would be installed here as if nothing were missing.
    /// </summary>
    public IReadOnlyList<ModFile> Refused { get; init; } = [];

    /// <summary>SHA-256 of every one of <see cref="Files"/> as the pack states it, so that a pack that was replaced after the preview is another one.</summary>
    public IReadOnlyList<string> Hashes { get; init; } = [];

    /// <summary>See <see cref="ModFile.SettingsFor"/>. Not among <see cref="Files"/>, and unknown to programs before 1.3.5, which import the mod without them.</summary>
    public IReadOnlyList<PackSettings> Settings { get; init; } = [];

    /// <summary><see cref="ModSource.PatchOf"/> as the place of that mod in the pack, because ids are not handed on. Null when it is not in there.</summary>
    public int? PatchOf { get; init; }

    /// <summary><see cref="ModSource.AlsoPatchOf"/> in the same way. Unknown to 1.3.5, for which it is a patch all the same.</summary>
    public IReadOnlyList<int> AlsoPatchOf { get; init; } = [];

    /// <summary><see cref="ModSource.PatchOfOnly"/>.</summary>
    public bool PatchOfOnly { get; init; }

    /// <summary>Same meaning as <see cref="ModPackage.HasCode"/>.</summary>
    public bool HasCode => Files.Any(f => f.Selected && f.Kind is FileKind.Ue4ssMod or FileKind.GameDll);
}

/// <summary>UE4SS settings of a mod in a pack.</summary>
public sealed record PackSettings(string Path, Ue4ssLayout Layout, byte[] Content)
{
    public bool Equals(PackSettings? other) => other is not null && Path == other.Path && Layout == other.Layout && Content.AsSpan().SequenceEqual(other.Content);
    public override int GetHashCode() => HashCode.Combine(Path, Layout, Content.Length);
}

/// <param name="Mods">In load order, lowest priority first.</param>
/// <param name="GameBuildId">Build id of the exporting player; only informative.</param>
public sealed record PackContents(string GroupName, IReadOnlyList<PackMod> Mods, string? GameBuildId, DateTimeOffset CreatedAt, long TotalSize);

/// <summary>
/// Reads and writes *.ronpack: a zip with a manifest and the mod files, only for this manager. A pack comes from
/// another player and is untrusted: every path and target is validated again, kinds that are not installable are
/// never given a target, and sizes and hashes in the manifest are checked against the extracted files.
/// UE4SS itself is never written to or accepted from a pack; script mods and LogicMods must pass <see cref="Ue4ssPaths.Fits"/>.
/// </summary>
public interface IModPackService
{
    /// <param name="sourcePath">Absolute path of a library file.</param>
    /// <param name="withNotes">Also what the player wrote about the mods.</param>
    Task ExportAsync(string groupName, IReadOnlyList<ModPackage> modsInOrder, Func<ModPackage, ModFile, string> sourcePath, string? gameBuildId,
        string destination, IProgress<OperationProgress>? progress, CancellationToken ct, bool withNotes = false);

    /// <summary>
    /// Writes one mod as an ordinary zip, laid out like the game folder, for people without this manager. Not a pack: no
    /// manifest, no notes, no load order. Importing it here gives the same files in the same places.
    /// </summary>
    /// <param name="language">Of files with a <see cref="ModFile.Language"/> only this one is written. Null when the mod has none.</param>
    /// <exception cref="ArchiveException">Nothing was written.</exception>
    Task ExportZipAsync(ModPackage mod, string? language, Func<ModFile, string> sourcePath, string destination, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>Writes these files as they lay in the archive of the mod. Importing the zip here is like importing that archive.</summary>
    /// <exception cref="ArchiveException">Nothing was written.</exception>
    Task ExportWholeAsync(ModPackage mod, IReadOnlyList<(ModFile File, string Source)> files, string destination, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    bool IsPack(string path);
    /// <exception cref="ArchiveException">Not a pack, damaged, or made by a newer version.</exception>
    Task<PackContents> ReadAsync(string packPath, CancellationToken ct);
    /// <summary>Extracts one mod below an empty folder, so that it can be handed to <see cref="IModStore.AddMod"/>.</summary>
    Task ExtractModAsync(string packPath, int modIndex, string destination, IProgress<OperationProgress>? progress, CancellationToken ct);
}

/// <param name="EnabledCount">Members that are enabled in the active profile.</param>
public sealed record GroupRow(ModGroup Group, GroupSwitch Switch, int EnabledCount);

public enum PackModStatus
{
    New,
    /// <summary>The library has a mod with exactly the same files; it will be used instead of a second copy.</summary>
    AlreadyInLibrary,
    /// <summary>The library has another version (same Nexus id or name). The pack's version is added beside it.</summary>
    OtherVersionInLibrary,
}

/// <param name="Existing">Name of the matching mod in the library.</param>
public sealed record PackModPreview(PackMod Mod, PackModStatus Status, string? Existing)
{
    /// <summary>It has code, and importing with "enable" would switch it on: new to the library, or in it but switched off.</summary>
    public bool NeedsTrust { get; init; }
}

public sealed record PackPreview(string FilePath, PackContents Contents, IReadOnlyList<PackModPreview> Mods);

/// <param name="Warnings">Chinese, e.g. a reused mod stayed in the group it was already in.</param>
public sealed record PackImportResult(ModGroup Group, int Added, int Reused, IReadOnlyList<string> Warnings);

/// <param name="Missing">Files of the archive that an earlier version did not keep.</param>
public sealed record WholeMod(int Files, long Size, int Missing);

/// <summary>What exporting one mod as a zip means.</summary>
/// <param name="FileName">Suggested, ends with .zip. The name of the original archive when known, so that the Nexus page is still recognised.</param>
/// <param name="Size">Bytes, for the biggest language.</param>
/// <param name="Languages">See <see cref="ModLanguage"/>. Only one fits into a zip; empty when the mod has none or only one.</param>
/// <param name="CurrentLanguage">The one in use, of <paramref name="Languages"/>; null = the player has to pick.</param>
/// <param name="IsPatch">Useless without the mod it belongs to.</param>
/// <param name="LeftOutOnImport">Parts of the original archive are not in the library, so not in the zip either.</param>
public sealed record ModExportPlan(string FileName, long Size, IReadOnlyList<string> Languages, string? CurrentLanguage, bool IsPatch,
    bool NeedsUe4ss, bool NeedsRonbank, bool LeftOutOnImport)
{
    public bool NeedsReShade { get; init; }
    /// <summary>The library has other answers to <see cref="ModPackage.Choices"/>; the zip only has the files in use.</summary>
    public bool LeavesConfigsOut { get; init; }
    /// <summary>Has a file that can never be installed, <see cref="ModFile.Refused"/>. The zip has it neither.</summary>
    public bool LeavesRefusedOut { get; init; }
    /// <summary>What the library has of the archive, for a zip with all of it. Null when that is nothing.</summary>
    public WholeMod? Whole { get; init; }
}
