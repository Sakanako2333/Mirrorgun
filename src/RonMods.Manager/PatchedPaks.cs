using RonMods.Contracts;

namespace RonMods.Manager;

/// <summary>
/// Authors say of a patch "unpack it over the old files". Beside each other in two folders the game would load the right
/// one, but scripts such as FaceDirector look through the Paks folder themselves and refuse to start when a pak is there
/// twice. So of a pak that a patch and its mod both have only the patch's goes into the game. The library keeps both;
/// without the patch the old one comes back.
/// </summary>
internal static class PatchedPaks
{
    /// <summary>Words any author's pak can be called. Of 505 names on Nexus only 3 are used on more than one page.</summary>
    private static readonly HashSet<string> CommonWords = new(["pakchunk", "p", "mod", "mods", "pak", "paks", "windows", "noeditor", "windowsnoeditor", "readyornot"], StringComparer.OrdinalIgnoreCase);

    private static bool IsTelling(string pakName) =>
        string.Concat(Path.GetFileNameWithoutExtension(pakName).Select(c => char.IsLetter(c) ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => !CommonWords.Contains(w));

    public static LoadOrderPlan LeaveOutReplaced(LoadOrderPlan plan, IReadOnlyList<ModPackage> enabledInOrder)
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
        bool BelongTogether(Guid a, Guid b) => a != b && (IsPatch(a) || IsPatch(b))
            && (telling.Contains((a, b)) || (mods[a].Source.NexusModId is { } page && mods[b].Source.NexusModId == page));

        var replaced = new Dictionary<InstallTarget, ReplacedPak>();
        foreach (var group in sameName)
        {
            // A patch comes before its mod wherever it is in the list: a voice pack added after the patch lands below it, and
            // nobody would think of moving it. Of two patches the later one counts.
            var files = group.OrderBy(f => IsPatch(f.File.ModId)).ThenBy(f => f.At).Select(f => f.File).ToList();
            for (var i = 0; i < files.Count - 1; i++)
                if (files.Skip(i + 1).LastOrDefault(later => BelongTogether(files[i].ModId, later.ModId)) is { } by)
                    replaced[files[i].Target] = new ReplacedPak(files[i], by);
        }
        if (replaced.Count == 0) return plan;
        return plan with
        {
            Files = [.. plan.Files.Where(f => !replaced.ContainsKey(f.Target))],
            Overridden = [.. plan.Overridden, .. replaced.Values.Select(r => r.Old)],
            ReplacedPaks = [.. replaced.Values],
        };
    }

    /// <summary>For the list and the details.</summary>
    public static IEnumerable<ModConflict> Describe(IEnumerable<ReplacedPak> replaced) =>
        replaced.GroupBy(r => (Old: r.Old.ModId, By: r.By.ModId)).Select(g => new ModConflict(ConflictKind.Patch,
            [Of(g.First().Old), Of(g.First().By)], [.. g.Select(r => NameOf(r.Old))], false));

    private static ConflictParticipant Of(DesiredFile file) => new(file.ModId, file.ModName, file.SourcePath);

    private static string NameOf(DesiredFile file) => file.Target.RelativePath[(file.Target.RelativePath.LastIndexOf('/') + 1)..];
}
