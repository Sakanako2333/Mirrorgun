using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Dialogs.Import;
using RonMods.EndToEnd.Tests;
using RonMods.Library;
using RonMods.Ui;

namespace RonMods.App.Tests;

/// <summary>What an import or a removal does to mods and files the player already has, with the real program and real files.</summary>
public sealed class ImportAnswerTests : IDisposable
{
    private sealed class Paths(GameSandbox sandbox) : IAppPaths
    {
        public string DataRoot => sandbox.DataRoot;
        public string GameLocalAppData => sandbox.LocalAppData;
        public string DefaultLibraryRoot(string? gameRoot) => sandbox.LibraryRoot;
    }

    private const string Scope = "ReadyOrNot/Content/Guns/Scope.uasset", Stock = "ReadyOrNot/Content/Guns/Stock.uasset";
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory();
    private readonly GameSandbox _sandbox;
    private readonly FakeShell _shell = new();
    private ModStore? _store;
    private int _seed;

    public ImportAnswerTests() => _sandbox = GameSandbox.Create(Path.Combine(OperatingSystem.IsMacOS() ? "/private" + _temp.FullName : _temp.FullName, "sandbox"), new SandboxOptions { WriteArchives = false });

    public void Dispose()
    {
        _store?.Dispose();
        FileTools.DeleteTree(_temp.FullName);
    }

    /// <summary>A download with one pak. Every one has other bytes, so none is recognised by its hash.</summary>
    private string Download(string file, string pak, params string[] assets)
    {
        var path = Path.Combine(_sandbox.Root, "MoreDownloads", file);
        var entry = new ModArchiveCatalog.Builder(file, ++_seed).Pak(pak, ModArchiveCatalog.RootMount, assets);
        FileTools.Write(path, file.EndsWith(".pak", StringComparison.Ordinal) ? entry.Data : new ModArchive(file, file, "", [entry]).ToZip());
        return path;
    }

    private async Task<MainViewModel> OpenAsync()
    {
        var paths = new Paths(_sandbox);
        using (var store = new ModStore(paths))
        {
            store.Load();
            store.SaveSettings(store.Settings with { GameRoot = _sandbox.GameRoot, AutoCheckMods = false });
        }
        var model = new MainViewModel(Composition.CreateManager(paths, store: _store = new ModStore(paths)), _shell);
        await model.StartAsync();
        return model;
    }

    /// <summary>Answers with the rules of the real window. Without <paramref name="pick"/> the button must not work for a mod that is there.</summary>
    private void Answer(Action<ImportViewModel>? pick, List<string?> asked) => _shell.Import = session =>
    {
        var window = new ImportViewModel(session);
        asked.Add(window.HasExisting ? window.ExistingName : null);
        if (window.HasExisting && session.Relation == ExistingRelation.SameMod)
        {
            Assert.False(window.ReplaceExisting || window.AddAsNew || window.AddAsPatch || window.CanImport);
            Assert.NotNull(window.BlockReason);
            if (pick is null) return null;
            pick(window);
        }
        ImportDecision? decision = null;
        window.CloseRequested += d => decision = d;
        window.ImportCommand.Execute(null);
        return Assert.IsType<ImportDecision>(decision);
    };

    private static string[] Mods(MainViewModel model) => [.. model.State!.ActiveProfile.Order.Select(id => model.State.Mods.Single(m => m.Mod.Id == id).Mod.Name)];
    private string InLibrary(MainViewModel model, string mod, string path) => Path.Combine([_sandbox.LibraryRoot, "mods", model.State!.Mods.Single(m => m.Mod.Name == mod).Mod.FolderName, .. path.Split('/')]);
    private TreeSnapshot Everything() => TreeSnapshot.Capture(("game", _sandbox.GameRoot), ("save", _sandbox.LocalAppData), ("library", Path.Combine(_sandbox.LibraryRoot, "mods")));
    private static void Select(MainViewModel model, params string[] names)
    {
        using (model.Selection.BatchUpdate())
        {
            model.Selection.Clear();
            foreach (var name in names) model.Selection.Select(model.Rows.IndexOf(model.Rows.Single(r => r.Name == name)));
        }
    }

    // ---- update or add ----

