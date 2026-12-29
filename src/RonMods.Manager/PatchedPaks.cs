using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Authors say of a patch "unpack it over the old files". Beside each other in two folders the game would load the right
/// one, but scripts such as FaceDirector look through the Paks folder themselves and refuse to start when a pak is there
/// twice. So of a pak that a patch and its mod both have only one goes into the game: the one with the higher priority, as with
/// everything else. The library keeps both; without the patch the old one comes back.
/// </summary>
internal static class PatchedPaks
{
    /// <summary>Words any author's pak can be called. Of 505 names on Nexus only 3 are used on more than one page.</summary>
    private static readonly HashSet<string> CommonWords = new(["pakchunk", "p", "mod", "mods", "pak", "paks", "windows", "noeditor", "windowsnoeditor", "readyornot"], StringComparer.OrdinalIgnoreCase);

    public static bool IsTelling(string pakName) =>
        string.Concat(Path.GetFileNameWithoutExtension(pakName).Select(c => char.IsLetter(c) ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => !CommonWords.Contains(w));

    public static LoadOrderPlan LeaveOutReplaced(LoadOrderPlan plan, IReadOnlyList<ModPackage> enabledInOrder, Func<Guid, ModPackage?> inLibrary)
    {
        var mods = enabledInOrder.ToDictionary(m => m.Id);
        var sameName = plan.All.Select((file, at) => (File: file, At: at)).Where(f => f.File.Kind == FileKind.Pak && mods.ContainsKey(f.File.ModId))
            .GroupBy(f => NameOf(f.File), StringComparer.OrdinalIgnoreCase).Where(g => g.Select(f => f.File.ModId).Distinct().Skip(1).Any()).ToList();
        if (sameName.Count == 0) return plan;

        var isPatch = new Dictionary<Guid, bool>();
        bool IsPatch(Guid id) => isPatch.TryGetValue(id, out var known) ? known : isPatch[id] = ImportMatch.IsPatch(mods[id], enabledInOrder);
        // Two mods can both have a "pakchunk99-Mods_P.pak" and nothing to do with each other.
        var telling = new HashSet<(Guid, Guid)>();
        foreach (var group in sameName.Where(g => IsTelling(g.Key)))
            foreach (var a in group)
                foreach (var b in group) telling.Add((a.File.ModId, b.File.ModId));
        // The player said for which mod it is, so it takes nothing away from another one, whatever that one's paks are called. What comes from
        // the page of that mod belongs to it: its voices are often a download of their own.
        ModPackage[] SaidFor(Guid id) => [.. mods[id].Source.SaidPatchOf.Select(inLibrary).OfType<ModPackage>()];
        bool IsForAnother(Guid patch, Guid mod)
        {
            var source = mods[patch].Source;
            // One that was only listed with others says nothing about the rest, unless the player picked them.
            if (SaidFor(patch) is not { Length: > 0 } originals || (source.PatchOf is null && !source.PatchOfOnly)) return false;
            if (originals.Any(o => o.Id == mod) || SaidFor(mod).Any(o => originals.Any(p => p.Id == o.Id))) return false;
            return source.PatchOfOnly || !(mods[mod].Source.NexusModId is { } from && (originals.Any(o => o.Source.NexusModId == from) || from == source.NexusModId));
        }
        bool BelongTogether(Guid a, Guid b) => a != b && (IsPatch(a) || IsPatch(b))
            && (ImportMatch.IsSaidPatchOf(mods[a], mods[b]) || ImportMatch.IsSaidPatchOf(mods[b], mods[a]) || !(IsForAnother(a, b) || IsForAnother(b, a)))
            && (telling.Contains((a, b)) || ImportMatch.IsSaidPatchOf(mods[a], mods[b]) || ImportMatch.IsSaidPatchOf(mods[b], mods[a]) || (mods[a].Source.NexusModId is { } page && mods[b].Source.NexusModId == page));

        var replaced = new Dictionary<InstallTarget, ReplacedPak>();
        foreach (var group in sameName)
        {
            // The order is the player's, for a patch too. One that ends up below its mod is told about, see ModRow.CoveredByPatched.
            var files = group.OrderBy(f => f.At).Select(f => f.File).ToList();
            for (var i = 0; i < files.Count - 1; i++)
                if (files.Skip(i + 1).LastOrDefault(later => BelongTogether(files[i].ModId, later.ModId)) is { } by)
                    replaced[files[i].Target] = new ReplacedPak(files[i], by) { PatchLost = IsPatch(files[i].ModId) && !IsPatch(by.ModId) };
        }
        if (replaced.Count == 0) return plan;
        return plan with
        {
            Files = [.. plan.Files.Where(f => !replaced.ContainsKey(f.Target))],
            Overridden = [.. plan.Overridden, .. replaced.Values.Select(r => r.Old)],
            ReplacedPaks = [.. replaced.Values],
        };
    }

    /// <summary>The patches that have the same files as a mod with a higher priority, with that mod.</summary>
    public static IReadOnlyList<(Guid Patch, Guid Mod)> BelowTheirMods(IReadOnlyList<ModPackage> enabledInOrder, Func<Guid, ModPackage?> inLibrary)
    {
        // Only names count here, so every file gets a place of its own.
        var files = enabledInOrder.SelectMany(m => m.InstallFiles.Where(f => f.Kind == FileKind.Pak)
            .Select(f => new DesiredFile(m.Id, m.Name, f.LibraryPath, InstallTarget.Create(TargetRoot.Game, $"{m.Id}/{f.LibraryPath}"), f.Kind, f.Size))).ToArray();
        var paks = LeaveOutReplaced(new LoadOrderPlan(files, []) { All = files }, enabledInOrder, inLibrary).ReplacedPaks.Where(r => r.PatchLost).Select(r => (r.Old.ModId, r.By.ModId));
        var others = enabledInOrder.SelectMany((low, at) => enabledInOrder.Skip(at + 1).Where(high => Shares(low, high) && ImportMatch.IsClearlyPatchOf(low, high)).Select(high => (low.Id, high.Id)));
        return [.. paks.Concat(others).Distinct()];

        static bool Shares(ModPackage a, ModPackage b) =>
            a.InstallFiles.Where(f => Rivals.IsExclusive(f.Kind, f.Target!)).Select(f => f.Target!).Intersect(b.InstallFiles.Select(f => f.Target!)).Any();
    }

    /// <summary>For the list and the details.</summary>
    public static IEnumerable<ModConflict> Describe(IEnumerable<ReplacedPak> replaced) =>
        replaced.GroupBy(r => (Old: r.Old.ModId, By: r.By.ModId)).Select(g => new ModConflict(g.First().PatchLost ? ConflictKind.SameTarget : ConflictKind.Patch,
            [Of(g.First().Old), Of(g.First().By)], [.. g.Select(r => NameOf(r.Old))], false) { PatchLost = g.First().PatchLost });

    private static ConflictParticipant Of(DesiredFile file) => new(file.ModId, file.ModName, file.SourcePath);

    private static string NameOf(DesiredFile file) => file.Target.RelativePath[(file.Target.RelativePath.LastIndexOf('/') + 1)..];
}
