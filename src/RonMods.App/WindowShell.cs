using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Dialogs;
using RonMods.Ui;

namespace RonMods.App;

/// <summary><see cref="IShell"/> on top of a real window.</summary>
internal sealed class WindowShell(Window owner, IModManager manager, IDialogs dialogs, IPageOpener pages, ActivityLog? log = null, INexusLinks? links = null) : IShell
{
    public Task<ImportDecision?> ShowImportAsync(IImportSession session) => dialogs.ShowImportAsync(owner, session);
    public Task<PackDecision?> ShowPackImportAsync(PackPreview pack, string groupName, bool enable, Func<string, string?> validateName) =>
        dialogs.ShowPackImportAsync(owner, pack, groupName, enable, validateName);
    public Task<NexusDecision?> ShowNexusModAsync(NexusLookup lookup, IReadOnlyList<ModPackage> linkable) => dialogs.ShowNexusModAsync(owner, lookup, linkable);
    public Task<bool> ShowApplyPreviewAsync(DeploymentPreview preview) => dialogs.ShowApplyPreviewAsync(owner, preview);
    public Task ShowSettingsAsync() => dialogs.ShowSettingsAsync(owner, manager, OpenPageAsync, links, log);
    public Task<FullResetResult?> ShowFullResetAsync() => dialogs.ShowFullResetAsync(owner, manager);
    public Task<IReadOnlyList<string>?> ShowVortexAsync(VortexDownloads found, Func<string, Task<VortexDownloads>> look) => dialogs.ShowVortexAsync(owner, found, look);
    public Task<IReadOnlyList<TakeOverMod>?> ShowTakeOverAsync(TakeOverPlan plan) => dialogs.ShowTakeOverAsync(owner, plan);
    public Task<FolderDecision?> ShowFolderAsync(FolderParts found) => dialogs.ShowFolderAsync(owner, found);
    public Task ShowEnvironmentAsync(EnvironmentReport report) => dialogs.ShowEnvironmentAsync(owner, report);

    public Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive) =>
        dialogs.ConfirmAsync(owner, title, message, confirmText, destructive);

    public Task<bool> ConfirmWithNotesAsync(string title, string message, string notes, string confirmText) =>
        notes.Length == 0 ? ConfirmAsync(title, message, confirmText, destructive: false)
            : dialogs.ConfirmAsync(owner, title, message, confirmText, destructive: false, new Reading.MarkdownView { Name = "ReleaseNotes", Text = notes });

    public Task<Answer?> AskAsync(Question question) => dialogs.AskAsync(owner, question);

    public Task<bool?> ConfirmWithOptionAsync(string title, string message, string confirmText, bool destructive, string option, string note) =>
        dialogs.ConfirmWithOptionAsync(owner, title, message, confirmText, destructive, option, note);

    public Task<bool?> ChooseAsync(string title, string message, string first, string second) => dialogs.ChooseAsync(owner, title, message, first, second);

    public Task<string?> PromptAsync(string title, string label, string initial, string confirmText, Func<string, string?> validate) =>
        dialogs.PromptAsync(owner, title, label, initial, confirmText, validate);

    public Task ShowErrorAsync(string title, string message) => dialogs.ShowErrorAsync(owner, title, message);

    public async Task<IReadOnlyList<string>> PickImportFilesAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr("选择要导入的 Mod"),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(Tr("压缩包、Mod 文件和分组文件")) { Patterns = ["*.zip", "*.7z", "*.rar", "*" + MainViewModel.PackExtension, "*.pak", "*.bank", "*.mp4", "*.ogg", "*.csv", "*.sav", ImportGrouping.ReShadeSetupPattern] },
                FilePickerFileTypes.All,
            ],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickGameFolderAsync()
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Tr("选择 Ready Or Not 文件夹") });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    // Not part of IDialogs, so the demo shows the real window too.
    public Task<SortDecision?> ShowSortAsync(Func<IReadOnlyList<OrderChoice>, OrderProposal> plan, Func<Guid, string> nameOf) =>
        Dialogs.Dialogs.ShowSortAsync(owner, plan, nameOf);

    public Task<Guid?> ShowSpaceAsync() => Dialogs.Dialogs.ShowSpaceAsync(owner, manager);
    public Task<Guid?> ShowHealthAsync() => Dialogs.Dialogs.ShowHealthAsync(owner, manager);

    public Task<bool> ShowAboutAsync(AboutInfo info) => Dialogs.Dialogs.ShowAboutAsync(owner, info, OpenPageAsync);

    public Task<string?> PickPackDestinationAsync(string suggestedName) => PickDestinationAsync(Tr("保存分组文件"), Tr("分组文件"), MainViewModel.PackExtension, suggestedName);

    public Task<string?> PickZipDestinationAsync(string suggestedName) => PickDestinationAsync(Tr("导出为 zip"), Tr("zip 压缩包"), MainViewModel.ZipExtension, suggestedName);

    private async Task<string?> PickDestinationAsync(string title, string kind, string extension, string suggestedName)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(kind) { Patterns = ["*" + extension] }],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> GetClipboardTextAsync()
    {
        try { return owner.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null; }
        // Another program may hold the clipboard; then there is simply nothing to paste.
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public async Task<bool> OpenLogFolderAsync()
    {
        try { return log is not null && Directory.Exists(log.Folder) && await owner.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(log.Folder)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    public Task<bool> OpenPageAsync(Uri page) => NexusPages.MayOpen(page) ? pages.OpenAsync(page) : Task.FromResult(false);

    public Task<bool> OpenTextAsync(string file) => pages.OpenTextAsync(file);

    public Task<bool> OpenLinkAsync(Uri page) => Reading.MarkdownText.PageOf(page.AbsoluteUri) is null ? Task.FromResult(false) : pages.OpenAsync(page);
}

/// <summary>The player's default browser, and Notepad.</summary>
internal sealed class BrowserPageOpener(TopLevel owner) : IPageOpener
{
    public async Task<bool> OpenAsync(Uri page)
    {
        try { return await owner.Launcher.LaunchUriAsync(page); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    public async Task<bool> OpenTextAsync(string file)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return await owner.Launcher.LaunchFileInfoAsync(new FileInfo(file));
            // By name, not by what is set up for .txt and .md: that may be a program that runs what is in the file.
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = false };
            info.ArgumentList.Add(file);
            using var process = Process.Start(info);
            return process is not null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }
}