    /// <summary>By the number of its Nexus page, by its name alone, and by its content.</summary>
    [Theory]
    [InlineData("Red Dot-1234-1-0-1797480690.zip", "Red Dot-1234-2-0-1797980690.zip")]
    [InlineData("Red Dot.zip", "Red Dot.zip")]
    [InlineData("Red Dot-1234-1-0-1797480690.zip", "same bytes, other name.zip")]
    public Task A_mod_that_is_there_is_never_updated_or_added_without_an_answer(string first, string second) => Headless.Run(async () =>
    {
        using var model = await OpenAsync();
        var asked = new List<string?>();
        Answer(null, asked);
        var download = Download(first, "RedDot_P.pak", Scope);
        await model.ImportPathsAsync([download]);
        Assert.Equal(["Red Dot"], Mods(model));
        var again = Path.Combine(_sandbox.Root, "again", second);
        if (second.StartsWith("same bytes", StringComparison.Ordinal)) FileTools.Write(again, File.ReadAllBytes(download));
        else FileTools.Write(again, File.ReadAllBytes(Download(second, "RedDot_P.pak", Scope, Stock)));

        var before = Everything();
        await model.ImportPathsAsync([again]);
        Assert.Equal([null, "Red Dot"], asked);
        Assert.Empty(Everything().DifferencesFrom(before));

        Answer(w => w.ReplaceExisting = true, asked);
        await model.ImportPathsAsync([again]);
        Assert.Single(Mods(model));
        Answer(w => w.AddAsNew = true, asked);
        await model.ImportPathsAsync([again]);
        Assert.Equal(2, Mods(model).Length);
        Assert.Empty(_shell.Errors);
    });

    [Fact]
    public Task Several_at_once_and_one_by_one_are_asked_about_as_well() => Headless.Run(async () =>
    {
        using var model = await OpenAsync();
        _shell.Choice = true;
        string[] paks = [Download("pakchunk99-Mods_Alpha_P.pak", "Alpha_P.pak", Scope), Download("pakchunk99-Mods_Beta_P.pak", "Beta_P.pak", Stock)];
        await model.ImportPathsAsync(paks);
        Assert.Equal((2, 0), (Mods(model).Length, _shell.ImportWindows));

        // One is there already and changed since, the other is new. Only the first is asked about, and it is left alone without an answer.
        var asked = new List<string?>();
        Answer(null, asked);
        paks = [Download("pakchunk99-Mods_Alpha_P.pak", "Alpha_P.pak", Scope, Stock), Download("pakchunk99-Mods_Gamma_P.pak", "Gamma_P.pak", Stock)];
        await model.ImportPathsAsync(paks);
        Assert.Equal(["Alpha"], asked);
        Assert.Equal(["Alpha", "Beta", "Gamma"], Mods(model));

        Answer(w => w.ReplaceExisting = true, asked);
        await model.ImportPathsAsync([Download("Beta.zip", "Beta_P.pak", Scope), Download("Gamma.zip", "Gamma_P.pak", Scope)]);
        Assert.Equal(["Alpha", "Beta", "Gamma"], asked);
        Assert.Equal(3, Mods(model).Length);
        Assert.Empty(_shell.Errors);
    });

    [Fact]
    public Task Several_patches_at_once_each_belong_to_the_mod_they_were_asked_about() => Headless.Run(async () =>
    {
        using var model = await OpenAsync();
        // Everybody calls it the same, so only the answer says whose patch it is.
        const string pak = "pakchunk99-Mods_P.pak";
        await model.ImportPathsAsync([Download("Red Dot.zip", pak, Scope), Download("Wood Stock.zip", pak, Stock)]);
        Answer(w => w.AddAsPatch = true, []);
        await model.ImportPathsAsync([Download("Red Dot.zip", pak, Scope), Download("Wood Stock.zip", pak, Stock)]);
        Assert.Empty(_shell.Errors);
        Assert.Equal(["Red Dot", "Wood Stock", "Red Dot（补丁）", "Wood Stock（补丁）"], Mods(model));
        ModRow Of(string name) => model.State!.Mods.Single(m => m.Mod.Name == name);
        Assert.Equal(["Red Dot"], Of("Red Dot（补丁）").Patches);
        Assert.Equal(["Wood Stock"], Of("Wood Stock（补丁）").Patches);
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(2, Directory.GetFiles(_sandbox.GameFile(GameFolders.ManagedPaks), pak, SearchOption.AllDirectories).Length);
    });

    // ---- who covers whom ----

