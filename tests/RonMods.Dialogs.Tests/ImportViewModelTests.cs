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
    public void What_is_not_picked_can_be_switched_to_later()
    {
        var model = new ImportViewModel(Samples.Collection());
        var group = (MultiChoiceGroupViewModel)model.Groups[0];
        Assert.DoesNotContain(model.CreateFileList().Rows, r => r.Outcome.Contains("以后可以换"));
        group.Toggle(group.Options[0]);
        Assert.Contains(model.CreateFileList().Rows, r => !r.Installed && r.Outcome.Contains("以后可以换"));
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
    public void Without_a_character_the_import_goes_on_and_the_window_says_what_that_means()
    {
        var model = new ImportViewModel(Samples.LooseVoices(withSuggestions: false));
        Check();

        // Also when there was a suggestion and the player empties the field.
        model = new ImportViewModel(Samples.LooseVoices());
        Assert.False(model.VoiceQuestions[0].IsOpen);
        model.VoiceQuestions[0].Folder = "  ";
        Check();

        void Check()
        {
            Assert.True(model.CanImport);
            Assert.True(model.VoiceQuestions[0] is { IsOpen: true, VisibleError: null, HasTargetText: false });
            Assert.Contains("还没选角色", model.Summary);
            Assert.Empty(model.BuildDecision().Choices.VoiceFolders);
            Assert.Contains(model.CreateFileList().Rows, r => r.Outcome == "还没选角色，暂时不会装进游戏，以后可以在详情里选");
        }
    }

    [Fact]
    public void An_update_starts_with_the_character_the_mod_has()
    {
        var analysis = Samples.LooseVoices();
        ImportViewModel With(string before) => new(analysis with { VoiceQuestions = [analysis.VoiceQuestions[0] with { Before = before }] });
        Assert.Equal("SWATEli", With("SWATEli").BuildDecision().Choices.VoiceFolders["voice"]);
        Assert.Empty(With("").BuildDecision().Choices.VoiceFolders);
    }

    [Fact]
    public void Voice_files_of_an_unselected_part_need_no_character()
    {
        var voice = Samples.LooseVoice("Voices/a.ogg", 80);
        var pak = Samples.Pak("a_P.pak", 1);
        var model = new ImportViewModel(Samples.Analysis("x", null, null, [voice, pak],
            [new VariantGroup("g", "内容", SelectionMode.AnyNumber, [new VariantOption("v", "语音", [voice.SourcePath], true)])],
            [new VoiceFolderQuestion("q", "Voices", [voice.SourcePath], [])]));
        Assert.True(model.VoiceQuestions[0].IsOpen);

        ((MultiChoiceGroupViewModel)model.Groups[0]).SelectNoneCommand.Execute(null);

        Assert.True(model.CanImport);
        Assert.False(model.VoiceQuestions[0].IsOpen);
        Assert.Empty(model.BuildDecision().Choices.VoiceFolders);
    }

    [Fact]
    public void The_same_mod_starts_as_an_update_and_keeps_its_name()
    {
        var existing = Samples.Mod("My Sounds", "2.0");
        var model = new ImportViewModel(Samples.Simple(), existing);
        Assert.True(model.ReplaceExisting);
        Assert.False(model.AddAsNew || model.AddAsPatch || model.HasBlockReason);
        Assert.True(model.CanImport);
        Assert.Equal("更新", model.ImportText);
        Assert.Equal(existing.Id, model.BuildDecision().ReplaceModId);
        Assert.Equal("My Sounds", model.BuildDecision().Choices.Name);

        model.AddAsNew = true;

        Assert.Equal("导入", model.ImportText);
        Assert.Null(model.BuildDecision().ReplaceModId);
        Assert.Equal("Gunfighter Sounds", model.BuildDecision().Choices.Name);
    }

    /// <summary>Migrating from Vortex: every mod there is one of its own.</summary>
    [Theory]
    [InlineData(ExistingRelation.SameMod)]
    [InlineData(ExistingRelation.PatchedByThis)]
    public void Files_that_only_may_be_added_are_never_an_update(ExistingRelation relation)
    {
        var existing = Samples.Mod("My Sounds", "2.0");
        var model = new ImportViewModel(Samples.Simple(), existing, relation: relation, library: [existing, Samples.Mod("Other", "1")], addsOnly: true);
        Assert.False(model.CanUpdate || model.ReplaceExisting || model.UpdatesExisting);
        Assert.Equal(relation == ExistingRelation.PatchedByThis, model.AddAsPatch);
        Assert.True(model.CanImport);
        Assert.Null(model.BuildDecision().ReplaceModId);
        Assert.NotEmpty(model.PatchTargets);
    }

    /// <summary>9442: three paks that look like versions and are most likely one set.</summary>
    internal static PackageAnalysis Guessed()
    {
        PlannedFile[] files = [Samples.Pak("pakchunk99-Red_P.pak", 1), Samples.Pak("pakchunk99-Red_1_P.pak", 2), Samples.Pak("pakchunk99-Red_2_P.pak", 3)];
        return Samples.Analysis("GFL2 Char", "4", "GFL2 Char-9442-4-1796340468.zip", files, [new VariantGroup("g1", "选择版本", SelectionMode.AnyNumber,
            [new VariantOption("a", "标准版", [files[0].SourcePath], true), new VariantOption("b", "1", [files[1].SourcePath], false), new VariantOption("c", "2", [files[2].SourcePath], false)]) { LooksExclusive = true }]);
    }

    [Fact]
    public void What_only_looks_like_versions_can_be_ticked_together_and_says_so()
    {
        var model = new ImportViewModel(Guessed());
        var group = Assert.IsType<MultiChoiceGroupViewModel>(Assert.Single(model.Groups));
        Assert.Equal("看起来是同一个东西的几个版本，作者可能要求只选一个，请看 Mod 的说明。", Assert.Single(group.Notices).Message);
        Assert.Equal((1, true), (model.InstallCount, model.CanImport));
        group.Toggle(group.Options[1]);
        group.Toggle(group.Options[2]);
        Assert.Equal(3, model.InstallCount);
        Assert.Equal(["a", "b", "c"], model.BuildDecision().Choices.SelectedOptions["g1"].Order());
        // An ordinary collection needs no such remark.
        Assert.All(new ImportViewModel(Samples.Collection()).Groups, g => Assert.Empty(g.Notices));
    }

    /// <summary>The language is asked as for any mod, and for a patch with "automatic" on top. The other question is the same in both.</summary>
    internal static (PackageAnalysis Analysis, IReadOnlyList<VariantGroup> AsPatch) Languages()
    {
        PlannedFile[] files = [Samples.Pak("CN/v_P.pak", 1), Samples.Pak("JP/v_P.pak", 2), Samples.Pak("KR/v_P.pak", 3), Samples.Pak("a_P.pak", 1), Samples.Pak("b_P.pak", 1)];
        var parts = new VariantGroup("parts", "部件", SelectionMode.AnyNumber, [new VariantOption("a", "A", ["a_P.pak"], true), new VariantOption("b", "B", ["b_P.pak"], false)]);
        VariantOption Language(string id, string title, string folder, bool selected) => new(id, title, [folder + "/v_P.pak"], selected) { Language = id };
        var plain = new VariantGroup("lang", "语言", SelectionMode.ExactlyOne, [Language("zh", "中文", "CN", true), Language("ja", "日文", "JP", false), Language("ko", "韩文", "KR", false)]);
        var asPatch = plain with { Options = [new VariantOption("lang.auto", "自动", ["CN/v_P.pak", "JP/v_P.pak", "KR/v_P.pak"], true) { FollowsLanguage = true }, .. plain.Options.Select(o => o with { SelectedByDefault = false })] };
        return (Samples.Analysis("Voices", "1.0", null, files, [plain, parts]), [asPatch, parts]);
    }

    [Theory, InlineData(ExistingRelation.SameMod), InlineData(ExistingRelation.OtherFileOfPage)]
    public void For_a_patch_the_language_starts_as_automatic_and_a_pick_is_never_lost(ExistingRelation relation)
    {
        var (analysis, asPatch) = Languages();
        var changed = new List<string?>();
        ImportViewModel Open()
        {
            var opened = new ImportViewModel(analysis, Samples.Mod("Voices", "0.9"), relation: relation, patchVariants: asPatch);
            opened.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            return opened;
        }
        static string Picked(ImportViewModel m) => string.Join('+', m.Groups.SelectMany(g => g.SelectedIds));
        static void Pick(ImportViewModel m, string id) { var g = (SingleChoiceGroupViewModel)m.Groups[0]; g.SelectedOption = g.Options.Single(o => o.Id == id); }
        static void Answer(ImportViewModel m, string answer) { if (answer == "patch") m.AddAsPatch = true; else if (answer == "new") m.AddAsNew = true; else m.ReplaceExisting = true; }

        // Nothing picked by hand: each answer has its own start, however often it changes.
        var model = Open();
        Assert.Equal((3, "zh+a"), (model.Groups[0].Options.Count, Picked(model)));
        foreach (var other in new[] { "update", "new" })
        {
            Answer(model, "patch");
            Assert.Contains(nameof(model.Groups), changed);
            Assert.Equal((4, "lang.auto+a"), (model.Groups[0].Options.Count, Picked(model)));
            Assert.Equal(["lang.auto"], model.BuildDecision().Choices.SelectedOptions["lang"]);
            Assert.Equal(4, model.InstallCount);
            Answer(model, other);
            Assert.Equal((3, "zh+a"), (model.Groups[0].Options.Count, Picked(model)));
            Assert.Equal(["zh"], model.BuildDecision().Choices.SelectedOptions["lang"]);
            Assert.Equal(2, model.InstallCount);
        }

        // Picked before the answer, and in the patch: it stays in both directions. So does what is ticked elsewhere.
        model = Open();
        Pick(model, "ja");
        ((MultiChoiceGroupViewModel)model.Groups[1]).Toggle(model.Groups[1].Options[1]);
        Answer(model, "patch");
        Assert.Equal("ja+a+b", Picked(model));
        Pick(model, "ko");
        Answer(model, "update");
        Assert.Equal("ko+a+b", Picked(model));
        // Back to automatic: only a patch has that, so the others keep the last language.
        Answer(model, "patch");
        Pick(model, "lang.auto");
        Answer(model, "new");
        Assert.Equal("ko+a+b", Picked(model));
        Answer(model, "patch");
        Assert.Equal("lang.auto+a+b", Picked(model));
        Assert.True(model.CanImport);
    }

    /// <summary>The archive turns out to be a patch in the library: an update of it goes on following the voices.</summary>
    [Fact]
    public void A_patch_recognised_late_is_updated_with_the_questions_of_a_patch()
    {
        var (analysis, asPatch) = Languages();
        var mod = Samples.Mod("Voices", "0.9");
        var target = InstallTarget.Create(TargetRoot.Game, GameFolders.ManagedPaks + "/v_P.pak");
        var patch = Samples.Mod("Voices（补丁）") with { Source = new ModSource(null, null, null, null, null) { IsPatch = true }, Files = [new ModFile("CN/v_P.pak", FileKind.Pak, target, 1, true) { Language = new FileLanguage("lang", "zh") }] };
        var found = mod;
        var model = new ImportViewModel(analysis, mod, findExisting: () => found, patchVariants: asPatch) { ReplaceExisting = true };
        Assert.Equal(["zh"], model.Groups[0].SelectedIds);
        found = patch;
        model.ImportCommand.Execute(null);
        Assert.False(model.CanImport);
        model.ReplaceExisting = true;
        Assert.Equal(["lang.auto"], model.BuildDecision().Choices.SelectedOptions["lang"]);
        Assert.Equal(patch.Id, model.BuildDecision().ReplaceModId);
        model.AddAsNew = true;
        Assert.Equal(["zh"], model.Groups[0].SelectedIds);
    }

    /// <summary>Nothing about these files looks like a patch. The answer counts all the same.</summary>
    [Fact]
    public void Who_says_patch_gets_a_patch_for_the_mod_in_question()
    {
        var existing = Samples.Mod("Gunfighter Sounds", "2.0");
        foreach (var relation in new[] { ExistingRelation.SameMod, ExistingRelation.OtherFileOfPage, ExistingRelation.PatchedByThis })
        {
            var model = new ImportViewModel(Samples.Simple(), existing, relation: relation) { AddAsPatch = true };
            var (choices, replaces) = model.BuildDecision();
            Assert.Equal((true, existing.Id, null), (choices.AsPatch, choices.PatchOf, replaces));
            // Where the program saw it by itself, the manager has already suggested such a name.
            if (relation != ExistingRelation.PatchedByThis) Assert.Equal("Gunfighter Sounds（补丁）", choices.Name);

            model.AddAsNew = true;
            choices = model.BuildDecision().Choices;
            // Where the program saw a patch, the answer "no" is noted, as before.
            Assert.Equal((relation == ExistingRelation.PatchedByThis ? false : null, (Guid?)null), (choices.AsPatch, choices.PatchOf));
            model.ReplaceExisting = true;
            choices = model.BuildDecision().Choices;
            Assert.Equal(((bool?)null, (Guid?)null), (choices.AsPatch, choices.PatchOf));
        }
    }

    /// <summary>Its files cover some of other mods too, which alone would have picked "a patch".</summary>
    [Fact]
    public void The_same_mod_starts_as_an_update_also_when_it_is_a_patch()
    {
        var model = new ImportViewModel(Samples.UpdatePack(), Samples.Mod("Update Pack", "10.0"), patchFor: Samples.UpdatePackIsFor());
        Assert.True(model.ReplaceExisting && model.CanImport);
        Assert.False(model.AddAsNew || model.AddAsPatch);
        model.AddAsPatch = true;
        Assert.True(model.CanImport);
        Assert.True(model.BuildDecision().Choices.AsPatch);
        Assert.Null(model.BuildDecision().ReplaceModId);
    }

    [Fact]
    public void A_patch_is_added_beside_the_mod_unless_the_player_says_otherwise()
    {
        var existing = Samples.Mod("Gunfighter Sounds", "2.0");
        var model = new ImportViewModel(Samples.Simple(), existing, relation: ExistingRelation.PatchedByThis);

        Assert.True(model.AddAsPatch);
        Assert.False(model.AddAsNew || model.ReplaceExisting);
        Assert.Null(model.BuildDecision().ReplaceModId);
        Assert.Contains("不能恢复", model.UpdateHint);
        Assert.Contains("“Gunfighter Sounds”保留不变", model.PatchHint);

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

    /// <summary>The program can be wrong. What it holds for likely shows in what is ticked and what comes first, and the words are the same every time.</summary>
    [Theory]
    [InlineData(ExistingRelation.SameMod, 0, 1, 2)]
    [InlineData(ExistingRelation.PatchedByThis, 2, 0, 1)]
    [InlineData(ExistingRelation.OtherFileOfPage, 2, 1, 0)]
    public void The_answers_say_what_they_do_and_not_which_one_to_take(ExistingRelation relation, int update, int patch, int add)
    {
        var model = new ImportViewModel(Samples.Simple(), Samples.Mod("Gunfighter Sounds", "2.0"), relation: relation);
        Assert.Equal((update, patch, add), (model.UpdateRow, model.PatchRow, model.AddRow));
        Assert.Equal((update == 0, patch == 0, add == 0), (model.ReplaceExisting, model.AddAsPatch, model.AddAsNew));
        Assert.Equal(new ImportViewModel(Samples.Simple(), Samples.Mod("Gunfighter Sounds", "2.0")).UpdateHint, model.UpdateHint);
        foreach (var text in new[] { model.ExistingText, model.UpdateHint, model.PatchHint })
            foreach (var word in new[] { "建议", "推荐", "只有", "才选", "才有用", "最好" }) Assert.DoesNotContain(word, text);
        // Nothing moves under the pointer when another one is ticked.
        model.ReplaceExisting = true;
        Assert.Equal((update, patch, add), (model.UpdateRow, model.PatchRow, model.AddRow));
    }

    [Fact]
    public void An_update_names_its_mod_and_another_one_can_be_picked()
    {
        var (first, second) = (Samples.Mod("Screens HD", "1.4"), Samples.Mod("Screens 4K", "1.3"));
        var group = Samples.TwoVersions().Variants[0];
        VariantGroup With(int picked) => group with { Options = [.. group.Options.Select((o, i) => o with { SelectedByDefault = i == picked })] };
        var model = new ImportViewModel(Samples.TwoVersions() with { Variants = [With(0)] }, first, candidates: [first, second],
            variantsFor: m => [With(m.Id == second.Id ? 1 : 0)], changedSettings: () => [], changedSettingsOf: m => m.Id == second.Id ? ["Screens/config.lua"] : []);
        Assert.Equal(["Screens HD（版本 1.4）", "Screens 4K（版本 1.3）"], model.UpdateTargets.Select(t => t.Title));
        Assert.Equal("更新“Screens HD（版本 1.4）”", model.UpdateTitle);
        Assert.StartsWith("“Screens HD”会换成这次的文件", model.UpdateHint);

        model.UpdateTarget = model.UpdateTargets[1];
        Assert.Equal("更新“Screens 4K（版本 1.3）”", model.UpdateTitle);
        Assert.Contains("config.lua", model.UpdateHint);
        // What was picked for that mod last time.
        Assert.Equal([group.Options[1].Id], model.Groups[0].SelectedIds);
        model.ReplaceExisting = true;
        Assert.Equal((second.Id, "Screens 4K"), (model.BuildDecision().ReplaceModId!.Value, model.BuildDecision().Choices.Name));
        // One mod is nothing to choose from.
        Assert.False(new ImportViewModel(Samples.Simple(), first).HasUpdateChoice);
    }

    [Fact]
    public void The_mods_a_patch_is_for_can_be_picked()
    {
        var model = new ImportViewModel(Samples.UpdatePack(), patchFor: Samples.UpdatePackIsFor());
        Guid Id(string part) => model.PatchTargets.Single(t => t.Mod.Name.Contains(part)).Mod.Id;
        var asFound = model.BuildDecision().Choices;
        Assert.Equal((null, false), (asFound.PatchOf, asFound.PatchOfOnly));
        Assert.Equal(new[] { Id("Char"), Id("VoiceJP") }.Order(), asFound.AlsoPatchOf.Order());

        model.PatchTargets.Single(t => t.Mod.Name.Contains("VoiceJP")).IsPicked = false;
        Assert.Equal("作为“AsteriaRedOne_Char_V10”的补丁导入", model.PatchTitle);
        var picked = model.BuildDecision().Choices;
        Assert.Equal((Id("Char"), 0, true), (picked.PatchOf!.Value, picked.AlsoPatchOf.Count, picked.PatchOfOnly));
        // It stays as the player left it when something else is answered.
        var voices = (SingleChoiceGroupViewModel)model.Groups[0];
        voices.SelectedOption = voices.Options[0];
        Assert.Equal([Id("Char")], model.PatchTargets.Where(t => t.IsPicked).Select(t => t.Mod.Id));

        foreach (var target in model.PatchTargets) target.IsPicked = false;
        Assert.False(model.CanImport);
        Assert.Equal("请选这是哪个 Mod 的补丁。", model.BlockReason);
        model.AddAsNew = true;
        Assert.True(model.CanImport);
        Assert.Equal((null, 0, false), (model.BuildDecision().Choices.PatchOf, model.BuildDecision().Choices.AlsoPatchOf.Count, model.BuildDecision().Choices.PatchOfOnly));
    }

    [Fact]
    public void An_update_can_replace_any_mod_of_the_library()
    {
        var (one, two, found) = (Samples.Mod("Alpha"), Samples.Mod("Bravo", "2.0"), Samples.Mod("Found"));
        var model = new ImportViewModel(Samples.Simple(), library: [two, one], nameAfterUpdate: m => m.Name + " new");
        // A new mod has a window without questions. They are one click away.
        Assert.True(model is { HasMore: true, HasImportKinds: false, AddAsNew: true, CanImport: true });
        model.ShowMoreCommand.Execute(null);
        Assert.True(model is { HasMore: false, HasImportKinds: true, AddAsNew: true, CanImport: true });
        Assert.Equal(("更新现有的 Mod", true, (UpdateTarget?)null), (model.UpdateTitle, model.HasUpdateChoice, model.UpdateTarget));
        model.ReplaceExisting = true;
        Assert.False(model.CanImport || model.UpdatesExisting);
        Assert.Equal("请选要更新哪个 Mod。", model.BlockReason);
        model.UpdateTarget = model.UpdateTargets[1];
        Assert.Equal(("更新“Bravo（版本 2.0）”", "Bravo new"), (model.UpdateTitle, model.UpdatedName));
        Assert.Equal((two.Id, "Bravo new"), (model.BuildDecision().ReplaceModId!.Value, model.BuildDecision().Choices.Name));

        // The recognised one is first and chosen.
        var known = new ImportViewModel(Samples.Simple(), found, library: [two, found, one]);
        Assert.Equal(["Found（版本 1.0）", "Alpha（版本 1.0）", "Bravo（版本 2.0）"], known.UpdateTargets.Select(t => t.Title));
        Assert.Equal(found.Id, known.UpdateTarget!.Mod.Id);
        Assert.True(known.ReplaceExisting && known.CanImport);
    }

    [Fact]
    public void A_patch_whose_mod_was_not_found_can_be_given_one_from_the_library()
    {
        var (one, two) = (Samples.Mod("Alpha"), Samples.Mod("Bravo"));
        Assert.False(new ImportViewModel(Samples.Simple(), library: []).HasMore);
        var model = new ImportViewModel(Samples.Simple(), library: [two, one]);
        // Nothing was recognised, so it starts as a mod of its own. The other answers are there all the same.
        model.ShowMoreCommand.Execute(null);
        Assert.True(model is { HasImportKinds: true, IsRecognised: false, AddAsNew: true, CanUpdate: true, ShowsPatchTargets: false, CanImport: true });
        model.AddAsPatch = true;
        Assert.Equal("请选这是哪个 Mod 的补丁。", model.BlockReason);
        Assert.True(model.ShowsPatchTargets);
        Assert.Equal(["Alpha", "Bravo"], model.VisiblePatchTargets.Select(t => t.Mod.Name));
        model.PatchSearch = " brav ";
        Assert.Single(model.VisiblePatchTargets).IsPicked = true;
        Assert.Equal("作为“Bravo”的补丁导入", model.PatchTitle);
        Assert.True(model.CanImport);
        // Whatever is searched for next, the tick stays in sight.
        model.PatchSearch = "alpha";
        Assert.Equal(["Alpha", "Bravo"], model.VisiblePatchTargets.Select(t => t.Mod.Name));
        var choices = model.BuildDecision().Choices;
        Assert.Equal((true, two.Id, true), (choices.AsPatch, choices.PatchOf, choices.PatchOfOnly));
        model.PatchTargets[0].IsPicked = true;
        Assert.Equal((1, "作为“Alpha”、“Bravo”的补丁导入"), (model.BuildDecision().Choices.AlsoPatchOf.Count, model.PatchTitle));
    }

    /// <summary>The program can be wrong about whose patch it is.</summary>
    [Fact]
    public void A_wrong_guess_is_unticked_and_the_right_mods_are_ticked_in_the_same_list()
    {
        var (guess, right, also) = (Samples.Mod("Zulu"), Samples.Mod("Alpha"), Samples.Mod("Bravo"));
        var model = new ImportViewModel(Samples.Simple(), guess, relation: ExistingRelation.PatchedByThis, library: [also, guess, right]);
        Assert.Contains("从名字看，这是它的补丁", model.ExistingText);
        // What was recognised is first and ticked, and stays in sight with another answer. The rest of the library comes with this one.
        model.AddAsNew = true;
        Assert.Equal([("Zulu", true)], model.VisiblePatchTargets.Select(t => (t.Mod.Name, t.IsPicked)));
        Assert.True(model is { ShowsPatchTargets: true, SearchesPatchTargets: false });
        model.AddAsPatch = true;
        Assert.Equal([("Zulu", true), ("Alpha", false), ("Bravo", false)], model.VisiblePatchTargets.Select(t => (t.Mod.Name, t.IsPicked)));
        foreach (var target in model.PatchTargets) target.IsPicked = !target.IsPicked;
        var choices = model.BuildDecision().Choices;
        Assert.Equal(new[] { right.Id, also.Id }.Order(), choices.AlsoPatchOf.Append(choices.PatchOf!.Value).Order());
        Assert.True(choices.PatchOfOnly);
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
    public void A_patch_for_several_mods_names_them()
    {
        var model = new ImportViewModel(Samples.UpdatePack(), patchFor: Samples.UpdatePackIsFor());
        Assert.True(model.HasImportKinds);
        Assert.False(model.HasExisting);
        // It may be a new version after all.
        Assert.True(model.CanUpdate);
        Assert.True(model.AddAsPatch);
        Assert.True(model.BuildDecision().Choices.AsPatch);
        model.AddAsNew = true;
        Assert.False(model.BuildDecision().Choices.AsPatch);
        model.AddAsPatch = true;
        // Nobody was asked.
        Assert.Null(new ImportViewModel(Samples.Simple()).BuildDecision().Choices.AsPatch);
        // The Japanese voices are chosen; the Chinese ones are neither named nor missed.
        Assert.Equal("作为“AsteriaRedOne_Char_V10”、“AsteriaRedOne_VoiceJP_V10”的补丁导入", model.PatchTitle);
        Assert.DoesNotContain("没有启用", model.PatchHint);

        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        var voices = (SingleChoiceGroupViewModel)model.Groups[0];
        voices.SelectedOption = voices.Options[0];
        Assert.Contains(nameof(model.PatchHint), changed);
        Assert.Equal("作为“AsteriaRedOne_Char_V10”、“AsteriaRedOne_VoiceCN_V10”的补丁导入", model.PatchTitle);
        Assert.Contains("“AsteriaRedOne_VoiceCN_V10”现在没有启用", model.PatchHint);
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
        Assert.Equal("作为“AsteriaRedOne_Char_V10”、“AsteriaRedOne_VoiceJP_V10”的补丁导入", model.PatchTitle);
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
    public void What_is_no_mod_offers_only_closing()
    {
        var model = new ImportViewModel(Samples.OnlyUe4ss() with { Issues = [Samples.Issue(IssueSeverity.Blocking, IssueCode.NothingInstallable, "里面的 UE4SS 不完整。")] });

        Assert.True(model.IsNothingInstallable);
        Assert.Equal("关闭", model.CancelText);
        Assert.False(model.ImportCommand.CanExecute(null));
        Assert.Contains("UE4SS", model.NothingInstallableText);
    }

    [Fact]
    public void With_nothing_to_install_it_can_be_imported_and_the_window_says_what_that_means()
    {
        foreach (var analysis in new[] { Samples.OnlyUe4ss(), Samples.OnlyUe4ss() with { Issues = [] } })
        {
            var model = new ImportViewModel(analysis);
            Assert.True(model.IsNormal && model.CanImport && !model.HasBlockReason);
            Assert.True(model.Summary.Contains("存进 Mod 库", StringComparison.Ordinal) && model.Summary.Contains("不会有效果", StringComparison.Ordinal), model.Summary);
            Assert.Equal(Tone.Warning, Assert.Single(model.Issues).Tone);
            Assert.All(model.CreateFileList().Rows, r => Assert.False(r.Installed));
            ImportDecision? decision = null;
            model.CloseRequested += d => decision = d;
            model.ImportCommand.Execute(null);
            Assert.NotNull(decision);
        }
    }

    [Fact]
    public void Somebody_who_unticked_everything_still_has_to_tick_something()
    {
        var model = new ImportViewModel(Samples.Collection());
        foreach (var group in model.Groups.OfType<MultiChoiceGroupViewModel>()) group.SelectNoneCommand.Execute(null);
        Assert.Equal((0, false), (model.InstallCount, model.CanImport));
    }

    [Fact]
    public void An_option_says_that_its_dll_is_missing()
    {
        var analysis = Samples.BesideRefused();
        var first = analysis.Variants.First(v => v.Mode == SelectionMode.AnyNumber).Options[0];
        var model = new ImportViewModel(analysis);
        var options = model.Groups.SelectMany(g => g.Options).ToList();
        Assert.Contains("version.dll", options.Single(o => o.Id == first.Id).Remark);
        Assert.All(options.Where(o => o.Id != first.Id), o => Assert.False(o.HasRemark));
    }

    [Fact]
    public void A_dll_without_a_place_is_said_and_asked_about_later()
    {
        const string win64 = GameFolders.Binaries + "/";
        var version = new PlannedFile("Loader/version.dll", 5, FileKind.Injector, null) { Refused = new(RefusalReason.PlaceUnknown, false), AskedPlace = InstallTarget.Create(TargetRoot.Game, win64 + "version.dll") };
        var model = new ImportViewModel(Samples.Analysis("Needs Dll", null, "x.zip", [Samples.Pak("a_P.pak", 1), version]));
        // No tick for trust: that comes with the question.
        Assert.True(model.CanImport && !model.AsksForTrust);
        var rows = model.CreateFileList().Rows;
        Assert.True(rows.Single(r => r.Source.EndsWith("a_P.pak", StringComparison.Ordinal)).Installed);
        Assert.Contains("问你放哪里", rows.Single(r => r.Source.EndsWith("version.dll", StringComparison.Ordinal)).Outcome);
        // Also with nothing else in it.
        var alone = new ImportViewModel(Samples.Analysis("Only Dll", null, "x.zip", [version]));
        Assert.True(alone.CanImport && alone.IsNormal);
        Assert.Contains("启用时会问", alone.Summary);
    }

    /// <summary>Nothing is on, and it can be imported all the same; ticking one says what will be installed.</summary>
    [Fact]
    public void An_archive_with_nothing_but_copies_of_the_original()
    {
        var analysis = Samples.Analysis("Old", null, "Old.zip", [Samples.Pak("Backup/old_P.pak", 1) with { LooksOriginal = true }]);
        analysis = analysis with
        {
            Variants = [new VariantGroup("g1", "看起来是原版备份的文件", SelectionMode.AnyNumber, [new VariantOption("g1.o1", "Backup/old_P.pak", ["Backup/old_P.pak"], false)])],
            Issues = [new AnalysisIssue(IssueSeverity.Warning, IssueCode.NothingInstallable, "里面只有游戏原版文件的副本或备份", [])],
        };
        var model = new ImportViewModel(analysis);
        Assert.True(model is { IsNormal: true, CanImport: true, InstallCount: 0 });
        var group = Assert.IsType<MultiChoiceGroupViewModel>(Assert.Single(model.Groups));
        Assert.Contains("一般不用装", group.Options[0].Remark);
        group.Toggle(group.Options[0]);
        Assert.Equal((1, true), (model.InstallCount, model.CanImport));
        Assert.Contains("1 个 pak", model.Summary);
    }

    [Fact]
    public void One_way_has_to_be_picked_before_the_question_can_be_confirmed()
    {
        var model = new RonMods.Dialogs.Common.ConfirmViewModel("t", "m", "启用", false) { Option = "信任" }.With([("place", ""), ("leave", "")]);
        var closed = new List<bool>();
        model.CloseRequested += closed.Add;
        model.PressEnter();
        Assert.False(model.ConfirmCommand.CanExecute(null));
        Assert.Empty(closed);
        model.Choices[1].IsPicked = true;
        model.PressEnter();
        Assert.Equal([true], closed);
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

    [Fact]
    public void A_mod_with_a_dll_asks_for_the_tick_and_can_be_imported_without()
    {
        var model = new ImportViewModel(Samples.WithDll());
        Assert.True(model is { IsNormal: true, AsksForTrust: true, Trust: false, CanImport: true });
        Assert.Null(model.BlockReason);
        Assert.Contains("不勾也能导入，先不启用，启用时再问", model.TrustText);
        Assert.Contains("dll 和配套文件", model.Summary);
        Assert.False(model.BuildDecision().Choices.TrustGameDll);
        model.Trust = true;
        Assert.True(model.CanImport);
        Assert.True(model.BuildDecision().Choices is { TrustGameDll: true, TrustReShade: false, TrustBankLoader: false });
        Assert.False(new ImportViewModel(Samples.Simple()).AsksForTrust);
    }

    [Fact]
    public void A_dll_that_is_not_picked_needs_no_tick()
    {
        var model = new ImportViewModel(Samples.WithDll(optional: true));
        Assert.True(model is { AsksForTrust: false, CanImport: true });
        var group = (MultiChoiceGroupViewModel)model.Groups[0];
        group.Toggle(group.Options[0]);
        Assert.True(model is { AsksForTrust: true, CanImport: true });
        group.Toggle(group.Options[0]);
        Assert.True(model.CanImport);
    }
}
