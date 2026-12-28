namespace RonMods.Contracts;

/// <summary>One file in an archive or dropped folder. <paramref name="Path"/> uses '/' and is already validated.</summary>
public sealed record PackageEntry(string Path, long Size)
{
    /// <summary>CRC-32 of the content as the archive states it. Null when it does not say, and for folders.</summary>
    public uint? Crc { get; init; }
}

/// <summary>Everything found in one import source.</summary>
/// <param name="SourceName">File name shown to the user, e.g. "Forest House-1235-1-0-1797480690.zip".</param>
/// <param name="Rejected">Entries dropped for safety (path escapes, illegal names), with the reason.</param>
public sealed record PackageListing(string SourceName, IReadOnlyList<PackageEntry> Entries, IReadOnlyList<RejectedEntry> Rejected)
{
    /// <summary>
    /// Set by the manager after it looked at the content: the entry (SourcePath) that is ronbank's dsound.dll. The analyzer sees names
    /// only, and other tools use that name as well; without this the file counts as an injector.
    /// </summary>
    public string? RonbankDll { get; init; }

    /// <summary>In the same way: the entry that is ReShade's 64 bit dll, whatever its name (dxgi.dll, d3d11.dll, ReShade64.dll).</summary>
    public string? ReShadeDll { get; init; }

    /// <summary>In the same way: the .ini entries that are presets for ReShade. All other .ini files are settings and stay out.</summary>
    public IReadOnlySet<string> ReShadePresets { get; init; } = new HashSet<string>();
}

public sealed record RejectedEntry(string RawPath, string Reason);

public sealed record PlannedFile(string SourcePath, long Size, FileKind Kind, InstallTarget? Target)
{
    /// <summary>See <see cref="PackageEntry.Crc"/>.</summary>
    public uint? Crc { get; init; }
}

public enum SelectionMode
{
    /// <summary>The options exclude each other (same target, or clearly alternative versions).</summary>
    ExactlyOne,
    /// <summary>A collection: the user ticks any number.</summary>
    AnyNumber,
}

/// <param name="SourcePaths">Entries that belong to this option. Files in no option are always included.</param>
/// An option with no paths means "install none of these"; it makes a group of alternatives optional.
public sealed record VariantOption(string Id, string Title, IReadOnlyList<string> SourcePaths, bool SelectedByDefault)
{
    /// <summary>Set for one language of several, see <see cref="ModLanguage"/>.</summary>
    public string? Language { get; init; }

    /// <summary>All languages of the group are kept, and the one in use goes into the game. Offered for patches by the manager.</summary>
    public bool FollowsLanguage { get; init; }
}

public sealed record VariantGroup(string Id, string Title, SelectionMode Mode, IReadOnlyList<VariantOption> Options);

/// <summary>Loose voice files without a character folder: the user must say which character they are for.</summary>
/// <param name="Suggestions">Likely folder names, best first; may be empty.</param>
public sealed record VoiceFolderQuestion(string Id, string SourceFolder, IReadOnlyList<string> SourcePaths, IReadOnlyList<string> Suggestions);

public enum IssueSeverity { Info, Warning, Blocking }

/// <summary>Stable codes so tests and UI do not depend on the wording.</summary>
public enum IssueCode
{
    NothingInstallable,
    ContainsPlayerSave,
    ContainsConfig,
    ContainsInjector,
    ContainsExecutable,
    ContainsNestedArchive,
    ContainsFomodInstaller,
    ContainsIoStore,
    UnsafePathRejected,
    DuplicateTarget,
    /// <summary>Info/Warning: lines missing from a VO_MOD character folder are silent, the game does not fall back to its own.</summary>
    VoiceReplacesCharacter,
    /// <summary>.wav voice files, which the game does not play.</summary>
    UnsupportedAudio,
    /// <summary>A bank the game does not load by itself (FMOD/Desktop/ModBanks needs the ronbank loader, dsound.dll).</summary>
    NeedsBankLoader,
    /// <summary>Several paks that may exclude each other; the user should read the author's page.</summary>
    PossiblyExclusive,
    /// <summary>Info: has presets or shaders, which do something only with ReShade.</summary>
    NeedsReShade,
    /// <summary>Info: the archive brings its own ReShade or its settings, which are not used.</summary>
    BundledReShade,
    /// <summary>Warning, added by the manager: the preset switches on effects that are neither in the archive nor in the library.</summary>
    MissingShaders,
    /// <summary>Copies of files that ship with the game (pakchunk0-WindowsNoEditor.pak, "original files"). Never installed.</summary>
    ContainsGameFiles,
    UnknownFiles,

