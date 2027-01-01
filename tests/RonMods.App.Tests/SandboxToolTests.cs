using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.EndToEnd.Tests;
using RonMods.Library;
using RonMods.SandboxTool;

namespace RonMods.App.Tests;

/// <summary>The sandbox has to say "wrong" when something is, and only then. The real program is used on its scenes, and its log is read.</summary>
public sealed class SandboxToolTests : IDisposable
{
    private sealed class Paths(Box box) : IAppPaths
    {
        public string DataRoot => box.At("LocalAppData/Mirrorgun");
        public string GameLocalAppData => box.At("LocalAppData/ReadyOrNot");
        public string OnlyInside => box.Root;
        public string DefaultLibraryRoot(string? gameRoot) => box.At("ModLibrary");
    }

    // Once for all tests here, it takes a moment.
    private static readonly Lazy<byte[]> Scenes = new(() =>
    {
        var folder = Directory.CreateTempSubdirectory("mirrorgun-scenes-").FullName;
        try
        {
            Assert.Equal(0, TryOut.Run([TryOut.Switch, folder]));
            return File.ReadAllBytes(Path.Combine(folder, "scenes.zip"));
        }
        finally { FileTools.DeleteTree(folder); }
    });

    private const string Win64 = Box.Game + "ReadyOrNot/Binaries/Win64/", Paks = Box.Game + "ReadyOrNot/Content/Paks/";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly string _temp = Directory.CreateTempSubdirectory().FullName;
    private readonly Box _box;
    private ModStore? _store;
    private FullResetResult? _last;

    public SandboxToolTests() => _box = new Box(Path.Combine(OperatingSystem.IsMacOS() ? "/private" + _temp : _temp, "sandbox"));

    public void Dispose()
    {
        _store?.Dispose();
        FileTools.DeleteTree(_temp);
    }

    private static Preset Named(string key) => Preset.All.Single(p => p.Key == key);
    private void Reset(string key) => _box.Reset(Named(key), new MemoryStream(Scenes.Value));
    private Finding Only(Verdict verdict, string text) => Assert.Single(Comparison.Of(_box).Findings, f => f.Verdict == verdict && f.Text.Contains(text, StringComparison.Ordinal));

    private async Task<(MainViewModel Model, IModManager Manager, FakeShell Shell)> OpenAsync()
    {
        var paths = new Paths(_box);
        using (var store = new ModStore(paths))
        {
            store.Load();
            store.SaveSettings(store.Settings with { GameRoot = _box.GameRoot.TrimEnd('/', '\\') });
        }
        var log = ActivityLog.Open(paths.DataRoot);
        var manager = LogProxy<IModManager>.Wrap(Composition.CreateManager(paths, store: _store = new ModStore(paths), openWithShell: _ => { }), log);
        var shell = new FakeShell();
        shell.FullReset = async () => _last = await manager.FullResetAsync((await manager.PlanFullResetAsync(Ct)).ExtraFiles, new Progress<OperationProgress>(), Ct);
        var model = new MainViewModel(manager, LogProxy<IShell>.Wrap(shell, log)) { VortexFolders = [_box.At("AppData/Vortex")] };
        await model.StartAsync();
        return (model, manager, shell);
    }

    [Fact]
    public void Every_scene_can_be_prepared_again_and_again_and_says_what_to_do()
    {
        // Three GB more are not worth it here.
        foreach (var preset in Preset.All.Where(p => p.BigPaks == 0))
        {
            Reset(preset.Key);
            File.WriteAllText(_box.At("left over.txt"), "from the last time");
            Reset(preset.Key);
            Assert.Equal(preset, _box.Preset);
            Assert.False(File.Exists(_box.At("left over.txt")));
            Assert.True(File.Exists(Path.Combine(_box.Root, SandboxStart.MarkerName)) && Directory.Exists(_box.At("Downloads")));
            var result = Comparison.Of(_box);
            Assert.True(result.IsFine, result.ToString());
            Assert.Equal(preset.Key == "vortex", _box.HasVortex);
            Assert.True(preset.Hold == Hold.None || File.Exists(_box.At(Box.HeldPak)));
        }
        Assert.All(Preset.All, p => Assert.StartsWith("1. ", p.Steps.Split('\n').First(l => l.StartsWith("1.", StringComparison.Ordinal))));
    }

