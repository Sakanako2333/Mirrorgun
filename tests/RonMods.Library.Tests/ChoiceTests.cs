using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Library.Tests;

/// <summary>Files for other answers lie in the library and are not in use. An older version must never install them.</summary>
public sealed class ChoiceTests : Sandbox
{
    private static readonly IReadOnlyList<ModChoice> Versions =
        [new("i1.g1", "版本", SelectionMode.ExactlyOne, [new("i1.g1.o1", "A", ["A/x_P.pak"], true), new("i1.g1.o2", "B", ["B/x_P.pak"], false)])];

    private static ModPackage AddTwo(ModStore store, string name = "Two")
    {
        var (folder, files) = Stage(store, ("A/x_P.pak", "aaa"), ("B/x_P.pak", "bbbb"));
        files[1] = files[1] with { Selected = false, Kept = true };
        return store.AddMod(folder, name, "1.0", NoSource, files, true, Versions);
    }

    private static Dictionary<Guid, IReadOnlyDictionary<string, IReadOnlySet<string>>> PickB(ModPackage mod) =>
        new() { [mod.Id] = new Dictionary<string, IReadOnlySet<string>> { ["i1.g1"] = new HashSet<string> { "i1.g1.o2" } } };

    private static string InUse(ModPackage mod) => Assert.Single(mod.InstallFiles).LibraryPath;

    private void Change(string file, Action<JsonNode> change)
    {
        var json = JsonNode.Parse(File.ReadAllText(Data(file)))!;
        change(json);
        File.WriteAllText(Data(file), json.ToJsonString());
    }

    [Fact]
    public void Everything_survives_a_restart_and_lost_records()
    {
        var store = Open();
        var mod = AddTwo(store);
        store.SaveProfile(store.ActiveProfile with { Choices = PickB(mod), KeptInRun = "a run" });
        store.Dispose();

        foreach (var lose in new[] { false, true })
        {
            if (lose) foreach (var name in new[] { "library.json", "library.json.bak" }) File.Delete(Data(name));
            var again = Open();
            var read = Assert.Single(again.Mods);
            Assert.Equal("a run", again.ActiveProfile.KeptInRun);
            Assert.Equal("A/x_P.pak", InUse(read));
            Assert.True(IsComplete(again, read));
            Assert.Equal((3, 7), (read.TotalSize, read.LibrarySize));
            Assert.Equal("B/x_P.pak", InUse(read.With(again.ActiveProfile.Choices[read.Id])));
            Assert.Equal("B", read.With(again.ActiveProfile.Choices[read.Id]).Choices[0].Options.Single(o => o.Picked).Title);
            again.Dispose();
        }
    }

    [Fact]
    public void An_older_version_sees_files_that_were_left_out_and_keeps_the_marks()
    {
        var store = Open();
        var mod = AddTwo(store);
        store.SaveProfile(store.ActiveProfile with { Choices = PickB(mod) });
        store.Dispose();
        var files = JsonNode.Parse(File.ReadAllText(Data("library.json")))!["mods"]![0]!["files"]!.AsArray();
        // This field is all an older version goes by.
        Assert.Equal([true, false], files.Select(f => f!["selected"]!.GetValue<bool>()));
        Assert.True(files[1]!["kept"]!.GetValue<bool>());

        // It drops the answers of the profiles when it saves them; then the one from the import counts.
        Change("profiles.json", json => json["profiles"]![0]!.AsObject().Remove("choices"));
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Empty(again.ActiveProfile.Choices);
        Assert.Equal("A/x_P.pak", InUse(again.Mods[0]));
        Assert.Single(again.Mods[0].Choices);
    }

