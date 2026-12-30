using RonMods.Contracts;
using RonMods.Library;

namespace RonMods.Library.Tests;

/// <summary>From 0.6.0 on the library lies beside the program. "library" in the sandbox is the default of older versions.</summary>
public class LibraryMoveTests : Sandbox
{
    private string Program => Path.Combine(Root, "Mirrorgun 程序");
    private string Beside => Path.Combine(Program, "Library");
    private readonly List<(string From, string To, bool Copied)> _followed = [];

    private void Published(string? folder = null)
    {
        Paths.ProgramFolder = folder ?? Program;
        Directory.CreateDirectory(Paths.ProgramFolder);
        File.WriteAllText(Path.Combine(Paths.ProgramFolder, "Mirrorgun.exe"), "x");
    }

    private ModStore Start(bool copy = false)
    {
        var store = Open(load: false);
        store.AlwaysCopy = copy;
        store.LibraryMoved = (from, to, copied) => _followed.Add((from, to, copied));
        store.Load();
        return store;
    }

    private (ModPackage Mod, DateTime Time) OldVersionWithAMod()
    {
        var store = Open();
        var mod = Add(store, "Old");
        Directory.CreateDirectory(Path.Combine(LibraryDir, "originals", "1", "Game"));
        File.WriteAllText(Path.Combine(LibraryDir, "originals", "1", "Game", "a.bank"), "the game's");
        store.Dispose();
        var file = Path.Combine(ModsDir, mod.FolderName, "a.pak");
        File.SetLastWriteTimeUtc(file, new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc));
        return (mod, File.GetLastWriteTimeUtc(file));
    }

    private void AssertMoved(ModStore store, ModPackage mod, DateTime time)
    {
        Assert.Equal(Beside, store.LibraryRoot);
        Assert.Null(store.LibraryProblem);
        Assert.Equal(mod.Id, Assert.Single(store.Mods).Id);
        Assert.True(IsComplete(store, store.Mods[0]));
        Assert.Contains(mod.Id, store.ActiveProfile.Enabled);
        Assert.Equal(time, File.GetLastWriteTimeUtc(Path.Combine(Beside, "mods", mod.FolderName, "a.pak")));
        Assert.Equal("the game's", File.ReadAllText(Path.Combine(Beside, "originals", "1", "Game", "a.bank")));
        Assert.False(Directory.Exists(LibraryDir));
        Assert.False(File.Exists(Data("library-move.json")));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Beside)!, "*.moving*"));
        Assert.Null(store.MoveOffer);
    }

    [Theory(DisplayName = "坏了的话：程序旁边有一个叫 Library.moving 的文件夹，搬 mod 库时里面的东西全没了")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void A_folder_of_somebody_else_called_moving_survives(bool copy, bool fails)
    {
        var (mod, time) = OldVersionWithAMod();
        Published();
        var mine = Path.Combine(Beside + ".moving", "holiday", "photo.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        File.WriteAllText(mine, "mine");
        var store = Start(copy);
        if (fails) store.Fault = s => { if (s == "move:noted") throw new IOException("in use"); };
        if (fails) Assert.Throws<IOException>(() => store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken));
        else store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken);
        Assert.Equal("mine", File.ReadAllText(mine));
        Assert.Equal(!fails, Directory.Exists(Path.Combine(Beside, "mods", mod.FolderName)));
        Assert.Empty(Directory.GetDirectories(Program, "Library.moving-*"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_an_older_version_left_half_copied_is_still_cleaned_up(bool isOurs)
    {
        OldVersionWithAMod();
        Published();
        var id = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(LibraryDir, LibraryLocation.MarkerFileName)))!["libraryId"]!.GetValue<Guid>();
        Directory.CreateDirectory(Beside + ".moving");
        File.WriteAllText(Path.Combine(Beside + ".moving", "half.pak"), "x");
        if (isOurs) File.Copy(Path.Combine(LibraryDir, LibraryLocation.MarkerFileName), Path.Combine(Beside + ".moving", LibraryLocation.MarkerFileName));
        File.WriteAllText(Data("library-move.json"), $$"""{"format":1,"from":{{System.Text.Json.JsonSerializer.Serialize(LibraryDir)}},"to":{{System.Text.Json.JsonSerializer.Serialize(Beside)}},"libraryId":"{{id}}","copied":true}""");
        Start();
        Assert.Equal(!isOurs, Directory.Exists(Beside + ".moving"));
        Assert.False(File.Exists(Data("library-move.json")));
    }

    [Fact]
    public void A_new_player_gets_the_library_beside_the_program()
    {
        Published();
        var store = Start();
        Assert.Equal(Beside, store.LibraryRoot);
        Assert.Empty(store.LoadWarnings);
        Assert.Null(store.MoveOffer);
        Assert.False(Directory.Exists(LibraryDir));
        Assert.Empty(_followed);
    }

    [Fact]
    public void Where_the_program_should_not_stay_no_library_is_made()
    {
        Published();
        Paths.Unfit = "先解压到固定的文件夹。";
        var store = Start();
        Assert.Equal(Paths.Unfit, store.LibraryProblem);
        Assert.False(Directory.Exists(Beside));
        // Moved to a good place, it just works.
        Paths.Unfit = null;
        Assert.Null(Start().LibraryProblem);
        Assert.True(Directory.Exists(Beside));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void A_library_at_the_old_default_is_found_without_a_word_and_moves(bool copy)
    {
        var (mod, time) = OldVersionWithAMod();
        Published();
        var store = Start(copy);
        Assert.Equal(LibraryDir, store.LibraryRoot);
        Assert.Empty(store.LoadWarnings);
        Assert.False(Directory.Exists(Beside));
        var offer = store.MoveOffer!;
        Assert.Equal((copy ? LibraryMoveKind.Ask : LibraryMoveKind.Automatic, LibraryDir, Beside, !copy), (offer.Kind, offer.From, offer.To, offer.SameDrive));

        var reports = new List<OperationProgress>();
        store.MoveLibrary(offer.To, new Direct(reports.Add), TestContext.Current.CancellationToken);
        AssertMoved(store, mod, time);
        Assert.Empty(store.LoadWarnings);
        Assert.Equal([(LibraryDir, Beside, copy)], _followed);
        Assert.Equal(copy, reports.Count > 0 && reports[^1].Done == reports[^1].Total);
        Add(store, "New");
        Assert.Equal(2, Start(copy).Mods.Count);
        Assert.Single(_followed);
    }

    [Theory]
    [InlineData("move:noted", false), InlineData("move:moved", false), InlineData("move:saved", false)]
    [InlineData("move:noted", true), InlineData("move:file", true), InlineData("move:copied", true), InlineData("move:moved", true), InlineData("move:saved", true)]
    public void Interrupted_anywhere_nothing_is_lost(string step, bool copy)
    {
        var (mod, time) = OldVersionWithAMod();
        Published();
        var store = Start(copy);
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(() => store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken));
        store.Dispose();

        var next = Start(copy);
        Assert.Null(next.LibraryProblem);
        Assert.Empty(next.LoadWarnings);
        Assert.Equal(mod.Id, Assert.Single(next.Mods).Id);
        Assert.True(IsComplete(next, next.Mods[0]));
        // A copy is the library only when the settings name it; the old one may have been used by another window since.
        if (step is "move:saved" || (step is "move:moved" && !copy)) Assert.Equal(Beside, next.LibraryRoot);
        else
        {
            Assert.Equal(LibraryDir, next.LibraryRoot);
            Assert.False(next.MoveUnfinished);
            Assert.Empty(Directory.GetDirectories(Program));
            next.MoveLibrary(next.MoveOffer!.To, null, TestContext.Current.CancellationToken);
        }
        AssertMoved(next, mod, time);
    }

    [Theory(DisplayName = "坏了的话：搬 mod 库的那一刻放进目标文件夹的东西，或名叫 desktop.ini 的文件夹，全没了")]
    [InlineData(false, false), InlineData(true, false), InlineData(false, true), InlineData(true, true)]
    public void What_is_in_the_new_place_is_never_deleted(bool copy, bool late)
    {
        var (mod, time) = OldVersionWithAMod();
        Published();
        var mine = Path.Combine(Beside, late ? "photo.jpg" : "desktop.ini", late ? "" : "photo.jpg").TrimEnd(Path.DirectorySeparatorChar);
        void Put() { Directory.CreateDirectory(Path.GetDirectoryName(mine)!); File.WriteAllText(mine, "mine"); }
        if (!late) Put();
        var store = Start(copy);
        store.Fault = s => { if (late && s == "move:noted") Put(); };
        if (late) Assert.Contains("还在原来的位置", Assert.Throws<IOException>(() => store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken)).Message);
        else Assert.Throws<InvalidOperationException>(() => store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken));
        Assert.Equal("mine", File.ReadAllText(mine));
        Assert.Equal(LibraryDir, store.LibraryRoot);
        Assert.True(IsComplete(store, Assert.Single(store.Mods)));

        // With only what Explorer leaves there it is as good as empty.
        store.Fault = null;
        Directory.Delete(Beside, recursive: true);
        Directory.CreateDirectory(Beside);
        File.WriteAllText(Path.Combine(Beside, "desktop.ini"), "x");
        File.SetAttributes(Path.Combine(Beside, "desktop.ini"), FileAttributes.ReadOnly);
        store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken);
        AssertMoved(store, mod, time);
    }

    [Theory(DisplayName = "坏了的话：跨盘搬 mod 库时往旧文件夹里加的、改的文件没了，也没有提示")]
    [InlineData(null), InlineData("move:saved")]
    public void What_was_added_or_changed_while_copying_stays_in_the_old_folder(string? interrupted)
    {
        var (mod, _) = OldVersionWithAMod();
        Published();
        var added = Path.Combine(LibraryDir, "mods", "mine", "late.txt");
        var changed = Path.Combine(LibraryDir, "originals", "1", "Game", "a.bank");
        var store = Start(copy: true);
        store.Fault = s =>
        {
            if (s == "move:copied")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(added)!);
                File.WriteAllText(added, "late");
                // As long as before.
                File.WriteAllText(changed, "the gamer's"[..^1]);
                File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddMinutes(1));
            }
            if (s == interrupted) throw new SimulatedCrash();
        };
        if (interrupted is null) store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken);
        else
        {
            Assert.Throws<SimulatedCrash>(() => store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken));
            store.Dispose();
            store = Start(copy: true);
        }

        Assert.Equal(Beside, store.LibraryRoot);
        Assert.Equal(mod.Id, Assert.Single(store.Mods).Id);
        Assert.Equal("the game's", File.ReadAllText(Path.Combine(Beside, "originals", "1", "Game", "a.bank")));
        Assert.Equal([added, changed], Directory.GetFiles(LibraryDir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        Assert.Equal(("late", "the gamer'"), (File.ReadAllText(added), File.ReadAllText(changed)));
        var warning = Assert.Single(store.LoadWarnings);
        Assert.Contains("2 个文件", warning, StringComparison.Ordinal);
        Assert.Contains("late.txt", warning, StringComparison.Ordinal);
        Assert.False(File.Exists(Data("library-move.json")));
        // Said once, and the rest is not taken for a library.
        Assert.Empty(Start(copy: true).LoadWarnings);
    }

    [Fact(DisplayName = "坏了的话：把真实记录复制进测试包的 sandbox，测试包就去用真实的 mod 库")]
    public void A_build_to_try_things_with_leaves_the_library_alone_that_copied_records_name()
    {
        var real = Path.Combine(Root, "real");
        var store = Open();
        store.SaveSettings(store.Settings with { LibraryRoot = real });
        Add(store, "Real");
        store.Dispose();
        var before = Directory.GetFileSystemEntries(real, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

        // The settings and library-location.json both name the real one.
        var only = Path.Combine(Root, "sandbox");
        Directory.CreateDirectory(only);
        Paths.OnlyInside = only;
        Paths.ProgramFolder = only;
        var trying = Open();
        Assert.Equal(Path.Combine(only, "Library"), trying.LibraryRoot);
        Assert.Throws<InvalidOperationException>(() => trying.SaveSettings(trying.Settings with { LibraryRoot = real }));
        Assert.Equal(Path.Combine(only, "Library"), trying.LibraryRoot);
        Assert.Equal(before, Directory.GetFileSystemEntries(real, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
    }

    /// <summary>A copying move that ended when the copy was complete and noted, but not yet in the settings.</summary>
    private ModPackage CopyWithoutSettings()
    {
        var (mod, _) = OldVersionWithAMod();
        Published();
        var store = Start(copy: true);
        CrashAt(store, "write:temp-written:settings.json");
        Assert.Throws<SimulatedCrash>(() => store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken));
        store.Dispose();
        Assert.Equal([(LibraryDir, Beside, true)], _followed);
        Assert.True(File.Exists(Path.Combine(Beside, "ronmods-library.json")));
        return mod;
    }

    [Theory, InlineData(null), InlineData("move:back"), InlineData("move:aside")]
    public void Going_back_keeps_what_came_into_the_old_library_since(string? interrupted)
    {
        CopyWithoutSettings();
        File.WriteAllText(Path.Combine(LibraryDir, "originals", "1", "Game", "b.bank"), "put there by another window");
        if (interrupted is not null)
        {
            var broken = Open(load: false);
            broken.LibraryMoved = (_, _, _) => { };
            CrashAt(broken, interrupted);
            Assert.True(broken.MoveUnfinished);
            Assert.Throws<SimulatedCrash>(broken.Load);
            broken.Dispose();
        }
        var next = Start(copy: true);
        Assert.Equal(LibraryDir, next.LibraryRoot);
        Assert.Empty(next.LoadWarnings);
        Assert.False(next.MoveUnfinished);
        Assert.Empty(Directory.GetDirectories(Program));
        if (interrupted != "move:aside") Assert.Equal((Beside, LibraryDir, false), _followed[^1]);
        next.MoveLibrary(next.MoveOffer!.To, null, TestContext.Current.CancellationToken);
        Assert.Equal("put there by another window", File.ReadAllText(Path.Combine(Beside, "originals", "1", "Game", "b.bank")));
        Assert.False(Directory.Exists(LibraryDir));
    }

    [Fact]
    public void A_copy_that_could_not_be_deleted_is_never_taken_for_the_library()
    {
        CopyWithoutSettings();
        var broken = Open(load: false);
        broken.LibraryMoved = (_, _, _) => throw new IOException("the records are in use");
        broken.Load();
        Assert.Equal(LibraryDir, broken.LibraryRoot);
        Assert.True(broken.MoveUnfinished);
        broken.Dispose();

        // The drive with the old one is away: its copy is not a replacement, and is not deleted either.
        Directory.Move(LibraryDir, LibraryDir + " away");
        var alone = Start(copy: true);
        Assert.Equal(LibraryDir, alone.LibraryRoot);
        Assert.NotNull(alone.LibraryProblem);
        Assert.True(File.Exists(Path.Combine(Beside, "ronmods-library.json")));
        alone.Dispose();

        Directory.Move(LibraryDir + " away", LibraryDir);
        var next = Start(copy: true);
        Assert.Null(next.LibraryProblem);
        Assert.False(next.MoveUnfinished);
        Assert.False(Directory.Exists(Beside));
        Assert.True(IsComplete(next, Assert.Single(next.Mods)));
    }

    [Fact]
    public void Without_the_old_folder_the_copy_is_the_library()
    {
        var mod = CopyWithoutSettings();
        Directory.Delete(LibraryDir, recursive: true);
        var next = Start(copy: true);
        Assert.Equal(Beside, next.LibraryRoot);
        Assert.Equal(mod.Id, Assert.Single(next.Mods).Id);
        Assert.True(IsComplete(next, next.Mods[0]));
    }

    [Fact]
    public void Settings_that_cannot_be_written_are_reported_so_that_everything_is_read_again()
    {
        OldVersionWithAMod();
        Published();
        var store = Start(copy: true);
        store.Fault = s => { if (s == "io:swap:settings.json") throw new UnauthorizedAccessException("denied"); };
        Assert.Throws<IOException>(() => store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken));
        store.Fault = null;
        store.Load();
        Assert.Equal(LibraryDir, store.LibraryRoot);
        Assert.False(Directory.Exists(Beside));
    }

    [Fact]
    public void A_window_that_finds_the_library_elsewhere_lets_go_of_the_old_folder()
    {
        OldVersionWithAMod();
        Published();
        var other = Start(copy: true);
        var mover = Start(copy: true);
        mover.MoveLibrary(Beside, null, TestContext.Current.CancellationToken);
        // The marker was in use, so the old folder still looks like the library.
        Directory.CreateDirectory(LibraryDir);
        File.Copy(Path.Combine(Beside, "ronmods-library.json"), Path.Combine(LibraryDir, "ronmods-library.json"));
        other.CreateStagingFolder();
        var held = Assert.Single(Directory.GetFiles(Path.Combine(LibraryDir, "staging"), "*.lock"));
        other.Load();
        Assert.Equal(Beside, other.LibraryRoot);
        Assert.False(File.Exists(held));
        // Without a change of place it is kept: an import may be under way.
        other.CreateStagingFolder();
        held = Assert.Single(Directory.GetFiles(Path.Combine(Beside, "staging"), "*.lock"));
        other.Load();
        Assert.True(File.Exists(held));
    }

    [Fact]
    public void Cancelled_or_failed_it_stays_where_it_was()
    {
        var (mod, _) = OldVersionWithAMod();
        Published();
        var store = Start(copy: true);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => store.MoveLibrary(Beside, null, cancel.Token));
        store.Fault = s => { if (s == "move:file") throw new IOException("disk"); };
        Assert.Contains("还在原来的位置", Assert.Throws<IOException>(() => store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken)).Message);
        Assert.Equal(LibraryDir, store.LibraryRoot);
        Assert.True(IsComplete(store, store.Mods.Single(m => m.Id == mod.Id)));
        Assert.Empty(Directory.GetDirectories(Program));
        Assert.False(File.Exists(Data("library-move.json")));
        store.Fault = null;
        store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken);
        Assert.Equal(Beside, store.LibraryRoot);
    }

    [Fact]
    public void A_place_the_player_chose_is_only_offered()
    {
        var chosen = Path.Combine(Root, "chosen");
        var store = Open();
        store.SaveSettings(store.Settings with { LibraryRoot = chosen });
        Add(store, "A");
        store.Dispose();
        Published();
        Assert.Equal(LibraryMoveKind.Possible, Start().MoveOffer!.Kind);
        // Beside another copy of the program: the new version was unpacked elsewhere.
        File.WriteAllText(Path.Combine(Root, "Mirrorgun.exe"), "0.6.0");
        var asked = Start();
        Assert.Equal(LibraryMoveKind.Ask, asked.MoveOffer!.Kind);
        asked.SaveSettings(asked.Settings with { LibraryStaysAt = chosen });
        Assert.Equal(LibraryMoveKind.Possible, Start().MoveOffer!.Kind);
        // Somebody else's files are in the way.
        Directory.CreateDirectory(Beside);
        File.WriteAllText(Path.Combine(Beside, "mine.txt"), "x");
        Assert.Null(Start().MoveOffer);
        Assert.Throws<InvalidOperationException>(() => Start().MoveLibrary(Beside, null, TestContext.Current.CancellationToken));
        Assert.Equal("x", File.ReadAllText(Path.Combine(Beside, "mine.txt")));
    }

    [Fact]
    public void The_program_folder_can_be_moved_with_the_library_in_it()
    {
        Published();
        var running = Start();
        var mod = Add(running, "A");
        foreach (var n in new[] { 1, 2 })
        {
            // Windows moves no folder in which a program has a file open.
            running.Dispose();
            var next = Path.Combine(Root, "moved " + n);
            Directory.Move(Paths.ProgramFolder!, next);
            Published(next);
            var store = running = Start();
            Assert.Equal(Path.Combine(next, "Library"), store.LibraryRoot);
            Assert.Empty(store.LoadWarnings);
            Assert.True(IsComplete(store, Assert.Single(store.Mods)));
            Assert.Equal(mod.Id, store.Mods[0].Id);
            Assert.Equal(n, _followed.Count);
            Assert.Equal(Path.Combine(next, "Library"), _followed[^1].To);
        }
    }

    [Fact]
    public void A_second_copy_of_the_program_finds_the_library_of_the_first()
    {
        Published();
        Add(Start(), "A");
        Published(Path.Combine(Root, "second"));
        var store = Start();
        Assert.Equal(Beside, store.LibraryRoot);
        Assert.Single(store.Mods);
        Assert.Equal(LibraryMoveKind.Ask, store.MoveOffer!.Kind);
        Assert.False(Directory.Exists(Path.Combine(Root, "second", "Library")));
    }

    private sealed class Direct(Action<OperationProgress> report) : IProgress<OperationProgress> { public void Report(OperationProgress value) => report(value); }
}
