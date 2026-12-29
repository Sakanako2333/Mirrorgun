using RonMods.Contracts;

namespace RonMods.Library.Tests;

/// <summary>Everything that was in an archive lies in the folder of the mod; files that were left out can be taken into use from there.</summary>
public class AddFilesTests : Sandbox
{
    private static readonly InstallTarget Target = InstallTarget.Create(TargetRoot.Game, Ue4ssPaths.ModsRoot(Ue4ssLayout.New) + "/Foo/s.txt");
    private static readonly ModFile Settings = new("Settings/s.txt", FileKind.Ue4ssMod, Target, 7, true);

    private ModPackage Add(ModStore store, string settings = "speed=1")
    {
        var (folder, files) = Stage(store, ("a.pak", "12345"), ("Settings/s.txt", settings));
        return store.AddMod(folder, "Mod", null, new ModSource("Some Mod.zip", null, null, null, null),
            [.. files.Where(f => f.LibraryPath == "a.pak"), new ModFile("Settings/s.txt", FileKind.Document, null, 7, false)], true);
    }

    [Fact]
    public void What_is_not_in_use_stays_in_the_folder_and_leaves_with_the_mod()
    {
        var store = Open();
        var mod = Add(store);
        store.Dispose();
        var again = Open();
        Assert.Empty(again.LoadWarnings);
        var path = Path.Combine(ModsDir, mod.FolderName, "Settings", "s.txt");
        Assert.Equal("speed=1", File.ReadAllText(path));
        again.RemoveMod(mod.Id);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void It_is_taken_into_use_and_everything_else_stays()
    {
        var store = Open();
        var mod = Add(store);
        var added = store.AddFiles(mod.Id, [Settings]);
        Assert.Equal((mod.Id, mod.FolderName, mod.ImportedAt), (added.Id, added.FolderName, added.ImportedAt));
        foreach (var now in new[] { added, Assert.Single(Open().Mods) })
        {
            var file = now.Files.Single(f => f.LibraryPath == "Settings/s.txt");
            Assert.True(file.Selected && file.Target == Target && file.Sha256 is { Length: 64 });
            Assert.Equal("speed=1", File.ReadAllText(store.GetSourcePath(now, file)));
        }
        // Only what was left out: a file in use is not touched this way.
        Assert.Throws<ArgumentException>(() => store.AddFiles(mod.Id, [new ModFile("a.pak", FileKind.Pak, PakTarget("a.pak"), 5, true)]));
    }

    [Fact]
    public void A_file_that_is_missing_or_another_one_is_not_taken()
    {
        var store = Open();
        var mod = Add(store, "speed=1, and more");
        Assert.Throws<IOException>(() => store.AddFiles(mod.Id, [Settings]));
        File.Delete(Path.Combine(ModsDir, mod.FolderName, "Settings", "s.txt"));
        Assert.Throws<IOException>(() => store.AddFiles(mod.Id, [Settings]));
        Assert.Equal(mod.Files, Assert.Single(store.Mods).Files);
    }
}
