using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using RonMods.App.Demo;
using RonMods.App.ViewModels;

namespace RonMods.App.Tests;

/// <summary>
/// Renders the main window in its main states to PNG files.
/// Run with: tools/dev.sh app run tests/RonMods.App.Tests --gallery &lt;folder&gt; [name filter]
/// </summary>
internal static class Gallery
{
    private static readonly Size Small = new(1000, 640);
    private static readonly Size Large = new(1440, 900);
    private static readonly ThemeVariant[] Both = [ThemeVariant.Dark, ThemeVariant.Light];
    private static readonly ThemeVariant[] Dark = [ThemeVariant.Dark];
    private static readonly ThemeVariant[] Light = [ThemeVariant.Light];

    private sealed record Scene(string Name, Size Size, ThemeVariant[] Themes, DemoOptions Options, Func<MainWindow, Task>? Arrange = null, double Scaling = 1, bool WaitForStart = true, Func<Contracts.ManagerState, Contracts.ManagerState>? Adjust = null, bool Dialog = false, Contracts.IProgramUpdates? Updates = null);

    private static IEnumerable<Scene> Scenes()
    {
        var instant = DemoOptions.Instant;
        yield return new("list-1440", Large, Both, instant);
        yield return new("list-1000", Small, Both, instant);
        yield return new("conflict-order-1440", Large, Both, instant, w => Select(w, "LSPD SWAT"));
        yield return new("conflict-order-1000", Small, Both, instant, w => Select(w, "LSPD SWAT"));
        // Versions and parts of one mod
        yield return new("config-many-1440", Large, Both, instant, w => Select(w, "Ops-Core"));
        yield return new("config-guessed-1000", Small, Both, instant, w => Select(w, "Ops-Core"), Adjust: ConfigTests.Guessed);
        yield return new("config-guessed-1440", Large, Light, instant, async w => { await Select(w, "Ops-Core"); w.Find<ScrollViewer>("DetailScroll")?.ScrollToEnd(); await Headless.Settle(); }, Adjust: ConfigTests.Guessed);
        async Task Voices(MainWindow w) { await Select(w, "Ops-Core"); w.FindControl<Control>("VoicePanel")?.BringIntoView(); await Headless.Settle(); }
        yield return new("config-voices-1000", Small, Both, instant, Voices, Adjust: VoiceConfigTests.WithVoices);
        yield return new("config-voices-1440", Large, Both, instant, async w => { await Voices(w); w.Model.Detail!.Voices[0].Text = "TOC"; await Headless.Settle(); }, Adjust: VoiceConfigTests.WithVoices);
        yield return new("config-many-1000", Small, Light, instant, w => Select(w, "Ops-Core"));
        yield return new("config-one-1000", Small, Both, instant, w => Select(w, "Ops-Core"),
            Adjust: s => s with { Mods = [.. s.Mods.Select(m => m.Mod.Choices.Count == 0 ? m : m with { Mod = m.Mod with { Choices = [ConfigTests.One(m.Mod.Choices[0])] } })] });
        yield return new("config-beside-refused-1000", Small, Both, instant, w => Select(w, "Ops-Core"),
            Adjust: s => s with { Mods = [.. s.Mods.Select(m => m.Mod.Choices.Count == 0 ? m : m with { Mod = m.Mod with { Files = [.. m.Mod.Files.Select(f => f.Selected ? f : f with { BesideRefused = "dxgi.dll/version.dll" })] } })] });
        yield return new("dll-place-1000", Small, Both, instant, w => Select(w, "Ops-Core"),
            Adjust: s => s with { Mods = [.. s.Mods.Select(m => m.Mod.Choices.Count == 0 ? m : m with { Mod = m.Mod with { Choices = [], Files = [.. m.Mod.Files,
                new Contracts.ModFile("Loader/version.dll", Contracts.FileKind.Injector, null, 90_000, false) { Refused = new(Contracts.RefusalReason.PlaceUnknown, false), AskedPlace = Contracts.InstallTarget.Create(Contracts.TargetRoot.Game, Contracts.GameFolders.Binaries + "/version.dll") }] } })] });
        // What the author wrote
        async Task Read(MainWindow w, string name) { await Select(w, name); w.Model.IsDetailFull = true; await Headless.Settle(); }
        yield return new("document-side-1000", Small, Both, instant, w => Select(w, "Forest House"));
        yield return new("document-side-1440", Large, Light, instant, w => Select(w, "Forest House"));
        yield return new("document-full-1000", Small, Both, instant, w => Read(w, "Forest House"));
        yield return new("document-full-1440", Large, Both, instant, w => Read(w, "Forest House"));
        async Task Cut(MainWindow w, int index, bool full)
        {
            await Select(w, "Forest House");
            var text = string.Join('\n', Enumerable.Repeat("This guide goes on and on about every room of the house.", 60));
            Contracts.ModDocument[] documents = [new("readme.txt", text, "en"), new("rooms.txt", text, null, Shortened: true), new("huge.txt", "", null) { Limit = Contracts.DocumentLimit.TooLarge }];
            w.Model.Detail!.Documents = DocumentViewModel.Of(documents);
            (w.Model.Detail.HasCutDocuments, w.Model.Detail.CutDocumentsText) = (true, "有 2 份没有显示或没有显示完，列表里有标明。选中它，就能用记事本打开。");
            w.Model.Detail.SelectedDocument = w.Model.Detail.Documents[index];
            w.Model.IsDetailFull = full;
            await Headless.Settle();
        }
        yield return new("document-cut-side-1000", Small, Both, instant, w => Cut(w, 1, false));
        yield return new("document-cut-large-1000", Small, Light, instant, w => Cut(w, 2, false));
        yield return new("document-cut-full-1440", Large, Both, instant, w => Cut(w, 1, true));
        async Task Laid(MainWindow w, string text, double down = 0)
        {
            await Read(w, "Forest House");
            w.Model.Detail!.Documents = DocumentViewModel.Of([new Contracts.ModDocument("README.md", text, "en")]);
            w.Model.Detail.HasSeveralDocuments = false;
            w.Model.Detail.SelectedDocument = w.Model.Detail.Documents[0];
            await Headless.Settle();
            w.Find<ScrollViewer>("DocumentScroll")!.Offset = new Vector(0, down);
            await Headless.Settle();
        }
        yield return new("markdown-1440", Large, Both, instant, w => Laid(w, MarkdownTests.Guide));
        yield return new("markdown-1000", Small, Both, instant, w => Laid(w, MarkdownTests.Guide));
        yield return new("markdown-end-1000", Small, Light, instant, w => Laid(w, MarkdownTests.Guide, 420));
        yield return new("document-full-one-1000", Small, Light, instant, w => Read(w, "自由视角"));
        yield return new("document-incomplete-1000", Small, Both, instant, w => Select(w, "HK416D"), Adjust: s => s with { Mods = [.. s.Mods.Select(m => m.Mod.Name.Contains("HK416D") ? m with { MayBeIncomplete = true } : m)] });
        yield return new("document-full-none-1440", Large, Dark, instant, w => Read(w, "LSPD SWAT"));
        // Tags
        void Tagged(MainWindow w, params string[] names) { foreach (var name in names) w.Model.ToggleTagFilter(w.Model.Tags.First(t => IsCalled(t.Name, name))); }
        async Task TagMenu(MainWindow w, params string[] names)
        {
            await Select(w, names);
            await RightClick(w, 1, openGroups: false);
            w.Find<MenuItem>("TagMenu")!.IsSubMenuOpen = true;
            await Headless.Settle();
        }
        yield return new("tag-list-1000", Small, Both, instant, async w => { await Select(w, "HK416D"); await Open(w, "TagsButton"); });
        yield return new("tag-list-1440", Large, Both, instant, w => { Tagged(w, "枪械", "常用"); return Task.CompletedTask; });
        yield return new("tag-filter-1000", Small, Both, instant, w => { Tagged(w, "枪械", "常用"); return Select(w, "HK416D"); });
        yield return new("tag-filter-long-1000", Small, Light, instant, w => { w.Model.ToggleGroupFilter(w.Model.Groups[0]); Tagged(w, "夜战", "开黑"); return Task.CompletedTask; });
        yield return new("tag-nothing-1000", Small, Dark, instant, w => { Tagged(w, "地图", "夜战"); return Task.CompletedTask; });
        yield return new("tag-none-1000", Small, Both, instant, Adjust: s => s with { Mods = [.. s.Mods.Select(m => m with { Mod = m.Mod with { Tags = [] } })] });
        yield return new("tag-menu-1000", Small, Both, instant, w => TagMenu(w, "HK416D"));
        yield return new("tag-menu-several-1000", Small, Light, instant, w => TagMenu(w, "HK416D", "Glock", "MP5SD6"));
        yield return new("tag-detail-1000", Small, Both, instant, w => Select(w, "FBI HRT"));
        yield return new("tag-detail-1440", Large, Both, instant, w => Select(w, "FBI HRT"));
        yield return new("tag-multi-1000", Small, Dark, instant, w => Select(w, "HK416D", "Glock"));
        yield return new("tag-delete-1000", Small, Light, instant, async w => { _ = w.Model.DeleteTagCommand.ExecuteAsync(w.Model.Tags[0]); await Headless.WaitFor(() => w.OwnedWindows.Count > 0, "window"); }, Dialog: true);

        // Direction and column widths of the list
        Task Turned(MainWindow w, string name) { _ = w.Model.ShowHighestFirstCommand.ExecuteAsync(null); return Select(w, name); }
        void Widen(MainWindow w, ListColumn column, double by)
        {
            var room = w.Find<ColumnsPanel>("HeaderLine")!.Bounds.Width;
            w.Model.Columns.Resize(column, w.Model.Columns.Measure(room)[(int)column] + by, room);
        }
        yield return new("view-turned-1000", Small, Both, instant, w => Turned(w, "LSPD SWAT"));
        yield return new("view-turned-1440", Large, Both, instant, w => Turned(w, "LSPD SWAT"));
        yield return new("view-turned-group-1000", Small, Light, instant, w => { w.Model.ToggleGroupFilter(w.Model.Groups[1]); return Turned(w, "HK416D"); });
        yield return new("filter-menu-1000", Small, Dark, instant, async w => { await Select(w, "HK416D"); await Open(w, "FilterRailButton"); });
        yield return new("selected-1180", new(1180, 760), Both, instant, w => Select(w, "LSPD SWAT"));
        yield return new("view-menu-1000", Small, Both, instant, w => Open(w, "DirectionButton"));
        Task Own(MainWindow w) { Widen(w, ListColumn.Name, 60); Widen(w, ListColumn.Type, 20); return Task.CompletedTask; }
        yield return new("view-widths-1180", new Size(1180, 760), Dark, instant, Own);
        yield return new("view-widths-detail-1180", new Size(1180, 760), Dark, instant, async w => { await Own(w); await Select(w, "LSPD SWAT"); });
        foreach (var by in new[] { -250, 0, 200 })
            yield return new($"view-widths-drag-{by}", new Size(1300, 400), Dark, instant, w => { var line = w.Find<ColumnsPanel>("HeaderLine")!.Bounds.Width; w.Model.Columns.Drag(ListColumn.Type, by, w.Model.Columns.Measure(line), ColumnsPanel.ContentWidths(w, w.Model.Columns), line); return Task.CompletedTask; });
        yield return new("view-widths-wide-detail-1300", new Size(1300, 760), Dark, instant, async w => { await Own(w); await Select(w, "LSPD SWAT"); w.Model.Columns.ResizeDetail(480, 1300); });
        yield return new("view-widths-1440", Large, Both, instant, w => { Widen(w, ListColumn.Name, 110); Widen(w, ListColumn.Type, -30); Widen(w, ListColumn.Status, 20); return Task.CompletedTask; });
        yield return new("view-narrowest-1000", Small, Both, instant, w =>
        {
            foreach (var column in new[] { ListColumn.Name, ListColumn.Type, ListColumn.Size, ListColumn.Status }) Widen(w, column, -400);
            return Task.CompletedTask;
        });
        yield return new("view-squeezed-1000", Small, Both, instant, w =>
        {
            w.Model.Columns.Load(new Dictionary<string, double> { ["name"] = 700, ["type"] = 200, ["size"] = 90, ["status"] = 160 });
            return Task.CompletedTask;
        });
        yield return new("view-separator-1000", Small, Both, instant, async w =>
        {
            var splitter = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(w).OfType<ColumnSplitter>().First();
            var at = splitter.TranslatePoint(new Point(4, 15), w)!.Value;
            w.MouseMove(at);
            w.MouseDown(at, MouseButton.Left);
            w.MouseMove(at.WithX(at.X + 30));
            await Headless.Settle();
        });
        yield return new("conflict-filename-1000", Small, Light, instant, w => Select(w, "Gunfighter AI"));
        yield return new("conflict-paths-1440", Large, Dark, instant, async w =>
        {
            await Select(w, "FBI HRT");
            w.Model.Detail!.Conflicts[0].ShowItems = true;
        });
        async Task ShowFiles(MainWindow w) { await Select(w, "LSPD SWAT"); w.Model.Detail!.Conflicts[0].ShowItems = true; await Headless.Settle(); }
        yield return new("conflict-same-1440", Large, Both, instant, w => Select(w, "LSPD SWAT"), Adjust: s => MainViewModelTests.Compared(s, 0, 0, 12));
        yield return new("conflict-same-by-hand-1000", Small, Both, instant, w => Select(w, "LSPD SWAT"), Adjust: s => MainViewModelTests.Compared(s, 0, 0, 12, foreign: true));
        yield return new("conflict-mixed-1440", Large, Both, instant, ShowFiles, Adjust: s => MainViewModelTests.Compared(s, 3, 2, 7));
        yield return new("conflict-foreign-1440", Large, Light, instant, w => Select(w, "激光与"));
        yield return new("detail-map-1440", Large, Light, instant, w => Select(w, "Forest House"));
        yield return new("detail-voice-1440", Large, Light, instant, w => Select(w, "Judge 中文"));
        yield return new("detail-long-name-1000", Small, Dark, instant, w => Select(w, "多地形"));
        yield return new("multi-1000", Small, Both, instant, w => Select(w, "MK18", "HK416D", "MP5SD6", "Benelli"));
        yield return new("focus-1000", Small, Both, instant, async w =>
        {
            await Select(w, "HK416D");
            w.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            await Headless.Settle();
        });
        yield return new("reorder-menu-1000", Small, Light, instant, async w => { await Select(w, "HK416D"); await Open(w, "DirectionButton"); });
        yield return new("search-1000", Small, Dark, instant, w => { w.Model.SearchText = "ai"; return Task.CompletedTask; });
        yield return new("search-none-1000", Small, Both, instant, w => { w.Model.SearchText = "suppressor"; return Task.CompletedTask; });
        yield return new("filter-pending-1000", Small, Light, instant, w => { w.Model.Filter = ModFilter.NotApplied; return Task.CompletedTask; });
        static Contracts.ManagerState Covers(Contracts.ManagerState state) => state with { Mods = [.. state.Mods.Select(m => m.Mod.Name.StartsWith("Night Rail", StringComparison.Ordinal) ? m with { Overrides = ["HK416D 高精度模型", "MK18 CQBR 重制"] } : m)] };
        yield return new("import-covers-1000", Small, Both, instant, w => Drop(w, "Night Rail.zip"), Adjust: Covers);
        yield return new("import-covers-open-1000", Small, Light, instant, async w => { await Drop(w, "Night Rail.zip"); w.Model.NoticesExpanded = true; await Headless.Settle(); }, Adjust: Covers);
        yield return new("notices-1000", Small, Both, instant, w => { w.Model.NoticesExpanded = true; return Task.CompletedTask; });
        yield return new("applied-1440", Large, Dark, instant, async w =>
        {
            w.Model.DismissAllNoticesCommand.Execute(null);
            _ = w.Model.ApplyCommand.ExecuteAsync(null);
            await Headless.WaitFor(() => !w.Model.HasPending, "applied");
        });
        yield return new("busy-1000", Small, Both, instant with { WorkDuration = TimeSpan.FromSeconds(4) }, async w =>
        {
            _ = w.Model.ApplyCommand.ExecuteAsync(null);
            await Headless.WaitFor(() => w.Model is { IsBusy: true, BusyIndeterminate: false } && w.Model.BusyValue > 12, "progress");
        });
        yield return new("empty-1000", Small, Both, instant with { EmptyLibrary = true });
        yield return new("empty-offer-1000", Small, Both, instant with { EmptyLibrary = true }, Adjust: s => s with { HandPlaced = 3 });
        yield return new("nogame-1000", Small, Both, instant with { GameFound = false, EmptyLibrary = true });
        yield return new("loading-1000", Small, Dark, instant with { StartDelay = TimeSpan.FromSeconds(1) }, WaitForStart: false);
        yield return new("dropfiles-1000", Small, Both, instant, w => { w.Find<Border>("DropOverlay")!.IsVisible = true; return Task.CompletedTask; });
        yield return new("dragrow-1000", Small, Dark, instant, async w =>
        {
            await Select(w, "HK416D", "Glock");
            var from = RowPoint(w, 1);
            w.MouseDown(from, MouseButton.Left);
            w.MouseMove(from.WithY(from.Y + 40));
            w.MouseMove(from.WithY(from.Y + 150));
        });
        yield return new("scale125-1000", Small, Light, instant, w => Select(w, "Tactical Gunfire"), 1.25);
        yield return new("scale150-1000", Small, Dark, instant, w => Select(w, "Tactical Gunfire"), 1.5);
        yield return new("groups-open-1000", Small, Both, instant, async w => { await Select(w, "HK416D"); await Open(w, "GroupsButton"); });
        yield return new("groups-one-1000", Small, Light, instant with { Groups = 1 });
        yield return new("groups-30-1000", Small, Both, instant with { Groups = 30, FillerMods = 60 }, async w =>
        {
            w.Model.ToggleGroupFilter(w.Model.Groups[1]);
            await Headless.Settle();
        });
        yield return new("groups-none-1000", Small, Both, instant with { Groups = 0 });
        yield return new("group-shown-1000", Small, Both, instant, async w =>
        {
            w.Model.ToggleGroupFilter(w.Model.Groups[1]);
            await Select(w, "HK416D");
        });
        yield return new("group-shown-1440", Large, Both, instant, async w =>
        {
            w.Model.ToggleGroupFilter(w.Model.Groups[1]);
            Tagged(w, "枪械", "常用");
            await Headless.Settle();
        });
        // The longest names that can be typed, and an icon that says what it is
        yield return new("group-shown-long-1000", Small, Both, instant, async w =>
        {
            w.Model.ToggleGroupFilter(w.Model.Groups[1]);
            Tagged(w, "枪械", "常用");
            await Select(w, "HK416D");
            var at = w.Find<Button>("SettingsButton")!;
            ToolTip.SetIsOpen(at, true);
            await Headless.Settle();
            await Task.Delay(400);
            await Headless.Settle();
        }, Adjust: s => s with { Groups = [.. s.Groups.Select(g => g with { Group = g.Group with { Name = string.Concat(Enumerable.Repeat("周末一起玩的武器和外观", 3))[..30] } })] });
        yield return new("group-menu-1000", Small, Both, instant, async w =>
        {
            await Select(w, "HK416D");
            await RightClick(w, 1, openGroups: true);
        });
        yield return new("group-menu-30-1000", Small, Dark, instant with { Groups = 30 }, async w =>
        {
            await Select(w, "HK416D");
            await RightClick(w, 1, openGroups: true);
        });
        yield return new("group-multi-1000", Small, Light, instant, async w =>
        {
            await Select(w, "MK18", "HK416D", "MP5SD6");
            await Open(w, "MultiGroupButton");
        });
        yield return new("group-detail-menu-1000", Small, Dark, instant, async w =>
        {
            await Select(w, "HK416D");
            await Open(w, "DetailGroupButton");
        });
        yield return new("update-1000", Small, Both, instant, w => Select(w, "MK18"));
        yield return new("update-1440", Large, Both, instant, w => Select(w, "MK18"));
        yield return new("update-and-conflict-1000", Small, Both, instant, w => Select(w, "Gunfighter AI"));
        yield return new("update-maybe-1440", Large, Both, instant, w => Select(w, "真实枪声"));
        yield return new("update-gone-1440", Large, Light, instant, w => Select(w, "Hotel"));
        yield return new("update-unknown-file-1440", Large, Dark, instant, w => Select(w, "中文字体"));
        yield return new("update-unlinked-1440", Large, Light, instant, w => Select(w, "简洁 HUD"));
        yield return new("update-never-checked-1440", Large, Dark, instant with { Offline = true }, w => Select(w, "MK18"));
        yield return new("update-filter-1000", Small, Both, instant, w => { w.Model.Filter = ModFilter.Updates; return Task.CompletedTask; });
        yield return new("update-checked-1000", Small, Dark, instant, w => w.Model.CheckUpdatesCommand.ExecuteAsync(null));
        yield return new("update-offline-1000", Small, Light, instant with { Offline = true }, w => w.Model.CheckUpdatesCommand.ExecuteAsync(null));
        yield return new("import-menu-1000", Small, Both, instant, w => Open(w, "ImportMenuButton"));
        yield return new("more-menu-1000", Small, Dark, instant, w => Open(w, "MoreButton"));
        var changed = instant with { GameFilesChanged = true };
        yield return new("gamefiles-1000", Small, Both, changed);
        yield return new("gamefiles-1440", Large, Light, changed);
        yield return new("gamefiles-open-1000", Small, Both, changed, w => { w.Model.Notices[0].Links[0].Command.Execute(null); return Task.CompletedTask; });
        yield return new("gamefiles-only-1000", Small, Dark, changed, w =>
        {
            foreach (var other in w.Model.Notices.Skip(1).ToList()) other.DismissCommand.Execute(null);
            w.Model.Notices[0].Links[0].Command.Execute(null);
            return Task.CompletedTask;
        });
        static Contracts.ManagerState WithVortex(Contracts.ManagerState s) => s with { Environment = s.Environment with { Findings = [.. s.Environment.Findings, new(Contracts.EnvironmentFindingKind.VortexManaged, Contracts.IssueSeverity.Warning, "", ["vortex.deployment.json"])] } };
        yield return new("vortex-1000", Small, Both, instant, Adjust: WithVortex);
        yield return new("vortex-1440", Large, Both, instant, w => Select(w, "LSPD SWAT"), Adjust: WithVortex);
        yield return new("vortex-empty-1000", Small, Light, instant, Adjust: s => WithVortex(s) with { Mods = [] });
        yield return new("unreachable-1000", Small, Both, instant with { GameUnreachable = true }, w => Select(w, "HK416D"));
        yield return new("unreachable-1440", Large, Dark, instant with { GameUnreachable = true }, w => { w.Model.DismissAllNoticesCommand.Execute(null); return Task.CompletedTask; });
        yield return new("reset-menu-1000", Small, Dark, instant, w => Open(w, "MoreButton"));
        DemoOptions Scripts(DemoUe4ss kind) => instant with { Ue4ss = kind };
        yield return new("ue4ss-missing-1000", Small, Both, Scripts(DemoUe4ss.Missing), w => Select(w, "击杀提示"));
        yield return new("ue4ss-missing-1440", Large, Both, Scripts(DemoUe4ss.Missing), w => Select(w, "RPG-7"));
        yield return new("ue4ss-filter-1000", Small, Light, Scripts(DemoUe4ss.Missing), w => { w.Model.ShowBlockedCommand.Execute(null); return Task.CompletedTask; });
        yield return new("ue4ss-arrived-1000", Small, Dark, Scripts(DemoUe4ss.Missing), async w => { await Drop(w, "UE4SS_v4.0.0.zip"); await Select(w, "击杀提示"); });
        yield return new("ue4ss-ready-1440", Large, Both, Scripts(DemoUe4ss.Ready), w => Select(w, "弹道与"));
        yield return new("ue4ss-settings-1440", Large, Both, Scripts(DemoUe4ss.Ready), w => Select(w, "击杀提示"), Adjust: s => Ue4ssTests.WithSettings(s, new(Contracts.Ue4ssSettingsUse.Covered, "弹道与穿透修正", false)));
        yield return new("ue4ss-stored-1440", Large, Both, Scripts(DemoUe4ss.Ready), w => Select(w, "安静开门"));
        yield return new("ue4ss-stored-1000", Small, Dark, Scripts(DemoUe4ss.Ready), async w =>
        {
            await Select(w, "安静开门");
            w.Find<Control>("StoredPanel")!.BringIntoView();
            await Headless.Settle();
        });
        yield return new("ue4ss-folder-taken-1000", Small, Both, Scripts(DemoUe4ss.Ready), w => Select(w, "队友 CQB"));
        yield return new("ue4ss-reimport-1440", Large, Both, Scripts(DemoUe4ss.Ready), async w =>
        {
            w.Model.Rows.First(r => IsCalled(r.Name, "自由视角")).IsEnabled = true;
            await Select(w, "自由视角");
        });
        yield return new("ue4ss-by-hand-1440", Large, Both, Scripts(DemoUe4ss.ByHand), w => Select(w, "RPG-7"));
        yield return new("ue4ss-broken-1000", Small, Both, Scripts(DemoUe4ss.Broken), w => Select(w, "击杀提示"));
        yield return new("ue4ss-broken-alone-1000", Small, Light, Scripts(DemoUe4ss.BrokenAlone), w => Select(w, "击杀提示"));
        DemoOptions Sounds(DemoTool kind, DemoUe4ss scripts = DemoUe4ss.NoScripts) => instant with { Ronbank = kind, Ue4ss = scripts };
        // The other notices of the demo would stand in front.
        Task Quiet(MainWindow w, string name)
        {
            foreach (var other in w.Model.Notices.Where(n => n.Links.All(l => l.Command != w.Model.DownloadRonbankCommand && l.Command != w.Model.DownloadReShadeCommand)).ToList()) other.DismissCommand.Execute(null);
            return Select(w, name);
        }
        yield return new("ronbank-missing-1000", Small, Both, Sounds(DemoTool.Missing), w => Quiet(w, "M110 狙击"));
        yield return new("ronbank-missing-1440", Large, Both, Sounds(DemoTool.Missing), w => Quiet(w, "M110 狙击"));
        yield return new("ronbank-both-1000", Small, Both, Sounds(DemoTool.Missing, DemoUe4ss.Missing), w => Quiet(w, "击杀提示"));
        yield return new("ronbank-both-open-1000", Small, Dark, Sounds(DemoTool.Missing, DemoUe4ss.Missing), w => { w.Model.NoticesExpanded = true; return Select(w, "M110 狙击"); });
        yield return new("ronbank-arrived-1000", Small, Light, Sounds(DemoTool.Missing), async w => { await w.Model.DownloadRonbankCommand.ExecuteAsync(null); await Select(w, "M110 狙击"); });
        yield return new("ronbank-installed-1000", Small, Light, Sounds(DemoTool.Installed), w => Select(w, "M110 狙击"));
        yield return new("ronbank-by-hand-1000", Small, Light, Sounds(DemoTool.ByHand), w => Select(w, "M110 狙击"));
        yield return new("ronbank-other-tool-1000", Small, Both, Sounds(DemoTool.OtherTool), w => Select(w, "M110 狙击"));
        DemoOptions Pictures(DemoTool kind) => instant with { ReShade = kind };
        var three = instant with { ReShade = DemoTool.Missing, Ronbank = DemoTool.Missing, Ue4ss = DemoUe4ss.Missing };
        yield return new("reshade-missing-1000", Small, Both, Pictures(DemoTool.Missing), w => Quiet(w, "电影感"));
        yield return new("reshade-missing-1440", Large, Both, Pictures(DemoTool.Missing), w => Quiet(w, "电影感"));
        yield return new("reshade-three-1000", Small, Both, three, w => Quiet(w, "击杀提示"));
        yield return new("reshade-three-1440", Large, Light, three, w => Quiet(w, "击杀提示"));
        yield return new("reshade-three-open-1000", Small, Both, three, w => { w.Model.NoticesExpanded = true; return Select(w, "电影感"); });
        yield return new("reshade-arrived-1000", Small, Light, Pictures(DemoTool.Missing), async w => { await w.Model.DownloadReShadeCommand.ExecuteAsync(null); await Select(w, "电影感"); });
        yield return new("reshade-installed-1000", Small, Both, Pictures(DemoTool.Installed), w => Select(w, "电影感"));
        yield return new("reshade-installed-1440", Large, Both, Pictures(DemoTool.Installed), w => Select(w, "电影感"));
        yield return new("reshade-gaps-1000", Small, Both, Pictures(DemoTool.Installed), w => Select(w, "夜间突袭"));
        yield return new("reshade-gaps-open-1440", Large, Both, Pictures(DemoTool.Installed), async w => { await Select(w, "夜间突袭"); w.Model.Detail!.ShowAllShaders = true; });
        yield return new("reshade-fetched-1000", Small, Light, Pictures(DemoTool.Installed), async w => { await w.Model.DownloadShadersCommand.ExecuteAsync(null); await Select(w, "夜间突袭"); });
        async Task NewDefault(MainWindow w)
        {
            await w.Model.ApplyCommand.ExecuteAsync(null);
            await Select(w, "夜间突袭");
            await w.Model.MoveDownCommand.ExecuteAsync(null);
            await Select(w, "夜间突袭");
        }
        yield return new("reshade-new-default-1000", Small, Both, Pictures(DemoTool.Installed), w => NewDefault(w));
        yield return new("reshade-new-default-1440", Large, Both, Pictures(DemoTool.Installed), w => NewDefault(w));
        yield return new("reshade-new-default-long-1000", Small, Light, Pictures(DemoTool.Installed), w => NewDefault(w),
            Adjust: s => s.Preview.NextPreset is null ? s : s with { Preview = s.Preview with { NextPreset = "Ultra Realistic Body Cam Look for Night Missions, Version 3 (performance).ini" } });
        yield return new("reshade-by-hand-1000", Small, Light, Pictures(DemoTool.ByHand), w => Select(w, "电影感"));
        yield return new("reshade-other-tool-1000", Small, Both, Pictures(DemoTool.OtherTool), w => Select(w, "电影感"));
        yield return new("export-menu-1000", Small, Both, Sounds(DemoTool.Installed), async w => { await Select(w, "HK416D"); await RightClick(w, 1, openGroups: false); });
        var release = new Contracts.ProgramRelease("0.7.1", Contracts.Language.IsEnglish ? "Fixes two problems with importing." : "修了两个导入的问题。");
        yield return new("about-update-found-1000", Small, Both, instant, Updates: new UpdateTests.FakeUpdates { IsCheckDue = false, Available = release });
        yield return new("about-update-ready-1000", Small, Light, instant, Updates: new UpdateTests.FakeUpdates { IsCheckDue = false, Ready = release });
        var formatted = new Contracts.ProgramRelease("9.9.9", Contracts.Language.IsEnglish ? "## Fixed\n- A **new version** without a Nexus number is asked about\n- Patches are recognised by their name\n\n## Changed\n- Patches follow the priority like every other mod" : "## 修复\n- 没有 Nexus 编号的**新版本**会问你是不是更新\n- 能按名字认出补丁\n\n## 改动\n- 补丁和别的 Mod 一样看优先级，排在原 Mod 之下时会提醒");
        yield return new("notes-strip-1000", Small, Both, instant, w => { w.Model.NoticesExpanded = true; return Task.CompletedTask; }, Updates: new UpdateTests.FakeUpdates { IsCheckDue = false, Available = formatted, JustInstalled = formatted });
        yield return new("notes-window-1000", Small, Both, instant, async w => { _ = w.Model.InstallUpdateCommand.ExecuteAsync(null); await Headless.WaitFor(() => w.OwnedWindows.Count > 0, "window"); }, Dialog: true, Updates: new UpdateTests.FakeUpdates { IsCheckDue = false, Available = formatted });
        yield return new("about-menu-1000", Small, Both, instant, w => Open(w, "MoreButton"));
        yield return new("about-window-1000", Small, Both, instant, async w => { _ = w.Model.OpenAboutCommand.ExecuteAsync(null); await Headless.WaitFor(() => w.OwnedWindows.Count > 0, "window"); }, Dialog: true);
        async Task Health(MainWindow w) { _ = w.Model.OpenHealthCommand.ExecuteAsync(null); await Headless.WaitFor(() => w.OwnedWindows is [Dialogs.Health.HealthWindow { DataContext: Dialogs.Health.HealthViewModel { HasReport: true } }], "report"); }
        yield return new("health-good-1000", Small, Both, instant, Health, Dialog: true);
        yield return new("health-bad-below-1000", Small, Both, Scripts(DemoUe4ss.Missing) with { Unwell = true }, async w =>
        {
            await Health(w);
            w.OwnedWindows[0].FindControl<ScrollViewer>("Body")!.ScrollToEnd();
        }, Dialog: true);
        yield return new("health-bad-1000", Small, Both, Scripts(DemoUe4ss.Missing) with { Unwell = true }, Health, Dialog: true);
        yield return new("skipped-1000", Small, Both, instant, w => Select(w, "Forest House"), Adjust: ReviewTests.WithSkippedMap);
        yield return new("ue4ss-same-folder-1440", Large, Both, Scripts(DemoUe4ss.Ready), async w => { await Drop(w, "Kill Feed 脚本.zip"); await Select(w, "击杀提示"); }, Adjust: Ue4ssTests.WithSameFolder);
        yield return new("ue4ss-launch-1000", Small, Both, Scripts(DemoUe4ss.Missing), async w => { _ = w.Model.LaunchCommand.ExecuteAsync(null); await Headless.Settle(); }, Dialog: true);
        yield return new("many-1440", Large, Dark, instant with { FillerMods = 800 }, w => { w.Find<ListBox>("ModList")!.ScrollIntoView(500); return Task.CompletedTask; });

        // Three times as large, to see whether the small parts sit where they should (filter "close-").
        yield return new("close-list", Small, Both, instant, Scaling: 3);
        yield return new("close-detail", Small, Both, instant, w => Select(w, "FBI HRT"), 3);
        yield return new("close-notices", Small, Dark, instant, w => { w.Model.NoticesExpanded = true; return Select(w, "HK416D", "Glock"); }, 3);

        // Pictures for the download page (filter "page-"): sharper, and without the warnings of the demo.
        var page = new Size(1280, 800);
        Scene Page(string name, ThemeVariant[] themes, DemoOptions options, Func<MainWindow, Task> arrange) =>
            new("page-" + name, page, themes, options, w => { w.Model.DismissAllNoticesCommand.Execute(null); return arrange(w); }, 1.5);
        yield return Page("conflict", Dark, instant, w => Select(w, "LSPD SWAT"));
        yield return Page("update", Dark, instant, w => Select(w, "MK18"));
        yield return Page("groups", Dark, instant, w => { w.Model.ToggleGroupFilter(w.Model.Groups[1]); return Select(w, "HK416D"); });
        yield return Page("script", Light, Scripts(DemoUe4ss.Ready), w => Select(w, "弹道与"));
    }

