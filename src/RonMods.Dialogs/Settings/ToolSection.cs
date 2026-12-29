using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Settings;

/// <summary>What never changes about a tool in the settings.</summary>
/// <param name="Known">The version that was looked at.</param>
/// <param name="IsLatest">The button gets the newest version, whatever it is, and not <paramref name="Known"/>.</param>
/// <param name="AlwaysShowPage">Offer the page also while the download button does the same thing.</param>
internal sealed record ToolWords(string Name, string Title, string PageText, string FileName, string Page, string Downloading, string Known, bool IsLatest = false, bool AlwaysShowPage = false);

/// <summary>One tool in the settings that some mods need besides UE4SS: what is there of it, getting it and removing it.</summary>
public sealed partial class ToolSection : ObservableObject
{
    private readonly SettingsViewModel _settings;
    private readonly ToolWords _words;
    private readonly Func<IProgress<OperationProgress>?, CancellationToken, Task<ModPackage?>> _download;
    private readonly Func<Task> _remove;
    private readonly Func<string> _lost;
    private readonly Func<CancellationToken, Task<ToolRelease>>? _find;
    private string? _version;
    private bool _otherTool;
    private bool _downloadFailed;

    /// <param name="lost">What stops working when it is removed; empty when nothing does.</param>
    /// <param name="find">Asks for the newest version; null for a tool that comes in one version only.</param>
    internal ToolSection(SettingsViewModel settings, ToolWords words, Func<IProgress<OperationProgress>?, CancellationToken, Task<ModPackage?>> download, Func<Task> remove, Func<string> lost, Func<CancellationToken, Task<ToolRelease>>? find = null)
    {
        (_settings, _words, _download, _remove, _lost, _find) = (settings, words, download, remove, lost, find);
        _downloadText = Trf($"下载 {words.Name}");
    }

    public string Title => _words.Title;
    public string PageText => _words.PageText;
    public string PageLabel => Trf($"打开 {_words.Name} 下载页");
    public string CheckLabel => Trf($"检查 {_words.Name} 最新版");
    public string RemoveLabel => Trf($"移除 {_words.Name}");

    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private string _note = string.Empty;

    /// <summary>Something in enabled mods does nothing without it.</summary>
    [ObservableProperty] private bool _needsAttention;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private bool _hasOwn;

    [ObservableProperty] private string _downloadText;

    /// <summary>Pointless while the checked one (or a newer one, for a tool that comes in its newest version) is there, or something in the game keeps ours out.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPage))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    private bool _canDownload;

    /// <summary>With a copy of ours that could be exchanged. Without one the download gets the newest anyway.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    private bool _canCheck;

    /// <summary>What there was when the player asked in this window. From then on it counts instead of the version this program knows.</summary>
    internal ToolRelease? Latest { get; private set; }

    /// <summary>As for UE4SS: the other way when a download failed, or when there is nothing to download here. No file helps while another tool is in the way.</summary>
    public bool ShowPage => _settings.CanOpenPages && !_otherTool && (_words.AlwaysShowPage || !CanDownload || _downloadFailed);

    public InlineMessage Message { get; } = new();

    /// <param name="own">Our copy in the library.</param>
    /// <param name="canUseOwn">There is a game, and nothing else in it that keeps ours out.</param>
    internal void Show(ModPackage? own, bool canUseOwn, bool otherTool, (string Text, string Note, bool Attention) line, bool isIncomplete = false)
    {
        _otherTool = otherTool;
        HasOwn = own is not null;
        _version = own?.Version;
        CanCheck = _find is not null && canUseOwn && HasOwn;
        DownloadText = own is null || isIncomplete ? Trf($"下载 {_words.Name}") : _words.IsLatest ? Tr("换成 GitHub 最新") : Trf($"换成核对过的 {_words.Known}");
        CanDownload = canUseOwn && (isIncomplete || (_words.IsLatest ? ToolVersions.MayBeOlder(own?.Version, Latest?.Version ?? _words.Known) : own?.Version != _words.Known));
        OnPropertyChanged(nameof(ShowPage));
        (Text, Note, NeedsAttention) = line;
    }

    /// <summary>The settings began or ended something; one thing at a time.</summary>
    internal void NotifyIdle()
    {
        DownloadCommand.NotifyCanExecuteChanged();
        CheckCommand.NotifyCanExecuteChanged();
        OpenPageCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
    }

    private bool IsIdle() => _settings.IsIdle;
    private bool MayDownload() => _settings.IsIdle && CanDownload;
    private bool MayCheck() => _settings.IsIdle && CanCheck;
    private bool MayRemove() => _settings.IsIdle && HasOwn;

    [RelayCommand(CanExecute = nameof(MayDownload))]
    private Task DownloadAsync() => _settings.DownloadToolAsync(Message, _words.Downloading, _download, failed =>
    {
        _downloadFailed = failed;
        OnPropertyChanged(nameof(ShowPage));
    }, loader => Trf($"{_words.Name} {Format.Ue4ssVersion(loader.Version)} 已就绪。有启用的 Mod 需要它时，点“应用”会一起装进游戏。"));

    [RelayCommand(CanExecute = nameof(MayCheck))]
    private Task CheckAsync() => _settings.CheckLatestAsync(Message, _words.Name, () => _version, _find!, release => Latest = release);

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task OpenPageAsync() => _settings.OpenToolPageAsync(Message, _words.Page, _words.FileName);

    [RelayCommand(CanExecute = nameof(MayRemove))]
    private Task RemoveAsync() =>
        _settings.RemoveToolAsync(Message, RemoveLabel, Trf($"要从 Mod 库里移除 {_words.Name} 吗？\n\n{_lost()}以后要用，得重新下载。"), _remove);
}
