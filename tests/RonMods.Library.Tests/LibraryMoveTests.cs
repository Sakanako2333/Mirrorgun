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
        Assert.False(Directory.Exists(Beside + ".moving"));
        Assert.Null(store.MoveOffer);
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
        if (step is "move:moved" or "move:saved") Assert.Equal(Beside, next.LibraryRoot);
        else
        {
            Assert.Equal(LibraryDir, next.LibraryRoot);
            next.MoveLibrary(next.MoveOffer!.To, null, TestContext.Current.CancellationToken);
        }
        AssertMoved(next, mod, time);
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
