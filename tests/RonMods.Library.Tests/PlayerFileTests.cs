using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Library.Tests;

/// <summary>What the player puts into the folder of a mod is told apart from what came with its archive and from what we wrote.</summary>
public class PlayerFileTests : Sandbox
{
    private string InMod(ModPackage mod, string path) => Path.Combine([ModsDir, mod.FolderName, .. path.Split('/')]);

    private void Put(ModPackage mod, string path, string content = "MINE")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(InMod(mod, path))!);
        File.WriteAllText(InMod(mod, path), content);
    }

    /// <summary>One file in use, one that was left out, one we made, and one that is worth no entry.</summary>
    private static (string Folder, List<ModFile> Files) StageAll(ModStore store)
    {
        var (folder, files) = Stage(store, ("a.pak", "12345"), ("docs/readme.txt", "hi"), ("Foo/enabled.txt", ""), ("__MACOSX/._a.pak", "mac"));
        return (folder, [files[0], files[1] with { Selected = false }, files[2] with { Generated = true }]);
    }

    [Fact]
    public void Only_what_the_player_put_there_is_named()
    {
        var store = Open();
        var (folder, files) = StageAll(store);
        var mod = store.AddMod(folder, "Mod", "1.0", NoSource, files, true);
        Assert.Empty(store.AddedFiles(mod.Id));

        // Changed files came with the archive all the same.
        Put(mod, "a.pak", "changed and longer");
        Put(mod, "docs/README.txt", "changed");
        File.WriteAllText(InMod(mod, "ronmods-mod.json.tmp"), "left by a crash");
        Assert.Empty(store.AddedFiles(mod.Id));

        Put(mod, "my colours.ini");
        Put(mod, "docs/deep/notes.txt");
        string[] mine = ["docs/deep/notes.txt", "my colours.ini"];
        Assert.Equal(mine, store.AddedFiles(mod.Id));

        // Still so after a change of the record, after a restart, and with the record rebuilt from the folder.
        store.UpdateMod(mod with { Notes = "x" });
        Assert.Equal(mine, store.AddedFiles(mod.Id));
        store.Dispose();
        var again = Open();
        Assert.Equal(mine, again.AddedFiles(mod.Id));
        again.Dispose();
        foreach (var file in new[] { "library.json", "library.json.bak" }) File.Delete(Data(file));
        Assert.Equal(mine, Open().AddedFiles(mod.Id));
    }

    [Fact]
    public void An_update_starts_over()
    {
        var store = Open();
        var (folder, files) = StageAll(store);
        var mod = store.AddMod(folder, "Mod", "1.0", NoSource, files, true);
        (folder, files) = Stage(store, ("b.pak", "1"), ("Thumbs.db", "windows"));
        store.ReplaceMod(mod.Id, folder, "2.0", NoSource, [files[0]]);
        Assert.Empty(store.AddedFiles(mod.Id));
        // It came with the old version, not with this one.
        Put(mod, "__MACOSX/._a.pak");
        Assert.Equal(["__MACOSX/._a.pak"], store.AddedFiles(mod.Id));
    }

    /// <summary>1.2.0 only unpacked what it installed. Its record names everything that was in the archive, and has no list of the rest.</summary>
    [Fact]
    public void Nothing_that_an_older_version_stored_is_taken_for_the_players()
    {
        var store = Open();
        var (folder, files) = Stage(store, ("a.pak", "12345"), ("Foo/enabled.txt", ""));
        var mod = store.AddMod(folder, "Mod", "1.0", NoSource, [.. files, new ModFile("readme.txt", FileKind.Document, null, 9, false)], true);
        store.Dispose();
        foreach (var path in new[] { Data("library.json"), InMod(mod, "ronmods-mod.json") }) Assert.DoesNotContain("otherFiles", File.ReadAllText(path));
        store = Open();
        Assert.Empty(store.AddedFiles(mod.Id));
        // It was in the archive, so it is none of the player's own.
        Put(mod, "readme.txt");
        Assert.Empty(store.AddedFiles(mod.Id));
        Put(mod, "mine.txt");
        Assert.Equal(["mine.txt"], store.AddedFiles(mod.Id));
    }

    [Fact]
    public void A_damaged_list_or_a_kind_from_a_newer_version_is_no_reason_to_fail()
    {
        var store = Open();
        var (folder, files) = StageAll(store);
        var mod = store.AddMod(folder, "Mod", "1.0", NoSource, files, true);
        store.Dispose();
        var json = JsonNode.Parse(File.ReadAllText(Data("library.json")))!;
        var entry = json["mods"]![0]!.AsObject();
        Assert.Equal("__MACOSX/._a.pak", (string?)entry["otherFiles"]![0]);
        entry["otherFiles"] = JsonNode.Parse("""[7, null, "__MACOSX/._a.pak"]""");
        entry["files"]!.AsArray().Single(f => (string?)f!["path"] == "docs/readme.txt")!["kind"] = "SomethingNew";
        File.WriteAllText(Data("library.json"), json.ToJsonString());
        store = Open();
        Assert.Empty(store.AddedFiles(mod.Id));
    }

    [Fact]
    public void A_mod_that_is_not_there_has_none()
    {
        var store = Open();
        var mod = Add(store, "Mod");
        Assert.Empty(store.AddedFiles(Guid.NewGuid()));
        Directory.Delete(InMod(mod, ""), recursive: true);
        Assert.Empty(store.AddedFiles(mod.Id));
    }

    /// <summary>The removal takes only the link away, not what it leads to.</summary>
    [Fact]
    public void A_link_is_named_and_not_followed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making links needs rights that a player does not have.");
        var store = Open();
        var mod = Add(store, "Mod");
        var outside = Directory.CreateDirectory(Path.Combine(Root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "big.txt"), "x");
        Directory.CreateSymbolicLink(InMod(mod, "shortcut"), outside);
        Assert.Equal(["shortcut"], store.AddedFiles(mod.Id));
        store.RemoveMod(mod.Id);
        Assert.True(File.Exists(Path.Combine(outside, "big.txt")));
    }

    /// <summary>An import that is undone must not take along what the player put there meanwhile.</summary>
    [Fact]
    public void Undoing_an_import_leaves_a_mod_with_files_of_the_player()
    {
        var store = Open();
        var mod = Add(store, "Mod");
        Put(mod, "mine.txt");
        Assert.False(store.RemoveModIfUnchanged(mod));
        Assert.Equal("MINE", File.ReadAllText(InMod(mod, "mine.txt")));
        File.Delete(InMod(mod, "mine.txt"));
        Assert.True(store.RemoveModIfUnchanged(mod));
    }
}
