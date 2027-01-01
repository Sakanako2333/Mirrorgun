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
    [InlineData("move:noted", true), InlineData("move:file", true), InlineData("move:copied", true), InlineData("move:moved", true), InlineData("move:saved", true), InlineData("move:deleted", true), InlineData("move:marker-gone", true)]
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
        if (step is "move:saved" or "move:deleted" or "move:marker-gone" || (step is "move:moved" && !copy)) Assert.Equal(Beside, next.LibraryRoot);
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
    [InlineData(null), InlineData("move:saved"), InlineData("move:deleted"), InlineData("move:marker-gone")]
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
        // At the very end only the two are left, and without the marker nobody can tell whose folder it is.
        if (interrupted == "move:marker-gone") Assert.Contains("没能检查或删除", warning, StringComparison.Ordinal);
        else
        {
            Assert.Contains("还有 2 个文件", warning, StringComparison.Ordinal);
            Assert.Contains("late.txt", warning, StringComparison.Ordinal);
        }
        Assert.False(File.Exists(Data("library-move.json")));
        // Said once, and the rest is not taken for a library.
        Assert.Empty(Start(copy: true).LoadWarnings);
    }

    [Theory(DisplayName = "坏了的话：跨盘搬 mod 库时改了一个文件，大小没变、时间也和原来一样，改动没了")]
    [InlineData(0), InlineData(1), InlineData(null)]
    public void A_change_is_noticed_whatever_the_time_of_the_file_says(int? secondsLater)
    {
        OldVersionWithAMod();
        Published();
        var changed = Path.Combine(LibraryDir, "originals", "1", "Game", "a.bank");
        var time = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(changed, time);
        var store = Start(copy: true);
        store.Fault = s =>
        {
            if (s != "move:copied") return;
            File.WriteAllText(changed, "the GAME's");
            if (secondsLater is { } seconds) File.SetLastWriteTimeUtc(changed, time.AddSeconds(seconds));
        };
        store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken);
        Assert.Equal("the GAME's", File.ReadAllText(changed));
        Assert.Contains("a.bank", Assert.Single(store.LoadWarnings), StringComparison.Ordinal);
        Assert.Equal(changed, Assert.Single(Directory.GetFiles(LibraryDir, "*", SearchOption.AllDirectories)));
    }

    [Theory(DisplayName = "坏了的话：只是碰过、内容没变的文件被当成改过的，留下一堆用不到的旧文件")]
    [InlineData(false), InlineData(true)]
    public void A_file_with_the_same_content_is_not_kept(bool readOnly)
    {
        var (mod, time) = OldVersionWithAMod();
        Published();
        var touched = Path.Combine(LibraryDir, "originals", "1", "Game", "a.bank");
        var store = Start(copy: true);
        store.Fault = s =>
        {
            if (s != "move:copied") return;
            File.SetLastWriteTimeUtc(touched, DateTime.UtcNow);
            if (readOnly) File.SetAttributes(touched, FileAttributes.ReadOnly);
        };
        store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken);
        AssertMoved(store, mod, time);
        Assert.Empty(store.LoadWarnings);
    }

    [Theory(DisplayName = "坏了的话：搬 mod 库时崩溃，之后放进新文件夹的东西在下次打开时没了，也没有提示")]
    [InlineData(null, false), InlineData("move:deleted", false), InlineData("move:copy-marker-gone", false), InlineData(null, true)]
    public void What_came_into_the_unfinished_copy_stays(string? interruptedAgain, bool noList)
    {
        var mod = CopyWithoutSettings();
        // As an older version wrote it.
        if (noList)
        {
            var note = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Data("library-move.json")))!.AsObject();
            Assert.True(note.Remove("files"));
            File.WriteAllText(Data("library-move.json"), note.ToJsonString());
        }
        var mine = Path.Combine(Beside, "mods", "my backup.zip");
        var changed = Path.Combine(Beside, "originals", "1", "Game", "a.bank");
        File.WriteAllText(mine, "mine");
        File.WriteAllText(changed, "the GAME's");
        if (interruptedAgain is not null)
        {
            var broken = Open(load: false);
            broken.LibraryMoved = (_, _, _) => { };
            CrashAt(broken, interruptedAgain);
            Assert.Throws<SimulatedCrash>(broken.Load);
            broken.Dispose();
        }
        var next = Start(copy: true);
        Assert.Equal(LibraryDir, next.LibraryRoot);
        Assert.True(IsComplete(next, Assert.Single(next.Mods)));
        Assert.Equal(mod.Id, next.Mods[0].Id);
        Assert.Equal([mine, changed], Directory.GetFiles(Beside, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        Assert.Equal(("mine", "the GAME's"), (File.ReadAllText(mine), File.ReadAllText(changed)));
        var warning = Assert.Single(next.LoadWarnings);
        Assert.Contains("2 个文件", warning, StringComparison.Ordinal);
        Assert.Contains(Beside, warning, StringComparison.Ordinal);
        Assert.False(next.MoveUnfinished);
        // Said once.
        Assert.Empty(Start(copy: true).LoadWarnings);
    }

    /// <summary>A copying move that ended when the settings named the new library, before anything in the old folder was deleted.</summary>
    private void CopiedAndNamed()
    {
        OldVersionWithAMod();
        Published();
        var store = Start(copy: true);
        CrashAt(store, "move:saved");
        Assert.Throws<SimulatedCrash>(() => store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken));
        store.Dispose();
    }

    [Theory(DisplayName = "坏了的话：搬完崩溃后新库里的文件坏了或被换掉，旧库里唯一一份好的也被删了")]
    [InlineData(false), InlineData(true)]
    public void An_old_file_stays_when_the_new_library_does_not_have_it_any_more(bool gone)
    {
        CopiedAndNamed();
        var inNew = Path.Combine(Beside, "originals", "1", "Game", "a.bank");
        var time = File.GetLastWriteTimeUtc(inNew);
        if (gone) File.Delete(inNew);
        else
        {
            File.WriteAllText(inNew, "the GAME's");
            File.SetLastWriteTimeUtc(inNew, time);
        }
        var next = Start(copy: true);
        Assert.Equal(Beside, next.LibraryRoot);
        var old = Assert.Single(Directory.GetFiles(LibraryDir, "*", SearchOption.AllDirectories));
        Assert.Equal("the game's", File.ReadAllText(old));
        Assert.Contains("a.bank", Assert.Single(next.LoadWarnings), StringComparison.Ordinal);
        Assert.False(next.MoveUnfinished);
    }

    [Theory(DisplayName = "坏了的话：搬库中断后，同一个路径换成了别的文件夹（例如盘符相同的备份盘），里面的文件被删了")]
    [InlineData(true), InlineData(false)]
    public void Another_folder_with_the_same_path_is_left_alone(bool old)
    {
        if (old) CopiedAndNamed();
        else
        {
            CopyWithoutSettings();
            var broken = Open(load: false);
            broken.LibraryMoved = (_, _, _) => { };
            CrashAt(broken, "move:back");
            Assert.Throws<SimulatedCrash>(broken.Load);
            broken.Dispose();
        }
        // A backup of the same files, but not the library: it has no marker.
        var folder = old ? LibraryDir : Beside;
        File.Delete(Path.Combine(folder, LibraryLocation.MarkerFileName));
        var before = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(before);
        var next = Start(copy: true);
        Assert.Equal(old ? Beside : LibraryDir, next.LibraryRoot);
        Assert.True(IsComplete(next, Assert.Single(next.Mods)));
        Assert.Equal(before, Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        Assert.Contains(folder, Assert.Single(next.LoadWarnings), StringComparison.Ordinal);
        Assert.False(next.MoveUnfinished);
        Assert.Empty(Start(copy: true).LoadWarnings);
    }

    [Fact(DisplayName = "坏了的话：旧文件夹里有没检查完的内容，却说已经用不到了、可以删掉")]
    public void What_could_not_be_looked_at_is_not_called_useless()
    {
        OldVersionWithAMod();
        Published();
        var closed = Path.Combine(LibraryDir, "originals", "1", "Game", "a.bank");
        FileStream? held = null;
        var store = Start(copy: true);
        store.Fault = s => { if (s == "move:copied") held = Hold(closed); };
        try { store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken); }
        finally
        {
            held?.Dispose();
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        Assert.Equal(Beside, store.LibraryRoot);
        Assert.Equal("the game's", File.ReadAllText(closed));
        Assert.Contains("没能检查或删除", Assert.Single(store.LoadWarnings), StringComparison.Ordinal);

    }

    /// <summary>Nobody can read it until the result is disposed. Off Windows the rights have to be put back too.</summary>
    private static FileStream? Hold(string path)
    {
        if (OperatingSystem.IsWindows()) return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        File.SetUnixFileMode(path, UnixFileMode.None);
        return null;
    }

    [Theory(DisplayName = "坏了的话：搬库没有中断，但新库里的备份在删旧库之前坏了或没了，旧库里唯一一份好的也被删了")]
    [InlineData("move:moved", "gone"), InlineData("move:moved", "changed"), InlineData("move:moved", "changed, same time"), InlineData("move:moved", "held")]
    [InlineData("move:saved", "gone"), InlineData("move:saved", "changed"), InlineData("move:saved", "changed, same time"), InlineData("move:saved", "held")]
    public void An_old_file_stays_when_the_new_one_is_spoiled_during_the_move(string step, string how)
    {
        OldVersionWithAMod();
        Published();
        var inNew = Path.Combine(Beside, "originals", "1", "Game", "a.bank");
        FileStream? held = null;
        var store = Start(copy: true);
        store.Fault = s =>
        {
            if (s != step) return;
            var time = File.GetLastWriteTimeUtc(inNew);
            if (how == "gone") File.Delete(inNew);
            else if (how == "held") held = Hold(inNew);
            else File.WriteAllText(inNew, "the GAME's");
            if (how == "changed, same time") File.SetLastWriteTimeUtc(inNew, time);
        };
        try { store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken); }
        finally
        {
            held?.Dispose();
            if (how == "held" && !OperatingSystem.IsWindows()) File.SetUnixFileMode(inNew, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        Assert.Equal(Beside, store.LibraryRoot);
        // Only this one: the rest is good in the new library.
        var old = Assert.Single(Directory.GetFiles(LibraryDir, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(LibraryDir, "originals", "1", "Game", "a.bank"), old);
        Assert.Equal("the game's", File.ReadAllText(old));
        var warning = Assert.Single(store.LoadWarnings);
        Assert.Contains("a.bank", warning, StringComparison.Ordinal);
        Assert.Contains(LibraryDir, warning, StringComparison.Ordinal);
        Assert.False(store.MoveUnfinished);
        Assert.Empty(Start(copy: true).LoadWarnings);
        Assert.Equal("the game's", File.ReadAllText(old));
    }

    [Theory(DisplayName = "坏了的话：旧库删到一半时新库里的文件坏了，后面还没删的旧文件照样被删")]
    [InlineData(false), InlineData(true)]
    public void The_new_file_is_looked_at_right_before_the_old_one_is_deleted(bool interrupted)
    {
        OldVersionWithAMod();
        Published();
        string? spoiled = null;
        byte[] good = [];
        var store = Start(copy: true);
        store.Fault = s =>
        {
            if (s != "move:deleted" || spoiled is not null) return;
            // Whichever comes later: the order of the files is that of the drive.
            spoiled = Directory.GetFiles(LibraryDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(LibraryDir, f)).First(f => f != LibraryLocation.MarkerFileName);
            good = File.ReadAllBytes(Path.Combine(LibraryDir, spoiled));
            File.Delete(Path.Combine(Beside, spoiled));
            if (interrupted) throw new SimulatedCrash();
        };
        if (interrupted)
        {
            Assert.Throws<SimulatedCrash>(() => store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken));
            store.Dispose();
            store = Start(copy: true);
        }
        else store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken);
        Assert.Equal(Beside, store.LibraryRoot);
        Assert.Equal(good, File.ReadAllBytes(Path.Combine(LibraryDir, spoiled!)));
        Assert.Contains(store.LoadWarnings, w => w.Contains(LibraryDir, StringComparison.Ordinal) && w.Contains(Path.GetFileName(spoiled!), StringComparison.Ordinal));
        Assert.False(store.MoveUnfinished);
    }

    [Fact(DisplayName = "坏了的话：搬完正要删旧库时新硬盘断开了，旧库里的文件也被删了")]
    public void Nothing_is_deleted_when_the_new_drive_is_gone()
    {
        OldVersionWithAMod();
        Published();
        var store = Start(copy: true);
        string[] Old() => [.. Directory.GetFiles(LibraryDir, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) != LibraryLocation.MarkerFileName).Order(StringComparer.Ordinal)];
        var before = Old();
        Assert.NotEmpty(before);
        store.Fault = s => { if (s == "move:saved") Directory.Move(Beside, Path.Combine(Root, "unplugged")); };
        store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken);
        Assert.Equal(before, Old());
        Assert.Contains(store.LoadWarnings, w => w.Contains(LibraryDir, StringComparison.Ordinal));
        store.Dispose();
        // Plugged in again.
        Directory.Move(Path.Combine(Root, "unplugged"), Beside);
        var next = Start(copy: true);
        Assert.Equal(Beside, next.LibraryRoot);
        Assert.True(IsComplete(next, Assert.Single(next.Mods)));
    }

    [Fact(DisplayName = "坏了的话：把真实记录复制进测试包的 sandbox，测试包就去用真实的 mod 库")]
    public void A_build_to_try_things_with_leaves_the_library_alone_that_copied_records_name()
    {
        var real = Path.Combine(Root, "real");
        var store = Open();
        store.SaveSettings(store.Settings with { LibraryRoot = real, GameRoot = Game("real") });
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
        Assert.Null(trying.Settings.GameRoot);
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

    [Theory, InlineData(null), InlineData("move:back"), InlineData("move:deleted"), InlineData("move:copy-marker-gone")]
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
        Assert.Equal((Beside, LibraryDir, false), _followed[^1]);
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

    [Theory(DisplayName = "坏了的话：搬完正在清理旧库时断电，设置又坏了，完整的新库被当成没搬完的删掉，两边都不完整")]
    [InlineData("missing", 1), InlineData("missing", 3), InlineData("damaged", 2)]
    public void Older_settings_do_not_bring_back_an_old_library_that_is_half_gone(string settings, int deleted)
    {
        var (mod, time) = OldVersionWithAMod();
        Published();
        var store = Start(copy: true);
        store.Fault = s => { if (s == "move:deleted" && --deleted == 0) throw new SimulatedCrash(); };
        Assert.Throws<SimulatedCrash>(() => store.MoveLibrary(Beside, null, TestContext.Current.CancellationToken));
        store.Dispose();
        if (settings == "missing") File.Delete(Data("settings.json"));
        else File.WriteAllText(Data("settings.json"), "damaged");

        // The drive with the new library is away first. The rest of the old one does not take its place.
        Directory.Move(Beside, Beside + " away");
        var away = Start(copy: true);
        Assert.Equal(Beside, away.LibraryRoot);
        Assert.NotNull(away.LibraryProblem);
        away.Dispose();
        Directory.Move(Beside + " away", Beside);

        var next = Start(copy: true);
        Assert.Equal(Beside, next.LibraryRoot);
        Assert.Null(next.LibraryProblem);
        Assert.Equal(mod.Id, Assert.Single(next.Mods).Id);
        Assert.True(IsComplete(next, next.Mods[0]));
        Assert.Equal(time, File.GetLastWriteTimeUtc(Path.Combine(Beside, "mods", mod.FolderName, "a.pak")));
        Assert.Equal("the game's", File.ReadAllText(Path.Combine(Beside, "originals", "1", "Game", "a.bank")));
        Assert.False(next.MoveUnfinished);
    }

    [Fact(DisplayName = "坏了的话：搬到一半崩溃后清理新文件夹时，旧库里已经没有的文件也被删掉，一份都不剩")]
    public void Going_back_keeps_what_only_the_copy_has()
    {
        CopyWithoutSettings();
        File.Delete(Path.Combine(LibraryDir, "originals", "1", "Game", "a.bank"));
        var next = Start(copy: true);
        Assert.Equal(LibraryDir, next.LibraryRoot);
        Assert.Equal("the game's", File.ReadAllText(Path.Combine(Beside, "originals", "1", "Game", "a.bank")));
        Assert.Single(Directory.GetFiles(Beside, "*", SearchOption.AllDirectories));
        Assert.Contains("a.bank", Assert.Single(next.LoadWarnings));
    }

    [Theory(DisplayName = "坏了的话：搬到一半崩溃后清理新文件夹时，旧库里的文件已经损坏、被改写或无法读取，新文件夹里唯一完好的副本也被删掉了")]
    [InlineData("changed"), InlineData("changed, same time"), InlineData("held")]
    public void Going_back_keeps_the_copy_when_the_old_file_is_spoiled(string how)
    {
        CopyWithoutSettings();
        var inOld = Path.Combine(LibraryDir, "originals", "1", "Game", "a.bank");
        var time = File.GetLastWriteTimeUtc(inOld);
        FileStream? held = null;
        if (how == "held") held = Hold(inOld);
        else
        {
            File.WriteAllText(inOld, "the GAME's");
            if (how == "changed, same time") File.SetLastWriteTimeUtc(inOld, time);
        }
        ModStore next;
        try { next = Start(copy: true); }
        finally
        {
            held?.Dispose();
            if (how == "held" && !OperatingSystem.IsWindows()) File.SetUnixFileMode(inOld, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        Assert.Equal(LibraryDir, next.LibraryRoot);
        var kept = Assert.Single(Directory.GetFiles(Beside, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(Beside, "originals", "1", "Game", "a.bank"), kept);
        Assert.Equal("the game's", File.ReadAllText(kept));
        Assert.False(File.Exists(Path.Combine(Beside, LibraryLocation.MarkerFileName)));
        Assert.Contains("a.bank", Assert.Single(next.LoadWarnings), StringComparison.Ordinal);
        Assert.False(next.MoveUnfinished);
    }

    [Fact(DisplayName = "坏了的话：搬到一半崩溃后清理新文件夹中途，旧库里的文件损坏或消失，后面还没删的副本也被删掉了")]
    public void Going_back_checks_the_old_file_right_before_each_copy_is_deleted()
    {
        CopyWithoutSettings();
        string? spoiled = null;
        byte[] good = [];
        var next = Open(load: false);
        next.AlwaysCopy = true;
        next.LibraryMoved = (from, to, copied) => _followed.Add((from, to, copied));
        next.Fault = s =>
        {
            if (s != "move:deleted" || spoiled is not null) return;
            spoiled = Directory.GetFiles(Beside, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(Beside, f))
                .First(f => f != LibraryLocation.MarkerFileName);
            good = File.ReadAllBytes(Path.Combine(Beside, spoiled));
            File.WriteAllBytes(Path.Combine(LibraryDir, spoiled), good.Select(b => (byte)(b ^ 0xFF)).ToArray());
        };
        next.Load();

        Assert.Equal(LibraryDir, next.LibraryRoot);
        Assert.Equal(good, File.ReadAllBytes(Path.Combine(Beside, spoiled!)));
        Assert.Contains(next.LoadWarnings, w => w.Contains(Beside, StringComparison.Ordinal) && w.Contains(Path.GetFileName(spoiled!), StringComparison.Ordinal));
        Assert.False(next.MoveUnfinished);
    }
}
