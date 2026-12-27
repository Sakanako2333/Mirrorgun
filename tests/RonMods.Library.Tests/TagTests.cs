using System.Text.Json;
using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Library.Tests;

/// <summary>Tags lie in the same files as the mods. Whatever is wrong with them, the mods have to stay.</summary>
public sealed class TagTests : Sandbox
{
    private string MetaOf(ModPackage mod) => Path.Combine(ModsDir, mod.FolderName, StoreFormat.ModMetaFileName);
    private JsonNode Entry(int index = 0) => JsonNode.Parse(File.ReadAllText(Data("library.json")))!["mods"]![index]!;

    private static ModPackage Tag(ModStore store, ModPackage mod, params string[] tags)
    {
        store.UpdateMod(store.Mods.Single(m => m.Id == mod.Id) with { Tags = tags });
        return store.Mods.Single(m => m.Id == mod.Id);
    }

    private void LoseLibraryJson()
    {
        File.Delete(Data("library.json"));
        File.Delete(Data("library.json.bak"));
    }

    [Fact]
    public void Tags_survive_a_restart_an_update_a_new_name_and_new_notes()
    {
        var store = Open();
        var mod = Tag(store, Add(store, "A"), "枪械", "Night Ops 🌙");
        var plain = Add(store, "B");
        Assert.Equal(["枪械", "Night Ops 🌙"], mod.Tags);

        var (folder, files) = Stage(store, ("new_P.pak", "new-data"));
        store.ReplaceMod(mod.Id, folder, "2.0", NoSource, files);
        store.UpdateMod(store.Mods[0] with { Name = "新名字" });
        store.UpdateMod(store.Mods[0] with { Notes = "备注" });

        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(["枪械", "Night Ops 🌙"], again.Mods[0].Tags);
        Assert.Equal(("新名字", "2.0"), (again.Mods[0].Name, again.Mods[0].Version));
        Assert.True(IsComplete(again, again.Mods[0]));
        // Without tags nothing new stands in the file, and two reads of such a mod are equal.
        Assert.Null(Entry(1)["tags"]);
        Assert.Equal(plain with { Files = again.Mods[1].Files }, again.Mods[1]);

        Tag(again, mod);
        Assert.Null(Entry()["tags"]);
        Assert.Empty(Open().Mods[0].Tags);
    }

    [Fact]
    public void Tags_come_back_from_the_mod_folders()
    {
        var store = Open();
        var mod = Tag(store, Add(store, "A"), "地图");
        store.Dispose();
        LoseLibraryJson();
        var again = Open();
        Assert.Equal(mod.Id, Assert.Single(again.Mods).Id);
        Assert.Equal(["地图"], again.Mods[0].Tags);
        Assert.Equal(["地图"], Open().Mods[0].Tags);
    }

    [Fact]
    public void Tags_move_with_the_library()
    {
        var store = Open();
        var mod = Tag(store, Add(store, "A"), "地图");
        var there = Path.Combine(Root, "elsewhere", IAppPaths.LibraryFolderName);
        Directory.CreateDirectory(Path.GetDirectoryName(there)!);
        store.MoveLibrary(there, null, TestContext.Current.CancellationToken);
        Assert.Equal(["地图"], store.Mods.Single(m => m.Id == mod.Id).Tags);
        Assert.Equal(["地图"], Open().Mods.Single(m => m.Id == mod.Id).Tags);
    }

    [Fact]
    public void An_update_that_is_interrupted_keeps_the_tags()
    {
        foreach (var step in new[] { "replace:old-parked", "replace:new-in-place", "replace:library-saved" })
        {
            var store = Open();
            var mod = Tag(store, Add(store, step.Replace(':', ' ')), "留着");
            var (folder, files) = Stage(store, ("new_P.pak", "new-data"));
            CrashAt(store, step);
            Assert.Throws<SimulatedCrash>(() => store.ReplaceMod(mod.Id, folder, "2.0", NoSource, files));
            store.Dispose();
            var again = Open();
            Assert.Equal(["留着"], again.Mods.Single(m => m.Id == mod.Id).Tags);
            Assert.True(IsComplete(again, again.Mods.Single(m => m.Id == mod.Id)));
            again.Dispose();
        }
    }

