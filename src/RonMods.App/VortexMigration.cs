using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.App;

/// <summary>Reads only files named in deployment manifests found by the game folder check.</summary>
internal static class VortexMigration
{
    internal sealed record Item(string Root, string Relative, long Size, DateTime Modified, string? LinkTarget);
    internal sealed record Package(string Source, IReadOnlyList<Item> Files);

    private static string Invalid => Tr("部署记录无效或指向了不安全的路径，未复制文件。");

    // Both manifest fields and the location of the manifest itself are untrusted.
    private static string CheckedPath(string root, string relative, string? linkTarget = null)
    {
        var path = root;
        var deployed = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        foreach (var part in SafePath.Normalize(relative).Split('/'))
        {
            path = Path.Combine(path, part);
            if (path == deployed && linkTarget != null)
            {
                // Only the last component may be a link, and only to this file in this installation.
                var actual = new FileInfo(path).ResolveLinkTarget(false)?.FullName;
                if (!string.Equals(actual, linkTarget, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(Invalid);
                return CheckedAbsolute(linkTarget);
            }
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException(Invalid);
        }
        return path;
    }

    private static string CheckedAbsolute(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\") || path.StartsWith("//")) throw new InvalidDataException(Invalid);
        var root = Path.GetPathRoot(path)!;
        return CheckedPath(root, path[root.Length..]);
    }

    private static string? Staging(JsonElement record, string manifest)
    {
        if (record.TryGetProperty("gameId", out var game) && game.GetString() != "readyornot")
            throw new InvalidDataException(Invalid);
        if (!record.TryGetProperty("deploymentMethod", out var method) || method.GetString() != "symlink_activator") return null;
        var staging = CheckedAbsolute(record.GetProperty("stagingPath").GetString() ?? "");
        var target = record.GetProperty("targetPath").GetString();
        if (!string.Equals(Path.GetDirectoryName(manifest), target, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Invalid);
        using var stream = File.OpenRead(CheckedPath(staging, "__vortex_staging_folder"));
        using var marker = JsonDocument.Parse(stream);
        if (marker.RootElement.GetProperty("game").GetString() != "readyornot"
            || record.GetProperty("instance").GetString() is not { Length: > 0 } instance
            || marker.RootElement.GetProperty("instance").GetString() != instance) throw new InvalidDataException(Invalid);
        return staging;
    }

    private static bool Below(string root, string path, out string relative) =>
        SafePath.TryNormalize(Path.GetRelativePath(root, path), out relative, out _);

    internal static List<Package> Scan(GameInstall game, EnvironmentReport report, CancellationToken ct)
    {
        var groups = new Dictionary<string, Dictionary<string, Item>>(StringComparer.OrdinalIgnoreCase);
        var paths = report.Findings.Where(f => f.Kind == EnvironmentFindingKind.VortexManaged)
            .SelectMany(f => f.Paths).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var local = !Below(game.RootPath, path, out var manifest);
                if (local && !Below(game.LocalAppDataPath, path, out manifest)) throw new InvalidDataException(Invalid);
                var root = local ? game.LocalAppDataPath : game.RootPath;
                var name = Path.GetFileName(manifest);
                if (!name.StartsWith("vortex.deployment", StringComparison.OrdinalIgnoreCase)
                    || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(Invalid);
                using var stream = File.OpenRead(CheckedPath(root, manifest));
                using var document = JsonDocument.Parse(stream);
                var staging = Staging(document.RootElement, path);
                foreach (var file in document.RootElement.GetProperty("files").EnumerateArray())
                {
                    ct.ThrowIfCancellationRequested();
                    var source = file.GetProperty("source").GetString();
                    if (!SafePath.TryNormalize(source, out var key, out _) || key.Contains('/') || key != source)
                        throw new InvalidDataException(Invalid);
                    var relative = SafePath.Normalize(file.GetProperty("relPath").GetString() ?? "");
                    var linkTarget = staging == null ? null : Path.Combine(staging, key, relative.Replace('/', Path.DirectorySeparatorChar));
                    var target = file.TryGetProperty("target", out var t) ? t.GetString() : null;
                    if (!string.IsNullOrEmpty(target)) relative = SafePath.Normalize(target) + "/" + relative;
                    relative = SafePath.Normalize(Path.Combine(Path.GetDirectoryName(manifest)!, relative));
                    // Never sweep up personal saves or configuration files.
                    if (local && !(relative.StartsWith("Saved/Paks/", StringComparison.OrdinalIgnoreCase)
                        && relative.EndsWith(".pak", StringComparison.OrdinalIgnoreCase))) continue;
                    if (!groups.TryGetValue(key, out var files)) groups[key] = files = new(StringComparer.OrdinalIgnoreCase);
                    var info = new FileInfo(CheckedPath(root, relative, linkTarget));
                    files.TryAdd(relative, new(root, relative, info.Length, info.LastWriteTimeUtc, linkTarget));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new ManagerException(Trf($"无法读取 Vortex 部署记录或其中的文件：{path}。请在 Vortex 中检查部署，再回来刷新。"), ex);
            }
        }
        return groups.Select(g => new Package(g.Key, g.Value.Values.ToList())).ToList();
    }

    /// <summary>Stage one source at a time. The normal folder importer handles analysis and code warnings.</summary>
    internal static async Task<string> CopyAsync(Package package, string temporary, CancellationToken ct)
    {
        var folder = Path.Combine(temporary, package.Source);
        foreach (var file in package.Files)
        {
            ct.ThrowIfCancellationRequested();
            var path = CheckedPath(file.Root, file.Relative, file.LinkTarget);
            var destination = Path.Combine(folder, file.Relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var input = File.OpenRead(path);
            await using var output = File.Open(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output, ct).ConfigureAwait(false);
            if (output.Length != file.Size || File.GetLastWriteTimeUtc(path) != file.Modified)
                throw new ManagerException(Tr("复制期间部署文件发生变化，请刷新后重试。"));
        }
        return folder;
    }
}
