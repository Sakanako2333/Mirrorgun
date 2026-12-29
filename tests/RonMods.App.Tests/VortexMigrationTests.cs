using System.Text.Json;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Library;

namespace RonMods.App.Tests;

public sealed class VortexMigrationTests : IDisposable
{
    private sealed class Paths(string root) : IAppPaths
    {
        public string DataRoot => Path.Combine(root, "data");
        public string GameLocalAppData => Path.Combine(root, "local");
        public string DefaultLibraryRoot(string? gameRoot) => Path.Combine(root, "library");
    }

    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory();
    /// <summary>Temporary folders on a Mac are behind a link themselves, and links on the way are refused.</summary>
    private string Root => OperatingSystem.IsMacOS() ? "/private" + _temp.FullName : _temp.FullName;
    private string GameRoot => Path.Combine(Root, "game");
    private GameInstall Game => new(GameRoot, Path.Combine(Root, "local"), null, null);
    private const string Source = "Example 8812 1.1 2026-12-04T18-47Z 8Xjir3Hba";
    private const string Manifest = "vortex.deployment.json";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _temp.Delete(true);

    private string Write(string relative, string content)
    {
        var path = Path.Combine(GameRoot, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static EnvironmentReport Report(params string[] paths) =>
        new([new(EnvironmentFindingKind.VortexManaged, IssueSeverity.Warning, "", paths)], []);

    [Fact]
    public void Missing_files_skip_the_whole_source_across_manifests_only_once()
    {
        Write("a.pak", "first");
        Write("b.pak", "second");
        var a = Write(Manifest, """{"files":[{"source":"A","relPath":"a.pak"},{"source":"B","relPath":"b.pak"}]}""");
        var b = Write("sub/" + Manifest, """{"files":[{"source":"A","relPath":"lost.bank"},{"source":"A","relPath":"missing.mp4"}]}""");
        var scan = VortexMigration.Scan(Game, Report(a, b), Ct);
        Assert.Equal("B", Assert.Single(scan.Packages).Source);
        Assert.Contains("lost.bank", Assert.Single(scan.Unusable).Reason);
        Write("sub/" + Manifest, """{"files":[{"source":"A","relPath":"lost.bank"},{"source":"A","relPath":"../a.pak"}]}""");
        Assert.Throws<ManagerException>(() => VortexMigration.Scan(Game, Report(a, b), Ct));
    }

    [Theory]
    [InlineData(-1000, true)]
    [InlineData(-999, false)]
    [InlineData(0, false)]
    [InlineData(999, false)]
    [InlineData(1000, true)]
    public void Checks_both_sides_of_the_one_second_tolerance(int delta, bool changed)
    {
        Write("mod.pak", "mod");
        var audio = Write("audio.bank", "audio");
        File.SetLastWriteTimeUtc(audio, DateTime.UnixEpoch.AddDays(20000));
        var time = new DateTimeOffset(File.GetLastWriteTimeUtc(audio)).ToUnixTimeMilliseconds() + delta;
        var path = Write(Manifest, JsonSerializer.Serialize(new
        {
            files = new object[] { new { source = "A", relPath = "mod.pak" }, new { source = "A", relPath = "audio.bank", time } }
        }));
        var scan = VortexMigration.Scan(Game, Report(path), Ct);
        if (changed)
        {
            Assert.Empty(scan.Packages);
            Assert.Equal("A", Assert.Single(scan.Unusable).Source);
        }
        else
        {
            Assert.Empty(scan.Unusable);
            Assert.Equal(2, Assert.Single(scan.Packages).Files.Count);
        }
    }

    [Fact]
    public Task Import_copies_only_deployed_files_and_leaves_existing_mods_alone() => Headless.Run(async () =>
    {
        var paths = new Paths(Root);
        Write("ReadyOrNot.exe", "");
        var pak = Write(GameFolders.ManagedPaks + "/AAA-Example/Example.pak", "deployed");
        Write(GameFolders.ManagedPaks + "/AAA-Example/unrelated.pak", "unrelated");
        var manifest = Write(GameFolders.ManagedPaks + "/vortex.deployment.ue4-sortable-modtype.json",
            JsonSerializer.Serialize(new { files = new[] { new { source = Source, target = "AAA-Example", relPath = "Example.pak" } } }));
        var original = File.ReadAllText(manifest);
        using (var store = new ModStore(paths))
        {
            store.Load();
            store.SaveSettings(store.Settings with { GameRoot = GameRoot, EnableAfterImport = true });
        }
        var shell = new FakeShell { Confirm = false };
        using var library = new ModStore(paths);
        var manager = Composition.CreateManager(paths, store: library);
        using var model = new MainViewModel(manager, shell);
        await model.StartAsync();
        Assert.Equal(GameRoot, model.State!.Game!.RootPath);
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Single(shell.Confirms);
        Assert.Empty(model.State.Mods);
        shell.Confirm = true;
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        var row = Assert.Single(model.State.Mods);
        Assert.False(row.Enabled);
        Assert.True(model.State.Settings.EnableAfterImport);
        Assert.Equal(8812, row.Mod.Source.NexusModId);
        var file = Assert.Single(row.Mod.InstallFiles);
        Assert.Equal("deployed", File.ReadAllText(Path.Combine(model.State.LibraryRoot, "mods", row.Mod.FolderName, file.LibraryPath)));
        Assert.Equal(original, File.ReadAllText(manifest));
        Assert.Equal("deployed", File.ReadAllText(pak));
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(row.Mod.Id, Assert.Single(model.State.Mods).Mod.Id);
        Assert.Single(shell.Errors);
    });

    [Fact]
    public async Task Combines_sources_across_manifests_and_rechecks_changes()
    {
        Write("a.pak", "first");
        var second = Write("sub/b.pak", "second");
        var a = Write(Manifest, """{"files":[{"source":"A","relPath":"a.pak","target":""}]}""");
        var b = Write("sub/" + Manifest, """{"files":[{"source":"A","relPath":"b.pak"}]}""");
        var package = Assert.Single(VortexMigration.Scan(Game, Report(a, a, b), Ct).Packages);
        Assert.Equal(2, package.Files.Count);
        File.WriteAllText(second, "changed while confirming");
        await Assert.ThrowsAsync<ManagerException>(() => VortexMigration.CopyAsync(package, Root, Ct));
        Assert.Throws<OperationCanceledException>(() => VortexMigration.Scan(Game, Report(a), new CancellationToken(true)));
    }

    [Theory]
    [InlineData("..", "", "a.pak")]
    [InlineData("A", "../other", "a.pak")]
    [InlineData("A", "", "sub/../a.pak")]
    [InlineData("A", "", "C:\\a.pak")]
    public void Rejects_invalid_records(string source, string target, string relPath)
    {
        Write("a.pak", "original");
        var manifest = Write(Manifest, JsonSerializer.Serialize(new { files = new[] { new { source, target, relPath } } }));
        Assert.Throws<ManagerException>(() => VortexMigration.Scan(Game, Report(manifest), Ct));
    }

    [Fact]
    public void Rejects_malformed_or_external_manifests()
    {
        var broken = Write(Manifest, "{");
        Assert.Throws<ManagerException>(() => VortexMigration.Scan(Game, Report(broken), Ct));
        var outside = Path.Combine(Root, Manifest);
        File.WriteAllText(outside, """{"files":[]}""");
        Assert.Throws<ManagerException>(() => VortexMigration.Scan(Game, Report(outside), Ct));
        Assert.Empty(VortexMigration.Scan(Game, Report(), Ct).Packages);
    }

    [Fact]
    public void Rejects_a_mismatched_staging_marker_and_skips_non_links()
    {
        var staging = Directory.CreateDirectory(Path.Combine(Root, "staging")).FullName;
        var marker = Path.Combine(staging, "__vortex_staging_folder");
        File.WriteAllText(marker, """{"game":"readyornot","instance":"other"}""");
        Write("a.pak", "original");
        var manifest = Write(Manifest, JsonSerializer.Serialize(new
        {
            deploymentMethod = "symlink_activator", stagingPath = staging, targetPath = GameRoot, instance = "mine",
            files = new[] { new { source = "A", relPath = "a.pak" } }
        }));
        Assert.Throws<ManagerException>(() => VortexMigration.Scan(Game, Report(manifest), Ct));
        File.WriteAllText(marker, """{"game":"readyornot","instance":"mine"}""");
        var found = VortexMigration.Scan(Game, Report(manifest), Ct);
        Assert.Empty(found.Packages);
        Assert.Equal("A", Assert.Single(found.Unusable).Source);
    }

    [Theory]
    [InlineData("symlink_activator")]
    [InlineData("symlink_activator_elevated")]
    public async Task Both_kinds_of_symlink_deployment_are_followed_to_the_staging_folder(string method)
    {
        var (root, game) = (Root, Game);
        var staging = Path.Combine(root, "staging");
        Directory.CreateDirectory(Path.Combine(staging, "A"));
        Directory.CreateDirectory(game.RootPath);
        File.WriteAllText(Path.Combine(staging, "__vortex_staging_folder"), """{"game":"readyornot","instance":"mine"}""");
        File.WriteAllText(Path.Combine(staging, "A", "a.pak"), "staged");
        try { File.CreateSymbolicLink(Path.Combine(game.RootPath, "a.pak"), Path.Combine(staging, "A", "a.pak")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Assert.Skip("Windows does not let this user make links."); }
        var manifest = Path.Combine(game.RootPath, Manifest);
        File.WriteAllText(manifest, JsonSerializer.Serialize(new
        {
            deploymentMethod = method, stagingPath = staging, targetPath = game.RootPath, instance = "mine",
            files = new[] { new { source = "A", relPath = "a.pak", time = Time(Path.Combine(staging, "A", "a.pak")) } }
        }));
        var found = VortexMigration.Scan(game, Report(manifest), Ct);
        Assert.Empty(found.Unusable);
        var folder = await VortexMigration.CopyAsync(Assert.Single(found.Packages), Path.Combine(root, "copy"), Ct);
        Assert.Equal("staged", File.ReadAllText(Path.Combine(folder, "a.pak")));
        Assert.False(File.GetAttributes(Path.Combine(folder, "a.pak")).HasFlag(FileAttributes.ReparsePoint));

        // A link that leads anywhere else is never followed.
        File.WriteAllText(Path.Combine(root, "private.txt"), "private");
        File.Delete(Path.Combine(game.RootPath, "a.pak"));
        File.CreateSymbolicLink(Path.Combine(game.RootPath, "a.pak"), Path.Combine(root, "private.txt"));
        Assert.Empty(VortexMigration.Scan(game, Report(manifest), Ct).Packages);
    }

    private static long Time(string path) => new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeSeconds() * 1000;

    [Fact]
    public void The_load_order_of_Vortex_is_kept()
    {
        foreach (var file in new[] { "~mods/AAB-first/z.pak", "~mods/aac-second/a.pak", "~mods/ZZZZ-last/b.pak", "sound.bank" }) Write(file, "x");
        var manifest = Write(Manifest, """
            {"files":[{"source":"last","relPath":"b.pak","target":"~mods/ZZZZ-last"},{"source":"second","relPath":"a.pak","target":"~mods/aac-second"},
            {"source":"sound","relPath":"sound.bank"},{"source":"first","relPath":"z.pak","target":"~mods/AAB-first"}]}
            """);
        Assert.Equal(["sound", "first", "second", "last"], VortexMigration.Scan(Game, Report(manifest), Ct).Packages.Select(p => p.Source));
    }

    [Fact]
    public void A_mod_that_is_not_complete_any_more_is_left_out_alone()
    {
        var good = Write("good.pak", "x");
        var half = Write("half.pak", "x");
        var verified = Write("verified.bank", "the original of the game");
        File.SetLastWriteTimeUtc(verified, DateTime.UtcNow.AddDays(-30));
        var manifest = Write(Manifest, JsonSerializer.Serialize(new
        {
            files = new object[]
            {
                new { source = "good", relPath = "good.pak", time = Time(good) },
                new { source = "half", relPath = "gone.pak", time = 0 },
                new { source = "half", relPath = "half.pak", time = Time(half) },
                new { source = "verified", relPath = "verified.bank", time = Time(good) },
            }
        }));
        var found = VortexMigration.Scan(Game, Report(manifest), Ct);
        Assert.Equal("good", Assert.Single(found.Packages).Source);
        Assert.Equal(["half", "verified"], found.Unusable.Select(u => u.Source));
        Assert.Contains("gone.pak", found.Unusable[0].Reason);
        Assert.Contains("Steam", found.Unusable[1].Reason);
    }

    [Fact]
    public Task Mods_that_cannot_be_copied_are_listed_with_the_reason() => Headless.Run(async () =>
    {
        var manifest = Write(Manifest, """{"files":[{"source":"half","relPath":"gone.pak"}]}""");
        var shell = new FakeShell();
        var manager = new HookedManager { Adjust = s => s with { Game = Game, Environment = Report(manifest) } };
        var model = new MainViewModel(manager, shell);
        await model.StartAsync();
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Contains("half：", Assert.Single(shell.Errors).Message);
        Assert.Empty(shell.Confirms);

        Write("good.pak", "x");
        File.WriteAllText(manifest, """{"files":[{"source":"half","relPath":"gone.pak"},{"source":"good","relPath":"good.pak"}]}""");
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Contains("另有 1 个来源", Assert.Single(shell.Confirms));
        Assert.Contains("CommitImport", manager.Calls);
        Assert.Contains("gone.pak", shell.Errors[^1].Message);
    });

    [Fact]
    public Task Files_beside_the_saves_are_not_copied_but_named() => Headless.Run(async () =>
    {
        Write("good.pak", "x");
        var folder = Path.Combine(Game.LocalAppDataPath, "Saved");
        foreach (var file in new[] { "Paks/more.pak", "Config/Windows/Engine.ini", "SaveGames/player.sav" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!);
            File.WriteAllText(Path.Combine(folder, file), "x");
        }
        var manifest = Write(Manifest, """{"files":[{"source":"good","relPath":"good.pak"}]}""");
        var local = Path.Combine(folder, Manifest);
        File.WriteAllText(local, """{"files":[{"source":"good","relPath":"Paks/more.pak"},{"source":"good","relPath":"SaveGames/player.sav"},{"source":"Sharp","relPath":"Config/Windows/Engine.ini"}]}""");
        var shell = new FakeShell();
        var manager = new HookedManager { Adjust = s => s with { Game = Game, Environment = Report(manifest, local) } };
        using var model = new MainViewModel(manager, shell);
        await model.StartAsync();
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Contains("CommitImport", manager.Calls);
        var (title, message) = Assert.Single(shell.Errors);
        Assert.Contains("2 项未迁移", title);
        Assert.Contains(@"Sharp：存档位置里只搬 pak，这些文件没有搬过来：Saved\Config\Windows\Engine.ini", message);
        Assert.Contains(@"good：存档位置里只搬 pak，这些文件没有搬过来：Saved\SaveGames\player.sav", message);
        Assert.DoesNotContain("more.pak", message);

        // Also when there is nothing else.
        File.WriteAllText(manifest, """{"files":[]}""");
        File.WriteAllText(local, """{"files":[{"source":"Sharp","relPath":"Config/Windows/Engine.ini"}]}""");
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Contains("Engine.ini", shell.Errors[^1].Message);
        Assert.Single(shell.Confirms);
    });

    [Fact]
    public void Personal_saves_are_not_migration_sources()
    {
        Directory.CreateDirectory(Game.LocalAppDataPath);
        var manifest = Path.Combine(Game.LocalAppDataPath, Manifest);
        File.WriteAllText(manifest, """{"files":[{"source":"A","relPath":"Saved/SaveGames/player.sav"}]}""");
        Assert.Empty(VortexMigration.Scan(Game, Report(manifest), Ct).Packages);
    }
}
