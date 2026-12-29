using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Library.Tests;

public sealed class Ue4ssTests : Sandbox
{
    private const string Win64 = GameFolders.Binaries;
    private const string NewMods = Win64 + "/ue4ss/Mods";

    private string LoaderDir => Path.Combine(LibraryDir, "ue4ss");
    private string LoaderMeta => Path.Combine(LoaderDir, StoreFormat.ModMetaFileName);
    private string MetaOf(ModPackage mod) => Path.Combine(ModsDir, mod.FolderName, StoreFormat.ModMetaFileName);

    private static InstallTarget InGame(string path) => InstallTarget.Create(TargetRoot.Game, path);
    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static (string Folder, List<ModFile> Files) StageAs(ModStore store, params (string Path, FileKind Kind, string? Target, string Content)[] entries)
    {
        var (folder, files) = Stage(store, [.. entries.Select(e => (e.Path, e.Content))]);
        return (folder, [.. entries.Select(e => new ModFile(e.Path, e.Kind, e.Target is null ? null : InGame(e.Target), e.Content.Length, true))]);
    }

    private static ModPackage AddMixed(ModStore store)
    {
        var (folder, files) = StageAs(store,
            ("a.pak", FileKind.Pak, GameFolders.ManagedPaks + "/a.pak", "pak"),
            ("LogicMods/Menu.pak", FileKind.LogicModPak, GameFolders.LogicMods + "/Menu.pak", "menu"),
            ("ue4ss/Mods/Foo/Scripts/main.lua", FileKind.Ue4ssMod, NewMods + "/Foo/Scripts/main.lua", "print(1)"),
            ("ue4ss/Mods/Foo/Scripts/config.lua", FileKind.Ue4ssMod, NewMods + "/Foo/Scripts/config.lua", "x = 1"),
            ("ue4ss/Mods/Foo/enabled.txt", FileKind.Ue4ssMod, NewMods + "/Foo/enabled.txt", ""),
            ("ue4ss/Mods/shared/mylib/lib.lua", FileKind.Ue4ssMod, NewMods + "/shared/mylib/lib.lua", "lib"));
        files[4] = files[4] with { Generated = true };
        files.Add(new ModFile("ue4ss/Mods/Bar/Scripts/main.lua", FileKind.Ue4ssMod, InGame(NewMods + "/Bar/Scripts/main.lua"), 5, false));
        files.Add(new ModFile("ue4ss/UE4SS.dll", FileKind.Ue4ssCore, null, 20_713_984, false));
        return store.AddMod(folder, "Mixed", "1.0", NoSource, files, true);
    }

    private static ModPackage SetLoader(ModStore store, string version, string content)
    {
        var (folder, files) = StageLoader(store, content);
        return store.SetLoader(folder, version, NoSource, files);
    }

    private static (string Folder, List<ModFile> Files) StageLoader(ModStore store, string content) => StageAs(store,
        ("dwmapi.dll", FileKind.Ue4ssCore, Win64 + "/dwmapi.dll", "proxy-" + content),
        ("ue4ss/UE4SS.dll", FileKind.Ue4ssCore, Win64 + "/ue4ss/UE4SS.dll", content),
        ("ue4ss/UE4SS-settings.ini", FileKind.Ue4ssCore, Win64 + "/ue4ss/UE4SS-settings.ini", "[General]"),
        ("ue4ss/Mods/mods.txt", FileKind.Ue4ssCore, NewMods + "/mods.txt", "Keybinds : 1"));

    private void Rewrite(string path, Action<JsonNode> change)
    {
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        change(json);
        File.WriteAllText(path, json.ToJsonString());
    }

    private void LoseLibraryJson()
    {
        File.Delete(Data("library.json"));
        File.Delete(Data("library.json.bak"));
    }

    // ---------------------------------------------------------------- the file of every mod

