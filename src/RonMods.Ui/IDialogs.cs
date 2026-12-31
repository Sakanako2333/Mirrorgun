using Avalonia.Controls;
using RonMods.Contracts;

namespace RonMods.Ui;

/// <param name="ReplaceModId">The mod to update, as it was named to the player; null adds a new one.</param>
public sealed record ImportDecision(ImportChoices Choices, Guid? ReplaceModId);

/// <param name="GroupName">Trimmed and accepted by the name rule the dialog was given.</param>
/// <param name="Enable">Enable the pack's mods in the active profile.</param>
public sealed record PackDecision(string GroupName, bool Enable)
{
    /// <summary>Also enable the mods with <see cref="PackModPreview.NeedsTrust"/>. Never true without <see cref="Enable"/>.</summary>
    public bool TrustCode { get; init; }
}

/// <summary>A question in one window: with ways to choose from, things to tick one by one, a box to tick, or all of them.</summary>
public sealed record Question(string Title, string Message, string ConfirmText)
{
    /// <summary>One has to be picked; none is at first. Empty = nothing to choose.</summary>
    public IReadOnlyList<QuestionChoice> Choices { get; init; } = [];
    /// <summary>Each is ticked or not, none at first. Empty = there are none.</summary>
    public IReadOnlyList<QuestionChoice> Items { get; init; } = [];
    /// <summary>Empty = there is no box.</summary>
    public string Option { get; init; } = string.Empty;
    public string OptionNote { get; init; } = string.Empty;
}

public sealed record QuestionChoice(string Text, string Note);

/// <param name="Choice">Index of the picked one; -1 when there was nothing to choose.</param>
public sealed record Answer(bool Ticked, int Choice)
{
    /// <summary>Indexes of the ticked <see cref="Question.Items"/>.</summary>
    public IReadOnlyList<int> Items { get; init; } = [];
}

public enum NexusAction
{
    /// <summary>Open the download page in the browser. The dialog itself never opens anything.</summary>
    OpenPage,
    /// <summary>Remember that a mod already in the library comes from this page.</summary>
    Link,
}

/// <param name="ModId">The library mod to link; only set for <see cref="NexusAction.Link"/>.</param>
public sealed record NexusDecision(NexusAction Action, Guid? ModId);

public enum FolderPartKind { Archive, Folder, Loose }

/// <summary>What becomes one mod when a folder is taken apart.</summary>
/// <param name="Name">Relative to the folder.</param>
/// <param name="Paths">Full.</param>
/// <param name="IsSuggested">Ticked at first. Not when nothing in it looks like a mod.</param>
public sealed record FolderPart(FolderPartKind Kind, string Name, IReadOnlyList<string> Paths, long Size, int Files, bool IsSuggested);

/// <param name="Unread">Links, and folders that cannot be opened: nobody looked into them.</param>
public sealed record FolderParts(string Folder, IReadOnlyList<FolderPart> Parts, IReadOnlyList<string> Unread);

/// <param name="IsOne">The whole folder is one mod after all.</param>
/// <param name="Parts">Otherwise those that are imported, each on its own.</param>
public sealed record FolderDecision(bool IsOne, IReadOnlyList<FolderPart> Parts);

/// <summary>Modal windows, implemented by RonMods.Dialogs and used by the shell. Null / false = cancelled.</summary>
public interface IDialogs
{
    /// <summary>Shown for every import; when nothing needs a decision it is a short summary with one primary button.</summary>
    Task<ImportDecision?> ShowImportAsync(Window owner, IImportSession session);

    /// <summary>Shown before a group file (*.ronpack) of another player is imported.</summary>
    /// <param name="groupName">Proposed name; the one in the pack may already be taken.</param>
    /// <param name="validateName">Returns an error or null for a trimmed name.</param>
    Task<PackDecision?> ShowPackImportAsync(Window owner, PackPreview pack, string groupName, bool enable, Func<string, string?> validateName);

