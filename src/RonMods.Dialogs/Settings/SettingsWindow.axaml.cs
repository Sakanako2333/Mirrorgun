using Avalonia.Controls;
using Avalonia.Platform.Storage;
using RonMods.Contracts;
using RonMods.Dialogs.Common;
using RonMods.Dialogs.Reset;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Settings;

public sealed partial class SettingsWindow : DialogWindow, ISettingsHost
{
    private readonly SettingsViewModel? _model;
    private readonly IModManager? _manager;
    private readonly Func<Uri, Task<bool>>? _openPage;
    private bool _closeWhenWritten;

    public SettingsWindow() => InitializeComponent();

    public SettingsWindow(IModManager manager, Func<Uri, Task<bool>>? openPage = null, INexusLinks? links = null, IProgramLogs? logs = null) : this()
    {
        _openPage = openPage;
        _manager = manager;
        _model = new SettingsViewModel(manager, this, links, logs);
        DataContext = _model;
        _model.CloseRequested += Close;
        // The restore area is far down; its progress and result must not appear out of sight.
        _model.RestoreResult.PropertyChanged += (_, _) => ScrollTo(RestoreSection);
        _model.SetAsideMessage.PropertyChanged += (_, _) => ScrollTo(SetAsideResult);
        _model.SupersededMessage.PropertyChanged += (_, _) => ScrollTo(SupersededResult);
        _model.LogsMessage.PropertyChanged += (_, _) => ScrollTo(LogsSection);
        _model.PlayerFilesMessage.PropertyChanged += (_, _) => ScrollTo(PlayerFilesResult);
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.IsRestoring)) ScrollTo(RestoreSection);
            if (e.PropertyName != nameof(SettingsViewModel.IsBusy) || !_closeWhenWritten || _model.IsBusy) return;
            _closeWhenWritten = false;
            // What went wrong has to be read first.
            if (!_model.HasFailed) Close();
        };
    }

    protected override Control? InitialFocus => _model is { HasGame: false } ? DetectButton : ChangeGameButton;

    protected override void OnEnter()
    {
        if (_model is { IsBusy: false }) Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // Only the player's own closing is held back, never a shutdown.
        if (e.CloseReason != WindowCloseReason.WindowClosing) return;
        // What a restore did is told here.
        if (_model is { IsRestoring: true } or { IsPuttingBack: true }) e.Cancel = true;
        // Over in a moment, and the main window may be closed right after this one.
        else if (_model is { IsWriting: true }) e.Cancel = _closeWhenWritten = true;
    }

    private static void ScrollTo(Control target) => Avalonia.Threading.Dispatcher.UIThread.Post(target.BringIntoView, Avalonia.Threading.DispatcherPriority.Background);

    async Task<string?> ISettingsHost.PickFolderAsync(string title, string? startFolder)
    {
        var start = string.IsNullOrEmpty(startFolder) ? null : await StorageProvider.TryGetFolderFromPathAsync(startFolder);
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, SuggestedStartLocation = start, AllowMultiple = false });
        return picked.Count == 0 ? null : picked[0].TryGetLocalPath();
    }

    async Task<bool> ISettingsHost.OpenFolderAsync(string folder)
    {
        try
        {
            return Directory.Exists(folder) && await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
        }
        catch (Exception)
        {
            return false;
        }
    }

    bool ISettingsHost.CanOpenPages => _openPage is not null;

    Task<bool> ISettingsHost.OpenPageAsync(Uri page) => _openPage?.Invoke(page) ?? Task.FromResult(false);

    async Task ISettingsHost.ShowFullResetAsync()
    {
        var window = new FullResetWindow(new FullResetViewModel(_manager!));
        window.PrepareFor(this);
        await window.ShowDialog(this);
    }

    async Task<bool> ISettingsHost.ConfirmAsync(string title, string message, string confirmText)
    {
        // A download does not hold the window, so it may be gone when its question comes.
        if (!IsVisible) return false;
        var window = new ConfirmWindow(new ConfirmViewModel(title, message, confirmText, destructive: true));
        window.PrepareFor(this);
        return await window.ShowDialog<bool>(this);
    }
}
