using System.IO.Compression;
using System.Text.Json;
using RonMods.App.ViewModels;
using RonMods.Contracts;
using RonMods.Library;
using RonMods.Ui;

namespace RonMods.App.Tests;

/// <summary>What Vortex has downloaded is imported from there. Nothing of Vortex or of the game is touched.</summary>
public sealed class VortexMigrationTests : IDisposable
{
    private sealed class Paths(string root) : IAppPaths
    {
        public string DataRoot => Path.Combine(root, "data");
        public string GameLocalAppData => Path.Combine(root, "local");
        public string DefaultLibraryRoot(string? gameRoot) => Path.Combine(root, "library");
    }

    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory();
    private string Root => OperatingSystem.IsMacOS() ? "/private" + _temp.FullName : _temp.FullName;
    private string GameRoot => Path.Combine(Root, "game");
    private string Vortex => Path.Combine(Root, "Vortex");
    private string Downloads => Path.Combine(Vortex, "downloads", "readyornot");
    private const string Manifest = "vortex.deployment.json";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _temp.Delete(true);

    private static string Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string InGame(string relative, string content) => Write(Path.Combine(GameRoot, relative), content);

    private string Zip(string name, params (string File, string Content)[] files) => ZipIn(Downloads, name, files);

    private static string ZipIn(string folder, string name, params (string File, string Content)[] files)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (file, content) in files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(file).Open());
            writer.Write(content);
        }
        return path;
    }

    /// <summary>The record of a deployment, with a file of each of these mods.</summary>
    private string Record(params string[] sources) => InGame(Manifest, JsonSerializer.Serialize(new { gameId = "readyornot", files = sources.Select((s, i) => new { source = s, relPath = $"{i}.pak" }) }));

    /// <summary>The copy Vortex writes of its settings, with what else is in it.</summary>
    private string Backup(string name, string? downloads, params (string Mod, string Archive)[] mods) => Write(Path.Combine(Vortex, "temp", "state_backups_full", name), JsonSerializer.Serialize(new
    {
        confidential = new { account = new { nexus = new { APIKey = "secret" } } },
        settings = new { downloads = downloads is null ? new Dictionary<string, object>() : new Dictionary<string, object> { ["path"] = downloads, ["maxParallelDownloads"] = 1 } },
        persistent = new
        {
            mods = new { readyornot = mods.Select((m, i) => (m, i)).ToDictionary(m => "id" + m.i, m => new { archiveId = "dl" + m.i, installationPath = m.m.Mod }) },
            downloads = new { files = mods.Select((m, i) => (m, i)).ToDictionary(m => "dl" + m.i, m => new { localPath = m.m.Archive, game = new[] { "readyornot" } }) },
        },
    }));

    private VortexDownloads Look(string? picked = null, IEnumerable<ModPackage>? library = null, params string[] records) => VortexFolder.Look([Vortex, Path.Combine(Root, "ProgramData", "vortex")], picked, records, library ?? [], Ct);

    private static string[] Names(VortexDownloads found) => [.. found.Archives.Select(a => Path.GetFileName(a.Path))];

    // ---- finding them ----

    [Fact]
    public void Without_settings_the_usual_place_is_taken_and_only_finished_downloads_are_listed()
    {
        Assert.Null(Look().Folder);
        Assert.Empty(Look().Archives);
        Zip("B.zip", ("b.pak", "b"));
        foreach (var name in new[] { "a.7z", "c.RAR", "__vortex_tmp_123.zip", "notes.txt", "__vortex_downloads_folder" }) Write(Path.Combine(Downloads, name), "x");
        Write(Path.Combine(Vortex, "downloads", "skyrim", "other.zip"), "x");
        Directory.CreateDirectory(Path.Combine(Downloads, "folder.zip"));
        var found = Look();
        Assert.Equal(Downloads, found.Folder);
        Assert.Equal(["a.7z", "B.zip", "c.RAR"], Names(found));
        Assert.DoesNotContain(found.Archives, a => a.InUse || a.MayBeInLibrary);
        Assert.False(found.MarksMayBeMissing);
    }

    [Theory]
    [InlineData("full")]
    [InlineData("userdata")]
    [InlineData("relative")]
    public void The_folder_the_player_has_chosen_in_Vortex_is_found(string kind)
    {
        Zip("usual.zip", ("a.pak", "a"));
        var chosen = kind == "full" ? Path.Combine(Root, "D", "Vortex Mods") : Path.Combine(Vortex, "mine");
        ZipIn(Path.Combine(chosen, "readyornot"), "mine.zip", ("a.pak", "a"));
        Backup("hourly.json", kind switch { "full" => chosen, "userdata" => Path.Combine("{USERDATA}", "mine"), _ => "mine" });
        Assert.Equal(["mine.zip"], Names(Look()));
    }

    [Fact]
    public void Old_or_broken_settings_do_not_hide_the_usual_place()
    {
        Zip("usual.zip", ("a.pak", "a"));
        var old = Backup("manual.json", Path.Combine(Root, "gone"));
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));
        Assert.Equal(["usual.zip"], Names(Look()));
        // The newest was interrupted; the one before it knows.
        ZipIn(Path.Combine(Root, "gone", "readyornot"), "moved.zip", ("a.pak", "a"));
        Write(Path.Combine(Vortex, "temp", "state_backups_full", "hourly.json"), "{ \"settings\": {");
        Assert.Equal(["moved.zip"], Names(Look()));
        foreach (var strange in new[] { "[]", "null", "{\"settings\":[],\"persistent\":{\"mods\":{\"readyornot\":{\"a\":1}},\"downloads\":3}}", "{\"settings\":{\"downloads\":{\"path\":7}}}" })
        {
            Write(Path.Combine(Vortex, "temp", "state_backups_full", "hourly.json"), strange);
            Assert.Equal(["usual.zip"], Names(Look()));
        }
    }

    [Fact]
    public void Several_accounts_share_a_folder_of_their_own()
    {
        var shared = Path.Combine(Root, "ProgramData", "vortex", "downloads", "readyornot");
        Directory.CreateDirectory(Downloads);
        ZipIn(shared, "shared.zip", ("a.pak", "a"));
        Assert.Equal(shared, Look().Folder);
    }

    [Fact]
    public void The_player_can_pick_the_folder_of_the_game_or_the_one_above_it()
    {
        var mine = Path.Combine(Root, "mine");
        ZipIn(Path.Combine(mine, "readyornot"), "a.zip", ("a.pak", "a"));
        ZipIn(mine, "above.zip", ("a.pak", "a"));
        Assert.Equal(["a.zip"], Names(Look(mine)));
        Assert.Equal(["a.zip"], Names(Look(Path.Combine(mine, "readyornot"))));
        Assert.Null(Look(Path.Combine(Root, "not there")).Folder);
    }

    [Fact]
    public void What_is_in_use_is_marked_and_what_has_no_archive_is_named()
    {
        foreach (var name in new[] { "By settings.zip", "By name-1-0.7z", "Twice.zip", "Unused.zip" }) Zip(name, ("a.pak", "a"));
        Backup("hourly.json", null, ("Renamed by the player", "By settings.zip"), ("Deleted", "no longer there.zip"));
        var record = Record("Renamed by the player", "By name-1-0", "Twice+Red", "Deleted", "Nobody knows");
        var found = Look(null, null, record);
        Assert.Equal(["By name-1-0.7z", "By settings.zip", "Twice.zip"], found.Archives.Where(a => a.InUse).Select(a => Path.GetFileName(a.Path)));
        Assert.Equal("Unused.zip", Names(found)[^1]);
        Assert.Equal(["Deleted", "Nobody knows"], found.WithoutArchive);
        Assert.False(found.MarksMayBeMissing);

        // One record that cannot be read costs marks, not the import.
        var broken = InGame("sub/" + Manifest, "{ broken");
        found = Look(null, null, record, broken, Path.Combine(GameRoot, "gone.json"));
        Assert.True(found.MarksMayBeMissing);
        Assert.Equal(4, found.Archives.Count);
        Assert.Equal(3, found.Archives.Count(a => a.InUse));
        var other = InGame("other/" + Manifest, """{"gameId":"skyrim","files":[{"source":"Unused","relPath":"a"}]}""");
        Assert.DoesNotContain(Look(null, null, other).Archives, a => a.InUse);
    }

    /// <summary>Somebody used Vortex alone before, and now with others on the same computer. The same name is another file there.</summary>
    [Fact]
    public void The_downloads_of_the_installation_that_is_in_the_game_count()
    {
        var shared = Path.Combine(Root, "ProgramData", "vortex", "downloads");
        Zip("Rifle.zip", ("a.pak", "old"));
        ZipIn(Path.Combine(shared, "readyornot"), "Rifle.zip", ("a.pak", "new"));
        Write(Path.Combine(Vortex, "downloads", "__vortex_downloads_folder"), """{"instance":"alone"}""");
        Write(Path.Combine(shared, "__vortex_downloads_folder"), """{"instance":"shared"}""");
        string Of(string instance) => InGame(Manifest, $$"""{"gameId":"readyornot","instance":"{{instance}}","files":[{"source":"Rifle","relPath":"a.pak"}]}""");
        Assert.Equal(Path.Combine(shared, "readyornot"), Look(null, null, Of("shared")).Folder);
        var alone = Look(null, null, Of("alone"));
        Assert.Equal(Downloads, alone.Folder);
        Assert.True(Assert.Single(alone.Archives).InUse);
        // Of an installation that is not here nothing is known, so nothing is marked.
        var other = Look(null, null, Of("another computer"));
        Assert.False(Assert.Single(other.Archives).InUse);
        Assert.Equal(["Rifle"], other.WithoutArchive);
        Assert.False(Assert.Single(Look(Path.Combine(Vortex, "downloads"), null, Of("shared")).Archives).InUse);
    }

    [Fact]
    public void An_archive_that_is_known_to_be_gone_is_not_replaced_by_one_with_a_similar_name()
    {
        Zip("Rifle.zip", ("a.pak", "a"));
        Backup("hourly.json", null, ("Rifle", "Rifle-1234-v2.7z"));
        var found = Look(null, null, Record("Rifle"));
        Assert.False(Assert.Single(found.Archives).InUse);
        Assert.Equal(["Rifle"], found.WithoutArchive);
        // Where only the name tells, all that have it are marked.
        File.Delete(Path.Combine(Vortex, "temp", "state_backups_full", "hourly.json"));
        Zip("Rifle.7z", ("a.pak", "a"));
        Assert.Equal(2, Look(null, null, Record("Rifle")).Archives.Count(a => a.InUse));
    }

    [Fact]
    public void A_folder_of_the_settings_that_cannot_be_reached_is_named()
    {
        Zip("usual.zip", ("a.pak", "a"));
        var chosen = Path.Combine(Root, "not connected");
        Backup("hourly.json", chosen);
        var found = Look();
        Assert.Equal((Downloads, Path.Combine(chosen, "readyornot")), (found.Folder, found.MissingFolder));
        ZipIn(Path.Combine(chosen, "readyornot"), "mine.zip", ("a.pak", "a"));
        Assert.Null(Look().MissingFolder);
    }

    /// <summary>A real copy of the settings in a sandbox must not lead to the real downloads.</summary>
    [Fact]
    public void A_sandbox_does_not_look_outside_by_itself()
    {
        var real = Path.Combine(Root, "real");
        ZipIn(Path.Combine(real, "readyornot"), "real.zip", ("a.pak", "a"));
        Backup("hourly.json", real);
        Zip("made up.zip", ("a.pak", "a"));
        Assert.Equal(["real.zip"], Names(Look()));
        var found = VortexFolder.Look([Vortex], null, [], [], Ct, onlyInside: Vortex);
        Assert.Equal(["made up.zip"], Names(found));
        Assert.Null(found.MissingFolder);
        Assert.Null(VortexFolder.Look([Vortex], null, [], [], Ct, onlyInside: Path.Combine(Root, "Vor")).Folder);
    }

    [Fact]
    public void An_archive_in_several_files_is_listed_once_and_unknown_kinds_are_marked()
    {
        foreach (var name in new[] { "a.part1.rar", "a.part2.rar", "b.part01.rar", "b.part10.rar", "c.part2.rar", "d.rar", "d.r00", "e.zip", "e.z01", "f.7z.001", "g.tar.gz" }) Write(Path.Combine(Downloads, name), "x");
        var found = Look();
        Assert.Equal(["a.part1.rar", "b.part01.rar", "c.part2.rar", "d.rar", "e.zip", "f.7z.001", "g.tar.gz"], Names(found).Order(StringComparer.Ordinal));
        Assert.Equal("g.tar.gz", Path.GetFileName(Assert.Single(found.Archives, a => a.IsClosed).Path));
    }

    // ---- importing them ----

    /// <summary>The real program with a library of its own.</summary>
    private Task WithProgram(Func<MainViewModel, IModManager, FakeShell, Task> play) => Headless.Run(async () =>
    {
        var paths = new Paths(Root);
        InGame("ReadyOrNot.exe", "");
        Directory.CreateDirectory(Path.Combine(GameRoot, GameFolders.Paks));
        using (var store = new ModStore(paths))
        {
            store.Load();
            store.SaveSettings(store.Settings with { GameRoot = GameRoot, EnableAfterImport = true });
        }
        using var library = new ModStore(paths);
        var (manager, shell) = (Composition.CreateManager(paths, store: library), new FakeShell());
        using var model = new MainViewModel(manager, shell) { VortexFolders = [Vortex] };
        await model.StartAsync();
        await play(model, manager, shell);
    });

    private static async Task<ModPackage> Import(IModManager manager, string path)
    {
        await using var session = await manager.BeginImportAsync([path], Ct);
        return await manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), (Guid?)null, null, Ct);
    }

    private static string[] Contents(MainViewModel model) => [.. model.State!.Mods.SelectMany(m => m.Mod.InstallFiles.Where(f => !f.Generated)
        .Select(f => File.ReadAllText(Path.Combine(model.State.LibraryRoot, "mods", m.Mod.FolderName, f.LibraryPath)))).Order(StringComparer.Ordinal)];

    private Dictionary<string, (string, DateTime)> Everything(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(f => f, f => (Convert.ToHexString(File.ReadAllBytes(f)), File.GetLastWriteTimeUtc(f)));

    [Fact]
    public Task The_whole_archive_comes_in_and_nothing_of_Vortex_or_the_game_changes() => WithProgram(async (model, _, shell) =>
    {
        Zip("Example-8812-1-1-1797000000.zip", ("Example_P.pak", "pak"), ("readme.txt", "read me"));
        Zip("Unused-1234-1-0-1797000000.zip", ("Unused_P.pak", "unused"));
        // What is in the game is not what is imported.
        InGame(GameFolders.ManagedPaks + "/AAA-Example/Example_P.pak", "in the game");
        Record("Example-8812-1-1-1797000000");
        await model.RefreshCommand.ExecuteAsync(null);
        Assert.True(model.IsVortexLocked);
        var (vortex, game) = (Everything(Vortex), Everything(GameRoot));

        shell.Vortex = _ => null;
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(model.State!.Mods);

        shell.Vortex = found => [.. found.Archives.Where(a => a.InUse).Select(a => a.Path)];
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        var mod = Assert.Single(model.State.Mods);
        Assert.False(mod.Enabled);
        Assert.True(model.State.Settings.EnableAfterImport);
        Assert.Equal(8812, mod.Mod.Source.NexusModId);
        Assert.Equal(["pak"], Contents(model));
        Assert.Equal("read me", File.ReadAllText(Path.Combine(model.State.LibraryRoot, "mods", mod.Mod.FolderName, "readme.txt")));
        Assert.Contains("Purge", model.ResultText);
        Assert.Equal(vortex, Everything(Vortex));
        Assert.Equal(game, Everything(GameRoot));

        // It works after the purge as well.
        File.Delete(Path.Combine(GameRoot, Manifest));
        await model.LookForPurgeAsync();
        Assert.False(model.IsVortexLocked);
        shell.Vortex = found => [.. found.Archives.Where(a => !a.MayBeInLibrary).Select(a => a.Path)];
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.Equal(["pak", "unused"], Contents(model));
        Assert.DoesNotContain("Purge", model.ResultText);
    });

    [Theory]
    // Real names. All that tells them apart are numbers, which change from version to version as well.
    [InlineData("RON Tarkov MDR 556 FDE V1.3.2-9065-1-3-2-1797000000", "pakchunk999-TarkovWeapons_MDR556_Ron161_R1_P.pak", "RON Tarkov MDR 762 V1.3.3-9065-1-3-3-1797000500", "pakchunk999-TarkovWeapons_MDR762_Ron161_R1_P.pak")]
    [InlineData("GF2 UMP45-9589-1-1797000000", "pakchunk99999-Mods_GF2_UMP45_Selector_v015_P.pak", "GF2 UMP9-9589-1-1797000500", "pakchunk99999-Mods_GF2_UMP9_Selector_v015_P.pak")]
    // The same name on two pages, a page with two files that have nothing in common, and an update.
    [InlineData("SAR9-8166-1-0-1797000000", "SAR9_P.pak", "SAR9-8211-1-0-1797000500", "SAR9_Remake_P.pak")]
    [InlineData("Red-9001-1-0-1797000000", "RedPaint_P.pak", "Blue-9001-1-0-1797000500", "BlueSky_P.pak")]
    [InlineData("Example-8812-1-0-1797000000", "Example_P.pak", "Example-8812-1-1-1797000500", "Example_P.pak")]
    public Task Archives_that_only_look_alike_are_all_imported(string first, string firstPak, string second, string secondPak) => WithProgram(async (model, _, shell) =>
    {
        Zip(first + ".zip", (firstPak, "one"));
        Zip(second + ".zip", (secondPak, "two"));
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.Equal(["one", "two"], Contents(model));
        Assert.DoesNotContain(model.State!.Mods, m => m.Enabled);
        // There is nothing to ask: they are mods of their own whatever they look like.
        Assert.Equal(0, shell.ImportWindows);
        // Once more: now both are there with the same content.
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(2, model.State.Mods.Count);
        Assert.Contains("2 个没有导入", Assert.Single(shell.Errors).Title);
    });

    [Fact]
    public Task The_same_content_is_not_imported_again_whatever_it_is_called_and_however_it_came_in() => WithProgram(async (model, manager, shell) =>
    {
        // From a folder, so there is no archive to recognise it by.
        var folder = Path.Combine(Root, "unpacked", "Pack-8812-1-0-1790000000");
        foreach (var (file, content) in new[] { ("inner/Example_P.pak", "pak"), ("inner/Second_P.pak", "second"), ("inner/empty.txt", ""), ("readme.txt", "read me") }) Write(Path.Combine(folder, file), content);
        var mod = await Import(manager, folder);
        await manager.RenameModAsync(mod.Id, "Mine");
        Zip("Something else.zip", ("inner/Example_P.pak", "pak"), ("inner/Second_P.pak", "second"), ("inner/empty.txt", ""), ("readme.txt", "read me"));
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(mod.Id, Assert.Single(model.State!.Mods).Mod.Id);
        Assert.Contains("Something else.zip：和 Mod 库里的“Mine”内容完全相同", Assert.Single(shell.Errors).Message);
    });

    [Theory]
    [InlineData("more")]
    [InlineData("less")]
    [InlineData("twice")]
    [InlineData("damaged")]
    [InlineData("gone")]
    public Task One_file_that_differs_is_enough_to_import_it(string difference) => WithProgram(async (model, manager, shell) =>
    {
        (string, string)[] files = [("Example_P.pak", "pak"), ("Second_P.pak", "second"), ("a/readme.txt", "read me")];
        var mod = await Import(manager, ZipIn(Path.Combine(Root, "mine"), "Pack-8812-1-0-1790000000.zip", files));
        var inLibrary = Path.Combine(manager.State!.LibraryRoot, "mods", mod.FolderName, "Second_P.pak");
        if (difference == "damaged") File.WriteAllText(inLibrary, "sEcond");
        if (difference == "gone") File.Delete(inLibrary);
        if (difference == "less") files = [files[0], files[2]];
        if (difference == "more") files = [.. files, ("Third_P.pak", "third")];
        if (difference == "twice") files = [.. files, ("b/readme.txt", "read me")];
        Zip("Pack-8812-1-0-1790000000.zip", files);
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        var added = Assert.Single(model.State!.Mods, m => m.Mod.Id != mod.Id).Mod;
        Assert.Equal(files.Count(f => f.Item1.EndsWith(".pak", StringComparison.Ordinal)), added.InstallFiles.Count());
        // The one that was there is as it was: this never updates anything.
        Assert.Equal(mod.Source, model.State.Mods.Single(m => m.Mod.Id == mod.Id).Mod.Source);
    });

    /// <summary>One archive with two versions, and one with only the version that is in use: they are not the same.</summary>
    [Fact]
    public Task An_archive_that_is_only_a_part_of_another_is_imported() => WithProgram(async (model, manager, shell) =>
    {
        await Import(manager, ZipIn(Path.Combine(Root, "mine"), "Both.zip", ("pakchunk99-Red_1_P.pak", "one"), ("pakchunk99-Red_2_P.pak", "two"), ("readme.txt", "read me")));
        Zip("One.zip", ("pakchunk99-Red_1_P.pak", "one"));
        Zip("No text.zip", ("pakchunk99-Red_1_P.pak", "one"), ("pakchunk99-Red_2_P.pak", "two"));
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.Equal(3, model.State!.Mods.Count);
    });

    /// <summary>On Windows there is room for only one of them, so the other one was never compared.</summary>
    [Fact]
    public Task What_cannot_be_stored_is_told_and_does_not_count_as_the_same() => WithProgram(async (model, manager, shell) =>
    {
        await Import(manager, ZipIn(Path.Combine(Root, "mine"), "Good.zip", ("A_P.pak", "one")));
        Zip("Strange.zip", ("A_P.pak", "one"), ("a_p.pak", "two"));
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(1, shell.ImportWindows);
        Assert.Equal(2, model.State!.Mods.Count);
        Assert.Contains("1 个没有完整导入", Assert.Single(shell.Errors).Title);
        Assert.DoesNotContain("排好顺序", model.ResultText);
        // The very same archive again is the same all the same.
        shell.Errors.Clear();
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(2, model.State.Mods.Count);
        Assert.Contains("内容完全相同", Assert.Single(shell.Errors).Message);
    });

    [Fact]
    public Task Who_stops_on_the_way_is_told_how_many_are_left_and_not_to_purge() => WithProgram(async (model, _, shell) =>
    {
        Record("A");
        await model.RefreshCommand.ExecuteAsync(null);
        foreach (var name in new[] { "A", "B", "C" }) Zip(name + ".zip", (name + "_P.pak", name), (name + "/Scripts/main.lua", "print(1)"));
        shell.Import = session =>
        {
            if (shell.ImportWindows == 2) model.CancelCommand.Execute(null);
            return new(ImportChoices.Defaults(session.Analysis), null);
        };
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Single(model.State!.Mods);
        Assert.Contains("还有 2 个没有处理", model.ResultText);
        Assert.DoesNotContain("Purge", model.ResultText);
    });

    /// <summary>What the player picked since then does not make it another mod.</summary>
    [Fact]
    public Task Another_choice_in_the_library_changes_nothing() => WithProgram(async (model, _, shell) =>
    {
        Zip("GFL2 Char.zip", ("pakchunk99-Red_P.pak", "standard"), ("pakchunk99-Red_1_P.pak", "one"), ("pakchunk99-Red_2_P.pak", "two"));
        shell.Import = session => new ImportDecision(ImportChoices.Defaults(session.Analysis) with
        {
            SelectedOptions = session.Analysis.Variants.ToDictionary(v => v.Id, IReadOnlySet<string> (v) => new HashSet<string> { v.Options[1].Id }),
        }, null);
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.Equal(1, shell.ImportWindows);
        Assert.Single(Contents(model));
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Single(model.State!.Mods);
        Assert.Contains("内容完全相同", Assert.Single(shell.Errors).Message);
        Assert.Equal(1, shell.ImportWindows);
    });

    [Fact]
    public Task Scripts_are_the_same_although_the_library_has_added_a_file() => WithProgram(async (model, _, shell) =>
    {
        Zip("Tool.zip", ("Tool/Scripts/main.lua", "print(1)"));
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.Contains(Assert.Single(model.State!.Mods).Mod.InstallFiles, f => f.Generated);
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Single(model.State.Mods);
        Assert.Contains("内容完全相同", Assert.Single(shell.Errors).Message);
        // In another place in the game it is something else.
        Zip("Tool.zip", ("Other/Scripts/main.lua", "print(1)"));
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(2, model.State.Mods.Count);
    });

    [Fact]
    public Task A_patch_is_still_recognised_and_the_window_does_not_offer_to_replace_anything() => WithProgram(async (model, manager, shell) =>
    {
        await Import(manager, ZipIn(Path.Combine(Root, "mine"), "Big Pack-8812-1-0-1790000000.zip", ("Example_P.pak", "pak"), ("Second_P.pak", "second")));
        Zip("Big Pack Patch-8812-1-1-1797000000.zip", ("Second_P.pak", "better"));
        shell.Import = session =>
        {
            Assert.True(session.AddsOnly);
            Assert.Equal(ExistingRelation.PatchedByThis, session.Relation);
            return new ImportDecision(ImportChoices.Defaults(session.Analysis), null);
        };
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Empty(shell.Errors);
        Assert.Equal(1, shell.ImportWindows);
        Assert.Single(model.State!.Mods, m => m.Mod.Source.IsPatch == true);
        // Closed without an answer: said, and nothing imported.
        Zip("Big Pack Patch-8812-1-1-1797000000.zip", ("Second_P.pak", "best"));
        shell.Import = _ => null;
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(2, model.State.Mods.Count);
        Assert.Contains("没有导入", Assert.Single(shell.Errors).Message);
    });

    [Fact]
    public Task One_that_cannot_be_read_does_not_stop_the_others() => WithProgram(async (model, _, shell) =>
    {
        Write(Path.Combine(Downloads, "A broken.zip"), "this is no archive");
        Zip("B gone.zip", ("a.pak", "a"));
        Zip("C good.zip", ("Good_P.pak", "good"));
        shell.Vortex = found =>
        {
            File.Delete(Path.Combine(Downloads, "B gone.zip"));
            return [.. found.Archives.Select(a => a.Path)];
        };
        await model.MigrateVortexCommand.ExecuteAsync(null);
        Assert.Equal(["good"], Contents(model));
        var (title, message) = Assert.Single(shell.Errors);
        Assert.Contains("2 个没有导入", title);
        Assert.Contains("看一下是哪些", model.ResultText);
        Assert.Contains("A broken.zip", message);
        Assert.Contains("B gone.zip", message);
    });
}
