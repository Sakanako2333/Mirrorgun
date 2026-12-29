using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Library.Tests;

public class PatchAnswerTests : Sandbox
{
    private (ModPackage Mod, ModPackage Patch) AddBoth()
    {
        using var store = Open();
        var mod = Add(store, "Mod");
        var (folder, files) = Stage(store, ("a.pak", "patched"));
        return (mod, store.AddMod(folder, "Patch", null, NoSource with { IsPatch = true, PatchOf = mod.Id }, files, true));
    }

    private JsonObject Entry(JsonNode library, ModPackage mod) => library["mods"]!.AsArray().Single(m => (Guid)m!["id"]! == mod.Id)!.AsObject();

    [Fact]
    public void Whose_patch_it_is_survives_a_restart_and_a_lost_record()
    {
        var (mod, patch) = AddBoth();
        using (var store = Open()) Assert.Equal((true, mod.Id), Of(store));
        foreach (var file in new[] { "library.json", "library.json.bak" }) File.Delete(Data(file));
        Assert.Equal((true, mod.Id), Of(Open()));

        (bool?, Guid?) Of(ModStore store) => store.Mods.Single(m => m.Id == patch.Id).Source is var source ? (source.IsPatch, source.PatchOf) : default;
    }

    /// <summary>1.2.0 keeps fields it does not know only beside "source", and reads "isPatch" from there.</summary>
    [Fact]
    public void It_is_written_where_an_older_version_keeps_it()
    {
        var (mod, patch) = AddBoth();
        var json = JsonNode.Parse(File.ReadAllText(Data("library.json")))!;
        Assert.Equal(mod.Id, (Guid)Entry(json, patch)["patchOf"]!);
        Assert.True((bool)Entry(json, patch)["source"]!["isPatch"]!);
        Assert.False(Entry(json, patch)["source"]!.AsObject().ContainsKey("patchOf"));
        Assert.False(Entry(json, mod).ContainsKey("patchOf"));
    }

    /// <summary>New in 1.5.0, where 1.3.5 keeps what it does not know.</summary>
    [Fact]
    public void Several_mods_survive_a_restart_and_damage_only_costs_itself()
    {
        Guid patch;
        ModPackage one, two;
        using (var store = Open())
        {
            (one, two) = (Add(store, "One"), Add(store, "Two"));
            var (folder, files) = Stage(store, ("a.pak", "patched"));
            patch = store.AddMod(folder, "Patch", null, NoSource with { IsPatch = true, PatchOf = one.Id, AlsoPatchOf = [two.Id], PatchOfOnly = true }, files, true).Id;
        }
        using (var store = Open())
        {
            var source = store.Mods.Single(m => m.Id == patch).Source;
            Assert.Equal([one.Id, two.Id], source.SaidPatchOf);
            Assert.True(source.PatchOfOnly);
        }
        var json = JsonNode.Parse(File.ReadAllText(Data("library.json")))!;
        var entry = json["mods"]!.AsArray().Single(m => (Guid)m!["id"]! == patch)!.AsObject();
        Assert.False(entry["source"]!.AsObject().ContainsKey("alsoPatchOf"));
        (entry["alsoPatchOf"], entry["patchOfOnly"]) = (JsonNode.Parse("[7, \"nobody\"]"), JsonNode.Parse("\"yes\""));
        File.WriteAllText(Data("library.json"), json.ToJsonString());
        var damaged = Open().Mods.Single(m => m.Id == patch).Source;
        Assert.Equal([one.Id], damaged.SaidPatchOf);
        Assert.False(damaged.PatchOfOnly);
    }

    [Theory, InlineData(null), InlineData("7"), InlineData("\"nobody\""), InlineData("[]")]
    public void Missing_or_damaged_it_only_costs_itself(string? value)
    {
        var (_, patch) = AddBoth();
        var json = JsonNode.Parse(File.ReadAllText(Data("library.json")))!;
        Entry(json, patch).Remove("patchOf");
        if (value is not null) Entry(json, patch)["patchOf"] = JsonNode.Parse(value);
        File.WriteAllText(Data("library.json"), json.ToJsonString());
        var source = Open().Mods.Single(m => m.Id == patch.Id).Source;
        Assert.Equal((true, (Guid?)null), (source.IsPatch, source.PatchOf));
    }
}
