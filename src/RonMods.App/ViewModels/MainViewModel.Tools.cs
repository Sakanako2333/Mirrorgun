using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// The tools that mods need: what is missing, and getting it. Only UE4SS keeps a mod out of the game; without ronbank or
// ReShade it is installed all the same, so those two never hold anything up.
public sealed partial class MainViewModel
{
    /// <summary>Between the keys of notices that are shown as one.</summary>
    private const char KeySeparator = '\u001f';

    /// <param name="Alone">The notice when nothing else is missing.</param>
    /// <param name="Effect">What is wrong without it, to be listed with the others.</param>
    private sealed record MissingTool(HelperTool Tool, string Key, string Alone, string Effect);

    /// <summary>
    /// Tools that are missing at the same time share one notice: only the first one is in sight, and all buttons should be.
    /// Dismissing it dismisses all of them.
    /// </summary>
    private IEnumerable<(string Key, string Text, NoticeAction Action, IReadOnlyList<HelperTool> Downloads)> ToolNotices(ManagerState state)
    {
        var missing = MissingTools(state).Where(t => !IsDismissed(t.Key)).ToList();
        // What keeps whole mods out comes first.
        var first = missing.Any(t => t.Tool == HelperTool.Ue4ss);
        if (first) yield return Shared();
        foreach (var (key, text, action) in BlockNotices(state)) yield return (key, text, action, []);
        if (!first && missing.Count > 0) yield return Shared();

        (string, string, NoticeAction, IReadOnlyList<HelperTool>) Shared()
        {
            string List(Func<MissingTool, string> part) => string.Join(Tr("、"), missing.Select(part));
            var text = missing is [var only] ? only.Alone
                : Append(Trf($"还差 {List(t => t.Tool.Name)}：{string.Join(Tr("，"), missing.Select(t => t.Effect))}。"),
                    missing.Any(t => t.Tool.FileName.Length == 0) ? Tr("都可以自动下载。") : Trf($"可以自动下载，也可以自己下载 {List(t => t.Tool.FileName)} 拖进来。"));
            return (string.Join(KeySeparator, missing.Select(t => t.Key)), text, NoticeAction.Download, missing.Select(t => t.Tool).ToList());
        }
    }

    private static IEnumerable<MissingTool> MissingTools(ManagerState state)
    {
        if (state.Game is null) yield break;
        if (BlockedMods(state).Where(m => m.Blocked!.Reason == BlockReason.Ue4ssMissing).ToList() is { Count: > 0 } blocked)
            yield return new(HelperTool.Ue4ss, $"block|missing|{BlockKey(blocked)}",
                Trf($"{Subject(blocked)}没有装进游戏，还差 UE4SS（运行脚本 Mod 的工具）。可以自动下载，也可以自己下载 {BlockInfo.DownloadName} 拖进来。"),
                Trf($"{Texts.Count(blocked.Count)} 个 Mod 没有装进游戏"));
        if (state.Ronbank.IsMissing && SilentMods(state) is { Count: > 0 } silent)
            yield return new(HelperTool.Ronbank, $"ronbank|missing|{Ids(silent)}",
                Trf($"{Subject(silent)}的声音不会播放，还差 ronbank（让游戏加载 Mod 新增声音的工具）。可以自动下载，也可以自己下载 {RonbankPaths.DownloadName} 拖进来。"),
                Trf($"{Texts.Count(silent.Count)} 个 Mod 的声音不会播放"));
        if (state.ReShade is { IsMissing: true, LacksStandard: true } && PlainMods(state) is { Count: > 0 } partly)
            yield return new(HelperTool.ReShade, $"reshade|standard|{Ids(partly)}",
                Trf($"ReShade 的公共着色器没有装全，{Subject(partly)}的有些画面效果可能不会出现。点“下载 ReShade”补上，再点“应用”。"),
                Trf($"{Texts.Count(partly.Count)} 个 Mod 的有些画面效果可能不会出现"));
        else if (state.ReShade.IsMissing && PlainMods(state) is { Count: > 0 } plain)
            yield return new(HelperTool.ReShade, $"reshade|missing|{Ids(plain)}",
                Trf($"{Subject(plain)}的画面效果不会出现，还差 ReShade（改变游戏画面的工具）。可以自动下载，也可以自己下载 {ReShadePaths.DownloadName} 拖进来。"),
                Trf($"{Texts.Count(plain.Count)} 个 Mod 的画面效果不会出现"));
        else if (state.ReShade.Fetchable.Count > 0 && state.Mods.Where(m => m.FetchableShaders.Count > 0).ToList() is { Count: > 0 } gaps)
            yield return new(HelperTool.Shaders, $"reshade|shaders|{string.Join(',', state.ReShade.Fetchable.Select(p => p.Id))}|{Ids(gaps)}",
                Trf($"{Subject(gaps)}用到的着色器没有带齐，有些画面效果不会出现。点“补齐着色器”就能自动下载（约 {Texts.Size(state.ReShade.Fetchable.Sum(p => p.Download))}）。"),
                Trf($"{Texts.Count(gaps.Count)} 个 Mod 的着色器没有带齐"));

        static string Ids(List<ModRow> mods) => string.Join('|', mods.Select(m => m.Mod.Id.ToString()).Order(StringComparer.Ordinal));
    }