    // ---- UE4SS. ----
    /// <summary>Info: the one sentence about code that runs on this PC; names programs (.exe) in script folders.</summary>
    ContainsCode,
    /// <summary>Info: the mod needs UE4SS (scripts, dll or LogicMods). The analyzer cannot know whether it is there.</summary>
    NeedsUe4ss,
    /// <summary>Info: the archive brings its own UE4SS, which is not part of the mod.</summary>
    BundledUe4ss,
    /// <summary>Blocking: zDEV build, zCustomGameConfigs or zMapGenBP. Says which file to download.</summary>
    WrongUe4ssPackage,
    /// <summary>Warning: has a dll that may work with one UE4SS version only.</summary>
    MayNeedExactUe4ss,
    /// <summary>Warning: UE4SS cuts a folder name at its last dot and may not start the mod.</summary>
    DotInScriptFolder,
    /// <summary>Info/Warning: the script folder got the name of the archive, because the archive has none for it.</summary>
    ScriptFolderNamed,
    /// <summary>Warning: brings a mods.txt without UE4SS, so the author may expect a start order, which is not kept.</summary>
    MayNeedScriptOrder,

    // ---- Found by comparing with the library, so only the manager adds these. ----
    /// <summary>Info: is called a patch, but the library has nothing it could belong to.</summary>
    PatchWithoutMod,
    /// <summary>Warning: the mod that is updated has a patch in the library, which would keep covering the new files.</summary>
    OldPatchStaysOnTop,
}

/// <param name="Message">Chinese, one or two short sentences, says what happens to the files.</param>
public sealed record AnalysisIssue(IssueSeverity Severity, IssueCode Code, string Message, IReadOnlyList<string> Paths);

public sealed record PackageAnalysis(
    string SuggestedName,
    string? SuggestedVersion,
    ModSource Source,
    IReadOnlyList<PlannedFile> Files,
    IReadOnlyList<VariantGroup> Variants,
    IReadOnlyList<VoiceFolderQuestion> VoiceQuestions,
    IReadOnlyList<AnalysisIssue> Issues)
{
    public bool NeedsUserInput => Variants.Count > 0 || VoiceQuestions.Count > 0;

    /// <summary>Name of the script folder when it was taken from the archive's name; null when the archive has one itself.</summary>
    public string? NamedScriptFolder { get; init; }

    /// <summary>
    /// UE4SS found in the archive. Its files are also in <see cref="Files"/>, but there without a target, and
    /// <see cref="IPackageAnalyzer.Resolve"/> never selects them.
    /// </summary>
    public BundledLoader? Loader { get; init; }

    /// <summary>The archive is UE4SS itself and nothing else that can be installed. Importing it sets <see cref="IModStore.Loader"/>.</summary>
    public bool IsLoaderOnly { get; init; }

    /// <summary>
    /// ronbank found in the archive; only when <see cref="PackageListing.RonbankDll"/> was set. Its files are also in
    /// <see cref="Files"/>, but there without a target, and <see cref="IPackageAnalyzer.Resolve"/> never selects them. The one in a
    /// mod's archive is not used: its author asks for that, and there is one copy for all mods.
    /// </summary>
    public BundledBankLoader? BankLoader { get; init; }

    /// <summary>The archive is ronbank and nothing else that can be installed. Importing it sets <see cref="IModStore.BankLoader"/>.</summary>
    public bool IsBankLoaderOnly { get; init; }

    /// <summary>
    /// ReShade found in the archive; only when <see cref="PackageListing.ReShadeDll"/> was set. Treated like <see cref="BankLoader"/>:
    /// without a target in <see cref="Files"/>, never selected, and the one in a mod's archive is not used.
    /// </summary>
    public BundledReShade? ReShade { get; init; }

    /// <summary>The archive is ReShade and nothing else that can be installed. Importing it sets <see cref="IModStore.ReShade"/>.</summary>
    public bool IsReShadeOnly { get; init; }

    /// <summary>mods.txt in the archive, if any. Its content decides about script folders without an enabled.txt.</summary>
    public string? ModsTxtPath { get; init; }
}

