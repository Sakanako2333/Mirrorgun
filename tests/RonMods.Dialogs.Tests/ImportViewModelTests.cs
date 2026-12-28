using RonMods.Contracts;
using RonMods.Dialogs.Import;
using RonMods.Dialogs.Shell;
using RonMods.Ui;

namespace RonMods.Dialogs.Tests;

public class ImportViewModelTests
{
    [Fact]
    public void Without_questions_it_can_be_imported_at_once_with_the_suggested_name()
    {
        var model = new ImportViewModel(Samples.Simple());
        ImportDecision? decision = null;
        model.CloseRequested += d => decision = d;

        Assert.Contains("3 个 pak、1 个音频文件", model.Summary);
        Assert.False(model.HasGroups);
        Assert.False(model.HasVoiceQuestions);
        model.ImportCommand.Execute(null);

        Assert.Equal("Gunfighter Sounds", decision!.Choices.Name);
        Assert.Null(decision.ReplaceModId);
    }

    [Fact]
    public void A_version_must_be_chosen_first()
    {
        var model = new ImportViewModel(Samples.TwoVersions());
        var group = (SingleChoiceGroupViewModel)model.Groups[0];

        Assert.False(model.ImportCommand.CanExecute(null));
        Assert.Contains("要安装哪个版本", model.BlockReason);

        group.SelectedOption = group.Options[1];

        Assert.True(model.ImportCommand.CanExecute(null));
        Assert.Equal(["without"], model.BuildDecision().Choices.SelectedOptions["version"]);
        Assert.Equal(1, model.InstallCount);
    }

    [Fact]
    public void What_is_not_picked_is_kept_unless_the_player_does_not_want_it()
    {
        var model = new ImportViewModel(Samples.Collection());
        var group = (MultiChoiceGroupViewModel)model.Groups[0];
        // Nothing is left out, so there is nothing to ask; it can still be taken out later.
        Assert.False(model.CanKeepOthers);
        Assert.True(model.BuildDecision().Choices.KeepOthers);

        group.Toggle(group.Options[0]);
        Assert.True(model.CanKeepOthers);
        Assert.Contains("不会放进游戏", model.KeepOthersText);
        Assert.Contains(model.CreateFileList().Rows, r => r.Outcome.Contains("只存进 mod 库"));

        model.KeepOthers = false;
        Assert.False(model.BuildDecision().Choices.KeepOthers);
        Assert.DoesNotContain(model.CreateFileList().Rows, r => r.Outcome.Contains("只存进 mod 库"));

        Assert.False(new ImportViewModel(Samples.Simple()).BuildDecision().Choices.KeepOthers);
    }

    [Fact]
    public void Two_defaults_for_an_either_or_question_are_not_taken_as_an_answer()
    {
        var analysis = Samples.TwoVersions();
        var group = analysis.Variants[0];
        analysis = analysis with { Variants = [group with { Options = group.Options.Select(o => o with { SelectedByDefault = true }).ToList() }] };

        var model = new ImportViewModel(analysis);

        Assert.True(model.Groups[0].IsMissing);
        Assert.False(model.CanImport);
    }

