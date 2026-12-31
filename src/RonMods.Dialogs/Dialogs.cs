using Avalonia.Controls;
using Avalonia.Input.Platform;
using RonMods.Contracts;
using RonMods.Dialogs.About;
using RonMods.Dialogs.Apply;
using RonMods.Dialogs.Common;
using RonMods.Dialogs.Findings;
using RonMods.Dialogs.FolderImport;
using RonMods.Dialogs.Health;
using RonMods.Dialogs.Import;
using RonMods.Dialogs.Nexus;
using RonMods.Dialogs.Order;
using RonMods.Dialogs.Packs;
using RonMods.Dialogs.Reset;
using RonMods.Dialogs.Settings;
using RonMods.Dialogs.Shell;
using RonMods.Dialogs.Space;
using RonMods.Dialogs.TakeOver;
using RonMods.Dialogs.Vortex;
using RonMods.Ui;

namespace RonMods.Dialogs;

/// <summary>The modal windows of the app. Every method must be called on the UI thread with a visible owner.</summary>
public sealed class Dialogs : IDialogs
{
    public Task<ImportDecision?> ShowImportAsync(Window owner, IImportSession session) =>
        Show<ImportDecision?>(owner, new ImportWindow(new ImportViewModel(session)));

    public Task<PackDecision?> ShowPackImportAsync(Window owner, PackPreview pack, string groupName, bool enable, Func<string, string?> validateName) =>
        Show<PackDecision?>(owner, new PackImportWindow(new PackImportViewModel(pack, groupName, enable, validateName)));

    public Task<NexusDecision?> ShowNexusModAsync(Window owner, NexusLookup lookup, IReadOnlyList<ModPackage> linkable) =>
        Show<NexusDecision?>(owner, new NexusModWindow(new NexusModViewModel(lookup, linkable)));

    public Task<bool> ShowApplyPreviewAsync(Window owner, DeploymentPreview preview) =>
        Show<bool>(owner, new ApplyPreviewWindow(new ApplyPreviewViewModel(preview)));

    public Task ShowSettingsAsync(Window owner, IModManager manager, Func<Uri, Task<bool>>? openPage = null, INexusLinks? links = null, IProgramLogs? logs = null) =>
        Show<object?>(owner, new SettingsWindow(manager, openPage, links, logs));

    public async Task<FullResetResult?> ShowFullResetAsync(Window owner, IModManager manager)
    {
        var model = new FullResetViewModel(manager);
        await Show<object?>(owner, new FullResetWindow(model));
        return model.Result;
    }

    public Task<IReadOnlyList<TakeOverMod>?> ShowTakeOverAsync(Window owner, TakeOverPlan plan) =>
        Show<IReadOnlyList<TakeOverMod>?>(owner, new TakeOverWindow(new TakeOverViewModel(plan)));

    public Task<IReadOnlyList<string>?> ShowVortexAsync(Window owner, VortexDownloads found, Func<string, Task<VortexDownloads>> look) =>
        Show<IReadOnlyList<string>?>(owner, new VortexWindow(new VortexViewModel(found, look)));

    public Task<FolderDecision?> ShowFolderAsync(Window owner, FolderParts found) =>
        Show<FolderDecision?>(owner, new FolderWindow(new FolderViewModel(found)));

    public Task ShowEnvironmentAsync(Window owner, EnvironmentReport report) =>
        Show<object?>(owner, new EnvironmentWindow(new EnvironmentViewModel(report)));

    public Task<bool> ConfirmAsync(Window owner, string title, string message, string confirmText, bool destructive) =>
        Show<bool>(owner, new ConfirmWindow(new ConfirmViewModel(title, message, confirmText, destructive)));

    public Task<bool> ConfirmAsync(Window owner, string title, string message, string confirmText, bool destructive, Control details) =>
        Show<bool>(owner, new ConfirmWindow(new ConfirmViewModel(title, message, confirmText, destructive)) { Details = details });

    public async Task<bool?> ConfirmWithOptionAsync(Window owner, string title, string message, string confirmText, bool destructive, string option, string note)
    {
        var model = new ConfirmViewModel(title, message, confirmText, destructive) { Option = option, OptionNote = note };
        return await Show<bool>(owner, new ConfirmWindow(model)) ? model.IsOptionTicked : null;
    }

    public async Task<Answer?> AskAsync(Window owner, Question question)
    {
        var model = new ConfirmViewModel(question.Title, question.Message, question.ConfirmText, destructive: false) { Option = question.Option, OptionNote = question.OptionNote, Items = [.. question.Items.Select(i => new ConfirmChoice(i.Text, i.Note))] }.With(question.Choices.Select(c => (c.Text, c.Note)));
        return await Show<bool>(owner, new ConfirmWindow(model)) ? new Answer(model.IsOptionTicked, model.Choices.ToList().FindIndex(c => c.IsPicked)) { Items = [.. model.Items.Index().Where(i => i.Item.IsPicked).Select(i => i.Index)] } : null;
    }

    public Task<bool?> ChooseAsync(Window owner, string title, string message, string first, string second) =>
        Show<bool?>(owner, new ChooseWindow(new ChooseViewModel(title, message, first, second)));

    public Task<string?> PromptAsync(Window owner, string title, string label, string initial, string confirmText, Func<string, string?> validate) =>
        Show<string?>(owner, new PromptWindow(new PromptViewModel(title, label, initial, confirmText, validate)));

    public Task ShowErrorAsync(Window owner, string title, string message)
    {
        ErrorWindow? window = null;
        var model = new ErrorViewModel(title, message, text => window?.Clipboard is { } clipboard ? clipboard.SetTextAsync(text) : Task.CompletedTask);
        window = new ErrorWindow(model);
        return Show<object?>(owner, window);
    }

    /// <param name="plan">What sorting would do with these answers.</param>
    public static Task<SortDecision?> ShowSortAsync(Window owner, Func<IReadOnlyList<OrderChoice>, OrderProposal> plan, Func<Guid, string> nameOf) =>
        Show<SortDecision?>(owner, new SortWindow(new SortViewModel(plan, nameOf)));

    /// <returns>True when the player wants to look for a new version of the program.</returns>
    public static Task<bool> ShowAboutAsync(Window owner, AboutInfo info, Func<Uri, Task<bool>> openPage) =>
        Show<bool>(owner, new AboutWindow(new AboutViewModel(info, openPage)));

    /// <summary>Checks as soon as it is open. Not in <see cref="IDialogs"/> either.</summary>
    /// <returns>The mod the player wants to see in the list; null when the window was just closed.</returns>
    public static Task<Guid?> ShowHealthAsync(Window owner, IModManager manager)
    {
        HealthWindow? window = null;
        window = new HealthWindow(new HealthViewModel(manager, text => window?.Clipboard is { } clipboard ? clipboard.SetTextAsync(text) : Task.FromException(new InvalidOperationException("no clipboard"))));
        return Show<Guid?>(owner, window);
    }

    /// <summary>Looks as soon as it is open.</summary>
    /// <returns>The mod the player wants to see in the list; null when the window was just closed.</returns>
    public static Task<Guid?> ShowSpaceAsync(Window owner, IModManager manager) => Show<Guid?>(owner, new SpaceWindow(new SpaceViewModel(manager)));

    private static Task<T> Show<T>(Window owner, DialogWindow window)
    {
        window.PrepareFor(owner);
        return window.ShowDialog<T>(owner);
    }
}