    [Fact]
    public void Every_mod_folder_describes_all_parts_of_its_mod()
    {
        var store = Open();
        var mod = AddMixed(store);
        var plain = Add(store, "Plain");

        var json = JsonNode.Parse(File.ReadAllText(MetaOf(mod)))!;
        Assert.Equal(1, json["format"]!.GetValue<int>());
        Assert.Null(json["role"]);
        var entry = json["mod"]!;
        Assert.Equal("""["pak","logicMod","script","shared"]""", entry["parts"]!.ToJsonString());
        Assert.Equal("""{"folders":["Foo"],"madeForLayout":"new","version":"4.0.0","hasNativeDll":false,"needsBpModLoader":true,"playerFiles":["Foo/Scripts/config.lua"],"playerFilesKeptIn":["deploy/player-files/Foo"]}""",
            entry["ue4ss"]!.ToJsonString());
        var files = entry["files"]!.AsArray();
        Assert.Equal(["pak", "logicMod", "script", "script", "script", "shared", "script", "loader"], files.Select(f => f!["part"]!.GetValue<string>()));
        Assert.Equal([3], Enumerable.Range(0, files.Count).Where(i => files[i]!["editable"]?.GetValue<bool>() == true));
        Assert.Equal([4], Enumerable.Range(0, files.Count).Where(i => files[i]!["generated"]?.GetValue<bool>() == true));
        Assert.Equal([null, null, Sha("print(1)"), Sha("x = 1"), Sha(""), Sha("lib"), null, null], files.Select(f => f!["sha256"]?.GetValue<string>()));

        var plainEntry = JsonNode.Parse(File.ReadAllText(MetaOf(plain)))!["mod"]!;
        Assert.Null(plainEntry["ue4ss"]);
        Assert.Equal("""["pak"]""", plainEntry["parts"]!.ToJsonString());
    }

    [Fact]
    public void Generated_and_hashes_come_back_from_the_library_and_from_the_folder()
    {
        var store = Open();
        var mod = AddMixed(store);
        Assert.Equal(Sha("print(1)"), mod.Files[2].Sha256);
        Assert.True(mod.Files[4].Generated);
        store.Dispose();
        Assert.Equal(mod.Files, Assert.Single(Open().Mods).Files);
        LoseLibraryJson();
        Assert.Equal(mod.Files, Assert.Single(Open().Mods).Files);
    }

    [Fact]
    public void The_store_works_out_the_hashes_itself_also_when_a_mod_is_replaced()
    {
        var store = Open();
        var mod = AddMixed(store);
        var (folder, files) = StageAs(store, ("a.pak", FileKind.Pak, GameFolders.ManagedPaks + "/a.pak", "pak"), ("Foo/Scripts/main.lua", FileKind.Ue4ssMod, NewMods + "/Foo/Scripts/main.lua", "print(2)"));
        var claimed = files.Select(f => f with { Sha256 = new string('0', 64) }).ToList();
        Assert.Equal([null, Sha("print(2)")], store.ReplaceMod(mod.Id, folder, "2.0", NoSource, claimed).Files.Select(f => f.Sha256));
    }

    [Fact]
    public void Files_from_before_the_new_fields_are_read_as_they_were()
    {
        var store = Open();
        var mod = AddMixed(store);
        store.Dispose();
        Rewrite(Data("library.json"), json =>
        {
            var entry = json["mods"]![0]!.AsObject();
            entry.Remove("parts");
            entry.Remove("ue4ss");
            foreach (var file in entry["files"]!.AsArray())
                foreach (var name in new[] { "part", "editable", "generated", "sha256" }) file!.AsObject().Remove(name);
        });
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(mod.Files.Select(f => f with { Generated = false, Sha256 = null }), Assert.Single(again.Mods).Files);
    }

