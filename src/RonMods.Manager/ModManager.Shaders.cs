using System.Text;
using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>Presets for ReShade and the shaders they switch on.</summary>
public sealed partial class ModManager
{
    /// <summary>How many .ini files are looked at in one archive, and how much of them together. The biggest known collection has nine.</summary>
    private const int MaxPresetCandidates = 200;
    private const long MaxPresetTotal = 16L << 20;
    private const long MaxShaderSize = 4L << 20;
    private const int MaxShadersNamed = 5;
    private const int MaxModsNamed = 3;

    /// <summary>Settings of the game or of Windows. Some mods have them beside gigabytes that would have to be unpacked with them.</summary>
    private static readonly HashSet<string> NoPresets = new(StringComparer.OrdinalIgnoreCase)
        { "Engine.ini", "Game.ini", "GameUserSettings.ini", "Input.ini", "Scalability.ini", "DeviceProfiles.ini", "desktop.ini", RonbankPaths.SettingsName, "UE4SS-settings.ini" };

    /// <summary>Of the enabled mods, by the place in the library.</summary>
    private Dictionary<string, (long Size, DateTime Stamp, ReShadePreset? Preset)> _presets = new(StringComparer.OrdinalIgnoreCase);

    // ---- import ----

    /// <summary>The .ini files that are presets, by their path in the archive. Only the content tells.</summary>
    private async Task<IReadOnlyDictionary<string, ReShadePreset>> FindPresets(string[] sources, PackageListing listing, CancellationToken ct)
    {
        var found = new Dictionary<string, ReShadePreset>(StringComparer.Ordinal);
        var settings = listing.Entries.Where(e => e.Path.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && e.Size <= ReShadePaths.MaxPresetSize && !NoPresets.Contains(HealthCheck.NameOf(e.Path))).ToArray();
        if (settings.Length == 0) return found;
        // Whatever lies in a script folder belongs to the script. When the archive has none and the analyzer made one up, a preset
        // outside "Scripts" and "dlls" landed in it only because nobody had looked inside yet.
        var first = analyzer.Analyze(listing);
        bool IsApart(PlannedFile f) => first.NamedScriptFolder is { } made && f.Target is { } target && made.Equals(Ue4ssPaths.ModFolder(target), StringComparison.OrdinalIgnoreCase)
            && Ue4ssPaths.PathInModFolder(target) is { } inside && inside.Split('/')[0].ToLowerInvariant() is not ("scripts" or "dlls");
        var scripts = first.Files.Where(f => f.Kind == FileKind.Ue4ssCore || (f.Kind == FileKind.Ue4ssMod && !IsApart(f))).Select(f => f.SourcePath).ToHashSet(StringComparer.Ordinal);
        var total = 0L;
        var candidates = settings.Where(e => !scripts.Contains(e.Path)).OrderBy(e => e.Path.Count(c => c == '/')).ThenBy(e => e.Path, StringComparer.Ordinal)
            .Take(MaxPresetCandidates).TakeWhile(e => (total += e.Size) <= MaxPresetTotal).Select(e => e.Path).ToArray();
        return await LookInside(sources, candidates, files =>
        {
            foreach (var (entry, path) in files)
                if (File.Exists(path) && ReShadePreset.Read(File.ReadAllText(path)) is { } preset) found[entry] = preset;
            return found;
        }, ct).ConfigureAwait(false) ?? found;
    }

    /// <summary>They come with ReShade. While they are not there yet the window asks for them, so they are not missing from a mod.</summary>
    private static readonly string[] StandardNames = [.. ReShadePaths.StandardFiles.Select(f => HealthCheck.NameOf(f.Path))];

    /// <summary>What the library has besides, for whoever needs it.</summary>
    private IEnumerable<string> PackagedShaders() => store.ReShade?.InstallFiles.Where(f => ReShadePackages.IdOf(f) is not null).Select(f => HealthCheck.NameOf(f.Target!.RelativePath)) ?? [];

