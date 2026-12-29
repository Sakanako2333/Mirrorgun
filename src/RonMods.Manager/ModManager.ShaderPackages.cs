using System.Security.Cryptography;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Shader packages that presets need and do not bring, see <see cref="ReShadePackages"/>. They lie in our copy of ReShade, take no row in
/// the list, and only those that an enabled preset needs are in the game.
/// </summary>
public sealed partial class ModManager
{
    /// <param name="Folder">Holds the checked files.</param>
    private sealed record FetchedPackage(ReShadePackage Package, string Folder);

    // ---- what goes into the game ----

    /// <summary>
    /// Adds the packages in the library that have what the enabled presets lack. Whatever a mod or the player has of the same place or
    /// name stays: an effect that is there twice would be drawn twice.
    /// </summary>
    /// <param name="keep">Files in the game that stay as they are: those beside a ReShade that the player put in.</param>
    private void AddPackages(List<DesiredFile> files, ModPackage core, IReadOnlySet<string> foreign, Func<InstallTarget, bool> keep)
    {
        // The standard shaders are one more package here; they are missing only beside a ReShade that was put in by hand without them.
        var shelves = core.InstallFiles.Where(f => f.Kind == FileKind.ReShadeShader).ToLookup(f => ReShadePackages.IdOf(f) ?? string.Empty);
        if (shelves.Count == 0) return;
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var shelf in shelves)
            foreach (var file in shelf.Where(f => shelf.Key.Length == 0 || !ReShadePackages.IsStandard(HealthCheck.NameOf(f.Target!.RelativePath)))) owners.TryAdd(HealthCheck.NameOf(file.Target!.RelativePath), shelf.Key);

        // As the author made it, and as the player changed it in the game.
        var effects = files.Where(f => f.Kind == FileKind.ReShadePreset)
            .SelectMany(f => new[] { ReadPreset(f.SourcePath, []), ReadPreset(_game!.Resolve(f.Target), []) }).SelectMany(p => p?.Effects ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var used = new HashSet<string>();
        while (true)
        {
            var shaders = files.Where(f => f.Kind == FileKind.ReShadeShader).ToLookup(f => HealthCheck.NameOf(f.Target.RelativePath), StringComparer.OrdinalIgnoreCase);
            var there = shaders.Select(g => g.Key).Concat(foreign).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var next = effects.Where(e => !there.Contains(e)).Concat(MissingParts(effects, shaders, there, []))
                
                .SelectMany(n => (ReShadePackages.Of(n) is { } known && shelves.Contains(known.Id) ? known.Id : owners.GetValueOrDefault(n)) is { } owner
                    ? (ReShadePackages.ById(owner) is { } package ? ReShadePackages.NeedsOf(package, n) : []).Prepend(owner) : []).Where(shelves.Contains).Where(used.Add).ToArray();
            if (next.Length == 0) return;
            var places = files.Select(f => f.Target).ToHashSet();
            foreach (var file in next.SelectMany(id => shelves[id]))
            {
                var wanted = new DesiredFile(IModStore.ReShadeId, ReShadeName, store.GetSourcePath(core, file), file.Target!, FileKind.ReShadeShader, file.Size);
                if (!places.Contains(wanted.Target) && !keep(wanted.Target) && !(ReShadePackages.IdOf(file) is null && foreign.Contains(HealthCheck.NameOf(wanted.Target.RelativePath))) && (!IsEffect(wanted) || there.Add(HealthCheck.NameOf(wanted.Target.RelativePath)))) files.Add(wanted);
            }
        }
    }

    /// <summary>The effect is there, but not the package it leans on, for example because that one could not be downloaded.</summary>
    private static bool LacksOthers(string effect, IReadOnlySet<string> have) =>
        ReShadePackages.Of(effect) is { } package && have.Contains(package.Id) && ReShadePackages.NeedsOf(package, effect).Any(id => !have.Contains(id));

