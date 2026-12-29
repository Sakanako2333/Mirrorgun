using System.Security.Cryptography;
using System.Text;
using RonMods.Contracts;

namespace RonMods.App.ViewModels;

// "不再提示" holds across restarts, for as long as the notice would still say the same. One that is no longer true is forgotten,
// so when it becomes true again it is news.
public sealed partial class MainViewModel
{
    /// <summary>Names of dismissed notices, see <see cref="NameOfNotice"/>.</summary>
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);
    /// <summary>Names of the notices that are true now, dismissed or not.</summary>
    private readonly HashSet<string> _standingNotices = new(StringComparer.Ordinal);
    /// <summary>Not saved yet: name, and whether it was dismissed or forgotten. Another window may have changed others.</summary>
    private readonly Dictionary<string, bool> _dismissedChanges = new(StringComparer.Ordinal);
    private bool _dismissedLoaded, _savingDismissed;

    /// <summary>Keys can hold hundreds of paths.</summary>
    private static string NameOfNotice(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];

    private void LoadDismissed(AppSettings settings)
    {
        if (_dismissedLoaded) return;
        _dismissedLoaded = true;
        _dismissed.UnionWith(settings.DismissedNotices ?? []);
    }

    /// <summary>To be asked for every notice that is true now.</summary>
    private bool IsDismissed(string key)
    {
        var name = NameOfNotice(key);
        _standingNotices.Add(name);
        return _dismissed.Contains(name);
    }

    private void Dismiss(NoticeViewModel notice)
    {
        foreach (var name in notice.Key.Split(KeySeparator).Select(NameOfNotice))
            if (_dismissed.Add(name)) _dismissedChanges[name] = true;
    }

    private void Undismiss(string key)
    {
        var name = NameOfNotice(key);
        if (_dismissed.Remove(name)) _dismissedChanges[name] = false;
    }

    private void ForgetSettledNotices(ManagerState state)
    {
        // Without the game folder or the library most notices are only missing because nobody could look.
        if (state.Game is null || state.RestoreWarning is not null) return;
        foreach (var name in _dismissed.Where(n => !_standingNotices.Contains(n)).ToList())
        {
            _dismissed.Remove(name);
            _dismissedChanges[name] = false;
        }
    }

    /// <summary>Waits for the end of a long operation, like <see cref="SaveViewAsync"/>.</summary>
    private async Task SaveDismissedAsync()
    {
        if (_savingDismissed || State is null) return;
        _savingDismissed = true;
        try
        {
            while (_dismissedChanges.Count > 0 && !_exclusive && !_disposed)
            {
                var changes = _dismissedChanges.ToArray();
                _dismissedChanges.Clear();
                await RunLightAsync(() => _manager.UpdateSettingsAsync(s =>
                {
                    var names = (s.DismissedNotices ?? []).ToHashSet(StringComparer.Ordinal);
                    foreach (var (name, dismissed) in changes)
                        if (dismissed) names.Add(name);
                        else names.Remove(name);
                    return s with { DismissedNotices = names.Count == 0 ? null : [.. names.Order(StringComparer.Ordinal)] };
                }), Tr("没有记住关掉的提示"));
            }
        }
        finally
        {
            _savingDismissed = false;
        }
    }
}