    [Fact]
    public void Only_its_own_folder_is_ever_cleared_and_not_while_Mirrorgun_is_open()
    {
        Directory.CreateDirectory(_box.Root);
        var own = Path.Combine(_box.Root, "holiday.jpg");
        File.WriteAllText(own, "mine");
        Assert.Contains("不是沙箱建的", Assert.Throws<IOException>(() => Reset("clean")).Message);
        Assert.True(File.Exists(own));
        File.Delete(own);
        Reset("clean");
        using (_box.NoteRunning())
        {
            Assert.True(_box.IsRunning);
            Assert.Contains("先关掉", Assert.Throws<IOException>(() => Reset("hand")).Message);
        }
        Assert.False(_box.IsRunning);
        Assert.Equal("clean", _box.Preset!.Key);
        var outside = Directory.CreateDirectory(Path.Combine(_temp, "outside"));
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateSymbolicLink(Path.Combine(_box.Root, "link"), outside.FullName);
        Assert.Contains("链接", Assert.Throws<IOException>(() => Reset("hand")).Message);
    }

    [Fact(DisplayName = "坏了的话：把一个文件夹的压缩包拖进来、启用、应用，走不到底，或者没保存文件名的 pak 查不出冲突")]
    public Task A_folder_of_archives_the_whole_way() => Headless.Run(async () =>
    {
        Reset("clean");
        var (model, manager, shell) = await OpenAsync();
        using var _ = model;
        await model.ImportPathsAsync([_box.At("Downloads/" + TryOut.BatchFolder)]);
        Assert.Equal(3, Assert.Single(shell.FolderWindows).Parts.Count);
        Assert.Empty(shell.Errors);
        Assert.Equal(["HarborHUD", "NightHUD", "NightVoices"], manager.State!.Mods.Select(m => m.Mod.Name).Order(StringComparer.Ordinal));
        await manager.SetEnabledAsync([.. manager.State.Mods.Select(m => m.Mod.Id)], true);
        await manager.ComparingAsync();
        var conflict = Assert.Single(manager.State.Conflicts.Worthwhile());
        Assert.Equal(["HarborHUD", "NightHUD"], conflict.Participants.Select(p => p.DisplayName).Order(StringComparer.Ordinal));
        Assert.Equal([ModArchiveCatalog.HudAsset], conflict.Items);
        Assert.Empty(manager.State.Conflicts.Unreadable);
        // All three are selected after the import.
        model.Selection.Clear();
        model.Selection.Select(model.Rows.IndexOf(model.Rows.Single(r => r.Name == "NightHUD")));
        Assert.Contains("NightVoices", model.Detail!.UncheckedText);
        await manager.ApplyAsync(null, Ct);
        var result = Comparison.Of(_box);
        Assert.True(result.IsFine, result.ToString());
    });

