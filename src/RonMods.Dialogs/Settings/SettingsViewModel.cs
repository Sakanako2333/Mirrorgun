using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Settings;

/// <summary>What the settings need from a window. Tests replace it.</summary>
public interface ISettingsHost
{
    /// <summary>Null when cancelled.</summary>
    Task<string?> PickFolderAsync(string title, string? startFolder);

    /// <summary>False when the folder does not exist or could not be opened.</summary>
    Task<bool> OpenFolderAsync(string folder);

    /// <summary>For things that take something away.</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    bool CanOpenPages { get; }

    /// <summary>False when the browser could not be opened.</summary>
    Task<bool> OpenPageAsync(Uri page);

    /// <summary>Returns when the player has closed the full reset dialog.</summary>
    Task ShowFullResetAsync();
}

/// <param name="Code">Null = the language of Windows.</param>
public sealed record LanguageChoice(string? Code, string Name);

/// <param name="Code">As in <see cref="AppSettings.Theme"/>.</param>
public sealed record ThemeOption(string? Code, string Name);

/// <param name="Code">As in <see cref="AppSettings.GitHubMirrorMode"/>.</param>
public sealed record GitHubMirrorOption(string? Code, string Name);

/// <summary>The result of the last action, shown next to the control that caused it.</summary>
public sealed partial class InlineMessage : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasText))]
    private string _text = string.Empty;

    [ObservableProperty]
    private Tone _tone;

    public bool HasText => Text.Length > 0;

    public void Set(Tone tone, string text) => (Tone, Text) = (tone, text);

    public void Clear() => Set(Tone.None, string.Empty);
}