    /// <summary>Drops a file and answers the dialogs with their main button.</summary>
    private static async Task Drop(MainWindow window, string file)
    {
        var import = window.Model.ImportPathsAsync([$"/{file}"]);
        await Headless.WaitFor(() =>
        {
            foreach (var dialog in window.OwnedWindows.ToList()) dialog.Close(true);
            return import.IsCompleted;
        }, "import");
    }

    public static Point RowPoint(MainWindow window, int index)
    {
        var row = window.Find<ListBox>("ModList")!.ContainerFromIndex(index)!;
        return row.TranslatePoint(new Point(16, row.Bounds.Height / 2), window)!.Value;
    }

    /// <summary>On the name of a row, wherever the list begins.</summary>
    public static Point OnName(MainWindow window, int index)
    {
        var point = RowPoint(window, index);
        return point.WithX(point.X + 110);
    }

    internal static async Task Open(MainWindow window, string button)
    {
        var target = window.Find<Button>(button)!;
        if (target.Flyout is { } flyout) flyout.ShowAt(target);
        else target.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Headless.Settle();
    }

    internal static async Task RightClick(MainWindow window, int row, bool openGroups)
    {
        var point = OnName(window, row);
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        await Headless.Settle();
        if (openGroups) window.Find<MenuItem>("GroupMenu")!.IsSubMenuOpen = true;
        await Headless.Settle();
    }