/// <param name="Version">Null when it is no official release we know.</param>
/// <param name="Complete">Has dwmapi.dll, UE4SS.dll and UE4SS-settings.ini, in one layout. Otherwise it cannot be used.</param>
/// <param name="Files">Kind Ue4ssCore with their targets in <paramref name="Layout"/>; without documentation and without mods.txt.</param>
public sealed record BundledLoader(Ue4ssLayout Layout, string? Version, bool Complete, IReadOnlyList<PlannedFile> Files);

/// <param name="Files">Kind BankLoader with their targets: the dll first, and ronbank.ini when it lies beside it.</param>
public sealed record BundledBankLoader(IReadOnlyList<PlannedFile> Files);

/// <param name="Dll">Kind ReShadeCore, target <see cref="ReShadePaths.Dll"/>. The manager adds the settings.</param>
public sealed record BundledReShade(PlannedFile Dll);

/// <summary>What the user picked in the import dialog.</summary>
public sealed record ImportChoices(
    string Name,
    IReadOnlyDictionary<string, IReadOnlySet<string>> SelectedOptions,
    IReadOnlyDictionary<string, string> VoiceFolders)
{
    /// <summary>Keep a new mod off while another manager still has its files deployed.</summary>
    public bool ImportDisabled { get; init; }

    /// <summary>Also keep the UE4SS from the archive. Ignored when the library or the game already has one, except for an archive that is only UE4SS.</summary>
    public bool UseBundledLoader { get; init; }

    /// <summary>Also keep the files of the answers that were not picked, see <see cref="ModChoices.Plan"/>, so that every profile can pick others later.</summary>
    public bool KeepOthers { get; init; }

    /// <summary>The player wants to keep a build of ronbank that nobody looked at (<see cref="RonbankCheck.IsKnown"/> is false).</summary>
    public bool TrustBankLoader { get; init; }

    /// <summary>The same for ReShade, <see cref="ReShadeCheck.IsKnown"/>.</summary>
    public bool TrustReShade { get; init; }

    /// <summary>The player's answer to "a patch, or another mod?". Null = not asked; what the files look like counts then.</summary>
    public bool? AsPatch { get; init; }

    public static ImportChoices Defaults(PackageAnalysis analysis) => new(
        analysis.SuggestedName,
        analysis.Variants.ToDictionary(v => v.Id, v => (IReadOnlySet<string>)v.Options.Where(o => o.SelectedByDefault).Select(o => o.Id).ToHashSet()),
        analysis.VoiceQuestions.Where(q => q.Suggestions.Count > 0).ToDictionary(q => q.Id, q => q.Suggestions[0]))
    {
        UseBundledLoader = analysis.Loader is { Complete: true },
    };
}

/// <summary>Pure logic: no disk access.</summary>
public interface IPackageAnalyzer
{
    PackageAnalysis Analyze(PackageListing listing);

    /// <summary>Applies the choices and returns the final file list for the library.</summary>
    /// <exception cref="ImportChoiceException">A required choice is missing or invalid.</exception>
    IReadOnlyList<ModFile> Resolve(PackageAnalysis analysis, ImportChoices choices);
}

public sealed class ImportChoiceException(string message) : Exception(message);