    [Fact]
    public void A_collection_starts_with_its_defaults_and_needs_at_least_one_part()
    {
        var model = new ImportViewModel(Samples.Collection());
        var group = (MultiChoiceGroupViewModel)model.Groups[0];
        Assert.Equal(38, group.SelectedCount);
        Assert.True(model.CanImport);

        group.SelectNoneCommand.Execute(null);
        Assert.False(model.CanImport);

        group.Toggle(group.Options[3]);
        Assert.True(model.CanImport);
        Assert.Equal(["gun3"], model.BuildDecision().Choices.SelectedOptions["skins"]);

        group.SelectAllCommand.Execute(null);
        Assert.Equal(38, model.InstallCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("SWAT/Judge")]
    [InlineData(@"SWAT\Judge")]
    [InlineData("..")]
    [InlineData("SWAT:Judge")]
    [InlineData("Judge.")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    public void An_unusable_character_folder_blocks_the_import(string folder)
    {
        var model = new ImportViewModel(Samples.LooseVoices());
        model.VoiceQuestions[0].Folder = folder;

        Assert.False(model.ImportCommand.CanExecute(null));
        Assert.NotNull(model.VoiceQuestions[0].VisibleError);
        Assert.NotNull(model.BlockReason);
    }

    [Fact]
    public void A_character_folder_is_trimmed_and_uses_the_spelling_of_the_suggestion()
    {
        var model = new ImportViewModel(Samples.LooseVoices());
        Assert.Equal("SWATJudge", model.BuildDecision().Choices.VoiceFolders["voice"]);

        model.VoiceQuestions[0].Folder = " toc ";
        Assert.Equal("TOC", model.BuildDecision().Choices.VoiceFolders["voice"]);

        model.VoiceQuestions[0].Folder = "Station Trainer";
        Assert.Equal("Station Trainer", model.BuildDecision().Choices.VoiceFolders["voice"]);
    }

    [Fact]
    public void Without_suggestions_the_empty_field_blocks_but_does_not_complain_yet()
    {
        var model = new ImportViewModel(Samples.LooseVoices(withSuggestions: false));

        Assert.False(model.CanImport);
        Assert.Null(model.VoiceQuestions[0].VisibleError);
    }

    [Fact]
    public void Voice_files_of_an_unselected_part_need_no_character()
    {
        var voice = Samples.LooseVoice("Voices/a.ogg", 80);
        var pak = Samples.Pak("a_P.pak", 1);
        var model = new ImportViewModel(Samples.Analysis("x", null, null, [voice, pak],
            [new VariantGroup("g", "内容", SelectionMode.AnyNumber, [new VariantOption("v", "语音", [voice.SourcePath], true)])],
            [new VoiceFolderQuestion("q", "Voices", [voice.SourcePath], [])]));
        Assert.False(model.CanImport);

        ((MultiChoiceGroupViewModel)model.Groups[0]).SelectNoneCommand.Execute(null);

        Assert.True(model.CanImport);
        Assert.Empty(model.BuildDecision().Choices.VoiceFolders);
    }

    [Fact]
    public void Updating_is_the_default_when_the_mod_exists_and_keeps_its_name()
    {
        var existing = Samples.Mod("My Sounds", "2.0");
        var model = new ImportViewModel(Samples.Simple(), existing);

        Assert.Equal("更新", model.ImportText);
        Assert.Equal(existing.Id, model.BuildDecision().ReplaceModId);
        Assert.Equal("My Sounds", model.BuildDecision().Choices.Name);

        model.AddAsNew = true;

        Assert.Equal("导入", model.ImportText);
        Assert.Null(model.BuildDecision().ReplaceModId);
        Assert.Equal("Gunfighter Sounds", model.BuildDecision().Choices.Name);
    }

    [Fact]
    public void A_patch_is_added_beside_the_mod_unless_the_player_says_otherwise()
    {
        var existing = Samples.Mod("Gunfighter Sounds", "2.0");
        var model = new ImportViewModel(Samples.Simple(), existing, relation: ExistingRelation.PatchedByThis);

        Assert.True(model.AddAsPatch);
        Assert.False(model.AddAsNew || model.ReplaceExisting);
        Assert.Null(model.BuildDecision().ReplaceModId);
        Assert.StartsWith("不建议", model.UpdateHint);

        model.AddAsNew = true;
        Assert.False(model.AddAsPatch);
        Assert.Equal("Gunfighter Sounds", model.BuildDecision().Choices.Name);
        model.AddAsPatch = true;
        Assert.False(model.AddAsNew);
        Assert.Equal("Gunfighter Sounds（补丁）", model.BuildDecision().Choices.Name);
        model.ReplaceExisting = true;
        Assert.False(model.AddAsPatch);
        Assert.Equal(existing.Id, model.BuildDecision().ReplaceModId);
        Assert.Equal("Gunfighter Sounds", model.BuildDecision().Choices.Name);
        model.AddAsNew = true;
        Assert.Equal("Gunfighter Sounds", model.BuildDecision().Choices.Name);
        model.AddAsPatch = true;
        model.Name = "My own name";
        model.AddAsNew = true;
        Assert.Equal("My own name", model.BuildDecision().Choices.Name);
    }

    [Fact]
    public void Another_file_of_the_same_page_does_not_replace_the_mod()
    {
        var model = new ImportViewModel(Samples.Simple(), Samples.Mod("Voices"), relation: ExistingRelation.OtherFileOfPage);
        Assert.True(model.AddAsNew);
        Assert.Null(model.BuildDecision().ReplaceModId);
        Assert.Contains("对不上", model.ExistingText);
        model.AddAsPatch = true;
        Assert.Null(model.BuildDecision().ReplaceModId);
    }

    [Fact]
    public void A_patch_for_several_mods_offers_no_update_and_names_them()
    {
        var model = new ImportViewModel(Samples.UpdatePack(), patchFor: Samples.UpdatePackIsFor());
        Assert.True(model.HasImportKinds);
        Assert.False(model.HasExisting);
        Assert.True(model.AddAsPatch);
        Assert.True(model.BuildDecision().Choices.AsPatch);
        model.AddAsNew = true;
        Assert.False(model.BuildDecision().Choices.AsPatch);
        model.AddAsPatch = true;
        // Nobody was asked.
        Assert.Null(new ImportViewModel(Samples.Simple()).BuildDecision().Choices.AsPatch);
        // The Japanese voices are chosen; the Chinese ones are neither named nor missed.
        Assert.StartsWith("给“AsteriaRedOne_Char_V10”、“AsteriaRedOne_VoiceJP_V10”的补丁", model.PatchHint);
        Assert.DoesNotContain("没有启用", model.PatchHint);

        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var voices = (SingleChoiceGroupViewModel)model.Groups[0];
        voices.SelectedOption = voices.Options[0];
        Assert.Contains(nameof(model.PatchHint), changed);
        Assert.StartsWith("给“AsteriaRedOne_Char_V10”、“AsteriaRedOne_VoiceCN_V10”的补丁", model.PatchHint);
        Assert.Contains("现在“AsteriaRedOne_VoiceCN_V10”没有启用", model.PatchHint);
        Assert.False(new ImportViewModel(Samples.Simple()).HasImportKinds);
    }

    [Fact]
    public void A_patch_that_follows_the_voices_does_not_complain_about_the_ones_that_are_off()
    {
        var pack = Samples.UpdatePack();
        var group = pack.Variants[0];
        var automatic = new VariantOption("g1.auto", "自动", [.. group.Options.SelectMany(o => o.SourcePaths)], true) { FollowsLanguage = true };
        pack = pack with { Variants = [group with { Options = [automatic, .. group.Options.Select(o => o with { SelectedByDefault = false })] }] };
        var model = new ImportViewModel(pack, patchFor: Samples.UpdatePackIsFor());
        Assert.Equal(4, model.InstallCount);
        Assert.StartsWith("给“AsteriaRedOne_Char_V10”、“AsteriaRedOne_VoiceJP_V10”的补丁", model.PatchHint);
        Assert.DoesNotContain("没有启用", model.PatchHint);
        Assert.Equal(["g1.auto"], model.BuildDecision().Choices.SelectedOptions["g1"]);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void A_match_found_late_is_shown_and_must_be_confirmed_again(bool shownBefore)
    {
        var (first, exact) = (Samples.Mod("Main file"), Samples.Mod("Optional file", "3.0"));
        var found = shownBefore ? first : null;
        var model = new ImportViewModel(Samples.Simple(), found, findExisting: () => found);
        var decisions = new List<ImportDecision?>();
        model.CloseRequested += decisions.Add;

        found = exact;
        model.ImportCommand.Execute(null);
        Assert.Empty(decisions);
        Assert.Contains("“Optional file”（版本 3.0）", model.ExistingText);
        Assert.False(model.ReplaceExisting);
        Assert.False(model.AddAsNew || model.AddAsPatch);
        // A second click of a double click.
        Assert.False(model.ImportCommand.CanExecute(null));
        Assert.Contains("Optional file", model.BlockReason);

        model.ReplaceExisting = true;
        model.ImportCommand.Execute(null);
        Assert.Equal(exact.Id, Assert.Single(decisions)!.ReplaceModId);
        Assert.Equal("Optional file", decisions[0]!.Choices.Name);
    }

    [Fact]
    public void After_a_late_match_the_archive_can_still_be_added_as_another_mod()
    {
        ModPackage? found = null;
        var model = new ImportViewModel(Samples.Simple(), findExisting: () => found);
        ImportDecision? decision = null;
        model.CloseRequested += d => decision = d;
        found = Samples.Mod("Same archive");
        model.ImportCommand.Execute(null);
        model.AddAsNew = true;
        model.ImportCommand.Execute(null);
        Assert.Null(decision!.ReplaceModId);
        Assert.Equal("Gunfighter Sounds", decision.Choices.Name);
    }

    [Fact]
    public void An_empty_name_blocks_only_when_the_name_is_used()
    {
        var model = new ImportViewModel(Samples.Simple(), Samples.Mod("My Sounds")) { AddAsNew = true, Name = "  " };
        Assert.False(model.CanImport);
        Assert.NotNull(model.NameError);

        model.ReplaceExisting = true;
        Assert.True(model.CanImport);
        Assert.Null(model.NameError);
    }

    [Fact]
    public void A_blocking_issue_disables_the_button_and_comes_first()
    {
        var model = new ImportViewModel(Samples.Blocked());

        Assert.True(model.IsBlocked);
        Assert.False(model.ImportCommand.CanExecute(null));
        Assert.True(model.HasBlockReason);
        Assert.Equal(Tone.Danger, model.Issues[0].Tone);
    }

    [Fact]
    public void Nothing_installable_offers_only_closing()
    {
        var model = new ImportViewModel(Samples.OnlyUe4ss());

        Assert.True(model.IsNothingInstallable);
        Assert.Equal("关闭", model.CancelText);
        Assert.False(model.ImportCommand.CanExecute(null));
        Assert.Contains("UE4SS", model.NothingInstallableText);
    }

    [Fact]
    public void Missing_voice_lines_are_warned_about_first_even_if_the_analysis_does_not()
    {
        var fromUs = new ImportViewModel(Samples.Stress()).Issues;
        Assert.Contains("不会有声音", fromUs[0].Message);
        Assert.Equal(Tone.Warning, fromUs[0].Tone);

        var analysis = Samples.Stress();
        var given = Samples.Issue(IssueSeverity.Warning, IssueCode.VoiceReplacesCharacter, "来自分析的提示");
        var fromAnalysis = new ImportViewModel(analysis with { Issues = [.. analysis.Issues, given] }).Issues;
        Assert.Equal("来自分析的提示", fromAnalysis[0].Message);
        Assert.Equal(2, fromAnalysis.Count);
    }

    [Fact]
    public void Subtitles_are_counted_apart_and_wav_files_are_explained()
    {
        var model = new ImportViewModel(Samples.Analysis("x", null, null,
        [
            Samples.Voice("TOC/a.ogg", "TOC", 80), Samples.Voice("TOC/sub_en.csv", "TOC", 4), Samples.Other("TOC/a.wav", FileKind.Unknown),
        ]));

        Assert.Contains("1 个语音文件、1 个字幕", model.Summary);
        Assert.Contains(model.CreateFileList().Rows, r => r.Source == "TOC/a.wav" && !r.Installed && r.Outcome.Contains(".ogg"));
    }

    [Fact]
    public void A_map_cache_is_explained() =>
        Assert.Contains(new ImportViewModel(Samples.Map()).Issues, i => i.Message.Contains("不是你的游戏进度") && i.Message.Contains("地图版本一致"));

    [Fact]
    public void The_file_list_follows_the_answers()
    {
        var model = new ImportViewModel(Samples.LooseVoices());
        model.VoiceQuestions[0].Folder = "TOC";
        var row = model.CreateFileList().Rows.Single(r => r.Source.EndsWith("Judge_Line_0001.ogg"));
        Assert.Equal(@"ReadyOrNot\Content\VO_MOD\TOC\Judge_Line_0001.ogg", row.Outcome);

        model.VoiceQuestions[0].Folder = "";
        Assert.DoesNotContain(model.CreateFileList().Rows, r => r.Installed);
    }

    [Fact]
    public void A_file_in_two_groups_is_installed_only_when_both_ask_for_it()
    {
        var model = new ImportViewModel(Samples.SharedFile());
        var version = (SingleChoiceGroupViewModel)model.Groups[0];
        var extra = (MultiChoiceGroupViewModel)model.Groups[1];

        void Expect(int count, string size, bool shared)
        {
            Assert.Equal(count, model.InstallCount);
            Assert.Contains($"{count} 个 pak，共 {size}", model.Summary);
            Assert.Equal(shared, model.CreateFileList().Rows.Single(r => r.Source == "Shared/s_P.pak").Installed);
        }

        Expect(2, "50 MB", true);
        extra.Toggle(extra.Options[0]);
        Expect(1, "10 MB", false);
        extra.Toggle(extra.Options[0]);
        version.SelectedOption = version.Options[1];
        Expect(1, "20 MB", false);
    }

    [Fact]
    public void None_of_these_is_an_answer_and_shows_no_size()
    {
        var model = new ImportViewModel(Samples.OptionalAlternatives());
        var level = (SingleChoiceGroupViewModel)model.Groups[0];
        Assert.False(model.CanImport);
        Assert.Equal(string.Empty, level.Options[0].Detail);
        Assert.Equal("都不装", level.Options[0].ToString());

        level.SelectedOption = level.Options[0];

        Assert.True(model.CanImport);
        Assert.Equal(["none"], model.BuildDecision().Choices.SelectedOptions["level"]);
        Assert.Equal(2, model.InstallCount);
        Assert.DoesNotContain(model.CreateFileList().Rows, r => r.Installed && (r.Source.StartsWith("Hard/") || r.Source.StartsWith("Easy/")));
    }

    [Fact]
    public void A_warning_about_parts_that_exclude_each_other_stands_beside_that_choice()
    {
        var model = new ImportViewModel(Samples.OptionalAlternatives());

        Assert.False(model.Groups[0].HasNotices);
        Assert.Contains("闪退", Assert.Single(model.Groups[1].Notices).Message);
        Assert.DoesNotContain(model.Issues, i => i.Message.Contains("闪退"));
        Assert.Contains(model.CreateFileList().Rows, r => r.Source.StartsWith("Original/") && !r.Installed && r.Outcome.Contains("游戏自带"));

        // Without any choice in the dialog it must still be seen.
        var analysis = Samples.Simple();
        var plain = new ImportViewModel(analysis with { Issues = [Samples.Issue(IssueSeverity.Warning, IssueCode.PossiblyExclusive, "可能闪退")] });
        Assert.Contains(plain.Issues, i => i.Message == "可能闪退");
    }

    [Fact]
    public void Three_thousand_files_answer_quickly()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var model = new ImportViewModel(Samples.Stress());
        var single = (SingleChoiceGroupViewModel)model.Groups[0];
        foreach (var option in single.Options) single.SelectedOption = option;
        var list = model.CreateFileList();

        Assert.Equal(3004, model.InstallCount);
        Assert.Equal(40 + 12 + 3000 + 180, list.Rows.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"took {watch.Elapsed}");
    }
}
