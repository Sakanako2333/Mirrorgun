using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Library.Tests;

/// <summary>Names of versions, and what an update left to do with their settings. Settings of the player are deleted because of these records.</summary>
public sealed class VersionTests : Sandbox
{
    private static readonly SettingsReset Reset = new("c1", ["Foo", "Bar"]);

    private static InstallTarget Script(string path) => InstallTarget.Create(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{path}");

    private static (string Folder, List<ModFile> Files, IReadOnlyList<ModChoice> Questions) Two(ModStore store, string a = "A", string b = "B")
    {
        var (folder, files) = Stage(store, ("A/Foo/main.lua", "aaa"), ("B/Foo/main.lua", "bbbb"), ("B/x_P.pak", "pak"));
        files = [.. files.Select((f, i) => f with { Kind = i < 2 ? FileKind.Ue4ssMod : f.Kind, Target = i < 2 ? Script("Foo/main.lua") : f.Target, Selected = i == 0, Kept = i > 0 })];
        ModChoice choice = new("i1.g1", "版本", SelectionMode.ExactlyOne, [new("i1.o1", "A", ["A/Foo/main.lua"], true) { Version = a }, new("i1.o2", "B", ["B/Foo/main.lua", "B/x_P.pak"], false) { Version = b }]);
        return (folder, [.. files], [choice]);
    }

    private static string?[] Names(ModPackage mod) => [.. mod.Choices.SelectMany(c => c.Options).Select(o => o.Version)];

    private void Rewrite(Action<JsonObject> change)
    {
        var json = JsonNode.Parse(File.ReadAllText(Data("library.json")))!;
        change(json["mods"]![0]!.AsObject());
        File.WriteAllText(Data("library.json"), json.ToJsonString());
    }

    [Fact]
    public void Names_and_what_is_to_be_done_survive_a_restart_and_lost_records()
    {
        var store = Open();
        var (folder, files, questions) = Two(store, "first", "second");
        var mod = store.AddMod(folder, "Two", "1.0", NoSource, files, true, questions);
        Assert.Null(mod.SettingsReset);
        (folder, files, questions) = Two(store, "first", "third");
        store.ReplaceMod(mod.Id, folder, "2.0", NoSource, files, questions, Reset);
        // Renaming, notes and tags leave both alone.
        store.UpdateMod(store.Mods[0] with { Notes = "备注" });
        store.Dispose();
        foreach (var lose in new[] { false, true })
        {
            if (lose) foreach (var name in new[] { "library.json", "library.json.bak" }) File.Delete(Data(name));
            var read = Assert.Single(Open().Mods);
            Assert.Equal(["first", "third"], Names(read));
            Assert.Equal("c1", read.SettingsReset?.Id);
            Assert.Equal(["Foo", "Bar"], read.SettingsReset!.Folders);
        }
        var again = Open();
        again.UpdateMod(again.Mods[0] with { SettingsReset = null });
        Assert.Null(Open().Mods[0].SettingsReset);
        Assert.False(JsonNode.Parse(File.ReadAllText(Data("library.json")))!["mods"]![0]!.AsObject().ContainsKey("settingsReset"));
    }

    [Fact]
    public void After_an_older_program_updated_the_mod_nothing_is_deleted()
    {
        var store = Open();
        var (folder, files, questions) = Two(store);
        var mod = store.AddMod(folder, "Two", "1.0", NoSource, files, true, questions);
        (folder, files, questions) = Two(store);
        store.ReplaceMod(mod.Id, folder, "2.0", NoSource, files, questions, Reset);
        store.Dispose();
        // It keeps what it does not know, with the new date of the import.
        Rewrite(m => m["importedAt"] = DateTimeOffset.Now.AddMinutes(1));
        Assert.Null(Open().Mods[0].SettingsReset);
    }

    [Theory]
    [InlineData("""7""")]
    [InlineData("""{"i1.o1": 3, "x": "y"}""")]
    [InlineData("""{"i1.o1": "../../x", "i1.o2": "a/b"}""")]
    [InlineData("""{"i1.o1": "same", "i1.o2": "same"}""")]
    public void Names_broken_by_hand_are_replaced_and_stay_different(string json)
    {
        var store = Open();
        var (folder, files, questions) = Two(store, "first", "second");
        store.AddMod(folder, "Two", "1.0", NoSource, files, true, questions);
        store.Dispose();
        Rewrite(m => m["versions"] = JsonNode.Parse(json));
        var names = Names(Assert.Single(Open().Mods));
        Assert.Equal(2, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, n => Assert.True(SafePath.TryNormalize(ModVersions.StoreFolder("Foo", n), out var path, out _) && !path.Contains('/')));
    }

    [Theory]
    [InlineData("""7""")]
    [InlineData("""{"id": "x", "folders": []}""")]
    [InlineData("""{"id": "x", "folders": ["Foo", null]}""")]
    [InlineData("""{"folders": ["Foo"]}""")]
    [InlineData("""{"id": 3, "folders": "x"}""")]
    [InlineData("""[]""")]
    public void What_is_to_be_done_is_dropped_when_it_is_damaged(string json)
    {
        var store = Open();
        var (folder, files, questions) = Two(store);
        store.AddMod(folder, "Two", "1.0", NoSource, files, true, questions);
        store.Dispose();
        Rewrite(m =>
        {
            m["settingsReset"] = JsonNode.Parse(json);
            if (m["settingsReset"] is JsonObject o) o["importedAt"] = m["importedAt"]!.DeepClone();
        });
        Assert.Null(Assert.Single(Open().Mods).SettingsReset);
    }

    [Fact]
    public void A_mod_without_versions_has_nothing_of_all_this()
    {
        var store = Open();
        Add(store, "Plain");
        var mod = JsonNode.Parse(File.ReadAllText(Data("library.json")))!["mods"]![0]!.AsObject();
        Assert.False(mod.ContainsKey("versions") || mod.ContainsKey("settingsReset"));
    }

    // ---- the rules ----

    private static ModPackage Mod(IReadOnlyList<ModFile> files, params ModChoice[] choices) =>
        new(Guid.NewGuid(), "x", "Mod1", null, NoSource, default, files, null) { Choices = ModVersions.Named(choices, files, _ => null) };

    private static ModFile File_(string path, bool selected, string target = "Foo/main.lua") => new(path, FileKind.Ue4ssMod, Script(target), 1, selected) { Kept = !selected };

    [Fact]
    public void Only_questions_about_versions_of_scripts_get_names()
    {
        ModFile pak = new("p.pak", FileKind.Pak, InstallTarget.Create(TargetRoot.Game, GameFolders.ManagedPaks + "/p.pak"), 1, true);
        var mod = Mod([File_("a", true), File_("b", false), File_("c", false, "Bar/main.lua"), pak],
            new ModChoice("q1", "", SelectionMode.ExactlyOne, [new("1", "V: 1 (new)", ["a"], true), new("2", "v  1 [NEW]", ["b"], false), new("3", "...", [], false)]),
            new ModChoice("q2", "", SelectionMode.AnyNumber, [new("4", "Bar", ["c"], false)]),
            new ModChoice("q3", "", SelectionMode.ExactlyOne, [new("5", "p", ["p.pak"], true), new("6", "none", [], false)]));
        Assert.Equal(["V 1 [new]", "v 1 [NEW] 2", "1", null, null, null], Names(mod));
        Assert.Equal(["Foo (版本 V 1 [new])"], mod.StoreFolders);
        Assert.Equal(["Foo (版本 v 1 [NEW] 2)", "Bar"], mod.With(new Dictionary<string, IReadOnlySet<string>> { ["q1"] = new HashSet<string> { "2" }, ["q2"] = new HashSet<string> { "4" } }).StoreFolders);
        foreach (var (folder, may) in new[] { ("Foo", true), ("foo (版本 V 1 [NEW])", true), ("Bar", true), ("Foo (版本 other)", false), ("Bar (版本 V 1 [new])", false), ("Baz", false) })
            Assert.True(may == ModVersions.MayOwn(mod, folder), folder);
    }

    [Fact]
    public void Two_questions_about_one_folder_make_one_name()
    {
        var mod = Mod([File_("a", true), File_("b", false), File_("x", true, "Foo/size.lua"), File_("y", false, "Foo/size.lua")],
            new ModChoice("q1", "", SelectionMode.ExactlyOne, [new("1", "Red", ["a"], true), new("2", "Blue", ["b"], false)]),
            new ModChoice("q2", "", SelectionMode.ExactlyOne, [new("3", "Big + bold", ["x"], true), new("4", "Small", ["y"], false)]));
        Assert.Equal(["Foo (版本 Big bold + Red)"], mod.StoreFolders);
        Assert.Equal(["Big bold", "Red"], ModVersions.Parts(ModVersions.VersionIn("Foo (版本 Big bold + Red)", "Foo")!));
        Assert.True(ModVersions.MayOwn(mod, "Foo (版本 Blue + Small)"));
    }
}