    [Fact]
    public void What_somebody_typed_into_the_derived_fields_has_no_effect()
    {
        var store = Open();
        var mod = AddMixed(store);
        store.Dispose();
        Rewrite(Data("library.json"), json =>
        {
            var entry = json["mods"]![0]!;
            entry["parts"] = "pak";
            entry["ue4ss"] = new JsonObject { ["folders"] = new JsonArray("..", "BPModLoaderMod"), ["playerFilesKeptIn"] = new JsonArray("C:/Windows") };
            var files = entry["files"]!.AsArray();
            files[2]!["part"] = 7;
            files[2]!["editable"] = true;
            files[2]!["generated"] = "yes";
            files[2]!["sha256"] = "../../evil";
            files[3]!["sha256"] = 5;
            files[5]!["sha256"] = Sha("lib").ToUpperInvariant();
            files[0]!["sha256"] = new string('a', 64);
        });
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        var read = Assert.Single(again.Mods);
        Assert.Equal(["Foo"], read.Ue4ss!.Folders);
        Assert.False(read.Files[2].Editable);
        Assert.Equal(mod.Files.Select((f, i) => i is 2 or 3 ? f with { Sha256 = null } : f), read.Files);

        again.UpdateMod(read with { Notes = "x" });
        var entry = JsonNode.Parse(File.ReadAllText(MetaOf(read)))!["mod"]!;
        Assert.Equal("""["Foo"]""", entry["ue4ss"]!["folders"]!.ToJsonString());
        Assert.Equal("""["deploy/player-files/Foo"]""", entry["ue4ss"]!["playerFilesKeptIn"]!.ToJsonString());
        Assert.Equal("script", entry["files"]![2]!["part"]!.GetValue<string>());
        Assert.Null(entry["files"]![2]!["editable"]);
    }

    [Fact]
    public void Fields_of_a_newer_version_survive_saving()
    {
        var store = Open();
        var mod = AddMixed(store);
        var other = Add(store, "Other");
        store.Dispose();
        Rewrite(Data("library.json"), json =>
        {
            json["mods"]![0]!["rating"] = new JsonObject { ["stars"] = 5 };
            json["mods"]![0]!["files"]![2]!["origin"] = "future";
        });
        var again = Open();
        again.UpdateMod(again.Mods[0] with { Notes = "x" });
        again.RemoveMod(other.Id);
        foreach (var entry in new[] { JsonNode.Parse(File.ReadAllText(Data("library.json")))!["mods"]![0]!, JsonNode.Parse(File.ReadAllText(MetaOf(mod)))!["mod"]! })
        {
            Assert.Equal(5, entry["rating"]!["stars"]!.GetValue<int>());
            Assert.Equal("future", entry["files"]![2]!["origin"]!.GetValue<string>());
        }

        // New files: what was known about the old ones no longer applies.
        var (folder, files) = StageAs(again, ("ue4ss/Mods/Foo/Scripts/main.lua", FileKind.Ue4ssMod, NewMods + "/Foo/Scripts/main.lua", "new"));
        again.ReplaceMod(mod.Id, folder, null, NoSource, files);
        var replaced = JsonNode.Parse(File.ReadAllText(MetaOf(mod)))!["mod"]!;
        Assert.NotNull(replaced["rating"]);
        Assert.Null(replaced["files"]![0]!["origin"]);
    }

    [Fact]
    public void A_deleted_description_is_written_again()
    {
        var store = Open();
        var mod = AddMixed(store);
        store.Dispose();
        var before = File.ReadAllText(MetaOf(mod));
        File.Delete(MetaOf(mod));
        Assert.Empty(Open().LoadWarnings);
        Assert.Equal(before, File.ReadAllText(MetaOf(mod)));
    }

    [Fact]
    public void A_mod_never_installs_UE4SS_itself()
    {
        var store = Open();
        var (folder, files) = StageLoader(store, "dll");
        Assert.Throws<ArgumentException>(() => store.AddMod(folder, "Fake", null, NoSource, files, true));
        var mod = AddMixed(store);
        Assert.Throws<ArgumentException>(() => store.UpdateMod(mod with { Files = [.. mod.Files, files[0]] }));
        store.Dispose();

        // Typed into the file by hand.
        Rewrite(Data("library.json"), json =>
        {
            var core = json["mods"]![0]!["files"]![7]!;
            (core["targetRoot"], core["target"], core["selected"]) = ("Game", Win64 + "/dwmapi.dll", true);
        });
        Assert.Equal(mod.Files, Assert.Single(Open().Mods).Files);
    }

    // ---------------------------------------------------------------- our copy of UE4SS

