using System.Globalization;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Manager;

public sealed partial class ModManager
{
    /// <summary>Mods whose library files are being read outside the queue, with the number of readers. Lock before use.</summary>
    private readonly Dictionary<Guid, int> _exporting = [];

    private void RequireNotExporting(ModPackage mod, string action)
    {
        lock (_exporting)
            if (_exporting.ContainsKey(mod.Id))
                throw new ManagerException(Trf($"“{mod.Name}”正在导出，现在不能{action}。什么都没有改动，请等导出完成或取消导出后再试。"));
    }

    private static bool IsHollow(ModPackage mod) => (!mod.InstallFiles.Any() && !mod.WaitsForPlace) || mod.Ue4ss is { NeedsReimport: true };

    private static void RequireDestination(string destination)
    {
        if (string.IsNullOrWhiteSpace(destination)) throw new ManagerException(Tr("没有选择导出的位置，没有生成文件。"));
    }

    private sealed record ExportJob(IReadOnlyList<ModPackage> Mods, IReadOnlyDictionary<(Guid, string), string> Paths);

    /// <summary>
    /// Copying gigabytes would hold up the queue, so only this preparation runs in it. Meanwhile everything except
    /// removing or updating an exported mod is harmless: other operations only read the library files.
    /// Nothing may fail between this and <see cref="RunExport"/>, which releases the mods again.
    /// </summary>
    private ExportJob TakeForExport(IReadOnlyList<ModPackage> mods)
    {
        var paths = new Dictionary<(Guid, string), string>();
        foreach (var mod in mods)
            foreach (var file in mod.Files) paths[(mod.Id, file.LibraryPath)] = store.GetSourcePath(mod, file);
        lock (_exporting)
            foreach (var mod in mods) _exporting[mod.Id] = _exporting.GetValueOrDefault(mod.Id) + 1;
        return new ExportJob(mods, paths);
    }

