using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using RonMods.App.Demo;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.EndToEnd.Tests;
using RonMods.Library;

namespace RonMods.App.Tests;

/// <summary>From a game full of mods to the original one with the mods in the library, with the real program: Vortex, what was put in by hand, restore.</summary>
public sealed class MigrationTests : IDisposable
{
    private sealed class Paths(GameSandbox sandbox) : IAppPaths
    {
        public string DataRoot => sandbox.DataRoot;
        public string GameLocalAppData => sandbox.LocalAppData;
        public string OnlyInside => sandbox.Root;
        public string DefaultLibraryRoot(string? gameRoot) => sandbox.LibraryRoot;
        public IReadOnlyList<string> VortexFolders { get; init; } = [];
    }

    private const string Paks = GameFolders.Paks + "/", Mods = GameFolders.Binaries + "/ue4ss/Mods/";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory();
    private readonly GameSandbox _sandbox;
    private ModStore? _store;
    private int _verified;

    public MigrationTests() => _sandbox = GameSandbox.Create(Path.Combine(OperatingSystem.IsMacOS() ? "/private" + _temp.FullName : _temp.FullName, "sandbox"), new SandboxOptions { WriteArchives = false });

    public void Dispose()
    {
        _store?.Dispose();
        FileTools.DeleteTree(_temp.FullName);
    }

    private string Vortex => Path.Combine(_sandbox.Root, "Vortex");
    private void Put(string path, string content) => FileTools.Write(_sandbox.GameFile(path), Encoding.UTF8.GetBytes(content));
    private bool InGame(string path) => File.Exists(_sandbox.GameFile(path));

