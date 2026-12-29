using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>
/// Compares size and time only: hashing tens of gigabytes on every start is out of the question. What was already
/// overwritten when a build is recorded for the first time therefore counts as good.
/// </summary>
public sealed class StockFileWatch : IStockFileWatch
{
    private static readonly TimeSpan SteamPeriod = TimeSpan.FromHours(12);

    private const int FormatVersion = 1;

    /// <summary>File systems and copies keep times with different precision.</summary>
    private static readonly long TimeTolerance = TimeSpan.FromSeconds(2).Ticks;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly Lock _gate = new();
    private readonly IAppPaths _paths;
    private readonly TimeProvider _clock;

    public StockFileWatch(IAppPaths paths)
        : this(paths, TimeProvider.System)
    {
    }

    internal StockFileWatch(IAppPaths paths, TimeProvider clock) => (_paths, _clock) = (paths, clock);

    private sealed record Stamp(long Size, long Time);

    /// <param name="Files">Recorded files, by path relative to the game folder.</param>
    /// <param name="Unknown">Covered by one of our files when the build was recorded; recorded when the original is back.</param>
    /// <param name="Covered">Recorded, and covered by one of our files at the last check.</param>
    private sealed record GameRecord(string Root, string BuildId, Dictionary<string, Stamp> Files, List<string> Unknown, List<string> Covered)
    {
        /// <summary>When Steam was asked to repair the files; null once that is over.</summary>
        public DateTimeOffset? SteamAsked { get; init; }
    }

    private sealed record FileModel(int Format, List<GameRecord> Games);

    private string RecordPath => Path.Combine(_paths.DataRoot, "stock-files.json");

    /// <summary>
    /// Games whose record was made in this run of the program, and why. Later checks of the same run compare with it, but that
    /// says nothing about the time before.
    /// </summary>
    private readonly Dictionary<string, (string BuildId, StockNotCompared Why)> _recordedNow = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Check(GameInstall game, IReadOnlySet<InstallTarget> managed) => Compare(game, managed).Changed;

