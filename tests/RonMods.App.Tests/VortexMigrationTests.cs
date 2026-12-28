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
        var manager = Composition.CreateManager(paths, library);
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

        // Even if nothing can be imported, show the affected source instead of an empty-list hint.
        File.Delete(pak);
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(2, shell.Errors.Count);
        Assert.Contains(Source, shell.Errors[^1].Message);
        Assert.Contains("Example.pak", shell.Errors[^1].Message);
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
        await Assert.ThrowsAsync<ManagerException>(() => VortexMigration.CopyAsync(package, _temp.FullName, Ct));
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
        var outside = Path.Combine(_temp.FullName, Manifest);
        File.WriteAllText(outside, """{"files":[]}""");
        Assert.Throws<ManagerException>(() => VortexMigration.Scan(Game, Report(outside), Ct));
        Assert.Empty(VortexMigration.Scan(Game, Report(), Ct).Packages);
    }

    [Theory]
    [InlineData("symlink_activator")]
    [InlineData("symlink_activator_elevated")]
    public void Rejects_a_mismatched_staging_marker_and_non_links(string method)
    {
        var staging = Directory.CreateDirectory(Path.Combine(_temp.FullName, "staging")).FullName;
        var marker = Path.Combine(staging, "__vortex_staging_folder");
        File.WriteAllText(marker, """{"game":"readyornot","instance":"other"}""");
        Write("a.pak", "original");
        var manifest = Write(Manifest, JsonSerializer.Serialize(new
        {
            deploymentMethod = method, stagingPath = staging, targetPath = GameRoot, instance = "mine",
            files = new[] { new { source = "A", relPath = "a.pak" } }
        }));
        Assert.Throws<ManagerException>(() => VortexMigration.Scan(Game, Report(manifest), Ct));
        File.WriteAllText(marker, """{"game":"readyornot","instance":"mine"}""");
        using var record = JsonDocument.Parse(File.ReadAllText(manifest));
        Assert.Equal(staging, VortexMigration.Staging(record.RootElement, manifest));
        Assert.Throws<ManagerException>(() => VortexMigration.Scan(Game, Report(manifest), Ct));
    }

    [Theory]
    [InlineData("symlink_activator")]
    [InlineData("symlink_activator_elevated")]
    public async Task Copies_verified_links_using_the_staged_file_timestamp(string method)
    {
        var staging = Directory.CreateDirectory(Path.Combine(_temp.FullName, "staging")).FullName;
        File.WriteAllText(Path.Combine(staging, "__vortex_staging_folder"), """{"game":"readyornot","instance":"mine"}""");
        var original = Path.Combine(Directory.CreateDirectory(Path.Combine(staging, "A")).FullName, "a.pak");
        File.WriteAllText(original, "payload");
        File.SetLastWriteTimeUtc(original, DateTime.UnixEpoch.AddDays(20000));
        var time = new DateTimeOffset(File.GetLastWriteTimeUtc(original)).ToUnixTimeMilliseconds();
        var manifest = Write(Manifest, JsonSerializer.Serialize(new
        {
            deploymentMethod = method, stagingPath = staging, targetPath = GameRoot, instance = "mine",
            files = new[] { new { source = "A", target = "AAA-A", relPath = "a.pak", time } }
        }));
        var deployed = Path.Combine(Directory.CreateDirectory(Path.Combine(GameRoot, "AAA-A")).FullName, "a.pak");
        try { File.CreateSymbolicLink(deployed, original); }
        catch (Exception ex) when (ex is UnauthorizedAccessException || (ex is IOException && (ex.HResult & 0xffff) == 1314))
        {
            Assert.Skip("这个系统不允许当前用户创建符号链接");
        }
        var scan = VortexMigration.Scan(Game, Report(manifest), Ct);
        Assert.Empty(scan.Skipped);
        var copy = await VortexMigration.CopyAsync(Assert.Single(scan.Packages), _temp.FullName, Ct);
        Assert.Equal("payload", File.ReadAllText(Path.Combine(copy, "AAA-A", "a.pak")));
        Assert.NotNull(new FileInfo(deployed).LinkTarget);
        File.Delete(deployed);
        File.CreateSymbolicLink(deployed, Write("wrong.pak", "different file"));
        Assert.Throws<ManagerException>(() => VortexMigration.Scan(Game, Report(manifest), Ct));
    }

    [Fact]
    public void Personal_saves_are_not_migration_sources()
    {
        Directory.CreateDirectory(Game.LocalAppDataPath);
        var manifest = Path.Combine(Game.LocalAppDataPath, Manifest);
        File.WriteAllText(manifest, """{"files":[{"source":"A","relPath":"Saved/SaveGames/player.sav"}]}""");
        Assert.Empty(VortexMigration.Scan(Game, Report(manifest), Ct).Packages);
    }

    [Fact]
    public void Sorts_pak_sources_by_deployed_path_and_keeps_other_sources_in_place()
    {
        Write("ZZZZ-last/z.PAK", "z");
        Write("audio.bank", "audio");
        Write("AAB-middle/m.pak", "m");
        Write("aaa-first/f.pak", "f");
        var path = Write(Manifest, """
            {"files":[
                {"source":"A","target":"ZZZZ-last","relPath":"z.PAK"},
                {"source":"Sound","relPath":"audio.bank"},
                {"source":"B","target":"AAB-middle","relPath":"m.pak"},
                {"source":"C","target":"aaa-first","relPath":"f.pak"}
            ]}
            """);
        var scan = VortexMigration.Scan(Game, Report(path), Ct);
        Assert.Empty(scan.Skipped);
        Assert.Equal(["C", "Sound", "B", "A"], scan.Packages.Select(p => p.Source));
    }

    [Fact]
    public void Missing_files_skip_the_whole_source_across_manifests_only_once()
    {
        Write("a.pak", "first");
        Write("b.pak", "second");
        var a = Write(Manifest, """{"files":[{"source":"A","relPath":"a.pak"},{"source":"B","relPath":"b.pak"}]}""");
        var b = Write("sub/" + Manifest, """{"files":[{"source":"A","relPath":"lost.bank"},{"source":"A","relPath":"missing.mp4"}]}""");
        var scan = VortexMigration.Scan(Game, Report(a, b), Ct);
        Assert.Equal("B", Assert.Single(scan.Packages).Source);
        Assert.Contains("lost.bank", Assert.Single(scan.Skipped));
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
            Assert.Contains("audio.bank", Assert.Single(scan.Skipped));
        }
        else
        {
            Assert.Empty(scan.Skipped);
            Assert.Equal(2, Assert.Single(scan.Packages).Files.Count);
        }
    }
}
