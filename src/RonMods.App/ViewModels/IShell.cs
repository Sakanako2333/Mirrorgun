using RonMods.Contracts;
using RonMods.Dialogs;
using RonMods.Ui;

namespace RonMods.App.ViewModels;

/// <summary>
/// Everything the view model needs from a window: modal dialogs and the system pickers. The view model depends on
/// this instead of <see cref="IDialogs"/> (whose methods take a Window) so that it runs in tests without one.
/// </summary>
public interface IShell
{
    Task<ImportDecision?> ShowImportAsync(IImportSession session);
    Task<PackDecision?> ShowPackImportAsync(PackPreview pack, string groupName, bool enable, Func<string, string?> validateName);
    Task<NexusDecision?> ShowNexusModAsync(NexusLookup lookup, IReadOnlyList<ModPackage> linkable);
    Task<bool> ShowApplyPreviewAsync(DeploymentPreview preview);
    Task ShowSettingsAsync();
    /// <summary>Plan, progress and result in one dialog; returns when it is closed.</summary>
    /// <returns>Null when it was only looked at.</returns>
    Task<FullResetResult?> ShowFullResetAsync();
    /// <summary>Null = cancelled.</summary>
    Task<IReadOnlyList<TakeOverMod>?> ShowTakeOverAsync(TakeOverPlan plan);
    /// <summary>Which archives of Vortex to import. Null = cancelled.</summary>
    /// <param name="look">Looks into another folder.</param>
    Task<IReadOnlyList<string>?> ShowVortexAsync(VortexDownloads found, Func<string, Task<VortexDownloads>> look);
    /// <summary>A folder with archives in it: what each of them is. Null = cancelled.</summary>
    Task<FolderDecision?> ShowFolderAsync(FolderParts found);
    Task ShowEnvironmentAsync(EnvironmentReport report);
    /// <summary>Looks at everything and shows what was found. The mod the player wants to see in the list, or null.</summary>
    Task<Guid?> ShowHealthAsync();
    /// <summary>How much space everything takes. The mod the player wants to see in the list, or null.</summary>
    Task<Guid?> ShowSpaceAsync();
    Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive);
    /// <param name="notes">Markdown, below the message.</param>
    Task<bool> ConfirmWithNotesAsync(string title, string message, string notes, string confirmText) =>
        ConfirmAsync(title, notes.Length > 0 ? $"{message}\n\n{notes}" : message, confirmText, destructive: false);
    /// <summary>With a box to tick, which starts empty. Null = cancelled, otherwise whether it was ticked.</summary>
    Task<bool?> ConfirmWithOptionAsync(string title, string message, string confirmText, bool destructive, string option, string note);
    /// <summary>With ways to choose from, a box to tick, or both. Null = cancelled.</summary>
    Task<Answer?> AskAsync(Question question);
    /// <summary>True = <paramref name="first"/>, false = <paramref name="second"/>, null = cancelled.</summary>
    Task<bool?> ChooseAsync(string title, string message, string first, string second);
    Task<string?> PromptAsync(string title, string label, string initial, string confirmText, Func<string, string?> validate);
    Task ShowErrorAsync(string title, string message);

    /// <summary>Archives, folders are not offered here; empty when cancelled.</summary>
    Task<IReadOnlyList<string>> PickImportFilesAsync();

    /// <summary>Null when cancelled.</summary>
    Task<string?> PickGameFolderAsync();

    /// <summary>Where to save an exported group; null when cancelled.</summary>
    Task<string?> PickPackDestinationAsync(string suggestedName);

    /// <summary>Which of two mods with the same files wins, for all of them; null when cancelled.</summary>
    /// <param name="plan">What sorting would do with these answers.</param>
    Task<SortDecision?> ShowSortAsync(Func<IReadOnlyList<OrderChoice>, OrderProposal> plan, Func<Guid, string> nameOf);

    /// <summary>Where to save the zip of one mod; null when cancelled.</summary>
    Task<string?> PickZipDestinationAsync(string suggestedName);

    /// <summary>True when the player wants to look for a new version of the program.</summary>
    Task<bool> ShowAboutAsync(AboutInfo info);

    Task<string?> GetClipboardTextAsync();

    /// <summary>Opens a page in the browser; false when that did not work.</summary>
    Task<bool> OpenPageAsync(Uri page);

    /// <summary>Opens a text file of the library in Notepad; false when that did not work.</summary>
    Task<bool> OpenTextAsync(string file) => Task.FromResult(false);

    /// <summary>Any page of the web, after the player has seen its address and agreed.</summary>
    Task<bool> OpenLinkAsync(Uri page) => Task.FromResult(false);

    /// <summary>Shows the folder with the log files in the file manager; false when that did not work.</summary>
    Task<bool> OpenLogFolderAsync() => Task.FromResult(false);
}
