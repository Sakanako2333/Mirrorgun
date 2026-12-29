using RonMods.Contracts;
using RonMods.Library;

namespace RonMods.Library.Tests;

public class SettingsAndProfileTests : Sandbox
{
    [Fact]
    public void Settings_are_saved_and_the_previous_version_is_kept_beside_them()
    {
        var store = Open();
        store.SaveSettings(store.Settings with { GameRoot = Game("one"), EnableAfterImport = false });
        store.SaveSettings(store.Settings with { LastDeployedBuildId = "build-777" });
        Assert.Contains("build-777", File.ReadAllText(Data("settings.json")));
        Assert.DoesNotContain("build-777", File.ReadAllText(Data("settings.json.bak")));
        Assert.Contains("one", File.ReadAllText(Data("settings.json.bak")));
        Assert.False(File.Exists(Data("settings.json.tmp")));

        var again = Open();
        Assert.Equal(store.Settings, again.Settings);
        Assert.Equal((Game("one"), false, "build-777"), (again.Settings.GameRoot, again.Settings.EnableAfterImport, again.Settings.LastDeployedBuildId));
    }

    [Fact]
    public void Dismissed_notices_are_remembered_and_leave_no_trace_when_there_are_none()
    {
        var store = Open();
        store.SaveSettings(store.Settings with { DismissedNotices = ["AB12", "CD34"] });
        Assert.Equal(["AB12", "CD34"], Open().Settings.DismissedNotices);
        // Older versions know nothing of it; without any the file is what they write themselves.
        store.SaveSettings(store.Settings with { DismissedNotices = [] });
        Assert.DoesNotContain("dismissedNotices", File.ReadAllText(Data("settings.json")));
        Assert.Null(Open().Settings.DismissedNotices);
    }

    [Fact]
    public void A_crash_in_the_middle_of_a_save_leaves_the_old_file_in_force()
    {
        var store = Open();
        store.SaveSettings(store.Settings with { GameRoot = Game("one") });
        CrashAt(store, "write:temp-written:settings.json");
        Assert.Throws<SimulatedCrash>(() => store.SaveSettings(store.Settings with { GameRoot = Game("two") }));
        store.Dispose();

        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(Game("one"), again.Settings.GameRoot);
        again.SaveSettings(again.Settings with { GameRoot = Game("three") }); // the stray temp file is not in the way
        Assert.Equal(Game("three"), Open().Settings.GameRoot);
    }

    [Fact]
    public void The_library_folder_cannot_be_changed_while_it_holds_mods()
    {
        var store = Open();
        var mod = Add(store, "Mod");
        var elsewhere = Path.Combine(Root, "elsewhere");

        var error = Assert.Throws<InvalidOperationException>(() => store.SaveSettings(store.Settings with { LibraryRoot = elsewhere }));
        Assert.Contains("没有保存", error.Message);
        Assert.Null(store.Settings.LibraryRoot);
        Assert.Equal(Path.GetFullPath(LibraryDir), store.LibraryRoot);
        Assert.Throws<ArgumentException>(() => store.SaveSettings(store.Settings with { LibraryRoot = "relative/folder" }));

        // The supported move: by hand while the app is closed, then pick the new place.
        store.Dispose();
        Directory.Move(LibraryDir, elsewhere);
        var again = Open();
        Assert.Contains(again.LoadWarnings, w => w.Contains("找不到"));
        again.SaveSettings(again.Settings with { LibraryRoot = elsewhere });
        Assert.Equal(elsewhere, again.LibraryRoot);
        Assert.True(IsComplete(again, Assert.Single(again.Mods)));
        var third = Open();
        Assert.Empty(third.LoadWarnings);
        Assert.Equal(mod.Id, third.Mods[0].Id);
    }