    [Fact(DisplayName = "坏了的话：用 1.2.0 打开过 mod 库再回来，“作者可能要求只选一个”的提醒没了")]
    public void The_remark_about_versions_survives_an_older_version()
    {
        var store = Open();
        var (folder, files) = Stage(store, ("a_P.pak", "aaa"), ("b_P.pak", "bbbb"));
        files[1] = files[1] with { Selected = false, Kept = true };
        store.AddMod(folder, "Two", "1.0", NoSource, files, true, [new("i1.g1", "版本", SelectionMode.AnyNumber, [new("i1.g1.o1", "a", ["a_P.pak"], true), new("i1.g1.o2", "b", ["b_P.pak"], false)]) { LooksExclusive = true }]);
        store.Dispose();
        // 1.2.0 writes a choice again with what it knows of it, and keeps what else stands with the mod.
        Change("library.json", json =>
        {
            foreach (var name in json["mods"]![0]!["choices"]![0]!.AsObject().Select(p => p.Key).Except(["id", "title", "many", "options"]).ToArray()) json["mods"]![0]!["choices"]![0]!.AsObject().Remove(name);
        });
        Assert.True(Assert.Single(Open().Mods[0].Choices) is { LooksExclusive: true, Mode: SelectionMode.AnyNumber });
    }

    [Fact]
    public void A_profile_takes_its_answers_along_when_copied_and_forgets_removed_mods()
    {
        var store = Open();
        var mod = AddTwo(store);
        var other = Add(store, "B");
        store.SaveProfile(store.ActiveProfile with { Choices = PickB(mod) });
        var copy = store.CreateProfile("副本", store.ActiveProfile.Id);
        Assert.Equal("B/x_P.pak", InUse(store.Mods[0].With(copy.Choices[mod.Id])));
        Assert.Empty(store.CreateProfile("空的", null).Choices);

        store.RemoveMod(mod.Id);
        Assert.All(store.Profiles, p => Assert.Empty(p.Choices));
        var again = Open();
        Assert.All(again.Profiles, p => Assert.Empty(p.Choices));
        Assert.Equal(other.Id, Assert.Single(again.Mods).Id);
    }

    [Fact]
    public void A_mod_as_one_profile_sees_it_does_not_become_the_one_for_all()
    {
        var store = Open();
        var mod = AddTwo(store);
        store.UpdateMod(mod.With(PickB(mod)[mod.Id]) with { Notes = "备注" });
        Assert.Equal(("A/x_P.pak", "备注"), (InUse(store.Mods[0]), store.Mods[0].Notes));
        Assert.Equal("A/x_P.pak", InUse(Open().Mods[0]));
    }

    [Fact]
    public void An_update_brings_its_own_questions_or_none()
    {
        var store = Open();
        var mod = AddTwo(store);
        var (folder, files) = Stage(store, ("new_P.pak", "new"));
        var updated = store.ReplaceMod(mod.Id, folder, "2.0", NoSource, files, null);
        Assert.Empty(updated.Choices);
        Assert.Empty(Open().Mods[0].Choices);
    }

    [Theory]
    [InlineData("""null""")]
    [InlineData("""7""")]
    [InlineData("""[1, null, {}]""")]
    [InlineData("""[{"id":"g","options":"x"}]""")]
    [InlineData("""[{"id":"g","options":[{"id":"a","files":["A/x_P.pak"],"picked":true},{"id":"b","files":["gone.pak"]}]}]""")]
    [InlineData("""[{"id":"g","options":[{"id":"a","files":["A/x_P.pak"]},{"id":"b","files":["B/x_P.pak"]}]}]""")]
    public void Questions_broken_by_hand_cost_only_themselves(string json)
    {
        var store = Open();
        AddTwo(store);
        store.Dispose();
        Change("library.json", j => j["mods"]![0]!["choices"] = JsonNode.Parse(json));
        Change("profiles.json", j => j["profiles"]![0]!["choices"] = JsonNode.Parse(json));
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Empty(again.Mods[0].Choices);
        Assert.Empty(again.ActiveProfile.Choices);
        Assert.Equal("A/x_P.pak", InUse(again.Mods[0]));
    }

    [Fact]
    public void A_file_for_another_answer_must_really_be_there()
    {
        var store = Open();
        var (folder, files) = Stage(store, ("A/x_P.pak", "aaa"), ("B/x_P.pak", "bbbb"));
        files[1] = files[1] with { Selected = false, Kept = true };
        File.Delete(Path.Combine(folder, "B", "x_P.pak"));
        Assert.Throws<IOException>(() => store.AddMod(folder, "Two", "1.0", NoSource, files, true, Versions));
        Assert.Empty(store.Mods);
    }
}
