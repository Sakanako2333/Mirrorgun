using RonMods.Contracts;
using static RonMods.Analysis.Tests.Support;

namespace RonMods.Analysis.Tests;

public class RonbankTests
{
    private const string Win64 = "Core/ReadyOrNot/Binaries/Win64/";
    private const string Script = "Win64/ue4ss/Mods/Foo/Scripts/main.lua";
    private const string Bank = "FMOD/Desktop/ModBanks/Guns.bank";

    private static PackageAnalysis AnalyzeWith(string? dll, params string[] paths) => AnalyzeNamed("Some Mod-1234-1-0-1797480690.zip", dll, paths);

    private static PackageAnalysis AnalyzeNamed(string sourceName, string? dll, params string[] paths) =>
        Analyzer.Analyze(new PackageListing(sourceName, paths.Select(p => new PackageEntry(p, 100)).ToList(), []) { RonbankDll = dll });

    private static bool IsBlocked(PackageAnalysis analysis) => analysis.Issues.Any(i => i.Severity == IssueSeverity.Blocking);

    private static void AssertNeverSelected(PackageAnalysis analysis)
    {
        var files = analysis.ResolveDefaults().Where(f => f.Kind == FileKind.BankLoader).ToList();
        Assert.Equal(analysis.BankLoader?.Files.Count ?? 0, files.Count);
        Assert.All(files, f => Assert.True(!f.Selected && f.Target is null));
    }

