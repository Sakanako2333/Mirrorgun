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

public enum NexusAction
{
    /// <summary>Open the download page in the browser. The dialog itself never opens anything.</summary>
    OpenPage,
    /// <summary>Remember that a mod already in the library comes from this page.</summary>
    Link,
}

/// <param name="ModId">The library mod to link; only set for <see cref="NexusAction.Link"/>.</param>
public sealed record NexusDecision(NexusAction Action, Guid? ModId);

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
    Task ShowSettingsAsync(Window owner, IModManager manager, Func<Uri, Task<bool>>? openPage = null, INexusLinks? links = null);

    /// <summary>
    /// Back to the original game, also when files were overwritten or put in by hand. Shows the plan, does it through
    /// the manager and tells the result; returns when the player has closed it.
    /// </summary>
    Task ShowFullResetAsync(Window owner, IModManager manager);

    /// <summary>Findings about the game folder (foreign paks, mod.io, UE4SS, ...).</summary>
    Task ShowEnvironmentAsync(Window owner, EnvironmentReport report);

    Task<bool> ConfirmAsync(Window owner, string title, string message, string confirmText, bool destructive);
    /// <summary>Two ways to go on. True = <paramref name="first"/>, the usual one; null = cancelled.</summary>
    Task<bool?> ChooseAsync(Window owner, string title, string message, string first, string second) => throw new NotSupportedException();
    /// <summary>Single-line text input, e.g. a profile name. <paramref name="validate"/> returns an error or null.</summary>
    Task<string?> PromptAsync(Window owner, string title, string label, string initial, string confirmText, Func<string, string?> validate);
    Task ShowErrorAsync(Window owner, string title, string message);
}
