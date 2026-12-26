using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// New versions of the program, and the mod library on its way to the program. Neither gets in the way of playing: what
// can be done quietly is, and being offline is not worth a message.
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
        try { await updates.CheckAsync(null, _updatesCts.Token); }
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
        if (!await RunBusyAsync(Tr("正在检查程序更新…"), Tr("没有检查成功"), cancellable: true, async (progress, ct) => found = await updates.CheckAsync(progress, ct))) return;
        await OfferRestartAsync(found);
    });

    private async Task OfferRestartAsync(ProgramRelease? found)
    {
        if (State is { } state) SyncNotices(state);
        if (found is null)
        {
            ResultText = Trf($"现在用的 {Updates!.CurrentVersion} 已经是最新版。");
            return;
        }
        var notes = found.Notes.Length > 0 ? "\n\n" + found.Notes : "";
        if (await _shell.ConfirmAsync(Trf($"新版 {found.Version} 已经准备好"), Trf($"重启后就会换上，mod 和设置都不变。现在不重启，就在下次打开程序时换。{notes}"), Tr("现在重启"), destructive: false)) Restart();
    }

    /// <summary>Not while something runs: closing the window would ask and cancel it.</summary>
    [RelayCommand]
    private void RestartForUpdate()
    {
        if (IsBusy || Updates?.Ready is null) return;
        Restart();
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

    private IEnumerable<(string Key, string Text, bool Serious, NoticeAction Action)> UpdateNotices()
    {
        if (Updates is not { } updates) yield break;
        if (updates.TakenBack is { } failed)
            yield return ($"update-failed|{failed}", Trf($"新版 {failed} 没能正常打开，已经换回 {updates.CurrentVersion}。mod 和设置都没有变，这个版本不会再自动安装。"), true, NoticeAction.None);
        if (updates.JustInstalled is { } now)
            yield return ($"updated|{now.Version}", now.Notes.Length > 0 ? Trf($"已经更新到 {now.Version}：{now.Notes}") : Trf($"已经更新到 {now.Version}。"), false, NoticeAction.None);
        if (updates.Ready is { } ready)
            yield return ($"update|{ready.Version}", Trf($"新版 {ready.Version} 已经准备好，下次打开程序时换上，也可以现在重启。mod 和设置都不变。"), false, NoticeAction.Restart);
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
            if (!asked) await _manager.UpdateSettingsAsync(state.Settings with { LibraryStaysAt = offer.From });
            return;
        }
        if (await RunBusyAsync(Tr("正在搬 mod 库…"), Tr("没有搬成功"), cancellable: true, (progress, ct) => _manager.MoveLibraryAsync(progress, ct)))
            ResultText = Trf($"mod 库已经搬到 {State?.LibraryRoot}。");
    }
}
