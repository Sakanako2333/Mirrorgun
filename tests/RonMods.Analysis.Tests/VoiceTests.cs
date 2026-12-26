using RonMods.Contracts;
using static RonMods.Analysis.Tests.Support;

namespace RonMods.Analysis.Tests;

public class VoiceTests
{
    [Theory]
    [InlineData("Rico's TOC/VO_MOD/TOC/Ack_1.ogg", "TOC/Ack_1.ogg")]
    [InlineData("ReadyOrNot/Content/VO_MOD/TOC_FISA/DeathSuspect_10.ogg", "TOC_FISA/DeathSuspect_10.ogg")]
    [InlineData("vo_mod/MyNewCharacter/Line_1.ogg", "MyNewCharacter/Line_1.ogg")]
    [InlineData("SWATJudge/Home_Mail_0.ogg", "SWATJudge/Home_Mail_0.ogg")]
    [InlineData("Pack/swatjudge/Home_Mail_0.ogg", "SWATJudge/Home_Mail_0.ogg")]
    [InlineData("Wrapper/TOC_FISA/sub_en.csv", "TOC_FISA/sub_en.csv")]
    public void Voice_files_keep_their_character_folder(string path, string below)
    {
        var analysis = Analyze(path);
        Assert.Equal(FileKind.VoiceOver, analysis.File(path).Kind);
        Assert.Equal("Game:ReadyOrNot/Content/VO_MOD/" + below, analysis.TargetOf(path));
        Assert.Empty(analysis.VoiceQuestions);
    }

    [Fact]
    public void Installing_voices_warns_that_missing_lines_stay_silent_and_names_the_characters()
    {
        var analysis = Analyze("TOC/a.ogg", "TOC/b.ogg", "TOC_FISA/a.ogg");
        var issue = Assert.Single(analysis.Issues);
        Assert.Equal(IssueCode.VoiceReplacesCharacter, issue.Code);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Contains("TOC、TOC_FISA", issue.Message);
        Assert.Equal(3, issue.Paths.Count);
    }

    [Theory]
    [InlineData("Backup/VO_MOD/TOC/")]
    [InlineData("ORIGINAL_BACKUP/TOC/")]
    [InlineData("Backup of VO_MOD 2026-12-01/VO_MOD/TOC/")]
    [InlineData("VO_MOD/TOC_backup/")]
    [InlineData("VO_MOD/TOC/bak/")]
    [InlineData("原版备份/")]
    public void Voices_in_a_backup_folder_are_not_installed(string folder)
    {
        var analysis = Analyze("VO_MOD/SWATJudge/NewLine.ogg", folder + "OldLine.ogg", folder + "sub_en.csv");
        Assert.Null(analysis.File(folder + "OldLine.ogg").Target);
        Assert.Null(analysis.File(folder + "sub_en.csv").Target);
        Assert.Empty(analysis.VoiceQuestions);
        Assert.Equal(2, analysis.Issue(IssueCode.ContainsGameFiles).Paths.Count);
        var warning = analysis.Issue(IssueCode.VoiceReplacesCharacter);
        Assert.Equal(["VO_MOD/SWATJudge/NewLine.ogg"], warning.Paths);
        Assert.DoesNotContain("TOC", warning.Message);
        Assert.Equal(["VO_MOD/SWATJudge/NewLine.ogg"], analysis.ResolveDefaults().InstalledSources());
    }

    [Theory]
    [InlineData("Requesting Backup/VO_MOD/TOC/a.ogg")]
    [InlineData("Backup Request Lines/VO_MOD/TOC/a.ogg")]
    [InlineData("Original Voices/VO_MOD/TOC/a.ogg")]
    [InlineData("Vanilla game files/VO_MOD/TOC/a.ogg")]
    public void Folder_names_that_only_sound_like_a_backup_are_left_alone(string path) =>
        Assert.Equal([path], Analyze(path).ResolveDefaults().InstalledSources());