    [Fact]
    public void UE4SS_is_kept_beside_the_mods_and_not_among_them()
    {
        var store = Open();
        Assert.Null(store.Loader);
        var mod = Add(store, "UE4SS"); // the same folder name as the copy
        var loader = SetLoader(store, "4.0.0", "dll-4");

        Assert.Equal((IModStore.LoaderId, "4.0.0"), (loader.Id, loader.Version));
        Assert.Same(loader, store.Loader);
        Assert.True(IsComplete(store, loader));
        Assert.True(IsComplete(store, mod));
        Assert.StartsWith(LoaderDir + Path.DirectorySeparatorChar, store.GetSourcePath(loader, loader.Files[1]));
        Assert.Equal(Sha("dll-4"), loader.Files[1].Sha256);
        Assert.Equal([mod.Id], store.Mods.Select(m => m.Id));
        Assert.Equal([mod.Id], store.ActiveProfile.Order);
        var json = JsonNode.Parse(File.ReadAllText(LoaderMeta))!;
        Assert.Equal("ue4ss", json["role"]!.GetValue<string>());
        Assert.Null(json["mod"]!["ue4ss"]);

        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(loader.Files, again.Loader!.Files);
        Assert.Equal([mod.Id], again.Mods.Select(m => m.Id));

        again.RemoveLoader();
        again.RemoveLoader();
        Assert.Null(again.Loader);
        Assert.False(Directory.Exists(LoaderDir));
        Assert.True(IsComplete(again, mod));
        Assert.Null(Open().Loader);
    }

    [Fact]
    public void Only_files_of_UE4SS_in_their_places_are_taken()
    {
        var store = Open();
        SetLoader(store, "4.0.0", "old");
        var (folder, files) = StageLoader(store, "new");
        void Refused(ModFile bad) => Assert.Throws<ArgumentException>(() => store.SetLoader(folder, null, NoSource, [bad, .. files.Skip(1)]));
        Refused(files[0] with { Target = null });
        Refused(files[0] with { Selected = false });
        Refused(files[0] with { Kind = FileKind.Ue4ssMod });
        Refused(files[0] with { Target = InGame(Win64 + "/version.dll") });
        Refused(files[0] with { Target = InGame(NewMods + "/Foo/Scripts/main.lua") });
        Refused(files[0] with { Target = files[1].Target });
        Assert.Throws<ArgumentException>(() => store.SetLoader(folder, null, NoSource, []));
        Assert.Equal("old", File.ReadAllText(Path.Combine(LoaderDir, "ue4ss", "UE4SS.dll")));
        store.SetLoader(folder, null, NoSource, files);
        Assert.Equal("new", File.ReadAllText(Path.Combine(LoaderDir, "ue4ss", "UE4SS.dll")));
    }

    [Theory]
    [InlineData("loader:old-parked", false)]
    [InlineData("loader:new-in-place", true)]
    [InlineData("write:temp-written:library.json", true)]
    [InlineData("loader:library-saved", true)]
    public void A_crash_while_changing_UE4SS_leaves_the_old_or_the_new_copy_complete(string step, bool expectNew)
    {
        var store = Open();
        var mod = Add(store, "Mod");
        SetLoader(store, "3.0.1", "old-dll");
        var (folder, files) = StageLoader(store, "a-newer-dll");
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(() => store.SetLoader(folder, "4.0.0", NoSource, files));
        store.Dispose();

        var again = Open();
        var loader = again.Loader!;
        Assert.Equal(expectNew ? "4.0.0" : "3.0.1", loader.Version);
        Assert.True(IsComplete(again, loader));
        Assert.Equal(expectNew ? "a-newer-dll" : "old-dll", File.ReadAllText(again.GetSourcePath(loader, loader.Files[1])));
        Assert.Equal(loader.Files.Count + 1, Directory.GetFiles(LoaderDir, "*", SearchOption.AllDirectories).Length);
        Assert.False(Directory.Exists(LoaderDir + "-replaced"));
        Assert.False(Directory.Exists(folder));
        Assert.Equal([mod.Id], again.Mods.Select(m => m.Id));
        Assert.Equal(step != "loader:library-saved", again.LoadWarnings.Any(w => w.Contains("中断")));
        var third = Open();
        Assert.Empty(third.LoadWarnings);
        Assert.Equal(loader.Files, third.Loader!.Files);
    }