    [Theory]
    [InlineData("""null""")]
    [InlineData("""7""")]
    [InlineData("""true""")]
    [InlineData("\"枪械\"")]
    [InlineData("""{"a":["b"]}""")]
    [InlineData("""[]""")]
    [InlineData("""[null, 1, {}, [], false, "", "   ", "\u0000\n", "\ud83d", "a\udc00b"]""")]
    [InlineData("""[1, "  枪  械 ", "Night", "NIGHT", null, "\ud83d", "Night\n", "ok"]""", "枪 械", "Night", "ok")]
    [InlineData("""["1234567890123456789012345678901", "123456789012345678901234567890"]""", "123456789012345678901234567890")]
    public void Tags_broken_by_hand_cost_only_themselves(string json, params string[] expected)
    {
        var store = Open();
        var mod = Add(store, "A");
        var other = Tag(store, Add(store, "B"), "y");
        store.Dispose();

        foreach (var fromFolders in new[] { false, true })
        {
            var before = Open();
            Tag(before, mod, "x");
            before.Dispose();
            foreach (var path in new[] { Data("library.json"), MetaOf(mod) })
            {
                var text = File.ReadAllText(path);
                var start = text.IndexOf("\"tags\": [", StringComparison.Ordinal);
                Assert.True(start > 0);
                File.WriteAllText(path, text[..start] + "\"tags\": " + json + text[(text.IndexOf(']', start) + 1)..]);
            }
            if (fromFolders) LoseLibraryJson();

            var again = Open();
            var read = again.Mods.Single(m => m.Id == mod.Id);
            Assert.Equal(expected, read.Tags);
            Assert.Equal(("A", "1.0", 2), (read.Name, read.Version, read.Files.Count));
            Assert.True(IsComplete(again, read));
            Assert.Equal(["y"], again.Mods.Single(m => m.Id == other.Id).Tags);
            Assert.DoesNotContain(again.LoadWarnings, w => w.Contains("损坏") || w.Contains("不合规"));
            // And it can be saved again.
            again.UpdateMod(read with { Notes = "n" });
            Assert.Equal(expected, Open().Mods.Single(m => m.Id == mod.Id).Tags);
            again.Dispose();
        }
    }

    [Fact]
    public void Too_many_tags_are_cut_and_half_characters_are_never_written()
    {
        var store = Open();
        var mod = Tag(store, Add(store, "A"), [.. Enumerable.Range(0, 30).Select(i => $"t{i}")]);
        Assert.Equal(ModTags.MaxPerMod, mod.Tags.Count);
        mod = Tag(store, mod, "ab\ud83d", "\udc00", "gut 🌙", "\"quoted\" \\ </script>");
        Assert.Equal(["gut 🌙", "\"quoted\" \\ </script>"], mod.Tags);
        foreach (var path in new[] { Data("library.json"), MetaOf(mod) })
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            Assert.DoesNotContain("\\ud83d\"", json.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(mod.Tags, Open().Mods[0].Tags);
    }

    [Fact]
    public void One_tag_is_written_the_same_way_on_every_mod()
    {
        var store = Open();
        Tag(store, Add(store, "A"), "Night");
        Tag(store, Add(store, "B"), "x", "NIGHT");
        Assert.Equal(["x", "Night"], Open().Mods[1].Tags);
    }

    [Fact]
    public void A_tag_is_no_reason_to_think_that_the_folder_holds_something_else()
    {
        var store = Open();
        var mod = Tag(store, Add(store, "A"), "eins");
        var path = MetaOf(mod);
        File.WriteAllText(path, File.ReadAllText(path).Replace("eins", "zwei"));
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(["eins"], again.Mods[0].Tags);
        again.RemoveMod(mod.Id);
        Assert.Empty(again.Mods);
    }

    [Fact]
    public void An_import_the_player_has_tagged_is_not_undone()
    {
        var store = Open();
        var mod = Add(store, "A");
        Tag(store, mod, "behalten");
        Assert.False(store.RemoveModIfUnchanged(mod));
        Assert.Single(store.Mods);
    }
}