    private async Task RunExport(string what, ExportJob job, CancellationToken ct, Func<Func<ModPackage, ModFile, string>, Task> write)
    {
        try
        {
            await Outside(what, ct, async () =>
            {
                await write((mod, file) => job.Paths[(mod.Id, file.LibraryPath)]).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);
        }
        finally
        {
            lock (_exporting)
                foreach (var mod in job.Mods)
                    if (--_exporting[mod.Id] == 0) _exporting.Remove(mod.Id);
        }
    }

    public async Task ExportGroupAsync(Guid groupId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct, bool withNotes = false)
    {
        var (name, buildId, job) = await Enqueue(Tr("导出分组"), ct, _ =>
        {
            RequireDestination(destination);
            RequireLibrary();
            var group = FindGroup(groupId);
            var members = group.ModIds.ToHashSet();
            var byId = Library().ToDictionary(m => m.Id);
            var mods = Normalize(store.ActiveProfile, store.Mods).Order.Where(members.Contains).Select(id => byId[id]).ToArray();
            if (mods.Length == 0) throw new ManagerException(Trf($"分组“{group.Name}”里没有 Mod，没有生成文件。请先把 Mod 加入分组。"));
            var hollow = mods.Where(IsHollow).Select(m => $"“{m.Name}”").ToArray();
            var empty = mods.Where(HasNothingToInstall).Select(m => $"“{m.Name}”").ToArray();
            if (empty.Length > 0)
                throw new ManagerException(Trf($"这些 Mod 里没有能装进游戏的文件，不能导出：{string.Join(Tr("、"), empty)}。没有生成文件。请先把它们移出分组。"));
            if (hollow.Length > 0)
                throw new ManagerException(Trf($"这些 Mod 的文件不在 Mod 库里，或者不完整，不能导出：{string.Join(Tr("、"), hollow)}。没有生成文件。请先把它们移出分组，或者重新导入后再试。"));
            return Task.FromResult((group.Name, _game?.BuildId, TakeForExport(mods)));
        }, publish: false).ConfigureAwait(false);
        await RunExport(Tr("导出分组"), job, ct, source => packs.ExportAsync(name, job.Mods, source, buildId, destination, progress, ct, withNotes)).ConfigureAwait(false);
    }

    /// <summary>
    /// One damaged mod must not keep a friend from getting the other thirty, so it is left out here and named. A group is
    /// refused instead: there the player picked every mod for the file.
    /// </summary>
    public async Task<IReadOnlyList<string>> ExportProfileAsync(Guid profileId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct, bool withNotes = false)
    {
        var (name, buildId, leftOut, job) = await Enqueue(Tr("导出方案"), ct, async _ =>
        {
            RequireDestination(destination);
            RequireLibrary();
            var profile = Normalize(store.Profiles.FirstOrDefault(p => p.Id == profileId) ?? throw new ManagerException(Tr("找不到这个方案，它可能已经被删除。没有生成文件。")), store.Mods);
            var byId = Library(profile).ToDictionary(m => m.Id);
            var enabled = profile.Order.Where(profile.Enabled.Contains).Select(id => byId[id]).ToArray();
            if (enabled.Length == 0) throw new ManagerException(Trf($"方案“{profile.Name}”里没有启用的 Mod，没有生成文件。"));
            var (mods, without) = (new List<ModPackage>(), new List<string>());
            foreach (var mod in enabled)
                if (IsHollow(mod) || !await IsAsImported(mod, ct).ConfigureAwait(false)) without.Add(mod.Name);
                else mods.Add(mod);
            if (mods.Count == 0) throw new ManagerException(Trf($"方案“{profile.Name}”里启用的 Mod 都没有能装进游戏的文件，或者文件不完整、被改过，不能导出，没有生成文件。文件不完整或被改过的，请重新导入之后再试。"));
            return (profile.Name, _game?.BuildId, without, TakeForExport(mods));
        }, publish: false).ConfigureAwait(false);
        await RunExport(Tr("导出方案"), job, ct, source => packs.ExportAsync(name, job.Mods, source, buildId, destination, progress, ct, withNotes)).ConfigureAwait(false);
        return leftOut;
    }

    /// <summary>
    /// Whether the library still has every file that would be handed on, as it came. The export looks again while it copies, but
    /// there one file ends all of it.
    /// </summary>
    private async Task<bool> IsAsImported(ModPackage mod, CancellationToken ct)
    {
        foreach (var file in (mod.WaitsForPlace ? mod.WithDlls(true) : mod).InstallFiles.Where(f => !IsLoader(f.Kind)))
        {
            var path = store.GetSourcePath(mod, file);
            if (new FileInfo(path) is not { Exists: true } info || info.Length != file.Size) return false;
            // Only known for small files, such as scripts.
            if (file.Sha256 is { } known && !string.Equals(await HashFile(path, ct).ConfigureAwait(false), known, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    // ---- one mod as an ordinary zip ----

    public ModExportPlan PlanModExport(Guid modId)
    {
        // From the published state: this runs on the caller's thread, and the store belongs to the queue.
        var rows = RequireState().Mods;
        var mod = rows.FirstOrDefault(r => r.Mod.Id == modId)?.Mod ?? throw new ManagerException(Tr("找不到这个 Mod，它可能已经被删除。什么都没有改动。"));
        var archive = store.ArchiveContents(modId);
        var whole = archive.Files.Count == 0 ? null : new WholeMod(archive.Files.Count, archive.Files.Sum(f => f.File.Size), archive.Missing);
        // A mod without anything to install, or with a part missing, can still be handed on as it is.
        if (whole is null) RequireExportable(mod);
        var files = mod.Files.Where(f => f.Selected || (mod.WaitsForPlace && f.AskedPlace is not null)).ToArray();
        var languages = LanguagesToExport(mod);
        long SizeOf(string language) => files.Where(f => f.Language?.Language == language).Sum(f => f.Size);
        return new ModExportPlan(
            ZipName(mod),
            languages.Length == 0 ? files.Sum(f => f.Size) : files.Where(f => f.Language is null).Sum(f => f.Size) + languages.Max(SizeOf),
            languages,
            languages is [var only] ? only : LanguageInUse(mod, rows) is { } used && languages.Contains(used) ? used : null,
            // What the text inside the zip goes by as well.
            mod.Source.IsPatch == true,
            mod.Ue4ss is not null,
            mod.NeedsRonbank,
            // A document that was left out changes nothing, and a UE4SS, ronbank or ReShade in the archive is no part of the mod. Neither is worth a word.
            mod.Files.Any(f => !f.InLibrary && f.Target is not null && f.Kind.CanDeploy() && !IsLoader(f.Kind))) { NeedsReShade = mod.NeedsReShade, LeavesConfigsOut = mod.Files.Any(f => f is { Selected: false, Kept: true }), LeavesRefusedOut = mod.Files.Any(f => f is { Refused: not null, Target: null } && !(mod.WaitsForPlace && f.AskedPlace is not null)), Whole = whole };
    }

    public async Task ExportModAsync(Guid modId, string? language, string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var (mod, chosen, job) = await Enqueue(Tr("导出 Mod"), ct, _ =>
        {
            RequireDestination(destination);
            RequireLibrary();
            var found = FindMod(modId).With(store.ActiveProfile.Choices.GetValueOrDefault(modId));
            RequireExportable(found);
            var languages = LanguagesToExport(found);
            var one = languages.Length == 0 ? null : languages.FirstOrDefault(l => l == language)
                ?? throw new ManagerException(Trf($"“{found.Name}”有几种语言，一个 zip 里只能放一种。没有生成文件，请先选择语言。"));
            return Task.FromResult((found, one, TakeForExport([found])));
        }, publish: false).ConfigureAwait(false);
        await RunExport(Tr("导出 Mod"), job, ct, source => packs.ExportZipAsync(mod, chosen, file => source(mod, file), destination, progress, ct)).ConfigureAwait(false);
    }

    public async Task ExportWholeModAsync(Guid modId, string destination, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var (mod, files, job) = await Enqueue(Tr("导出 Mod"), ct, _ =>
        {
            RequireDestination(destination);
            RequireLibrary();
            var found = FindMod(modId);
            var archive = store.ArchiveContents(modId);
            if (archive.Files.Count == 0) throw new ManagerException(Trf($"“{found.Name}”的文件不在 Mod 库里，或者不完整，不能导出。没有生成文件。请重新导入它之后再试。"));
            return Task.FromResult((found, archive.Files, TakeForExport([found])));
        }, publish: false).ConfigureAwait(false);
        await RunExport(Tr("导出 Mod"), job, ct, _ => packs.ExportWholeAsync(mod, files, destination, progress, ct)).ConfigureAwait(false);
    }

    private static void RequireExportable(ModPackage mod)
    {
        if (HasNothingToInstall(mod)) throw new ManagerException(Trf($"“{mod.Name}”里没有能装进游戏的文件，不能导出。没有生成文件。"));
        if (IsHollow(mod)) throw new ManagerException(Trf($"“{mod.Name}”的文件不在 Mod 库里，或者不完整，不能导出。没有生成文件。请重新导入它之后再试。"));
    }

    /// <summary>
    /// Empty when there is nothing to choose. A part of the mod that does not come in the chosen language is left out of the
    /// zip, so only the languages with the most parts are offered.
    /// </summary>
    private static string[] LanguagesToExport(ModPackage mod)
    {
        var parts = mod.InstallFiles.Select(f => f.Language).OfType<FileLanguage>().Distinct().CountBy(l => l.Language).ToArray();
        return parts.Length < 2 ? [] : parts.Where(p => p.Value == parts.Max(o => o.Value)).Select(p => p.Key).ToArray();
    }

    /// <summary>The language that goes into the game, or would if the mod were on. Null when that is none or more than one.</summary>
    private static string? LanguageInUse(ModPackage mod, IReadOnlyList<ModRow> rows)
    {
        var enabled = rows.Where(r => r.Enabled || r.Mod.Id == mod.Id).Select(r => r.Mod).ToArray();
        var languages = new Dictionary<Guid, IReadOnlyList<string>>();
        ImportMatch.OnlyLanguagesInUse(enabled, rows.Select(r => r.Mod).ToArray(), languages);
        return languages.GetValueOrDefault(mod.Id) is [var one] ? one : null;
    }

    [GeneratedRegex(@"(\.part\d+\.rar|\.(zip|7z)\.\d+|\.(zip|7z|rar|ronpack|pak|bank))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArchiveEnding();

    /// <summary>Windows allows 255 characters for a name; the rest is for the ending and for " (1)".</summary>
    private const int MaxZipName = 200;

    /// <summary>Both names may come from another player's pack, so nothing in them is taken for granted.</summary>
    internal static string ZipName(ModPackage mod)
    {
        var name = Clean(ArchiveEnding().Replace((mod.Source.OriginalFileName ?? string.Empty).Trim(), string.Empty));
        if (name.Length == 0) name = Clean(mod.Name);
        if (name.Length == 0) name = "mod";
        name += ".zip";
        // All that can still be wrong with it is a name such as CON.
        return SafePath.TryNormalize(name, out _, out _) ? name : "_" + name;

        static string Clean(string text)
        {
            // Format characters can turn the reading direction and hide the real ending.
            var clean = string.Concat(text.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)
                .Select(c => c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' ? '_' : c));
            if (clean.Length > MaxZipName) clean = clean[..(char.IsHighSurrogate(clean[MaxZipName - 1]) ? MaxZipName - 1 : MaxZipName)];
            return clean.Trim().TrimEnd('.', ' ');
        }
    }
}
