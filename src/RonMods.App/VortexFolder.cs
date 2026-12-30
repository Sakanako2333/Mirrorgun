using System.Globalization;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.App;

/// <summary>
/// Finds what Vortex has downloaded for the game. It only reads: the folder with the archives, the records Vortex leaves in the game, and the copy
/// of its settings that it writes as a file. The database of Vortex itself is locked while it runs and is left alone. All that is read here only
/// decides what is shown, so whatever cannot be read costs a mark and nothing else.
/// </summary>
internal static class VortexFolder
{
    private const string Game = "readyornot";
    private const long MaxBackup = 512L << 20;
    /// <summary>What a download is called until it is complete.</summary>
    private const string Unfinished = "__vortex_tmp_";
    /// <summary>What Vortex itself takes for a download.</summary>
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".tar", ".gz", ".gzip", ".tgz", ".bz2", ".bzip2", ".tbz2", ".xz", ".txz", ".lzma", ".lzh", ".z", ".zst", ".zstd", ".cab", ".arj", ".z01", ".r00", ".001", ".fomod", ".dazip",
    };

    /// <summary>None of these can be looked into here. They are kept as they are.</summary>
    private static readonly HashSet<string> Closed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tar", ".gz", ".gzip", ".tgz", ".bz2", ".bzip2", ".tbz2", ".xz", ".txz", ".lzma", ".lzh", ".z", ".zst", ".zstd", ".cab", ".arj",
    };

    /// <param name="Downloads">Where the archives of all games are; null when the settings do not say.</param>
    /// <param name="ArchiveOf">File name of the archive by the folder Vortex has unpacked it to.</param>
    /// <param name="Instance">Every installation of Vortex has another one. It is in its settings, in its download folder and in its records.</param>
    private sealed record Settings(string? Downloads, IReadOnlyDictionary<string, string> ArchiveOf, string? Instance);

    private sealed record Candidate(string Folder, string? Instance, bool IsFromSettings);

    /// <param name="vortexFolders">See <see cref="IAppPaths.VortexFolders"/>.</param>
    /// <param name="picked">The folder the player has picked. Null: look for it.</param>
    /// <param name="records">See <see cref="VortexRecords"/>.</param>
    /// <param name="onlyInside">See <see cref="IAppPaths.OnlyInside"/>. What the player picks is no worse than what they drop into the window.</param>
    public static VortexDownloads Look(IReadOnlyList<string> vortexFolders, string? picked, IReadOnlyList<string> records, CancellationToken ct, string? onlyInside = null)
    {
        var used = InUse(records, ct);
        // Settings that are left from another installation say nothing about what is in the game now.
        bool IsOther(string? instance) => instance is not null && used.Instances.Count > 0 && !used.Instances.Contains(instance);
        var settings = new List<Settings>();
        var candidates = new List<Candidate>();
        foreach (var vortex in vortexFolders)
        {
            ct.ThrowIfCancellationRequested();
            var found = ReadSettings(vortex, ct);
            if (found is not null && !IsOther(found.Instance)) settings.Add(found);
            if (found?.Downloads is { } downloads) Add(downloads, true);
            Add(Path.Combine(vortex, "downloads"), false);
            void Add(string folder, bool isFromSettings)
            {
                if (onlyInside is null || IsInside(folder, onlyInside)) candidates.Add(new(Path.Combine(folder, Game), InstanceOf(Path.Combine(folder, Game)) ?? found?.Instance, isFromSettings));
            }
        }
        if (picked is not null) candidates = [new(OfGame(picked), InstanceOf(OfGame(picked)), false)];

        Candidate? chosen = null;
        string? problem = null, missing = null;
        List<FileInfo> files = [];
        // The settings may be old. A folder with something in it counts more than one that is only there.
        foreach (var candidate in candidates.OrderBy(c => IsOther(c.Instance)))
        {
            ct.ThrowIfCancellationRequested();
            var (there, trouble) = List(candidate.Folder);
            if (there is null && candidate.IsFromSettings && !IsOther(candidate.Instance)) missing ??= candidate.Folder;
            if (there is null && trouble is null) continue;
            if (chosen is null || there is { Count: > 0 }) (chosen, problem, files) = (candidate, trouble, there ?? []);
            if (files.Count > 0) break;
        }

        var inUse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var without = new List<string>();
        foreach (var source in used.Sources.Order(StringComparer.CurrentCultureIgnoreCase))
            if (chosen is not null && !IsOther(chosen.Instance) && ArchivesOf(source, settings, files) is { Count: > 0 } archives) inUse.UnionWith(archives);
            else without.Add(source);
        return new VortexDownloads(chosen?.Folder,
            [.. files.Select(f => new VortexArchive(f.FullName, f.Length, inUse.Contains(f.Name)) { IsClosed = Closed.Contains(f.Extension) })
                .OrderByDescending(a => a.InUse).ThenBy(a => Path.GetFileName(a.Path), StringComparer.CurrentCultureIgnoreCase)],
            without) { MarksMayBeMissing = !used.Complete, Problem = problem, MissingFolder = missing == chosen?.Folder ? null : missing };
    }

    /// <summary>A quick look, to know whether to offer it.</summary>
    public static bool MayHaveDownloads(string vortex)
    {
        try { return Directory.Exists(Path.Combine(vortex, "downloads", Game)) || Directory.Exists(Path.Combine(vortex, "temp", "state_backups_full")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static bool IsInside(string folder, string parent) =>
        (Path.GetFullPath(folder) + Path.DirectorySeparatorChar).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Vortex has a folder for every game in its download folder. The player may pick either.</summary>
    private static string OfGame(string picked) => Path.Combine(picked, Game) is var below && Directory.Exists(below) ? below : picked;

    /// <returns>Null and nothing: there is no such folder.</returns>
    private static (List<FileInfo>? Files, string? Problem) List(string folder)
    {
        try
        {
            return (new DirectoryInfo(folder) is { Exists: true } there
                ? WithoutLaterParts([.. there.EnumerateFiles().Where(f => Extensions.Contains(f.Extension) && !f.Name.StartsWith(Unfinished, StringComparison.OrdinalIgnoreCase))]) : null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, ex.Message); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return (null, null); }
    }

    /// <summary>An archive in several files is read from its first one, which finds the others.</summary>
    private static List<FileInfo> WithoutLaterParts(List<FileInfo> files)
    {
        var names = files.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. files.Where(f =>
        {
            var stem = Path.GetFileNameWithoutExtension(f.Name);
            if (f.Extension.Equals(".r00", StringComparison.OrdinalIgnoreCase)) return !names.Contains(stem + ".rar");
            if (f.Extension.Equals(".z01", StringComparison.OrdinalIgnoreCase)) return !names.Contains(stem + ".zip");
            var part = Path.GetExtension(stem);
            if (!f.Extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) || !part.StartsWith(".part", StringComparison.OrdinalIgnoreCase) || !int.TryParse(part[".part".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return true;
            return number == 1 || !names.Contains($"{Path.GetFileNameWithoutExtension(stem)}.part{1.ToString("D" + (part.Length - ".part".Length), CultureInfo.InvariantCulture)}.rar");
        })];
    }

    /// <summary>More than one when only the name tells and several have it.</summary>
    private static List<string> ArchivesOf(string source, IEnumerable<Settings> settings, IReadOnlyList<FileInfo> files)
    {
        // Vortex knows which one it was. When that is gone, another of a similar name is not it.
        if (settings.Select(s => s.ArchiveOf.GetValueOrDefault(source)).FirstOrDefault(f => f is not null) is { } said) return [.. files.Select(f => f.Name).Where(n => n.Equals(said, StringComparison.OrdinalIgnoreCase))];
        // The folder is called like the archive. One that was installed a second time has "+" and a name behind that.
        List<string> Alike(string name) => [.. files.Select(f => f.Name).Where(n => Path.GetFileNameWithoutExtension(n).Equals(name, StringComparison.OrdinalIgnoreCase))];
        return Alike(source) is { Count: > 0 } same ? same : source.LastIndexOf('+') is > 0 and var plus ? Alike(source[..plus]) : [];
    }

    // ---- what Vortex wrote down ----

    /// <summary>The mods that have files in the game now, called like their folders in Vortex.</summary>
    private static (HashSet<string> Sources, HashSet<string> Instances, bool Complete) InUse(IEnumerable<string> records, CancellationToken ct)
    {
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var instances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var complete = true;
        foreach (var record in records)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var stream = File.OpenRead(record);
                using var document = JsonDocument.Parse(stream);
                if (Get(document.RootElement, "gameId") is { ValueKind: JsonValueKind.String } game && game.GetString() != Game) continue;
                if (Text(document.RootElement, "instance") is { } instance) instances.Add(instance);
                if (Get(document.RootElement, "files") is not { ValueKind: JsonValueKind.Array } files)
                {
                    complete = false;
                    continue;
                }
                foreach (var file in files.EnumerateArray())
                    if (Text(file, "source") is { } source) sources.Add(source);
                    else complete = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { complete = false; }
        }
        return (sources, instances, complete);
    }

    /// <summary>
    /// The newest of the copies Vortex keeps of its settings. There is much in it that is nobody's business, and older versions may have written the
    /// login to Nexus as well: only these few values are taken out, and nothing else of it goes into a message or a log.
    /// </summary>
    private static Settings? ReadSettings(string vortex, CancellationToken ct)
    {
        try
        {
            var backups = new DirectoryInfo(Path.Combine(vortex, "temp", "state_backups_full"));
            if (!backups.Exists) return null;
            foreach (var backup in backups.EnumerateFiles("*.json").Where(f => f.Length is > 0 and <= MaxBackup).OrderByDescending(f => f.LastWriteTimeUtc))
            {
                ct.ThrowIfCancellationRequested();
                // One that was interrupted while it was written says nothing. The one before may.
                try
                {
                    using var stream = new FileStream(backup.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var document = JsonDocument.Parse(stream);
                    return Read(document.RootElement, vortex);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    /// <summary>Vortex marks its download folder, the one above those of the games.</summary>
    private static string? InstanceOf(string folder)
    {
        foreach (var place in new[] { Path.GetDirectoryName(folder), folder })
            try
            {
                if (place is null || new FileInfo(Path.Combine(place, "__vortex_downloads_folder")) is not { Exists: true, Length: < 4096 } mark) continue;
                using var document = JsonDocument.Parse(File.ReadAllText(mark.FullName));
                if (Text(document.RootElement, "instance") is { } instance) return instance;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { }
        return null;
    }

    private static Settings Read(JsonElement state, string vortex)
    {
        var archives = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Get(state, "persistent", "mods", Game) is { ValueKind: JsonValueKind.Object } mods && Get(state, "persistent", "downloads", "files") is { ValueKind: JsonValueKind.Object } files)
        {
            // Not looked up one by one: there can be thousands of both.
            var places = new Dictionary<string, string>();
            foreach (var download in files.EnumerateObject())
                if (Text(download.Value, "localPath") is { } place) places[download.Name] = place;
            foreach (var mod in mods.EnumerateObject())
                if (Text(mod.Value, "archiveId") is { } id && places.TryGetValue(id, out var local))
                    archives[Text(mod.Value, "installationPath") ?? mod.Name] = local[(local.LastIndexOfAny(['/', '\\']) + 1)..];
        }
        return new Settings(Resolve(Get(state, "settings", "downloads") is { } downloads ? Text(downloads, "path") : null, vortex), archives, Get(state, "app") is { } app ? Text(app, "instanceId") : null);
    }

    /// <summary>As Vortex does it: with {USERDATA} and {USERNAME} in it, and below its own folder when it is not a full path.</summary>
    private static string? Resolve(string? pattern, string vortex)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return null;
        var path = pattern.Replace("{USERDATA}", vortex, StringComparison.OrdinalIgnoreCase).Replace("{USERNAME}", Environment.UserName, StringComparison.OrdinalIgnoreCase);
        try { return Path.GetFullPath(path, Path.GetFullPath(vortex)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    private static JsonElement? Get(JsonElement from, params ReadOnlySpan<string> path)
    {
        foreach (var name in path)
            if (from.ValueKind != JsonValueKind.Object || !from.TryGetProperty(name, out from)) return null;
        return from;
    }

    private static string? Text(JsonElement from, string name) => Get(from, name) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text ? text : null;
}
