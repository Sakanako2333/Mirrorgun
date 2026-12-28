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
    private string GameRoot => Path.Combine(_temp.FullName, "game");
    private GameInstall Game => new(GameRoot, Path.Combine(_temp.FullName, "local"), null, null);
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
    public Task Import_copies_only_deployed_files_and_leaves_existing_mods_alone() => Headless.Run(async () =>
    {
        var paths = new Paths(_temp.FullName);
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
        var package = Assert.Single(VortexMigration.Scan(Game, Report(a, a, b), Ct));
        Assert.Equal(2, package.Files.Count);
        File.WriteAllText(second, "changed while confirming");
        await Assert.ThrowsAsync<ManagerException>(() => VortexMigration.CopyAsync(package, _temp.FullName, Ct));
        Assert.Throws<OperationCanceledException>(() => VortexMigration.Scan(Game, Report(a), new CancellationToken(true)));
    }

    [Theory]
    [InlineData("..", "", "a.pak")]
    [InlineData("A", "../other", "a.pak")]
    [InlineData("A", "", "sub/../a.pak")]
    [InlineData("A", "", "C:\\a.pak")]
    [InlineData("A", "", "missing.pak")]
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
        var outside = Path.Combine(_temp.FullName, Manifest);
        File.WriteAllText(outside, """{"files":[]}""");
        Assert.Throws<ManagerException>(() => VortexMigration.Scan(Game, Report(outside), Ct));
        Assert.Empty(VortexMigration.Scan(Game, Report(), Ct));
    }

    [Fact]
    public void Rejects_a_mismatched_staging_marker_and_non_links()
    {
        var staging = Directory.CreateDirectory(Path.Combine(_temp.FullName, "staging")).FullName;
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
        Assert.Throws<ManagerException>(() => VortexMigration.Scan(Game, Report(manifest), Ct));
    }

    [Fact]
    public void Personal_saves_are_not_migration_sources()
    {
        Directory.CreateDirectory(Game.LocalAppDataPath);
        var manifest = Path.Combine(Game.LocalAppDataPath, Manifest);
        File.WriteAllText(manifest, """{"files":[{"source":"A","relPath":"Saved/SaveGames/player.sav"}]}""");
        Assert.Empty(VortexMigration.Scan(Game, Report(manifest), Ct));
    }
}
