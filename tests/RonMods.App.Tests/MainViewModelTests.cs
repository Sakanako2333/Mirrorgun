using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Ui;

namespace RonMods.App.Tests;

/// <summary>
/// No window here, only the view model. The bodies still run on the UI thread, because the selection model and the
/// collections it watches belong to one thread.
/// </summary>
public class MainViewModelTests
{
    private readonly FakeShell _shell = new();

    private async Task<(MainViewModel Model, HookedManager Manager)> StartAsync(DemoOptions? options = null, Func<ManagerState, ManagerState>? adjust = null)
    {
        var manager = new HookedManager(options);
        if (adjust is not null) manager.Adjust = adjust;
        var model = new MainViewModel(manager, _shell, isDirectory: _ => false);
        await model.StartAsync();
        return (model, manager);
    }

    private static ModRowViewModel Row(MainViewModel model, string name) => model.Rows.First(r => r.Name.Contains(name));

    private static void Select(MainViewModel model, params string[] names)
    {
        using (model.Selection.BatchUpdate())
        {
            model.Selection.Clear();
            foreach (var name in names) model.Selection.Select(model.Rows.IndexOf(Row(model, name)));
        }
    }

    private static string[] Names(IEnumerable<ModRowViewModel> rows) => rows.Select(r => r.Name).ToArray();

    // ---- search and filter ----

