using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Library.Tests;

/// <summary>Our copy of ronbank. The code is the one for UE4SS, so this is about both at once, and about what differs.</summary>
public sealed class RonbankTests : Sandbox
{
    private const string Ini = "[ronbank]\nlog=1\n";

    private string RonbankDir => Path.Combine(LibraryDir, "ronbank");
    private string Parked => Path.Combine(LibraryDir, "ronbank-replaced");
    private string RonbankMeta => Path.Combine(RonbankDir, StoreFormat.ModMetaFileName);
    private string MetaOf(ModPackage mod) => Path.Combine(ModsDir, mod.FolderName, StoreFormat.ModMetaFileName);

    private static InstallTarget InGame(string path) => InstallTarget.Create(TargetRoot.Game, path);
    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Dll(string build) => $"MZ {RonbankPaths.ContentMark} {build}";

    private static (string Folder, List<ModFile> Files) StageRonbank(ModStore store, string build)
    {
        var (folder, files) = Stage(store, ("dsound.dll", Dll(build)), ("ronbank.ini", Ini));
        return (folder, [
            files[0] with { Kind = FileKind.BankLoader, Target = InGame(RonbankPaths.Dll) },
            files[1] with { Kind = FileKind.BankLoader, Target = InGame(RonbankPaths.Settings) }]);
    }

    private static ModPackage SetRonbank(ModStore store, string version)
    {
        var (folder, files) = StageRonbank(store, version);
        return store.SetBankLoader(folder, version, NoSource, files);
    }

    private static ModPackage SetUe4ss(ModStore store)
    {
        var (folder, files) = Stage(store, ("dwmapi.dll", "proxy"), ("ue4ss/UE4SS.dll", "dll"));
        return store.SetLoader(folder, "4.0.0", NoSource, [.. files.Select(f => f with { Kind = FileKind.Ue4ssCore, Target = InGame(GameFolders.Binaries + "/" + f.LibraryPath) })]);
    }