    [Fact]
    public void Original_file_backups_also_pin_the_library_folder()
    {
        var store = Open();
        Directory.CreateDirectory(Path.Combine(LibraryDir, "originals"));
        store.SaveSettings(store.Settings with { LibraryRoot = Path.Combine(Root, "a") }); // empty library: free to move
        Assert.Equal(Path.Combine(Root, "a"), store.LibraryRoot);
        Directory.CreateDirectory(Path.Combine(Root, "a", "originals", "Game"));
        File.WriteAllText(Path.Combine(Root, "a", "originals", "Game", "Weapons.bank"), "stock");
        Assert.Throws<InvalidOperationException>(() => store.SaveSettings(store.Settings with { LibraryRoot = Path.Combine(Root, "b") }));
    }

    [Fact]
    public void Picking_another_game_folder_does_not_move_the_default_library_away_from_existing_mods()
    {
        Paths.FollowGame = true;
        var store = Open();
        store.SaveSettings(store.Settings with { GameRoot = Path.Combine(Root, "driveD", "Ready Or Not") });
        Assert.Equal(Path.Combine(Root, "driveD", "Mirrorgun", "Library"), store.LibraryRoot); // nothing to lose yet
        Assert.Null(store.Settings.LibraryRoot);

        var mod = Add(store, "Mod");
        store.SaveSettings(store.Settings with { GameRoot = Path.Combine(Root, "driveE", "Ready Or Not") });
        Assert.Equal(Path.Combine(Root, "driveD", "Mirrorgun", "Library"), store.LibraryRoot);
        Assert.Equal(store.LibraryRoot, store.Settings.LibraryRoot);
        Assert.True(IsComplete(store, mod));
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.True(IsComplete(again, Assert.Single(again.Mods)));
    }

    [Fact]
    public void Profiles_can_be_created_copied_switched_saved_and_deleted()
    {
        var store = Open();
        var a = Add(store, "A");
        var b = Add(store, "B");
        var first = store.ActiveProfile;

        var empty = store.CreateProfile("  干净的  ", null);
        Assert.Equal("干净的", empty.Name);
        Assert.Equal([a.Id, b.Id], empty.Order);
        Assert.Empty(empty.Enabled);

        store.SaveProfile(first with { Order = [b.Id, a.Id], Enabled = new HashSet<Guid> { b.Id } });
        var copy = store.CreateProfile("副本", first.Id);
        Assert.Equal([b.Id, a.Id], copy.Order);
        Assert.Equal([b.Id], copy.Enabled);

        store.SetActiveProfile(copy.Id);
        Assert.Equal(copy.Id, store.ActiveProfile.Id);
        store.DeleteProfile(first.Id);

        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(["干净的", "副本"], again.Profiles.Select(p => p.Name));
        Assert.Equal(copy.Id, again.ActiveProfile.Id);
        Assert.Equal([b.Id, a.Id], again.ActiveProfile.Order);
    }