    [Fact]
    public Task A_new_mod_says_which_mods_it_covers() => Headless.Run(async () =>
    {
        using var model = await OpenAsync();
        await model.ImportPathsAsync([Download("Old Scope.zip", "OldScope_P.pak", Scope)]);
        await model.ImportPathsAsync([Download("Switched Off.zip", "SwitchedOff_P.pak", Scope)]);
        Assert.Contains("它盖过了“Old Scope”。", model.ResultText);
        await model.ImportPathsAsync([Download("Other.zip", "Other_P.pak", Stock)]);
        Assert.DoesNotContain("盖过", model.ResultText);
        var off = model.State!.Mods.Single(m => m.Mod.Name == "Switched Off").Mod.Id;
        Select(model, "Switched Off");
        await model.DisableSelectedCommand.ExecuteAsync(null);
        await Headless.WaitFor(() => !model.State!.ActiveProfile.Enabled.Contains(off), "the mod to be off");

        await model.ImportPathsAsync([Download("New Scope.zip", "NewScope_P.pak", Scope)]);
        Assert.StartsWith("已导入 New Scope。它盖过了“Old Scope”。", model.ResultText);
        Assert.Contains(model.Notices, n => n.Text == "刚导入的“New Scope”盖过了“Old Scope”。它们有相同的内容，应用后用“New Scope”的。");
        // Still the last one, so still the one that wins.
        Assert.Equal("New Scope", Mods(model)[^1]);

        // Several: one text says who covers whom, also among themselves.
        const string own = "ReadyOrNot/Content/Guns/Own.uasset";
        await model.ImportPathsAsync([Download("One.zip", "One_P.pak", Stock), Download("Two.zip", "Two_P.pak", Scope, own), Download("Three.zip", "Three_P.pak", own), Download("Four.zip", "Four_P.pak", "ReadyOrNot/Content/Guns/Alone.uasset")]);
        var text = Assert.Single(model.Notices, n => n.Text.StartsWith("刚导入的 mod 里", StringComparison.Ordinal)).Text;
        Assert.EndsWith("\n“One”盖过了“Other”\n“Two”盖过了“Old Scope”、“New Scope”\n“Three”盖过了“Two”", text);
        Assert.Contains("其中 3 个盖过了别的 mod", model.ResultText);
        Assert.DoesNotContain("Switched Off", text);
    });

    [Fact]
    public Task A_new_mod_that_is_off_or_loses_by_its_file_name_covers_nothing() => Headless.Run(async () =>
    {
        using var model = await OpenAsync();
        await model.ImportPathsAsync([Download("First.zip", "First_P.pak", Scope)]);
        // Without "_P" it loses, wherever it stands in the list.
        await model.ImportPathsAsync([Download("Weak.zip", "Weak.pak", Scope)]);
        Assert.DoesNotContain("盖过", model.ResultText);
        Answer(null, []);
        var inner = _shell.Import;
        _shell.Import = s => inner(s) is { } d ? d with { Choices = d.Choices with { ImportDisabled = true } } : null;
        await model.ImportPathsAsync([Download("Off.zip", "Off_P.pak", Scope)]);
        Assert.False(model.State!.Mods.Single(m => m.Mod.Name == "Off").Enabled);
        Assert.DoesNotContain("盖过", model.ResultText);
        Assert.DoesNotContain(model.Notices, n => n.Text.Contains("盖过", StringComparison.Ordinal));
    });

    // ---- the player's own files ----

