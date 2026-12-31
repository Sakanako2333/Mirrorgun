using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RonMods.Dialogs.About;
using RonMods.Dialogs.Apply;
using RonMods.Dialogs.Common;
using RonMods.Dialogs.Findings;
using RonMods.Dialogs.Health;
using RonMods.Dialogs.Import;
using RonMods.Dialogs.Nexus;
using RonMods.Dialogs.Packs;
using RonMods.Dialogs.Reset;
using RonMods.Dialogs.Settings;
using RonMods.Dialogs.Shell;
using GroupRow = RonMods.Dialogs.Apply.GroupRow;

namespace RonMods.Dialogs.Tests;

/// <summary>
/// Renders every dialog in its main states to PNG files, in the dark and the light theme, at 150 % scaling.
/// Run with: tools/dev.sh dialogs run tests/RonMods.Dialogs.Tests --gallery &lt;folder&gt; [name filter]
/// </summary>
internal static class Gallery
{
    private const double Scaling = 1.5;
    private static readonly Size OwnerSize = new(1000, 640);

    /// <param name="WorkArea">Simulated screen work area in DIPs; null = the owner window's size.</param>
    private sealed record Scene(string Name, Func<DialogWindow> Create, Func<DialogWindow, Task>? Arrange = null, Size? WorkArea = null);