    /// <summary>What a pasted Nexus address points to. Null = closed without choosing anything.</summary>
    /// <param name="linkable">Mods in the library that are not linked to a page yet.</param>
    Task<NexusDecision?> ShowNexusModAsync(Window owner, NexusLookup lookup, IReadOnlyList<ModPackage> linkable);

    /// <summary>Lists what will change in the game folder, original-file backups first.</summary>
    Task<bool> ShowApplyPreviewAsync(Window owner, DeploymentPreview preview);

    /// <summary>Game folder, library folder, options, restore-everything. Saves through the manager itself.</summary>
    /// <param name="openPage">Opens the UE4SS download page in the browser, false when that failed. Null = the button is left out.</param>
    /// <param name="links">Null = this build does not download from Nexus, and there is no switch for it.</param>
    /// <param name="logs">Null = nothing is logged, so there is nothing to clear.</param>
    Task ShowSettingsAsync(Window owner, IModManager manager, Func<Uri, Task<bool>>? openPage = null, INexusLinks? links = null, IProgramLogs? logs = null);

    /// <summary>
    /// Back to the original game, also when files were overwritten or put in by hand. Shows the plan, does it through
    /// the manager and tells the result; returns when the player has closed it.
    /// </summary>
    /// <returns>Null when it was not done. Otherwise files can still be there, or Steam not have been asked.</returns>
    Task<FullResetResult?> ShowFullResetAsync(Window owner, IModManager manager);

    /// <summary>Which of the paks and scripts that were put in by hand become mods, and which of them are one. Null = cancelled.</summary>
    Task<IReadOnlyList<TakeOverMod>?> ShowTakeOverAsync(Window owner, TakeOverPlan plan) => throw new NotSupportedException();

    /// <summary>A folder with archives in it: which of its contents are imported as mods of their own, or whether all of it is one. Null = cancelled.</summary>
    Task<FolderDecision?> ShowFolderAsync(Window owner, FolderParts found) => throw new NotSupportedException();

    /// <summary>Which of the archives Vortex has downloaded are imported; the player can also say where they are. Null = cancelled.</summary>
    /// <param name="look">Looks into another folder.</param>
    Task<IReadOnlyList<string>?> ShowVortexAsync(Window owner, VortexDownloads found, Func<string, Task<VortexDownloads>> look) => throw new NotSupportedException();

    /// <summary>Findings about the game folder (foreign paks, mod.io, UE4SS, ...).</summary>
    Task ShowEnvironmentAsync(Window owner, EnvironmentReport report);

    Task<bool> ConfirmAsync(Window owner, string title, string message, string confirmText, bool destructive);
    /// <param name="details">Shown below the message, for what is more than plain text.</param>
    Task<bool> ConfirmAsync(Window owner, string title, string message, string confirmText, bool destructive, Control details) =>
        ConfirmAsync(owner, title, message, confirmText, destructive);
    /// <summary>A question with a box that can be ticked; it starts empty.</summary>
    /// <param name="note">What ticking it means, below it.</param>
    /// <returns>Null = cancelled, otherwise whether the box was ticked.</returns>
    async Task<bool?> ConfirmWithOptionAsync(Window owner, string title, string message, string confirmText, bool destructive, string option, string note) =>
        await ConfirmAsync(owner, title, message, confirmText, destructive) ? false : null;
    /// <summary>The same with ways to choose from as well. Null = cancelled.</summary>
    Task<Answer?> AskAsync(Window owner, Question question) => throw new NotSupportedException();
    /// <summary>Two ways to go on. True = <paramref name="first"/>, the usual one; null = cancelled.</summary>
    Task<bool?> ChooseAsync(Window owner, string title, string message, string first, string second) => throw new NotSupportedException();
    /// <summary>Single-line text input, e.g. a profile name. <paramref name="validate"/> returns an error or null.</summary>
    Task<string?> PromptAsync(Window owner, string title, string label, string initial, string confirmText, Func<string, string?> validate);
    Task ShowErrorAsync(Window owner, string title, string message);
}
