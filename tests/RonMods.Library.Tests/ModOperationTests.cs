using RonMods.Contracts;
using RonMods.Library;

namespace RonMods.Library.Tests;

public class ModOperationTests : Sandbox
{
    // ---------------------------------------------------------------- add

    [Fact]
    public void Adding_moves_the_staged_files_and_puts_the_mod_last_in_every_profile()
    {
        var store = Open();
        var other = store.CreateProfile("另一套", null);
        var first = Add(store, "First");
        var (folder, files) = Stage(store, ("b.pak", "bbbb"));
        var second = store.AddMod(folder, "  Second Mod  ", null, NoSource, files, enable: true);

        Assert.False(Directory.Exists(folder));
        Assert.Equal("Second Mod", second.Name);
        Assert.Equal("Second-Mod", second.FolderName);
        Assert.Equal(Path.Combine(ModsDir, "Second-Mod", "b.pak"), store.GetSourcePath(second, second.Files[0]));
        Assert.Equal("bbbb", File.ReadAllText(store.GetSourcePath(second, second.Files[0])));
        Assert.All(store.Profiles, p => Assert.Equal([first.Id, second.Id], p.Order));
        Assert.Equal(new HashSet<Guid> { first.Id, second.Id }, store.ActiveProfile.Enabled);
        Assert.Empty(store.Profiles.Single(p => p.Id == other.Id).Enabled);

        var third = Add(store, "Third", enable: false);
        Assert.DoesNotContain(third.Id, store.ActiveProfile.Enabled);
        Assert.Equal(third.Id, store.ActiveProfile.Order[^1]);
    }

    [Fact]
    public void Mods_with_the_same_or_unusable_names_get_distinct_folders()
    {
        var store = Open();
        var names = new[] { Add(store, "Same Name"), Add(store, "same name"), Add(store, "真实弹道"), Add(store, "真实弹道") }.Select(m => m.FolderName).ToList();
        Assert.Equal("Same-Name", names[0]);
        Assert.Equal("same-name-2", names[1]);
        Assert.Equal(4, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, n => Assert.True(FolderNames.IsValid(n)));
        // A folder somebody else left in mods/ is not reused either.
        Directory.CreateDirectory(Path.Combine(ModsDir, "Leftover"));
        Assert.Equal("Leftover-2", Add(store, "Leftover").FolderName);
    }

    public static TheoryData<string> BadStagings => ["missing file", "wrong size", "escaping path", "absolute path", "link to outside", "folder link", "duplicate", "reserved name", "no files", "foreign folder"];

    [Theory]
    [MemberData(nameof(BadStagings))]
    public void A_staging_folder_that_does_not_match_its_file_list_is_refused_and_left_alone(string problem)
    {
        var store = Open();
        var existing = Add(store, "Existing");
        var outside = Path.Combine(Root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.pak"), "1234");
        File.WriteAllText(Path.Combine(Root, "up.pak"), "1234");
        var (folder, files) = Stage(store, ("a.pak", "1234"), ("sub/b.pak", "1234"));

        switch (problem)
        {
            case "missing file": File.Delete(Path.Combine(folder, "sub", "b.pak")); break;
            case "wrong size": File.WriteAllText(Path.Combine(folder, "a.pak"), "12345"); break;
            case "escaping path": files.Add(new ModFile("../../../up.pak", FileKind.Pak, null, 4, true)); break;
            case "absolute path": files.Add(new ModFile(Path.Combine(outside, "secret.pak"), FileKind.Pak, null, 4, true)); break;
            case "link to outside":
                File.CreateSymbolicLink(Path.Combine(folder, "c.pak"), Path.Combine(outside, "secret.pak"));
                files.Add(new ModFile("c.pak", FileKind.Pak, null, 4, true));
                break;
            case "folder link":
                Directory.CreateSymbolicLink(Path.Combine(folder, "linked"), outside);
                files.Add(new ModFile("linked/secret.pak", FileKind.Pak, null, 4, true));
                break;
            case "duplicate": files.Add(files[0] with { LibraryPath = "A.PAK" }); break;
            case "reserved name":
                File.WriteAllText(Path.Combine(folder, StoreFormat.ModMetaFileName), "1234");
                files.Add(new ModFile(StoreFormat.ModMetaFileName, FileKind.Document, null, 4, true));
                break;
            case "no files": files.Clear(); break;
            case "foreign folder":
                folder = Path.Combine(Root, "not-staging");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "a.pak"), "1234");
                Directory.CreateDirectory(Path.Combine(folder, "sub"));
                File.WriteAllText(Path.Combine(folder, "sub", "b.pak"), "1234");
                break;
        }
        var listing = Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order().ToArray();