    [Fact]
    public void Original_and_new_voices_for_one_character_stay_a_choice()
    {
        var analysis = Analyze("Original/VO_MOD/TOC/a.ogg", "New/VO_MOD/TOC/a.ogg");
        Assert.Equal(["New", "Original"], Assert.Single(analysis.Variants).Options.Select(o => o.Title));
        Assert.Equal(["New/VO_MOD/TOC/a.ogg"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Subtitles_alone_may_mute_the_character()
    {
        var analysis = Analyze("VO_MOD/SWATJudge/sub_en.csv", "VO_MOD/TOC/sub_en.csv", "VO_MOD/TOC/a.ogg");
        Assert.Equal(FileKind.VoiceOver, analysis.File("VO_MOD/SWATJudge/sub_en.csv").Kind);
        var message = analysis.Issue(IssueCode.VoiceReplacesCharacter).Message;
        Assert.Contains("SWATJudge 只有字幕", message);
        Assert.DoesNotContain("TOC 只有字幕", message);
    }

    [Fact]
    public void Old_VO_layout_is_moved_to_VO_MOD_and_mentioned()
    {
        const string path = "SWAT4_TOC_toRoN/Content/VO/TOC/TOCPort_1.ogg";
        var analysis = Analyze(path);
        Assert.Equal("Game:ReadyOrNot/Content/VO_MOD/TOC/TOCPort_1.ogg", analysis.TargetOf(path));
        Assert.Contains(analysis.Issues, i => i.Message.Contains("Content\\VO") && i.Paths.Contains(path));
    }

    [Fact]
    public void Wav_is_not_installed()
    {
        var analysis = Analyze("SWATJudge/a.ogg", "SWATJudge/b.wav", "SWATJudge/Old Wavs/c.wav", "loose.wav");
        foreach (var path in new[] { "SWATJudge/b.wav", "SWATJudge/Old Wavs/c.wav", "loose.wav" })
        {
            Assert.Null(analysis.File(path).Target);
            Assert.NotEqual(FileKind.VoiceOver, analysis.File(path).Kind);
        }
        Assert.Equal(3, analysis.Issue(IssueCode.UnsupportedAudio).Paths.Count);
        Assert.Empty(analysis.VoiceQuestions);
        Assert.False(analysis.Has(IssueCode.UnknownFiles));
        Assert.Equal(["SWATJudge/a.ogg"], analysis.ResolveDefaults().InstalledSources());
    }

    [Fact]
    public void Character_folder_with_only_wav_installs_nothing()
    {
        var analysis = Analyze("VO_MOD/TOC/a.wav", "VO_MOD/TOC/b.wav");
        Assert.True(analysis.Has(IssueCode.NothingInstallable));
        Assert.Equal(IssueSeverity.Warning, analysis.Issue(IssueCode.UnsupportedAudio).Severity);
        Assert.False(analysis.Has(IssueCode.VoiceReplacesCharacter));
    }

    [Fact]
    public void Loose_voice_files_need_a_character_from_the_user()
    {
        var analysis = AnalyzeNamed("VO_GFL_TOC_Angelia-5243-1-0-1797480690.zip", "AcknowledgeGeneric_0.ogg", "AcknowledgeGeneric_1.ogg", "sub_en.csv", "readme.txt");
        var question = Assert.Single(analysis.VoiceQuestions);
        Assert.Equal("", question.SourceFolder);
        Assert.Equal(["AcknowledgeGeneric_0.ogg", "AcknowledgeGeneric_1.ogg", "sub_en.csv"], question.SourcePaths);
        Assert.Equal("TOC", question.Suggestions[0]);
        Assert.True(analysis.NeedsUserInput);
        Assert.False(analysis.Has(IssueCode.NothingInstallable));
        Assert.True(analysis.Has(IssueCode.VoiceReplacesCharacter));
        Assert.All(question.SourcePaths, p => { Assert.Equal(FileKind.VoiceOver, analysis.File(p).Kind); Assert.Null(analysis.File(p).Target); });

        var files = analysis.ResolveDefaults();
        Assert.Equal("Game:ReadyOrNot/Content/VO_MOD/TOC/AcknowledgeGeneric_0.ogg", files.Single(f => f.LibraryPath == "AcknowledgeGeneric_0.ogg").Target!.ToString());
        Assert.Equal("Game:ReadyOrNot/Content/VO_MOD/TOC/sub_en.csv", files.Single(f => f.LibraryPath == "sub_en.csv").Target!.ToString());
    }

    [Fact]
    public void Each_loose_folder_is_asked_separately_and_unknown_names_are_accepted()
    {
        var analysis = AnalyzeNamed("voices.zip", "Male voice/a.ogg", "Female voice/a.ogg");
        Assert.Equal(2, analysis.VoiceQuestions.Count);
        Assert.All(analysis.VoiceQuestions, q => Assert.Empty(q.Suggestions));

        var defaults = ImportChoices.Defaults(analysis);
        Assert.Throws<ImportChoiceException>(() => Analyzer.Resolve(analysis, defaults));

        var answers = analysis.VoiceQuestions.ToDictionary(q => q.Id, q => q.SourceFolder.StartsWith("Male") ? "BrandNewGuy" : "swatjudge");
        var files = Analyzer.Resolve(analysis, defaults with { VoiceFolders = answers });
        Assert.Equal("Game:ReadyOrNot/Content/VO_MOD/BrandNewGuy/a.ogg", files.Single(f => f.LibraryPath == "Male voice/a.ogg").Target!.ToString());
        Assert.Equal("Game:ReadyOrNot/Content/VO_MOD/SWATJudge/a.ogg", files.Single(f => f.LibraryPath == "Female voice/a.ogg").Target!.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("TOC/../../x")]
    [InlineData("a\\b")]
    [InlineData("CON")]
    [InlineData("bad:name")]
    public void Unsafe_character_folder_is_refused(string folder)
    {
        var analysis = AnalyzeNamed("voices.zip", "a.ogg");
        var choices = ImportChoices.Defaults(analysis) with { VoiceFolders = new Dictionary<string, string> { [analysis.VoiceQuestions[0].Id] = folder } };
        Assert.Throws<ImportChoiceException>(() => Analyzer.Resolve(analysis, choices));
    }

    [Fact]
    public void Two_loose_folders_sent_to_the_same_character_with_the_same_file_are_refused()
    {
        var analysis = AnalyzeNamed("voices.zip", "A/a.ogg", "B/a.ogg");
        var answers = analysis.VoiceQuestions.ToDictionary(q => q.Id, _ => "TOC");
        Assert.Throws<ImportChoiceException>(() => Analyzer.Resolve(analysis, ImportChoices.Defaults(analysis) with { VoiceFolders = answers }));
    }

    [Fact]
    public void Sound_samples_of_a_tool_are_not_voice_files()
    {
        var analysis = Analyze("VoiceLineToolKit.exe", "samples/test.ogg", "lib/beep.wav");
        Assert.Empty(analysis.VoiceQuestions);
        Assert.Null(analysis.File("samples/test.ogg").Target);
        Assert.NotEqual(FileKind.VoiceOver, analysis.File("samples/test.ogg").Kind);
        Assert.False(analysis.Has(IssueCode.VoiceReplacesCharacter));
        Assert.True(analysis.Has(IssueCode.NothingInstallable));
    }
}
