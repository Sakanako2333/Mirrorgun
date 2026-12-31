namespace RonMods.Contracts;

/// <summary>
/// Persistent mod library, profiles and settings. All writes are atomic (temp file + rename) and keep the previous
/// version, so a crash never leaves a half-written file. A damaged file falls back to the previous version.
/// Layout: &lt;libraryRoot&gt;/mods/&lt;FolderName&gt;/... and &lt;DataRoot&gt;/{settings,library,profiles}.json
/// </summary>
/// <param name="Files">With their absolute paths and the sizes they have now.</param>
/// <param name="Missing">So many more were in the archive but are not in the library: earlier versions kept only what they had a use for.</param>
public sealed record ArchiveContents(IReadOnlyList<(ModFile File, string Source)> Files, int Missing);

public interface IModStore
{
    AppSettings Settings { get; }
    IReadOnlyList<ModPackage> Mods { get; }
    IReadOnlyList<Profile> Profiles { get; }
    Profile ActiveProfile { get; }
    string LibraryRoot { get; }

    /// <summary>Messages about recovered or damaged files, shown once after start.</summary>
    IReadOnlyList<string> LoadWarnings { get; }

    void Load();

    /// <summary>
    /// Null when the library can be used. Otherwise why not (Chinese): folder not reachable, or a different library is at
    /// this place now. Looks at the disk each time. While it is set nothing is written to or deleted from the library.
    /// </summary>
    string? LibraryProblem => null;

    /// <summary>
    /// Uses the library that is at the root now although our records were made with another one. Only on the player's
    /// explicit request. No effect when it is the right one already.
    /// </summary>
    void AdoptLibrary() => throw new NotSupportedException();

    /// <summary>LibraryProblem is set because a different library is there, so <see cref="AdoptLibrary"/> would solve it.</summary>
    bool IsOtherLibrary => false;
    void SaveSettings(AppSettings settings);

    /// <summary>Called with the old and the new folder whenever the library turns out to be somewhere else, before anything reads from it.</summary>
    LibraryMoved? LibraryMoved { get => null; set { } }

    /// <summary>Null when the library is beside the program, or cannot go there.</summary>
    LibraryMoveOffer? MoveOffer => null;

