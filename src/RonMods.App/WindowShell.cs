using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App;

/// <summary><see cref="IShell"/> on top of a real window.</summary>
internal sealed class WindowShell(Window owner, IModManager manager, IDialogs dialogs, IPageOpener pages, string? logFolder = null) : IShell
{
    public Task<ImportDecision?> ShowImportAsync(IImportSession session) => dialogs.ShowImportAsync(owner, session);
    public Task<PackDecision?> ShowPackImportAsync(PackPreview pack, string groupName, bool enable, Func<string, string?> validateName) =>
        dialogs.ShowPackImportAsync(owner, pack, groupName, enable, validateName);
    public Task<NexusDecision?> ShowNexusModAsync(NexusLookup lookup, IReadOnlyList<ModPackage> linkable) => dialogs.ShowNexusModAsync(owner, lookup, linkable);
    public Task<bool> ShowApplyPreviewAsync(DeploymentPreview preview) => dialogs.ShowApplyPreviewAsync(owner, preview);
    public Task ShowSettingsAsync() => dialogs.ShowSettingsAsync(owner, manager, OpenPageAsync);
    public Task ShowFullResetAsync() => dialogs.ShowFullResetAsync(owner, manager);
    public Task ShowEnvironmentAsync(EnvironmentReport report) => dialogs.ShowEnvironmentAsync(owner, report);

    public Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive) =>
        dialogs.ConfirmAsync(owner, title, message, confirmText, destructive);

    public Task<bool?> ChooseAsync(string title, string message, string first, string second) => dialogs.ChooseAsync(owner, title, message, first, second);

    public Task<string?> PromptAsync(string title, string label, string initial, string confirmText, Func<string, string?> validate) =>
        dialogs.PromptAsync(owner, title, label, initial, confirmText, validate);

    public Task ShowErrorAsync(string title, string message) => dialogs.ShowErrorAsync(owner, title, message);

    public async Task<IReadOnlyList<string>> PickImportFilesAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr("选择要导入的 mod"),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(Tr("压缩包、mod 文件和分组文件")) { Patterns = ["*.zip", "*.7z", "*.rar", "*" + MainViewModel.PackExtension, "*.pak", "*.bank", "*.mp4", "*.ogg", "*.csv", "*.sav"] },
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

    public async Task<string?> PickPackDestinationAsync(string suggestedName)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Tr("导出分组"),
            SuggestedFileName = suggestedName,
            DefaultExtension = MainViewModel.PackExtension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(Tr("分组文件")) { Patterns = ["*" + MainViewModel.PackExtension] }],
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
        try { return logFolder is not null && Directory.Exists(logFolder) && await owner.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(logFolder)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    public Task<bool> OpenPageAsync(Uri page) => NexusPages.MayOpen(page) ? pages.OpenAsync(page) : Task.FromResult(false);
}

/// <summary>The player's default browser.</summary>
internal sealed class BrowserPageOpener(TopLevel owner) : IPageOpener
{
    public async Task<bool> OpenAsync(Uri page)
    {
        try { return await owner.Launcher.LaunchUriAsync(page); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }
}