/// <summary>Every change is saved at once through the manager; a failure is shown inline and the old value stays.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    public static string RestoreTitle => Tr("移除所有 Mod");
    public static string RestoreMessage =>
        Tr("要移除所有 Mod 吗？\n\n所有 Mod 会从游戏里移除，被替换的游戏原文件会放回原位。Mod 库保留。\n之后会切换到空方案“") + IModManager.VanillaProfileName + Tr("”（名字被占用时叫“") + IModManager.VanillaProfileName + Tr(" 2”），原来的方案不变，切回去就能重新启用。");

    private readonly IModManager _manager;
    private readonly ISettingsHost _host;
    private readonly INexusLinks? _links;
    private CancellationTokenSource? _restoring;
    private bool _loading;
    private string? _unreachable;

    /// <param name="links">Null = without the switch for downloads from Nexus.</param>
    /// <param name="logs">Null = without the button that clears them.</param>
    public SettingsViewModel(IModManager manager, ISettingsHost host, INexusLinks? links = null, IProgramLogs? logs = null)
    {
        _links = links;
        _logs = logs;
        _manager = manager;
        _host = host;
        Ronbank = CreateRonbank();
        ReShade = CreateReShade();
        Load();
    }

    // ---- values ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGame), nameof(GameText), nameof(CanDetect))]
    [NotifyCanExecuteChangedFor(nameof(OpenGameCommand), nameof(RestoreCommand), nameof(DetectGameCommand), nameof(FullResetCommand))]
    private string? _gameFolder;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenLibraryCommand))]
    private string _libraryFolder = string.Empty;

    [ObservableProperty]
    private bool _enableAfterImport;

    [ObservableProperty]
    private bool _autoUpdate;

    [ObservableProperty]
    private bool _autoCheckMods;

    [ObservableProperty]
    private LanguageChoice? _selectedLanguage;

    public bool HasGame => GameFolder is not null;
    public string GameText => GameFolder ?? (_unreachable is null
        ? Tr("还没有找到游戏。可以自动查找，或手动选择“Ready Or Not”文件夹。")
        : Trf($"现在读不到游戏文件夹，可能是硬盘没有接好：\n{_unreachable}\n接好后点“重试”。游戏换了地方，就点“更改”。"));
    public string DetectText => _unreachable is null ? Tr("自动查找") : Tr("重试");

    /// <summary>
    /// Looking again only makes sense while there is no game. The manager has no way to look for another copy
    /// without first forgetting the current one, which could leave installed mods behind.
    /// </summary>
    public bool CanDetect => !HasGame;

    // ---- messages ----

    public InlineMessage GameMessage { get; } = new();
    public InlineMessage LibraryMessage { get; } = new();
    public InlineMessage ImportMessage { get; } = new();
    public InlineMessage RestoreResult { get; } = new();

    public InlineMessage LanguageMessage { get; } = new();
    public InlineMessage ThemeMessage { get; } = new();
    public InlineMessage GitHubMirrorMessage { get; } = new();

    // ---- activity ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(ChangeGameCommand), nameof(DetectGameCommand), nameof(OpenGameCommand),
        nameof(ChangeLibraryCommand), nameof(OpenLibraryCommand), nameof(RestoreCommand), nameof(CloseCommand),
        nameof(FullResetCommand), nameof(PutBackCommand), nameof(OpenSetAsideCommand), nameof(DeleteSetAsideCommand), nameof(ClearLogsCommand),
        nameof(OpenUe4ssPageCommand), nameof(DownloadUe4ssCommand), nameof(CheckUe4ssCommand), nameof(RemoveUe4ssCommand),
        nameof(OpenPlayerFilesCommand), nameof(DeletePlayerFilesCommand), nameof(SaveCustomMirrorCommand))]
    private bool _isBusy;

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelRestoreCommand))]
    private bool _isRestoring;

    /// <summary>Files are on their way back into the game; the window stays until that has ended.</summary>
    [ObservableProperty]
    private bool _isPuttingBack;

    [ObservableProperty]
    private string _progressText = string.Empty;

    /// <summary>0 to 100.</summary>
    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private bool _isProgressUnknown = true;

    public event Action? CloseRequested;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void Close() => CloseRequested?.Invoke();

    // ---- game folder ----

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task ChangeGameAsync() => RunAsync(GameMessage, async () =>
    {
        var folder = await _host.PickFolderAsync(Tr("选择游戏文件夹（Ready Or Not）"), GameFolder);
        if (folder is null) return;
        await WriteAsync(() => _manager.SetGameFolderAsync(folder));
        Load();
        GameMessage.Set(Tone.Success, Tr("已更改游戏文件夹。"));
    });

    [RelayCommand(CanExecute = nameof(CanRunDetect))]
    private Task DetectGameAsync() => RunAsync(GameMessage, async () =>
    {
        var retrying = _unreachable is not null;
        GameMessage.Set(Tone.Info, retrying ? Tr("正在重新读取……") : Tr("正在 Steam 的各个库里查找……"));
        // StartAsync is the only documented call that looks through the Steam libraries.
        await _manager.StartAsync(CancellationToken.None);
        Load();
        if (HasGame) GameMessage.Set(Tone.Success, Tr("已找到游戏。"));
        else if (_unreachable is not null) GameMessage.Set(Tone.Warning, Tr("还是读不到这个文件夹。"));
        else GameMessage.Set(Tone.Warning, Tr("没有在 Steam 的库里找到 Ready or Not。请确认游戏已经安装，或点“更改”手动选择文件夹。"));
    });

    private bool CanRunDetect() => IsIdle && CanDetect;

    [RelayCommand(CanExecute = nameof(CanUseGame))]
    private Task OpenGameAsync() => OpenAsync(GameFolder, GameMessage);

    private bool CanUseGame() => IsIdle && HasGame;

    // ---- library folder ----

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task ChangeLibraryAsync() => RunAsync(LibraryMessage, async () =>
    {
        var folder = await _host.PickFolderAsync(Tr("选择 Mod 库文件夹"), LibraryFolder);
        if (folder is null || _manager.State is null) return;
        await SaveAsync(s => s with { LibraryRoot = folder });
        Load();
        // The library never mixes with other things: in a folder that is in use it gets a folder of its own.
        LibraryMessage.Set(Tone.Success, SameFolder(folder, LibraryFolder)
            ? Tr("已更改 Mod 库文件夹。")
            : Trf($"已更改。Mod 库放在你选的文件夹里面单独的一个文件夹：\n{LibraryFolder}"));
    });

    [RelayCommand(CanExecute = nameof(CanOpenLibrary))]
    private Task OpenLibraryAsync() => OpenAsync(LibraryFolder, LibraryMessage);

    private bool CanOpenLibrary() => IsIdle && LibraryFolder.Length > 0;

    // ---- options ----

    partial void OnEnableAfterImportChanged(bool value)
    {
        if (!_loading) _ = SaveEnableAfterImportAsync(value);
    }

    private Task SaveEnableAfterImportAsync(bool value) => RunAsync(ImportMessage, async () =>
    {
        if (_manager.State is not null) await SaveAsync(s => s with { EnableAfterImport = value });
    });

    public bool HasNexusLinks => _links is not null;

    /// <summary>Windows remembers it and not the settings, because another program can change it.</summary>
    [ObservableProperty]
    private bool _takesNexusLinks;

    partial void OnTakesNexusLinksChanged(bool value)
    {
        if (_loading || _links is not { } links) return;
        _ = RunAsync(ImportMessage, () =>
        {
            if (value) links.TurnOn();
            else links.TurnOff();
            return Task.CompletedTask;
        });
    }

    partial void OnAutoUpdateChanged(bool value)
    {
        if (!_loading) _ = SaveAutoUpdateAsync(value);
    }

    private Task SaveAutoUpdateAsync(bool value) => RunAsync(UpdateMessage, async () =>
    {
        if (_manager.State is not null) await SaveAsync(s => s with { AutoUpdate = value });
    });

    partial void OnAutoCheckModsChanged(bool value)
    {
        if (!_loading) _ = RunAsync(UpdateMessage, async () =>
        {
            if (_manager.State is not null) await SaveAsync(s => s with { AutoCheckMods = value });
        });
    }

    public InlineMessage UpdateMessage { get; } = new();

    public IReadOnlyList<GitHubMirrorOption> GitHubMirrorModes { get; } =
    [
        new(null, Tr("自动（GitHub 直连优先，失败自动切镜像）")),
        new(GitHubMirrors.MirrorFirstCode, Tr("镜像优先（失败回退 GitHub 直连）")),
        new(GitHubMirrors.DirectOnlyCode, Tr("仅 GitHub 直连（不使用镜像）")),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCustomMirror))]
    private GitHubMirrorOption? _selectedGitHubMirrorMode;

    [ObservableProperty]
    private string _customMirrorUrl = string.Empty;

    public bool ShowCustomMirror => SelectedGitHubMirrorMode?.Code != GitHubMirrors.DirectOnlyCode;

    partial void OnSelectedGitHubMirrorModeChanged(GitHubMirrorOption? value)
    {
        if (!_loading && value is not null) _ = RunAsync(GitHubMirrorMessage, async () =>
        {
            if (_manager.State is not null) await SaveAsync(s => s with { GitHubMirrorMode = value.Code });
        });
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task SaveCustomMirrorAsync() => RunAsync(GitHubMirrorMessage, async () =>
    {
        if (_manager.State is null) return;
        if (!GitHubMirrors.TryNormalizeMirror(CustomMirrorUrl, out var normalized, out var error))
        {
            GitHubMirrorMessage.Set(Tone.Danger, error!);
            return;
        }
        await SaveAsync(s => s with { GitHubMirrorUrl = normalized });
        _loading = true;
        try { CustomMirrorUrl = normalized ?? string.Empty; }
        finally { _loading = false; }
        GitHubMirrorMessage.Set(Tone.Success, normalized is null
            ? Tr("已清空自定义镜像地址，将使用内置镜像。")
            : Tr("已保存自定义镜像地址。"));
    });

    /// <summary>Readable for somebody who does not understand the current language.</summary>
    public string LanguageTitle => IsEnglish ? "Language / 语言" : "语言 / Language"; // zh only

    public IReadOnlyList<LanguageChoice> Languages { get; } =
    [
        new(null, IsEnglish ? "Same as Windows / 跟随 Windows" : "跟随 Windows / Same as Windows"), // zh only
        new(Chinese, "简体中文"), // zh only
        new(EnglishCode, "English"),
    ];

    public IReadOnlyList<ThemeOption> Themes { get; } = [new(null, Tr("跟随 Windows")), new("light", Tr("浅色")), new("dark", Tr("深色"))];

    [ObservableProperty] private ThemeOption? _selectedTheme;

    partial void OnSelectedThemeChanged(ThemeOption? value)
    {
        if (!_loading && value is not null) _ = RunAsync(ThemeMessage, async () =>
        {
            if (_manager.State is not null) await SaveAsync(s => s with { Theme = value.Code });
        });
    }

    partial void OnSelectedLanguageChanged(LanguageChoice? value)
    {
        if (!_loading && value is not null) _ = SaveLanguageAsync(value);
    }

    private Task SaveLanguageAsync(LanguageChoice choice) => RunAsync(LanguageMessage, async () =>
    {
        if (_manager.State is null) return;
        await SaveAsync(s => s with { Language = choice.Code });
        if ((choice.Code ?? FromSystem) == (IsEnglish ? EnglishCode : Chinese)) return;
        LanguageMessage.Set(Tone.Info, "重新打开 Mirrorgun 后生效。 / Restart Mirrorgun to change the language."); // zh only
    });

    private static bool SameFolder(string a, string b) =>
        string.Equals(a.Replace('/', '\\').TrimEnd('\\'), b.Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // ---- full reset ----

    [RelayCommand(CanExecute = nameof(CanUseGame))]
    private Task FullResetAsync() => RunAsync(RestoreResult, async () =>
    {
        await _host.ShowFullResetAsync();
        Load();
    });

    /// <summary>What the last operation had to say, and what it brought to light. The same text as the time before is news too: it was tried again, and it is still so.</summary>
    private List<string> NewsSince(IReadOnlySet<string> before) => _manager.State is { } state ? [.. state.Notices.Where(n => !before.Contains(n) || state.OperationNotices.Contains(n))] : [];

    // ---- restore ----

    [RelayCommand(CanExecute = nameof(CanUseGame))]
    private Task RestoreAsync() => RunAsync(RestoreResult, async () =>
    {
        if (!await _host.ConfirmAsync(RestoreTitle, _manager.State?.RestoreWarning is { } warning ? $"{RestoreMessage}\n\n{warning}" : RestoreMessage, Tr("移除"))) return;
        var noticesBefore = _manager.State?.Notices.ToHashSet() ?? [];
        using var cancel = _restoring = new CancellationTokenSource();
        ProgressText = Tr("正在准备……");
        ProgressValue = 0;
        IsProgressUnknown = true;
        IsRestoring = true;
        try
        {
            await _manager.RestoreAllAsync(new Progress<OperationProgress>(Report), cancel.Token);
            // That the profile was switched is part of the good news, not something to watch out for.
            var profile = _manager.State?.ActiveProfile.Name ?? string.Empty;
            var news = NewsSince(noticesBefore).Where(n => !n.Contains(Trf($"方案“{profile}”"))).ToList();
            var switched = profile.StartsWith(IModManager.VanillaProfileName, StringComparison.Ordinal)
                ? Trf($"现在用的是方案“{profile}”，切回原来的方案就能重新启用 Mod。") : string.Empty;
            var done = Trf($"已完成：Mod 已经从游戏里移除，游戏原文件已经放回，Mod 库没有变化。{switched}");
            if (_manager.State is { KeptInGame.Count: > 0 }) RestoreResult.Set(Tone.Warning, Trf($"能取出的都已经从游戏里取出，有的移不走：\n{string.Join("\n", news)}"));
            else if (news.Count == 0) RestoreResult.Set(Tone.Success, done);
            else RestoreResult.Set(Tone.Warning, Trf($"Mod 已经移除，但有需要留意的情况：\n{string.Join("\n", news)}"));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            RestoreResult.Set(Tone.Warning, Tr("已取消，没有全部移除。需要时可以再做一次。"));
        }
        finally
        {
            _restoring = null;
            IsRestoring = false;
        }
        Load();
    });

    [RelayCommand(CanExecute = nameof(IsRestoring))]
    private void CancelRestore()
    {
        _restoring?.Cancel();
        ProgressText = Tr("正在取消……");
    }

    private void Report(OperationProgress progress)
    {
        // Reports are queued; one can arrive after the work has ended or was cancelled.
        if (_restoring is not { IsCancellationRequested: false }) return;
        ProgressText = progress.Total > 0
            ? Trf($"{progress.Message}（{Format.Count(progress.Done)} / {Format.Count(progress.Total)}）")
            : progress.Message;
        IsProgressUnknown = progress.Total <= 0;
        ProgressValue = progress.Total > 0 ? Math.Clamp(100d * progress.Done / progress.Total, 0, 100) : 0;
    }

    // ---- shared ----

    private async Task OpenAsync(string? folder, InlineMessage message)
    {
        if (string.IsNullOrEmpty(folder)) return;
        message.Clear();
        if (!await _host.OpenFolderAsync(folder)) message.Set(Tone.Warning, Tr("没能打开这个文件夹，它可能还不存在，或已经被移走。"));
    }

    /// <summary>
    /// Something short is being written that must not be cut off: the window stays until it is done. A download can take
    /// very long and does not hold it.
    /// </summary>
    public bool IsWriting { get; private set; }

    /// <summary>The last thing done here did not work, and the window says why.</summary>
    public bool HasFailed { get; private set; }

    private async Task WriteAsync(Func<Task> write)
    {
        IsWriting = true;
        try { await write(); }
        finally { IsWriting = false; }
    }

    private Task SaveAsync(Func<AppSettings, AppSettings> change) => WriteAsync(() => _manager.UpdateSettingsAsync(change));

    private async Task RunAsync(InlineMessage message, Func<Task> action)
    {
        if (IsBusy)
        {
            Load();
            return;
        }
        IsBusy = true;
        HasFailed = false;
        message.Clear();
        try
        {
            await action();
        }
        catch (ManagerException e)
        {
            HasFailed = true;
            Load();
            message.Set(Tone.Danger, e.Message);
        }
        catch (Exception e)
        {
            HasFailed = true;
            // Commands have no caller that could handle this; an unhandled one would end the program.
            Load();
            message.Set(Tone.Danger, Trf($"出现了意外的问题，这次操作没有完成：{e.Message}"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Shows what the manager really has, also after a failed change.</summary>
    private void Load()
    {
        _loading = true;
        try
        {
            var state = _manager.State;
            _unreachable = state?.Game is null ? state?.UnreachableGameFolder : null;
            GameFolder = state?.Game?.RootPath;
            OnPropertyChanged(nameof(GameText));
            OnPropertyChanged(nameof(DetectText));
            SelectedTheme = Themes.FirstOrDefault(t => t.Code == state?.Settings.Theme) ?? Themes[0];
            SelectedLanguage = Languages.FirstOrDefault(l => l.Code == state?.Settings.Language) ?? Languages[0];
            LoadKept(state);
            LoadUe4ss(state);
            LoadTools(state);
            LibraryFolder = state?.LibraryRoot ?? string.Empty;
            EnableAfterImport = state?.Settings.EnableAfterImport ?? true;
            AutoUpdate = state?.Settings.AutoUpdate ?? true;
            AutoCheckMods = state?.Settings.AutoCheckMods ?? true;
            var mirrorCode = GitHubMirrors.ToCode(GitHubMirrors.ParseMode(state?.Settings.GitHubMirrorMode));
            SelectedGitHubMirrorMode = GitHubMirrorModes.FirstOrDefault(m => m.Code == mirrorCode) ?? GitHubMirrorModes[0];
            CustomMirrorUrl = state?.Settings.GitHubMirrorUrl ?? string.Empty;
            TakesNexusLinks = _links?.IsOn == true;
        }
        finally
        {
            _loading = false;
        }
    }
}