    private static readonly Lazy<Dictionary<string, string>> English = new(() =>
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(typeof(Contracts.Language).Assembly.GetManifestResourceStream("en.App")!)!);

    /// <summary>The scenes name the mods by a part of the Chinese name, also when the picture is English.</summary>
    internal static bool IsCalled(string shown, string part) =>
        shown.Contains(part) || Contracts.Language.IsEnglish && English.Value.Any(t => t.Value == shown && t.Key.Contains(part));

    private static async Task Select(MainWindow window, params string[] names)
    {
        var model = window.Model;
        using (model.Selection.BatchUpdate())
        {
            model.Selection.Clear();
            foreach (var name in names) model.Selection.Select(model.Rows.IndexOf(model.Rows.First(r => IsCalled(r.Name, name))));
        }
        window.Find<ListBox>("ModList")!.ScrollIntoView(model.Selection.SelectedIndex);
        await Headless.Settle();
    }

    public static int Run(string folder, string? filter)
    {
        Directory.CreateDirectory(folder);
        using var session = HeadlessUnitTestSession.StartNew(typeof(Headless));
        session.Dispatch(async () => { await RenderAll(folder, filter); return true; }, CancellationToken.None).GetAwaiter().GetResult();
        return 0;
    }

    private static async Task RenderAll(string folder, string? filter)
    {
        foreach (var scene in Scenes())
        {
            if (filter is not null && !scene.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var theme in scene.Themes)
            {
                Application.Current!.RequestedThemeVariant = theme;
                RonMods.Contracts.IModManager manager = scene.Adjust is { } adjust ? new HookedManager(scene.Options) { Adjust = adjust } : new DemoManager(scene.Options);
                var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener(), updates: scene.Updates) { Width = scene.Size.Width, Height = scene.Size.Height };
                window.Show();
                window.SetRenderScaling(scene.Scaling);
                if (scene.WaitForStart) await Headless.WaitFor(() => window.Model.State is not null, "start");
                if (scene.Arrange is not null) await scene.Arrange(window);
                await Headless.Settle();
                var file = Path.Combine(folder, $"{scene.Name}.{(theme == ThemeVariant.Dark ? "dark" : "light")}.png");
                using (var frame = (scene.Dialog ? (Window)window.OwnedWindows.Single() : window).CaptureRenderedFrame() ?? throw new InvalidOperationException("nothing was rendered"))
                    frame.Save(file, PngBitmapEncoderOptions.Default);
                Console.WriteLine($"{Path.GetFileName(file),-40} {window.ClientSize.Width:0}x{window.ClientSize.Height:0}");
                if (theme == scene.Themes[0]) RonMods.Tests.Shared.EnglishCheck.Report(scene.Name, scene.Dialog ? window.OwnedWindows.Single() : window);
                window.Model.Dispose();
                foreach (var dialog in window.OwnedWindows.ToList()) dialog.Close();
                window.Hide();
            }
        }
    }
}
