using RonMods.Contracts;

namespace RonMods.Analysis.Tests;

internal static class Support
{
    public static readonly PackageAnalyzer Analyzer = new();

    public static PackageAnalysis Analyze(params string[] paths) => AnalyzeNamed("Some Mod-1234-1-0-1797480690.zip", paths);

    public static PackageAnalysis AnalyzeNamed(string sourceName, params string[] paths) =>
        Analyzer.Analyze(new PackageListing(sourceName, paths.Select(p => new PackageEntry(p, 100)).ToList(), []));

    public static PlannedFile File(this PackageAnalysis analysis, string path) => analysis.Files.Single(f => f.SourcePath == path);

    public static string? TargetOf(this PackageAnalysis analysis, string path) => analysis.File(path).Target?.ToString();

    public static AnalysisIssue Issue(this PackageAnalysis analysis, IssueCode code) => analysis.Issues.First(i => i.Code == code);

    public static bool Has(this PackageAnalysis analysis, IssueCode code) => analysis.Issues.Any(i => i.Code == code);

    public static IReadOnlyList<ModFile> ResolveDefaults(this PackageAnalysis analysis) => Analyzer.Resolve(analysis, ImportChoices.Defaults(analysis));

    public static ImportChoices Pick(this PackageAnalysis analysis, params string[] optionTitles)
    {
        var defaults = ImportChoices.Defaults(analysis);
        var selected = defaults.SelectedOptions.ToDictionary(p => p.Key, p => p.Value);
        foreach (var group in analysis.Variants)
        {
            var picked = group.Options.Where(o => optionTitles.Contains(o.Title)).Select(o => o.Id).ToHashSet();
            if (picked.Count > 0) selected[group.Id] = picked;
        }
        return defaults with { SelectedOptions = selected };
    }

    public static string[] InstalledSources(this IReadOnlyList<ModFile> files) =>
        files.Where(f => f.Selected && f.Target is not null).Select(f => f.LibraryPath).OrderBy(p => p, StringComparer.Ordinal).ToArray();

    public static void AssertNoSharedTarget(IReadOnlyList<ModFile> files)
    {
        var clash = files.Where(f => f.Selected && f.Target is not null).GroupBy(f => f.Target!.Key).FirstOrDefault(g => g.Count() > 1);
        Assert.True(clash is null, clash is null ? "" : $"two selected files share {clash.Key}");
    }
}
