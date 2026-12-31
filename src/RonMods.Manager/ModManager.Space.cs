using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    private static readonly EnumerationOptions EveryFile = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    public async Task<SpaceUse> MeasureSpaceAsync(CancellationToken ct)
    {
        // Only what to look at is asked for in the queue. Thousands of files on a slow disk must not hold up everything else.
        var (state, root, folders, installed) = await Enqueue(Tr("查看占用的空间"), ct, _ =>
        {
            RequireLibrary();
            var owners = _engine is { } engine && _game is { } game ? engine.ManagedOwners.Select(o => (Id: o.Value, Path: game.Resolve(o.Key))).ToList() : [];
            return Task.FromResult((_state!, store.LibraryRoot, store.Mods.ToDictionary(m => m.Id, m => Path.Combine(store.LibraryRoot, "mods", m.FolderName)), owners));
        }, publish: false).ConfigureAwait(false);

        return await Task.Run(() =>
        {
            var isIncomplete = false;
            long InFolder(string path)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    // What a link leads to is not in here.
                    if (new DirectoryInfo(path) is not { Exists: true, LinkTarget: null } folder) return 0;
                    var size = 0L;
                    foreach (var entry in folder.EnumerateFileSystemInfos("*", EveryFile))
                        if (entry is DirectoryInfo sub) size += InFolder(sub.FullName);
                        else if (entry.LinkTarget is null) size += ((FileInfo)entry).Length;
                    return size;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    isIncomplete = true;
                    return 0;
                }
            }
            long OfFile(string path)
            {
                ct.ThrowIfCancellationRequested();
                try { return new FileInfo(path) is { Exists: true } file ? file.Length : 0; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    isIncomplete = true;
                    return 0;
                }
            }

            var inGame = installed.GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.Sum(f => OfFile(f.Path)));
            // Counted by what the state shows: a mod that came in since is there the next time.
            var mods = state.Mods.Where(r => folders.ContainsKey(r.Mod.Id)).Select(r => new ModSpace(r.Mod.Id, r.Mod.Name, r.Enabled, InFolder(folders[r.Mod.Id]), inGame.GetValueOrDefault(r.Mod.Id))).ToList();
            var tools = new[] { "ue4ss", "ronbank", "reshade" }.Sum(t => InFolder(Path.Combine(root, t)));
            var superseded = state.Superseded.Sum(e => e.TotalSize);
            var setAside = state.SetAside.Sum(e => e.TotalSize);
            var originals = Math.Max(0, InFolder(Path.Combine(root, "originals")) - superseded);
            return new SpaceUse(root, mods)
            {
                ToolsInLibrary = tools,
                ToolsInGame = inGame.Where(g => mods.All(m => m.Id != g.Key)).Sum(g => g.Value),
                Originals = originals,
                Kept = superseded + setAside + state.StoredPlayerFiles.Sum(s => s.TotalSize),
                // Unfinished work, records, and what somebody else put here. The kept settings lie in another folder.
                Other = Math.Max(0, InFolder(root) - mods.Sum(m => m.Library) - tools - originals - superseded - setAside),
                Drives = [.. new[] { root, state.Game?.RootPath }.OfType<string>().Select(p => Path.GetPathRoot(Path.GetFullPath(p))!).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(d => (Root: d, Free: FreeSpace(d))).Where(d => d.Free is not null).Select(d => new DriveSpace(d.Root, d.Free!.Value))],
                IsIncomplete = isIncomplete,
            };
        }, ct).ConfigureAwait(false);
    }
}
