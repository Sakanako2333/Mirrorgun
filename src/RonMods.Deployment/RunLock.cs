using System.Globalization;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Deployment;

/// <summary>Lock files, held against every other window of the manager until disposed.</summary>
internal sealed class RunLock : IDisposable
{
    private readonly List<FileStream> _held = [];

    private RunLock()
    {
    }

    /// <summary>Waits, so only for a worker thread: that does not freeze the window.</summary>
    /// <param name="folder">Made when it is missing.</param>
    public static RunLock Take(string folder, int waitMs, CancellationToken ct, params ReadOnlySpan<string> paths)
    {
        for (var waited = 0; ; waited += 100)
        {
            var taken = new RunLock();
            try
            {
                Directory.CreateDirectory(folder);
                foreach (var path in paths) taken._held.Add(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
                return taken;
            }
            catch (IOException e)
            {
                taken.Dispose();
                if (waited >= waitMs)
                    throw new DeploymentException(Tr("另一个管理器窗口正在改动游戏文件。没有做任何改动，请等它完成，或关掉多余的窗口后再试。"), e);
                if (ct.WaitHandle.WaitOne(100)) throw new OperationCanceledException(ct);
            }
            catch (UnauthorizedAccessException e)
            {
                taken.Dispose();
                throw new DeploymentException(Trf($"没有权限写入管理器自己的数据文件夹 {folder}。没有做任何改动。"), e);
            }
        }
    }

    public void Dispose()
    {
        for (var i = _held.Count - 1; i >= 0; i--) _held[i].Dispose();
        _held.Clear();
    }
}

/// <summary>
/// &lt;state root&gt;/library-moved.&lt;n&gt;: an id, from where and to where, for the last move of the library; the highest n counts.
/// An engine made before the move still has the old folder; there the originals would look lost. A library that is merely out of
/// reach writes nothing here, so restoring without it stays possible.
/// Every note is a new file, because Windows does not let us replace one that another program has open. Whoever moves the library
/// holds the lock of the runs, so no two moves take the same number.
/// </summary>
internal static class LibraryMoves
{
    private const string Prefix = "library-moved.";
    private static string Normal(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    private static bool Same(string a, string b) => a.Equals(Normal(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>The highest number first.</summary>
    private static List<(int Number, string Path)> Notes(IFileSystem fs, string stateRoot) =>
        [.. from path in fs.ListChildren(stateRoot)
            let name = Path.GetFileName(path)
            where name.StartsWith(Prefix, StringComparison.Ordinal)
            // Not a number: the temporary file of a write that was interrupted.
            let number = int.TryParse(name.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0
            where number > 0
            orderby number descending
            select (number, path)];

    public static string? Last(IFileSystem fs, string stateRoot) =>
        Notes(fs, stateRoot) is [var (_, path), ..] && fs.ReadAll(path) is { } data ? Encoding.UTF8.GetString(data) : null;

    public static void Note(IFileSystem fs, string stateRoot, string from, string to)
    {
        var older = Notes(fs, stateRoot);
        var number = older is [var (highest, _), ..] ? highest + 1 : 1;
        fs.WriteAtomic(Path.Combine(stateRoot, Prefix + number.ToString(CultureInfo.InvariantCulture)), Encoding.UTF8.GetBytes($"{Guid.NewGuid():N}\n{Normal(from)}\n{Normal(to)}"));
        foreach (var (_, path) in older)
        {
            try { fs.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use; the higher number counts, and the next move tries again */ }
        }
    }

    /// <param name="last">What <see cref="Last"/> said.</param>
    public static bool Left(string? last, string libraryRoot) => last?.Split('\n') is [_, var from, var to] && Same(from, libraryRoot) && !Same(to, libraryRoot);

    /// <param name="seen">What <see cref="Last"/> said when <paramref name="libraryRoot"/> was taken for the library.</param>
    public static void RequireStillAt(IFileSystem fs, string stateRoot, string libraryRoot, string? seen)
    {
        if (Last(fs, stateRoot) is not { } last || last.Split('\n') is not [_, var from, var to]) return;
        // The second: moved after this window had read where the library is, but before it looked here for the first time.
        if (last != seen && !Same(to, libraryRoot) || Same(from, libraryRoot) && fs.Stat(from) is null && fs.Stat(to) is not null)
            throw new DeploymentException(Tr("另一个管理器窗口刚刚把 mod 库搬到了别的位置，这边看到的状态已经过时。这次没有做任何改动，请点“刷新”后再试。"));
    }
}
