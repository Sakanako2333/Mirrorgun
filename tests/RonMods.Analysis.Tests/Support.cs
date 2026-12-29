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

    /// <summary>Imported like everything else, but it has nothing for the game, or the player is asked before it is enabled for the first time.</summary>
    public static bool IsHeldBack(this PackageAnalysis analysis)
    {
        Assert.DoesNotContain(analysis.Issues, i => i.Severity == IssueSeverity.Blocking);
        return analysis.Has(IssueCode.NothingInstallable) || analysis.AsMod().AsksFirst;
    }

    /// <summary>What looks like the author's copy of the game's files: offered, off at first, with the way to install it all the same.</summary>
    public static void AssertOfferedAsOriginal(this PackageAnalysis analysis, params string[] paths)
    {
        Assert.Equal(paths.Order(StringComparer.Ordinal), analysis.Issue(IssueCode.ContainsGameFiles).Paths.Order(StringComparer.Ordinal));
        Assert.Equal(paths.Order(StringComparer.Ordinal), analysis.Files.Where(f => f.LooksOriginal).Select(f => f.SourcePath).Order(StringComparer.Ordinal));
        var installed = analysis.ResolveDefaults().InstalledSources();
        foreach (var path in paths)
        {
            Assert.DoesNotContain(path, installed);
            var group = Assert.Single(analysis.Variants, v => v.Options.Any(o => o.SourcePaths.Contains(path)));
            var option = group.Options.Single(o => o.SourcePaths.Contains(path));
            Assert.False(option.SelectedByDefault);
            if (analysis.VoiceQuestions.Any(q => q.SourcePaths.Contains(path))) continue;
            var picks = ImportChoices.Defaults(analysis);
            picks = picks with { SelectedOptions = new Dictionary<string, IReadOnlySet<string>>(picks.SelectedOptions) { [group.Id] = new HashSet<string> { option.Id } } };
            Assert.Contains(path, Analyzer.Resolve(analysis, picks).InstalledSources());
        }
    }

    public static ModPackage AsMod(this PackageAnalysis analysis) => new(Guid.NewGuid(), "Mod", "Mod", null, analysis.Source, default, analysis.ResolveDefaults(), null);

    /// <summary>What the import window says about that.</summary>
    public static AnalysisIssue WhyHeldBack(this PackageAnalysis analysis)
    {
        Assert.True(analysis.IsHeldBack());
        return Assert.Single(analysis.Issues, i => i.Code == IssueCode.ContainsInjector && (i.Message.Contains("启用时会再提醒你", StringComparison.Ordinal) || i.Message.Contains("时会问你", StringComparison.Ordinal)));
    }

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