    [Theory]
    [InlineData("loader:old-parked", false)]
    [InlineData("loader:new-in-place", true)]
    [InlineData("write:temp-written:library.json", true)]
    [InlineData("loader:library-saved", true)]
    public void A_crash_while_adding_UE4SS_for_the_first_time_leaves_all_or_nothing(string step, bool expectNew)
    {
        var store = Open();
        var (folder, files) = StageLoader(store, "dll");
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(() => store.SetLoader(folder, "4.0.0", NoSource, files));
        store.Dispose();
        var again = Open();
        Assert.Equal(expectNew, again.Loader is not null);
        if (expectNew) Assert.True(IsComplete(again, again.Loader!));
        Assert.Empty(Open().LoadWarnings);
    }

    [Theory]
    [InlineData("write:temp-written:library.json")]
    [InlineData("io:swap:library.json")]
    public void When_saving_fails_the_old_copy_is_back_and_the_new_one_can_be_tried_again(string failing)
    {
        var store = Open();
        var old = SetLoader(store, "3.0.1", "old");
        var (folder, files) = StageLoader(store, "new");
        store.Fault = step => { if (step == failing) throw new IOException("disk full"); };
        Assert.Throws<IOException>(() => store.SetLoader(folder, "4.0.0", NoSource, files));
        Assert.Throws<IOException>(store.RemoveLoader);
        store.Fault = null;
        Assert.Same(old, store.Loader);
        Assert.Equal("old", File.ReadAllText(store.GetSourcePath(old, old.Files[1])));
        Assert.Equal("4.0.0", store.SetLoader(folder, "4.0.0", NoSource, files).Version);
        Assert.Empty(Open().LoadWarnings);
    }

