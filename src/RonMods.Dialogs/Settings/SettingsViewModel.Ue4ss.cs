using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs.Shell;

namespace RonMods.Dialogs.Settings;

/// <summary>The player's own versions of the files of one script folder, kept outside the game.</summary>
public sealed class PlayerFilesRow(StoredPlayerFiles stored)
{
    public string Folder { get; } = stored.Folder;
    public string Name { get; } = Format.KeptFolder(stored.Folder);
    public string Location { get; } = stored.Location;
    public int Count { get; } = stored.Files.Count;
    public string Detail { get; } = $"{Format.Files(stored.Files.Count)} · {Format.Size(stored.TotalSize)}";
    public string FilesTip { get; } = string.Join('\n', stored.Files.Take(12).Select(f => f.Replace('/', '\\')))
        + (stored.Files.Count > 12 ? Trf($"\n……共 {Format.Files(stored.Files.Count)}") : string.Empty);
}

// UE4SS, and the script settings that belong to the player.
public sealed partial class SettingsViewModel
{
    [ObservableProperty] private string _ue4ssText = string.Empty;
    [ObservableProperty] private string _ue4ssNote = string.Empty;

    /// <summary>Script mods are waiting, or the UE4SS in the game cannot work.</summary>
    [ObservableProperty] private bool _ue4ssNeedsAttention;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveUe4ssCommand))]
    private bool _hasOwnUe4ss;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlayerFiles))]
    private IReadOnlyList<PlayerFilesRow> _playerFiles = [];

    public bool HasPlayerFiles => PlayerFiles.Count > 0;
    [ObservableProperty] private string _downloadUe4ssText = Tr("下载 UE4SS");

    /// <summary>Also offered to replace one that came with a mod or is older. Nothing to download while the official one is there or the game has a good one of its own.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUe4ssPage))]
    [NotifyCanExecuteChangedFor(nameof(DownloadUe4ssCommand))]
    private bool _canDownloadUe4ss;

    /// <summary>One button at a time; the page is also offered when a download failed.</summary>
    public bool ShowUe4ssPage => _host.CanOpenPages && (!CanDownloadUe4ss || _downloadFailed);
    private bool _downloadFailed;

    public InlineMessage Ue4ssMessage { get; } = new();

    /// <summary>Stands outside the list, because the last entry takes the list with it.</summary>
    public InlineMessage PlayerFilesMessage { get; } = new();

    private void LoadUe4ss(ManagerState? state)
    {
        var status = state?.Ue4ss ?? Ue4ssStatus.None;
        HasOwnUe4ss = status.Loader is not null;
        DownloadUe4ssText = status.Loader is null ? Tr("下载 UE4SS") : Trf($"换成官方的 {Ue4ssPaths.KnownReleases[0].Version}");
        CanDownloadUe4ss = state is not null && status.Loader?.Version != Ue4ssPaths.KnownReleases[0].Version && (status.Game.Owner is Ue4ssOwner.None or Ue4ssOwner.Managed || status.CanTakeOver);
        (Ue4ssText, Ue4ssNote, Ue4ssNeedsAttention) = Describe(status);
        PlayerFiles = state?.StoredPlayerFiles.Where(s => s.Files.Count > 0).OrderBy(s => s.Folder, StringComparer.OrdinalIgnoreCase).Select(s => new PlayerFilesRow(s)).ToList() ?? [];
    }

    internal static (string Text, string Note, bool Attention) Describe(Ue4ssStatus status)
    {
        var game = status.Game;
        var mods = Trf($"{Format.Count(status.NeededBy)} 个启用的 mod ");
        var foreign = game.Owner is Ue4ssOwner.ByHand or Ue4ssOwner.Vortex;
        var by = game.Owner == Ue4ssOwner.Vortex ? Tr("由 Vortex 安装") : Tr("手动安装");

        if (game.Problem == Ue4ssProblem.ProxyOfOtherTool)
            return (Tr("UE4SS 用不了"), Tr("游戏里的 dwmapi.dll 是别的工具放的，UE4SS 也要用这个文件，不能同时装。脚本 mod 先不会装进游戏。"), true);
        // Missing files of our own copy are simply put back by the next apply.
        if (game.Problem != Ue4ssProblem.None && (foreign || game.Problem != Ue4ssProblem.Incomplete))
        {
            var what = game.Problem switch
            {
                Ue4ssProblem.BothLayouts => Tr("游戏里有两套 UE4SS，新旧位置各一套。"),
                Ue4ssProblem.Incomplete => Tr("游戏里的 UE4SS 缺少文件，也可能是被杀毒软件隔离了。"),
                _ => Tr("游戏里的 UE4SS 新旧文件混在一起，启动不了。"),
            };
            var advice = game.Owner == Ue4ssOwner.Vortex ? Tr("它是 Vortex 装的，请在 Vortex 里清除部署。") : Tr("在列表里选中需要它的 mod，可以看到怎么处理。");
            return (Tr("游戏里的 UE4SS 有问题"), Trf($"{what}脚本 mod 先不会装进游戏。{advice}"), true);
        }
        if (foreign)
        {
            return (Trf($"UE4SS {Format.Ue4ssVersion(game.Version)}，{by}"),
                Trf($"{(status.NeededBy > 0 ? Trf($"{mods}在用它。") : Tr("现在没有启用的 mod 需要它。"))}本工具直接用它，不会改动它。"), false);
        }
        if (status.Loader is { } loader)
        {
            return (Trf($"UE4SS {Format.Ue4ssVersion(loader.Version)}，已就绪，由本工具管理"),
                status.NeededBy > 0 ? Trf($"{mods}需要它，应用时会一起装进游戏。") : Tr("现在没有启用的 mod 需要它，所以不会装进游戏。"), false);
        }
        if (game.Owner == Ue4ssOwner.Managed)
            return (Tr("UE4SS 已经移除"), Tr("下次点“应用”时从游戏里取出。脚本 mod 也会一起取出，要用时需要重新下载。"), status.NeededBy > 0);
        return (Tr("还没有 UE4SS"),
            (status.NeededBy > 0 ? Trf($"{mods}需要它，现在都没有装进游戏。") : Tr("只有脚本 mod 需要它，没有这类 mod 就不用管。"))
            + Trf($"要用的话，点“下载 UE4SS”，或者自己下载 {Ue4ssZip}，不用解压，直接拖进主窗口。"), status.NeededBy > 0);
    }

    private static string Ue4ssZip => Ue4ssPaths.DownloadName;

    private bool MayDownloadUe4ss() => IsIdle && CanDownloadUe4ss;

    [RelayCommand(CanExecute = nameof(MayDownloadUe4ss))]
    private Task DownloadUe4ssAsync() => DownloadToolAsync(Ue4ssMessage, Tr("正在从 GitHub 下载 UE4SS（约 9 MB）…"), _manager.DownloadUe4ssAsync, failed =>
    {
        _downloadFailed = failed;
        OnPropertyChanged(nameof(ShowUe4ssPage));
    }, loader => Trf($"UE4SS {Format.Ue4ssVersion(loader.Version)} 已就绪。有启用的 mod 需要它时，点“应用”会一起装进游戏。"));

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private Task OpenUe4ssPageAsync() => OpenToolPageAsync(Ue4ssMessage, Ue4ssPaths.DownloadPage, Ue4ssZip);

    private bool CanRemoveUe4ss() => IsIdle && HasOwnUe4ss;

    [RelayCommand(CanExecute = nameof(CanRemoveUe4ss))]
    private Task RemoveUe4ssAsync()
    {
        var needed = _manager.State?.Ue4ss is { Game.Owner: Ue4ssOwner.None or Ue4ssOwner.Managed, NeededBy: > 0 and var count }
            ? Trf($"有 {Format.Count(count)} 个启用的 mod 需要它。下次应用时，这些 mod 会整个从游戏里取出，再有 UE4SS 时才会装回去。\n") : string.Empty;
        return RemoveToolAsync(Ue4ssMessage, Tr("移除 UE4SS"), Trf($"要从 mod 库里移除 UE4SS 吗？\n\n{needed}以后要用，得重新下载。"), _manager.RemoveUe4ssAsync);
    }

    // ---- the same for UE4SS, ronbank and ReShade ----

    /// <param name="report">Whether it failed; then the page in the browser is offered as well.</param>
    internal Task DownloadToolAsync(InlineMessage message, string text, Func<IProgress<OperationProgress>?, CancellationToken, Task<ModPackage>> download, Action<bool> report, Func<ModPackage, string> done) =>
        RunAsync(message, async () =>
        {
            message.Set(Tone.Info, text);
            ModPackage loader;
            try { loader = await download(null, CancellationToken.None); }
            catch
            {
                report(true);
                throw;
            }
            report(false);
            Load();
            message.Set(Tone.Success, done(loader));
        });

    internal Task OpenToolPageAsync(InlineMessage message, string page, string file) => RunAsync(message, async () =>
    {
        if (await _host.OpenPageAsync(new Uri(page)))
            message.Set(Tone.Info, Trf($"下载页已经在浏览器里打开。请下载 {file}，关掉设置后拖进主窗口。"));
        else
            message.Set(Tone.Warning, Trf($"没能打开浏览器。可以复制这个地址，自己在浏览器里打开：\n{page}"));
    });

    internal Task RemoveToolAsync(InlineMessage message, string title, string question, Func<Task> remove) => RunAsync(message, async () =>
    {
        if (!await _host.ConfirmAsync(title, question, Tr("移除"))) return;
        await WriteAsync(remove);
        Load();
        message.Set(Tone.Success, _manager.State?.Preview.NeedsApply == true ? Tr("已移除。点“应用”后，游戏里的才会取出。") : Tr("已移除。"));
    });

    [RelayCommand(CanExecute = nameof(CanUsePlayerFiles))]
    private Task OpenPlayerFilesAsync(PlayerFilesRow row) => OpenAsync(row.Location, PlayerFilesMessage);

    [RelayCommand(CanExecute = nameof(CanUsePlayerFiles))]
    private Task DeletePlayerFilesAsync(PlayerFilesRow row) => RunAsync(PlayerFilesMessage, async () =>
    {
        if (!await _host.ConfirmAsync(Tr("清除保管的文件"),
            Trf($"要清除“{row.Name}”的 {Format.Files(row.Count)}吗？\n\n这是你改过的设置和 mod 生成的文件，清除后不能恢复。以后再装进游戏时，用的是原来的设置。"), Tr("清除"))) return;
        await WriteAsync(() => _manager.DeletePlayerFilesAsync(row.Folder, CancellationToken.None));
        Load();
        PlayerFilesMessage.Set(Tone.Success, Trf($"已清除“{row.Name}”的文件。"));
    });

    private bool CanUsePlayerFiles(PlayerFilesRow? row) => IsIdle;
}