    public StockCheck Compare(GameInstall game, IReadOnlySet<InstallTarget> managed)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(game.BuildId)) return new([], StockNotCompared.NoVersion);
            if (Look(game) is not { } now || ReadModel() is not { } model) return new([], StockNotCompared.Unreadable);
            var known = Find(model, game);
            var steamAsked = known?.SteamAsked is { } asked && _clock.GetUtcNow() - asked is var age && age >= TimeSpan.Zero && age < SteamPeriod ? known.SteamAsked : null;
            // The first check after the period records as well: the last look may have been in the middle of the download.
            if (known is null || known.SteamAsked is not null || known.BuildId != game.BuildId!.Trim())
            {
                var fresh = Record(game, now, managed, null) with { SteamAsked = steamAsked };
                if (known is null || known.BuildId != fresh.BuildId || !SameRecord(known, fresh)) TrySave(model, fresh);
                var why = known is null ? StockNotCompared.FirstTime : known.SteamAsked is not null ? StockNotCompared.SteamRepairs : StockNotCompared.GameUpdated;
                _recordedNow[GameKey(game)] = (fresh.BuildId, why);
                return new([], why);
            }

            var ours = OwnPaths(managed);
            var files = Copy(known.Files);
            var unknown = new List<string>();
            var covered = new List<string>();
            foreach (var path in known.Unknown)
            {
                if (ours.Contains(path) || !now.WasRead(path)) unknown.Add(path);
                else if (now.Files.TryGetValue(path, out var original)) files[path] = original;
                // Otherwise it was a file we had added, and it is gone with the mod.
            }

            var changed = new List<string>();
            foreach (var (path, recorded) in known.Files)
            {
                var wasCovered = known.Covered.Contains(path, StringComparer.OrdinalIgnoreCase);
                if (ours.Contains(path))
                {
                    covered.Add(path);
                }
                else if (!now.WasRead(path))
                {
                    if (wasCovered) covered.Add(path);
                }
                else if (!now.Files.TryGetValue(path, out var current))
                {
                    changed.Add(path);
                }
                else if (Same(recorded, current))
                {
                }
                else if (wasCovered && current.Size == recorded.Size)
                {
                    // Our restore put the original back; a copy between drives may have given it a new time.
                    files[path] = current;
                }
                else
                {
                    changed.Add(path);
                }
            }

            var next = known with { Files = files, Unknown = unknown, Covered = covered, SteamAsked = null };
            if (!SameRecord(known, next)) TrySave(model, next);
            changed.Sort(StringComparer.OrdinalIgnoreCase);
            var notCompared = _recordedNow.TryGetValue(GameKey(game), out var made) && made.BuildId == known.BuildId ? made.Why
                : now.Unread.Count > 0 ? StockNotCompared.Unreadable : StockNotCompared.No;
            return new(changed, notCompared);
        }
    }

    /// <exception cref="InvalidOperationException">The record could not be saved; the message is Chinese.</exception>
    public void Accept(GameInstall game, IReadOnlySet<InstallTarget> managed)
    {
        lock (_gate)
        {
            if (Look(game) is not { } now || ReadModel() is not { } model) return;
            SaveOrThrow(model, Record(game, now, managed, Find(model, game)));
            // The player vouches for these files.
            _recordedNow.Remove(GameKey(game));
        }
    }

    /// <exception cref="InvalidOperationException">The record could not be saved; the message is Chinese.</exception>
    public void RecordAgainLater(GameInstall game)
    {
        lock (_gate)
        {
            if (ReadModel() is not { } model) return;
            // Without a build id the first check records in any case, even when the period is over by then.
            SaveOrThrow(model, new GameRecord(game.RootPath, string.Empty, [], [], []) { SteamAsked = _clock.GetUtcNow() });
        }
    }

    private void SaveOrThrow(FileModel model, GameRecord record)
    {
        try
        {
            Save(model, record);
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            throw new InvalidOperationException(Trf($"没能保存游戏原文件的记录，下次可能还会提示这些文件被改过：{e.Message}"), e).ForPlayer();
        }
    }

    // ---- the game folder ----

    private sealed class Listing
    {
        public Dictionary<string, Stamp> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Unread { get; } = [];

        public bool WasRead(string path) => !Unread.Any(folder => path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Null when there is nothing to compare: no build id, or the game folder is not there.</summary>
    private static Listing? Look(GameInstall game)
    {
        if (string.IsNullOrWhiteSpace(game.BuildId) || !Directory.Exists(game.RootPath)) return null;
        var listing = new Listing();
        List(GameFolders.Paks, name => GameFiles.HasStockName(name) && (GameFiles.IsPak(name) || GameFiles.IsIoStoreContainer(name)));
        List(GameFolders.Fmod, name => name.EndsWith(".bank", StringComparison.OrdinalIgnoreCase));
        List(GameFolders.Movies, name => name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));
        ListConfigs(GameConfigPaths.Root, 0);
        return listing;

        // The levels of difficulty lie one folder down.
        void ListConfigs(string folder, int depth)
        {
            List(folder, name => name.EndsWith(GameConfigPaths.Extension, StringComparison.OrdinalIgnoreCase));
            if (depth >= 4) return;
            try
            {
                foreach (var below in new DirectoryInfo(Path.Combine(game.RootPath, folder.Replace('/', Path.DirectorySeparatorChar))).EnumerateDirectories())
                    if ((below.Attributes & FileAttributes.ReparsePoint) == 0) ListConfigs(folder + "/" + below.Name, depth + 1);
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (Exception e) when (PathText.IsExpectedError(e))
            {
                listing.Unread.Add(folder);
            }
        }

        void List(string folder, Func<string, bool> isStock)
        {
            try
            {
                foreach (var file in new DirectoryInfo(Path.Combine(game.RootPath, folder.Replace('/', Path.DirectorySeparatorChar))).EnumerateFiles())
                    if (isStock(file.Name)) listing.Files[folder + "/" + file.Name] = new Stamp(file.Length, file.LastWriteTimeUtc.Ticks);
            }
            catch (DirectoryNotFoundException)
            {
                // Really gone, so its files count as missing.
            }
            catch (Exception e) when (PathText.IsExpectedError(e))
            {
                listing.Unread.Add(folder);
            }
        }
    }

    private static HashSet<string> OwnPaths(IReadOnlySet<InstallTarget> managed) =>
        managed.Where(t => t.Root == TargetRoot.Game).Select(t => t.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <param name="before">Keeps what is known about originals that one of our files covers at the moment.</param>
    private static GameRecord Record(GameInstall game, Listing now, IReadOnlySet<InstallTarget> managed, GameRecord? before)
    {
        var ours = OwnPaths(managed);
        var files = new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);
        var unknown = new List<string>();
        var covered = new List<string>();
        foreach (var (path, stamp) in now.Files)
        {
            if (!ours.Contains(path))
            {
                files[path] = stamp;
            }
            else if (before is not null && before.Files.TryGetValue(path, out var original))
            {
                files[path] = original;
                covered.Add(path);
            }
            else
            {
                unknown.Add(path);
            }
        }

        foreach (var (path, stamp) in before?.Files ?? [])
            if (!now.WasRead(path)) files[path] = stamp;
        return new GameRecord(game.RootPath, game.BuildId!.Trim(), files, unknown, covered);
    }

    private static bool Same(Stamp a, Stamp b) => a.Size == b.Size && Math.Abs(a.Time - b.Time) <= TimeTolerance;

    private static bool SameRecord(GameRecord a, GameRecord b) =>
        a.SteamAsked == b.SteamAsked && a.Files.Count == b.Files.Count && b.Files.All(f => a.Files.TryGetValue(f.Key, out var other) && other == f.Value)
        && a.Unknown.SequenceEqual(b.Unknown) && a.Covered.SequenceEqual(b.Covered);

    // ---- the record ----

    private static GameRecord? Find(FileModel model, GameInstall game) => model.Games.FirstOrDefault(g => SameFolder(g.Root, game.RootPath));

    private static string GameKey(GameInstall game) => Path.TrimEndingDirectorySeparator(game.RootPath);

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, Stamp> Copy(Dictionary<string, Stamp> files)
    {
        var copy = new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, stamp) in files) copy[path] = stamp;
        return copy;
    }

    /// <summary>Null when the file may not be replaced: a newer version wrote it, or it cannot be read right now.</summary>
    private FileModel? ReadModel()
    {
        var empty = new FileModel(FormatVersion, []);
        try
        {
            if (!File.Exists(RecordPath)) return empty;
            var bytes = File.ReadAllBytes(RecordPath);
            using (var document = JsonDocument.Parse(bytes))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("format", out var format)
                    || !format.TryGetInt32(out var number)) return empty;
                if (number > FormatVersion) return null;
            }

            var model = JsonSerializer.Deserialize<FileModel>(bytes, Json);
            if (model?.Games is null) return empty;
            var games = model.Games.Where(g => g is { Root: not null, BuildId: not null, Files: not null, Unknown: not null, Covered: not null } && g.Files.Values.All(s => s is not null))
                .Select(g => g with { Files = Copy(g.Files) }).ToList();
            return new FileModel(FormatVersion, games);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            // Only a cache of what the game folder looks like: start over like on the first run.
            return empty;
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return null;
        }
    }

    private void TrySave(FileModel model, GameRecord record)
    {
        try
        {
            Save(model, record);
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            // The next check tries again; a warning system must not get in the way of the program itself.
        }
    }

    /// <param name="record">Added, or put in place of the one for the same folder.</param>
    private void Save(FileModel model, GameRecord record)
    {
        var games = model.Games.Where(g => !SameFolder(g.Root, record.Root)).Append(record).ToList();
        Directory.CreateDirectory(_paths.DataRoot);
        var temporary = $"{RecordPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new FileModel(FormatVersion, games), Json));
            File.Move(temporary, RecordPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
