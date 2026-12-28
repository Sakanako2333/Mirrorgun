using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// While mods deployed by Vortex are in the game nothing is applied: both would replace the same files and spoil each other's
// backups. Its records count, not whether it is running: the mods stay in the game when it is closed.
public sealed partial class MainViewModel
{
    [ObservableProperty] private bool _isVortexLocked;
    [ObservableProperty] private string _pendingHint = string.Empty;
    private IReadOnlyList<string> _vortexRecords = [];

    private void SyncVortex(ManagerState state)
    {
        _vortexRecords = [.. state.Environment.Findings.Where(f => f.Kind == EnvironmentFindingKind.VortexManaged).SelectMany(f => f.Paths)];
        IsVortexLocked = HasGame && _vortexRecords.Count > 0 && state.Settings.IgnoredVortexRecords != NameRecords(_vortexRecords);
        PendingHint = IsVortexLocked ? Tr("在 Vortex 里清除部署后才能应用") : Tr("启动游戏时会自动应用");
    }

    /// <summary>Another name after every deployment, because Vortex writes its records anew.</summary>
    private static string NameRecords(IEnumerable<string> paths)
    {
        var text = string.Join('\n', paths.Order(StringComparer.OrdinalIgnoreCase).Select(path => string.Create(CultureInfo.InvariantCulture, $"{path.ToUpperInvariant()}|{WrittenAt(path)}")));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    private static long WrittenAt(string path)
    {
        try { return File.GetLastWriteTimeUtc(path).Ticks; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The player is back in this window, perhaps from the purge in Vortex. Then the lock opens by itself.</summary>
    public async Task LookForPurgeAsync()
    {
        if (IsVortexLocked && !_vortexRecords.Any(File.Exists) && RefreshCommand.CanExecute(null)) await RefreshCommand.ExecuteAsync(null);
    }

    /// <summary>For those who removed Vortex without a purge; nothing else would ever open the lock.</summary>
    [RelayCommand(CanExecute = nameof(CanImport))]
    private Task IgnoreVortexAsync() => ExclusiveAsync(async () =>
    {
        if (State is null) return;
        var message = Tr("还能打开 Vortex 的话，请不要在这里解除：在 Vortex 里清除部署（Purge），回来就会自动解锁。\n\n只有已经卸载了 Vortex、没法清除时才需要解除。Vortex 装的文件会留在游戏里，可能和你启用的 mod 重复；被它替换的游戏原文件，要在 Steam 里验证游戏文件才能换回来。\n\nVortex 再次部署时会重新锁定。");
        if (!await _shell.ConfirmAsync(Tr("解除锁定"), message, Tr("解除锁定"), destructive: true)) return;
        var records = NameRecords(_vortexRecords);
        if (await GuardAsync(Tr("没有解除"), () => _manager.UpdateSettingsAsync(s => s with { IgnoredVortexRecords = records })))
            ResultText = Tr("已解除锁定，可以应用了。");
    });
}
