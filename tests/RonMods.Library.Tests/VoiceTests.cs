using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Library.Tests;

/// <summary>Voices without a character lie in the library and wait. An older version must neither install nor lose them.</summary>
public sealed class VoiceTests : Sandbox
{
    private static readonly IReadOnlyList<VoiceGroup> Groups = [new("i1.q1", "Male", ["Male/a.ogg"], ["TOC"], null), new("i1.q2", "Female", ["Female/a.ogg"], [], "SWATEli")];
    private static readonly IReadOnlyList<ModChoice> Parts = [new("i1.g1", "原版备份", SelectionMode.AnyNumber, [new("i1.g1.o1", "Male", ["Male/a.ogg"], false)])];

    private static ModPackage Add(ModStore store, bool withChoice = false)
    {
        var (folder, files) = Stage(store, ("Male/a.ogg", "aaa"), ("Female/a.ogg", "bbbb"));
        files[0] = files[0] with { Kind = FileKind.VoiceOver, Target = null, Selected = false, Kept = true };
        files[1] = files[1] with { Kind = FileKind.VoiceOver, Target = VoiceGroups.PlaceOf("SWATEli", "a.ogg") };
        return store.AddMod(folder, "Voices", "1.0", NoSource, files, true, withChoice ? Parts : null, Groups);
    }

    private static Dictionary<string, IReadOnlySet<string>> Pick(string id, params string[] picked) => new() { [id] = picked.ToHashSet() };

    private void Change(Action<JsonObject> change)
    {
        var json = JsonNode.Parse(File.ReadAllText(Data("library.json")))!;
        change(json["mods"]![0]!.AsObject());
        File.WriteAllText(Data("library.json"), json.ToJsonString());
    }

    private static void AssertWhole(ModPackage mod)
    {
        Assert.Equal([null, "SWATEli"], mod.Voices.Select(v => v.Folder));
        Assert.Equal(["TOC"], mod.Voices[0].Suggestions);
        Assert.True(mod.Files[0] is { Selected: false, Kept: true, Target: null });
        Assert.Equal("Female/a.ogg", Assert.Single(mod.InstallFiles).LibraryPath);
        Assert.Equal(2, mod.With(Pick("i1.q1", "TOC")).InstallFiles.Count());
    }

    [Fact]
    public void They_survive_a_restart_and_lost_records()
    {
        var store = Open();
        var mod = Add(store);
        AssertWhole(mod);
        store.SaveProfile(store.ActiveProfile with { Choices = new Dictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> { [mod.Id] = Pick("i1.q1", "TOC") } });
        store.Dispose();
        foreach (var lose in new[] { false, true })
        {
            if (lose) foreach (var name in new[] { "library.json", "library.json.bak" }) File.Delete(Data(name));
            var again = Open();
            AssertWhole(Assert.Single(again.Mods));
            Assert.Equal("TOC", again.Mods[0].With(again.ActiveProfile.Choices[mod.Id]).Voices[0].Folder);
            Assert.True(IsComplete(again, again.Mods[0]));
            again.Dispose();
        }
    }

    [Fact]
    public void Nothing_is_lost_when_an_older_version_saved_the_library()
    {
        var store = Open();
        Add(store, withChoice: true);
        store.Dispose();
        // 1.2.0 knows "kept" only for files with a place, and so drops the option with its files. Fields it does not know it keeps.
        Change(mod =>
        {
            Assert.False(mod["files"]![0]!["selected"]!.GetValue<bool>());
            mod["files"]![0]!.AsObject().Remove("kept");
            mod.Remove("choices");
        });
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        var read = Assert.Single(again.Mods);
        Assert.True(read.Files[0].Kept);
        Assert.False(Assert.Single(Assert.Single(read.Choices).Options).Picked);
        Assert.Equal([null, "SWATEli"], read.Voices.Select(v => v.Folder));
        again.Dispose();

        // It updated the mod: what stands there is about files that are gone.
        Change(mod => mod["importedAt"] = DateTimeOffset.Now.AddDays(1));
        Assert.Empty(Open().Mods[0].Voices);
    }

    [Fact]
    public void Only_what_fits_the_files_of_the_mod_counts()
    {
        var store = Open();
        Add(store);
        store.Dispose();
        Action<JsonObject>[] changes =
        [
            mod => mod["voices"]!["groups"]![1]!["character"] = "../../x",
            mod => mod["voices"]!["groups"]![1]!["character"] = "TOC",
            mod => mod["voices"]!["groups"]![1]!["files"] = new JsonArray("Male/../../other.ogg", "Male/a.ogg"),
            mod => mod["voices"] = "nonsense",
        ];
        var original = File.ReadAllText(Data("library.json"));
        foreach (var change in changes)
        {
            File.WriteAllText(Data("library.json"), original);
            Change(change);
            using var again = Open();
            Assert.Empty(again.LoadWarnings);
            Assert.Equal("Female/a.ogg", Assert.Single(again.Mods[0].InstallFiles).LibraryPath);
            Assert.DoesNotContain(again.Mods[0].Voices, v => v.Folder is not null);
        }
    }

    [Fact]
    public void Voices_from_an_older_version_can_be_noted_later_and_a_change_of_the_mod_keeps_them()
    {
        var store = Open();
        var (folder, files) = Stage(store, ("Male/a.ogg", "aaa"), ("b_P.pak", "bbbb"));
        files[0] = files[0] with { Kind = FileKind.VoiceOver, Target = null, Selected = false };
        var mod = store.AddMod(folder, "Voices", "1.0", NoSource, files, true);
        Assert.Empty(mod.Voices);

        mod = store.SetVoices(mod.Id, [Groups[0]]);
        Assert.True(mod.Files[0].Kept);
        // As the window has it: with the answer of a profile. That answer must not become the one of all profiles.
        store.UpdateMod(mod.With(Pick("i1.q1", "TOC")) with { Notes = "x" });
        store.Dispose();
        var read = Assert.Single(Open().Mods);
        Assert.Equal(("x", null), (read.Notes, Assert.Single(read.Voices).Folder));
        Assert.Equal("b_P.pak", Assert.Single(read.InstallFiles).LibraryPath);
    }
}