    private void Download(string name, params (string File, string Content)[] files)
    {
        var path = Path.Combine(Vortex, "downloads", "readyornot", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (file, content) in files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(file).Open());
            writer.Write(content);
        }
    }

    private async Task<(MainViewModel Model, IModManager Manager, FakeShell Shell)> OpenAsync()
    {
        var paths = new Paths(_sandbox);
        _store?.Dispose();
        using (var store = new ModStore(paths))
        {
            store.Load();
            store.SaveSettings(store.Settings with { GameRoot = _sandbox.GameRoot });
        }
        var manager = Composition.CreateManager(paths, store: _store = new ModStore(paths), openWithShell: _ => _verified++);
        var shell = new FakeShell();
        // The window lists what is deleted, and the player agrees.
        shell.FullReset = async () => await manager.FullResetAsync((await manager.PlanFullResetAsync(Ct)).ExtraFiles, null, Ct);
        var model = new MainViewModel(manager, shell) { VortexFolders = [Vortex] };
        await model.StartAsync();
        return (model, manager, shell);
    }

    private void ByHand()
    {
        Put(Paks + "Rifle_P.pak", "rifle");
        Put(Paks + "Hud_P.pak", "hud");
        Put(Mods + "Tool/Scripts/main.lua", "tool");
        Put(GameFolders.Binaries + "/version.dll", "somebody's");
    }

    private string[] LeftInGame() => [.. Directory.GetFiles(_sandbox.GameRoot, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_sandbox.GameRoot, f).Replace('\\', '/')).Except(_sandbox.StockGameFiles().Keys)];

    [Fact]
    public Task From_Vortex_and_by_hand_to_the_original_game() => Headless.Run(async () =>
    {
        ByHand();
        Download("Example-8812-1-0-1797000000.zip", ("Example_P.pak", "from Vortex"));
        Put(Paks + "~mods/AAA/Example_P.pak", "from Vortex");
        var record = GameFolders.ManagedPaks + "/vortex.deployment.json";
        Put(record, """{"files":[{"source":"Example-8812-1-0-1797000000","target":"AAA","relPath":"Example_P.pak"}]}""");
        var (model, _, shell) = await OpenAsync();
        using var _ = model;
        Assert.True(model is { IsVortexLocked: true, CanMigrate: true, OffersVortex: true, OffersTakeOver: false, MigrationWaits: false });
        Assert.False(model.TakeOverCommand.CanExecute(null));

        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Contains("清除部署", model.ResultText);
        Assert.Equal(0, shell.FullResets);
        Assert.Single(model.State!.Mods);

        // The purge in Vortex, and back.
        File.Delete(_sandbox.GameFile(record));
        File.Delete(_sandbox.GameFile(Paks + "~mods/AAA/Example_P.pak"));
        await model.LookForPurgeAsync();
        Assert.True(model is { IsVortexLocked: false, AsksForHandPlaced: true, IsLocked: true, MigrationWaits: true, CanMigrate: true });
        // Looked at and closed again is no decision.
        shell.TakeOver = _ => null;
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.True(model.IsLocked);
        shell.TakeOver = plan => [.. plan.Mods.Where(m => m.Name != "Hud_P").Select(m => new TakeOverMod(m.Name, [m]))];
        await model.ContinueMigrationCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.False(model.IsLocked);
        Assert.Equal((2, 1, 1), (shell.TakeOverWindows, shell.FullResets, _verified));
        Assert.Equal(3, model.State.Mods.Count);
        Assert.Empty(LeftInGame());
        Assert.Contains("迁移完成", model.ResultText);
        Assert.False(model.MigrationWaits);
        Assert.False(model.ContinueMigrationCommand.CanExecute(null));

        foreach (var row in model.Rows.Where(r => r.Row.Mod.Ue4ss is null).ToList()) row.IsEnabled = true;
        await Headless.WaitFor(() => model.State.Mods.Count(m => m.Enabled) == 2, "enabled");
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.True(model is { CanMigrate: false, OffersVortex: false });
        Assert.False(model.MigrateVortexCommand.CanExecute(null) || model.TakeOverCommand.CanExecute(null));
    });

    /// <summary>The page stays over the window until the player decides, also over a restart. Declined, they are deleted with the restore, but not before.</summary>
    [Fact]
    public Task After_Vortex_the_window_is_locked_until_the_player_decides_about_the_rest() => Headless.Run(async () =>
    {
        ByHand();
        Download("Example.zip", ("Example_P.pak", "from Vortex"));
        var record = GameFolders.ManagedPaks + "/vortex.deployment.json";
        Put(record, """{"files":[]}""");
        var (model, _, shell) = await OpenAsync();
        await model.MigrateVortexCommand.ExecuteAsync(null);
        // One lock at a time: first the purge.
        Assert.True(model is { IsVortexLocked: true, AsksForHandPlaced: false });
        File.Delete(_sandbox.GameFile(record));
        model.Dispose();

        (model, _, shell) = await OpenAsync();
        using var _1 = model;
        Assert.True(model is { IsVortexLocked: false, IsLocked: true });
        Assert.False(model.ImportCommand.CanExecute(null) || model.ApplyCommand.CanExecute(null));
        shell.ConfirmsReset = false;
        await model.DeclineHandPlacedCommand.ExecuteAsync(null);
        // Decided. The restore was put off, and that is a hint and no lock.
        Assert.True(model is { IsLocked: false, MigrationWaits: true });
        Assert.False(model.DeclineHandPlacedCommand.CanExecute(null));
        Assert.Equal((0, 1), (shell.TakeOverWindows, shell.FullResets));
        Assert.True(InGame(Paks + "Rifle_P.pak"));
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.False(model.IsLocked);
        shell.ConfirmsReset = true;
        shell.TakeOver = _ => [];
        await model.ContinueMigrationCommand.ExecuteAsync(null);
        Assert.Empty(LeftInGame());
        Assert.Single(model.State!.Mods);
        Assert.False(model.IsLocked || model.MigrationWaits);
    });

    [Fact]
    public Task Nothing_put_in_by_hand_means_no_question() => Headless.Run(async () =>
    {
        Download("Example.zip", ("Example_P.pak", "from Vortex"));
        var (model, _, shell) = await OpenAsync();
        using var _ = model;
        shell.ConfirmsReset = false;
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal((0, 1), (shell.TakeOverWindows, shell.FullResets));
        Assert.True(model is { IsLocked: false, MigrationWaits: true });
        // What somebody puts there later is not what was asked about.
        Put(Paks + "Later_P.pak", "later");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.False(model.IsLocked);
    });

    [Fact]
    public Task Cancelled_all_that_came_in_goes_again_and_the_game_is_not_touched() => Headless.Run(async () =>
    {
        ByHand();
        foreach (var name in new[] { "A", "B", "C" }) Download(name + ".zip", (name + "_P.pak", name), (name + "/Scripts/main.lua", "print(1)"));
        var before = TreeSnapshot.Capture(("game", _sandbox.GameRoot));
        var (model, _, shell) = await OpenAsync();
        using var _ = model;
        Assert.True(model is { OffersVortex: true, OffersTakeOver: true });
        shell.Import = session =>
        {
            if (shell.ImportWindows == 2) model.CancelCommand.Execute(null);
            return new(ImportChoices.Defaults(session.Analysis), null);
        };
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Contains("已经撤回", model.ResultText);
        Assert.True(model is { State.Mods.Count: 0, CanMigrate: true, MigrationWaits: false });
        Assert.Equal((0, 0), (shell.TakeOverWindows, shell.FullResets));
        Assert.Empty(TreeSnapshot.Capture(("game", _sandbox.GameRoot)).DifferencesFrom(before, compareTimes: true));
    });

    /// <summary>What did not come in is still there, and the restore would delete the only copy.</summary>
    [Theory]
    [InlineData("again")]
    [InlineData("without")]
    [InlineData("stop")]
    public Task What_did_not_come_in_is_asked_about_before_the_restore(string answer) => Headless.Run(async () =>
    {
        Put(Paks + "Good_P.pak", "good");
        Put(Paks + "Twice/A/Same_P.pak", "a");
        Put(Paks + "Twice/B/Same_P.pak", "b");
        var (model, _, shell) = await OpenAsync();
        using var _ = model;
        var asked = new List<string>();
        shell.Choose = message =>
        {
            asked.Add(message);
            // The player can put it right meanwhile; here it goes wrong once more.
            return answer switch { "again" when asked.Count == 1 => true, "stop" => null, _ => false };
        };
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Equal(answer == "again" ? 2 : 1, asked.Count);
        Assert.Contains("Twice：", asked[0]);
        Assert.Contains("找不回来", asked[0]);
        Assert.Equal(answer == "stop" ? 0 : 1, shell.FullResets);
        Assert.Equal(answer == "stop", InGame(Paks + "Twice/A/Same_P.pak"));
        // Stopped, all of it goes again, also what had come in before.
        Assert.Equal(answer == "stop" ? 0 : 1, model.State!.Mods.Count);
        Assert.False(model.MigrationWaits);
    });

    [Fact]
    public Task Closing_a_window_on_the_way_deletes_nothing_and_it_can_go_on_later() => Headless.Run(async () =>
    {
        ByHand();
        var (model, _, shell) = await OpenAsync();
        shell.TakeOver = plan => null;
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Equal((1, 0), (shell.TakeOverWindows, shell.FullResets));
        Assert.Empty(model.State!.Mods);

        // Taken over, but the restore is not confirmed.
        shell.TakeOver = plan => [.. plan.Mods.Select(m => new TakeOverMod(m.Name, [m]))];
        shell.ConfirmsReset = false;
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Equal(3, model.State.Mods.Count);
        Assert.True(model.MigrationWaits);
        Assert.True(InGame(Paks + "Rifle_P.pak"));
        Assert.Contains("还没有还原", model.ResultText);
        model.Dispose();

        // Also after a restart. All of it is known, so nothing has to be chosen again.
        (model, _, shell) = await OpenAsync();
        using var reopened = model;
        Assert.True(model is { MigrationWaits: true, CanMigrate: true });
        await model.ContinueMigrationCommand.ExecuteAsync(null);
        Assert.Equal((0, 1), (shell.TakeOverWindows, shell.FullResets));
        Assert.Equal(3, model.State!.Mods.Count);
        Assert.Empty(LeftInGame());
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public Task Applying_before_the_restore_is_asked_about(bool? restore) => Headless.Run(async () =>
    {
        ByHand();
        var (model, _, shell) = await OpenAsync();
        using var _ = model;
        shell.ConfirmsReset = false;
        await model.TakeOverCommand.ExecuteAsync(null);
        shell.ConfirmsReset = true;
        model.Rows.Single(r => r.Name == "Rifle_P").IsEnabled = true;
        await Headless.WaitFor(() => model.HasPending, "something to apply");
        shell.Choose = message => { Assert.Contains("两份", message); return restore; };
        await model.ApplyCommand.ExecuteAsync(null);
        Assert.Equal(restore == true ? 2 : 1, shell.FullResets);
        // Whoever applies all the same is done with it.
        Assert.Equal((restore is null, restore == false), (model.MigrationWaits, Directory.Exists(_sandbox.GameFile(GameFolders.ManagedPaks))));
        Assert.Equal(restore != true, InGame(Paks + "Rifle_P.pak"));
    });

    /// <summary>After an import of their own it is too late, so the way that keeps the old mods comes first.</summary>
    [Theory(DisplayName = "坏了的话：先看到导入，导入以后才知道旧的 Mod 不能再搬")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task What_is_there_already_comes_before_the_first_import(bool vortex, bool byHand) => Headless.Run(async () =>
    {
        if (vortex) Download("A.zip", ("A_P.pak", "A"));
        if (byHand) ByHand();
        var (model, manager, _) = await OpenAsync();
        model.Dispose();
        var window = new MainWindow(manager, new DemoDialogs(), new DemoPageOpener(), paths: new Paths(_sandbox) { VortexFolders = [Vortex] }) { Width = 1000, Height = 640 };
        window.Show();
        await Headless.WaitFor(() => window.Model.ShowNoMods, "start");
        await Headless.Settle();
        Button Named(string name) => window.FindControl<Button>(name)!;
        double Top(Control c) => c.TranslatePoint(default, window)!.Value.Y;

        Assert.Equal((vortex, byHand), (Named("OfferVortexButton").IsEffectivelyVisible, Named("OfferTakeOverButton").IsEffectivelyVisible));
        var first = Named(vortex ? "OfferVortexButton" : byHand ? "OfferTakeOverButton" : "EmptyImportButton");
        // One button is the coloured one: what to do first.
        Assert.Equal([first], new[] { "OfferVortexButton", "OfferTakeOverButton", "EmptyImportButton" }.Select(Named).Where(b => b.IsEffectivelyVisible && b.Classes.Contains("primary")));
        if (vortex || byHand) Assert.True(Top(first) < Top(Named("EmptyImportButton")));
        Assert.True(Named("EmptyImportButton").IsEffectivelyEnabled);
        window.Model.Dispose();
        window.Hide();
    });

    [Fact]
    public Task Without_anything_to_bring_over_nothing_is_offered() => Headless.Run(async () =>
    {
        var (model, _, shell) = await OpenAsync();
        using var _ = model;
        Assert.True(model is { ShowNoMods: true, CanMigrate: true, OffersMigration: false });
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Contains("没有找到", model.ResultText);
        Assert.Equal((0, 0), (shell.TakeOverWindows, shell.FullResets));
    });

    /// <summary>The first round is a part of it: whoever stops in the second one gets back to where they began.</summary>
    [Fact]
    public Task Stopped_while_trying_again_the_first_round_goes_too() => Headless.Run(async () =>
    {
        Download("Good.zip", ("Good_P.pak", "good"));
        FileTools.Write(Path.Combine(Vortex, "downloads", "readyornot", "Bad.zip"), "no archive"u8.ToArray());
        var (model, manager, shell) = await OpenAsync();
        using var _ = model;
        shell.Choose = message =>
        {
            Assert.Contains("Bad.zip", message);
            Assert.Single(manager.State!.Mods);
            return shell.Choices.Count == 1 ? true : null;
        };
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(2, shell.Choices.Count);
        Assert.Contains("已经撤回", model.ResultText);
        Assert.Empty(model.State!.Mods);
        Assert.Equal(0, shell.FullResets);
    });

    /// <summary>A scripts mod needs UE4SS, and Vortex has that among its downloads as well.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_tool_that_came_along_counts_and_goes_again_with_the_others(bool cancel) => Headless.Run(async () =>
    {
        FileTools.Write(Path.Combine(Vortex, "downloads", "readyornot", "A UE4SS.zip"), ScriptArchives.Small(Ue4ssLayout.New).ToZip());
        if (cancel) Download("B.zip", ("B_P.pak", "b"), ("B/Scripts/main.lua", "print(1)"));
        var (model, _, shell) = await OpenAsync();
        using var _1 = model;
        shell.Import = session =>
        {
            if (cancel && !session.Analysis.IsLoaderOnly) model.CancelCommand.Execute(null);
            return new(ImportChoices.Defaults(session.Analysis), null);
        };
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(!cancel, _store!.Loader is not null);
        Assert.Equal(cancel ? 0 : 1, shell.FullResets);
        Assert.Empty(model.State!.Mods);
    });

    /// <summary>Not a download of its own, but in the archive of a mod.</summary>
    [Theory(DisplayName = "坏了的话：取消迁移后说都撤回了，跟着 mod 存进来的 UE4SS 却还在库里")]
    [InlineData(true)]
    [InlineData(false)]
    public Task UE4SS_that_came_with_a_mod_goes_again_with_it(bool cancel) => Headless.Run(async () =>
    {
        var path = Path.Combine(Vortex, "downloads", "readyornot", "A.zip");
        FileTools.Write(path, ScriptArchives.Small(Ue4ssLayout.New).ToZip());
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(zip.CreateEntry("ReadyOrNot/Binaries/Win64/ue4ss/Mods/OfTheAuthor/Scripts/main.lua").Open())) writer.Write("print(1)");
        Download("B.zip", ("B_P.pak", "b"), ("B/Scripts/main.lua", "print(1)"));
        var (model, _, shell) = await OpenAsync();
        using var _1 = model;
        var stored = false;
        shell.Import = session =>
        {
            if (shell.ImportWindows == 2)
            {
                stored = _store!.Loader is not null;
                if (cancel) model.CancelCommand.Execute(null);
            }
            return new(ImportChoices.Defaults(session.Analysis) with { UseBundledLoader = session.CanUseBundledLoader }, null);
        };
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.True(stored);
        Assert.Equal(cancel, model.ResultText.Contains("已经撤回", StringComparison.Ordinal));
        Assert.Equal((cancel ? 0 : 2, !cancel), (model.State!.Mods.Count, _store!.Loader is not null));
    });

    [Fact(DisplayName = "坏了的话：什么都没接管、又取消了还原，却叫人去点一个不存在的“继续迁移”")]
    public Task What_it_says_is_there_to_click_is_there() => Headless.Run(async () =>
    {
        ByHand();
        var (model, _, shell) = await OpenAsync();
        using var _ = model;
        shell.ConfirmsReset = false;
        shell.TakeOver = _ => [];
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Equal((1, false), (shell.FullResets, model.MigrationWaits));
        Assert.DoesNotContain("继续迁移", model.ResultText);
        Assert.Contains("还没有还原", model.ResultText);

        shell.TakeOver = plan => [.. plan.Mods.Where(m => m.Name == "Rifle_P").Select(m => new TakeOverMod(m.Name, [m]))];
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.True(model is { MigrationWaits: true, CanMigrate: true });
        Assert.Contains("继续迁移", model.ResultText);
        Assert.StartsWith("接下来接管", model.MigrationText);

        // An import of their own ends it. Then nothing is promised any more that does not come.
        Download("Own.zip", ("Own_P.pak", "own"));
        await model.ImportPathsAsync([Path.Combine(Vortex, "downloads", "readyornot", "Own.zip")]);
        Assert.True(model is { MigrationWaits: true, CanMigrate: false });
        Assert.Contains("不能再接管", model.MigrationText);
    });

    /// <summary>With the old file still there the mod would be in the game twice.</summary>
    [Fact]
    public Task It_is_not_finished_while_an_old_file_is_still_there() => Headless.Run(async () =>
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Only Windows keeps an open file from being deleted."); return; }
        ByHand();
        var (model, _, shell) = await OpenAsync();
        using var _ = model;
        await using (new FileStream(_sandbox.GameFile(Paks + "Rifle_P.pak"), FileMode.Open, FileAccess.Read, FileShare.Read)) await model.TakeOverCommand.ExecuteAsync(null);
        Assert.True(InGame(Paks + "Rifle_P.pak") && model.MigrationWaits);
        Assert.Contains("还不是原版", model.ResultText);
        await model.ContinueMigrationCommand.ExecuteAsync(null);
        Assert.False(InGame(Paks + "Rifle_P.pak") || model.MigrationWaits);
        Assert.Equal(1, shell.TakeOverWindows);
    });

    /// <summary>Two parts that were bound are one mod in the library. Neither is offered again.</summary>
    [Fact]
    public Task What_was_bound_is_known_later() => Headless.Run(async () =>
    {
        ByHand();
        var (model, _, shell) = await OpenAsync();
        using var _ = model;
        shell.ConfirmsReset = false;
        shell.TakeOver = plan => [new("All of it", [.. plan.Mods])];
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Single(model.State!.Mods);
        // But a script that was changed since then is, or the change would be lost.
        shell.ConfirmsReset = true;
        Put(Mods + "Tool/Scripts/main.lua", "changed since");
        shell.TakeOver = plan => { Assert.Equal(["Tool"], plan.Mods.Where(m => m.SameAs is null).Select(m => m.Name)); return null; };
        await model.ContinueMigrationCommand.ExecuteAsync(null);
        Assert.Equal((2, 1), (shell.TakeOverWindows, shell.FullResets));
        Put(Mods + "Tool/Scripts/main.lua", "tool");
        await model.ContinueMigrationCommand.ExecuteAsync(null);
        Assert.Equal((2, 2), (shell.TakeOverWindows, shell.FullResets));
        Assert.Empty(LeftInGame());
    });

    private sealed class Published(GameSandbox sandbox, string folder) : IAppPaths
    {
        public string DataRoot => sandbox.DataRoot;
        public string GameLocalAppData => sandbox.LocalAppData;
        public string OnlyInside => sandbox.Root;
        public string? ProgramFolder => folder;
        public string DefaultLibraryRoot(string? gameRoot) => Path.Combine(folder, IAppPaths.LibraryFolderName);
    }

    /// <summary>As the author did with a draft: the new version in a folder of its own, "no" to moving the library, and Vortex has deployed again.</summary>
    [Theory(DisplayName = "坏了的话：库里是自己导入的 mod，从另一个文件夹打开新版、选不搬库以后，锁定页还叫人从 Vortex 迁移")]
    [InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public Task Own_mods_in_the_library_of_another_folder_end_the_migration(bool enabled, bool placeIsInTheSettings) => Headless.Run(async () =>
    {
        string Folder(string name)
        {
            var folder = Path.Combine(_sandbox.Root, name);
            FileTools.Write(Path.Combine(folder, "Mirrorgun.exe"), "x"u8.ToArray());
            return folder;
        }
        async Task<(MainViewModel, FakeShell)> Open(string folder)
        {
            _store?.Dispose();
            var paths = new Published(_sandbox, folder);
            var manager = Composition.CreateManager(paths, store: _store = new ModStore(paths), openWithShell: _ => _verified++);
            var shell = new FakeShell { Confirm = false };
            var model = new MainViewModel(manager, shell) { VortexFolders = [Vortex] };
            await model.StartAsync();
            return (model, shell);
        }
        var (old, draft) = (Folder("old"), Folder("draft"));
        using (var store = new ModStore(new Published(_sandbox, old)))
        {
            store.Load();
            store.SaveSettings(store.Settings with { GameRoot = _sandbox.GameRoot, EnableAfterImport = enabled, LibraryRoot = placeIsInTheSettings ? store.LibraryRoot : null });
        }
        Download("Own.zip", ("Own_P.pak", "own"));
        var (model, shell) = await Open(old);
        await model.ImportPathsAsync([Path.Combine(Vortex, "downloads", "readyornot", "Own.zip")]);
        Assert.Single(model.State!.Mods);
        model.Dispose();

        Put(GameFolders.ManagedPaks + "/vortex.deployment.json", """{"files":[]}""");
        for (var start = 0; start < 2; start++)
        {
            (model, shell) = await Open(draft);
            Assert.Equal(start == 0 ? 1 : 0, shell.Confirms.Count);
            Assert.Equal((1, true, false), (model.State!.Mods.Count, model.IsVortexLocked, model.CanMigrate));
            Assert.False(model.MigrateVortexCommand.CanExecute(null));
            model.Dispose();
        }
    });

    [Theory(DisplayName = "坏了的话：Steam 没有开始验证，或者有文件没删掉，关掉窗口后却说迁移完成")]
    [InlineData(true, 0, "迁移完成。等 Steam 验证完")]
    [InlineData(false, 0, "没能让 Steam 开始验证")]
    [InlineData(true, 1, "还不是原版")]
    [InlineData(false, 1, "还不是原版")]
    public Task What_is_left_to_do_is_said_after_the_window_is_closed(bool steam, int left, string said) => Headless.Run(async () =>
    {
        ByHand();
        var (model, manager, shell) = await OpenAsync();
        using var _ = model;
        shell.FullReset = async () => await manager.FullResetAsync((await manager.PlanFullResetAsync(Ct)).ExtraFiles, null, Ct) with { SteamStarted = steam, Left = left };
        await model.TakeOverCommand.ExecuteAsync(null);
        Assert.Contains(said, model.ResultText);
        Assert.Equal(steam && left == 0, model.ResultText.Contains("迁移完成"));
    });
}