    /// <summary>
    /// Our copy of ReShade, or null when its own files are not as they should be. A damaged package is left out: it can be fetched again,
    /// and the others go on.
    /// </summary>
    private ModPackage? UsableReShade(bool libraryThere)
    {
        if (store.ReShade is not { } core || !libraryThere) return store.ReShade;
        var good = core.InstallFiles.GroupBy(f => ReShadePackages.IdOf(f) ?? string.Empty).Where(g => g.All(f => IsUnchanged(core, f))).ToDictionary(g => g.Key, g => g.ToArray());
        return !good.ContainsKey(string.Empty) ? null : good.Values.Sum(g => g.Length) == core.Files.Count ? core : core with { Files = [.. good.Values.SelectMany(g => g)] };
    }

    /// <summary>Tells for every row which of its missing shaders can be fetched, and returns the packages with them.</summary>
    private IReadOnlyList<ReShadePackage> MarkFetchable(List<ModRow> rows, ModPackage? core)
    {
        var have = ReShadePackages.In(core);
        bool CanCome(string name) => ReShadePackages.Of(name) is { } package && (!have.Contains(package.Id) || LacksOthers(name, have));
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].MissingShaders.Where(CanCome).ToArray() is { Length: > 0 } names) rows[i] = rows[i] with { FetchableShaders = names };
        return ReShadePackages.For(rows.SelectMany(r => r.FetchableShaders)).Where(p => !have.Contains(p.Id)).ToArray();
    }

    // ---- download ----

    /// <summary>One after the other: they come from the same site. What cannot be had does not keep the others away.</summary>
    private static async Task<(List<FetchedPackage> Fetched, List<(string Name, string Why)> Failed)> FetchPackages(IReShadeSetup setup, IReadOnlyList<ReShadePackage> packages, string folder, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var fetched = new List<FetchedPackage>();
        var failed = new List<(string, string)>();
        foreach (var package in packages)
        {
            ct.ThrowIfCancellationRequested();
            try { fetched.Add(new(package, await setup.FetchPackageAsync(package, folder, progress, ct).ConfigureAwait(false))); }
            catch (ManagerException e) { failed.Add((package.Name, e.Message)); }
        }
        return (fetched, failed);
    }

    private static ManagerException NotAll(List<(string Name, string Why)> failed, bool someKept) => new(Language.Append(
        Trf($"有 {failed.Count} 个着色器包没有下载成功：{string.Join(Tr("、"), failed.Select(f => f.Name))}。{failed[0].Why}"),
        someKept ? Tr("其余的已经存进 Mod 库。可以再点一次，只会下载还缺的。") : Tr("可以再点一次。")));

    public async Task DownloadShadersAsync(IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var state = RequireState();
        if (reShadeSetup is null) throw new ManagerException(Tr("现在不能自动下载着色器。请看预设作者的说明，自己装上缺的着色器。"));
        if (state.ReShade.Core is null)
        {
            await DownloadReShadeAsync(progress, ct).ConfigureAwait(false);
            return;
        }
        if (store.LibraryProblem is { } problem) throw new ManagerException(problem);
        if (state.ReShade.Fetchable.Count == 0 && !state.ReShade.LacksStandard) return;
        var folder = TemporaryFolder();
        try
        {
            // Beside the queue: a slow connection must not hold up anything else.
            string? standard = null;
            var (fetched, failed) = await Outside(Tr("下载着色器"), ct, async () =>
            {
                var all = await FetchPackages(reShadeSetup, state.ReShade.Fetchable, folder, progress, ct).ConfigureAwait(false);
                if (!state.ReShade.LacksStandard) return all;
                try { standard = await reShadeSetup.FetchStandardAsync(folder, progress, ct).ConfigureAwait(false); }
                catch (ManagerException e) { all.Failed.Add((Tr("公共着色器"), e.Message)); }
                return all;
            }).ConfigureAwait(false);
            var someKept = fetched.Count > 0 || standard is not null;
            if (someKept) await Enqueue(Tr("保存着色器"), ct, op => { KeepPackages(op, fetched, standard); return Task.CompletedTask; }).ConfigureAwait(false);
            if (failed.Count > 0) throw NotAll(failed, someKept);
        }
        finally
        {
            DeleteLeftovers(folder);
        }
    }

    /// <summary>The same copy of ReShade with more on its shelf.</summary>
    private void KeepPackages(Op op, IReadOnlyList<FetchedPackage> fetched, string? standard)
    {
        RequireLibrary();
        if (UsableReShade(libraryThere: true) is not { } core)
            throw new ManagerException(Tr("Mod 库里的 ReShade 刚才被移除或改动了，所以没有保存着色器。请再点一次“下载 ReShade”。"));
        var staging = store.CreateStagingFolder();
        var handedOver = false;
        try
        {
            var files = core.InstallFiles.Where(f => !fetched.Any(p => p.Package.Id == ReShadePackages.IdOf(f)) && (standard is null || !ReShadePaths.FitsStandard(f.Target!))).ToList();
            foreach (var file in files) CopyInto(staging, file.LibraryPath, store.GetSourcePath(core, file));
            files.AddRange(AddFetched(staging, fetched));
            if (standard is not null) files.AddRange(AddStandard(staging, standard));
            op.Mutated = true;
            store.SetReShade(staging, core.Version, core.Source, files);
            handedOver = true;
        }
        finally
        {
            if (!handedOver) DeleteLeftovers(staging);
        }
    }

    private static List<ModFile> AddFetched(string staging, IReadOnlyList<FetchedPackage> fetched)
    {
        var result = new List<ModFile>();
        foreach (var (package, folder) in fetched)
            foreach (var file in package.Files)
            {
                var place = $"{ReShadePackages.FolderName}/{package.Id}/{file.Path}";
                CopyInto(staging, place, InStaging(folder, file.Path));
                result.Add(new ModFile(place, FileKind.ReShadeShader, InstallTarget.Create(TargetRoot.Game, $"{ReShadePaths.ShaderRoot}/{file.Path}"), file.Size, true));
            }
        return result;
    }

    /// <summary>For a new dll: the packages the library has already, each only when it is complete and unchanged.</summary>
    private List<ModFile> CarryPackages(string staging, IReadOnlyList<FetchedPackage> fetched)
    {
        if (store.ReShade is not { } old) return [];
        var result = new List<ModFile>();
        foreach (var shelf in old.InstallFiles.Where(f => ReShadePackages.IdOf(f) is not null).GroupBy(f => ReShadePackages.IdOf(f)!).Where(g => fetched.All(p => p.Package.Id != g.Key)))
        {
            if (!shelf.All(f => IsUnchanged(old, f))) continue;
            foreach (var file in shelf) CopyInto(staging, file.LibraryPath, store.GetSourcePath(old, file));
            result.AddRange(shelf);
        }
        return result;
    }

    private static void CopyInto(string staging, string place, string from)
    {
        var to = InStaging(staging, place);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, overwrite: true);
    }

    // ---- hashes ----

    /// <summary>
    /// The dll of a loader is read every time. Shaders can be hundreds, run on the graphics card only and are asked about at every
    /// refresh, so size and time are enough once the content was looked at.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Size, DateTime Stamp, string Sha256)> _shaderHashes = new(StringComparer.OrdinalIgnoreCase);

    private bool IsUnchanged(ModPackage loader, ModFile file)
    {
        var path = store.GetSourcePath(loader, file);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != file.Size) return false;
            if (file.Sha256 is not { } known) return true;
            if (file.Kind == FileKind.ReShadeShader && _shaderHashes.TryGetValue(path, out var seen) && seen.Size == info.Length && seen.Stamp == info.LastWriteTimeUtc)
                return string.Equals(seen.Sha256, known, StringComparison.OrdinalIgnoreCase);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var sha256 = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (file.Kind == FileKind.ReShadeShader) _shaderHashes[path] = (info.Length, info.LastWriteTimeUtc, sha256);
            return string.Equals(sha256, known, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            NoteIfHeld(e, path);
            return false;
        }
    }
}