    /// <summary>
    /// Moves the library with everything in it. On one drive a rename; otherwise every file is copied and compared
    /// before the old folder is deleted. Interrupted at any point, the next <see cref="Load"/> goes on or goes back.
    /// </summary>
    void MoveLibrary(string destination, IProgress<OperationProgress>? progress, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>
    /// A move was interrupted. The next <see cref="Load"/> rewrites records or deletes one of the two folders, so no other window
    /// may work in a game folder meanwhile (<see cref="IDeploymentEngineFactory.HoldGameFolders"/>).
    /// </summary>
    bool MoveUnfinished => false;

    /// <summary>Empty folder on the library drive to extract into; hand it to <see cref="AddMod"/> afterwards.</summary>
    string CreateStagingFolder();

    /// <summary>
    /// Moves the staged files into the library and adds the mod to the end of every profile's order; enabled only in
    /// the active profile and only when <paramref name="enable"/> is set.
    /// </summary>
    /// <param name="id">A new one that something has been noted under already. Null = any.</param>
    ModPackage AddMod(string stagingFolder, string name, string? version, ModSource source, IReadOnlyList<ModFile> files, bool enable, IReadOnlyList<ModChoice>? choices = null, IReadOnlyList<VoiceGroup>? voices = null, Guid? id = null);

    /// <summary>Same id, order and enabled state; new files. The old files are removed only after the new ones are in place.</summary>
    /// <param name="reset">Saved in the same step, see <see cref="ModPackage.SettingsReset"/>.</param>
    ModPackage ReplaceMod(Guid id, string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files, IReadOnlyList<ModChoice>? choices = null, SettingsReset? reset = null, IReadOnlyList<VoiceGroup>? voices = null);

    void UpdateMod(ModPackage mod);

    /// <summary>
    /// Takes files of the mod into use that were left out so far. They are in its folder already, as everything that was in the archive.
    /// The rest of the mod, its id and its place stay as they are.
    /// </summary>
    ModPackage AddFiles(Guid id, IReadOnlyList<ModFile> files) => throw new NotSupportedException();
    /// <summary>Notes voices that a mod from an older version has in its folder, so that the player can say whose they are. What is in use stays as it is.</summary>
    ModPackage SetVoices(Guid id, IReadOnlyList<VoiceGroup> voices) => throw new NotSupportedException();
    /// <summary>Notes that questions of an older version can have other answers than it knew. Their options and ids have to be the same, so that every profile keeps its own.</summary>
    ModPackage SetChoices(Guid id, IReadOnlyList<ModChoice> choices) => throw new NotSupportedException();
    void RemoveMod(Guid id);

    /// <summary>
    /// Files in the folder of the mod that neither came with its archive nor were put there by this program, relative to it: the player's
    /// own. <see cref="ReplaceMod"/> and <see cref="RemoveMod"/> delete them with the rest, so the player has to be asked before.
    /// </summary>
    IReadOnlyList<string> AddedFiles(Guid id) => [];

    /// <summary>Everything that came with the archive, whether it is installed or not. Not what the player or this program put there.</summary>
    ArchiveContents ArchiveContents(Guid id) => new([], 0);

    /// <summary>
    /// Removes it only when it is still exactly the mod that <see cref="AddMod"/> returned; false when it was updated or
    /// removed in the meantime, also by another window. For undoing an import.
    /// </summary>
    bool RemoveModIfUnchanged(ModPackage added) { RemoveMod(added.Id); return true; }
    string GetSourcePath(ModPackage mod, ModFile file);

    /// <summary>
    /// Notes what the files of a mod have in them now. What they came from is deleted later, and until then <see cref="HasNotedContent"/> tells
    /// whether the library still has it.
    /// </summary>
    /// <param name="checksums">CRC-32 by <see cref="ModFile.LibraryPath"/>. A file without one is only known by its size.</param>
    void NoteContent(ModPackage mod, IReadOnlyDictionary<string, uint> checksums) { }
    /// <summary>
    /// Whether the file is there, can be read and has the noted content. It is only read when something about it has changed since, or the drive
    /// does not tell. Null when nothing was noted.
    /// </summary>
    bool? HasNotedContent(ModPackage mod, ModFile file, CancellationToken ct) => null;
    void ForgetNotedContent() { }

    /// <summary>
    /// Our one copy of UE4SS, in &lt;LibraryRoot&gt;/ue4ss with its own ronmods-mod.json. Not in <see cref="Mods"/> and in no
    /// profile. Always has the id <see cref="LoaderId"/>; <see cref="GetSourcePath"/> works for it too.
    /// </summary>
    ModPackage? Loader { get; }

    static readonly Guid LoaderId = new("5d0f2f0a-6b0e-4d5f-9a57-7e34c0a4e455");

    /// <summary>
    /// Takes the staged files as the new copy and removes the old one, as safely as <see cref="ReplaceMod"/>. All files
    /// are selected, of kind Ue4ssCore, and have targets that pass <see cref="Ue4ssPaths.Fits"/>.
    /// </summary>
    ModPackage SetLoader(string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files);

    void RemoveLoader();

    /// <summary>
    /// Our one copy of ronbank, in &lt;LibraryRoot&gt;/ronbank, kept in the same way as <see cref="Loader"/>. Always has the id
    /// <see cref="BankLoaderId"/>; <see cref="GetSourcePath"/> works for it too.
    /// </summary>
    ModPackage? BankLoader => null;

    static readonly Guid BankLoaderId = new("b1c9e7a4-52d3-4f0e-8d16-3a7f60c2ee91");

    /// <summary>As <see cref="SetLoader"/>: all files are selected, of kind BankLoader, with targets that pass <see cref="RonbankPaths.Fits"/>; the dll is among them.</summary>
    ModPackage SetBankLoader(string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files) => throw new NotSupportedException();

    void RemoveBankLoader() => throw new NotSupportedException();

    /// <summary>Our one copy of ReShade with its settings, in &lt;LibraryRoot&gt;/reshade, kept in the same way as <see cref="Loader"/>. Always has the id <see cref="ReShadeId"/>.</summary>
    ModPackage? ReShade => null;

    static readonly Guid ReShadeId = new("e4a7c5d2-9b61-4c38-a0f5-61d28b7e93c4");

    /// <summary>As <see cref="SetLoader"/>: all files are selected, of kind ReShadeCore with targets that pass <see cref="ReShadePaths.Fits"/>, or of kind ReShadeShader with <see cref="ReShadePaths.FitsMod"/>; the dll is among them.</summary>
    ModPackage SetReShade(string stagingFolder, string? version, ModSource source, IReadOnlyList<ModFile> files) => throw new NotSupportedException();

    void RemoveReShade() => throw new NotSupportedException();

    /// <summary>Absolute path of an empty file the store keeps in the library (created when missing), as source for an enabled.txt that belongs to no mod.</summary>
    string EmptyFile { get; }

    void SetActiveProfile(Guid id);
    Profile CreateProfile(string name, Guid? copyFrom);
    void SaveProfile(Profile profile);
    void DeleteProfile(Guid id);
}

/// <param name="copied">On another drive: the files are new ones, no longer the same as those in the game.</param>
public delegate void LibraryMoved(string from, string to, bool copied);

public enum LibraryMoveKind
{
    /// <summary>The player chose the place: offered in the settings only.</summary>
    Possible,
    /// <summary>Worth one question.</summary>
    Ask,
    /// <summary>Nobody chose the old place and it takes no time: done at the start.</summary>
    Automatic,
}

/// <param name="Size">Bytes of the mods in it.</param>
public sealed record LibraryMoveOffer(LibraryMoveKind Kind, string From, string To, bool SameDrive, long Size);
