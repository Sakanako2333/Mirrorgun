using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;
using RonMods.Dialogs;

namespace RonMods.App.ViewModels;

// New versions of the program, and the mod library on its way to the program. Only looking for a version happens quietly,
// and being offline is not worth a message; downloading and installing one takes the player's click.
public sealed partial class MainViewModel
{
    /// <summary>Null in the demo and in tests that are about something else.</summary>
    public IProgramUpdates? Updates { get; init; }

    public bool HasUpdates => Updates is not null;

    /// <summary>The window should close; the new version starts afterwards.</summary>
    public event Action? RestartRequested;

    /// <summary>The library can go beside the program: shows the entry in the menu.</summary>
    [ObservableProperty] private bool _canMoveLibrary;

    internal Task ProgramCheck { get; private set; } = Task.CompletedTask;
    private bool _lookingForProgram;

    private async Task LookForProgramQuietlyAsync()
    {
        if (Updates is not { IsCheckDue: true, CannotReplace: null } updates || State?.Settings.AutoUpdate != true) return;
        _lookingForProgram = true;
        try { await updates.CheckAsync(_updatesCts.Token); }
        catch (Exception ex) when (ex is ManagerException or OperationCanceledException) { return; }
        finally { _lookingForProgram = false; }
        if (!_disposed && State is { } state) SyncNotices(state);
    }

    private bool CanUpdateProgram() => HasUpdates && !_exclusive && State is not null;

    [RelayCommand(CanExecute = nameof(CanUpdateProgram))]
    private Task UpdateProgramAsync() => ExclusiveAsync(async () =>
    {
        if (Updates is not { } updates) return;
        if (updates.CannotReplace is { } why)
        {
            await _shell.ShowErrorAsync(Tr("不能自动更新"), why);
            return;
        }
        if (_lookingForProgram) await ProgramCheck;
        ProgramRelease? found = null;
        if (!await RunBusyAsync(Tr("正在检查程序更新…"), Tr("没有检查成功"), cancellable: true, async (_, ct) => found = await updates.CheckAsync(ct))) return;
        if (found is null) ResultText = Trf($"现在用的 {updates.CurrentVersion} 已经是最新版。");
        else await OfferDownloadAsync(updates, found);
    });

    /// <summary>Null when there is nothing new, or the player closed it for this run.</summary>
    [ObservableProperty] private UpdateBanner? _updateBanner;

    private void ShowUpdateBanner()
    {
        var banner = Updates switch
        {
            { Ready: { } ready } => new UpdateBanner($"update|{ready.Version}", Trf($"新版 {ready.Version} 已经下载好"), ready.Notes, Tr("重启并更新"), Tr("关闭程序，换上新版再打开"), RestartForUpdateCommand),
            { Available: { } found } => new UpdateBanner($"update-found|{found.Version}", Trf($"有新版 {found.Version}"), found.Notes, Trf($"更新到 {found.Version}"), Tr("下载新版，换上后再打开，先看说明再决定"), InstallUpdateCommand),
            _ => null,
        };
        UpdateBanner = banner is null || _dismissedNotices.Contains(banner.Key) ? null : banner;
    }

    /// <summary>Until the next start; the menu still has it.</summary>
    [RelayCommand]
    private void CloseUpdateBanner()
    {
        if (UpdateBanner is not { } banner) return;
        _dismissedNotices.Add(banner.Key);
        UpdateBanner = null;
    }

    /// <summary>The button of the strip: what was found is known, so nothing is looked for again.</summary>
    [RelayCommand(CanExecute = nameof(CanUpdateProgram))]
    private Task InstallUpdateAsync() => ExclusiveAsync(() => Updates is { Available: { } found } updates ? OfferDownloadAsync(updates, found) : Task.CompletedTask);

    /// <summary>One question for all of it: download, close, open again.</summary>
    private async Task OfferDownloadAsync(IProgramUpdates updates, ProgramRelease found)
    {
        var notes = found.Notes.Length > 0 ? "\n\n" + found.Notes : "";
        if (!await _shell.ConfirmAsync(Trf($"有新版 {found.Version}"), Trf($"更新到 {found.Version}？\n会从 GitHub 下载并核对，然后关闭程序，换上新版再打开。mod 和设置都不变。{notes}"), Tr("更新"), destructive: false)) return;
        if (await RunBusyAsync(Trf($"正在下载 Mirrorgun {found.Version}…"), Tr("没有更新成功"), cancellable: true, (progress, ct) => updates.DownloadAsync(progress, ct))) Restart();
    }

    /// <summary>Also there when the start failed: that is when somebody looks for the version and the page.</summary>
    private bool CanOpenAbout() => !_exclusive;