    private static IEnumerable<string> ShadersOf(IEnumerable<ModPackage> mods) =>
        mods.SelectMany(m => m.InstallFiles).Where(f => f.Kind == FileKind.ReShadeShader).Select(f => HealthCheck.NameOf(f.Target!.RelativePath));

    /// <summary>Empty when the effects of all presets are there. What the game folder has is known from the last look at it.</summary>
    private AnalysisIssue[] MissingInPackage(ImportMatch match, IReadOnlyDictionary<string, ReShadePreset> presets, IReadOnlyList<ModPackage> library)
    {
        var used = match.Analysis.Files.Where(f => f.Kind == FileKind.ReShadePreset && presets.ContainsKey(f.SourcePath)).ToArray();
        if (used.Length == 0) return [];
        // Its files make room for the new ones.
        var others = library.Where(m => match.Relation != ExistingRelation.SameMod || m.Id != match.Existing?.Id).ToArray();
        var enabled = store.ActiveProfile.Enabled;
        var there = ShadersOf(others.Where(m => enabled.Contains(m.Id))).Concat(_state?.Environment.ForeignShaders ?? Enumerable.Empty<string>())
            .Concat(match.Analysis.Files.Where(f => f.Kind == FileKind.ReShadeShader).Select(f => HealthCheck.NameOf((f.Target?.RelativePath ?? f.SourcePath)))).Concat(StandardNames).Concat(PackagedShaders()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = used.SelectMany(f => presets[f.SourcePath].Effects).Where(e => !there.Contains(e)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var paths = used.Select(f => f.SourcePath).ToArray();
        var issues = new List<AnalysisIssue>();
        var fetchable = reShadeSetup is null ? [] : all.Where(e => ReShadePackages.Of(e) is not null).ToArray();
        if (fetchable.Length > 0)
            issues.Add(new AnalysisIssue(IssueSeverity.Info, IssueCode.MissingShaders, Trf($"预设还要用到 {fetchable.Length} 个没有带的着色器，导入后在主界面点一下就能自动补齐。"), paths));
        var missing = all.Except(fetchable).ToArray();
        if (missing.Length == 0) return [.. issues];

        var names = string.Join(Tr("、"), missing.Take(MaxShadersNamed)) + (missing.Length > MaxShadersNamed ? Tr(" 等") : string.Empty);
        var message = Trf($"预设用到的着色器有 {missing.Length} 个找不到，压缩包、启用的 Mod 和游戏里都没有：{names}。这几个效果不会显示，其余效果照常。请看作者的说明，把缺的着色器也装上。");
        var having = others.Where(m => !enabled.Contains(m.Id)).Select(m => (Mod: m, Has: ShadersOf([m]).Intersect(missing, StringComparer.OrdinalIgnoreCase).ToArray()))
            .Where(x => x.Has.Length > 0).OrderByDescending(x => x.Has.Length).Take(MaxModsNamed).ToArray();
        if (having.Length > 0)
            message = Language.Append(message, Trf($"Mod 库里没有启用的{string.Join(Tr("、"), having.Select(x => Trf($"“{x.Mod.Name}”")))}带有其中 {having.SelectMany(x => x.Has).Distinct(StringComparer.OrdinalIgnoreCase).Count()} 个，启用后就能用上。"));
        return [.. issues, new AnalysisIssue(IssueSeverity.Warning, IssueCode.MissingShaders, message, paths)];
    }

    // ---- the list ----

    /// <param name="owners">Whose files are in the game now.</param>
    private void AddMissingShaders(List<ModRow> rows, Wanted wanted, IReadOnlySet<string> foreign, IReadOnlyDictionary<InstallTarget, Guid>? owners, DeploymentPreview? preview)
    {
        // Of two presets with one name only the later is in the game, so the other misses nothing.
        var presets = wanted.Plan.Files.Where(f => f.Kind == FileKind.ReShadePreset).ToLookup(f => f.ModId);
        var shaders = new Lazy<ILookup<string, DesiredFile>>(() => wanted.Files.Where(f => f.Kind == FileKind.ReShadeShader).ToLookup(f => HealthCheck.NameOf(f.Target.RelativePath), StringComparer.OrdinalIgnoreCase));
        var there = new Lazy<HashSet<string>>(() => shaders.Value.Select(g => g.Key).Concat(foreign).Concat(wanted.ReShade == ReShadeFound.ByHand ? [] : StandardNames).ToHashSet(StringComparer.OrdinalIgnoreCase));
        var parts = new Dictionary<string, (long, DateTime, string[])>(StringComparer.OrdinalIgnoreCase);
        var have = new Lazy<IReadOnlySet<string>>(() => ReShadePackages.In(UsableReShade(libraryThere: true)));
        var changing = preview?.Steps.Select(s => s.Target).ToHashSet();
        var read = new Dictionary<string, (long, DateTime, ReShadePreset?)>(StringComparer.OrdinalIgnoreCase);
        // ReShade saves to the copy in the game: the player may have switched the effect off. Not when that copy is about to go.
        ReShadePreset? InUse(DesiredFile file) => changing is not null && !changing.Contains(file.Target) && owners?.GetValueOrDefault(file.Target) == file.ModId
            ? ReadPreset(_game!.Resolve(file.Target), read) ?? ReadPreset(file.SourcePath, read) : ReadPreset(file.SourcePath, read);

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!row.Enabled || row.Blocked is not null) continue;
            var effects = presets[row.Mod.Id].SelectMany(f => InUse(f)?.Effects ?? []).ToArray();
            var missing = effects.Where(e => !there.Value.Contains(e) || (have.Value.Count > 0 && LacksOthers(e, have.Value) && shaders.Value[e].Any(f => f.ModId == IModStore.ReShadeId))).Concat(MissingParts(effects, shaders.Value, there.Value, parts)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if (missing.Length > 0) rows[i] = row with { MissingShaders = missing };
        }
        (_presets, _parts) = (read, parts);
    }

    /// <summary>What each shader of the enabled presets cannot do without, by its place in the library.</summary>
    private Dictionary<string, (long Size, DateTime Stamp, string[] Names)> _parts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Files that these effects include, also through other files, and that are nowhere. One of them is enough to keep an effect from being
    /// compiled. ReShade looks for them in every folder, so the name decides.
    /// </summary>
    private List<string> MissingParts(IEnumerable<string> effects, ILookup<string, DesiredFile> shaders, HashSet<string> there, Dictionary<string, (long, DateTime, string[])> read)
    {
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var open = new Queue<string>(effects);
        while (open.TryDequeue(out var name))
        {
            if (!seen.Add(name)) continue;
            if (!there.Contains(name)) missing.Add(name);
            // Several files of one name: which one is taken is not known here, so only what all of them need counts.
            else if (shaders[name].Select(f => PartsOf(f.SourcePath, read)).ToArray() is { Length: > 0 } needs)
                foreach (var part in needs.Skip(1).Aggregate(needs[0].AsEnumerable(), (a, b) => a.Intersect(b, StringComparer.OrdinalIgnoreCase))) open.Enqueue(part);
        }
        return missing;
    }

    /// <returns>Names of the files it always includes. One inside an #if may never be asked for.</returns>
    private string[] PartsOf(string path, Dictionary<string, (long Size, DateTime Stamp, string[] Names)> read)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > MaxShaderSize) return [];
            if (!_parts.TryGetValue(path, out var known) || known.Size != file.Length || known.Stamp != file.LastWriteTimeUtc)
                known = (file.Length, file.LastWriteTimeUtc, AlwaysIncluded(File.ReadAllText(path, Encoding.UTF8)));
            read[path] = known;
            return known.Names;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NoteIfHeld(ex, path);
            // Applying cannot copy it either and says so.
            return [];
        }
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex BlockComment();

    [GeneratedRegex(@"^[ \t]*#[ \t]*(?<word>[a-z]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Directive();

    internal static string[] AlwaysIncluded(string shader)
    {
        var names = new List<string>();
        var depth = 0;
        var lines = BlockComment().Replace(shader, " ").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (Directive().Match(lines[i]) is not { Success: true } directive) continue;
            var word = directive.Groups["word"].Value.ToLowerInvariant();
            if (word.StartsWith("if", StringComparison.Ordinal)) depth++;
            else if (word == "endif") depth--;
            else if (word == "include" && depth == 0 && Include().Match(lines[i]) is { Success: true } include) names.Add(HealthCheck.NameOf(include.Groups["path"].Value.Replace('\\', '/')));
        }
        return [.. names.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private ReShadePreset? ReadPreset(string path, Dictionary<string, (long Size, DateTime Stamp, ReShadePreset? Preset)> read)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > ReShadePaths.MaxPresetSize) return null;
            if (!_presets.TryGetValue(path, out var known) || known.Size != file.Length || known.Stamp != file.LastWriteTimeUtc)
                known = (file.Length, file.LastWriteTimeUtc, ReShadePreset.Read(File.ReadAllText(path)));
            read[path] = known;
            return known.Preset;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NoteIfHeld(ex, path);
            // Only a hint gets lost. That a file of the library is gone is told elsewhere.
            return null;
        }
    }

    // ---- one file per effect ----

    [GeneratedRegex(@"^[ \t]*#[ \t]*include[ \t]*[""<](?<path>[^"">\r\n]+)["">]", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Include();

    /// <summary>Per shader in the library the effect files it includes, for the shaders of the last plan that needed it.</summary>
    private Dictionary<string, (long Size, DateTime Stamp, string[] Effects)> _includes = new(StringComparer.OrdinalIgnoreCase);

    private static bool IsEffect(DesiredFile file) => file.Kind == FileKind.ReShadeShader && file.Target.RelativePath.StartsWith(ReShadePaths.Shaders + "/", StringComparison.OrdinalIgnoreCase)
        && Path.GetExtension(file.Target.RelativePath).ToLowerInvariant() is ".fx" or ".addonfx";

    /// <summary>
    /// ReShade looks through all folders and knows an effect by "name@file". A second file of that name in another folder is switched on as
    /// well, and the effect is drawn twice. So only the one of the mod with the highest priority goes into the game, unless another shader
    /// that does go there includes the other one.
    /// </summary>
    private LoadOrderPlan OneOfEachEffect(LoadOrderPlan plan)
    {
        var order = plan.Files.Where(IsEffect).Select(f => f.ModId).Distinct().ToList();
        var extra = plan.Files.Where(IsEffect).GroupBy(f => HealthCheck.NameOf(f.Target.RelativePath), StringComparer.OrdinalIgnoreCase)
            // Two in one mod: the one nearest the top, which is where the usual shaders are.
            .SelectMany(g => g.OrderByDescending(f => order.IndexOf(f.ModId)).ThenBy(f => f.Target.RelativePath.Count(c => c == '/')).ThenBy(f => f.Target.RelativePath, StringComparer.OrdinalIgnoreCase).Skip(1))
            .ToHashSet();
        if (extra.Count == 0) return plan;

        var read = new Dictionary<string, (long, DateTime, string[])>(StringComparer.OrdinalIgnoreCase);
        var asking = plan.Files.Where(f => f.Kind == FileKind.ReShadeShader && !extra.Contains(f)).ToList();
        while (asking.Count > 0 && extra.Count > 0)
        {
            var included = asking.SelectMany(f => IncludedEffects(f.SourcePath, read)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // One that stays may include others in turn.
            asking = extra.Where(f => included.Any(i => f.Target.RelativePath.EndsWith("/" + i, StringComparison.OrdinalIgnoreCase))).ToList();
            extra.ExceptWith(asking);
        }
        _includes = read;
        return extra.Count == 0 ? plan : plan with { Files = [.. plan.Files.Where(f => !extra.Contains(f))], Overridden = [.. plan.Overridden, .. extra] };
    }

    /// <returns>Paths as written, without the steps up: the end of the place in the game.</returns>
    private string[] IncludedEffects(string path, Dictionary<string, (long Size, DateTime Stamp, string[] Effects)> read)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".fx" or ".addonfx" or ".fxh" or ".h" or ".hlsl" or ".hlsli")) return [];
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > MaxShaderSize) return [];
            if (!_includes.TryGetValue(path, out var known) || known.Size != file.Length || known.Stamp != file.LastWriteTimeUtc)
            {
                known = (file.Length, file.LastWriteTimeUtc, Include().Matches(File.ReadAllText(path, Encoding.UTF8)).Select(m => m.Groups["path"].Value.Replace('\\', '/'))
                    .Where(p => p.EndsWith("fx", StringComparison.OrdinalIgnoreCase)).Select(p => string.Join('/', p.Split('/').Where(part => part is not ("" or "." or "..")))).Where(p => p.Length > 0).ToArray());
            }
            read[path] = known;
            return known.Effects;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NoteIfHeld(ex, path);
            // Applying cannot copy it either and says so.
            return [];
        }
    }

    // ---- conflicts ----

    /// <summary>
    /// Many mods bring the same shaders. The same content is no conflict, and what remains is one entry per set of mods, however
    /// many files it is about. A file lost its place to the one at the same path, or to the effect of the same name.
    /// </summary>
    private static List<ModConflict> ShaderConflicts(LoadOrderPlan plan, IReadOnlyDictionary<Guid, ModPackage> mods)
    {
        var shaders = plan.All.Where(f => f.Kind == FileKind.ReShadeShader).ToArray();
        var contents = new Dictionary<(Guid, InstallTarget), string?>();
        foreach (var mod in shaders.Select(f => f.ModId).Distinct())
            foreach (var file in mods[mod].InstallFiles.Where(f => f.Kind == FileKind.ReShadeShader)) contents[(mod, file.Target!)] = file.Sha256;
        bool Differs(DesiredFile a, DesiredFile b) => contents.GetValueOrDefault((a.ModId, a.Target)) is not { } one || contents.GetValueOrDefault((b.ModId, b.Target)) is not { } two || one != two;

        var installed = plan.Files.Where(f => f.Kind == FileKind.ReShadeShader).ToDictionary(f => f.Target);
        var effects = installed.Values.Where(IsEffect).GroupBy(f => HealthCheck.NameOf(f.Target.RelativePath), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        DesiredFile? InPlaceOf(DesiredFile file) => installed.GetValueOrDefault(file.Target) ?? (IsEffect(file) ? effects.GetValueOrDefault(HealthCheck.NameOf(file.Target.RelativePath)) : null);

        return shaders.Select(f => (File: f, By: InPlaceOf(f))).Where(x => x.By is not null && x.By.ModId != x.File.ModId && Differs(x.File, x.By))
            .GroupBy(x => x.By!.Target).Select(g => (g.First().By, Files: g.Select(x => x.File).DistinctBy(f => f.ModId).Append(g.First().By!).ToArray()))
            .GroupBy(x => string.Join(' ', x.Files.Select(f => f.ModId)))
            .Select(g =>
            {
                var items = g.Select(x => x.By!.Target.RelativePath).Order(StringComparer.OrdinalIgnoreCase).ToArray();
                // The words for shared assets fit several files, those for one target only one.
                return new ModConflict(items.Length == 1 ? ConflictKind.SameTarget : ConflictKind.SameAsset,
                    g.First().Files.Select(f => new ConflictParticipant(f.ModId, f.ModName, f.SourcePath)).ToArray(), items, false);
            }).ToList();
    }
}