    [Fact]
    public Task Files_of_the_player_in_the_library_go_only_after_a_yes() => Headless.Run(async () =>
    {
        using var model = await OpenAsync();
        await model.ImportPathsAsync([Download("Red Dot-1234-1-0-1797480690.zip", "RedDot_P.pak", Scope), Download("Plain.zip", "Plain_P.pak", Stock)]);
        await model.ApplyCommand.ExecuteAsync(null);
        var mine = InLibrary(model, "Red Dot", "colours/mine.txt");
        FileTools.Write(mine, "MINE"u8.ToArray());
        // Changed, but it came with the archive: nobody is asked about it.
        File.AppendAllText(InLibrary(model, "Plain", "Plain_P.pak"), "changed");
        var before = Everything();
        _shell.Confirms.Clear();

        // The usual question is answered with yes, the one about the files with no: both mods stay, also the one without such files.
        _shell.ConfirmIf = m => !m.Contains("mine.txt", StringComparison.Ordinal);
        Select(model, "Red Dot", "Plain");
        await model.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.Equal(2, _shell.Confirms.Count);
        Assert.Contains(@"colours\mine.txt", _shell.Confirms[^1]);
        Assert.DoesNotContain("Plain", _shell.Confirms[^1]);
        Assert.True(_shell.EnterCancels);
        Assert.Empty(Everything().DifferencesFrom(before));
        Assert.Equal(2, Mods(model).Length);

        Answer(w => w.ReplaceExisting = true, []);
        var update = Download("Red Dot-1234-2-0-1797980690.zip", "RedDot_P.pak", Scope, Stock);
        await model.ImportPathsAsync([update]);
        Assert.Contains(@"colours\mine.txt", _shell.Confirms[^1]);
        Assert.Empty(Everything().DifferencesFrom(before));

        // Taking everything out of the game leaves the library as it is, so there is nothing to ask.
        _shell.ConfirmIf = null;
        var asked = _shell.Confirms.Count;
        await model.RestoreAllCommand.ExecuteAsync(null);
        Assert.Equal(asked + 1, _shell.Confirms.Count);
        Assert.True(File.Exists(mine));

        await model.ImportPathsAsync([update]);
        Assert.False(File.Exists(mine));
        Assert.Equal(2, Mods(model).Length);
        FileTools.Write(mine, "MINE"u8.ToArray());
        Select(model, "Red Dot", "Plain");
        await model.RemoveSelectedCommand.ExecuteAsync(null);
        Assert.Empty(Mods(model));
        Assert.False(File.Exists(mine));
        Assert.Empty(_shell.Errors);
    });

    [Theory(DisplayName = "坏了的话：只有一个名字像游戏原版的 pak 时，窗口要求“至少选中一项”，可是没有东西能选，永远导入不了")]
    [InlineData("pakchunk0-Windows.pak")]
    [InlineData("pakchunk99-WindowsNoEditor.pak")]
    [InlineData("Backup/pakchunk0-Windows.pak")]
    public void The_window_lets_a_pak_with_a_name_of_the_game_into_the_library(string path)
    {
        var window = new ImportViewModel(new RonMods.Analysis.PackageAnalyzer().Analyze(new PackageListing("Some Mod-1234-1-0-1797480690.zip", [new PackageEntry(path, 100)], [])));
        Assert.True(window.CanImport, $"{window.Mode}: {window.BlockReason}");
        Assert.Contains("启用后也不会有效果", window.Summary);
        Assert.Contains(window.Issues, i => i.Message.Contains("游戏"));
    }

    [Theory(DisplayName = "坏了的话：没勾信任时带 dll 的 mod 导入不了，或者导入后没说它还没启用；启用时不问就装")]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_dll_without_the_tick_is_imported_and_asked_about_when_it_is_enabled(bool trust) => Headless.Run(async () =>
    {
        using var model = await OpenAsync();
        _shell.Import = session =>
        {
            var window = new ImportViewModel(session) { Trust = trust };
            ImportDecision? decision = null;
            window.CloseRequested += d => decision = d;
            window.ImportCommand.Execute(null);
            return decision;
        };
        var path = Path.Combine(_sandbox.Root, "downloads", "Radio.zip");
        FileTools.Write(path, new ModArchive("r", "Radio.zip", "", [new("ReadyOrNot/Binaries/Win64/version.dll", "dll"u8.ToArray(), FileKind.GameDll, Place.GameFile)]).ToZip());
        await model.ImportPathsAsync([path]);
        Assert.Empty(_shell.Errors);
        var row = Assert.Single(model.Rows);
        Assert.Equal((trust, !trust), (row.IsEnabled, row.Row.Mod.NeedsTrust));
        Assert.Equal(!trust, model.ResultText?.Contains("没有勾选信任，所以还没有启用。启用时会再问。") == true);
        Assert.Empty(_shell.Confirms);
        if (trust) return;
        (_shell.Confirm, _shell.Ticked) = (true, true);
        row.IsEnabled = true;
        await Headless.WaitFor(() => model.State!.Mods.Single() is { Enabled: true, Mod.NeedsTrust: false }, "the yes");
        Assert.Contains("Radio", Assert.Single(_shell.Confirms));
    });
}
