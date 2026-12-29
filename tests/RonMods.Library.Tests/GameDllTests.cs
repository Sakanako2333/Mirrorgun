using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Library.Tests;

public class GameDllTests : Sandbox
{
    private const string Win64 = GameFolders.Binaries + "/";

    private ModPackage Add(ModStore store)
    {
        var (folder, staged) = Stage(store, (Win64 + "version.dll", "dll"), (Win64 + "Comms.ini", "volume=1"));
        return store.AddMod(folder, "Comms", null, new ModSource("Comms.zip", null, null, null, null),
            [.. staged.Select(f => f with { Kind = FileKind.GameDll, Target = InstallTarget.Create(TargetRoot.Game, f.LibraryPath) }), new ModFile("other/hid.dll", FileKind.Injector, null, 5, false)], true);
    }

    private static void Rewrite(string path, Action<JsonNode> change)
    {
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        change(json);
        File.WriteAllText(path, json.ToJsonString());
    }

    /// <summary>1.2.0 drops a file whose kind it does not know from the record for good, and would install scripts without their dll.</summary>
    [Fact]
    public void Older_versions_see_an_injector_and_keep_the_mark()
    {
        var store = Open();
        var mod = Add(store);
        store.Dispose();
        Rewrite(Data("library.json"), json =>
        {
            var files = json["mods"]![0]!["files"]!.AsArray();
            Assert.Equal(["Injector", "Injector", "Injector"], files.Select(f => f!["kind"]!.GetValue<string>()));
            Assert.Equal([true, true, false], files.Select(f => f!["gameDll"] is not null));
            json["mods"]![0]!["notes"] = "saved by 1.2.0";
        });
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(mod.Files, Assert.Single(again.Mods).Files);
        Assert.True(again.Mods[0] is { HasGameDll: true, HasCode: true, Notes: "saved by 1.2.0" });
    }

    /// <summary>1.2.0 sees a file of UE4SS that was left out, as it always did, and writes the mark back.</summary>
    [Fact]
    public void Settings_for_UE4SS_look_like_a_file_that_was_left_out()
    {
        var store = Open();
        var (folder, staged) = Stage(store, ("a.pak", "pak"), ("ue4ss/UE4SS-settings.ini", "x=1"));
        var mod = store.AddMod(folder, "Tuned", null, new ModSource("Tuned.zip", null, null, null, null),
            [staged[0] with { Kind = FileKind.Pak, Target = InstallTarget.Create(TargetRoot.Game, GameFolders.ManagedPaks + "/a.pak"), Selected = true }, Ue4ssSettings.AsModFile("ue4ss/UE4SS-settings.ini", 3, Ue4ssLayout.New)], true);
        Assert.Equal(["a.pak"], mod.InstallFiles.Select(f => f.LibraryPath));
        Assert.True(File.Exists(store.GetSourcePath(mod, mod.Files[1])));
        store.Dispose();
        Rewrite(Data("library.json"), json =>
        {
            var file = json["mods"]![0]!["files"]![1]!;
            Assert.Equal(("Ue4ssCore", false, null, "new"), ((string?)file["kind"], (bool)file["selected"]!, (string?)file["target"], (string?)file["ue4ssSettings"]));
        });
        var again = Open();
        Assert.Equal(mod.Files, Assert.Single(again.Mods).Files);
        again.UpdateMod(again.Mods[0] with { Notes = "x" });
        Assert.Equal(Ue4ssLayout.New, again.Mods[0].Files[1].SettingsFor);
        again.Dispose();
        foreach (var nonsense in new System.Text.Json.Nodes.JsonNode[] { "newer", 7, true })
        {
            Rewrite(Data("library.json"), json => json["mods"]![0]!["files"]![1]!["ue4ssSettings"] = nonsense);
            var broken = Open();
            Assert.Empty(broken.LoadWarnings);
            Assert.Null(Assert.Single(broken.Mods).Files[1].SettingsFor);
            broken.Dispose();
        }
    }