    [Theory]
    [InlineData("loader-remove:trashed")]
    [InlineData("loader-remove:library-saved")]
    public void A_crash_while_removing_UE4SS_brings_nothing_back(string step)
    {
        var store = Open();
        SetLoader(store, "4.0.0", "dll");
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(store.RemoveLoader);
        store.Dispose();
        var again = Open();
        Assert.False(Directory.Exists(LoaderDir));
        // Like a mod: still recorded means it says that its files are gone, and it can be removed again.
        Assert.Equal(step == "loader-remove:trashed", again.Loader is not null);
        again.RemoveLoader();
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void UE4SS_is_found_again_when_library_json_is_lost_damaged_or_was_saved_by_an_older_program()
    {
        var store = Open();
        var mod = Add(store, "Mod");
        var loader = SetLoader(store, "4.0.0", "dll");
        store.Dispose();

        void Check(Action damage)
        {
            damage();
            var again = Open();
            Assert.Equal(loader.Files, again.Loader!.Files);
            Assert.Equal("4.0.0", again.Loader.Version);
            Assert.Equal([mod.Id], again.Mods.Select(m => m.Id));
            Assert.Contains(again.LoadWarnings, w => w.Contains("找回库里的 UE4SS"));
            again.Dispose();
            Assert.Empty(Open().LoadWarnings);
        }
        Check(LoseLibraryJson);
        Check(() => { File.WriteAllText(Data("library.json"), "{"); File.WriteAllText(Data("library.json.bak"), "{"); });
        Check(() => Rewrite(Data("library.json"), json => json.AsObject().Remove("loader")));
        Check(() => Rewrite(Data("library.json"), json => json["loader"]!["id"] = Guid.NewGuid()));
    }

    [Fact]
    public void Entries_of_UE4SS_that_were_changed_by_hand_cannot_reach_other_places()
    {
        var store = Open();
        SetLoader(store, "4.0.0", "dll");
        store.Dispose();
        Rewrite(Data("library.json"), json =>
        {
            var loader = json["loader"]!;
            loader["folder"] = "elsewhere";
            loader["files"]![0]!["target"] = Win64 + "/version.dll";
            loader["files"]![1]!["target"] = "../../x.dll";
            loader["files"]![3]!["kind"] = "Pak";
        });
        var again = Open();
        Assert.Contains(again.LoadWarnings, w => w.Contains("3 个 UE4SS 文件"));
        Assert.Equal(["ue4ss/UE4SS-settings.ini"], again.Loader!.Files.Select(f => f.LibraryPath));
        Assert.True(IsComplete(again, again.Loader));
    }

    [Fact]
    public void A_copy_of_the_UE4SS_folder_among_the_mods_does_not_become_a_mod()
    {
        var store = Open();
        SetLoader(store, "4.0.0", "dll");
        store.Dispose();
        Directory.CreateDirectory(Path.Combine(ModsDir, "copy"));
        File.Copy(LoaderMeta, Path.Combine(ModsDir, "copy", StoreFormat.ModMetaFileName));
        var again = Open();
        Assert.Empty(again.Mods);
        Assert.Contains(again.LoadWarnings, w => w.Contains("copy") && w.Contains("没有动"));
    }

    [Fact]
    public void UE4SS_stays_known_while_the_library_is_away_and_nothing_is_written()
    {
        var store = Open();
        SetLoader(store, "4.0.0", "dll"); // no mod: the copy alone has to keep the library from being replaced by an empty one
        store.Dispose();
        Directory.Move(LibraryDir, LibraryDir + "-away");

        var away = Open();
        Assert.Equal("4.0.0", away.Loader!.Version);
        Assert.Contains(away.LoadWarnings, w => w.Contains("找不到 Mod 库文件夹"));
        Assert.Throws<InvalidOperationException>(away.RemoveLoader);
        Assert.Throws<InvalidOperationException>(() => away.SetLoader("x", null, NoSource, []));
        Assert.Throws<InvalidOperationException>(() => away.EmptyFile);
        Assert.False(Directory.Exists(LibraryDir));
        away.Dispose();

        Directory.Move(LibraryDir + "-away", LibraryDir);
        var back = Open();
        Assert.Empty(back.LoadWarnings);
        Assert.True(IsComplete(back, back.Loader!));
    }

    [Fact]
    public void A_library_with_UE4SS_is_not_empty_and_moves_like_one_with_mods()
    {
        var store = Open();
        SetLoader(store, "4.0.0", "dll");
        var elsewhere = Path.Combine(Root, "elsewhere");
        var error = Assert.Throws<InvalidOperationException>(() => store.SaveSettings(store.Settings with { LibraryRoot = elsewhere }));
        Assert.Contains("UE4SS", error.Message);
        store.Dispose();

        Directory.Move(LibraryDir, elsewhere);
        var moved = Open();
        moved.SaveSettings(moved.Settings with { LibraryRoot = elsewhere });
        Assert.True(IsComplete(moved, moved.Loader!));
        Assert.StartsWith(elsewhere, moved.GetSourcePath(moved.Loader!, moved.Loader!.Files[0]));
    }

    [Fact]
    public void A_UE4SS_folder_that_is_a_link_is_neither_used_nor_deleted_through()
    {
        var store = Open();
        SetLoader(store, "4.0.0", "dll");
        var outside = Path.Combine(Root, "outside");
        Directory.Move(LoaderDir, outside);
        Directory.CreateSymbolicLink(LoaderDir, outside);
        var (folder, files) = StageLoader(store, "new");
        Assert.Throws<InvalidOperationException>(() => store.SetLoader(folder, null, NoSource, files));
        Assert.Throws<InvalidOperationException>(store.RemoveLoader);
        store.Dispose();
        var again = Open();
        Assert.Null(again.Loader);
        Assert.Contains(again.LoadWarnings, w => w.Contains("链接"));
        Assert.Equal(5, Directory.GetFiles(outside, "*", SearchOption.AllDirectories).Length);
    }

    // ---------------------------------------------------------------- the empty file

    [Fact]
    public void The_empty_file_is_made_again_when_it_is_gone_or_has_content()
    {
        var store = Open();
        var path = store.EmptyFile;
        Assert.Equal(Path.Combine(LibraryDir, "ue4ss-empty", "enabled.txt"), path);
        Assert.Equal(0, new FileInfo(path).Length);
        File.WriteAllText(path, "x");
        Assert.Equal(0, new FileInfo(store.EmptyFile).Length);
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        Assert.Equal(0, new FileInfo(store.EmptyFile).Length);

        var precious = Path.Combine(Root, "precious.txt");
        File.WriteAllText(precious, "keep");
        File.Delete(path);
        File.CreateSymbolicLink(path, precious);
        Assert.Null(new FileInfo(store.EmptyFile).LinkTarget);
        Assert.Equal("keep", File.ReadAllText(precious));
        Assert.Empty(Open().LoadWarnings);
    }
}