    [Fact]
    public void Profile_requests_that_would_break_the_rules_are_refused_with_nothing_changed()
    {
        var store = Open();
        var a = Add(store, "A");
        var only = store.ActiveProfile;
        Assert.Throws<InvalidOperationException>(() => store.DeleteProfile(only.Id));           // the last one
        var second = store.CreateProfile("第二套", null);
        Assert.Throws<InvalidOperationException>(() => store.DeleteProfile(only.Id));           // the active one
        Assert.Throws<InvalidOperationException>(() => store.CreateProfile("第二套", null));     // same name
        Assert.Throws<InvalidOperationException>(() => store.SaveProfile(second with { Name = only.Name }));
        Assert.Throws<ArgumentException>(() => store.CreateProfile("  ", null));
        Assert.Throws<ArgumentException>(() => store.CreateProfile("x", Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => store.SetActiveProfile(Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => store.DeleteProfile(Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => store.SaveProfile(new Profile(Guid.NewGuid(), "x", [], new HashSet<Guid>())));
        Assert.Equal(2, store.Profiles.Count);
        Assert.Equal(only.Id, store.ActiveProfile.Id);

        // A profile edited against an outdated mod list is fixed up, not stored broken.
        var ghost = Guid.NewGuid();
        store.SaveProfile(second with { Order = [ghost, a.Id, a.Id], Enabled = new HashSet<Guid> { ghost, a.Id } });
        var saved = store.Profiles.Single(p => p.Id == second.Id);
        Assert.Equal([a.Id], saved.Order);
        Assert.Equal([a.Id], saved.Enabled);
        Assert.Equal(2, Open().Profiles.Count);
    }

    [Fact]
    public void Settings_cannot_point_at_a_profile_that_does_not_exist()
    {
        var store = Open();
        var active = store.ActiveProfile.Id;
        store.SaveSettings(store.Settings with { ActiveProfileId = Guid.NewGuid() });
        Assert.Equal(active, store.ActiveProfile.Id);
        store.SaveSettings(store.Settings with { ActiveProfileId = null });
        Assert.Equal(active, store.Settings.ActiveProfileId);
    }

    [Fact]
    public void A_change_made_by_a_second_window_is_not_overwritten()
    {
        var first = Open();
        var mod = Add(first, "Shared");
        var second = Open();

        second.CreateProfile("第二个窗口建的", null);
        var otherMod = Add(second, "FromSecond");
        second.SaveSettings(second.Settings with { GameRoot = Game("second") });

        Assert.Contains("另一个管理器窗口", Assert.Throws<IOException>(() => first.CreateProfile("第一个窗口建的", null)).Message);
        Assert.Throws<IOException>(() => first.SaveProfile(first.ActiveProfile with { Enabled = new HashSet<Guid>() }));
        Assert.Throws<IOException>(() => first.RemoveMod(mod.Id));
        Assert.Throws<IOException>(() => first.UpdateMod(mod with { Notes = "x" }));
        Assert.Throws<IOException>(() => first.SaveSettings(first.Settings with { GameRoot = Game("first") }));
        var (staging, files) = Stage(first, ("a.pak", "1"));
        Assert.Throws<IOException>(() => first.AddMod(staging, "FromFirst", null, NoSource, files, true));
        Assert.True(File.Exists(Path.Combine(staging, "a.pak")));

        var truth = Open();
        Assert.Empty(truth.LoadWarnings);
        Assert.Equal([mod.Id, otherMod.Id], truth.Mods.Select(m => m.Id));
        Assert.Contains(truth.Profiles, p => p.Name == "第二个窗口建的");
        Assert.DoesNotContain(truth.Profiles, p => p.Name == "第一个窗口建的");
        Assert.Equal(Game("second"), truth.Settings.GameRoot);
        Assert.True(IsComplete(truth, truth.Mods[0]));

        // After reading again the first window sees the other one's work and can continue.
        first.Load();
        Assert.Equal(2, first.Mods.Count);
        first.CreateProfile("第一个窗口建的", null);
        Assert.Equal(3, Open().Profiles.Count);
    }

    [Fact]
    public void Nothing_works_before_load()
    {
        var store = Open(load: false);
        Assert.Throws<InvalidOperationException>(() => store.ActiveProfile);
        Assert.Throws<InvalidOperationException>(() => store.LibraryRoot);
        Assert.Throws<InvalidOperationException>(() => store.CreateStagingFolder());
        Assert.Throws<InvalidOperationException>(() => store.RemoveMod(Guid.NewGuid()));
        Assert.False(Directory.Exists(Paths.DataRoot));
    }

    [Fact]
    public void The_size_of_the_window_is_kept_and_nonsense_is_not_used()
    {
        var size = new WindowSize(1400, 900, true);
        using (var store = Open()) store.SaveSettings(store.Settings with { Window = size });
        using (var store = Open()) Assert.Equal(size, store.Settings.Window);
        Assert.Equal(size, ModStore.ReadWindow(Paths.DataRoot));
        foreach (var bad in new[] { "7", "\"big\"", "{}", "{\"width\":-5,\"height\":900}", "{\"width\":\"wide\",\"height\":900}", "{\"width\":1e9,\"height\":900}" })
        {
            File.WriteAllText(Data("settings.json"), $"{{\"format\":1,\"theme\":\"dark\",\"mainWindow\":{bad}}}");
            Assert.Null(ModStore.ReadWindow(Paths.DataRoot));
            using var store = Open();
            // It costs nothing else.
            Assert.Equal((null, "dark"), (store.Settings.Window, store.Settings.Theme));
        }
    }
}