    private static List<ModRow> SilentMods(ManagerState state) => state.Mods.Where(m => m.Enabled && m.Mod.NeedsRonbank).ToList();

    private static List<ModRow> PlainMods(ManagerState state) => state.Mods.Where(m => m.Enabled && m.Mod.NeedsReShade).ToList();

    private NoticeLink DownloadLink(HelperTool tool) =>
        tool == HelperTool.Ue4ss ? new(Tr("下载 UE4SS"), Tr("从 GitHub 下载最新的官方 UE4SS（约 9 MB），核对无误后存进 Mod 库"), DownloadUe4ssCommand)
        : tool == HelperTool.Ronbank ? new(Tr("下载 ronbank"), RonbankInfo.DownloadTip, DownloadRonbankCommand)
        : tool == HelperTool.ReShade ? new(Tr("下载 ReShade"), ReShadeInfo.DownloadTip, DownloadReShadeCommand)
        : new(Tr("补齐着色器"), State is { } state ? ReShadeInfo.FetchTip(state.ReShade) : string.Empty, DownloadShadersCommand);

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task DownloadRonbankAsync() => DownloadLatestAsync(HelperTool.Ronbank, ct => _manager.FindRonbankAsync(ct), _manager.DownloadRonbankAsync);

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task DownloadReShadeAsync() => DownloadToolAsync(HelperTool.ReShade, _manager.DownloadReShadeAsync);

    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task DownloadShadersAsync() => ExclusiveAsync(async () =>
    {
        string? error = null;
        var done = await RunBusyAsync(Tr("正在下载着色器…"), Tr("没有下载成功"), cancellable: true, async (progress, ct) =>
        {
            try { await _manager.DownloadShadersAsync(progress, ct); }
            catch (ManagerException ex) { error = ex.Message; }
        });
        if (error is not null) await _shell.ShowErrorAsync(Tr("着色器没有全部下载成功"), error);
        else if (done && State is { } state)
            // Only the public packages can be fetched. An author's own shaders are still missing then.
            ResultText = state.Mods.Where(m => m.Enabled).SelectMany(m => m.MissingShaders).Distinct(StringComparer.OrdinalIgnoreCase).Count() is > 0 and var missing
                ? Trf($"能下载的着色器都下载了，还缺 {missing} 个，要看 Mod 作者的说明自己装。")
                : Append(Tr("着色器已经补齐。"), state.Preview.HasChanges ? Tr("点“应用”后，缺的画面效果就会出现。") : string.Empty);
    });

    /// <summary>The player's click is the consent.</summary>
    private Task DownloadToolAsync(HelperTool tool, Func<IProgress<OperationProgress>?, CancellationToken, Task<ModPackage>> download) => ExclusiveAsync(async () =>
    {
        if (await FetchToolAsync(tool, Trf($"正在下载 {tool.Name}…"), download) is { } loader) ResultText = DescribeTool(loader);
    });