    [Fact]
    public Task Search_matches_name_notes_and_source_file_and_ignores_case() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        model.SearchText = " hk416d ";
        Assert.Equal(["HK416D 高精度模型"], Names(model.Rows));
        model.SearchText = "三种涂装";
        Assert.Equal(["MK18 CQBR 重制"], Names(model.Rows));
        model.SearchText = "Forest House-1235";
        Assert.Equal(["Forest House 林间别墅"], Names(model.Rows));
    });

    [Fact]
    public Task Filters_show_what_their_counts_promise() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        foreach (var option in model.Filters)
        {
            model.SelectedFilter = option;
            Assert.Equal(option.Count, model.Rows.Count);
        }
        model.Filter = ModFilter.NotApplied;
        Assert.All(model.Rows, r => Assert.True(r.IsPending));
        model.Filter = ModFilter.Conflicts;
        Assert.Contains(model.Rows, r => r.Name.StartsWith("LSPD"));
    });

    [Fact]
    public Task Search_without_result_says_so_and_can_be_reset() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        model.SearchText = "没有这个";
        Assert.True(model.ShowNoMatches);
        Assert.False(model.ShowList);
        Assert.Contains("没有这个", model.NoMatchesText);
        model.ShowAllCommand.Execute(null);
        Assert.True(model.ShowList);
        Assert.Equal(28, model.Rows.Count);
    });

    // ---- selection ----

    [Fact]
    public Task New_state_keeps_row_objects_and_selection() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        Select(model, "HK416D", "Forest House");
        var rows = model.Rows.ToList();
        var resets = 0;
        model.Rows.CollectionChanged += (_, e) => { if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++; };

        await manager.RenameModAsync(Row(model, "Glock").Id, "改过名字");
        await manager.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(rows, model.Rows);
        Assert.Equal(0, resets);
        Assert.Equal(["HK416D 高精度模型", "Forest House 林间别墅"], Names(model.SelectedRows));
        Assert.Contains(model.Rows, r => r.Name == "改过名字");
    });

    [Fact]
    public Task Selection_follows_the_mod_when_somebody_else_changes_the_order() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        Select(model, "HK416D");
        await manager.SetOrderAsync(model.Rows.Select(r => r.Id).Reverse().ToList());
        Assert.Equal(["HK416D 高精度模型"], Names(model.SelectedRows));
        Assert.Equal(26, model.Selection.SelectedIndex);
    });

    [Fact]
    public Task Removed_mod_leaves_the_selection() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        Select(model, "HK416D", "Glock");
        await manager.RemoveModAsync(Row(model, "Glock").Id, TestContext.Current.CancellationToken);
        Assert.Equal(["HK416D 高精度模型"], Names(model.SelectedRows));
        Assert.Equal("HK416D 高精度模型", model.Detail!.Name);
    });

    // ---- enabling ----

    [Fact]
    public Task Space_enables_all_when_one_is_off_then_disables_all() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        Select(model, "MP5SD6", "Benelli");
        await model.ToggleSelectedCommand.ExecuteAsync(null);
        Assert.All(model.SelectedRows, r => Assert.True(r.IsEnabled));
        await model.ToggleSelectedCommand.ExecuteAsync(null);
        Assert.All(model.SelectedRows, r => Assert.False(r.IsEnabled));
        Assert.Equal(RowStatus.WillDisable, Row(model, "MP5SD6").Status);
        Assert.Equal(RowStatus.Off, Row(model, "Benelli").Status);
    });

    [Fact]
    public Task Tick_shows_at_once_and_is_taken_back_when_refused() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var gate = new TaskCompletionSource();
        manager.Before = async (call, _) => { if (call == "SetEnabled") { await gate.Task; throw new ManagerException("磁盘满了，没有改动。"); } };
        var row = Row(model, "Benelli");

        row.IsEnabled = true;
        Assert.True(row.IsEnabled);
        Assert.Equal(RowStatus.WillEnable, row.Status);

        gate.SetResult();
        await Until(() => _shell.Errors.Count == 1);
        Assert.False(row.IsEnabled);
        Assert.Equal("磁盘满了，没有改动。", _shell.Errors[0].Message);
    });

    // ---- order ----

    [Fact]
    public Task Moving_a_split_selection_down_keeps_its_order_and_stops_at_the_end() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        Select(model, "MK18", "Glock");
        await model.MoveDownCommand.ExecuteAsync(null);
        Assert.Equal(["HK416D 高精度模型", "MK18 CQBR 重制", "MP5SD6 替换 MP5A2", "Glock 19 Gen5 MOS"], Names(model.Rows.Take(4)));
        await model.MoveToBottomCommand.ExecuteAsync(null);
        Assert.Equal(["MK18 CQBR 重制", "Glock 19 Gen5 MOS"], Names(model.Rows.TakeLast(2)));
        Assert.Equal(2, model.SelectedCount);
        Assert.False(model.MoveDownCommand.CanExecute(null));
        Assert.True(model.MoveUpCommand.CanExecute(null));
    });

    [Theory]
    [InlineData(0, "bdace")]
    [InlineData(2, "abdce")]
    [InlineData(3, "acbde")]
    [InlineData(5, "acebd")]
    public void Dropping_a_block_uses_the_gap_in_the_original_list(int gap, string expected)
    {
        var ids = "abcde".ToDictionary(c => c, _ => Guid.NewGuid());
        var result = OrderMoves.To([.. ids.Values], new HashSet<Guid> { ids['b'], ids['d'] }, gap);
        Assert.Equal(expected, string.Concat(result.Select(id => ids.First(p => p.Value == id).Key)));
    }

    [Fact]
    public Task Order_cannot_change_while_the_list_is_narrowed_down_and_the_reason_is_given() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var hint = model.OrderHint;
        model.SearchText = "包";
        Select(model, "FBI HRT");
        Assert.False(model.CanReorder);
        Assert.False(model.MoveUpCommand.CanExecute(null));
        Assert.Contains("不能调整顺序", model.OrderHint);
        await model.MoveSelectionToAsync(0);
        Assert.DoesNotContain("SetOrder", manager.Calls);

        model.SearchText = "";
        Assert.True(model.CanReorder);
        Assert.Equal(hint, model.OrderHint);
    });

    [Fact]
    public Task Refused_order_goes_back() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var before = Names(model.Rows);
        manager.Before = (call, _) => call == "SetOrder" ? Task.FromException(new ManagerException("没有保存。")) : Task.CompletedTask;
        Select(model, "HK416D");
        await model.MoveToTopCommand.ExecuteAsync(null);
        Assert.Equal(before, Names(model.Rows));
        Assert.Single(_shell.Errors);
    });

    // ---- conflicts in words ----

    [Fact]
    public Task Conflict_names_the_winner_and_the_offered_move_changes_it() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        Select(model, "LSPD");
        var conflict = Assert.Single(model.Detail!.Conflicts);
        Assert.Equal("和 FBI HRT 装备包 改了同样的 12 个文件。按列表顺序，生效的是 FBI HRT 装备包。", conflict.Sentence);
        Assert.False(conflict.ShowItems);

        await conflict.MoveBelowWinnerCommand.ExecuteAsync(null);
        // Not applied yet, so the game still has the other one: the list is what this is about.
        Assert.True(model.HasPending);
        conflict = Assert.Single(model.Detail!.Conflicts);
        Assert.EndsWith("按列表顺序，生效的是这个 Mod。", conflict.Sentence);
        Assert.DoesNotContain("现在", conflict.Sentence + conflict.Advice);
        Assert.StartsWith("被 LSPD", Row(model, "FBI HRT").ConflictText);
    });

    [Fact]
    public Task Conflict_decided_by_file_name_says_order_does_not_help() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        Select(model, "Gunfighter AI");
        var conflict = Assert.Single(model.Detail!.Conflicts);
        Assert.Contains("调整顺序不会改变结果", conflict.Advice);
        Assert.False(conflict.CanMoveBelowWinner);
    });

    /// <summary>The 12 files in which "LSPD" loses to "FBI HRT", split by how they compare.</summary>
    /// <param name="foreign">It loses to a pak that was put into the game by hand instead.</param>
    internal static ManagerState Compared(ManagerState state, int different, int unsure, int same, bool foreign = false)
    {
        var old = state.Conflicts.Conflicts.First(c => c.Participants[0].DisplayName.StartsWith("LSPD", StringComparison.Ordinal));
        var (loser, rival) = (old.Participants[0], old.Participants[^1].ModId);
        var winner = foreign ? new ConflictParticipant(null, "pakchunk99-LSPD_P.pak", "ReadyOrNot/Content/Paks/pakchunk99-LSPD_P.pak") : old.Participants[^1];
        List<ModConflict> parts = [];
        var at = 0;
        foreach (var (match, count) in new[] { (AssetMatch.Different, different), (AssetMatch.Unsure, unsure), (AssetMatch.Same, same) })
        {
            if (count > 0) parts.Add(old with { Participants = [loser, winner], Items = [.. old.Items.Skip(at).Take(count)], Matches = [match, AssetMatch.Same], Copies = match == AssetMatch.Same ? [1, 1] : [0, 1] });
            at += count;
        }
        string[] theirs = [winner.DisplayName], none = [];
        var isSame = different + unsure == 0;
        return state with
        {
            Conflicts = state.Conflicts with { Conflicts = [.. state.Conflicts.Conflicts.Where(c => c != old), .. parts] },
            Mods = [.. state.Mods.Select(m => m.Mod.Id == loser.ModId ? m with { OverriddenBy = isSame ? none : theirs, SameAs = isSame ? theirs : none }
                : m.Mod.Id == rival ? m with { Overrides = isSame || foreign ? none : [loser.DisplayName], SameAs = isSame && !foreign ? [loser.DisplayName] : none } : m)],
        };
    }

    [Theory(DisplayName = "坏了的话：内容完全相同还标着警告、算进“有冲突”，或让玩家去调顺序")]
    [InlineData(false), InlineData(true)]
    public Task What_is_the_same_is_told_without_a_warning(bool foreign) => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(adjust: s => Compared(s, 0, 0, 12, foreign));
        var other = foreign ? "pakchunk99-LSPD_P.pak" : "FBI HRT 装备包";
        var row = Row(model, "LSPD");
        Assert.Equal((true, false, false), (row.HasHint, row.HasConflict, row.IsOverridden));
        Assert.Equal($"和 {other} 内容相同", row.ConflictText);
        model.Filter = ModFilter.Conflicts;
        Assert.DoesNotContain(row, model.Rows);
        model.Filter = ModFilter.All;

        Select(model, "LSPD");
        var conflict = Assert.Single(model.Detail!.Conflicts);
        Assert.Equal("内容相同", model.Detail.ConflictsHeader);
        Assert.Equal((true, true, false), (conflict.IsSame, conflict.SelfWins, conflict.CanMoveBelowWinner));
        Assert.Equal(foreign ? "游戏里手动放了一份内容相同的：pakchunk99-LSPD_P.pak。" : $"和 {other} 改了同样的 12 个文件，内容相同。", conflict.Sentence);
        Assert.Equal(foreign ? "不用处理。停用这个 Mod 后，手动放的那份仍会生效。" : "不用处理。", conflict.Advice);
        Assert.Equal(12, conflict.Items.Count);
    });

    [Theory(DisplayName = "坏了的话：导入后还没比完就说“盖过了”，比完发现一样，那条提示还留着；或导入一直等着比较")]
    [InlineData(true), InlineData(false)]
    public Task What_a_new_mod_covers_is_said_when_it_is_known(bool covers) => Headless.Run(async () =>
    {
        var (comparing, known) = (false, new HashSet<Guid>());
        ManagerState New(ManagerState s) => known.Count == 0 ? s : s with
        {
            Conflicts = s.Conflicts with { Comparing = comparing },
            Mods = [.. s.Mods.Select(m => known.Contains(m.Mod.Id) ? m : m with { Overrides = comparing || covers ? ["MK18"] : [] })],
        };
        var (model, manager) = await StartAsync(adjust: New);
        known.UnionWith(model.State!.Mods.Select(m => m.Mod.Id));
        (comparing, manager.Comparing) = (true, new TaskCompletionSource().Task);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await model.ImportPathsAsync([@"C:\下载\Something New-9999-1-0-1790000000.zip"]);
        Assert.True(clock.Elapsed.TotalSeconds < 10);
        Assert.Contains(model.State!.Mods, m => !known.Contains(m.Mod.Id));
        Assert.StartsWith("已导入", model.ResultText);
        Assert.DoesNotContain("盖过", model.ResultText);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("盖过了"));

        comparing = false;
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(covers, model.Notices.Any(n => n.Text.Contains("盖过了“MK18”")));
    });

    [Fact(DisplayName = "坏了的话：三个 mod 里只有两个内容相同，详情却说三个都相同")]
    public Task Only_those_that_are_the_same_are_called_so() => Headless.Run(async () =>
    {
        ManagerState Three(ManagerState state)
        {
            ConflictParticipant Of(string name) => state.Mods.First(m => m.Mod.Name.Contains(name)).Mod is var mod ? new(mod.Id, mod.Name, name) : null!;
            var hand = new ConflictParticipant(null, "by-hand_P.pak", "ReadyOrNot/Content/Paks/by-hand_P.pak");
            return state with { Conflicts = new([new(ConflictKind.SameAsset, [hand, Of("LSPD"), Of("MK18"), Of("FBI HRT")], ["Game/a.uasset"], false)
                { Matches = [AssetMatch.Same, AssetMatch.Same, AssetMatch.Different, AssetMatch.Same], Copies = [3, 3, 2, 3] }], []) };
        }
        var (model, _) = await StartAsync(adjust: Three);
        Select(model, "LSPD");
        var conflict = Assert.Single(model.Detail!.Conflicts);
        Assert.True(conflict.IsSame);
        Assert.Contains("FBI HRT", conflict.Sentence);
        Assert.DoesNotContain("MK18", conflict.Sentence);
        // One of them was put there by hand and stays when this one is switched off.
        Assert.Equal("不用处理。停用这个 Mod 后，手动放的那份仍会生效。", conflict.Advice);
        Select(model, "MK18");
        Assert.False(Assert.Single(model.Detail!.Conflicts).IsSame);
        Assert.Equal("冲突（1）", model.Detail.ConflictsHeader);
    });

    [Theory(DisplayName = "坏了的话：不由列表顺序决定的，也说成是按列表顺序")]
    [InlineData(true, false, "。按 pak 的文件名，生效的是 FBI HRT 装备包。")]
    [InlineData(false, true, "。生效的是 FBI HRT 装备包。")]
    public Task The_reason_given_is_the_one_that_decides(bool byFileName, bool foreign, string end) => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(adjust: s => s with
        {
            Conflicts = s.Conflicts with
            {
                Conflicts = [.. s.Conflicts.Conflicts.Select(c => c with
                {
                    DecidedByFileName = byFileName,
                    Participants = foreign ? [.. c.Participants.SkipLast(1), c.Participants[^1] with { ModId = null }] : c.Participants,
                })],
            },
        });
        Select(model, "LSPD");
        Assert.EndsWith(end, Assert.Single(model.Detail!.Conflicts).Sentence);
    });

    [Theory(DisplayName = "坏了的话：只有几个文件真的不同，详情里看不出来是哪几个")]
    [InlineData(3, 2, 7, "3 个不同，2 个不确定，7 个相同")]
    [InlineData(0, 12, 0, "12 个不确定")]
    [InlineData(5, 0, 7, "5 个不同，7 个相同")]
    [InlineData(12, 0, 0, null)]
    public Task The_details_say_how_many_are_really_different(int different, int unsure, int same, string? counts) => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync(adjust: s => Compared(s, different, unsure, same));
        Assert.True(Row(model, "LSPD") is { HasConflict: true, IsOverridden: true });
        Select(model, "LSPD");
        var conflict = Assert.Single(model.Detail!.Conflicts);
        Assert.Equal("冲突（1）", model.Detail.ConflictsHeader);
        Assert.Contains(counts is null ? "改了同样的 12 个文件。按列表顺序，生效的是" : $"改了同样的 12 个文件：{counts}。按列表顺序，生效的是", conflict.Sentence);
        Assert.True(conflict.CanMoveBelowWinner);
        var headings = conflict.Items.Where(i => i.StartsWith('【')).ToArray();
        Assert.Equal(counts is null ? [] : new[] { (different, "【不同】"), (unsure, "【不确定】"), (same, "【相同】") }.Where(h => h.Item1 > 0).Select(h => h.Item2), headings);
        Assert.Equal(12, conflict.Items.Count - headings.Length);

        // While it is being compared nothing is said that would change a moment later.
        manager.Adjust = s => Compared(s, different, unsure, same) is var all ? all with { Conflicts = all.Conflicts with { Comparing = true } } : all;
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        await Headless.Settle();
        Assert.Contains("改了同样的 12 个文件。按列表顺序，生效的是", Assert.Single(model.Detail!.Conflicts).Sentence);
    });

    [Fact]
    public Task Conflict_with_a_pak_of_unknown_origin_is_named_in_the_row() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        Assert.Equal("覆盖了 pakchunk99-OldLaserSight_P.pak", Row(model, "激光").ConflictText);
    });

    [Fact]
    public Task Voice_and_map_cache_files_carry_their_warnings() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        Select(model, "Judge 中文");
        Assert.Contains("没有声音", Assert.Single(model.Detail!.Files).Destination);
        Select(model, "Forest House");
        Assert.Contains(model.Detail!.Files, f => f.Destination.Contains("不是你的游戏进度"));
    });

    // ---- notes ----

    [Fact]
    public Task Typed_notes_survive_a_new_state_and_are_saved_when_another_mod_is_selected() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        await model.ApplyCommand.ExecuteAsync(null);
        Select(model, "HK416D");
        model.Detail!.Notes = "写到一半";
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal("写到一半", model.Detail!.Notes);

        Select(model, "Glock");
        await Until(() => Row(model, "HK416D").Row.Mod.Notes == "写到一半");
        Assert.True(model.CanCloseNow);
    });

    // ---- import ----

    [Fact]
    public Task One_broken_archive_does_not_stop_the_others() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        model.SearchText = "HK";
        await model.ImportPathsAsync(["/d/第一个.zip", "/d/broken.7z", "/d/第三个.rar"]);

        Assert.Equal(["第一个", "第三个"], Names(model.SelectedRows));
        Assert.Equal(["第一个", "第三个"], Names(model.Rows.TakeLast(2)));
        Assert.Contains("broken.7z", Assert.Single(_shell.Errors).Message);
        Assert.Equal(3, manager.Calls.Count(c => c == "BeginImport"));
        Assert.False(model.IsBusy);
        Assert.True(model.CanEdit);
    });

    [Fact]
    public Task Skipping_one_import_dialog_goes_on_with_the_next() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        var normal = _shell.Import;
        _shell.Import = s => s.SourcePaths[0].Contains("跳过") ? null : normal(s);
        await model.ImportPathsAsync(["/d/跳过.zip", "/d/要.zip"]);
        Assert.Equal(["要"], Names(model.SelectedRows));
        Assert.Empty(_shell.Errors);
        // Whoever deletes both archives now would lose the one that was skipped.
        Assert.DoesNotContain("可以删掉", model.ResultText);
        await model.ImportPathsAsync(["/d/跳过.zip"]);
        Assert.DoesNotContain("可以删掉", model.ResultText);
        await model.ImportPathsAsync(["/d/一.zip", "/d/二.zip"]);
        Assert.Contains("外面的可以删掉", model.ResultText);
    });

    [Fact]
    public Task Cancel_stops_the_whole_queue_and_keeps_what_was_done() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.Before = async (call, ct) =>
        {
            if (call == "BeginImport" && manager.Calls.Count(c => c == "BeginImport") == 2) await Task.Delay(Timeout.Infinite, ct);
        };
        var import = model.ImportPathsAsync(["/d/一.zip", "/d/二.zip", "/d/三.zip"]);
        await Until(() => manager.Calls.Count(c => c == "BeginImport") == 2);
        model.CancelCommand.Execute(null);
        await import;
        Assert.Equal(29, model.Rows.Count);
        Assert.Equal(2, manager.Calls.Count(c => c == "BeginImport"));
        Assert.Empty(_shell.Errors);
    });

    [Fact]
    public Task Several_loose_paks_can_be_imported_one_by_one_without_a_window_for_each() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        string[] paks = ["/w/pakchunk999-A_P.pak", "/w/pakchunk999-B_P.pak", "/w/pakchunk999-C_P.pak"];
        _shell.Choice = null;
        await model.ImportPathsAsync(paks);
        Assert.DoesNotContain("BeginImport", manager.Calls);

        _shell.Choice = true;
        await model.ImportPathsAsync(["/w/x.zip", .. paks]);
        Assert.Equal(4, manager.Calls.Count(c => c == "CommitImport"));
        Assert.Equal(1, _shell.ImportWindows); // only for the archive
        Assert.Contains("3 个 pak", _shell.Choices[^1]);

        _shell.Choice = false;
        await model.ImportPathsAsync(["/w/pakchunk999-D_P.pak", "/w/pakchunk999-E_P.pak"]);
        Assert.Equal(5, manager.Calls.Count(c => c == "CommitImport"));
        Assert.Equal(2, _shell.ImportWindows);

        // A cache or a single pak: nothing to ask.
        var asked = _shell.Choices.Count;
        await model.ImportPathsAsync(["/w/pakchunk999-F_P.pak", "/w/F_WorldGen_1.sav"]);
        await model.ImportPathsAsync(["/w/pakchunk999-G_P.pak"]);
        Assert.Equal(asked, _shell.Choices.Count);
    });

    /// <summary>The hash of a big file is only known after everything else. Without it the file would be added a second time.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public Task A_mod_that_is_recognised_late_is_asked_about_all_the_same(bool oneByOne) => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var known = Row(model, "HK416D").Row.Mod;
        manager.Recognised = file => file.Contains("-A_", StringComparison.Ordinal) ? known : null;
        var seen = new List<ModPackage?>();
        _shell.Import = s => { seen.Add(s.ExistingMod); return new ImportDecision(ImportChoices.Defaults(s.Analysis), s.ExistingMod?.Id); };
        _shell.Choice = true;
        await model.ImportPathsAsync(oneByOne ? ["/w/pakchunk999-A_P.pak", "/w/pakchunk999-B_P.pak"] : ["/w/pakchunk999-A_P.pak"]);
        Assert.Equal(oneByOne ? [known] : [null, known], seen);
        Assert.Equal(oneByOne ? 2 : 1, manager.Calls.Count(c => c == "CommitImport"));
        Assert.Equal(oneByOne ? 29 : 28, model.Rows.Count);
    });

    [Fact]
    public Task Files_of_the_player_are_listed_by_mod_and_handed_over() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var (rifle, pistol) = (Row(model, "HK416D").Name, Row(model, "Glock").Name);
        manager.Added[rifle] = ["mine.txt", "a/b.ini"];
        manager.Added[pistol] = ["c.txt"];
        Select(model, "HK416D", "Glock");
        await model.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.Contains($"{rifle}：\nmine.txt\na\\b.ini", _shell.Confirms[^1]);
        Assert.Contains($"{pistol}：\nc.txt", _shell.Confirms[^1]);
        Assert.Equal([["a/b.ini", "mine.txt"], ["c.txt"]], manager.Agreed.Select(a => a.Order().ToArray()).OrderBy(a => a[0]).ToArray());
        Assert.Equal(26, model.Rows.Count);
    });

    [Fact]
    public void Archives_are_separate_mods_and_loose_files_are_one()
    {
        var groups = ImportGrouping.Group(["/a/x.ZIP", "/a/one.pak", "/a/y.7z", "/a/two.pak", "/a/folder", "/a/x.ZIP"], p => p.EndsWith("folder"));
        Assert.Equal([["/a/x.ZIP"], ["/a/one.pak", "/a/two.pak"], ["/a/y.7z"], ["/a/folder"]], groups);
    }

    // ---- busy ----

    [Fact]
    public Task Nothing_else_starts_while_applying() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        var gate = new TaskCompletionSource();
        manager.Before = (call, _) => call == "Apply" ? gate.Task : Task.CompletedTask;
        Select(model, "HK416D");

        var apply = model.ApplyCommand.ExecuteAsync(null);
        Assert.True(model.IsBusy);
        Assert.False(model.ShowPendingBar);
        Assert.False(model.LaunchCommand.CanExecute(null));
        Assert.False(model.ApplyCommand.CanExecute(null));
        Assert.False(model.RemoveSelectedCommand.CanExecute(null));
        await model.LaunchCommand.ExecuteAsync(null);
        await model.ImportPathsAsync(["/d/x.zip"]);
        var row = Row(model, "Benelli");
        row.IsEnabled = true;
        Assert.False(row.IsEnabled);
        Assert.Equal(["Start", "Apply"], manager.Calls.Where(c => c != "CheckUpdates"));

        gate.SetResult();
        await apply;
        Assert.False(model.IsBusy);
        Assert.False(model.HasPending);
        Assert.True(model.LaunchCommand.CanExecute(null));
    });

    [Fact]
    public Task Launch_waits_for_a_tick_that_is_still_on_its_way() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        _shell.ApprovePreview = true;
        var gate = new TaskCompletionSource();
        manager.Before = (call, _) => call == "SetEnabled" ? gate.Task : Task.CompletedTask;
        Row(model, "Benelli").IsEnabled = true;
        var launch = model.LaunchCommand.ExecuteAsync(null);
        Assert.DoesNotContain("ApplyAndLaunch", manager.Calls);
        gate.SetResult();
        await launch;
        Assert.Contains("ApplyAndLaunch", manager.Calls);
        Assert.Equal(RowStatus.Applied, Row(model, "Benelli").Status);
    });

    [Fact]
    public Task Failed_apply_reports_the_reason_and_leaves_the_changes_pending() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.Before = (call, _) => call == "Apply" ? Task.FromException(new ManagerException("游戏正在运行，先退出游戏。")) : Task.CompletedTask;
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(("没有应用成功", "游戏正在运行，先退出游戏。"), Assert.Single(_shell.Errors));
        Assert.True(model.ShowPendingBar);
        Assert.True(model.ApplyCommand.CanExecute(null));
    });

    [Fact]
    public Task Replacing_a_game_file_is_shown_first_and_can_be_declined() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(0, _shell.Previews);
        Select(model, "主菜单音乐");
        await model.EnableSelectedCommand.ExecuteAsync(null);
        _shell.ApprovePreview = false;
        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Equal(1, _shell.Previews);
        Assert.DoesNotContain("ApplyAndLaunch", manager.Calls);
    });

    [Fact]
    public Task A_defect_in_a_dialog_is_reported_and_does_not_lock_the_window() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        _shell.SettingsFailure = new InvalidOperationException("boom");
        await model.OpenSettingsCommand.ExecuteAsync(null);
        Assert.Single(_shell.Errors);
        Assert.True(model.CanEdit);
    });

    [Fact]
    public Task Closing_while_busy_asks_then_cancels_and_waits() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.Before = (call, ct) => call == "Apply" ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        var apply = model.ApplyCommand.ExecuteAsync(null);
        Assert.False(model.CanCloseNow);
        _shell.Confirm = false;
        Assert.False(await model.PrepareCloseAsync());
        Assert.True(model.IsBusy);
        _shell.Confirm = true;
        Assert.True(await model.PrepareCloseAsync());
        Assert.False(model.IsBusy);
        await apply;
    });

    [Fact]
    public Task Closing_waits_for_what_shows_no_progress() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        await model.ApplyCommand.ExecuteAsync(null);
        var gate = new TaskCompletionSource();
        manager.Before = (call, _) => call == "DeleteTag" ? gate.Task : Task.CompletedTask;
        _shell.Confirm = true;
        var delete = model.DeleteTagCommand.ExecuteAsync(model.Tags[0]);
        Assert.Contains("DeleteTag", manager.Calls);
        Assert.False(model.IsBusy);
        Assert.False(model.CanCloseNow);
        var close = model.PrepareCloseAsync();
        await Headless.Settle();
        Assert.False(close.IsCompleted);
        gate.SetResult();
        Assert.True(await close);
        Assert.True(model.CanCloseNow);
        await delete;
    });

    [Fact]
    public Task Closing_also_waits_for_what_was_started_while_it_waited() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        await model.ApplyCommand.ExecuteAsync(null);
        var (saving, deleting) = (new TaskCompletionSource(), new TaskCompletionSource());
        manager.Before = (call, _) => call switch { "UpdateSettings" => saving.Task, "DeleteTag" => deleting.Task, _ => Task.CompletedTask };
        _shell.Confirm = true;
        var theme = model.ToggleThemeCommand.ExecuteAsync(null);
        // Light or dark counts as well.
        Assert.False(model.CanCloseNow);
        var close = model.PrepareCloseAsync();
        var delete = model.DeleteTagCommand.ExecuteAsync(model.Tags[0]);
        saving.SetResult();
        await Headless.WaitFor(() => manager.Calls.Contains("DeleteTag"), "the tag being deleted");
        await Headless.Settle();
        Assert.False(close.IsCompleted);
        deleting.SetResult();
        Assert.True(await close);
        Assert.True(model.CanCloseNow);
        await theme;
        await delete;
    });

    [Fact]
    public Task Cancelling_the_launch_too_late_says_that_the_changes_are_in() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        _shell.Confirm = true;
        manager.Before = (call, _) => call == "ApplyAndLaunch" ? Task.FromException(new LaunchCancelledException()) : Task.CompletedTask;
        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Contains("ApplyAndLaunch", manager.Calls);
        Assert.Contains("已经应用", model.ResultText);
        Assert.Empty(_shell.Errors);
        manager.Before = (call, _) => call == "ApplyAndLaunch" ? Task.FromException(new OperationCanceledException()) : Task.CompletedTask;
        await model.LaunchCommand.ExecuteAsync(null);
        Assert.Equal("已取消。", model.ResultText);
    });

    // ---- remove, profiles, first run, notices ----

    [Fact]
    public Task Remove_needs_a_yes() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        Select(model, "HK416D", "Glock");
        _shell.Confirm = false;
        await model.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.DoesNotContain("RemoveMod", manager.Calls);
        _shell.Confirm = true;
        await model.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.Equal(26, model.Rows.Count);

        // Stopped after the first one: it is gone for good, so it is said.
        Select(model, model.Rows[0].Name, model.Rows[1].Name);
        var calls = 0;
        manager.Before = (call, _) => call == "RemoveMod" && ++calls == 2 ? throw new OperationCanceledException() : Task.CompletedTask;
        await model.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.Equal(25, model.Rows.Count);
        Assert.Equal("已取消。在这之前已经移除了 1 个 Mod。", model.ResultText);
    });

    [Fact]
    public Task New_profile_is_opened_and_its_name_must_be_free() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync();
        _shell.PromptAnswer = " 周末 ";
        await model.NewProfileCommand.ExecuteAsync(null);
        Assert.Equal("周末", model.SelectedProfile!.Name);
        Assert.All(model.Rows, r => Assert.False(r.IsEnabled));
        Assert.NotNull(_shell.PromptRule!("日常联机"));
        Assert.NotNull(_shell.PromptRule!("  "));

        await model.DeleteProfileCommand.ExecuteAsync(null);
        Assert.DoesNotContain(model.Profiles, p => p.Name == "周末");
    });

    [Fact]
    public Task Refused_profile_switch_puts_the_box_back() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        manager.Before = (call, _) => call == "SwitchProfile" ? Task.FromException(new ManagerException("不行。")) : Task.CompletedTask;
        model.SelectedProfile = model.Profiles[1];
        await Until(() => _shell.Errors.Count == 1);
        Assert.Equal("日常联机", model.SelectedProfile!.Name);
    });

    [Fact]
    public Task Missing_game_asks_for_the_folder_and_explains_a_wrong_one() => Headless.Run(async () =>
    {
        var (model, _) = await StartAsync(DemoOptions.Instant with { GameFound = false });
        Assert.True(model.ShowGameMissing);
        Assert.False(model.LaunchCommand.CanExecute(null));
        _shell.GameFolder = "/wrong";
        await model.PickGameFolderCommand.ExecuteAsync(null);
        Assert.True(model.ShowGameMissing);
        Assert.Single(_shell.Errors);
        _shell.GameFolder = "/steam/Ready Or Not";
        await model.PickGameFolderCommand.ExecuteAsync(null);
        Assert.True(model.ShowList);
    });

    [Fact]
    public Task Start_failure_can_be_retried() => Headless.Run(async () =>
    {
        var manager = new HookedManager { Before = (_, _) => Task.FromException(new ManagerException("读不了。")) };
        var model = new MainViewModel(manager, _shell);
        await model.StartAsync();
        Assert.True(model.ShowStartFailed);
        manager.Before = null;
        await model.RetryStartCommand.ExecuteAsync(null);
        Assert.True(model.ShowList);
    });

    [Fact]
    public Task Dismissed_notice_stays_away_and_a_passing_one_stays_until_dismissed() => Headless.Run(async () =>
    {
        var (model, manager) = await StartAsync();
        Assert.Equal(2, model.Notices.Count);
        await manager.RefreshAsync(TestContext.Current.CancellationToken); // the manager itself mentions the first one only once
        Assert.Equal(2, model.Notices.Count);
        model.Notices[1].DismissCommand.Execute(null);
        await manager.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Single(model.Notices);
        model.DismissAllNoticesCommand.Execute(null);
        Assert.False(model.HasNotices);
    });

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }
}
