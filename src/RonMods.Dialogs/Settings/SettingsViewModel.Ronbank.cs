using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Settings;

// ronbank, which plays the sounds that mods add.
public sealed partial class SettingsViewModel
{
    [ObservableProperty] private string _ronbankText = string.Empty;
    [ObservableProperty] private string _ronbankNote = string.Empty;

    /// <summary>Sounds of enabled mods stay silent.</summary>
    [ObservableProperty] private bool _ronbankNeedsAttention;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveRonbankCommand))]
    private bool _hasOwnRonbank;

    [ObservableProperty] private string _downloadRonbankText = Tr("下载 ronbank");

    /// <summary>Pointless while the checked one is there, or something in the game keeps ours out.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRonbankPage))]
    [NotifyCanExecuteChangedFor(nameof(DownloadRonbankCommand))]
    private bool _canDownloadRonbank;

    /// <summary>As for UE4SS: the other way when a download failed, or when there is nothing to download here. No file helps while another tool is in the way.</summary>
    public bool ShowRonbankPage => _host.CanOpenPages && _manager.State?.Ronbank.Game != RonbankFound.OtherTool && (!CanDownloadRonbank || _ronbankDownloadFailed);
    private bool _ronbankDownloadFailed;

    public InlineMessage RonbankMessage { get; } = new();

    private void LoadRonbank(ManagerState? state)
    {
        var status = state?.Ronbank ?? RonbankStatus.None;
        var known = RonbankPaths.KnownReleases[0].Version;
        HasOwnRonbank = status.Loader is not null;
        DownloadRonbankText = status.Loader is null ? Tr("下载 ronbank") : Trf($"换成核对过的 {known}");
        CanDownloadRonbank = state is not null && status.Loader?.Version != known && status.Game is RonbankFound.None or RonbankFound.Managed;
        OnPropertyChanged(nameof(ShowRonbankPage));
        (RonbankText, RonbankNote, RonbankNeedsAttention) = Describe(status);
    }

    internal static (string Text, string Note, bool Attention) Describe(RonbankStatus status)
    {
        var needed = status.NeededBy > 0;
        var mods = Trf($"{Format.Count(status.NeededBy)} 个启用的 mod ");
        return (status.Game, status.Loader) switch
        {
            (RonbankFound.OtherTool, _) => (Tr("ronbank 用不了"),
                Append(Tr("游戏里的 dsound.dll 是别的工具的，ronbank 要用同一个位置，不能同时装。"), needed ? Trf($"{mods}新增的声音不会播放，别的部分不受影响。") : string.Empty), needed),
            (RonbankFound.ByHand, _) => (Tr("游戏里有手动装的 ronbank"),
                Trf($"{(needed ? Trf($"{mods}在用它。") : Tr("现在没有启用的 mod 需要它。"))}本工具直接用它，不会改动它。"), false),
            (_, { } loader) => (Trf($"ronbank {Format.Ue4ssVersion(loader.Version)}，已就绪，由本工具管理"),
                needed ? Trf($"{mods}需要它，应用时会一起装进游戏。") : Tr("现在没有启用的 mod 需要它，所以不会装进游戏。"), false),
            (RonbankFound.Managed, _) => (Tr("ronbank 已经移除"), Tr("下次点“应用”时从游戏里取出。需要它的 mod 还在，只是新增的声音不会播放。"), needed),
            _ => (Tr("还没有 ronbank"),
                Append(needed ? Trf($"{mods}需要它，现在听不到它们新增的声音。") : Tr("只有新增声音的 mod 需要它，没有这类 mod 就不用管。"),
                    Trf($"要用的话，点“下载 ronbank”，或者自己下载 {RonbankPaths.DownloadName}，不用解压，直接拖进主窗口。")), needed),
        };
    }

    private bool MayDownloadRonbank() => IsIdle && CanDownloadRonbank;

    [RelayCommand(CanExecute = nameof(MayDownloadRonbank))]
    private Task DownloadRonbankAsync() => DownloadToolAsync(RonbankMessage, Tr("正在从 GitHub 下载 ronbank（约 150 KB）…"), _manager.DownloadRonbankAsync, failed =>
    {
        _ronbankDownloadFailed = failed;
        OnPropertyChanged(nameof(ShowRonbankPage));
    }, loader => Trf($"ronbank {Format.Ue4ssVersion(loader.Version)} 已就绪。有启用的 mod 需要它时，点“应用”会一起装进游戏。"));

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task OpenRonbankPageAsync() => OpenToolPageAsync(RonbankMessage, RonbankPaths.DownloadPage, RonbankPaths.DownloadName);

    private bool CanRemoveRonbank() => IsIdle && HasOwnRonbank;

    [RelayCommand(CanExecute = nameof(CanRemoveRonbank))]
    private Task RemoveRonbankAsync()
    {
        var needed = _manager.State?.Ronbank is { Game: RonbankFound.None or RonbankFound.Managed, NeededBy: > 0 and var count }
            ? Trf($"有 {Format.Count(count)} 个启用的 mod 需要它。下次应用后，这些 mod 新增的声音不会播放，别的部分不受影响。\n") : string.Empty;
        return RemoveToolAsync(RonbankMessage, Tr("移除 ronbank"), Trf($"要从 mod 库里移除 ronbank 吗？\n\n{needed}以后要用，得重新下载。"), _manager.RemoveRonbankAsync);
    }
}
