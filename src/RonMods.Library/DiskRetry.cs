namespace RonMods.Library;

/// <summary>
/// On Windows a virus scanner or the search indexer opens files right after they are written. While it has one open,
/// replacing or moving that file, or renaming a folder that contains it, fails with "access denied" (5), "sharing
/// violation" (32) or "lock violation" (33). The scanner lets go within a moment, so these are tried again for a
/// short while before the failure is reported. Other errors (disk full, path not found) are never retried.
/// </summary>
internal sealed class DiskRetry(bool enabled, Action<int>? sleep = null)
{
    private static readonly TimeSpan FileBudget = TimeSpan.FromSeconds(2);
    /// <summary>Longer: a freshly extracted folder can hold hundreds of files the scanner still has to look at.</summary>
    private static readonly TimeSpan FolderBudget = TimeSpan.FromSeconds(3);

    public static DiskRetry Default { get; } = new(OperatingSystem.IsWindows());

    public void File(Action action) => Run(action, FileBudget);
    public void Folder(Action action) => Run(action, FolderBudget);

    private void Run(Action action, TimeSpan budget)
    {
        var waited = 0;
        for (var delay = 50; ; delay = Math.Min(delay * 2, 400))
        {
            try
            {
                action();
                return;
            }
            catch (Exception e) when (enabled && IsTransient(e) && waited < budget.TotalMilliseconds)
            {
                (sleep ?? Thread.Sleep)(delay);
                waited += delay;
            }
        }
    }

    public static bool IsTransient(Exception e) =>
        e is UnauthorizedAccessException || (e is IOException && ((e.HResult >> 16) & 0x1FFF) == 7 && (e.HResult & 0xFFFF) is 5 or 32 or 33);
}
