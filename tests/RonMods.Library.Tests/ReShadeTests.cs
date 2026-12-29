using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Library.Tests;

/// <summary>Our copy of ReShade, kept by the same code as ronbank (see <see cref="RonbankTests"/>), and the presets and shaders of mods.</summary>
public sealed class ReShadeTests : Sandbox
{
    private string ReShadeDir => Path.Combine(LibraryDir, "reshade");
    private string Parked => Path.Combine(LibraryDir, "reshade-replaced");
    private string MetaOf(ModPackage mod) => Path.Combine(ModsDir, mod.FolderName, StoreFormat.ModMetaFileName);

    private static InstallTarget InGame(string path) => InstallTarget.Create(TargetRoot.Game, path);
    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Dll(string build) => $"MZ {ReShadePaths.ContentMark} {build}";

    private static (string Folder, List<ModFile> Files) StageReShade(ModStore store, string build)
    {
        var (folder, files) = Stage(store, ("ReShade64.dll", Dll(build)), ("ReShade.ini", ReShadePaths.DefaultSettings));
        return (folder, [
            files[0] with { Kind = FileKind.ReShadeCore, Target = InGame(ReShadePaths.Dll) },
            files[1] with { Kind = FileKind.ReShadeCore, Target = InGame(ReShadePaths.Settings), Generated = true }]);
    }

    private static ModPackage SetReShade(ModStore store, string version)
    {
        var (folder, files) = StageReShade(store, version);
        return store.SetReShade(folder, version, NoSource, files);
    }

    private static ModPackage SetRonbank(ModStore store)
    {
        var (folder, files) = Stage(store, ("dsound.dll", "ronbank"));
        return store.SetBankLoader(folder, "0.1.0", NoSource, [files[0] with { Kind = FileKind.BankLoader, Target = InGame(RonbankPaths.Dll) }]);
    }

    /// <summary>A mod with a preset, a shader, a texture and a pak, whose archive had its own ReShade.</summary>
    private static ModPackage AddPreset(ModStore store)
    {
        var (folder, files) = Stage(store, ("夜战.ini", "Techniques=A@A.fx"), ("x/Shaders/sub/A.fx", "shader"), ("x/Textures/lut.png", "texture"), ("a.pak", "pak"));
        return store.AddMod(folder, "夜战", null, NoSource, [
            files[0] with { Kind = FileKind.ReShadePreset, Target = InGame(ReShadePaths.Presets + "/夜战.ini") },
            files[1] with { Kind = FileKind.ReShadeShader, Target = InGame(ReShadePaths.Shaders + "/sub/A.fx") },
            files[2] with { Kind = FileKind.ReShadeShader, Target = InGame(ReShadePaths.Textures + "/lut.png") },
            files[3],
            new ModFile("other/夜战.ini", FileKind.ReShadePreset, InGame(ReShadePaths.Presets + "/夜战.ini"), 30, false),
            new ModFile("dxgi.dll", FileKind.ReShadeCore, null, 5_000_000, false),
            new ModFile("d3dcompiler_47.dll", FileKind.Injector, null, 5, false)], true);
    }

    private static void Rewrite(string path, Action<JsonNode> change)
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

    [Fact]
    public void ReShade_is_kept_beside_the_other_loaders_and_the_mods()
    {
        var store = Open();
        Assert.Null(store.ReShade);
        var mod = Add(store, "reshade"); // the same folder name as the copy
        Assert.Equal("reshade", mod.FolderName);
        var ronbank = SetRonbank(store);
        Assert.DoesNotContain("reshade\":", File.ReadAllText(Data("library.json")));
        var reshade = SetReShade(store, "6.9.1");

        Assert.Equal((IModStore.ReShadeId, "ReShade", "6.9.1"), (reshade.Id, reshade.Name, reshade.Version));
        Assert.Same(reshade, store.ReShade);
        Assert.StartsWith(ReShadeDir + Path.DirectorySeparatorChar, store.GetSourcePath(reshade, reshade.Files[0]));
        Assert.Equal([Sha(Dll("6.9.1")), Sha(ReShadePaths.DefaultSettings)], reshade.Files.Select(f => f.Sha256));
        Assert.Equal([mod.Id], store.Mods.Select(m => m.Id));
        Assert.Equal("reshade", JsonNode.Parse(File.ReadAllText(Path.Combine(ReShadeDir, StoreFormat.ModMetaFileName)))!["role"]!.GetValue<string>());
        store.UpdateMod(mod with { Notes = "x" });
        store.Dispose();

        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(reshade.Files, again.ReShade!.Files);
        Assert.Equal(ronbank.Files, again.BankLoader!.Files);
        foreach (var package in new[] { mod, again.BankLoader, again.ReShade }) Assert.True(IsComplete(again, package));

        again.RemoveReShade();
        again.RemoveReShade();
        Assert.Null(again.ReShade);
        Assert.False(Directory.Exists(ReShadeDir));
        Assert.True(IsComplete(again, mod) && IsComplete(again, again.BankLoader));
        var last = Open();
        Assert.Empty(last.LoadWarnings);
        Assert.Null(last.ReShade);
    }