    /// <summary>The first time somebody tried it, the check called this wrong: two mods were not ticked, and UE4SS came back after the restore.</summary>
    [Fact]
    public Task What_was_not_ticked_and_what_came_back_later_is_not_wrong() => Headless.Run(async () =>
    {
        Reset("hand");
        var (model, manager, shell) = await OpenAsync();
        using var _ = model;
        shell.TakeOver = plan => [new("Bound", [.. plan.Mods.Where(m => m.Name is "FreeTargets" or "TacticalTablet")]), .. plan.Mods.Where(m => m.Name is not ("FreeTargets" or "TacticalTablet" or "OldGamepadFix") && !m.Place.Contains("LogicMods")).Select(m => new TakeOverMod(m.Name, [m]))];
        shell.ConfirmsReset = false;
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.True(Comparison.Of(_box).IsFine, Comparison.Of(_box).ToString());
        Only(Verdict.Note, "还没有还原");
        shell.ConfirmsReset = true;
        shell.TakeOver = _ => [];
        await model.ContinueMigrationCommand.ExecuteAsync(null);

        void NothingWrong(params string[] texts)
        {
            var result = Comparison.Of(_box);
            Assert.True(result.IsFine, result.ToString());
            Assert.Equal([Paks + "LogicMods/TabletLogic.pak", Win64 + "ue4ss/Mods/OldGamepadFix/Scripts/main.lua"], Only(Verdict.Note, "没有勾选").Files.Order(StringComparer.Ordinal).Reverse());
            foreach (var text in texts) Only(Verdict.Fine, text);
        }
        NothingWrong("只剩原版的文件", "在你确认后删掉了", "都有完整的一份");
        var zip = Path.Combine(_temp, "UE4SS.zip");
        File.WriteAllBytes(zip, ScriptArchives.Small(Ue4ssLayout.New).ToZip());
        await using (var session = await manager.BeginImportAsync([zip], Ct)) await manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), (Guid?)null, null, Ct);
        await manager.SetEnabledAsync([.. manager.State!.Mods.Select(m => m.Mod.Id)], true);
        await manager.ApplyAsync(null, Ct);
        Assert.True(File.Exists(_box.At(Win64 + "dwmapi.dll")));
        NothingWrong("之后又装了新的");
    });

    [Fact]
    public Task What_is_wrong_is_called_wrong() => Headless.Run(async () =>
    {
        Reset("hand");
        void Broken(string text, Action breakIt, string path)
        {
            var file = _box.At(path);
            var before = File.Exists(file) ? File.ReadAllBytes(file) : null;
            breakIt();
            Assert.False(Comparison.Of(_box).IsFine);
            Assert.Equal([path], Only(Verdict.Wrong, text).Files);
            if (before is null) File.Delete(file); else File.WriteAllBytes(file, before);
            Assert.True(Comparison.Of(_box).IsFine);
        }
        void Delete(string text, string path) => Broken(text, () => File.Delete(_box.At(path)), path);
        void Change(string text, string path) => Broken(text, () => File.AppendAllText(_box.At(path), "x"), path);
        string First(string kind) => _box.Rows.First(r => r.Kind == kind).Path;
        Delete("存档", First("save"));
        Change("存档", First("save"));
        Delete("原版游戏", First("game"));
        Change("没有让你确认", Win64 + "version.dll");
        Delete("没有让你确认", Win64 + "SomeTool.asi");
        Delete("没有让你确认", Paks + "pakchunk99-Mods_CleanHUD_P.pak");

        var (model, _, shell) = await OpenAsync();
        using var _1 = model;
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Equal(1, shell.FullResets);
        Assert.True(Comparison.Of(_box).IsFine, Comparison.Of(_box).ToString());
        // Something is left over, and a mod that was ticked is not in the library.
        Broken("还在游戏里", () => File.WriteAllText(_box.At(Win64 + "left.dll"), "x"), Win64 + "left.dll");
        var pak = Assert.Single(Directory.GetFiles(_box.At("ModLibrary"), "pakchunk99-Mods_CleanHUD_P.pak", SearchOption.AllDirectories));
        File.AppendAllText(pak, "x");
        Assert.Equal([Paks + "pakchunk99-Mods_CleanHUD_P.pak"], Only(Verdict.Wrong, "你勾选了要接管").Files);
    });

    [Fact]
    public Task Vortex_is_cleared_as_Vortex_does_it() => Headless.Run(async () =>
    {
        Reset("vortex");
        var pak = _box.Rows.First(r => r.Kind == "vortex" && r.Path.EndsWith(".pak", StringComparison.Ordinal)).Path;
        var bytes = File.ReadAllBytes(_box.At(pak));
        File.Delete(_box.At(pak));
        Assert.Equal([pak], Only(Verdict.Wrong, "没有让你确认").Files);
        File.WriteAllBytes(_box.At(pak), bytes);
        var (model, _, shell) = await OpenAsync();
        using var _1 = model;
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal((4, 0), (model.State!.Mods.Count, shell.FullResets));
        Assert.True(Comparison.Of(_box).IsFine);
        _box.PurgeVortex();
        Assert.False(_box.HasVortex);
        await model.LookForPurgeAsync();
        Assert.True(model.AsksForHandPlaced);
        await model.ContinueMigrationCommand.ExecuteAsync(null);
        Assert.Equal(1, shell.FullResets);
        var result = Comparison.Of(_box);
        Assert.True(result.IsFine, result.ToString());
        Only(Verdict.Fine, "Vortex 部署的 4 个文件");
        Only(Verdict.Fine, "只剩原版的文件");
    });

    /// <summary>Only Windows keeps others from reading or deleting an open file.</summary>
    [Theory, InlineData("unreadable"), InlineData("undeletable")]
    public Task A_pak_that_another_program_holds(string key) => Headless.Run(async () =>
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Only Windows locks open files."); return; }
        Reset(key);
        var (model, _, shell) = await OpenAsync();
        using var _ = model;
        // "Leave it out", and then the restore cannot delete it either.
        shell.Choose = _ => false;
        using (_box.HoldPak(Named(key).Hold))
        {
            await model.TakeOverCommand.ExecuteAsync(null);
            // In the player's language, and not as Windows says it to a program.
            Assert.Contains(_last!.Warnings, w => w.Contains("正被别的程序占用", StringComparison.Ordinal));
            var held = Comparison.Of(_box, Box.HeldPak);
            Assert.True(held.IsFine, held.ToString());
            Assert.Single(held.Findings, f => f.Text.Contains("还被占用着"));
        }
        await model.ContinueMigrationCommand.ExecuteAsync(null);
        var result = Comparison.Of(_box);
        Assert.True(result.IsFine, result.ToString());
        Assert.False(File.Exists(_box.At(Box.HeldPak)));
    });

    [Fact]
    public Task The_window_leads_from_the_scene_to_the_result() => Headless.Run(async () =>
    {
        var started = 0;
        using var model = new SandboxViewModel(_box, () => new MemoryStream(Scenes.Value), () => started++);
        var window = new SandboxWindow(model);
        window.Show();
        Assert.False(model.HasPreset);
        await model.Presets[0].ChooseCommand.ExecuteAsync(null);
        Assert.Equal((1, "hand"), (started, model.Current?.Key));
        await model.CompareCommand.ExecuteAsync(null);
        Assert.Equal("表现正常", model.Result?.Title);
        // What was done so far is not thrown away without a question.
        await model.Presets[1].ChooseCommand.ExecuteAsync(null);
        Assert.Equal((1, "hand"), (started, model.Current?.Key));
        Assert.Contains("清掉", model.Question);
        await model.ResetCommand.ExecuteAsync(null);
        Assert.Equal((2, "vortex", string.Empty), (started, model.Current?.Key, model.Question));
        Assert.True(model is { HasResult: false, HasVortex: true });
        await model.PurgeCommand.ExecuteAsync(null);
        Assert.False(model.HasVortex);
        await model.Presets[3].ChooseCommand.ExecuteAsync(null);
        await model.ResetCommand.ExecuteAsync(null);
        Assert.True(model.IsHolding);
        model.ToggleHoldCommand.Execute(null);
        Assert.False(model.IsHolding);
        if (Environment.GetEnvironmentVariable("SANDBOX_PICTURES") is { Length: > 0 } pictures) await DrawAsync(window, model, pictures);
        window.Close();
    });

    private async Task DrawAsync(SandboxWindow window, SandboxViewModel model, string folder)
    {
        Directory.CreateDirectory(folder);
        async Task Draw(string name)
        {
            foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                await Headless.Settle();
                using var frame = Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window);
                frame!.Save(Path.Combine(folder, $"{name}.{theme}.png".ToLowerInvariant()), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
        }
        await Draw("held");
        await model.Presets[0].ChooseCommand.ExecuteAsync(null);
        await Draw("question");
        await model.ResetCommand.ExecuteAsync(null);
        File.Delete(_box.At(Win64 + "SomeTool.asi"));
        await model.CompareCommand.ExecuteAsync(null);
        await Draw("wrong");
        await model.Presets[0].ChooseCommand.ExecuteAsync(null);
        await model.ResetCommand.ExecuteAsync(null);
        await model.CompareCommand.ExecuteAsync(null);
        await Draw("fine");
    }
}