    public static int Run(string folder, string? filter)
    {
        Directory.CreateDirectory(folder);
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestApp));
        var failures = session.Dispatch(() => RenderAll(folder, filter), CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine(failures == 0 ? "gallery: all dialogs fit and keep their buttons visible" : $"gallery: {failures} problem(s), see above");
        return failures == 0 ? 0 : 1;
    }

    private static IEnumerable<Scene> Scenes()
    {
        yield return new Scene("import-simple", () => Import(Samples.Simple()));
        yield return new Scene("import-version-required", () => Import(Samples.TwoVersions()));
        yield return new Scene("import-version-chosen", () => Import(Samples.TwoVersions()),
            async w => { var g = (SingleChoiceGroupViewModel)Model(w).Groups[0]; g.SelectedOption = g.Options[1]; await Settle(); });
        yield return new Scene("import-collection", () => Import(Samples.Collection()),
            async w => { var g = (MultiChoiceGroupViewModel)Model(w).Groups[0]; g.Toggle(g.Options[1]); g.Toggle(g.Options[4]); await Settle(); });
        yield return new Scene("import-beside-refused", () => Import(Samples.BesideRefused()));
        yield return new Scene("import-voice", () => Import(Samples.LooseVoices()));
        yield return new Scene("import-voice-open", () => Import(Samples.LooseVoices(withSuggestions: false)));
        yield return new Scene("import-voice-invalid", () => Import(Samples.LooseVoices(withSuggestions: false)),
            async w => { Model(w).VoiceQuestions[0].Folder = "SWAT:Judge?"; await Settle(); });
        yield return new Scene("import-issues", () => Import(Samples.WithIssues()),
            async w => { Model(w).Issues[0].IsExpanded = true; await Settle(); });
        yield return new Scene("import-blocked", () => Import(Samples.Blocked()));
        yield return new Scene("import-nothing-installable", () => Import(Samples.OnlyUe4ss()));
        yield return new Scene("import-update-existing", () => Import(Samples.Simple(), Samples.Mod("Gunfighter Sounds", "2.0")));
        yield return new Scene("import-guessed-versions", () => Import(ImportViewModelTests.Guessed()),
            async w => { var g = (MultiChoiceGroupViewModel)Model(w).Groups[0]; g.Toggle(g.Options[1]); await Settle(); });
        var (voices, asPatch) = ImportViewModelTests.Languages();
        yield return new Scene("import-said-patch-languages", () => new ImportWindow(new ImportViewModel(voices, Samples.Mod("Voices", "0.9"), patchVariants: asPatch)),
            async w => { Model(w).AddAsPatch = true; await Settle(); });
        yield return new Scene("import-update-chosen", () => Import(Samples.Simple(), Samples.Mod("Gunfighter Sounds", "2.0")),
            async w => { Model(w).ReplaceExisting = true; await Settle(); });
        var found = Samples.Mod("Gunfighter Sounds", "2.0");
        yield return new Scene("import-patch", () => new ImportWindow(new ImportViewModel(Samples.UpdatePack(), patchFor: Samples.UpdatePackIsFor())));
        yield return new Scene("import-other-file", () => new ImportWindow(new ImportViewModel(Samples.Simple(), Samples.Mod("Gunfighter Voices", "2.0"), relation: RonMods.Contracts.ExistingRelation.OtherFileOfPage)));
        yield return new Scene("import-not-recognised", () => new ImportWindow(new ImportViewModel(Samples.Simple(), library: [Samples.Mod("Loading Screens HD", "1.4"), Samples.Mod("SpectateDirector v1.1.1", "1.1.1")])));
        yield return new Scene("import-not-recognised-more", () => new ImportWindow(new ImportViewModel(Samples.Simple(), library: [Samples.Mod("Loading Screens HD", "1.4"), Samples.Mod("SpectateDirector v1.1.1", "1.1.1")])),
            async w => { Model(w).ShowMoreCommand.Execute(null); await Settle(); });
        RonMods.Contracts.ModPackage[] many = [Samples.Mod("German SEK Black", "2.3"), .. Enumerable.Range(1, 60).Select(i => Samples.Mod($"Some other mod {i}", "1.0")), Samples.Mod("ANSUR II 95 Muscle Body", "1.5")];
        ImportViewModel Patch() => new(Samples.Simple() with { SuggestedName = "German SEK Black - Darker Patch" }, many[0], relation: RonMods.Contracts.ExistingRelation.PatchedByThis, library: many);
        yield return new Scene("import-patch-library", () => new ImportWindow(Patch()));
        yield return new Scene("import-patch-search", () => new ImportWindow(Patch()), async w => { Model(w).PatchSearch = "ansur"; Model(w).VisiblePatchTargets[^1].IsPicked = true; await Settle(); });
        yield return new Scene("import-choose-target", () => new ImportWindow(new ImportViewModel(Samples.Simple(), Samples.Mod("Loading Screens HD", "1.4"), candidates: [Samples.Mod("Loading Screens 4K", "1.3"), Samples.Mod("Loading Screens Ultrawide with a very long name that does not fit into one line of this window", "1.3")])));
        yield return new Scene("import-late-match", () => new ImportWindow(new ImportViewModel(Samples.Simple(), Samples.Mod("Gunfighter Pack", "1.0"), findExisting: () => found)),
            async w => { Model(w).ImportCommand.Execute(null); await Settle(); });
        yield return new Scene("import-add-as-new", () => Import(Samples.Simple(), Samples.Mod("Gunfighter Sounds", "2.0")),
            async w => { Model(w).AddAsNew = true; await Settle(); });
        yield return new Scene("import-keep-others", () => Import(Samples.TwoVersions()),
            async w => { var g = (SingleChoiceGroupViewModel)Model(w).Groups[0]; g.SelectedOption = g.Options[0]; await Settle(); });
        yield return new Scene("import-stress", () => Import(Samples.Stress()));
        yield return new Scene("import-stress-small-screen", () => Import(Samples.Stress()), null, new Size(667, 427));
        yield return new Scene("import-none-and-exclusive", () => Import(Samples.OptionalAlternatives()),
            async w => { var g = (SingleChoiceGroupViewModel)Model(w).Groups[0]; g.SelectedOption = g.Options[0]; await Settle(); });
        yield return new Scene("pack-import", () => new PackImportWindow(new PackImportViewModel(Samples.Pack(), "周末联机", true, Samples.ProfileNameRule)));
        yield return new Scene("pack-name-taken", () => new PackImportWindow(new PackImportViewModel(Samples.Pack(), "默认", true, Samples.ProfileNameRule)));
        yield return new Scene("pack-200", () => new PackImportWindow(new PackImportViewModel(Samples.BigPack(), "全部武器", false, Samples.ProfileNameRule)));
        yield return new Scene("pack-small-screen", () => new PackImportWindow(new PackImportViewModel(Samples.Pack(), "周末联机", true, Samples.ProfileNameRule)), null, new Size(667, 427));
        yield return new Scene("nexus-new", () => new NexusModWindow(new NexusModViewModel(Samples.Lookup(), [])));
        yield return new Scene("nexus-new-linkable", () => new NexusModWindow(new NexusModViewModel(Samples.Lookup(), [Samples.Mod("简洁 HUD")])));
        yield return new Scene("nexus-same-name", () => new NexusModWindow(new NexusModViewModel(Samples.Lookup(), [Samples.Mod("Bomb Vest Suspects")])));
        yield return new Scene("nexus-in-library", () => new NexusModWindow(new NexusModViewModel(Samples.Lookup(LinkedMod()), [])));
        yield return new Scene("nexus-hidden", () => new NexusModWindow(new NexusModViewModel(Samples.Lookup(available: false), [])));
        yield return new Scene("nexus-long-small-screen", () => new NexusModWindow(new NexusModViewModel(Samples.Lookup(summary: string.Concat(Enumerable.Repeat("A very long summary that somebody pasted from the description page. ", 20))), [Samples.Mod("简洁 HUD")])), null, new Size(667, 427));
        yield return new Scene("filelist-simple", () => new FileListWindow(new ImportViewModel(Samples.WithIssues()).CreateFileList()));
        yield return new Scene("filelist-3000", () => new FileListWindow(new ImportViewModel(Samples.Stress()).CreateFileList()));
        yield return new Scene("import-script", () => Import(SamplesUe4ss.Mixed()));
        yield return new Scene("import-script-bundled", () => new ImportWindow(new ImportViewModel(SamplesUe4ss.Mixed(SamplesUe4ss.Loader("4.0.0")), canUseBundledLoader: true)));
        yield return new Scene("import-script-bundled-unknown", () => new ImportWindow(new ImportViewModel(SamplesUe4ss.Mixed(SamplesUe4ss.Loader(null)), canUseBundledLoader: true)));
        yield return new Scene("import-ue4ss-new", () => Import(SamplesUe4ss.LoaderOnly()));
        yield return new Scene("import-ue4ss-replace", () => new ImportWindow(new ImportViewModel(SamplesUe4ss.LoaderOnly(), currentLoader: SamplesUe4ss.Installed("3.0.1"))));
        yield return new Scene("import-ue4ss-unknown", () => new ImportWindow(new ImportViewModel(SamplesUe4ss.LoaderOnly(null), currentLoader: SamplesUe4ss.Installed("4.0.0"))));
        yield return new Scene("import-ue4ss-wrong", () => Import(SamplesUe4ss.WrongPackage()));
        yield return new Scene("filelist-ue4ss", () => new FileListWindow(new ImportViewModel(SamplesUe4ss.LoaderOnly()).CreateFileList()));
        yield return new Scene("pack-code", () => new PackImportWindow(new PackImportViewModel(SamplesUe4ss.Pack(), "周末联机", true, Samples.ProfileNameRule)),
            w => ShowSection(w, "TrustNoteText"));
        yield return new Scene("pack-code-not-enabled", () => new PackImportWindow(new PackImportViewModel(SamplesUe4ss.Pack(), "周末联机", false, Samples.ProfileNameRule)),
            w => ShowSection(w, "TrustNoteText"));
        yield return new Scene("apply-ue4ss", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(SamplesUe4ss.Preview())),
            async w => { ((ApplyPreviewViewModel)w.DataContext!).Rows.OfType<NoticeRow>().Last().Notice.IsExpanded = true; await Settle(); });
        yield return new Scene("settings-ue4ss-missing", () => Ue4ssSettings(SamplesUe4ss.Status()), w => ShowSection(w, "Ue4ssSection"));
        yield return new Scene("settings-ue4ss-ready", () => Ue4ssSettings(SamplesUe4ss.Status(loader: SamplesUe4ss.Installed("4.0.0")), stored: true), w => ShowSection(w, "PlayerFilesSection"));
        yield return new Scene("settings-ue4ss-by-hand", () => Ue4ssSettings(SamplesUe4ss.Status(RonMods.Contracts.Ue4ssOwner.ByHand)), w => ShowSection(w, "Ue4ssSection"));
        yield return new Scene("settings-ue4ss-broken", () => Ue4ssSettings(SamplesUe4ss.Status(RonMods.Contracts.Ue4ssOwner.ByHand, null, RonMods.Contracts.Ue4ssProblem.BothLayouts)), w => ShowSection(w, "Ue4ssSection"));
        yield return new Scene("import-ronbank-new", () => new ImportWindow(SamplesRonbank.Import(known: true)));
        yield return new Scene("import-ronbank-replace", () => new ImportWindow(SamplesRonbank.Import(known: true, "0.0.9")));
        yield return new Scene("import-ronbank-unknown", () => new ImportWindow(SamplesRonbank.Import(known: false, "0.1.0", "0.1.1")));
        yield return new Scene("import-ronbank-trusted", () => new ImportWindow(SamplesRonbank.Import(known: false, "0.1.0", "0.1.1")), async w => { Model(w).Trust = true; await Settle(); });
        yield return new Scene("enable-question", () => new ConfirmWindow(new ConfirmViewModel("启用前先看一下",
            "“画质增强”、“自动瞄准修正”里的 version.dll、MyPlugin.dll 要放在游戏程序旁边才有用，但压缩包里没有写明放在哪个文件夹。放过去以后，游戏每次启动都会运行里面的代码。和它在同一个文件夹里、没有别的位置可放的文件也一起放。要装的在下面勾上；没有勾的不启用，一个文件都不装，下次启用时再问。\n\n“无人机”：dxgi.dll 这个文件名归 ReShade 用，装上会和它冲突。所以没有装进游戏，其他文件照常安装。没有它，Mod 可能不能正常使用；需要的话请按作者的说明手动安装。", "启用", false)
            { Option = "我信任它的来源", OptionNote = "管理器没有核对过里面的代码。要把 dll 放进游戏的，不勾选就不会启用。",
                Items = [new("“画质增强”：放到游戏程序旁边（Win64）", "version.dll"), new("“自动瞄准修正”：放到游戏程序旁边（Win64）", "MyPlugin.dll")] }));
        yield return new Scene("enable-question-one", () => new ConfirmWindow(new ConfirmViewModel("启用前先看一下",
            "“画质增强”里的 version.dll 要放在游戏程序旁边才有用，但压缩包里没有写明放在哪个文件夹。放过去以后，游戏每次启动都会运行里面的代码。和它在同一个文件夹里、没有别的位置可放的文件也一起放。放过去，整个 Mod 才会装；取消的话，这个 Mod 一个文件都不装，下次启用时再问。", "放到 Win64 并启用", false)
            { Option = "我信任它的来源", OptionNote = "管理器没有核对过里面的代码。要把 dll 放进游戏的，不勾选就不会启用。" }));
        yield return new Scene("remove-settings", () => new ConfirmWindow(new ConfirmViewModel("移除 Mod", "移除“安静开门”？\n文件会先从游戏目录移出，再从 Mod 库里删除。删除后不能恢复，以后要用得重新导入。\n\n这些文件会一起删掉（你改过的，或者 Mod 自己生成的）：\nQuietDoors\\Scripts\\config.lua\nQuietDoors\\state.txt", "移除", true)));
        yield return new Scene("remove-added-files", () => new ConfirmWindow(new ConfirmViewModel("移除 Mod", "“安静开门”在 Mod 库的文件夹里有 2 个文件是压缩包里没有的，可能是你自己放的：\n\ncolours\\mine.txt\n说明.txt\n\n移除会把它们一起删除，不能恢复。想留着的话，先点“取消”，把它们复制到别的地方再移除。", "移除并删除", true)));
        yield return new Scene("trust-dll", () => new ConfirmWindow(new ConfirmViewModel("信任这个来源吗？", "“NeoAI”会把 dll 放在游戏程序旁边，游戏每次启动都会运行里面的代码。它是从分组文件导入的，当时没有勾选信任。", "启用", false) { Option = "我信任它的来源", OptionNote = "管理器没有核对过里面的代码。不勾选就不会启用它。" }));
        yield return new Scene("import-dll", () => Import(Samples.WithDll()));
        yield return new Scene("import-ronbank-small-screen", () => new ImportWindow(SamplesRonbank.Import(known: false, "0.1.0", "0.1.1")), null, new Size(500, 427));
        yield return new Scene("import-ronbank-converter", () => Import(SamplesRonbank.Converter()));
        yield return new Scene("filelist-ronbank", () => new FileListWindow(SamplesRonbank.Import(known: true).CreateFileList()));
        yield return new Scene("apply-ronbank", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(SamplesRonbank.Preview())),
            async w => { var m = (ApplyPreviewViewModel)w.DataContext!; m.Rows.OfType<NoticeRow>().Last().Notice.IsExpanded = true; m.Toggle(m.Rows.OfType<GroupRow>().Last()); await Settle(); });
        foreach (var (name, status) in new (string, RonMods.Contracts.RonbankStatus)[]
        {
            ("missing", new(RonMods.Contracts.RonbankFound.None, null, 2)), ("ready", new(RonMods.Contracts.RonbankFound.None, SamplesRonbank.Installed(), 2)),
            ("by-hand", new(RonMods.Contracts.RonbankFound.ByHand, null, 2)), ("other-tool", new(RonMods.Contracts.RonbankFound.OtherTool, null, 2)),
        })
            yield return new Scene("settings-ronbank-" + name, () => new SettingsWindow(SamplesRonbank.Manager(status, stored: true), _ => Task.FromResult(true)), w => ShowSection(w, "PlayerFilesSection"));
        yield return new Scene("import-reshade-new", () => new ImportWindow(SamplesReShade.Import(known: true)));
        yield return new Scene("import-reshade-replace", () => new ImportWindow(SamplesReShade.Import(known: true, "6.8.0")));
        yield return new Scene("import-reshade-unknown", () => new ImportWindow(SamplesReShade.Import(known: false, "6.9.1", "7.0.0")));
        yield return new Scene("import-reshade-small-screen", () => new ImportWindow(SamplesReShade.Import(known: false, "6.9.1", "7.0.0")), null, new Size(500, 427));
        yield return new Scene("import-reshade-preset", () => Import(SamplesReShade.Look()));
        yield return new Scene("import-reshade-other-program", () => Import(SamplesReShade.OtherProgram()));
        yield return new Scene("filelist-reshade-preset", () => new FileListWindow(new ImportViewModel(SamplesReShade.Look()).CreateFileList()));
        yield return new Scene("apply-reshade", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(SamplesReShade.Preview())),
            async w => { var m = (ApplyPreviewViewModel)w.DataContext!; m.Rows.OfType<NoticeRow>().Last().Notice.IsExpanded = true; m.Toggle(m.Rows.OfType<GroupRow>().Last()); await Settle(); });
        yield return new Scene("apply-reshade-preset", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(new([], []) { NextPreset = "Cinematic Bright.ini" })));
        yield return new Scene("apply-reshade-preset-and-files", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(SamplesReShade.Preview() with { NextPreset = "Cinematic Bright.ini" })));
        foreach (var (name, status) in new (string, RonMods.Contracts.ReShadeStatus)[]
        {
            ("missing", new(RonMods.Contracts.ReShadeFound.None, null, 2, null)), ("ready", new(RonMods.Contracts.ReShadeFound.None, SamplesReShade.Installed(), 2, "a.ini")),
            ("old", new(RonMods.Contracts.ReShadeFound.Managed, SamplesReShade.Installed("6.8.0"), 2, "a.ini")),
            ("by-hand", new(RonMods.Contracts.ReShadeFound.ByHand, null, 2, null)), ("other-tool", new(RonMods.Contracts.ReShadeFound.OtherTool, null, 2, null)),
        })
            yield return new Scene("settings-reshade-" + name, () => new SettingsWindow(SamplesReShade.Manager(status), _ => Task.FromResult(true)), w => ShowSection(w, "PlayerFilesSection"));
        yield return new Scene("sort", () => new RonMods.Dialogs.Order.SortWindow(new(SamplesSort.Plan, SamplesSort.Name)));
        yield return new Scene("sort-changed", () => new RonMods.Dialogs.Order.SortWindow(new(SortTests.Plan, SortTests.Name)), async w => { ((RonMods.Dialogs.Order.SortViewModel)w.DataContext!).Pairs[1].SecondWins = true; await Settle(); });
        yield return new Scene("sort-small-screen", () => new RonMods.Dialogs.Order.SortWindow(new(SamplesSort.Plan, SamplesSort.Name)), null, new Size(500, 427));
        yield return new Scene("about", () => new AboutWindow(new AboutViewModel(AboutTests.Info(), _ => Task.FromResult(true))));
        yield return new Scene("about-no-browser", () => new AboutWindow(new AboutViewModel(AboutTests.Info(updates: false), _ => Task.FromResult(false))),
            async w => { ((AboutViewModel)w.DataContext!).OpenReleasesCommand.Execute(null); await Settle(); });
        yield return new Scene("about-small-screen", () => new AboutWindow(new AboutViewModel(AboutTests.Info(), _ => Task.FromResult(true))), null, new Size(460, 427));
        yield return new Scene("import-map", () => Import(Samples.Map()));
        yield return new Scene("apply-preview", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(Samples.Preview())),
            async w => { ((ApplyPreviewViewModel)w.DataContext!).Rows.OfType<NoticeRow>().First().Notice.IsExpanded = true; await Settle(); });
        yield return new Scene("apply-preview-3000", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(Samples.BigPreview())),
            async w => { var m = (ApplyPreviewViewModel)w.DataContext!; m.Toggle(m.Rows.OfType<GroupRow>().Last()); await Settle();
                w.GetVisualDescendants().OfType<PreviewListBox>().First().ScrollIntoView(m.Rows.Count / 2); await Settle(); });
        yield return new Scene("apply-preview-small-screen", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(Samples.Preview())), null, new Size(667, 427));
        yield return new Scene("apply-reorder", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(Samples.Reorder())));
        yield return new Scene("apply-records-only", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(new([], Samples.Preview().Drifted))));
        yield return new Scene("apply-nothing", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(new([], []))));
        yield return new Scene("settings", () => new SettingsWindow(new FakeManager()));
        yield return new Scene("settings-nexus", () => new SettingsWindow(new FakeManager(), null, new SwitchedOn()), w => ShowSection(w, "NexusLinksPanel"));
        yield return new Scene("settings-no-game", () => new SettingsWindow(new FakeManager(hasGame: false)),
            async w => { ((SettingsViewModel)w.DataContext!).DetectGameCommand.Execute(null); await Settle(); });
        yield return new Scene("settings-error", () => new SettingsWindow(new FakeManager()),
            async w => { ((SettingsViewModel)w.DataContext!).GameMessage.Set(Tone.Danger, "旧的游戏文件夹里还装着 Mod，现在不能更改。请先用下面的“还原游戏”移除它们，再更改文件夹。"); await Settle(); });
        yield return new Scene("settings-restoring", () => new SettingsWindow(new FakeManager()),
            async w => { var m = (SettingsViewModel)w.DataContext!; m.IsBusy = true; m.IsRestoring = true; m.IsProgressUnknown = false; m.ProgressValue = 42; m.ProgressText = "正在移除 Mod 文件（1,260 / 3,000）"; await Settle(); });
        yield return new Scene("settings-restored", () => new SettingsWindow(new FakeManager()),
            async w => { ((SettingsViewModel)w.DataContext!).RestoreResult.Set(Tone.Success, "已完成：Mod 已经从游戏里移除，游戏原文件已经放回。Mod 库没有变化。现在用的是方案“原版”，切回原来的方案就能重新启用 Mod。"); await Settle(); });
        yield return new Scene("settings-small-screen", () => new SettingsWindow(new FakeManager()), null, new Size(667, 427));
        yield return new Scene("settings-set-aside", () => new SettingsWindow(WithSetAside()), w => ShowSection(w, "SetAsideSection"));
        yield return new Scene("settings-old-files", () => new SettingsWindow(WithSetAside(), logs: new SomeLogs()), w => ShowSection(w, "LogsSection"));
        yield return new Scene("settings-old-files-delete", () => new SettingsWindow(WithSetAside(), logs: new SomeLogs()), async w =>
        {
            var m = (SettingsViewModel)w.DataContext!;
            await m.PutBackCommand.ExecuteAsync(m.Superseded[0]);
            await ShowSection(w, "SupersededResult");
        });
        yield return new Scene("settings-updates", () => new SettingsWindow(new FakeManager()), w => ShowSection(w, "UpdateSection"));
        yield return new Scene("settings-ue4ss-older", () => Ue4ssSettings(SamplesUe4ss.Status(loader: SamplesUe4ss.Installed("3.0.1"))), w => ShowSection(w, "Ue4ssSection"));
        yield return new Scene("settings-tools-checked", () => Ue4ssSettings(SamplesUe4ss.Status(loader: SamplesUe4ss.Installed("4.0.0"))), async w =>
        {
            ((FakeManager)w.Tag!).Latest = new("UE4SS", "4.1.0", "", "", "", 1, IsKnown: false);
            await ((SettingsViewModel)w.DataContext!).CheckUe4ssCommand.ExecuteAsync(null);
            await ShowSection(w, "Ue4ssSection");
        });
        yield return new Scene("settings-tools-download-failed", () => Ue4ssSettings(SamplesUe4ss.Status(loader: SamplesUe4ss.Installed("3.0.1"))), async w =>
        {
            ((FakeManager)w.Tag!).DownloadFailure = new RonMods.Contracts.ManagerException("现在连不上 GitHub。");
            await ((SettingsViewModel)w.DataContext!).DownloadUe4ssCommand.ExecuteAsync(null);
            await ShowSection(w, "Ue4ssSection");
        });
        yield return new Scene("confirm-delete-with-own-files", () => new ConfirmWindow(new ConfirmViewModel("删除旧文件",
            "要删除 2026-12-20 21:40 的这批文件吗？\n3 个文件 · 1.3 GB\n\n这个文件夹里还有 2 个文件不是管理器移出来的，可能是你后来自己放的，会一起删除：\nfiles\\my notes.txt\nbackup\\old.pak\n\n删除后不能恢复，也不能再放回游戏。", "删除", destructive: true)));
        yield return new Scene("confirm-untested-release", () => new ConfirmWindow(new ConfirmViewModel("下载还没试过的版本",
            new RonMods.Contracts.ToolRelease("UE4SS", "4.1.0", "", "", "", 1, false).Question(), "下载", destructive: true)));
        yield return new Scene("confirm-export-notes", () => new ConfirmWindow(new ConfirmViewModel("导出分组",
            "把“周末联机”的 12 个 Mod（共 3.4 GB）存成一个文件，只有本管理器能导入。\n发给别人之前，请先确认 Mod 作者允许转发。", "选择保存位置…", destructive: false) { Option = "带上备注", OptionNote = "你给这些 Mod 写的备注，拿到文件的人能看到。不勾的话，文件里没有备注。" }));
        yield return new Scene("settings-restore-section", () => new SettingsWindow(new FakeManager()), w => ShowSection(w, "RestoreSection"));
        yield return new Scene("settings-put-back-partly", () => new SettingsWindow(WithSetAside(stay: 1)), async w =>
        {
            var m = (SettingsViewModel)w.DataContext!;
            await m.PutBackCommand.ExecuteAsync(m.SetAside[0]);
            await ShowSection(w, "SetAsideResult");
        });
        yield return new Scene("settings-library-moved", () => new SettingsWindow(new FakeManager()), async w =>
        {
            ((SettingsViewModel)w.DataContext!).LibraryMessage.Set(Tone.Success, "已更改。Mod 库放在你选的文件夹里面单独的一个文件夹：\nE:\\Games\\Library");
            await Settle();
        });
        yield return new Scene("settings-unreachable", () =>
        {
            var manager = new FakeManager(hasGame: false);
            manager.State = manager.State! with { UnreachableGameFolder = @"F:\SteamLibrary\steamapps\common\Ready Or Not" };
            return new SettingsWindow(manager);
        });
        var foreign = Samples.ResetPlan();
        yield return new Scene("reset-ask", () => Reset(foreign));
        yield return new Scene("reset-ask-copied", () => Reset(foreign), async w => { await ((FullResetViewModel)w.DataContext!).CopyCommand.ExecuteAsync(null); await Settle(); });
        yield return new Scene("reset-ask-small-screen", () => Reset(foreign), null, new Size(667, 427));
        yield return new Scene("reset-ask-copied-small-screen", () => Reset(foreign), async w => { await ((FullResetViewModel)w.DataContext!).CopyCommand.ExecuteAsync(null); await Settle(); }, new Size(667, 427));
        yield return new Scene("reset-ask-files", () => Reset(foreign),
            async w => { ((FullResetViewModel)w.DataContext!).Remarks[0].IsExpanded = true; await Settle(); w.GetVisualDescendants().OfType<ScrollViewer>().First().ScrollToEnd(); await Settle(); });
        yield return new Scene("reset-ask-many", () => Reset(foreign with { Entries = Enumerable.Range(1, 900).Select(i => new RonMods.Contracts.ExtraEntry($"ReadyOrNot/Content/VO_MOD/line_{i:0000}.ogg", 1, 4000)).ToList() }));
        yield return new Scene("reset-ask-nothing-foreign", () => Reset(new(0, [], [], [])));
        yield return new Scene("reset-working", () => Reset(foreign, (_, progress, ct) => Never(progress, ct)), async w => { _ = ((FullResetViewModel)w.DataContext!).ResetCommand.ExecuteAsync(null); await Task.Delay(50); await Settle(); });
        yield return new Scene("reset-done", () => Reset(foreign, (_, _, _) => Task.FromResult(new RonMods.Contracts.FullResetResult(66, true, []))), StartReset);
        yield return new Scene("reset-done-by-hand", () => Reset(foreign, (_, _, _) => Task.FromResult(new RonMods.Contracts.FullResetResult(66, false, ["有 1 个文件正被别的程序占用，没有移走：dxgi.dll。关掉那个程序后可以再做一次。"]))), StartReset);
        yield return new Scene("reset-failed", () => Reset(foreign, (_, _, _) => throw new RonMods.Contracts.ManagerException("游戏正在运行，现在不能改动它的文件。没有改动任何文件。")), StartReset);
        RonMods.Dialogs.TakeOver.TakeOverWindow TakeOver(RonMods.Contracts.TakeOverPlan plan) => new(new(plan));
        static RonMods.Dialogs.TakeOver.TakeOverViewModel Taking(DialogWindow w) => (RonMods.Dialogs.TakeOver.TakeOverViewModel)w.DataContext!;
        static async Task ToBinding(DialogWindow w) { Taking(w).SelectAllCommand.Execute(null); Taking(w).NextCommand.Execute(null); await Settle(); }
        yield return new Scene("takeover-choose", () => TakeOver(TakeOverTests.Plan()), async w => { Taking(w).Choices[0].IsChosen = Taking(w).Choices[3].IsChosen = true; await Settle(); });
        yield return new Scene("takeover-choose-small-screen", () => TakeOver(TakeOverTests.Plan()), null, new Size(667, 427));
        yield return new Scene("takeover-bind", () => TakeOver(TakeOverTests.Plan()), ToBinding);
        yield return new Scene("takeover-bound", () => TakeOver(TakeOverTests.Plan()), async w =>
        {
            await ToBinding(w);
            Taking(w).Likely[0].BindCommand.Execute(null);
            Taking(w).Rows[^1].IsPicked = Taking(w).Rows[1].IsPicked = true;
            Taking(w).BindCommand.Execute(null);
            await Settle();
        });
        yield return new Scene("takeover-bind-hint", () => TakeOver(TakeOverTests.Plan()), async w => { await ToBinding(w); Taking(w).BindCommand.Execute(null); await Settle(); }, new Size(667, 427));
        yield return new Scene("takeover-many", () => TakeOver(TakeOverTests.Many(400)), ToBinding);
        RonMods.Dialogs.Vortex.VortexWindow Vortex(RonMods.Contracts.VortexDownloads found) => new(new(found, _ => Task.FromResult(found)));
        yield return new Scene("vortex", () => Vortex(VortexTests.Some()), async w => { ((RonMods.Dialogs.Vortex.VortexViewModel)w.DataContext!).SelectInUseCommand.Execute(null); await Settle(); });
        yield return new Scene("vortex-small-screen", () => Vortex(VortexTests.Some()), null, new Size(667, 427));
        yield return new Scene("vortex-nothing", () => Vortex(VortexTests.Nothing));
        yield return new Scene("vortex-many", () => Vortex(VortexTests.Many(400)));
        yield return new Scene("folder", () => new RonMods.Dialogs.FolderImport.FolderWindow(new(FolderAndSpaceTests.Downloads())));
        yield return new Scene("folder-small-screen", () => new RonMods.Dialogs.FolderImport.FolderWindow(new(FolderAndSpaceTests.Downloads())), null, new Size(667, 427));
        yield return new Scene("space", () => new RonMods.Dialogs.Space.SpaceWindow(new(new FakeManager { Space = FolderAndSpaceTests.Use(40) })), async _ => await Settle());
        yield return new Scene("space-small-screen", () => new RonMods.Dialogs.Space.SpaceWindow(new(new FakeManager { Space = FolderAndSpaceTests.Use(40) })), async w => { await Settle(); w.FindControl<ScrollViewer>("Body")!.Offset = new(0, 330); await Settle(); }, new Size(667, 427));
        yield return new Scene("space-empty", () => new RonMods.Dialogs.Space.SpaceWindow(new(new FakeManager { Space = FolderAndSpaceTests.Use(0) })), async _ => await Settle());
        yield return new Scene("apply-unrecorded", () => new ApplyPreviewWindow(new ApplyPreviewViewModel(new([], []) { Unrecorded = 1204 })));
        yield return new Scene("restore-confirm", () => new ConfirmWindow(new ConfirmViewModel(SettingsViewModel.RestoreTitle, SettingsViewModel.RestoreMessage, "还原", true)));
        yield return new Scene("environment", () => new EnvironmentWindow(new EnvironmentViewModel(Samples.Environment())),
            async w => { ((EnvironmentViewModel)w.DataContext!).Findings[1].IsExpanded = true; await Settle(); });
        yield return new Scene("environment-empty", () => new EnvironmentWindow(new EnvironmentViewModel(new([], []))));
        yield return new Scene("health-good", () => Health(SamplesHealth.Good()));
        yield return new Scene("health-bad", () => Health(SamplesHealth.Bad()));
        yield return new Scene("health-bad-below", () => Health(SamplesHealth.Bad()), async w => { w.FindControl<ScrollViewer>("Body")!.ScrollToEnd(); await Settle(); });
        yield return new Scene("health-bad-details", () => Health(SamplesHealth.Bad()), async w =>
        {
            ((HealthViewModel)w.DataContext!).Suspects[0].IsExpanded = true;
            ((HealthViewModel)w.DataContext!).Sections[0].Rows[0].IsExpanded = true;
            await Settle();
        });
        yield return new Scene("health-files-only", () => Health(SamplesHealth.Bad() with { Suspects = [] }));
        yield return new Scene("health-small-screen", () => Health(SamplesHealth.Bad()), null, new Size(500, 427));
        yield return new Scene("health-copied", () => Health(SamplesHealth.Good()), async w => { ((HealthViewModel)w.DataContext!).CopyCommand.Execute(null); await Settle(); }, new Size(500, 427));
        yield return new Scene("health-checking", () => Health(null));
        yield return new Scene("health-failed", () => new HealthWindow(new HealthViewModel(new FakeManager { Health = _ => throw new RonMods.Contracts.ManagerException("现在读不到游戏文件夹。接好游戏所在的磁盘，再检查一次。") }, _ => Task.CompletedTask)));
        yield return new Scene("choose", () => new ChooseWindow(new ChooseViewModel("这些 pak 怎么导入",
            "你一起拖进来 31 个 pak：\npakchunk999-95式gtsi951_P.pak\npakchunk999-CODSPEAR_P.pak\n……\n\n是各自独立的 Mod，还是同一个 Mod 的几个文件？独立的 Mod 每个有自己的开关。", "每个单独导入", "合成一个 Mod")));
        yield return new Scene("confirm-plain", () => new ConfirmWindow(new ConfirmViewModel(
            "停用全部 Mod", "要停用当前配置方案里的全部 12 个 Mod 吗？\n它们会留在 Mod 库里，点“应用”后才会从游戏里移除。", "全部停用", false)));
        yield return new Scene("confirm-destructive", () => new ConfirmWindow(new ConfirmViewModel(
            "删除 Mod", "要删除“Gunfighter Gameplay Improvement 6.2”吗？\n它会先从游戏里移除，再从 Mod 库里删除，库里的文件无法恢复。原来的压缩包不受影响。", "删除", true)));
        yield return new Scene("confirm-option", () => new ConfirmWindow(new ConfirmViewModel("信任这个来源吗？",
            "“无线电”的“Radio”会把 dll 放在游戏程序旁边，游戏每次启动都会运行里面的代码。你还没有确认过信任它的来源。", "使用", false)
            { Option = "我信任它的来源", OptionNote = "管理器没有核对过里面的代码。不勾选就保持原来的选择。" }));
        yield return new Scene("prompt-empty", () => new PromptWindow(new PromptViewModel(
            "新建配置方案", "配置方案的名称", "", "新建", Samples.ProfileNameRule)));
        yield return new Scene("prompt-invalid", () => new PromptWindow(new PromptViewModel(
            "重命名配置方案", "配置方案的名称", "联机用", "重命名", Samples.ProfileNameRule)),
            async w => { ((PromptViewModel)w.DataContext!).Text = "默认"; await Settle(); });
        yield return new Scene("error-short", () => new ErrorWindow(new ErrorViewModel(
            "无法导入", "压缩包已损坏，无法读取：Forest House-1235-1-0-1797480690.zip。\n没有文件被导入。可以重新下载后再试。", _ => Task.CompletedTask)));
        yield return new Scene("error-long-copied", () => new ErrorWindow(new ErrorViewModel(
            "应用更改时出错", Samples.LongErrorText, _ => Task.CompletedTask)),
            async w => { ((ErrorViewModel)w.DataContext!).CopyCommand.Execute(null); await Settle(); });
    }

    /// <param name="report">Null = the check goes on until it is cancelled.</param>
    private static HealthWindow Health(RonMods.Contracts.HealthReport? report) => new(new HealthViewModel(SamplesHealth.Manager(report), _ => Task.CompletedTask));

    private static FullResetWindow Reset(RonMods.Contracts.FullResetPlan plan,
        Func<IReadOnlyList<string>, IProgress<RonMods.Contracts.OperationProgress>?, CancellationToken, Task<RonMods.Contracts.FullResetResult>>? work = null) =>
        new(new FullResetViewModel(Vanilla(new FakeManager { Plan = plan, Reset = work })));

    private static FakeManager Vanilla(FakeManager manager)
    {
        manager.State = manager.State! with { ActiveProfile = manager.State.ActiveProfile with { Name = RonMods.Contracts.IModManager.VanillaProfileName } };
        return manager;
    }

    private static async Task<RonMods.Contracts.FullResetResult> Never(IProgress<RonMods.Contracts.OperationProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new("正在移除 Mod 文件", 21, 37));
        await Task.Delay(Timeout.Infinite, ct);
        return new(0, true, []);
    }

    private static async Task StartReset(DialogWindow window)
    {
        await ((FullResetViewModel)window.DataContext!).ResetCommand.ExecuteAsync(null);
        await Settle();
    }

    private static SettingsWindow Ue4ssSettings(RonMods.Contracts.Ue4ssStatus status, bool stored = false)
    {
        var manager = SamplesUe4ss.Manager(status, stored);
        return new(manager, _ => Task.FromResult(true)) { Tag = manager };
    }

    private static FakeManager WithSetAside(int stay = 0)
    {
        var manager = new FakeManager { StayAside = stay };
        manager.State = manager.State! with { SetAside = Samples.SetAside(), Superseded = Samples.Superseded() };
        return manager;
    }

    private sealed class SomeLogs : RonMods.Contracts.IProgramLogs
    {
        public (int Files, long Size) Old => (6, 11 << 20);
        public int Clear() => 6;
    }

    private static async Task ShowSection(DialogWindow window, string name)
    {
        window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name).BringIntoView();
        await Settle();
    }

    private static RonMods.Contracts.ModPackage LinkedMod()
    {
        var mod = Samples.Mod("炸弹背心嫌犯", "1.1");
        return mod with { Source = mod.Source with { NexusModId = 8536 } };
    }

    private static ImportWindow Import(RonMods.Contracts.PackageAnalysis analysis, RonMods.Contracts.ModPackage? existing = null) =>
        new(new ImportViewModel(analysis, existing));

    private static ImportViewModel Model(DialogWindow window) => (ImportViewModel)window.DataContext!;

    private static async Task<int> RenderAll(string folder, string? filter)
    {
        var failures = 0;
        foreach (var scene in Scenes())
        {
            if (filter is not null && !scene.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                Application.Current!.RequestedThemeVariant = variant;
                var owner = new Window { Width = OwnerSize.Width, Height = OwnerSize.Height };
                owner.Show();
                var dialog = scene.Create();
                try
                {
                    dialog.LimitTo(scene.WorkArea ?? OwnerSize);
                    _ = dialog.ShowDialog<object?>(owner);
                    dialog.SetRenderScaling(Scaling);
                    await Settle();
                    if (scene.Arrange is not null) await scene.Arrange(dialog);
                    await Settle();

                    var name = $"{scene.Name}.{(variant == ThemeVariant.Dark ? "dark" : "light")}.png";
                    Save(dialog, Path.Combine(folder, name));
                    var problems = Check(dialog, scene.WorkArea ?? OwnerSize);
                    Console.WriteLine($"{name,-44} {dialog.ClientSize.Width:0}x{dialog.ClientSize.Height:0}  {(problems.Count == 0 ? "ok" : string.Join("; ", problems))}");
                    failures += problems.Count;
                    if (variant == ThemeVariant.Dark) RonMods.Tests.Shared.EnglishCheck.Report(scene.Name, dialog);
                    // A dialog that is working holds itself open.
                    if (dialog.DataContext is FullResetViewModel { IsWorking: true } busy) { busy.CancelCommand.Execute(null); await Task.Delay(20); await Settle(); }
                }
                finally
                {
                    dialog.Close();
                    owner.Close();
                    await Settle();
                }
            }
        }
        return failures;
    }

    internal static async Task Settle()
    {
        // Layout, bindings and deferred focus changes are queued on the dispatcher.
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The window must fit the work area, and every footer button must be fully inside the window.</summary>
    internal static List<string> Check(DialogWindow dialog, Size workArea)
    {
        var problems = new List<string>();
        var client = dialog.ClientSize;
        if (client.Width > workArea.Width + 0.5 || client.Height > workArea.Height + 0.5)
            problems.Add($"window {client.Width:0}x{client.Height:0} is larger than {workArea.Width:0}x{workArea.Height:0}");
        var footers = dialog.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("footer")).ToList();
        if (footers.Count == 0) problems.Add("no footer");
        foreach (var button in footers.SelectMany(f => f.GetVisualDescendants().OfType<Button>()).Where(b => b.IsEffectivelyVisible))
        {
            var origin = button.TranslatePoint(default, dialog);
            if (origin is null) { problems.Add("button not in window"); continue; }
            var rect = new Rect(origin.Value, button.Bounds.Size);
            if (rect.X < 0 || rect.Y < 0 || rect.Right > client.Width + 0.5 || rect.Bottom > client.Height + 0.5)
                problems.Add($"button \"{button.Content}\" is outside the window ({rect})");
        }
        return problems;
    }

    /// <summary>Saves the rendered client area below a drawn title strip (the headless platform has no real title bar).</summary>
    private static void Save(DialogWindow dialog, string path)
    {
        using var frame = dialog.CaptureRenderedFrame() ?? throw new InvalidOperationException("nothing was rendered");
        const double captionHeight = 32;
        var width = frame.PixelSize.Width;
        var caption = (int)Math.Round(captionHeight * Scaling);
        using var target = new RenderTargetBitmap(new PixelSize(width, frame.PixelSize.Height + caption), new Vector(96 * Scaling, 96 * Scaling));
        using (var context = target.CreateDrawingContext())
        {
            var dipWidth = width / Scaling;
            var dipHeight = frame.PixelSize.Height / Scaling;
            context.FillRectangle(Brush(dialog, "RaisedBrush"), new Rect(0, 0, dipWidth, captionHeight));
            var title = new FormattedText(dialog.Title ?? string.Empty, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(dialog.FontFamily), 12, Brush(dialog, "TextBrush"));
            context.DrawText(title, new Point(12, (captionHeight - title.Height) / 2));
            var close = new FormattedText("✕", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(dialog.FontFamily), 12, Brush(dialog, "TextMutedBrush"));
            context.DrawText(close, new Point(dipWidth - 28, (captionHeight - close.Height) / 2));
            context.DrawImage(frame, new Rect(0, 0, frame.PixelSize.Width, frame.PixelSize.Height), new Rect(0, captionHeight, dipWidth, dipHeight));
            context.DrawRectangle(new Pen(Brush(dialog, "LineBrush"), 1), new Rect(0.5, 0.5, dipWidth - 1, dipHeight + captionHeight - 1));
        }
        target.Save(path, PngBitmapEncoderOptions.Default);
    }

    private static IBrush Brush(Window window, string key) =>
        Application.Current!.TryGetResource(key, window.ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    private sealed class SwitchedOn : RonMods.Contracts.INexusLinks
    {
        public bool IsOn => true;
        public void TurnOn() { }
        public void TurnOff() { }
    }
}