    [Fact]
    public void Only_ReShades_two_files_in_their_places_are_taken_and_the_dll_has_to_be_there()
    {
        var store = Open();
        SetReShade(store, "old");
        var (folder, files) = StageReShade(store, "new");
        void Refused(params ModFile[] bad) => Assert.Throws<ArgumentException>(() => store.SetReShade(folder, null, NoSource, bad));
        Refused(files[0] with { Target = null }, files[1]);
        Refused(files[0] with { Selected = false }, files[1]);
        Refused(files[0] with { Kind = FileKind.BankLoader }, files[1]);
        Refused(files[0] with { Target = InGame(GameFolders.Binaries + "/d3d11.dll") }, files[1]);
        Refused(files[0], files[1] with { Target = InGame(ReShadePaths.Log) });
        Refused(files[0], files[1] with { Target = InGame(ReShadePaths.Presets + "/a.ini") });
        Refused(files[0], files[1] with { Target = files[0].Target });
        Refused(files[1]);
        Assert.Throws<ArgumentException>(() => store.SetBankLoader(folder, null, NoSource, files));
        Assert.Equal(Dll("old"), File.ReadAllText(Path.Combine(ReShadeDir, "ReShade64.dll")));
    }

    [Theory]
    [InlineData("ronmods-mod.json")]
    [InlineData("ronmods-mod.json.tmp")]
    [InlineData("RONMODS-mod.json.bak")]
    public void A_file_with_a_name_of_the_store_itself_is_refused(string name)
    {
        var store = Open();
        var staging = store.CreateStagingFolder();
        File.WriteAllText(Path.Combine(staging, name), "lut");
        var file = new ModFile(name, FileKind.ReShadeShader, InGame(ReShadePaths.Textures + "/" + name), 3, true);
        Assert.Throws<ArgumentException>(() => store.AddMod(staging, "Look", null, NoSource, [file], enable: true));
        Assert.Equal("lut", File.ReadAllText(Path.Combine(staging, name)));
        Assert.Empty(store.Mods);
    }

    [Theory]
    [InlineData("reshade:old-parked", false)]
    [InlineData("reshade:new-in-place", true)]
    [InlineData("write:temp-written:library.json", true)]
    [InlineData("reshade:library-saved", true)]
    public void A_crash_while_changing_ReShade_leaves_the_old_or_the_new_copy_complete(string step, bool expectNew)
    {
        var store = Open();
        var mod = Add(store, "reshade");
        var ronbank = SetRonbank(store);
        SetReShade(store, "6.9.1");
        var (folder, files) = StageReShade(store, "6.9.2-build");
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(() => store.SetReShade(folder, "6.9.2-build", NoSource, files));
        store.Dispose();

        var again = Open();
        var reshade = again.ReShade!;
        Assert.Equal(expectNew ? "6.9.2-build" : "6.9.1", reshade.Version);
        Assert.Equal(Dll(reshade.Version!), File.ReadAllText(again.GetSourcePath(reshade, reshade.Files[0])));
        Assert.Equal(3, Directory.GetFiles(ReShadeDir).Length);
        Assert.False(Directory.Exists(Parked));
        Assert.True(IsComplete(again, mod));
        Assert.Equal(ronbank.Files, again.BankLoader!.Files);
        Assert.Empty(Open().LoadWarnings);
    }

