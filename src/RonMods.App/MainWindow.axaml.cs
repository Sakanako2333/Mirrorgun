extern alias ControlPipe;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using ControlPipe::RonMods.Control;
using RonMods.Ui;

namespace RonMods.App;

/// <summary>Turns keys, drops and window events into calls on <see cref="MainViewModel"/>. Holds no rules of its own.</summary>
public sealed partial class MainWindow : Window
{
    private readonly MainViewModel _model;
    private bool _closeAllowed;
    private bool _closing;
    private readonly NexusFeature? _nexus;
    private readonly ControlPipeServer? _control;

    /// <summary>For the XAML previewer.</summary>
    public MainWindow() : this(new Demo.DemoManager(), new Demo.DemoDialogs(), new Demo.DemoPageOpener()) { }

    public MainWindow(IModManager manager, IDialogs dialogs) : this(manager, dialogs, null) { }

    /// <param name="pages">Null = the player's browser. Tests and the demo pass their own, so they never open one.</param>
    /// <param name="size">As it was left. Null = as designed.</param>
    /// <param name="paths">Only for where Vortex is. Null = nobody looks for it.</param>
    /// <param name="log">Null = nothing is logged, as in the demo.</param>
    internal MainWindow(IModManager manager, IDialogs dialogs, IPageOpener? pages, ActivityLog? log = null, IProgramUpdates? updates = null, NexusFeature? nexus = null, WindowSize? size = null, IAppPaths? paths = null)
    {
        InitializeComponent();
        InitializeSize(size);
        if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is { } screen)
            FitInto(new Size(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling));
        // Posted, never run in place: the manager may raise its events on any thread, and controls must not be
        // told about a value again while they are still setting it.
        if (log is not null) manager = LogProxy<IModManager>.Wrap(manager, log);
        if (paths is not null) _control = new ControlPipeServer(paths.DataRoot, new ControlDispatcher(manager, paths.DataRoot, "gui-pipe", () => typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "dev"));
        IShell shell = new WindowShell(this, manager, dialogs, pages ?? new BrowserPageOpener(this), log, nexus?.Links);
        if (log is not null) shell = LogProxy<IShell>.Wrap(shell, log);
        _model = new MainViewModel(manager, shell, action => Dispatcher.UIThread.Post(action))
        {
            VortexFolders = paths?.VortexFolders ?? [],
            VortexOnlyInside = paths?.OnlyInside,
            HasLog = log is not null,
            Updates = updates,
            ShowTheme = ThemeChoice.Show,
            NexusLinksWereTaken = nexus?.LinksWereTaken == true,
            TakesNexusLinks = nexus is null ? null : () => nexus.Links.IsOn,
            ExternalWork = _control is null ? null : new(() => _control.HasInFlightOperations, _control.CancelInFlight, _control.WaitForInFlightAsync),
        };
        _nexus = nexus;
        _model.RestartRequested += Close;
        _model.BringIntoViewRequested += BringIntoView;
        ActualThemeVariantChanged += (_, _) => _model.IsDark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        _model.IsDark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        DataContext = _model;