    /// <summary>A sound mod whose archive had its own ronbank.</summary>
    private static ModPackage AddSoundMod(ModStore store)
    {
        var (folder, files) = Stage(store, ("ModBanks/Gun.bank", "bank"));
        return store.AddMod(folder, "Gun", null, NoSource, [
            files[0] with { Kind = FileKind.FmodBank, Target = InGame(RonbankPaths.ModBanks + "/Gun.bank") },
            new ModFile("Win64/dsound.dll", FileKind.BankLoader, null, 313_344, false),
            new ModFile("Win64/ronbank.ini", FileKind.BankLoader, null, 39, false),
            new ModFile("Win64/dxgi.dll", FileKind.Injector, null, 5, false)], true);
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
    public void Ronbank_is_kept_beside_UE4SS_and_the_mods()
    {
        var store = Open();
        Assert.Null(store.BankLoader);
        var mod = Add(store, "ronbank"); // the same folder name as the copy
        Assert.Equal("ronbank", mod.FolderName);
        var ue4ss = SetUe4ss(store);
        var withoutRonbank = File.ReadAllText(Data("library.json"));
        Assert.DoesNotContain("bankLoader", withoutRonbank);
        var ronbank = SetRonbank(store, "0.1.0");

        Assert.Equal((IModStore.BankLoaderId, "ronbank", "0.1.0"), (ronbank.Id, ronbank.Name, ronbank.Version));
        Assert.Same(ronbank, store.BankLoader);
        Assert.Same(ue4ss, store.Loader);
        Assert.StartsWith(RonbankDir + Path.DirectorySeparatorChar, store.GetSourcePath(ronbank, ronbank.Files[0]));
        Assert.Equal([Sha(Dll("0.1.0")), Sha(Ini)], ronbank.Files.Select(f => f.Sha256));
        Assert.Equal([mod.Id], store.Mods.Select(m => m.Id));
        Assert.Equal([mod.Id], store.ActiveProfile.Order);
        Assert.Equal("ronbank", JsonNode.Parse(File.ReadAllText(RonbankMeta))!["role"]!.GetValue<string>());
        Assert.Equal(IModStore.BankLoaderId, JsonNode.Parse(File.ReadAllText(Data("library.json")))!["bankLoader"]!["id"]!.GetValue<Guid>());

        store.UpdateMod(mod with { Notes = "x" }); // an ordinary save keeps both
        store.Dispose();
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(ronbank.Files, again.BankLoader!.Files);
        Assert.Equal(ue4ss.Files, again.Loader!.Files);
        foreach (var package in new[] { mod, again.Loader, again.BankLoader }) Assert.True(IsComplete(again, package));

        again.RemoveLoader();
        Assert.True(IsComplete(again, again.BankLoader));
        again.RemoveBankLoader();
        again.RemoveBankLoader();
        Assert.Null(again.BankLoader);
        Assert.False(Directory.Exists(RonbankDir));
        Assert.True(IsComplete(again, mod));
        Assert.DoesNotContain("bankLoader", File.ReadAllText(Data("library.json")));
        var last = Open();
        Assert.Empty(last.LoadWarnings);
        Assert.Null(last.BankLoader);
    }

    [Fact]
    public void Only_ronbanks_two_files_in_their_places_are_taken_and_the_dll_has_to_be_there()
    {
        var store = Open();
        SetRonbank(store, "old");
        var (folder, files) = StageRonbank(store, "new");
        void Refused(params ModFile[] bad) => Assert.Throws<ArgumentException>(() => store.SetBankLoader(folder, null, NoSource, bad));
        Refused(files[0] with { Target = null }, files[1]);
        Refused(files[0] with { Selected = false }, files[1]);
        Refused(files[0] with { Kind = FileKind.Injector }, files[1]);
        Refused(files[0] with { Kind = FileKind.Ue4ssCore, Target = InGame(Ue4ssPaths.Proxy) }, files[1]);
        Refused(files[0] with { Target = InGame(GameFolders.Binaries + "/version.dll") }, files[1]);
        Refused(files[0] with { Target = InGame(RonbankPaths.Log) }, files[1]);
        Refused(files[0], files[1] with { Target = files[0].Target });
        Refused(files[1]);
        Refused();
        Assert.Throws<ArgumentException>(() => store.SetLoader(folder, null, NoSource, files));
        Assert.Equal(Dll("old"), File.ReadAllText(Path.Combine(RonbankDir, "dsound.dll")));
        Assert.Equal([InGame(RonbankPaths.Dll)], store.SetBankLoader(folder, null, NoSource, [files[0]]).Files.Select(f => f.Target));
    }

    [Theory]
    [InlineData("bank-loader:old-parked", false)]
    [InlineData("bank-loader:new-in-place", true)]
    [InlineData("write:temp-written:library.json", true)]
    [InlineData("bank-loader:library-saved", true)]
    public void A_crash_while_changing_ronbank_leaves_the_old_or_the_new_copy_complete(string step, bool expectNew)
    {
        var store = Open();
        var mod = Add(store, "ronbank");
        var ue4ss = SetUe4ss(store);
        SetRonbank(store, "0.1.0");
        var (folder, files) = StageRonbank(store, "0.1.1-build");
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(() => store.SetBankLoader(folder, "0.1.1-build", NoSource, files));
        store.Dispose();

        var again = Open();
        var ronbank = again.BankLoader!;
        Assert.Equal(expectNew ? "0.1.1-build" : "0.1.0", ronbank.Version);
        Assert.Equal(Dll(ronbank.Version!), File.ReadAllText(again.GetSourcePath(ronbank, ronbank.Files[0])));
        Assert.Equal(3, Directory.GetFiles(RonbankDir).Length);
        Assert.False(Directory.Exists(Parked));
        Assert.Equal(step != "bank-loader:library-saved", again.LoadWarnings.Any(w => w.Contains("更换 ronbank") && w.Contains("中断")));
        Assert.True(IsComplete(again, again.Loader!) && IsComplete(again, mod));
        Assert.Equal(ue4ss.Files, again.Loader!.Files);
        Assert.Empty(Open().LoadWarnings);
    }

    [Theory]
    [InlineData("bank-loader:old-parked", false)]
    [InlineData("bank-loader:new-in-place", true)]
    [InlineData("write:temp-written:library.json", true)]
    [InlineData("bank-loader:library-saved", true)]
    public void A_crash_while_adding_ronbank_for_the_first_time_leaves_all_or_nothing(string step, bool expectNew)
    {
        var store = Open();
        var (folder, files) = StageRonbank(store, "0.1.0");
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(() => store.SetBankLoader(folder, "0.1.0", NoSource, files));
        store.Dispose();
        var again = Open();
        Assert.Equal(expectNew, again.BankLoader is { } ronbank && IsComplete(again, ronbank));
        Assert.Equal(expectNew, Directory.Exists(RonbankDir));
        Assert.Empty(Open().LoadWarnings);
    }

    [Theory]
    [InlineData("write:temp-written:library.json")]
    [InlineData("io:swap:library.json")]
    public void When_saving_fails_the_old_copy_is_back_and_the_new_one_can_be_tried_again(string failing)
    {
        var store = Open();
        var old = SetRonbank(store, "old");
        var (folder, files) = StageRonbank(store, "new");
        store.Fault = step => { if (step == failing) throw new IOException("disk full"); };
        Assert.Throws<IOException>(() => store.SetBankLoader(folder, "new", NoSource, files));
        Assert.Throws<IOException>(store.RemoveBankLoader);
        store.Fault = null;
        Assert.Same(old, store.BankLoader);
        Assert.Equal(Dll("old"), File.ReadAllText(store.GetSourcePath(old, old.Files[0])));
        Assert.Equal("new", store.SetBankLoader(folder, "new", NoSource, files).Version);
        Assert.Empty(Open().LoadWarnings);
    }

    [Theory]
    [InlineData("bank-loader-remove:trashed")]
    [InlineData("bank-loader-remove:library-saved")]
    public void A_crash_while_removing_ronbank_brings_nothing_back(string step)
    {
        var store = Open();
        SetUe4ss(store);
        SetRonbank(store, "0.1.0");
        CrashAt(store, step);
        Assert.Throws<SimulatedCrash>(store.RemoveBankLoader);
        store.Dispose();
        var again = Open();
        Assert.False(Directory.Exists(RonbankDir));
        Assert.True(IsComplete(again, again.Loader!));
        again.RemoveBankLoader();
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void Ronbank_is_found_again_when_library_json_is_lost_damaged_or_was_saved_by_an_older_program()
    {
        var store = Open();
        var mod = Add(store, "ronbank");
        var ue4ss = SetUe4ss(store);
        var ronbank = SetRonbank(store, "0.1.0");
        store.Dispose();

        void Check(Action damage)
        {
            damage();
            var again = Open();
            Assert.Equal(ronbank.Files, again.BankLoader!.Files);
            Assert.Equal(ue4ss.Files, again.Loader!.Files);
            Assert.Equal([mod.Id], again.Mods.Select(m => m.Id));
            Assert.Contains(again.LoadWarnings, w => w.Contains("找回库里的 ronbank"));
            again.Dispose();
            Assert.Empty(Open().LoadWarnings);
        }
        Check(LoseLibraryJson);
        Check(() => { File.WriteAllText(Data("library.json"), "{"); File.WriteAllText(Data("library.json.bak"), "{"); });
        Check(() => Rewrite(Data("library.json"), json => json.AsObject().Remove("bankLoader")));
        Check(() => Rewrite(Data("library.json"), json => json["bankLoader"]!["id"] = IModStore.LoaderId));
        Check(() => Rewrite(Data("library.json"), json => json["bankLoader"]!["files"]![0]!["target"] = GameFolders.Binaries + "/version.dll")); // without the dll the entry is of no use
    }

    [Fact]
    public void The_folders_of_the_two_loaders_are_not_mixed_up()
    {
        var store = Open();
        SetUe4ss(store);
        SetRonbank(store, "0.1.0");
        store.Dispose();
        LoseLibraryJson();
        File.Copy(Path.Combine(LibraryDir, "ue4ss", StoreFormat.ModMetaFileName), RonbankMeta, overwrite: true);
        Directory.CreateDirectory(Path.Combine(ModsDir, "copy"));
        File.Copy(Path.Combine(LibraryDir, "ue4ss", StoreFormat.ModMetaFileName), Path.Combine(ModsDir, "copy", StoreFormat.ModMetaFileName));
        var again = Open();
        Assert.NotNull(again.Loader);
        Assert.Null(again.BankLoader);
        Assert.Empty(again.Mods);
        Assert.Contains(again.LoadWarnings, w => w.Contains("ronbank 的压缩包"));
        Assert.True(File.Exists(Path.Combine(RonbankDir, "dsound.dll")));
        SetRonbank(again, "0.1.0");
        Assert.True(IsComplete(again, again.BankLoader!));
    }

    [Fact]
    public void A_mod_never_installs_ronbank_itself()
    {
        var store = Open();
        var (folder, files) = StageRonbank(store, "x");
        Assert.Contains("ronbank", Assert.Throws<ArgumentException>(() => store.AddMod(folder, "Fake", null, NoSource, files, true)).Message);
        var mod = AddSoundMod(store);
        Assert.Throws<ArgumentException>(() => store.UpdateMod(mod with { Files = [.. mod.Files, files[0]] }));
        Assert.Throws<ArgumentException>(() => store.ReplaceMod(mod.Id, folder, null, NoSource, files));
        store.Dispose();

        // Typed into the file by hand.
        Rewrite(Data("library.json"), json =>
        {
            var dll = json["mods"]![0]!["files"]![1]!;
            (dll["kind"], dll["targetRoot"], dll["target"], dll["selected"]) = ("BankLoader", "Game", RonbankPaths.Dll, true);
        });
        Assert.Equal(mod.Files, Assert.Single(Open().Mods).Files);
    }

    [Fact]
    public void Ronbank_files_left_out_of_a_mod_are_recorded_in_a_way_that_0_6_0_understands()
    {
        var store = Open();
        var mod = AddSoundMod(store);
        store.Dispose();
        foreach (var entry in new[] { JsonNode.Parse(File.ReadAllText(Data("library.json")))!["mods"]![0]!, JsonNode.Parse(File.ReadAllText(MetaOf(mod)))!["mod"]! })
        {
            // A kind it does not know would make 0.6.0 drop the file from the record. It keeps "loader" as an unknown field.
            Assert.Equal(["FmodBank", "Injector", "Injector", "Injector"], entry["files"]!.AsArray().Select(f => f!["kind"]!.GetValue<string>()));
            Assert.Equal([null, "ronbank", "ronbank", null], entry["files"]!.AsArray().Select(f => f!["loader"]?.GetValue<string>()));
        }
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        Assert.Equal(mod.Files, Assert.Single(again.Mods).Files);
        again.Dispose();
        LoseLibraryJson();
        Assert.Equal(mod.Files, Assert.Single(Open().Mods).Files);
    }

    [Fact]
    public void Ronbank_stays_known_while_the_library_is_away_and_nothing_is_written()
    {
        var store = Open();
        SetRonbank(store, "0.1.0"); // alone it has to keep the library from being replaced by an empty one
        store.Dispose();
        Directory.Move(LibraryDir, LibraryDir + "-away");

        var away = Open();
        Assert.Equal("0.1.0", away.BankLoader!.Version);
        Assert.Throws<InvalidOperationException>(away.RemoveBankLoader);
        Assert.Throws<InvalidOperationException>(() => away.SetBankLoader("x", null, NoSource, []));
        Assert.False(Directory.Exists(LibraryDir));
        away.Dispose();

        Directory.Move(LibraryDir + "-away", LibraryDir);
        var back = Open();
        Assert.Empty(back.LoadWarnings);
        Assert.True(IsComplete(back, back.BankLoader!));
    }

    [Fact]
    public void A_ronbank_folder_that_is_gone_is_said_and_a_new_copy_can_be_put_in()
    {
        var store = Open();
        SetRonbank(store, "0.1.0");
        store.Dispose();
        Directory.Delete(RonbankDir, recursive: true);
        var again = Open();
        Assert.Contains(again.LoadWarnings, w => w.Contains(RonbankDir) && w.Contains("找不到"));
        Assert.True(IsComplete(again, SetRonbank(again, "0.1.0")));
        Assert.Empty(Open().LoadWarnings);
    }

    [Theory]
    [InlineData("ronbank")]
    [InlineData("ronbank-replaced")]
    public void A_folder_that_is_a_link_is_neither_used_nor_deleted_through(string name)
    {
        var store = Open();
        SetUe4ss(store);
        SetRonbank(store, "0.1.0");
        var outside = Path.Combine(Root, "outside");
        var link = Path.Combine(LibraryDir, name);
        if (Directory.Exists(link)) Directory.Move(link, outside);
        else { Directory.CreateDirectory(outside); File.WriteAllText(Path.Combine(outside, "precious.txt"), "keep"); }
        var before = Directory.GetFiles(outside);
        Directory.CreateSymbolicLink(link, outside);
        var (folder, files) = StageRonbank(store, "new");
        Assert.Throws<InvalidOperationException>(() => store.SetBankLoader(folder, null, NoSource, files));
        Assert.Throws<InvalidOperationException>(store.RemoveBankLoader);
        store.Dispose();
        var again = Open();
        // The good copy is of use whatever lies beside it.
        if (name == "ronbank") Assert.Contains(again.LoadWarnings, w => w.Contains("链接"));
        else Assert.True(IsComplete(again, again.BankLoader!));
        Assert.Equal(name == "ronbank", again.BankLoader is null);
        Assert.NotNull(again.Loader);
        Assert.Equal(before, Directory.GetFiles(outside));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ronbank_comes_along_when_the_library_moves_also_in_the_middle_of_a_change(bool copy)
    {
        var store = Open();
        SetRonbank(store, "0.1.0");
        var elsewhere = Path.Combine(Root, "elsewhere", "Library");
        Assert.Contains("ronbank", Assert.Throws<InvalidOperationException>(() => store.SaveSettings(store.Settings with { LibraryRoot = elsewhere })).Message);

        store.AlwaysCopy = copy;
        store.MoveLibrary(elsewhere, null, TestContext.Current.CancellationToken);
        Assert.False(Directory.Exists(LibraryDir));
        Assert.True(IsComplete(store, store.BankLoader!));
        Assert.StartsWith(elsewhere, store.GetSourcePath(store.BankLoader!, store.BankLoader!.Files[0]));

        // The change was interrupted, then the library was carried to another place.
        var (folder, files) = StageRonbank(store, "new");
        CrashAt(store, "bank-loader:old-parked");
        Assert.Throws<SimulatedCrash>(() => store.SetBankLoader(folder, "new", NoSource, files));
        store.Dispose();
        Directory.Move(elsewhere, LibraryDir);
        var again = Open();
        again.SaveSettings(again.Settings with { LibraryRoot = LibraryDir });
        Assert.Equal("0.1.0", again.BankLoader!.Version);
        Assert.True(IsComplete(again, again.BankLoader));
        Assert.Empty(Open().LoadWarnings);
    }

    [Fact]
    public void Updating_a_mod_that_is_called_ronbank_and_ronbank_itself_do_not_get_in_each_others_way()
    {
        var store = Open();
        var mod = Add(store, "ronbank");
        SetRonbank(store, "0.1.0");
        var (modFolder, modFiles) = Stage(store, ("a.pak", "new-pak-data"));
        CrashAt(store, "replace:old-parked");
        Assert.Throws<SimulatedCrash>(() => store.ReplaceMod(mod.Id, modFolder, "2.0", NoSource, modFiles));
        var (folder, files) = StageRonbank(store, "new");
        CrashAt(store, "bank-loader:old-parked");
        Assert.Throws<SimulatedCrash>(() => store.SetBankLoader(folder, "new", NoSource, files));
        store.Dispose();

        var again = Open();
        Assert.True(IsComplete(again, mod));
        Assert.Equal("1.0", Assert.Single(again.Mods).Version);
        Assert.Equal("0.1.0", again.BankLoader!.Version);
        Assert.True(IsComplete(again, again.BankLoader));
    }
}