    [Theory]
    [InlineData("reshade-remove:trashed")]
    [InlineData("reshade-remove:library-saved")]
    public void A_crash_while_removing_ReShade_brings_nothing_back(string step)
    {
        var store = Open();
        SetRonbank(store);
        SetReShade(store, "6.9.1");
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(store.RemoveReShade);
        store.Dispose();
        var again = Open();
        Assert.False(Directory.Exists(ReShadeDir));
        Assert.True(IsComplete(again, again.BankLoader!));
        again.RemoveReShade();
        Assert.Empty(Open().LoadWarnings);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(LibraryDir, "trash")));
    }

    [Fact]
    public void ReShade_is_found_again_when_library_json_is_lost_or_was_saved_by_an_older_program()
    {
        var store = Open();
        var ronbank = SetRonbank(store);
        var reshade = SetReShade(store, "6.9.1");
        store.Dispose();
        foreach (var damage in new Action[] { LoseLibraryJson, () => Rewrite(Data("library.json"), json => json.AsObject().Remove("reshade")) })
        {
            damage();
            var again = Open();
            Assert.Equal(reshade.Files, again.ReShade!.Files);
            Assert.Equal(ronbank.Files, again.BankLoader!.Files);
            Assert.Contains(again.LoadWarnings, w => w.Contains("找回库里的 ReShade"));
            again.Dispose();
            Assert.Empty(Open().LoadWarnings);
        }
    }

    [Fact]
    public void A_ReShade_folder_that_is_gone_is_said_with_the_file_to_get()
    {
        var store = Open();
        SetReShade(store, "6.9.1");
        store.Dispose();
        Directory.Delete(ReShadeDir, recursive: true);
        var again = Open();
        Assert.Contains(again.LoadWarnings, w => w.Contains(ReShadeDir) && w.Contains($"重新拖入 {ReShadePaths.DownloadName}。"));
        Assert.True(IsComplete(again, SetReShade(again, "6.9.1")));
        Assert.Empty(Open().LoadWarnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReShade_comes_along_when_the_library_moves_and_keeps_the_library_from_being_left(bool copy)
    {
        var store = Open();
        SetReShade(store, "6.9.1");
        var elsewhere = Path.Combine(Root, "elsewhere", "Library");
        Assert.Contains("ReShade", Assert.Throws<InvalidOperationException>(() => store.SaveSettings(store.Settings with { LibraryRoot = elsewhere })).Message);
        store.AlwaysCopy = copy;
        store.MoveLibrary(elsewhere, null, TestContext.Current.CancellationToken);
        Assert.False(Directory.Exists(LibraryDir));
        Assert.StartsWith(elsewhere, store.GetSourcePath(store.ReShade!, store.ReShade!.Files[0]));
        Assert.True(IsComplete(store, store.ReShade));

        // Alone it also has to keep an away library from being replaced by an empty one.
        store.Dispose();
        Directory.Move(elsewhere, elsewhere + "-away");
        var away = Open();
        Assert.Equal("6.9.1", away.ReShade!.Version);
        Assert.Throws<InvalidOperationException>(away.RemoveReShade);
        Assert.False(Directory.Exists(elsewhere));
    }

    [Theory]
    [InlineData("reshade")]
    [InlineData("reshade-replaced")]
    public void A_folder_that_is_a_link_is_neither_used_nor_deleted_through(string name)
    {
        var store = Open();
        SetReShade(store, "6.9.1");
        var outside = Path.Combine(Root, "outside");
        var link = Path.Combine(LibraryDir, name);
        if (Directory.Exists(link)) Directory.Move(link, outside);
        else { Directory.CreateDirectory(outside); File.WriteAllText(Path.Combine(outside, "precious.txt"), "keep"); }
        var before = Directory.GetFiles(outside);
        Directory.CreateSymbolicLink(link, outside);
        var (folder, files) = StageReShade(store, "new");
        Assert.Throws<InvalidOperationException>(() => store.SetReShade(folder, null, NoSource, files));
        Assert.Throws<InvalidOperationException>(store.RemoveReShade);
        store.Dispose();
        var again = Open();
        // The good copy is of use whatever lies beside it.
        if (name == "reshade") Assert.Contains(again.LoadWarnings, w => w.Contains("链接"));
        else Assert.True(IsComplete(again, again.ReShade!));
        Assert.Equal(name == "reshade", again.ReShade is null);
        Assert.Equal(before, Directory.GetFiles(outside));
    }

    [Fact]
    public void Presets_and_shaders_are_recorded_with_their_hashes()
    {
        var store = Open();
        var mod = AddPreset(store);
        Assert.Equal([Sha("Techniques=A@A.fx"), Sha("shader"), Sha("texture"), null, null, null, null], mod.Files.Select(f => f.Sha256));
        Assert.True(mod.NeedsReShade);
        store.Dispose();
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(mod.Files, Assert.Single(again.Mods).Files);
        again.Dispose();
        LoseLibraryJson();
        Assert.Equal(mod.Files, Assert.Single(Open().Mods).Files);
    }

    /// <summary>What 0.7.2 does to these files was tried with its own code. Here the same change is made to the files by hand.</summary>
    [Fact]
    public void Presets_and_shaders_survive_a_save_by_0_7_2()
    {
        var store = Open();
        var mod = AddPreset(store);
        var reshade = SetReShade(store, "6.9.1");
        store.Dispose();

        void SaveAsOldProgram(JsonNode entry)
        {
            // A kind it does not know would make it drop the file from the record.
            Assert.Equal(["Injector", "Injector", "Injector", "Pak", "Injector", "Injector", "Injector"], entry["files"]!.AsArray().Select(f => f!["kind"]!.GetValue<string>()));
            foreach (var file in entry["files"]!.AsArray()) file!.AsObject().Remove("sha256"); // it keeps hashes for some kinds only
            entry["notes"] = "saved by 0.7.2";
        }
        Rewrite(Data("library.json"), json => { SaveAsOldProgram(json["mods"]![0]!); json.AsObject().Remove("reshade"); });
        Rewrite(MetaOf(mod), json => SaveAsOldProgram(json["mod"]!));

        var again = Open();
        Assert.Equal(mod.Files, Assert.Single(again.Mods).Files);
        Assert.Equal("saved by 0.7.2", again.Mods[0].Notes);
        Assert.Equal(reshade.Files, again.ReShade!.Files);
        again.Dispose();
        LoseLibraryJson();
        Assert.Equal(mod.Files, Assert.Single(Open().Mods).Files);
    }

    [Theory]
    [InlineData("\"ReShadePreset\"")]
    [InlineData("{}")]
    [InlineData("{\"kind\":7}")]
    [InlineData("{\"kind\":\"\\ud83d\"}")]
    [InlineData("{\"kind\":\"Pak\",\"sha256\":5}")]
    [InlineData("{\"kind\":\"Ue4ssMod\"}")]
    public void A_mark_that_makes_no_sense_leaves_an_injector_and_the_mod_as_it_is(string mark)
    {
        var store = Open();
        var mod = AddPreset(store);
        store.Dispose();
        const string placeholder = "\"MARK\"";
        Rewrite(Data("library.json"), json => json["mods"]![0]!["files"]![0]!["reshade"] = "MARK");
        File.WriteAllText(Data("library.json"), File.ReadAllText(Data("library.json")).Replace(placeholder, mark));
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal([mod.Files[0] with { Kind = FileKind.Injector, Sha256 = null }, .. mod.Files.Skip(1)], Assert.Single(again.Mods).Files);
    }

    [Fact]
    public void A_mod_never_installs_ReShade_itself()
    {
        var store = Open();
        var (folder, files) = StageReShade(store, "x");
        Assert.Contains("ReShade", Assert.Throws<ArgumentException>(() => store.AddMod(folder, "Fake", null, NoSource, files, true)).Message);
        var mod = AddPreset(store);
        Assert.Throws<ArgumentException>(() => store.UpdateMod(mod with { Files = [.. mod.Files, files[0]] }));
        store.Dispose();

        // Typed into the file by hand, in both ways of writing it.
        foreach (var kind in new[] { "Injector", "ReShadeCore" })
        {
            Rewrite(Data("library.json"), json =>
            {
                var dll = json["mods"]![0]!["files"]![5]!;
                (dll["kind"], dll["targetRoot"], dll["target"], dll["selected"]) = (kind, "Game", ReShadePaths.Dll, true);
            });
            var again = Open();
            Assert.Equal(mod.Files, Assert.Single(again.Mods).Files);
            again.Dispose();
        }
    }
}
