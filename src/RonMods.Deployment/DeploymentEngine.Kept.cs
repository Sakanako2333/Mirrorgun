using System.Globalization;
using RonMods.Contracts;

namespace RonMods.Deployment;

// Old files that runs left in the library: only the player decides when they go.
internal sealed partial class DeploymentEngine
{
    private string SupersededRoot => Path.Combine(Path.GetFullPath(_libraryRoot), "originals", _gameId, Planner.SupersededFolder);

    /// <summary>Ids come from the names of folders, and only names may be handed in.</summary>
    private static bool IsFolderName(string id) => id.IndexOfAny(['/', '\\', ':']) < 0 && id is not ("" or "." or "..");

    /// <summary>We make none: what is behind it is somewhere else on the disk, whoever put it there.</summary>
    private bool IsLink(string folder) => _fs.Stat(folder) is { IsLink: true };

    private SetAsideManifest? SetAsideManifestOf(string id) =>
        IsFolderName(id) && !IsLink(Path.Combine(SetAsideRoot, id)) && StateFiles.LoadSetAside(_fs, Path.Combine(SetAsideRoot, id, "manifest.json")) is { } manifest && manifest.GameId == _gameId ? manifest : null;

    public IReadOnlyList<SetAsideEntry> Superseded => Guarded(() =>
    {
        var entries = new List<SetAsideEntry>();
        foreach (var folder in _fs.ListChildren(SupersededRoot))
        {
            var files = PlayerStore.Walk(_fs, folder);
            if (files.Count == 0) continue;
            var id = Path.GetFileName(folder);
            entries.Add(new SetAsideEntry(id, TimeOfRun(id) ?? new DateTimeOffset(_fs.Stat(folder)!.MtimeTicks, TimeSpan.Zero),
                [.. files.Select(f => Path.GetRelativePath(folder, f.Path).Replace(Path.DirectorySeparatorChar, '/'))], files.Sum(f => f.Stat.Size), folder));
        }
        return (IReadOnlyList<SetAsideEntry>)entries.OrderBy(e => e.CreatedAt).ToList();
    });

    /// <summary>The id of a run begins with its time, see <see cref="Run"/>.</summary>
    private static DateTimeOffset? TimeOfRun(string id) =>
        id.Length > 15 && DateTimeOffset.TryParseExact(id[..15], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    public Task<DeploymentResult> PutBackSupersededAsync(string id, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() => LockedWithLibrary(() => Run(planner => planner.BuildPutBackSuperseded(SupersededFolderOf(id)), progress, ct), ct));

    public IReadOnlyList<string> AddedToSetAside(string setAsideId) => Guarded(() =>
    {
        var folder = Path.Combine(SetAsideRoot, setAsideId);
        var ours = FilesOf(SetAsideManifestOf(setAsideId) ?? throw NoSuchFiles(), folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (IReadOnlyList<string>)[.. PlayerStore.Walk(_fs, folder).Where(f => !ours.Contains(f.Path)).Select(f => Path.GetRelativePath(folder, f.Path).Replace(Path.DirectorySeparatorChar, '/'))];
    });

    /// <summary>What we put there. The list itself comes last: until it is deleted it says what is left.</summary>
    private static IEnumerable<string> FilesOf(SetAsideManifest manifest, string folder) =>
        manifest.Files.Select(f => Path.Combine(folder, "files", f.Replace('/', Path.DirectorySeparatorChar))).Append(Path.Combine(folder, "manifest.json"));

    public Task DeleteSetAsideAsync(string setAsideId, IReadOnlyCollection<string> added, CancellationToken ct) => DeleteKept(() =>
    {
        var manifest = SetAsideManifestOf(setAsideId) ?? throw NoSuchFiles();
        var folder = Path.Combine(SetAsideRoot, setAsideId);
        var there = AddedToSetAside(setAsideId);
        RequireSeen(there, added);
        return (folder, [.. there.Select(f => Path.Combine(folder, f.Replace('/', Path.DirectorySeparatorChar))), .. FilesOf(manifest, folder)]);
    }, ct);

    public Task DeleteSupersededAsync(string id, IReadOnlyCollection<string> seen, CancellationToken ct) => DeleteKept(() =>
    {
        var folder = SupersededFolderOf(id);
        var there = FilesIn(folder);
        RequireSeen(there, seen);
        return (folder, [.. there.Select(f => Path.Combine(folder, f.Replace('/', Path.DirectorySeparatorChar)))]);
    }, ct);

    private List<string> FilesIn(string folder) => [.. PlayerStore.Walk(_fs, folder).Select(f => Path.GetRelativePath(folder, f.Path).Replace(Path.DirectorySeparatorChar, '/'))];

    private static void RequireSeen(IEnumerable<string> there, IEnumerable<string> seen)
    {
        if (there.Except(seen, StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } unseen)
            throw new DeploymentException(Trf($"这个文件夹里刚刚又多了文件（{unseen}），所以没有删除任何文件。请再点一次“删除”，看过之后再决定。"));
    }

    private string SupersededFolderOf(string id) =>
        IsFolderName(id) && Path.Combine(SupersededRoot, id) is var folder && _fs.Stat(folder) is { IsDirectory: true, IsLink: false } ? folder : throw NoSuchFiles();

    private static DeploymentException NoSuchFiles() => new(Tr("找不到这批文件，它们可能已经放回去或删除了。什么都没有改动。"));

    private Task DeleteKept(Func<(string Folder, IReadOnlyList<string> Files)> find, CancellationToken ct) => Task.Run(() => LockedWithLibrary(() =>
    {
        // An interrupted run may still have to move files out of here.
        Recover();
        var folder = _libraryRoot;
        try
        {
            (folder, var files) = find();
            var folders = new List<string>();
            var links = new List<string>();
            PlayerStore.Walk(_fs, folder, folders, links);
            if (links.Count > 0) throw new DeploymentException(Trf($"{links[0]} 是一个链接，或者不是文件夹，管理器不会顺着它删除文件。没有删除任何文件。"));
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                if (_fs.Stat(file) is { IsDirectory: false }) _fs.Delete(file);
            }
            foreach (var dir in folders.Prepend(folder).Prepend(Path.GetDirectoryName(folder)!).Reverse())
                if (_fs.Stat(dir) is { IsDirectory: true } && _fs.IsDirectoryEmpty(dir)) _fs.RemoveDirectory(dir);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DeploymentException(Trf($"删除这些文件时出错：{Messages.Describe(e, null)}。可能只删除了一部分，剩下的还在 {folder}。"), e);
        }
    }, ct), ct);
}
