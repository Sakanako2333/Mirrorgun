using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using RonMods.Contracts;
using RonMods.Dialogs.Apply;
using RonMods.Dialogs.Import;
using RonMods.Dialogs.Settings;
using RonMods.Dialogs.Shell;
using RonMods.Ui;
using GroupRow = RonMods.Dialogs.Apply.GroupRow;

namespace RonMods.Dialogs.Tests;

/// <summary>Real windows on the headless platform, opened through the public interface and used with the keyboard.</summary>
public sealed class WindowTests : IClassFixture<WindowTests.UiThread>
{
    public sealed class UiThread : IAsyncDisposable
    {
        public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(TestApp));

        // The last test may finish on the UI thread itself; disposing there would wait for its own thread.
        public ValueTask DisposeAsync() => new(Task.Run(Session.Dispose));
    }

    private sealed class Session(PackageAnalysis analysis, ModPackage? existing = null) : IImportSession
    {
        public IReadOnlyList<string> SourcePaths => [];
        public PackageAnalysis Analysis => analysis;
        public ModPackage? ExistingMod { get; set; } = existing;
        public ExistingRelation Relation { get; init; }
        public IReadOnlyList<ModPackage> Others { get; init; } = [];
        public IReadOnlyList<ModPackage> Library { get; init; } = [];
        public IReadOnlyList<ModPackage> UpdateCandidates => [.. new[] { ExistingMod }.OfType<ModPackage>(), .. Others];
        public IReadOnlyList<VariantGroup> PatchVariants { get; init; } = [];
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private readonly UiThread _ui;
    private readonly Dialogs _dialogs = new();

    public WindowTests(UiThread ui) => _ui = ui;

    /// <summary>Opens a dialog, runs the steps, and returns its result. Fails when the dialog is still open afterwards.</summary>
    private Task<T> Use<T>(Func<Window, Task<T>> open, Func<DialogWindow, Task> steps) => _ui.Session.Dispatch(async () =>
    {
        var owner = new Window { Width = 1000, Height = 640 };
        owner.Show();
        var result = open(owner);
        await Gallery.Settle();
        var dialog = (DialogWindow)owner.OwnedWindows.Single();
        try
        {
            await steps(dialog);
            await Gallery.Settle();
            Assert.True(result.IsCompleted, "the dialog is still open");
            return await result;
        }
        finally
        {
            if (!result.IsCompleted) dialog.Close();
            owner.Close();
        }
    }, TestContext.Current.CancellationToken);

    /// <summary>Only a pick from the open list counts. Otherwise scrolling on updates another mod than the one the player read about.</summary>
    [Theory, InlineData("wheel"), InlineData("wheel after a look"), InlineData("keys"), InlineData("letters")]
    public async Task Import_nothing_but_a_pick_changes_the_mod_to_update(string how)
    {
        var (mod, first, second) = (Samples.Mod("Night Kit", "1"), Samples.Mod("125 Slots", "1"), Samples.Mod("Zebra", "1"));
        var decision = await Use(owner => _dialogs.ShowImportAsync(owner, new Session(Samples.Simple(), mod) { Library = [first, mod, second] }), async window =>
        {
            var box = Named<ComboBox>(window, "UpdateTargetBox");
            Guid Chosen() => ((UpdateTarget)box.SelectedItem!).Mod.Id;
            Point At() => box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), window)!.Value;
            async Task Wheel(int by) { window.MouseWheel(At(), new Vector(0, by)); await Gallery.Settle(); }
            if (how == "wheel after a look")
            {
                await Click(window, box);
                Assert.True(box.IsDropDownOpen);
                box.IsDropDownOpen = false;
                await Gallery.Settle();
            }
            else box.Focus(NavigationMethod.Tab);
            await Gallery.Settle();
            Assert.True(box.IsKeyboardFocusWithin);
            if (how.StartsWith("wheel", StringComparison.Ordinal)) { await Wheel(-1); await Wheel(-1); await Wheel(1); }
            if (how == "letters") { window.KeyTextInput("z"); await Gallery.Settle(); }
            if (how == "keys")
            {
                foreach (var key in new[] { PhysicalKey.End, PhysicalKey.PageDown, PhysicalKey.Home }) await Press(window, key);
                Assert.Equal((mod.Id, false), (Chosen(), box.IsDropDownOpen));
                // The arrow shows the list, and in there it chooses.
                await Press(window, PhysicalKey.ArrowDown);
                Assert.Equal((mod.Id, true), (Chosen(), box.IsDropDownOpen));
                box.IsDropDownOpen = false;
                await Gallery.Settle();
            }
            Assert.Equal(mod.Id, Chosen());
            Named<Button>(window, "ImportButton").Command!.Execute(null);
        });
        Assert.Equal(mod.Id, decision!.ReplaceModId);
    }

    private static async Task Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        // The key press may have closed the window.
        if (window.IsVisible) window.KeyReleaseQwerty(key, RawInputModifiers.None);
        await Gallery.Settle();
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Theory, InlineData("UpdateRadio", true), InlineData("AddRadio", false)]
    public async Task Import_of_a_mod_that_is_there_starts_as_an_update(string pick, bool updates)
    {
        var existing = Samples.Mod("Gunfighter Sounds", "2.0");
        var decision = await Use(owner => _dialogs.ShowImportAsync(owner, new Session(Samples.Simple(), existing)), async window =>
        {
            RadioButton[] answers = [Named<RadioButton>(window, "UpdateRadio"), Named<RadioButton>(window, "PatchRadio"), Named<RadioButton>(window, "AddRadio")];
            var import = Named<Button>(window, "ImportButton");
            Assert.Equal([true, false, false], answers.Select(a => a.IsChecked == true));
            Assert.True(import.IsEffectivelyEnabled);

            Named<RadioButton>(window, pick).IsChecked = true;
            await Gallery.Settle();
            Assert.True(import.IsEffectivelyEnabled);
            await Press(window, PhysicalKey.Enter);
        });
        Assert.Equal(updates ? existing.Id : null, decision!.ReplaceModId);
    }

    [Theory]
    [InlineData(ExistingRelation.SameMod, "UpdateRadio", "PatchRadio", "AddRadio")]
    [InlineData(ExistingRelation.PatchedByThis, "PatchRadio", "AddRadio", "UpdateRadio")]
    [InlineData(ExistingRelation.OtherFileOfPage, "AddRadio", "PatchRadio", "UpdateRadio")]
    public async Task Import_the_likeliest_answer_is_at_the_top(ExistingRelation relation, params string[] order)
    {
        await Use(owner => _dialogs.ShowImportAsync(owner, new Session(Samples.Simple(), Samples.Mod("Gunfighter Sounds", "2.0")) { Relation = relation }), async window =>
        {
            Assert.Equal(order, order.OrderBy(n => Named<RadioButton>(window, n).TranslatePoint(default, window)!.Value.Y));
            Assert.Equal([0, 1, 2], order.Select(n => Named<RadioButton>(window, n).TabIndex));
            await Press(window, PhysicalKey.Escape);
        });
    }

    /// <summary>With the controls on screen: the mod to update, and the ticks of the mods a patch is for.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Import_the_mod_it_is_about_can_be_changed(bool update)
    {
        var (one, two) = (Samples.Mod("Screens HD", "1.4"), Samples.Mod("Screens 4K", "1.3"));
        var decision = await Use(owner => _dialogs.ShowImportAsync(owner, new Session(Samples.Simple(), one) { Others = [two] }), async window =>
        {
            var box = Named<ComboBox>(window, "UpdateTargetBox");
            Assert.Equal((2, one.Id), (box.ItemCount, ((UpdateTarget)box.SelectedItem!).Mod.Id));
            box.SelectedIndex = 1;
            await Gallery.Settle();
            Assert.Contains("Screens 4K", window.GetVisualDescendants().OfType<TextBlock>().First(t => t.FindAncestorOfType<RadioButton>()?.Name == "UpdateRadio").Text);
            Named<RadioButton>(window, update ? "UpdateRadio" : "PatchRadio").IsChecked = true;
            await Gallery.Settle();
            if (!update)
                foreach (var tick in Named<ItemsControl>(window, "PatchTargetList").GetVisualDescendants().OfType<CheckBox>().ToList()) tick.IsChecked = !tick.IsChecked;
            Named<RadioButton>(window, update ? "UpdateRadio" : "PatchRadio").IsChecked = true;
            await Gallery.Settle();
            await Press(window, PhysicalKey.Enter);
        });
        Assert.Equal(update ? two.Id : null, decision!.ReplaceModId);
        if (!update) Assert.Equal((two.Id, 0, true), (decision.Choices.PatchOf!.Value, decision.Choices.AlsoPatchOf.Count, decision.Choices.PatchOfOnly));
    }

    [Fact]
    public async Task Import_any_mods_of_the_library_can_be_ticked_for_a_patch()
    {
        var mod = Samples.Mod("Bravo");
        var decision = await Use(owner => _dialogs.ShowImportAsync(owner, new Session(Samples.Simple()) { Library = [Samples.Mod("Alpha"), mod] }), async window =>
        {
            Named<Button>(window, "MoreButton").Command!.Execute(null);
            await Gallery.Settle();
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<CheckBox>(), c => c.IsEffectivelyVisible);
            Named<RadioButton>(window, "PatchRadio").IsChecked = true;
            await Gallery.Settle();
            Assert.Equal(2, Named<ItemsControl>(window, "PatchTargetList").GetVisualDescendants().OfType<CheckBox>().Count());
            Named<TextBox>(window, "PatchSearchBox").Text = "bravo";
            await Gallery.Settle();
            Assert.Single(Named<ItemsControl>(window, "PatchTargetList").GetVisualDescendants().OfType<CheckBox>()).IsChecked = true;
            await Gallery.Settle();
            await Press(window, PhysicalKey.Enter);
        });
        Assert.Equal((true, mod.Id), (decision!.Choices.AsPatch, decision.Choices.PatchOf));
    }

    /// <summary>The list on screen is exchanged with the answer. A list that goes away must not take the pick along.</summary>
    [Fact]
    public async Task Import_the_languages_change_with_the_answer_and_keep_the_pick()
    {
        var (analysis, asPatch) = ImportViewModelTests.Languages();
        var decision = await Use(owner => _dialogs.ShowImportAsync(owner, new Session(analysis, Samples.Mod("Voices", "0.9")) { PatchVariants = asPatch }), async window =>
        {
            ListBox List() => window.GetVisualDescendants().OfType<ListBox>().First(l => l is not ChoiceListBox);
            string? Shown() => (List().SelectedItem as VariantOptionViewModel)?.Id;
            async Task Answer(string radio) { Named<RadioButton>(window, radio).IsChecked = true; await Gallery.Settle(); }

            Assert.Equal((3, "zh"), (List().ItemCount, Shown()));
            await Answer("PatchRadio");
            Assert.Equal((4, "lang.auto"), (List().ItemCount, Shown()));
            await Answer("UpdateRadio");
            Assert.Equal((3, "zh"), (List().ItemCount, Shown()));
            List().SelectedIndex = 1;
            foreach (var radio in new[] { "PatchRadio", "AddRadio", "UpdateRadio", "PatchRadio" })
            {
                await Answer(radio);
                Assert.Equal("ja", Shown());
            }
            List().SelectedIndex = 0;
            await Answer("AddRadio");
            Assert.Equal("ja", Shown());
            await Answer("PatchRadio");
            Assert.Equal("lang.auto", Shown());
            Assert.True(Named<Button>(window, "ImportButton").IsEffectivelyEnabled);
            await Press(window, PhysicalKey.Enter);
        });
        Assert.Equal(["lang.auto"], decision!.Choices.SelectedOptions["lang"]);
        Assert.True(decision.Choices.AsPatch);
    }

    [Fact]
    public async Task Import_enter_imports_and_escape_cancels()
    {
        var open = (Window owner) => _dialogs.ShowImportAsync(owner, new Session(Samples.Simple()));

        Assert.Equal("Gunfighter Sounds", (await Use(open, w => Press(w, PhysicalKey.Enter)))!.Choices.Name);
        Assert.Null(await Use(open, w => Press(w, PhysicalKey.Escape)));
    }

    [Theory, InlineData("UpdateRadio"), InlineData("AddRadio"), InlineData("PatchRadio")]
    public async Task Import_a_match_found_late_waits_for_an_answer(string answer)
    {
        var exact = Samples.Mod("Optional file");
        var session = new Session(Samples.Simple(), Samples.Mod("Main file"));
        var decision = await Use(owner => _dialogs.ShowImportAsync(owner, session), async w =>
        {
            Named<RadioButton>(w, "UpdateRadio").IsChecked = true;
            await Gallery.Settle();
            session.ExistingMod = exact;
            await Press(w, PhysicalKey.Enter);
            await Press(w, PhysicalKey.Enter);
            Assert.True(w.IsVisible);
            Assert.False(Named<RadioButton>(w, "UpdateRadio").IsChecked);
            Assert.False(Named<RadioButton>(w, "AddRadio").IsChecked);
            Assert.False(Named<RadioButton>(w, "PatchRadio").IsChecked);
            Named<RadioButton>(w, answer).Focus();
            await Press(w, PhysicalKey.Space);
            Assert.True(Named<RadioButton>(w, answer).IsChecked);
            await Press(w, PhysicalKey.Enter);
        });
        Assert.Equal(answer == "UpdateRadio" ? exact.Id : null, decision!.ReplaceModId);
    }

    [Fact]
    public async Task Settings_close_when_the_last_change_is_saved()
    {
        var saving = new TaskCompletionSource();
        var manager = new FakeManager { Saving = saving.Task };
        await Use(async owner => { await _dialogs.ShowSettingsAsync(owner, manager); return true; }, async w =>
        {
            var model = (RonMods.Dialogs.Settings.SettingsViewModel)w.DataContext!;
            model.AutoUpdate = !model.AutoUpdate;
            await Press(w, PhysicalKey.Escape);
            Assert.True(w.IsVisible);
            saving.SetResult();
            await Gallery.Settle();
            Assert.False(w.IsVisible);
        });
    }

    [Fact]
    public async Task Settings_stay_open_when_the_last_change_could_not_be_saved()
    {
        var saving = new TaskCompletionSource();
        var manager = new FakeManager { Saving = saving.Task };
        await Use(async owner => { await _dialogs.ShowSettingsAsync(owner, manager); return true; }, async w =>
        {
            var model = (RonMods.Dialogs.Settings.SettingsViewModel)w.DataContext!;
            model.AutoUpdate = !model.AutoUpdate;
            await Press(w, PhysicalKey.Escape);
            saving.SetException(new ManagerException("settings.json 被别的程序占用。"));
            await Gallery.Settle();
            Assert.True(w.IsVisible);
            Assert.Contains("被别的程序占用", model.UpdateMessage.Text);
            await Press(w, PhysicalKey.Escape);
            Assert.False(w.IsVisible);
        });
    }

    [Fact]
    public async Task Settings_do_not_wait_for_a_download()
    {
        var download = new TaskCompletionSource();
        var manager = new FakeManager { Downloading = download.Task };
        await Use(async owner => { await _dialogs.ShowSettingsAsync(owner, manager); return true; }, async w =>
        {
            var model = (RonMods.Dialogs.Settings.SettingsViewModel)w.DataContext!;
            model.DownloadUe4ssCommand.Execute(null);
            Assert.True(model.IsBusy);
            await Press(w, PhysicalKey.Escape);
            Assert.False(w.IsVisible);
        });
        download.SetResult();
    }

    [Fact]
    public async Task Import_typing_changes_the_name()
    {
        var decision = await Use(owner => _dialogs.ShowImportAsync(owner, new Session(Samples.Simple())), async w =>
        {
            w.KeyTextInput(" X");
            await Press(w, PhysicalKey.Enter);
        });
        Assert.Equal("Gunfighter Sounds X", decision!.Choices.Name);
    }

    [Fact]
    public async Task Import_enter_does_nothing_until_a_version_is_chosen_with_the_keyboard()
    {
        var decision = await Use(owner => _dialogs.ShowImportAsync(owner, new Session(Samples.TwoVersions())), async w =>
        {
            await Press(w, PhysicalKey.Enter);
            Assert.True(w.IsVisible);
            await Press(w, PhysicalKey.Tab);
            await Press(w, PhysicalKey.ArrowDown);
            if (((ImportViewModel)w.DataContext!).Groups[0].SelectedIds.FirstOrDefault() != "without") await Press(w, PhysicalKey.ArrowDown);
            await Press(w, PhysicalKey.Enter);
        });
        Assert.Equal(["without"], decision!.Choices.SelectedOptions["version"]);
    }

    [Fact]
    public async Task Import_space_toggles_a_part_of_a_collection()
    {
        var decision = await Use(owner => _dialogs.ShowImportAsync(owner, new Session(Samples.Collection())), async w =>
        {
            w.GetVisualDescendants().OfType<ChoiceListBox>().Single().ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
            await Press(w, PhysicalKey.Space);
            await Press(w, PhysicalKey.Enter);
        });
        Assert.Equal(37, decision!.Choices.SelectedOptions["skins"].Count);
        Assert.DoesNotContain("gun0", decision.Choices.SelectedOptions["skins"]);
    }

    [Fact]
    public async Task Clicking_a_row_toggles_it_once()
    {
        var decision = await Use(owner => _dialogs.ShowImportAsync(owner, new Session(Samples.Collection())), async w =>
        {
            await Click(w, w.GetVisualDescendants().OfType<ChoiceListBox>().Single().ContainerFromIndex(2)!);
            await Press(w, PhysicalKey.Enter);
        });
        Assert.DoesNotContain("gun2", decision!.Choices.SelectedOptions["skins"]);

        await Use(owner => _dialogs.ShowApplyPreviewAsync(owner, Samples.Preview()), async w =>
        {
            var model = (ApplyPreviewViewModel)w.DataContext!;
            var list = w.GetVisualDescendants().OfType<PreviewListBox>().Single();
            var group = model.Rows.OfType<GroupRow>().First();
            await Click(w, list.ContainerFromItem(group)!);
            Assert.False(group.IsExpanded);
            var notice = model.Rows.OfType<NoticeRow>().Single().Notice;
            await Click(w, list.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("link")));
            Assert.True(notice.IsExpanded);
            await Press(w, PhysicalKey.Escape);
        });
    }

    private static async Task Click(Window window, Control target)
    {
        var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        await Gallery.Settle();
    }

    [Fact]
    public async Task Import_nothing_installable_closes_with_enter_as_cancelled() =>
        Assert.Null(await Use(owner => _dialogs.ShowImportAsync(owner, new Session(Samples.OnlyUe4ss() with { Issues = [Samples.Issue(IssueSeverity.Blocking, IssueCode.NothingInstallable, "里面的 UE4SS 不完整。")] })), async w =>
        {
            Assert.False(Named<Button>(w, "ImportButton").IsEffectivelyVisible);
            await Press(w, PhysicalKey.Enter);
        }));

    [Fact]
    public async Task Import_with_3000_files_stays_virtualised()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Use(owner => _dialogs.ShowImportAsync(owner, new Session(Samples.Stress())), async w =>
        {
            Assert.InRange(w.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 40);
            Assert.Empty(Gallery.Check(w, new Size(1000, 640)));
            Named<Button>(w, "FilesButton").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Gallery.Settle();
            var files = w.OwnedWindows.Single();
            Assert.InRange(files.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 40);
            await Press(files, PhysicalKey.Escape);
            await Press(w, PhysicalKey.Escape);
        });
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    [Fact]
    public async Task Apply_preview_enter_applies_and_escape_does_not()
    {
        var open = (Window owner) => _dialogs.ShowApplyPreviewAsync(owner, Samples.Preview());
        Assert.True(await Use(open, w => Press(w, PhysicalKey.Enter)));
        Assert.False(await Use(open, w => Press(w, PhysicalKey.Escape)));
        Assert.False(await Use(owner => _dialogs.ShowApplyPreviewAsync(owner, new DeploymentPreview([], [])), w => Press(w, PhysicalKey.Enter)));
    }

    [Fact]
    public async Task Apply_preview_opens_3000_files_with_the_keyboard_and_stays_virtualised() =>
        Assert.True(await Use(owner => _dialogs.ShowApplyPreviewAsync(owner, Samples.BigPreview()), async w =>
        {
            var model = (ApplyPreviewViewModel)w.DataContext!;
            var list = w.GetVisualDescendants().OfType<PreviewListBox>().Single();
            var index = model.Rows.IndexOf(model.Rows.OfType<GroupRow>().Last());
            list.ScrollIntoView(index);
            await Gallery.Settle();
            list.ContainerFromIndex(index)!.Focus(NavigationMethod.Tab);
            await Press(w, PhysicalKey.Space);
            Assert.True(model.Rows.Count > 3000);
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 60);
            await Press(w, PhysicalKey.Enter);
        }));

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Confirm_enter_takes_the_safe_button(bool destructive, bool expected)
    {
        var open = (Window owner) => _dialogs.ConfirmAsync(owner, "标题", "内容", "删除", destructive);
        Assert.Equal(expected, await Use(open, w => Press(w, PhysicalKey.Enter)));
        Assert.False(await Use(open, w => Press(w, PhysicalKey.Escape)));
    }

    [Fact]
    public async Task The_box_of_a_question_starts_empty_and_a_cancelled_question_has_no_answer()
    {
        var open = (Window owner) => _dialogs.ConfirmWithOptionAsync(owner, "移除 Mod", "内容", "移除", true, "同时删除改过的设置", "说明");
        async Task Confirm(DialogWindow w) { Named<Button>(w, "ConfirmButton").Command!.Execute(null); await Gallery.Settle(); }
        Assert.False(await Use(open, Confirm));
        Assert.True(await Use(open, async w =>
        {
            var box = Named<CheckBox>(w, "OptionBox");
            Assert.True(box.IsEffectivelyVisible);
            Assert.False(box.IsChecked);
            box.Focus(NavigationMethod.Tab);
            await Press(w, PhysicalKey.Space);
            await Confirm(w);
        }));
        Assert.Null(await Use(open, async w => { Named<CheckBox>(w, "OptionBox").IsChecked = true; await Press(w, PhysicalKey.Escape); }));
        // Enter is the safe button here, box or not.
        Assert.Null(await Use(open, async w => { Named<CheckBox>(w, "OptionBox").IsChecked = true; await Press(w, PhysicalKey.Enter); }));
        Assert.False(await Use<bool>(owner => _dialogs.ConfirmAsync(owner, "标题", "内容", "删除", true), async w =>
        {
            Assert.False(Named<Control>(w, "OptionSection").IsVisible);
            await Press(w, PhysicalKey.Escape);
        }));
    }

    [Fact]
    public async Task Prompt_replaces_the_selected_text_and_keeps_an_invalid_one_open()
    {
        var open = (Window owner) => _dialogs.PromptAsync(owner, "重命名", "名称", "旧", "重命名", Samples.ProfileNameRule);
        Assert.Equal("新", await Use(open, async w =>
        {
            w.KeyTextInput("默认");
            await Press(w, PhysicalKey.Enter);
            Assert.True(w.IsVisible);
            Named<TextBox>(w, "Input").SelectAll();
            w.KeyTextInput("新");
            await Press(w, PhysicalKey.Enter);
        }));
        Assert.Null(await Use(open, w => Press(w, PhysicalKey.Escape)));
    }

    [Fact]
    public async Task Information_dialogs_close_with_enter_and_escape()
    {
        foreach (var key in new[] { PhysicalKey.Enter, PhysicalKey.Escape })
        {
            await Use(async owner => { await _dialogs.ShowErrorAsync(owner, "标题", "内容"); return true; }, w => Press(w, key));
            await Use(async owner => { await _dialogs.ShowEnvironmentAsync(owner, Samples.Environment()); return true; }, w => Press(w, key));
        }
        await Use(async owner => { await _dialogs.ShowSettingsAsync(owner, new FakeManager()); return true; }, w => Press(w, PhysicalKey.Escape));
    }

    [Fact]
    public async Task Health_checks_by_itself_and_stops_when_the_window_goes()
    {
        var manager = SamplesHealth.Manager(SamplesHealth.Bad());
        var open = (Window owner) => Dialogs.ShowHealthAsync(owner, manager);
        foreach (var key in new[] { PhysicalKey.Enter, PhysicalKey.Escape })
            Assert.Null(await Use(open, async w => { Assert.True(Named<Button>(w, "CopyButton").IsEffectivelyVisible); await Press(w, key); }));
        Assert.Equal(SamplesHealth.Script.Id, await Use(open, async w =>
        {
            ((RonMods.Dialogs.Health.HealthViewModel)w.DataContext!).Suspects[0].SelectModCommand.Execute(null);
            await Gallery.Settle();
        }));

        var token = CancellationToken.None;
        manager.Health = async ct => { token = ct; await Task.Delay(Timeout.Infinite, ct); return SamplesHealth.Good(); };
        Assert.Null(await Use(open, async w =>
        {
            Assert.True(Named<Button>(w, "StopButton").IsEffectivelyVisible);
            Assert.False(Named<Button>(w, "CloseButton").IsEffectivelyVisible);
            await Press(w, PhysicalKey.Escape);
        }));
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public async Task Pack_import_returns_the_trimmed_name_and_the_choice()
    {
        var open = (Window owner) => _dialogs.ShowPackImportAsync(owner, Samples.Pack(), "默认", true, Samples.ProfileNameRule);
        var decision = await Use(open, async w =>
        {
            await Press(w, PhysicalKey.Enter);
            Assert.True(w.IsVisible);
            w.KeyTextInput("联机 ");
            Named<CheckBox>(w, "EnableBox").IsChecked = false;
            await Press(w, PhysicalKey.Enter);
        });
        Assert.Equal(new PackDecision("默认联机", false), decision);
        Assert.Null(await Use(open, w => Press(w, PhysicalKey.Escape)));
    }

    [Fact]
    public async Task Pack_import_with_200_mods_keeps_its_buttons_and_stays_virtualised() =>
        await Use(owner => _dialogs.ShowPackImportAsync(owner, Samples.BigPack(), "全部武器", true, Samples.ProfileNameRule), async w =>
        {
            Assert.InRange(w.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 30);
            Assert.Empty(Gallery.Check(w, new Size(1000, 640)));
            await Press(w, PhysicalKey.Escape);
        });

    [Fact]
    public async Task Nexus_mod_opens_the_page_with_enter_and_links_a_chosen_mod()
    {
        var mods = new[] { Samples.Mod("Other"), Samples.Mod("bomb-vest suspects") };
        var open = (Window owner) => _dialogs.ShowNexusModAsync(owner, Samples.Lookup(), mods);
        Assert.Equal(new NexusDecision(NexusAction.OpenPage, null), await Use(open, w => Press(w, PhysicalKey.Enter)));
        Assert.Equal(new NexusDecision(NexusAction.Link, mods[1].Id), await Use(open, w => Click(w, Named<Button>(w, "LinkButton"))));
        Assert.Null(await Use(open, w => Press(w, PhysicalKey.Escape)));
    }

    [Fact]
    public async Task Hidden_nexus_page_can_only_be_closed() =>
        Assert.Null(await Use(owner => _dialogs.ShowNexusModAsync(owner, Samples.Lookup(available: false), [Samples.Mod("Other")]), async w =>
        {
            Assert.False(Named<Button>(w, "OpenButton").IsEffectivelyVisible);
            Assert.False(Named<Button>(w, "LinkButton").IsEffectivelyVisible);
            await Press(w, PhysicalKey.Enter);
        }));

    [Fact]
    public async Task Text_from_nexus_is_shown_as_it_is_written()
    {
        const string text = "<b>[url=https://example.com]click[/url]</b> {Binding Name}";
        await Use(owner => _dialogs.ShowNexusModAsync(owner, Samples.Lookup(summary: text), []), async w =>
        {
            Assert.Equal(text, Named<TextBlock>(w, "SummaryText").Text);
            await Press(w, PhysicalKey.Escape);
        });
    }

    [Theory(DisplayName = "坏了的话：小屏上能点永久删除，却要往下翻才看得到复制和风险")]
    [InlineData(4, true)]
    [InlineData(900, true)]
    [InlineData(4, false)]
    public async Task What_saves_the_files_is_in_sight_together_with_what_deletes_them(int entries, bool succeeds)
    {
        var plan = Samples.ResetPlan();
        if (entries > 4) plan = plan with { Entries = [.. Enumerable.Range(1, entries).Select(i => new ExtraEntry($"ReadyOrNot/Content/VO_MOD/line_{i:0000}.ogg", 1, 4000))] };
        var manager = new FakeManager { Plan = plan, Copy = (files, _) => succeeds ? Task.FromResult(new CopiedFiles("/tmp/copy", files.Count, [])) : throw new ManagerException("空间不够。") };
        await Use(async owner => { await _dialogs.ShowFullResetAsync(owner, manager); return true; }, async w =>
        {
            w.LimitTo(new Size(667, 427));
            await Gallery.Settle();
            Assert.True(w.ClientSize.Height < 400);
            var body = Named<ScrollViewer>(w, "Body");
            Assert.True(body.Extent.Height > body.Viewport.Height);
            bool InSight(Control c) => c.IsEffectivelyVisible && c.TranslatePoint(default, body) is { Y: >= 0 } p && p.Y + c.Bounds.Height <= body.Viewport.Height;
            Assert.True(InSight(Named<Control>(w, "AlarmTitle")) && InSight(Named<Control>(w, "AlarmNote")) && InSight(Named<Button>(w, "CopyButton")));

            // From "cancel", which has the focus, the keyboard gets there as well.
            Assert.True(Named<Button>(w, "CloseButton").IsFocused);
            for (var i = 0; i < 12 && !Named<Button>(w, "CopyButton").IsFocused; i++) await Press(w, PhysicalKey.Tab);
            Assert.True(Named<Button>(w, "CopyButton").IsFocused);

            await Click(w, Named<Button>(w, "CopyButton"));
            Assert.Equal(succeeds, Named<Button>(w, "OpenCopyButton").IsEffectivelyVisible);
            Assert.True(Named<Button>(w, "CopyButton") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true });
            Assert.Contains(succeeds ? "已经复制" : "没有复制成功", ((RonMods.Dialogs.Reset.FullResetViewModel)w.DataContext!).CopyText);
            Assert.Equal(["plan"], manager.Calls);
            await Press(w, PhysicalKey.Escape);
        });
    }

    [Fact]
    public async Task Full_reset_never_starts_by_enter_and_stays_open_while_it_works()
    {
        var gate = new TaskCompletionSource<FullResetResult>();
        var manager = new FakeManager { Plan = Samples.ResetPlan(), Reset = (_, _, _) => gate.Task };
        var open = async (Window owner) => { await _dialogs.ShowFullResetAsync(owner, manager); return true; };
        await Use(open, w => Press(w, PhysicalKey.Enter));
        Assert.Equal(["plan"], manager.Calls);

        await Use(open, async w =>
        {
            await Click(w, Named<Button>(w, "ResetButton"));
            Assert.Equal("reset " + string.Join('|', Samples.ResetPlan().ExtraFiles), manager.Calls[^1]);
            await Press(w, PhysicalKey.Escape);
            w.Close();
            Assert.True(w.IsVisible);
            gate.SetResult(new FullResetResult(0, true, []));
            await Gallery.Settle();
            Assert.Contains("Steam 开始验证", Named<TextBlock>(w, "ResultTitle").Text);
            await Press(w, PhysicalKey.Escape);
        });
    }

    [Fact]
    public async Task Settings_open_the_full_reset_and_put_files_back_with_the_mouse()
    {
        var manager = new FakeManager { Plan = Samples.ResetPlan() };
        manager.State = manager.State! with { SetAside = Samples.SetAside() };
        await Use(async owner => { await _dialogs.ShowSettingsAsync(owner, manager); return true; }, async w =>
        {
            var reset = Named<Button>(w, "FullResetButton");
            reset.BringIntoView();
            await Gallery.Settle();
            await Click(w, reset);
            await Press(w.OwnedWindows.Cast<Window>().Single(), PhysicalKey.Escape);

            var back = w.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "放回游戏");
            back.BringIntoView();
            await Gallery.Settle();
            await Click(w, back);
            Assert.Equal("putback b", manager.Calls[^1]);
            await Press(w, PhysicalKey.Escape);
        });
    }

    [Fact]
    public async Task Enter_does_not_delete_old_files()
    {
        var manager = new FakeManager();
        manager.State = manager.State! with { SetAside = Samples.SetAside() };
        await Use(async owner => { await _dialogs.ShowSettingsAsync(owner, manager); return true; }, async w =>
        {
            var delete = w.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "删除…");
            delete.BringIntoView();
            await Gallery.Settle();
            await Click(w, delete);
            await Press(w.OwnedWindows.Single(), PhysicalKey.Enter);
            Assert.Empty(w.OwnedWindows);
            Assert.Empty(manager.Calls);

            await Click(w, delete);
            await Click(w.OwnedWindows.Single(), Named<Button>(w.OwnedWindows.Single(), "ConfirmButton"));
            await Gallery.Settle();
            Assert.Equal(["delete set aside b"], manager.Calls);
            await Press(w, PhysicalKey.Escape);
        });
    }

    [Fact]
    public async Task Settings_cannot_be_closed_while_restoring()
    {
        var gate = new TaskCompletionSource();
        var manager = new FakeManager { Restore = (_, _) => gate.Task };
        await Use(async owner => { await _dialogs.ShowSettingsAsync(owner, manager); return true; }, async w =>
        {
            var model = (SettingsViewModel)w.DataContext!;
            model.RestoreCommand.Execute(null);
            await Gallery.Settle();
            var confirm = w.OwnedWindows.Single();
            Named<Button>(confirm, "ConfirmButton").Command!.Execute(null);
            await Gallery.Settle();
            Assert.Equal(["restore"], manager.Calls);

            await Press(w, PhysicalKey.Escape);
            w.Close();
            Assert.True(w.IsVisible);

            gate.SetResult();
            await Gallery.Settle();
            Assert.Equal(Tone.Success, model.RestoreResult.Tone);
            await Press(w, PhysicalKey.Escape);
        });
    }
}
