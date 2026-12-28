using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.App;

/// <summary>Reads only files named in deployment manifests found by the game folder check.</summary>
internal static class VortexMigration
{
    internal sealed record Item(string Root, string Relative, long Size, DateTime Modified, string? LinkTarget);
    internal sealed record Package(string Source, IReadOnlyList<Item> Files);

    /// <param name="Packages">In the load order Vortex gave them.</param>
    /// <param name="Unusable">Sources that are left out as a whole, with the reason: half a mod would look like a complete one.</param>
    internal sealed record Found(IReadOnlyList<Package> Packages, IReadOnlyList<(string Source, string Reason)> Unusable);

    /// <summary>What is there now is not what Vortex deployed. An IOException, because it concerns this one file like any other failure to read it.</summary>
    private sealed class ChangedFileException : IOException;

    private static string Invalid => Tr("部署记录无效或指向了不安全的路径，未复制文件。");
    private static string Changed => Tr("它在游戏里的文件已经不是 Vortex 部署的那份，可能是 Steam 更新或验证了游戏。请在 Vortex 里重新部署后再迁移，或者用原压缩包导入。");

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
                // Only the last component may be a link, and only to this file in this installation. Any other is not followed.
                var actual = new FileInfo(path).ResolveLinkTarget(false)?.FullName;
                if (!string.Equals(actual, linkTarget, StringComparison.OrdinalIgnoreCase)) throw new ChangedFileException();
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
        // The second is "Symlink Deployment (Run as Administrator)". All others leave real files in the game folder.
        if (!record.TryGetProperty("deploymentMethod", out var method) || method.GetString() is not ("symlink_activator" or "symlink_activator_elevated")) return null;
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

    /// <summary>
    /// Vortex notes when each file was last modified and takes it for its own only while that still fits to the second. After Steam
    /// has verified the game, a replaced sound or video is the original again, and that is no mod.
    /// </summary>
    private static bool IsDeployed(JsonElement file, DateTime modified) =>
        !file.TryGetProperty("time", out var time) || time.ValueKind != JsonValueKind.Number
        || Math.Abs((modified - DateTime.UnixEpoch).TotalMilliseconds - time.GetDouble()) < 1000;

    internal static Found Scan(GameInstall game, EnvironmentReport report, CancellationToken ct)
    {
        var groups = new Dictionary<string, Dictionary<string, Item>>(StringComparer.OrdinalIgnoreCase);
        var unusable = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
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
                    try
                    {
                        var info = new FileInfo(CheckedPath(root, relative, linkTarget));
                        var item = new Item(root, relative, info.Length, info.LastWriteTimeUtc, linkTarget);
                        if (!IsDeployed(file, item.Modified)) throw new ChangedFileException();
                        if (!groups.TryGetValue(key, out var files)) groups[key] = files = new(StringComparer.OrdinalIgnoreCase);
                        files.TryAdd(relative, item);
                    }
                    // One mod that is not complete any more is no reason to refuse all the others.
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        unusable.TryAdd(key, ex switch
                        {
                            ChangedFileException => Changed,
                            FileNotFoundException or DirectoryNotFoundException => Trf($"它的文件 {Path.GetFileName(relative)} 已经不在游戏里。请在 Vortex 里重新部署后再迁移，或者用原压缩包导入。"),
                            _ => Trf($"读不到它的文件 {Path.GetFileName(relative)}：{ex.Message}"),
                        });
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new ManagerException(Trf($"无法读取 Vortex 部署记录或其中的文件：{path}。请在 Vortex 中检查部署，再回来刷新。"), ex);
            }
        }
        // Vortex orders paks with a prefix of the folder (AAA-, AAB-), the manifest keeps no order. What is imported later wins here as well.
        var packages = groups.Where(g => !unusable.ContainsKey(g.Key)).Select(g => new Package(g.Key, g.Value.Values.ToList()))
            .OrderBy(LoadPosition, StringComparer.OrdinalIgnoreCase).ToList();
        return new Found(packages, unusable.Select(u => (u.Key, u.Value)).ToList());
    }

    /// <summary>Empty for mods without a pak, which have no place in the load order.</summary>
    private static string LoadPosition(Package package) =>
        package.Files.Select(f => f.Relative).Where(f => f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)).Min(StringComparer.OrdinalIgnoreCase) ?? string.Empty;

    /// <summary>Stage one source at a time. The normal folder importer handles analysis and code warnings.</summary>
    internal static async Task<string> CopyAsync(Package package, string temporary, CancellationToken ct)
    {
        var folder = Path.Combine(temporary, package.Source);
        try
        {
            foreach (var file in package.Files)
            {
                ct.ThrowIfCancellationRequested();
                var path = CheckedPath(file.Root, file.Relative, file.LinkTarget);
                var destination = Path.Combine(folder, file.Relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using var input = File.OpenRead(path);
                await using var output = File.Open(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
                if (output.Length != file.Size || File.GetLastWriteTimeUtc(path) != file.Modified) throw new ChangedFileException();
            }
        }
        catch (Exception ex) when (ex is ChangedFileException or FileNotFoundException or DirectoryNotFoundException)
        {
            throw new ManagerException(Tr("复制期间部署文件发生变化，请刷新后重试。"), ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ManagerException(Trf($"没能复制它的文件：{ex.Message}"), ex);
        }
        return folder;
    }
}