    [Fact]
    public void The_download_is_recognised_as_ronbank_and_nothing_else()
    {
        // The zip of the 0.1.0 release.
        var analysis = AnalyzeNamed("ronbank-loader-0.1.0.zip", Win64 + "dsound.dll", "fomod/info.xml", "fomod/ModuleConfig.xml", Win64 + "ronbank.ini", Win64 + "dsound.dll");
        Assert.True(analysis.IsBankLoaderOnly);
        Assert.False(analysis.IsLoaderOnly);
        Assert.Equal("ronbank", analysis.SuggestedName);
        Assert.Empty(analysis.Issues);
        Assert.False(analysis.NeedsUserInput);
        Assert.Equal(
            [
                new PlannedFile(Win64 + "dsound.dll", 100, FileKind.BankLoader, InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll)),
                new PlannedFile(Win64 + "ronbank.ini", 100, FileKind.BankLoader, InstallTarget.Create(TargetRoot.Game, RonbankPaths.Settings)),
            ], analysis.BankLoader!.Files);
        Assert.Null(analysis.File(Win64 + "dsound.dll").Target);
        Assert.Equal(FileKind.BankLoader, analysis.File(Win64 + "ronbank.ini").Kind);
        AssertNeverSelected(analysis);
    }

    [Theory]
    [InlineData("dsound.dll")]
    [InlineData("DSound.DLL")]
    [InlineData("a/b/dsound.dll")]
    public void The_dll_alone_is_enough(string dll)
    {
        var analysis = AnalyzeWith(dll, dll, "other/ronbank.ini", "readme.txt");
        Assert.True(analysis.IsBankLoaderOnly);
        Assert.Equal([dll], analysis.BankLoader!.Files.Select(f => f.SourcePath));
        // Settings that lie elsewhere are somebody's example.
        Assert.Equal(FileKind.Config, analysis.File("other/ronbank.ini").Kind);
        Assert.False(IsBlocked(analysis));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("missing/dsound.dll")]
    [InlineData("dxgi.dll")]
    public void Without_a_usable_hint_the_dll_is_an_injector_as_before(string? hint)
    {
        var analysis = AnalyzeWith(hint, "dsound.dll", "ronbank.ini", "dxgi.dll");
        Assert.Null(analysis.BankLoader);
        Assert.False(analysis.IsBankLoaderOnly);
        Assert.Equal(FileKind.Injector, analysis.File("dsound.dll").Kind);
        Assert.Equal(FileKind.Config, analysis.File("ronbank.ini").Kind);
        Assert.True(analysis.Has(IssueCode.NothingInstallable));
        Assert.True(IsBlocked(AnalyzeWith(hint, "dsound.dll", Script)));
    }

    [Fact]
    public void A_mod_that_brings_ronbank_is_imported_without_it()
    {
        var analysis = AnalyzeWith("Win64/dsound.dll", "Win64/dsound.dll", "Win64/ronbank.ini", Script, Bank, "pakchunk99-Mods_Guns_P.pak");
        Assert.False(IsBlocked(analysis));
        Assert.False(analysis.IsBankLoaderOnly);
        Assert.NotEqual("ronbank", analysis.SuggestedName);
        Assert.Equal(2, analysis.BankLoader!.Files.Count);
        var note = Assert.Single(analysis.Issues, i => i.Code == IssueCode.ContainsInjector);
        Assert.Equal(IssueSeverity.Info, note.Severity);
        Assert.Contains("自带 ronbank", note.Message);
        Assert.Equal(["Win64/dsound.dll", "Win64/ronbank.ini"], note.Paths);
        Assert.False(analysis.Has(IssueCode.ContainsConfig));
        Assert.Equal([Bank, Script, "pakchunk99-Mods_Guns_P.pak"], analysis.ResolveDefaults().InstalledSources());
        AssertNeverSelected(analysis);
    }

    [Fact]
    public void Another_dll_of_that_kind_still_stops_a_script_mod()
    {
        var analysis = AnalyzeWith("Win64/dsound.dll", "Win64/dsound.dll", "Win64/version.dll", Script);
        var blocking = Assert.Single(analysis.Issues, i => i.Severity == IssueSeverity.Blocking);
        Assert.Equal(IssueCode.ContainsInjector, blocking.Code);
        Assert.Contains("version.dll", blocking.Message);
        Assert.DoesNotContain("dsound.dll", blocking.Message);
        Assert.Equal(["Win64/version.dll"], blocking.Paths);

        // Only the copy that was looked at is known to be ronbank.
        Assert.True(IsBlocked(AnalyzeWith("dsound.dll", "dsound.dll", "Win64/dsound.dll", Script)));
        var only = AnalyzeWith("dsound.dll", "dsound.dll", "dxgi.dll");
        Assert.True(only.IsBankLoaderOnly);
        Assert.Equal(["dxgi.dll"], only.Issue(IssueCode.ContainsInjector).Paths);
        Assert.False(IsBlocked(only));
    }

    [Fact]
    public void A_script_folder_stays_whole()
    {
        const string dll = "Mods/Foo/dlls/dsound.dll";
        var analysis = AnalyzeWith(dll, "Mods/Foo/dlls/main.dll", dll, "Mods/Foo/dlls/ronbank.ini");
        Assert.Null(analysis.BankLoader);
        Assert.All(analysis.Files, f => Assert.Equal(FileKind.Ue4ssMod, f.Kind));
        Assert.Equal(3, analysis.ResolveDefaults().InstalledSources().Length);
    }

    [Fact]
    public void Beside_a_script_without_a_folder_it_does_not_move_into_the_new_one()
    {
        var analysis = AnalyzeWith("dsound.dll", "Scripts/main.lua", "dsound.dll", "ronbank.ini", "config.txt");
        Assert.NotNull(analysis.NamedScriptFolder);
        Assert.Equal(["dsound.dll", "ronbank.ini"], analysis.BankLoader!.Files.Select(f => f.SourcePath));
        Assert.Equal(["Scripts/main.lua", "config.txt"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Ue4ss_in_the_same_archive_comes_first()
    {
        string[] ue4ss = ["Win64/dwmapi.dll", "Win64/ue4ss/UE4SS.dll", "Win64/ue4ss/UE4SS-settings.ini"];
        var both = AnalyzeWith("Win64/dsound.dll", [.. ue4ss, "Win64/dsound.dll"]);
        Assert.True(both.IsLoaderOnly);
        Assert.False(both.IsBankLoaderOnly);
        Assert.Equal(["Win64/dsound.dll"], both.Issue(IssueCode.ContainsInjector).Paths);

        // A broken UE4SS does not get in the way, but it is mentioned.
        var broken = AnalyzeWith("Win64/dsound.dll", [.. ue4ss.Skip(1), "Win64/dsound.dll"]);
        Assert.True(broken.IsBankLoaderOnly);
        Assert.False(IsBlocked(broken));
        Assert.Contains("dwmapi.dll", broken.Issue(IssueCode.BundledUe4ss).Message);
    }

    [Fact]
    public void The_wizard_of_a_mod_is_still_mentioned() =>
        Assert.True(AnalyzeWith("dsound.dll", "dsound.dll", "fomod/ModuleConfig.xml", Bank).Has(IssueCode.ContainsFomodInstaller));

    [Fact]
    public void The_converter_is_explained()
    {
        var issue = Analyze("ronbank/ronbank.exe", "ronbank/README.md", "ronbank/settings.ini").Issue(IssueCode.NothingInstallable);
        Assert.Contains("转换工具", issue.Message);
        Assert.Contains(RonbankPaths.DownloadName, issue.Message);

        // With a mod or with ronbank itself it is just a program that is not used.
        var mod = Analyze("ronbank.exe", Bank);
        Assert.False(IsBlocked(mod));
        Assert.True(mod.Has(IssueCode.ContainsExecutable));
        Assert.True(AnalyzeWith("dsound.dll", "dsound.dll", "ronbank.exe").IsBankLoaderOnly);
        Assert.DoesNotContain("转换工具", Analyze("tool.exe").Issue(IssueCode.NothingInstallable).Message);
    }
}