    /// <summary>A reason that this version does not know, such as one of a test build, costs only the remark.</summary>
    [Fact]
    public void An_unknown_reason_does_no_harm()
    {
        var store = Open();
        var (folder, staged) = Stage(store, ("a.pak", "a"), ("Optional/x.asi", "x"));
        store.AddMod(folder, "A", null, new ModSource("A.zip", null, null, null, null), [.. staged.Select(f => f.LibraryPath == "a.pak" ? f : f with { Kind = FileKind.Injector, Target = null, Selected = false, Refused = new(RefusalReason.PlaceUnknown, true) })], true);
        store.Dispose();
        Rewrite(Data("library.json"), json => json["mods"]![0]!["files"]!.AsArray().Single(f => (string?)f!["path"] == "Optional/x.asi")!["refused"] = "GoesWithIt");
        var mod = Assert.Single(Open().Mods);
        Assert.Equal(2, mod.Files.Count);
        Assert.All(mod.Files, f => Assert.Null(f.Refused));
    }

    /// <summary>1.2.0 knows settings only as something it never installs, whatever stands beside it.</summary>
    [Fact]
    public void A_setting_of_the_game_is_a_config_for_older_versions()
    {
        var store = Open();
        var path = GameConfigPaths.Root + "/Difficulties/Hard.ini";
        var (folder, staged) = Stage(store, (path, "hard=1"));
        var mod = store.AddMod(folder, "Hard", null, new ModSource("Hard.zip", null, null, null, null), [.. staged.Select(f => f with { Kind = FileKind.GameConfig, Target = InstallTarget.Create(TargetRoot.Game, path) })], true);
        store.Dispose();
        Rewrite(Data("library.json"), json => Assert.Equal("Config", (string?)json["mods"]![0]!["files"]![0]!["kind"]));
        var again = Open();
        Assert.Equal(mod.Files, Assert.Single(again.Mods).Files);
        Assert.Equal([GameConfigPaths.StoreFolder(mod.FolderName)], again.Mods[0].StoreFolders);
        again.Dispose();
        // A place typed in by hand is not accepted.
        Rewrite(Data("library.json"), json => json["mods"]![0]!["files"]![0]!["target"] = "ReadyOrNot/Content/Hard.ini");
        Assert.Empty(Open().Mods[0].InstallFiles);
    }

    /// <summary>The mark goes with the file, so 1.2.0 keeps it with what else it does not know, and drops it with the files when it updates the mod.</summary>
    [Fact]
    public void Why_a_file_stays_out_is_kept_and_nonsense_is_no_reason()
    {
        var store = Open();
        var (folder, staged) = Stage(store, ("version.dll", "dll"), ("Optional/dxgi.dll", "dll"), ("readme.txt", "x"));
        // Nothing of it is in use: also that is a mod.
        var mod = store.AddMod(folder, "Kept", null, new ModSource("Kept.zip", null, null, null, null),
        [
            .. staged.Select(f => f with { Selected = false, Kind = FileKind.Injector, Refused = f.LibraryPath switch
            {
                "version.dll" => new FileRefusal(RefusalReason.PlaceUnknown, false), "Optional/dxgi.dll" => new FileRefusal(RefusalReason.ReservedName, true), _ => null,
            }, BesideRefused = f.LibraryPath == "readme.txt" ? "dxgi.dll/version.dll" : null, LooksOriginal = f.LibraryPath == "readme.txt" }),
        ], true);
        store.Dispose();
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(mod.Files, Assert.Single(again.Mods).Files);
        again.UpdateMod(again.Mods[0] with { Notes = "x" });
        again.Dispose();
        Rewrite(Data("library.json"), json =>
        {
            var files = json["mods"]![0]!["files"]!.AsArray();
            Assert.Equal(["PlaceUnknown", "ReservedName", null], files.OrderByDescending(f => (string?)f!["path"], StringComparer.Ordinal).Select(f => (string?)f!["refused"]).OrderBy(r => r is null).ThenBy(r => r, StringComparer.Ordinal));
            files[0]!["refused"] = "SomethingNew";
            files[1]!["refused"] = 7;
        });
        Assert.All(Open().Mods[0].Files, f => Assert.Null(f.Refused));
    }

    [Theory]
    [InlineData(GameFolders.Binaries + "/dxgi.dll")]
    [InlineData(GameFolders.Binaries + "/steam_api64.dll")]
    [InlineData(GameFolders.Binaries + "/ue4ss/UE4SS.dll")]
    [InlineData("ReadyOrNot/Content/version.dll")]
    public void A_place_typed_into_the_file_by_hand_is_not_accepted(string target)
    {
        var store = Open();
        Add(store);
        store.Dispose();
        Rewrite(Data("library.json"), json => json["mods"]![0]!["files"]![0]!["target"] = target);
        Assert.Equal(FileKind.Injector, Open().Mods[0].Files[0].Kind);
    }
}