    [RelayCommand(CanExecute = nameof(CanOpenAbout))]
    private async Task OpenAboutAsync()
    {
        var version = Updates?.CurrentVersion ?? typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? string.Empty;
        var check = false;
        await ExclusiveAsync(async () => check = await _shell.ShowAboutAsync(new AboutInfo(version, new Uri(ProjectPages.Releases), new Uri(ProjectPages.Source), HasUpdates && State is not null)));
        if (check) await UpdateProgramAsync();
    }

    private async Task OfferRestartAsync(ProgramRelease found)
    {
        var notes = found.Notes.Length > 0 ? "\n\n" + found.Notes : "";
        if (await _shell.ConfirmAsync(Trf($"新版 {found.Version} 已经准备好"), Trf($"重启后就会换上，mod 和设置都不变。现在不重启也可以，以后点主窗口上方的“重启并更新”再换。{notes}"), Tr("现在重启"), destructive: false)) Restart();
    }

    /// <summary>Not while something runs: closing the window would ask and cancel it.</summary>
    [RelayCommand]
    private void RestartForUpdate()
    {
        if (IsBusy) return;
        // Another window tried it meanwhile, and it did not start.
        if (Updates?.Ready is null) ShowUpdateBanner();
        else Restart();
    }

    private void Restart()
    {
        Updates!.InstallAfterExit = true;
        RestartRequested?.Invoke();
    }

    /// <summary>A published package of this program was dropped on the window like a mod.</summary>
    private async Task<bool> TakeProgramPackageAsync(IReadOnlyList<string> paths)
    {
        if (Updates is not { } updates || paths is not [var path] || !await ReadInBackgroundAsync(() => updates.IsPackage(path), CancellationToken.None)) return false;
        if (updates.CannotReplace is { } why)
        {
            await _shell.ShowErrorAsync(Tr("不能自动更新"), why);
            return true;
        }
        ProgramRelease? found = null;
        if (await RunBusyAsync(Tr("正在核对更新文件…"), Tr("没有更新成功"), cancellable: true, async (_, ct) => found = await updates.TakePackageAsync(path, ct)))
        {
            if (found is null) ResultText = Trf($"这个压缩包不比现在用的 {updates.CurrentVersion} 新，没有更新。");
            else await OfferRestartAsync(found);
        }
        return true;
    }

    private IEnumerable<(string Key, string Text, bool Serious)> UpdateNotices()
    {
        if (Updates is not { } updates) yield break;
        if (updates.TakenBack is { } failed)
            yield return ($"update-failed|{failed}", Trf($"新版 {failed} 没能正常打开，已经换回 {updates.CurrentVersion}。mod 和设置都没有变，以后不再提示这个版本。想再试一次，可以点“更多 → 检查程序更新”。"), true);
        if (updates.JustInstalled is { } now)
            yield return ($"updated|{now.Version}", now.Notes.Length > 0 ? Trf($"已经更新到 {now.Version}：{now.Notes}") : Trf($"已经更新到 {now.Version}。"), false);
    }

    // ---- the library beside the program ---------------------------------------------------------------------

    private bool CanMoveLibraryNow() => CanMoveLibrary && !_exclusive;

    [RelayCommand(CanExecute = nameof(CanMoveLibraryNow))]
    private Task MoveLibraryAsync() => ExclusiveAsync(() => AskToMoveLibraryAsync(asked: true));

    private async Task AskToMoveLibraryAsync(bool asked)
    {
        if (State is not { LibraryMove: { } offer } state) return;
        var time = offer.SameDrive ? Tr("在同一个硬盘上，马上就好。") : Trf($"要复制到另一个硬盘，大约 {Texts.Size(offer.Size)}，需要一些时间。每个文件都会核对，全部复制好以后才删除旧的，中途可以取消。");
        var shared = !offer.SameDrive && !state.Settings.KeepSeparateCopies ? "\n" + Tr("搬过去以后，如果 mod 库和游戏不在同一个硬盘，“省空间”就不起作用了。") : "";
        var message = Trf($"把 mod 库搬到程序旁边？\n\n现在：{offer.From}\n搬到：{offer.To}\n\n{time}已经装进游戏的 mod 不受影响。{shared}");
        if (!await _shell.ConfirmAsync(Tr("搬 mod 库"), message, Tr("搬过去"), destructive: false))
        {
            // Asked once; the menu still has it.
            if (!asked) await _manager.UpdateSettingsAsync(s => s with { LibraryStaysAt = offer.From });
            return;
        }
        if (await RunBusyAsync(Tr("正在搬 mod 库…"), Tr("没有搬成功"), cancellable: true, (progress, ct) => _manager.MoveLibraryAsync(progress, ct)))
            ResultText = Trf($"mod 库已经搬到 {State?.LibraryRoot}。");
    }
}
