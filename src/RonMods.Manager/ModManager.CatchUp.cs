using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// A new version of the program recognises files that an older one left out. The record of a mod names every file of its archive, so
/// they can be found without the archive, and with it they are simply added.
/// </summary>
public sealed partial class ModManager
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, DateTimeOffset, int), IReadOnlyList<ModFile>> _overlooked = new();

    /// <summary>Files of the mod that belong into the game by today's rules and were left out by those of its import. With their targets.</summary>
    private IReadOnlyList<ModFile> OverlookedIn(ModPackage mod)
    {
        // Scripts that can be switched were imported by a program that already knew all of today's rules.
        if (mod.Choices.Count > 0 && mod.Files.Where(f => f.Kind is FileKind.Ue4ssMod or FileKind.GameDll or FileKind.GameConfig).Select(f => f.LibraryPath).ToHashSet(StringComparer.OrdinalIgnoreCase) is { Count: > 0 } code
            && mod.Choices.Any(c => c.Options.Any(o => o.Files.Any(code.Contains)))) return [];
        var leftOut = mod.Files.Count(f => f.Target is null);
        if (leftOut == 0 || _overlooked.GetOrAdd((mod.Id, mod.ImportedAt, leftOut), _ => FindOverlooked(mod)) is not { Count: > 0 } found) return [];
        // A setting of the game that is not in the library, from before it kept archives, is not missed: the mod stays what it was.
        return found.All(f => f.Kind != FileKind.GameConfig) ? found : [.. found.Where(f => f.Kind != FileKind.GameConfig || File.Exists(store.GetSourcePath(mod, f)))];
    }

    private IReadOnlyList<ModFile> FindOverlooked(ModPackage mod)
    {
        // Only scripts and settings of the game: for them the rules have changed, and what else there is to know about a file (its content, the answers of the
        // player) is not in the record.
        var used = mod.InstallFiles.Where(f => f.Kind == FileKind.Ue4ssMod).Select(f => Ue4ssPaths.ModFolder(f.Target!)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mayHaveConfigs = mod.Files.Any(f => f is { Kind: FileKind.Config, Target: null });
        if (used.Count == 0 && !mayHaveConfigs) return [];
        var listed = mod.Files.Where(f => !f.Generated).ToList();
        if (Reanalyze(mod) is not { } analysis) return [];

        var planned = new Dictionary<string, PlannedFile>(StringComparer.Ordinal);
        foreach (var file in analysis.Files) planned.TryAdd(file.SourcePath, file);
        // Which version to use is for the player to say. They have said it where a script of that version is installed.
        var scripts = mod.InstallFiles.Where(f => f.Kind == FileKind.Ue4ssMod).Select(f => f.LibraryPath).ToHashSet(StringComparer.Ordinal);
        var asked = analysis.Variants.SelectMany(v => v.Options.Where(o => !o.SourcePaths.Any(scripts.Contains))).SelectMany(o => o.SourcePaths).ToHashSet(StringComparer.Ordinal);
        var installed = mod.InstallFiles.Select(f => f.LibraryPath).ToHashSet(StringComparer.Ordinal);
        var askedOfConfigs = analysis.Variants.SelectMany(v => v.Options.Where(o => !o.SourcePaths.Any(installed.Contains))).SelectMany(o => o.SourcePaths).ToHashSet(StringComparer.Ordinal);
        var taken = mod.Files.Select(f => f.Target).OfType<InstallTarget>().ToHashSet();
        var found = new List<ModFile>();
        foreach (var file in listed)
        {
            // The settings of a project for maps never go into the game without asking, and nobody can be asked here.
            if (file is { Kind: FileKind.Config, Target: null } && !mod.Files.Any(f => f.LibraryPath.EndsWith(".uproject", StringComparison.OrdinalIgnoreCase)) && !askedOfConfigs.Contains(file.LibraryPath) && planned.GetValueOrDefault(file.LibraryPath) is { Kind: FileKind.GameConfig, Target: { } place })
            {
                if (taken.Add(place)) found.Add(file with { Kind = FileKind.GameConfig, Target = place, Selected = true, Kept = false });
                continue;
            }
            if (file.Target is not null || file.Kind is FileKind.Ue4ssMod or FileKind.LogicModPak || IsLoader(file.Kind) || asked.Contains(file.LibraryPath)) continue;
            if (planned.GetValueOrDefault(file.LibraryPath) is not { Kind: FileKind.Ue4ssMod, Target: { } target }) continue;
            var placed = InFolderOf(mod, file with { Kind = FileKind.Ue4ssMod, Target = target, Selected = true, Kept = false }, analysis);
            if (Ue4ssPaths.ModFolder(placed.Target!) is { } folder && used.Contains(folder) && taken.Add(placed.Target!)) found.Add(placed);
        }
        return found;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, DateTimeOffset), IReadOnlyList<VoiceGroup>> _unnotedVoices = new();

    /// <summary>Voices of a mod from an older version or a group file of which the archive did not say whose they are. Only what is in the library: nothing else could be installed.</summary>
    private IReadOnlyList<VoiceGroup> UnnotedVoices(ModPackage mod) => mod.Voices.Count > 0 ? []
        : _unnotedVoices.GetOrAdd((mod.Id, mod.ImportedAt), _ => FindVoices(mod, f => File.Exists(store.GetSourcePath(mod, f))));

    private IReadOnlyList<VoiceGroup> FindVoices(ModPackage mod, Func<ModFile, bool> isThere)
    {
        if (!mod.Files.Any(f => f.LibraryPath.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)) || Reanalyze(mod) is not { VoiceQuestions.Count: > 0 } analysis) return [];
        var files = mod.Files.DistinctBy(f => f.LibraryPath).ToDictionary(f => f.LibraryPath, StringComparer.Ordinal);
        var import = Guid.NewGuid().ToString("N")[..8];
        var result = new List<VoiceGroup>();
        foreach (var question in analysis.VoiceQuestions)
        {
            // Left out on import although it had a character: that was an answer as well.
            ModFile[] own = [.. question.SourcePaths.Select(files.GetValueOrDefault).OfType<ModFile>().Where(f => (f.Target is null ? !f.Selected : f.InLibrary && f.Kind == FileKind.VoiceOver) && isThere(f))];
            // One folder with two characters cannot be the answer to one question.
            if (own.Select(f => f.Target is null ? null : VoiceGroups.FolderOf(f.Target) ?? "/").Distinct(StringComparer.OrdinalIgnoreCase).ToList() is not [var folder] || folder == "/") continue;
            result.Add(new VoiceGroup($"{import}.{question.Id}", question.SourceFolder, [.. own.Select(f => f.LibraryPath)], question.Suggestions, folder));
        }
        return result;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, DateTimeOffset), IReadOnlyList<ModChoice>> _relaxed = new();

    /// <summary>
    /// Up to 1.2.0 files that only look like versions of one thing excluded each other. The choices of the mod with those that can have any number
    /// of answers by today's rules; what is picked stays. Empty when nothing changes. Files that want one place still exclude each other.
    /// </summary>
    private IReadOnlyList<ModChoice> RelaxedChoices(ModPackage mod) => mod.Choices.All(c => c.Mode != SelectionMode.ExactlyOne || c.Options.Any(o => o.Version is not null)) ? []
        : _relaxed.GetOrAdd((mod.Id, mod.ImportedAt), _ => FindRelaxed(mod));

    private IReadOnlyList<ModChoice> FindRelaxed(ModPackage mod)
    {
        if (Reanalyze(mod) is not { } analysis) return [];
        var guesses = analysis.Variants.Where(v => v is { Mode: SelectionMode.AnyNumber, LooksExclusive: true }).ToList();
        if (guesses.Count == 0) return [];
        ModChoice Relaxed(ModChoice choice)
        {
            if (choice.Mode != SelectionMode.ExactlyOne || choice.Options.Any(o => o.Version is not null || o.Files.Count == 0)) return choice;
            var same = guesses.FirstOrDefault(g => g.Options.Count == choice.Options.Count && choice.Options.All(o => g.Options.Any(v => v.SourcePaths.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(o.Files))));
            if (same is null) return choice;
            var free = choice with { Title = same.Title, Mode = SelectionMode.AnyNumber, LooksExclusive = true };
            var all = (mod with { Choices = [free] }).With(new Dictionary<string, IReadOnlySet<string>> { [free.Id] = free.Options.Select(o => o.Id).ToHashSet() });
            return ModChoices.Clash(all) is null ? free : choice;
        }
        IReadOnlyList<ModChoice> result = [.. mod.Choices.Select(Relaxed)];
        return result.SequenceEqual(mod.Choices, ReferenceEqualityComparer.Instance) ? [] : result;
    }

    /// <summary>The archive of the mod as today's rules see it, from the names in its record. Null when they make nothing of it.</summary>
    private PackageAnalysis? Reanalyze(ModPackage mod)
    {
        var listed = mod.Files.Where(f => !f.Generated).ToList();
        try
        {
            return analyzer.Analyze(new PackageListing(mod.Source.OriginalFileName ?? mod.Name, [.. listed.Select(f => new PackageEntry(f.LibraryPath, f.Size))], [])
            {
                RonbankDll = listed.FirstOrDefault(f => f.Kind == FileKind.BankLoader && f.LibraryPath.EndsWith(RonbankPaths.DllName, StringComparison.OrdinalIgnoreCase))?.LibraryPath,
                ReShadePresets = listed.Where(f => f.Kind == FileKind.ReShadePreset).Select(f => f.LibraryPath).ToHashSet(StringComparer.Ordinal),
            });
        }
        // A record from an old version that today's analyzer does not take is no reason to refuse the library.
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    /// <summary>Since 1.3.0 everything in an archive is unpacked into the folder of the mod.</summary>
    private bool HasFiles(ModPackage mod, IReadOnlyList<ModFile> files) => files.All(f => File.Exists(store.GetSourcePath(mod, f)));

    public Task CatchUpAsync(CancellationToken ct)
    {
        if (_state is not { } state || state.Mods.All(r => OverlookedIn(r.Mod).Count == 0 && UnnotedSettings(r.Mod).Count == 0 && UnnotedVoices(r.Mod).Count == 0 && RelaxedChoices(r.Mod).Count == 0)) return Task.CompletedTask;
        return Enqueue(Tr("补上漏装的文件"), ct, async op =>
        {
            if (store.LibraryProblem is not null) return;
            List<string> added = [], withSettings = [], withVoices = [];
            foreach (var mod in store.Mods.ToArray())
            {
                ct.ThrowIfCancellationRequested();
                var files = OverlookedIn(mod);
                if (!HasFiles(mod, files)) files = [];
                var settings = UnnotedSettings(mod);
                var voices = UnnotedVoices(mod);
                var choices = RelaxedChoices(mod);
                if (files.Count + settings.Count + voices.Count + choices.Count == 0) continue;
                lock (_exporting) if (_exporting.ContainsKey(mod.Id)) continue;
                try
                {
                    op.Mutated = true;
                    if (files.Count + settings.Count > 0) store.AddFiles(mod.Id, [.. files, .. settings]);
                    if (voices.Count > 0) store.SetVoices(mod.Id, voices);
                    if (choices.Count > 0) store.SetChoices(mod.Id, choices);
                    if (files.Count > 0) added.Add($"“{mod.Name}”");
                    if (settings.Count > 0) withSettings.Add($"“{mod.Name}”");
                    if (voices.Any(v => v.Folder is null)) withVoices.Add($"“{mod.Name}”");
                }
                // The next start tries again. Until then the mod is what it was.
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    op.Notices.Add(Trf($"“{mod.Name}”以前漏装了文件，这次没能从 mod 库里补上：{ex.Message}"));
                }
            }
            if (added.Count > 0) op.Notices.Add(Trf($"这一版能认出更多 mod 要用的文件，已经给这些 mod 补上：{string.Join(Tr("、"), added)}。启用着的，点“应用”后生效。"));
            if (withVoices.Count > 0) op.Notices.Add(Trf($"这些 mod 里有还没选角色的语音，现在可以在详情的“配置”里选了，不用重新导入：{string.Join(Tr("、"), withVoices)}。"));
            if (withSettings.Count > 0) op.Notices.Add(Trf($"这些 mod 带了自己的 UE4SS 设置，以前没有用，现在启用时会用它们的：{string.Join(Tr("、"), withSettings)}。启用着的，点“应用”后生效。"));
        });
    }

    /// <summary>Imported before the library kept archives, so the files are not there: only the author's archive brings them.</summary>
    private void MarkIncomplete(List<ModRow> rows, List<string> notices)
    {
        var names = new List<string>();
        for (var i = 0; i < rows.Count; i++)
        {
            var files = OverlookedIn(rows[i].Mod);
            if (files.Count == 0 || HasFiles(rows[i].Mod, files)) continue;
            rows[i] = rows[i] with { MayBeIncomplete = true };
            names.Add($"“{rows[i].Mod.Name}”");
        }
        if (names.Count > 0)
            notices.Add(Trf($"以前的版本给这些 mod 漏装了文件，它们可能没有效果：{string.Join(Tr("、"), names)}。只有这几个要重新导入，其他 mod 不用管。选中它们可以看到怎么处理。"));
    }
}
