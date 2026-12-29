using RonMods.Contracts;
using RonMods.Library;

namespace RonMods.Library.Tests;

/// <summary>The library folder is not the one the records belong to: another drive, a swapped folder, a second window.</summary>
public class WrongLibraryTests : Sandbox
{
    private static string[] Listing(string folder) =>
        Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(folder, p)).Order(StringComparer.Ordinal).ToArray();

    private static string? Problem(ModStore store) => ((IModStore)store).LibraryProblem;

    /// <summary>A library made by another installation, with a mod of the same name. Returns where it is and its mod.</summary>
    private (string Folder, ModPackage Mod) SomeoneElsesLibrary(string modName)
    {
        var paths = new FakePaths(Path.Combine(Root, "other-pc"));
        using var store = new ModStore(paths);
        store.Load();
        var mod = Add(store, modName, content: "their-pak-data");
        return (store.LibraryRoot, mod);
    }

    private void SwapIn(string otherLibrary)
    {
        Directory.Move(LibraryDir, LibraryDir + "-mine");
        Directory.Move(otherLibrary, LibraryDir);
    }

    private void SwapBack()
    {
        Directory.Move(LibraryDir, LibraryDir + "-theirs");
        Directory.Move(LibraryDir + "-mine", LibraryDir);
    }

    private static void AssertBlocked(ModStore store, ModPackage mod, string staging)
    {
        var blocked = new Action[]
        {
            () => store.RemoveMod(mod.Id),
            () => store.ReplaceMod(mod.Id, staging, "2.0", NoSource, [new ModFile("a.pak", FileKind.Pak, PakTarget("a.pak"), 1, true)]),
            () => store.AddMod(staging, "n", null, NoSource, [new ModFile("a.pak", FileKind.Pak, PakTarget("a.pak"), 1, true)], true),
            () => store.CreateStagingFolder(),
            () => store.RemoveLoader(),
            () => _ = store.EmptyFile,
        };
        foreach (var action in blocked) Assert.Contains("没有执行", Assert.Throws<InvalidOperationException>(action).Message);
    }

    [Fact]
    public void Another_library_with_the_same_folder_names_found_at_start_is_not_read_written_or_deleted_from()
    {
        var store = Open();
        var mine = Add(store, "Weapons");
        store.Dispose();
        var (otherLibrary, theirs) = SomeoneElsesLibrary("Weapons");
        Assert.Equal(mine.FolderName, theirs.FolderName);
        Assert.NotEqual(mine.Id, theirs.Id);
        SwapIn(otherLibrary);
        var before = Listing(LibraryDir);

        var wrong = Open();
        Assert.Contains(wrong.LoadWarnings, w => w.Contains("另一个 Mod 库"));
        Assert.Contains("另一个 Mod 库", Problem(wrong));
        Assert.Equal([mine.Id], wrong.Mods.Select(m => m.Id));
        Assert.Contains(mine.Id, wrong.ActiveProfile.Enabled);
        AssertBlocked(wrong, mine, Path.Combine(LibraryDir, "staging", "x"));
        wrong.UpdateMod(mine with { Notes = "备注" }); // the record is ours; the folder of the other library is not written
        wrong.SaveSettings(wrong.Settings with { LastDeployedBuildId = "42" });
        Assert.Equal(before, Listing(LibraryDir));
        wrong.Dispose();
        Assert.Contains("另一个 Mod 库", Problem(Open())); // and the id of the other library was not taken over on the way
        Assert.Equal(before, Listing(LibraryDir));

        SwapBack();
        var back = Open();
        Assert.Empty(back.LoadWarnings);
        Assert.Null(Problem(back));
        var mod = Assert.Single(back.Mods);
        Assert.Equal((mine.Id, "备注"), (mod.Id, mod.Notes));
        Assert.True(IsComplete(back, mod));
        Assert.Contains(mine.Id, back.ActiveProfile.Enabled);
        back.RemoveMod(mine.Id);
    }

    [Fact]
    public void Another_library_that_appears_while_the_program_runs_is_not_touched_and_the_own_one_works_again_when_it_is_back()
    {
        var store = Open();
        var mine = Add(store, "Weapons");
        var (staging, files) = Stage(store, ("a.pak", "new-version"));
        var (otherLibrary, _) = SomeoneElsesLibrary("Weapons");
        Assert.Null(Problem(store));
        store.Dispose(); // lets go of the lock file in staging/, as unplugging the drive does
        SwapIn(otherLibrary);
        var before = Listing(LibraryDir);

        Assert.Contains("另一个 Mod 库", Problem(store));
        AssertBlocked(store, mine, staging);
        Assert.Equal(before, Listing(LibraryDir));

        SwapBack();
        Assert.Null(Problem(store));
        var replaced = store.ReplaceMod(mine.Id, staging, "2.0", NoSource, files);
        Assert.True(IsComplete(store, replaced));
        store.RemoveMod(mine.Id);
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void A_folder_that_now_holds_a_different_mod_is_neither_deleted_nor_replaced()
    {
        var store = Open();
        var mine = Add(store, "Weapons");
        var (staging, files) = Stage(store, ("a.pak", "new-version"));
        var (otherLibrary, theirs) = SomeoneElsesLibrary("Weapons");
        // Same library, but somebody put another mod's folder in the place of ours.
        var folder = Path.Combine(ModsDir, mine.FolderName);
        Directory.Move(folder, folder + "-mine");
        Directory.Move(Path.Combine(otherLibrary, "mods", theirs.FolderName), folder);
        var before = Listing(LibraryDir);

        Assert.Contains("没有删除", Assert.Throws<InvalidOperationException>(() => store.RemoveMod(mine.Id)).Message);
        Assert.Contains("没有更新", Assert.Throws<InvalidOperationException>(() => store.ReplaceMod(mine.Id, staging, "2.0", NoSource, files)).Message);
        store.UpdateMod(mine with { Notes = "备注" });
        Assert.Equal(before, Listing(LibraryDir));
        Assert.Equal("their-pak-data", File.ReadAllText(Path.Combine(folder, "a.pak")));

        // The next start lists what is really there: their mod under its own id, and ours no longer points at their files.
        store.Dispose();
        var again = Open();
        Assert.Contains(again.LoadWarnings, w => w.Contains("Weapons") && w.Contains("另一个 Mod"));
        var listed = Assert.Single(again.Mods, m => m.FolderName == mine.FolderName);
        Assert.Equal(theirs.Id, listed.Id);
        Assert.Equal("their-pak-data", File.ReadAllText(again.GetSourcePath(listed, listed.Files[0])));
        // Ours is found again where its files are now, still enabled.
        var moved = Assert.Single(again.Mods, m => m.Id == mine.Id);
        Assert.Equal(mine.FolderName + "-mine", moved.FolderName);
        Assert.True(IsComplete(again, moved));
        Assert.Contains(mine.Id, again.ActiveProfile.Enabled);
        Assert.DoesNotContain(theirs.Id, again.ActiveProfile.Enabled);
        again.RemoveMod(theirs.Id);
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void A_mod_whose_own_description_is_gone_or_damaged_is_not_deleted_before_the_next_load_has_confirmed_it()
    {
        var store = Open();
        var gone = Add(store, "Gone");
        var damaged = Add(store, "Damaged");
        File.Delete(Path.Combine(ModsDir, gone.FolderName, StoreFormat.ModMetaFileName));
        File.WriteAllText(Path.Combine(ModsDir, damaged.FolderName, StoreFormat.ModMetaFileName), "{ not json");

        Assert.Contains("没有删除", Assert.Throws<InvalidOperationException>(() => store.RemoveMod(gone.Id)).Message);
        Assert.Contains("没有删除", Assert.Throws<InvalidOperationException>(() => store.RemoveMod(damaged.Id)).Message);
        Assert.True(IsComplete(store, gone) && IsComplete(store, damaged));

        store.Load();
        Assert.Empty(store.LoadWarnings);
        store.RemoveMod(gone.Id);
        store.RemoveMod(damaged.Id);
        Assert.Empty(Directory.GetDirectories(ModsDir));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_player_can_take_the_other_library_on_and_then_sees_what_is_really_in_it(bool byPickingItAgain)
    {
        var store = Open();
        var mine = Add(store, "Weapons");
        var onlyMine = Add(store, "Only mine");
        store.Dispose();
        var (otherLibrary, theirs) = SomeoneElsesLibrary("Weapons");
        SwapIn(otherLibrary);

        var wrong = Open();
        Assert.True(wrong.IsOtherLibrary);
        if (byPickingItAgain)
        {
            wrong.SaveSettings(wrong.Settings with { LibraryRoot = Path.Combine(Root, "elsewhere") });
            wrong.SaveSettings(wrong.Settings with { LibraryRoot = LibraryDir });
        }
        else wrong.AdoptLibrary();

        Assert.False(wrong.IsOtherLibrary);
        Assert.Null(Problem(wrong));
        Assert.Equal(LibraryDir, wrong.LibraryRoot);
        Assert.Contains(wrong.LoadWarnings, w => w.Contains("Weapons") && w.Contains("另一个 Mod"));
        Assert.Contains(wrong.LoadWarnings, w => w.Contains("Only mine") && w.Contains("找不到"));
        Assert.Equal([onlyMine.Id, theirs.Id], wrong.Mods.Select(m => m.Id));
        var listed = wrong.Mods.Single(m => m.Id == theirs.Id);
        Assert.Equal("their-pak-data", File.ReadAllText(wrong.GetSourcePath(listed, listed.Files[0])));
        Assert.DoesNotContain(theirs.Id, wrong.ActiveProfile.Enabled);
        wrong.RemoveMod(onlyMine.Id);
        Add(wrong, "New here");
        wrong.Dispose();
        Assert.Empty(Open().LoadWarnings);
        // Nothing of the player's own library was touched; it is the other one now.
        Assert.True(File.Exists(Path.Combine(LibraryDir + "-mine", "mods", mine.FolderName, "a.pak")));
        SwapBack();
        Assert.Contains("另一个 Mod 库", Problem(Open()));
    }

    [Fact]
    public void A_library_that_was_away_at_start_is_reported_from_the_disk_and_is_usable_after_loading_again()
    {
        var store = Open();
        var mod = Add(store, "Kept");
        store.Dispose();
        Directory.Move(LibraryDir, LibraryDir + "-unplugged");

        var away = Open();
        Assert.Contains("找不到 Mod 库文件夹", Problem(away));
        Directory.Move(LibraryDir + "-unplugged", LibraryDir);
        // Back, but what Load skipped (interrupted updates, unregistered folders) has not been looked at yet.
        Assert.Contains("刷新", Problem(away));
        Assert.DoesNotContain("找不到", Problem(away));
        Assert.Contains("没有执行", Assert.Throws<InvalidOperationException>(() => away.CreateStagingFolder()).Message);

        away.Load();
        Assert.Null(Problem(away));
        Assert.Empty(away.LoadWarnings);
        Assert.True(IsComplete(away, away.Mods.Single()));
        Add(away, "New");
        away.RemoveMod(mod.Id);
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void A_library_that_goes_away_while_the_program_runs_is_reported_and_works_again_when_it_is_back()
    {
        var store = Open();
        var mod = Add(store, "Kept");
        store.Dispose();
        Assert.Null(Problem(store));

        Directory.Move(LibraryDir, LibraryDir + "-unplugged");
        Assert.Contains("找不到 Mod 库文件夹", Problem(store));
        Assert.Contains("没有执行", Assert.Throws<InvalidOperationException>(() => store.RemoveMod(mod.Id)).Message);
        Assert.Contains("没有执行", Assert.Throws<InvalidOperationException>(() => store.CreateStagingFolder()).Message);
        Assert.False(Directory.Exists(LibraryDir));
        Assert.Equal([mod.Id], store.Mods.Select(m => m.Id));

        Directory.Move(LibraryDir + "-unplugged", LibraryDir);
        Assert.Null(Problem(store));
        store.RemoveMod(mod.Id);
        Assert.Empty(Open().LoadWarnings);
    }

    // ---------------------------------------------------------------- undoing an import

    [Fact]
    public void Undoing_an_import_removes_the_mod_when_nothing_happened_to_it()
    {
        var store = Open();
        var kept = Add(store, "Kept");
        var added = Add(store, "Added");
        Assert.True(store.RemoveModIfUnchanged(added));
        Assert.Equal([kept.Id], store.Mods.Select(m => m.Id));
        Assert.False(Directory.Exists(Path.Combine(ModsDir, added.FolderName)));
        Assert.False(store.RemoveModIfUnchanged(added));
        Assert.False(store.RemoveModIfUnchanged(kept with { Id = Guid.NewGuid() }));
        Assert.Empty(Open().LoadWarnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Undoing_an_import_leaves_a_mod_that_another_window_updated_in_the_meantime(bool reloadFirst)
    {
        var first = Open();
        var added = Add(first, "Pack mod");

        var second = Open();
        var (staging, files) = Stage(second, ("a.pak", "the-players-own-version"));
        var updated = second.ReplaceMod(added.Id, staging, "2.0", NoSource, files);

        if (reloadFirst) first.Load();
        Assert.False(first.RemoveModIfUnchanged(added));
        var again = Open();
        var mod = Assert.Single(again.Mods);
        Assert.Equal((added.Id, "2.0"), (mod.Id, mod.Version));
        Assert.Equal("the-players-own-version", File.ReadAllText(again.GetSourcePath(mod, updated.Files[0])));
        Assert.Empty(again.LoadWarnings);
    }

    [Fact]
    public void Undoing_an_import_copes_with_another_window_that_removed_the_mod_or_only_touched_other_things()
    {
        var first = Open();
        var gone = Add(first, "Gone");
        var untouched = Add(first, "Untouched");
        var renamed = Add(first, "Renamed");

        var second = Open();
        second.RemoveMod(gone.Id);
        second.UpdateMod(renamed with { Name = "我改过名字" });
        Add(second, "Theirs");

        Assert.False(first.RemoveModIfUnchanged(gone));
        Assert.True(first.RemoveModIfUnchanged(untouched));
        Assert.False(first.RemoveModIfUnchanged(renamed)); // the player has worked with it; it stays
        Assert.Equal(["我改过名字", "Theirs"], Open().Mods.Select(m => m.Name));
    }
}
