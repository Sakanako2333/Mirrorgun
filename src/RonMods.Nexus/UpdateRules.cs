using System.Text.RegularExpressions;
using RonMods.Contracts;

namespace RonMods.Nexus;

/// <summary>Compares an installed mod with its page. Says <see cref="UpdateStatus.MaybeNewer"/> whenever the replacement is not certain.</summary>
internal static partial class UpdateRules
{
    public static UpdateInfo Compare(ModPackage mod, Page page)
    {
        if (page.Mod is not { Available: true }) return new UpdateInfo(mod.Id, UpdateStatus.PageGone, null, null, page.FetchedAt);
        var (current, since) = FindCurrent(mod, page.Files);
        var newer = page.Files.Where(f => f.UploadedAt > since && f.FileId != current?.FileId).ToList();
        if (current is not null && FindReplacement(current, newer) is { } candidate)
            return new UpdateInfo(mod.Id, UpdateStatus.UpdateAvailable, current, candidate, page.FetchedAt);
        var maybe = newer.Any(f => f.Category == NexusFileCategory.Main || (IsActive(f) && f.GroupId is not null && f.GroupId == current?.GroupId));
        return new UpdateInfo(mod.Id, maybe ? UpdateStatus.MaybeNewer : UpdateStatus.UpToDate, current, null, page.FetchedAt);
    }

    /// <summary>The installed file if it is certain, and the time after which other files count as newer.</summary>
    private static (NexusFile? File, DateTimeOffset Since) FindCurrent(ModPackage mod, IReadOnlyList<NexusFile> files)
    {
        var source = mod.Source;
        if (source.NexusFileId is { } id && files.FirstOrDefault(f => f.FileId == id) is { } exact) return (exact, exact.UploadedAt);
        if (source.NexusUploadedAt is { } uploaded)
        {
            // The newer download names give the minute only, and an author may upload several files within one.
            var until = uploaded.AddSeconds(uploaded.Second == 0 ? 60 : 1);
            var sameTime = files.Where(f => f.UploadedAt >= uploaded.AddSeconds(-1) && f.UploadedAt <= until).ToList();
            if (sameTime.Count > 1 && source.OriginalFileName is { } original)
            {
                // The longest name that fits: "No Mercy" also fits the archive of "No Mercy - No FF".
                var fitting = sameTime.Where(f => original.StartsWith(f.Name + " ", StringComparison.OrdinalIgnoreCase) || original.StartsWith(f.Name + "-", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.Name.Length).ToList();
                if (fitting.Count > 0) sameTime = [.. fitting.Where(f => f.Name.Length == fitting[0].Name.Length)];
            }
            return sameTime.Count == 1 ? (sameTime[0], sameTime[0].UploadedAt) : (null, until);
        }
        var version = PlainVersion(source.NexusVersion ?? mod.Version);
        var sameVersion = version.Length == 0 ? [] : files.Where(f => PlainVersion(f.Version) == version).ToList();
        if (sameVersion.Count == 1) return (sameVersion[0], sameVersion[0].UploadedAt);
        // Several variants share the version: only files newer than all of them can matter.
        return (null, sameVersion.Count > 1 ? sameVersion.Max(f => f.UploadedAt) : mod.ImportedAt);
    }

    private static NexusFile? FindReplacement(NexusFile current, List<NexusFile> newer)
    {
        var name = PlainName(current);
        var group = newer.Where(f => f.GroupId is not null && f.GroupId == current.GroupId
            && f.Category is (NexusFileCategory.Main or NexusFileCategory.Update)).ToList();
        if (group.Count > 0)
        {
            var sameName = group.Where(f => PlainName(f) == name).ToList();
            if (sameName.Count == 1) return sameName[0];
            // Some authors keep "Part 1" and "Part 2" in one group. So a newer file with another name replaces ours only
            // when it is the only one, ours is no longer offered, and the names do not speak of different parts.
            return sameName.Count == 0 && group.Count == 1 && !IsActive(current) && PartOf(group[0]) == PartOf(current) ? group[0] : null;
        }
        if (current.Category is not (NexusFileCategory.Old or NexusFileCategory.Archived)) return null;
        var similar = newer.Where(f => f.Category == NexusFileCategory.Main && PlainName(f) == name).ToList();
        return similar.Count == 1 ? similar[0] : null;
    }

    private static bool IsActive(NexusFile file) =>
        file.Category is NexusFileCategory.Main or NexusFileCategory.Update or NexusFileCategory.Optional or NexusFileCategory.Miscellaneous;

    /// <summary>Archive names write "1-2" for "1.2".</summary>
    private static string PlainVersion(string? version)
    {
        var text = (version ?? string.Empty).Trim().Replace('-', '.').ToUpperInvariant();
        return text.Length > 1 && text[0] == 'V' && char.IsAsciiDigit(text[1]) ? text[1..] : text;
    }

    /// <summary>Name without its version. Single numbers stay because they tell parts and variants apart ("Part 2").</summary>
    private static string PlainName(NexusFile file) =>
        Separators().Replace(VersionText().Replace(file.Name, " "), " ").Trim().ToUpperInvariant();

    /// <summary>"2" for "Meshes (Part 2)"; empty when the name mentions no part.</summary>
    private static string PartOf(NexusFile file) => PartText().Match(file.Name).Groups["part"].Value.ToUpperInvariant();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:part|pt)[\W_]*(?<part>\d+|[ivx]+|[a-d])(?![\p{L}\p{N}])|(?<!\d)(?<part>\d+)\s*(?:of|/)\s*\d+|第\s*(?<part>[\d一二三四五六七八九十]+)\s*(?:部分|分卷|卷)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PartText();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:v(?:er(?:sion)?)?[ ._]?\d+(?:[._]\d+)*[a-z]?|\d+(?:\.\d+)+[a-z]?)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionText();

    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();
}