        ModList.ItemsSource = _model.Rows;
        ModList.Selection = _model.Selection;
        ModList.AddHandler(KeyDownEvent, OnListKeyDown, RoutingStrategies.Tunnel);
        ModList.AddHandler(PointerPressedEvent, (_, _) => ModList.Classes.Remove("keys"), RoutingStrategies.Tunnel);
        SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        AddHandler(DragDrop.DragEnterEvent, OnFilesDragged);
        AddHandler(DragDrop.DragOverEvent, OnFilesDragged);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropOverlay.IsVisible = false);
        AddHandler(DragDrop.DropEvent, OnFilesDropped);
        Activated += async (_, _) => await _model.LookForPurgeAsync();
        InitializeRowDrag();
        InitializeDirection();
        InitializeGroups();
        InitializeTags();
        InitializeLayout();
        InitializeLock();
        InitializeMotion();
    }

    internal MainViewModel Model => _model;

    /// <summary>
    /// A 1080p notebook at 150 % has about 670 units of height. Avalonia centres a taller window with its title bar
    /// above the screen, where nobody can reach it. Only the start size changes; the window can still be maximised.
    /// </summary>
    internal void FitInto(Size workArea)
    {
        const double frame = 16, titleBar = 40;
        var (width, height) = (Math.Max(480, workArea.Width - frame), Math.Max(320, workArea.Height - titleBar));
        MinWidth = Math.Min(MinWidth, width);
        MinHeight = Math.Min(MinHeight, height);
        Width = Math.Min(Width, width);
        Height = Math.Min(Height, height);
    }

    // ---- opening and closing --------------------------------------------------------------------------------

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        WatchSize();
        await _model.StartAsync();
        _control?.Listen();
        _nexus?.Inbox.Open(link => Dispatcher.UIThread.Post(() => OpenLink(link)));
        // Ready for the keyboard, without a focus frame nobody asked for.
        if (!_model.IsLocked && _model.Rows.Count > 0 && FocusManager?.GetFocusedElement() is null or Window) FocusRow(0, NavigationMethod.Pointer);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // Resized a moment ago. Saving it counts as work that closing waits for.
        KeepSize();
        // Windows is shutting down: stop accepting new pipe commands without blocking shutdown; the deployment engine recovers on the next start.
        if (_closeAllowed || e.Cancel) return;
        if (e.CloseReason == WindowCloseReason.OSShutdown)
        {
            _control?.PauseAccepting();
            return;
        }
        // Stop accepting new control pipe requests before checking CanCloseNow so no CLI write can slip in during close.
        // Only sync ManagerState for immediate close when no pipe operation is still in flight; once paused and idle,
        // no further pipe state publication can race with SyncPendingManagerState().
        _control?.PauseAccepting();
        if (!_closing)
        {
            var pipeBusy = _control?.HasInFlightOperations == true;
            if (!pipeBusy) _model.SyncPendingManagerState();
            if (!pipeBusy && _model.CanCloseNow) return;
        }
        e.Cancel = true;
        if (!_closing) _ = CloseWhenDoneAsync();
    }

    private async Task CloseWhenDoneAsync()
    {
        _closing = true;
        try
        {
            if (!await _model.PrepareCloseAsync())
            {
                // The player stays; the new version then comes with the next start.
                if (_model.Updates is { } updates) updates.InstallAfterExit = false;
                return;
            }
            _closeAllowed = true;
            Close();
        }
        finally
        {
            _closing = false;
            if (!_closeAllowed) _control?.ResumeAccepting();
        }
    }

    /// <summary>The player clicked in the browser and has to see what comes of it.</summary>
    private void OpenLink(string link)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        _ = _model.OpenLinkAsync(link);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _control?.Dispose();
        _nexus?.Inbox.Dispose();
        StopRowDrag();
        _model.Dispose();
    }

    // ---- keyboard -------------------------------------------------------------------------------------------

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // These act on the page that is covered.
        if (_model.IsLocked) return;
        if (e is { Key: Key.F, KeyModifiers: KeyModifiers.Control })
        {
            _model.IsDetailFull = false;
            SearchBox.Focus(NavigationMethod.Tab);
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e is { Key: Key.V, KeyModifiers: KeyModifiers.Control } && FocusManager?.GetFocusedElement() is not TextBox)
        {
            // In a text box Ctrl+V pastes text as usual.
            _ = _model.PasteFromClipboardAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && IsDraggingRows)
        {
            StopRowDrag();
            e.Handled = true;
        }
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Escape when _model.SearchText.Length > 0:
                _model.ClearSearchCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape or Key.Down when _model.Rows.Count > 0:
                FocusRow(_model.Selection.SelectedIndex);
                e.Handled = true;
                break;
        }
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (!ModList.Classes.Contains("keys")) ModList.Classes.Add("keys");
        var command = (e.KeyModifiers, e.Key) switch
        {
            (KeyModifiers.None, Key.Space) => _model.ToggleSelectedCommand,
            (KeyModifiers.None, Key.Delete) => _model.RemoveSelectedCommand,
            (KeyModifiers.None, Key.F2) => _model.RenameSelectedCommand,
            (KeyModifiers.None, Key.Escape) when _model.HasSelection => _model.ClearSelectionCommand,
            (KeyModifiers.Alt, Key.Up) => _model.MoveUpCommand,
            (KeyModifiers.Alt, Key.Down) => _model.MoveDownCommand,
            (KeyModifiers.Alt, Key.Home) => _model.MoveToTopCommand,
            (KeyModifiers.Alt, Key.End) => _model.MoveToBottomCommand,
            _ => null,
        };
        if (command is null) return;

        // Tabbing into the list focuses a row without selecting it; Space should still act on the row with the frame.
        if (_model.SelectedCount == 0 && (e.Source as Control)?.DataContext is ModRowViewModel focused) _model.SelectOnly(focused);
        e.Handled = true;
        if (command.CanExecute(null)) command.Execute(null);
    }

    private void FocusRow(int index, NavigationMethod method = NavigationMethod.Directional)
    {
        index = Math.Clamp(index, 0, _model.Rows.Count - 1);
        ModList.ScrollIntoView(index);
        ModList.UpdateLayout();
        ModList.ContainerFromIndex(index)?.Focus(method);
    }

    private void BringIntoView(ModRowViewModel row)
    {
        var index = _model.Rows.IndexOf(row);
        if (index >= 0) FocusRow(index);
    }

    // The box can be typed in, so an answer is taken over when the player is done with it and not with every letter.
    private void OnVoiceClosed(object? sender, EventArgs e) => CommitVoice(sender);

    private void OnVoiceLeft(object? sender, RoutedEventArgs e)
    {
        // Also raised when the focus only goes from the text to the list.
        if (sender is ComboBox { IsDropDownOpen: false, IsKeyboardFocusWithin: false }) CommitVoice(sender);
    }

    private void OnVoiceKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is ComboBox { IsDropDownOpen: false }) CommitVoice(sender);
    }

    private static void CommitVoice(object? sender)
    {
        if (sender is Control { DataContext: VoiceConfigViewModel voice }) _ = voice.CommitAsync();
    }

    private void OnNotesLostFocus(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DetailViewModel detail) _ = detail.SaveNotesAsync();
    }

    // ---- files dropped on the window ------------------------------------------------------------------------

    private void OnFilesDragged(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_model.IsLocked || !e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        var ready = _model.CanEdit;
        e.DragEffects = ready ? DragDropEffects.Copy : DragDropEffects.None;
        (DropTitle.Text, DropHint.Text) = ready
            ? (Tr("松开鼠标，导入这些文件"), Tr("每个压缩包、每个文件夹算一个 Mod。一起拖进来几个 pak，或者文件夹里有压缩包时，会先问你怎么导入。"))
            : _model.State is not null && !_model.HasGame
                ? (Tr("现在还不能导入"), _model.ShowUnreachable ? Tr("现在读不到游戏文件夹。能读到以后，再把文件拖进来。") : Tr("先选择游戏文件夹，再把文件拖进来。"))
                : (Tr("现在还不能导入"), Tr("等当前的操作完成后，再把文件拖进来。"));
        DropOverlay.IsVisible = true;
    }

    private void OnFilesDropped(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        e.Handled = true;
        if (!_model.CanEdit || _model.IsLocked) return;
        var paths = (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        // Explorer waits until this handler returns, so the import starts afterwards.
        if (paths.Count > 0) Dispatcher.UIThread.Post(() => _ = _model.ImportPathsAsync(paths));
    }
}