    /// <summary>The same for a tool whose newest version comes from GitHub. For one that nobody tried yet the click is not enough.</summary>
    private Task DownloadLatestAsync(HelperTool tool, Func<CancellationToken, Task<ToolRelease>> find,
        Func<ToolRelease, IProgress<OperationProgress>?, CancellationToken, Task<ModPackage>> download) => ExclusiveAsync(async () =>
    {
        if (await FetchToolAsync(tool, Trf($"正在查 {tool.Name} 的最新版…"), (_, ct) => find(ct)) is not { } release) return;
        if (!release.IsKnown && !await _shell.ConfirmAsync(Tr("下载还没试过的版本"), release.Question(), Tr("下载"), destructive: true)) return;
        if (await FetchToolAsync(tool, Trf($"正在下载 {tool.Name}…"), (progress, ct) => download(release, progress, ct)) is { } loader) ResultText = DescribeTool(loader);
    });

    /// <summary>When it does not work, the page in the browser is offered instead.</summary>
    /// <returns>Null when it failed or was cancelled; the player knows by then.</returns>
    private async Task<T?> FetchToolAsync<T>(HelperTool tool, string text, Func<IProgress<OperationProgress>?, CancellationToken, Task<T>> fetch) where T : class
    {
        T? result = null;
        string? error = null;
        var done = await RunBusyAsync(text, Tr("没有下载成功"), cancellable: true, async (progress, ct) =>
        {
            try { result = await fetch(progress, ct); }
            catch (ManagerException ex) { error = ex.Message; }
        });
        if (error is null) return done ? result : null;
        if (await _shell.ConfirmAsync(Tr("没有下载成功"), error, Tr("打开下载页"), destructive: false)) await OpenToolPageAsync(tool);
        return null;
    }

    private async Task OpenToolPageAsync(HelperTool tool)
    {
        if (await _shell.OpenPageAsync(new Uri(tool.Page)))
            ResultText = tool == HelperTool.ReShade ? Trf($"下载页已经在浏览器里打开。下载 {tool.FileName}，不用运行，直接拖进这个窗口。")
                : Trf($"下载页已经在浏览器里打开。下载 {tool.FileName}，不用解压，直接拖进这个窗口。");
        else
            await _shell.ShowErrorAsync(Tr("没有打开下载页"), Trf($"没能打开浏览器。可以复制这个地址，自己在浏览器里打开：\n{tool.Page}"));
    }

    /// <summary>A tool arrived. It is no mod and has no row, so this line is all there is to see of it.</summary>
    private string DescribeTool(ModPackage loader)
    {
        if (State is not { } state) return string.Empty;
        var hasVersion = !string.IsNullOrWhiteSpace(loader.Version);
        var waits = state.Preview.HasChanges;
        var (name, next) = loader.Id switch
        {
            var id when id == IModStore.BankLoaderId => (hasVersion ? $"ronbank {loader.Version}" : "ronbank", state.Ronbank.Game switch
            {
                RonbankFound.OtherTool => Tr("游戏里的 dsound.dll 是别的工具的，现在还装不进去。"),
                RonbankFound.ByHand => Tr("游戏里已经有手动装的 ronbank，会继续用那份。"),
                _ => waits && state.Ronbank.NeededBy > 0 ? Tr("点“应用”后，需要它的声音就会播放。") : string.Empty,
            }),
            var id when id == IModStore.ReShadeId => (hasVersion ? $"ReShade {loader.Version}" : "ReShade", state.ReShade.Game switch
            {
                ReShadeFound.OtherTool => Tr("游戏里的 dxgi.dll 是别的工具的，现在还装不进去。"),
                ReShadeFound.ByHand => Tr("游戏里已经有手动装的 ReShade，会继续用那份。"),
                _ => waits && state.ReShade.NeededBy > 0 ? Tr("点“应用”后，画面效果就会出现。") : string.Empty,
            }),
            _ => (hasVersion ? $"UE4SS {loader.Version}" : Tr("UE4SS（版本不明）"),
                state.Ue4ss.CanTakeOver ? Tr("游戏里那份有问题的还在，要先由管理器接管。")
                : waits && state.Ue4ss.NeededBy > 0 ? Tr("点“应用”后，需要它的 Mod 就会装进游戏。") : string.Empty),
        };
        return Trf($"{name} 已就绪。{next}");
    }
}