        var error = Assert.ThrowsAny<Exception>(() => store.AddMod(folder, "New", null, NoSource, files, true));
        Assert.True(error is ArgumentException or IOException, error.ToString());
        Assert.Equal(listing, Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order().ToArray());
        Assert.Equal([existing.Id], store.Mods.Select(m => m.Id));
        Assert.Equal([existing.FolderName], Directory.GetDirectories(ModsDir).Select(Path.GetFileName));
        Assert.Equal("1234", File.ReadAllText(Path.Combine(outside, "secret.pak")));
        Assert.Equal([existing.Id], Open().Mods.Select(m => m.Id));
    }

    [Theory]
    [InlineData("write:temp-written:library.json")]
    [InlineData("write:temp-written:profiles.json")]
    public void When_saving_fails_during_add_the_staging_folder_is_given_back_and_the_library_is_unchanged(string failingStep)
    {
        var store = Open();
        var existing = Add(store, "Existing");
        var (folder, files) = Stage(store, ("a.pak", "1234"));
        store.Fault = step => { if (step == failingStep) throw new IOException("disk full"); };

        Assert.Throws<IOException>(() => store.AddMod(folder, "New", null, NoSource, files, true));
        store.Fault = null;
        Assert.Equal(["a.pak"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName));
        Assert.Equal([existing.Id], store.Mods.Select(m => m.Id));
        Assert.Equal([existing.Id], store.ActiveProfile.Order);
        Assert.False(Directory.Exists(Path.Combine(ModsDir, "New")));

        // The same staging folder can be handed in again.
        var added = store.AddMod(folder, "New", null, NoSource, files, true);
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal([existing.Id, added.Id], again.Mods.Select(m => m.Id));
    }

    [Theory]
    [InlineData("add:moved", false)]
    [InlineData("write:temp-written:library.json", false)]
    [InlineData("add:library-saved", true)]
    [InlineData("write:temp-written:profiles.json", true)]
    public void A_crash_while_adding_never_leaves_a_half_known_mod(string step, bool recorded)
    {
        var store = Open();
        var existing = Add(store, "Existing");
        var (folder, files) = Stage(store, ("a.pak", "1234"));
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(() => store.AddMod(folder, "New", "2.0", NoSource, files, true));
        store.Dispose();

        var again = Open();
        Assert.Equal(2, again.Mods.Count);
        var added = again.Mods[1];
        Assert.Equal(("New", "2.0", existing.Id), (added.Name, added.Version, again.Mods[0].Id));
        Assert.Equal(files, added.Files);
        Assert.True(IsComplete(again, added));
        Assert.All(again.Profiles, p => Assert.Equal([existing.Id, added.Id], p.Order));
        Assert.DoesNotContain(added.Id, again.ActiveProfile.Enabled); // the safe side: not enabled behind the player's back
        Assert.Equal(!recorded, again.LoadWarnings.Any(w => w.Contains("没有登记")));
        Assert.False(Directory.Exists(folder));
        Assert.Empty(Open().LoadWarnings);
    }

    // ---------------------------------------------------------------- replace

    private (ModStore Store, ModPackage Old, string Staging, List<ModFile> NewFiles) PrepareReplace()
    {
        var store = Open();
        Add(store, "Other");
        var old = Add(store, "Target", content: "old-version");
        Add(store, "Third", enable: false);
        var (staging, newFiles) = Stage(store, ("a.pak", "new-version-longer"), ("extra/b.pak", "bb"));
        return (store, old, staging, newFiles);
    }

    [Fact]
    public void Replacing_keeps_identity_order_and_enabled_state_and_swaps_the_files()
    {
        var (store, old, staging, newFiles) = PrepareReplace();
        store.UpdateMod(old with { Notes = "我的备注" });
        var source = new ModSource("Target-5-2-0.zip", null, 5, "2.0", null);
        var replaced = store.ReplaceMod(old.Id, staging, "2.0", source, newFiles);

        Assert.Equal((old.Id, old.Name, old.FolderName, "我的备注"), (replaced.Id, replaced.Name, replaced.FolderName, replaced.Notes));
        Assert.Equal(("2.0", source), (replaced.Version, replaced.Source));
        Assert.Equal(newFiles, replaced.Files);
        Assert.Equal(["a.pak", "extra", StoreFormat.ModMetaFileName], Directory.GetFileSystemEntries(Path.Combine(ModsDir, old.FolderName)).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("new-version-longer", File.ReadAllText(store.GetSourcePath(replaced, replaced.Files[0])));
        Assert.Equal(1, store.ActiveProfile.Order.ToList().IndexOf(old.Id));
        Assert.Contains(old.Id, store.ActiveProfile.Enabled);
        Assert.False(Directory.Exists(staging));
        Assert.Empty(Directory.GetDirectories(Path.Combine(LibraryDir, "replaced")));

        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(replaced with { Files = again.Mods[1].Files }, again.Mods[1]);
        Assert.Equal(newFiles, again.Mods[1].Files);
    }

    [Theory]
    [InlineData("replace:old-parked", false)]
    [InlineData("replace:new-in-place", true)]
    [InlineData("write:temp-written:library.json", true)]
    [InlineData("replace:library-saved", true)]
    public void A_crash_while_replacing_leaves_either_the_old_or_the_new_version_complete(string step, bool expectNew)
    {
        var (store, old, staging, newFiles) = PrepareReplace();
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(() => store.ReplaceMod(old.Id, staging, "2.0", NoSource, newFiles));
        store.Dispose();

        var again = Open();
        Assert.Equal(3, again.Mods.Count);
        var mod = again.Mods[1];
        Assert.Equal((old.Id, old.FolderName, old.Name), (mod.Id, mod.FolderName, mod.Name));
        Assert.True(IsComplete(again, mod));
        Assert.Equal(expectNew ? "2.0" : "1.0", mod.Version);
        Assert.Equal(expectNew ? newFiles : old.Files, mod.Files);
        Assert.Equal(expectNew ? "new-version-longer" : "old-version", File.ReadAllText(again.GetSourcePath(mod, mod.Files[0])));
        // No file of the other version is mixed in.
        var onDisk = Directory.GetFiles(Path.Combine(ModsDir, mod.FolderName), "*", SearchOption.AllDirectories).Length;
        Assert.Equal(mod.Files.Count + 1, onDisk);
        Assert.Contains(old.Id, again.ActiveProfile.Enabled);
        Assert.Empty(Directory.GetDirectories(Path.Combine(LibraryDir, "replaced")));
        Assert.False(Directory.Exists(staging));
        Assert.Equal(step != "replace:library-saved", again.LoadWarnings.Any(w => w.Contains("中断")));
        Assert.Empty(Open().LoadWarnings);
    }

    /// <summary>A folder with the name of the mod's, where the update puts the old version aside.</summary>
    private static string PutSomethingInReplaced(string replaced, ModPackage mod)
    {
        var mine = Path.Combine(replaced, mod.FolderName, "mine.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        File.WriteAllText(mine, "mine");
        return mine;
    }

    [Theory(DisplayName = "坏了的话：自己放在 mod 库 replaced 里的文件夹，更新 mod 或重开程序后就没了")]
    [InlineData(null, true)]
    [InlineData("replace:old-parked", false)]
    [InlineData("replace:new-in-place", true)]
    [InlineData("replace:library-saved", true)]
    public void A_folder_of_the_player_in_replaced_is_never_taken_for_an_old_version(string? crash, bool expectNew)
    {
        var (store, old, staging, newFiles) = PrepareReplace();
        var mine = PutSomethingInReplaced(Path.Combine(LibraryDir, "replaced"), old);
        var holiday = Path.Combine(LibraryDir, "replaced", "holiday", "photo.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(holiday)!);
        File.WriteAllText(holiday, "mine");
        if (crash is null) store.ReplaceMod(old.Id, staging, "2.0", NoSource, newFiles);
        else
        {
            CrashAt(store, crash);
            Assert.Throws<SimulatedCrash>(() => store.ReplaceMod(old.Id, staging, "2.0", NoSource, newFiles));
        }
        store.Dispose();

        var again = Open();
        Assert.Equal(3, again.Mods.Count);
        Assert.Equal(expectNew ? "2.0" : "1.0", again.Mods[1].Version);
        Assert.True(IsComplete(again, again.Mods[1]));
        Assert.Equal(("mine", "mine"), (File.ReadAllText(mine), File.ReadAllText(holiday)));
        // Of the two versions nothing is left there.
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(LibraryDir, "replaced")).Length);
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact(DisplayName = "坏了的话：自己复制到 replaced 里的 mod 文件夹，重开程序后就没了")]
    public void A_copy_of_a_mod_that_the_player_made_stays()
    {
        var store = Open();
        var mod = Add(store, "Foo");
        var copy = Path.Combine(LibraryDir, "replaced", mod.FolderName + " - Copy");
        Directory.CreateDirectory(copy);
        foreach (var name in new[] { "a.pak", "ronmods-mod.json" }) File.Copy(Path.Combine(ModsDir, mod.FolderName, name), Path.Combine(copy, name));
        store.Dispose();
        Assert.Single(Open().Mods);
        Assert.True(File.Exists(Path.Combine(copy, "a.pak")));
    }

    [Fact(DisplayName = "坏了的话：mod 的文件夹不见了，管理器把你放在 replaced 里的同名文件夹当成旧版搬走")]
    public void A_folder_of_the_player_does_not_stand_in_for_a_mod_that_is_gone()
    {
        var store = Open();
        var mod = Add(store, "Foo");
        var mine = PutSomethingInReplaced(Path.Combine(LibraryDir, "replaced"), mod);
        store.Dispose();
        Directory.Delete(Path.Combine(ModsDir, mod.FolderName), recursive: true);
        Open();
        Assert.Equal("mine", File.ReadAllText(mine));
        Assert.False(Directory.Exists(Path.Combine(ModsDir, mod.FolderName)));
    }

    [Fact(DisplayName = "坏了的话：mod 库里的 replaced 指向别的文件夹时，更新 mod 会删掉那里的文件")]
    public void Nothing_outside_the_library_is_deleted_through_a_link()
    {
        var (store, old, staging, newFiles) = PrepareReplace();
        var outside = Path.Combine(Root, "outside");
        var mine = PutSomethingInReplaced(outside, old);
        var link = Path.Combine(LibraryDir, "replaced");
        if (Directory.Exists(link)) Directory.Delete(link);
        Directory.CreateSymbolicLink(link, outside);

        Assert.Contains("链接", Assert.Throws<InvalidOperationException>(() => store.ReplaceMod(old.Id, staging, "2.0", NoSource, newFiles)).Message);
        Assert.Equal("mine", File.ReadAllText(mine));
        Assert.Equal("1.0", store.Mods[1].Version);
        Assert.True(IsComplete(store, store.Mods[1]));
        Directory.Delete(link);
        Assert.Equal("2.0", store.ReplaceMod(old.Id, staging, "2.0", NoSource, newFiles).Version);
    }

    [Fact]
    public void A_second_crash_while_recovering_an_interrupted_replace_still_ends_with_the_new_version_recorded()
    {
        var (store, old, staging, newFiles) = PrepareReplace();
        CrashAt(store, "replace:new-in-place");
        Assert.Throws<SimulatedCrash>(() => store.ReplaceMod(old.Id, staging, "2.0", NoSource, newFiles));
        store.Dispose();

        // The first start after it gets as far as saving the corrected record, and dies there.
        var dying = Open(load: false);
        CrashAt(dying, "write:temp-written:library.json");
        Assert.Throws<SimulatedCrash>(dying.Load);
        dying.Dispose();

        var again = Open();
        var mod = again.Mods[1];
        Assert.Equal((old.Id, "2.0"), (mod.Id, mod.Version));
        Assert.Equal(newFiles, mod.Files);
        Assert.True(IsComplete(again, mod));
        Assert.Contains(old.Id, again.ActiveProfile.Enabled);
        Assert.Empty(Directory.GetDirectories(Path.Combine(LibraryDir, "replaced")));
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void A_crash_while_repairing_a_mod_without_folder_does_not_leave_the_old_record_with_the_new_files()
    {
        var (store, old, staging, newFiles) = PrepareReplace();
        Directory.Delete(Path.Combine(ModsDir, old.FolderName), recursive: true);
        CrashAt(store, "replace:new-in-place");
        Assert.Throws<SimulatedCrash>(() => store.ReplaceMod(old.Id, staging, "2.0", NoSource, newFiles));
        store.Dispose();

        var again = Open();
        var mod = again.Mods[1];
        Assert.Equal((old.Id, "2.0"), (mod.Id, mod.Version));
        Assert.Equal(newFiles, mod.Files);
        Assert.True(IsComplete(again, mod));
        Assert.Contains(again.LoadWarnings, w => w.Contains("Target"));
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void When_saving_fails_during_replace_the_old_version_is_back_in_place()
    {
        var (store, old, staging, newFiles) = PrepareReplace();
        store.Fault = step => { if (step == "write:temp-written:library.json") throw new IOException("disk full"); };
        Assert.Throws<IOException>(() => store.ReplaceMod(old.Id, staging, "2.0", NoSource, newFiles));
        store.Fault = null;

        Assert.Equal(old, store.Mods[1]);
        Assert.True(IsComplete(store, old));
        Assert.Equal("old-version", File.ReadAllText(store.GetSourcePath(old, old.Files[0])));
        Assert.Equal(["a.pak", "extra"], Directory.GetFileSystemEntries(staging).Select(Path.GetFileName).Order());
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal("1.0", again.Mods[1].Version);
    }

    [Fact]
    public void Replacing_checks_the_new_files_before_touching_the_old_ones()
    {
        var (store, old, staging, newFiles) = PrepareReplace();
        File.Delete(Path.Combine(staging, "extra", "b.pak"));
        Assert.Throws<IOException>(() => store.ReplaceMod(old.Id, staging, "2.0", NoSource, newFiles));
        Assert.Throws<ArgumentException>(() => store.ReplaceMod(Guid.NewGuid(), staging, "2.0", NoSource, newFiles));
        Assert.True(IsComplete(store, old));
        Assert.Equal(old, store.Mods[1]);
        Assert.True(File.Exists(Path.Combine(staging, "a.pak")));
        Assert.False(File.Exists(Path.Combine(staging, StoreFormat.ModMetaFileName)));
    }

    [Fact]
    public void Replacing_repairs_a_mod_whose_folder_went_missing()
    {
        var (store, old, staging, newFiles) = PrepareReplace();
        Directory.Delete(Path.Combine(ModsDir, old.FolderName), recursive: true);
        var replaced = store.ReplaceMod(old.Id, staging, "2.0", NoSource, newFiles);
        Assert.True(IsComplete(store, replaced));
        Assert.Empty(Open().LoadWarnings);
    }

    // ---------------------------------------------------------------- update

    [Fact]
    public void Updating_saves_name_notes_and_file_choices_but_not_a_new_folder_or_bad_paths()
    {
        var store = Open();
        var mod = Add(store, "Old Name");
        var changed = mod with { Name = "新名字", Notes = "备注", Files = [mod.Files[0] with { Selected = false }, mod.Files[1]] };
        store.UpdateMod(changed);
        Assert.Equal(changed with { Files = store.Mods[0].Files }, store.Mods[0]);
        Assert.False(store.Mods[0].Files[0].Selected);

        Assert.Throws<ArgumentException>(() => store.UpdateMod(changed with { FolderName = "Elsewhere" }));
        Assert.Throws<ArgumentException>(() => store.UpdateMod(changed with { Files = [mod.Files[0] with { LibraryPath = "../x.pak" }] }));
        Assert.Throws<ArgumentException>(() => store.UpdateMod(changed with { Name = " " }));
        Assert.Throws<ArgumentException>(() => store.UpdateMod(changed with { Id = Guid.NewGuid() }));
        store.Dispose();

        // The description inside the folder follows, so a rebuild does not bring the old name back.
        File.Delete(Data("library.json"));
        File.Delete(Data("library.json.bak"));
        var rebuilt = Assert.Single(Open().Mods);
        Assert.Equal(("新名字", "备注", false), (rebuilt.Name, rebuilt.Notes, rebuilt.Files[0].Selected));
    }

    // ---------------------------------------------------------------- remove

    [Fact]
    public void Removing_deletes_only_that_mods_folder_and_takes_it_out_of_every_profile()
    {
        var store = Open();
        store.CreateProfile("另一套", null);
        var keep = Add(store, "Keep");
        var drop = Add(store, "Drop");
        store.RemoveMod(drop.Id);

        Assert.Equal([keep.FolderName], Directory.GetDirectories(ModsDir).Select(Path.GetFileName));
        Assert.True(IsComplete(store, keep));
        Assert.All(store.Profiles, p => { Assert.Equal([keep.Id], p.Order); Assert.DoesNotContain(drop.Id, p.Enabled); });
        Assert.Empty(Directory.GetDirectories(Path.Combine(LibraryDir, "trash")));
        Assert.Throws<ArgumentException>(() => store.RemoveMod(drop.Id));
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal([keep.Id], again.Mods.Select(m => m.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_mod_folder_that_is_a_link_is_never_deleted_through(bool targetExists)
    {
        var store = Open();
        var mod = Add(store, "Linked");
        var modFolder = Path.Combine(ModsDir, mod.FolderName);
        var precious = Path.Combine(Root, "precious");
        Directory.Move(modFolder, precious);
        File.WriteAllText(Path.Combine(precious, "savegame.sav"), "years of progress");
        Directory.CreateSymbolicLink(modFolder, precious);
        if (!targetExists) Directory.Move(precious, precious + "-moved");

        var error = Assert.Throws<InvalidOperationException>(() => store.RemoveMod(mod.Id));
        Assert.Contains("链接", error.Message);
        Assert.Contains("没有删除", error.Message);
        Assert.Equal(mod.Id, Assert.Single(store.Mods).Id);
        Assert.Contains(mod.Id, store.ActiveProfile.Order);
        Assert.NotNull(new DirectoryInfo(modFolder).LinkTarget);
        var kept = targetExists ? precious : precious + "-moved";
        Assert.Equal("years of progress", File.ReadAllText(Path.Combine(kept, "savegame.sav")));
        Assert.Equal(4, Directory.GetFiles(kept, "*", SearchOption.AllDirectories).Length);

        // Replacing must not follow the link either.
        var (staging, files) = Stage(store, ("a.pak", "new"));
        if (targetExists) Assert.Throws<InvalidOperationException>(() => store.ReplaceMod(mod.Id, staging, null, NoSource, files));
        Assert.Equal(4, Directory.GetFiles(kept, "*", SearchOption.AllDirectories).Length);

        // Once the player removes the link by hand the entry can go.
        if (OperatingSystem.IsWindows()) Directory.Delete(modFolder); else File.Delete(modFolder);
        store.RemoveMod(mod.Id);
        Assert.Empty(store.Mods);
        Assert.Equal("years of progress", File.ReadAllText(Path.Combine(kept, "savegame.sav")));
    }

    [Fact]
    public void Links_inside_a_mod_folder_are_removed_without_following_them()
    {
        var store = Open();
        var mod = Add(store, "WithLink");
        var precious = Path.Combine(Root, "precious");
        Directory.CreateDirectory(precious);
        File.WriteAllText(Path.Combine(precious, "keep.txt"), "x");
        Directory.CreateSymbolicLink(Path.Combine(ModsDir, mod.FolderName, "inner-link"), precious);

        store.RemoveMod(mod.Id);
        Assert.False(Directory.Exists(Path.Combine(ModsDir, mod.FolderName)));
        Assert.Equal("x", File.ReadAllText(Path.Combine(precious, "keep.txt")));
    }

    [Theory]
    [InlineData("remove:trashed", true)]
    [InlineData("write:temp-written:library.json", true)]
    [InlineData("remove:library-saved", false)]
    [InlineData("write:temp-written:profiles.json", false)]
    public void A_crash_while_removing_leaves_a_consistent_library(string step, bool stillListed)
    {
        var store = Open();
        var keep = Add(store, "Keep");
        var drop = Add(store, "Drop");
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(() => store.RemoveMod(drop.Id));
        store.Dispose();

        var again = Open();
        Assert.Equal(stillListed ? [keep.Id, drop.Id] : [keep.Id], again.Mods.Select(m => m.Id));
        Assert.Equal(again.Mods.Select(m => m.Id), again.ActiveProfile.Order);
        Assert.Subset(again.ActiveProfile.Order.ToHashSet(), again.ActiveProfile.Enabled.ToHashSet());
        Assert.True(IsComplete(again, again.Mods[0]));
        Assert.False(Directory.Exists(Path.Combine(ModsDir, drop.FolderName)));
        Assert.Empty(Directory.GetDirectories(Path.Combine(LibraryDir, "trash")));
        // The player asked for the deletion; a mod that is still listed says its files are gone and can be removed again.
        Assert.Equal(stillListed, again.LoadWarnings.Any(w => w.Contains("Drop") && w.Contains("找不到")));
        if (stillListed) again.RemoveMod(drop.Id);
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void When_saving_fails_during_remove_the_folder_is_put_back()
    {
        var store = Open();
        var mod = Add(store, "Stay");
        store.Fault = step => { if (step == "write:temp-written:library.json") throw new IOException("disk full"); };
        Assert.Throws<IOException>(() => store.RemoveMod(mod.Id));
        store.Fault = null;
        Assert.True(IsComplete(store, Assert.Single(store.Mods)));
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void Source_paths_cannot_be_made_to_point_outside_the_mod_folder()
    {
        var store = Open();
        var mod = Add(store, "Mod");
        Assert.Throws<ArgumentException>(() => store.GetSourcePath(mod with { FolderName = "../.." }, mod.Files[0]));
        Assert.Throws<ArgumentException>(() => store.GetSourcePath(mod, mod.Files[0] with { LibraryPath = "../../x" }));
        Assert.Throws<ArgumentException>(() => store.GetSourcePath(mod, mod.Files[0] with { LibraryPath = "/etc/passwd" }));
    }

    [Fact]
    public void Files_left_out_on_import_are_remembered_but_need_not_exist()
    {
        var store = Open();
        var (folder, files) = Stage(store, ("With/a_P.pak", "12345"), ("Without/a_P.pak", "678"));
        files[1] = files[1] with { Selected = false };
        File.Delete(Path.Combine(folder, "Without", "a_P.pak"));
        Directory.Delete(Path.Combine(folder, "Without"));

        var added = store.AddMod(folder, "Variant", null, NoSource, files, true);

        Assert.Equal(files, added.Files);
        Assert.Equal("12345", File.ReadAllText(store.GetSourcePath(added, added.Files[0])));
        Assert.Equal(files, Assert.Single(Open().Mods, m => m.Id == added.Id).Files);
    }
}
