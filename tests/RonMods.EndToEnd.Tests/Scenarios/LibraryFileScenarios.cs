using System.Text;
using System.Text.Json.Nodes;

namespace RonMods.EndToEnd.Tests;

/// <summary>Files the player puts into the folder of a mod in the library, and settings an older version kept: neither is deleted without a yes.</summary>
public sealed class LibraryFileScenarios
{
    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>Without an enabled.txt, so that we make one; with something a Mac left, and a program that is never installed.</summary>
    private static ModArchive Archive(string version = "1-0") => new("regen", $"Regen-9528-{version}-1797480690.zip", "",
    [
        new("Regen/Scripts/main.lua", Text($"print('{version}')"), FileKind.Ue4ssMod, Place.GameFile), new("Regen/settings.txt", Text("speed=1"), FileKind.Ue4ssMod, Place.GameFile),
        new("__MACOSX/Regen/._settings.txt", Text("mac"), null, Place.NotInstalled), new("Install.exe", Text("MZ"), null, Place.NotInstalled), new("readme.txt", Text("Read this first."), null, Place.NotInstalled),
    ]);

    private static string InLibrary(World world, ModPackage mod, string path) => Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, path);
    private static string InGame(World world, string path) => world.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/Regen/{path}");
    private static TreeSnapshot Everything(World world) => TreeSnapshot.Capture(("game", world.Sandbox.GameRoot), ("save", world.Sandbox.LocalAppData), ("library", Path.Combine(world.Sandbox.LibraryRoot, "mods")));

    private static async Task<ModPackage> ImportAsync(World world, ModArchive archive, Guid? replace = null, params string[] agreed)
    {
        var download = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(download, archive.ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([download], World.Ct), "BeginImportAsync");
        return await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { AddedFilesToDelete = agreed }, replace, null, World.Ct), "CommitImportAsync");
    }

    private static async Task<ModPackage> InstallAsync(World world)
    {
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await ImportAsync(world, Archive());
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.True(File.Exists(InGame(world, "enabled.txt")));
        return world.Row(mod).Mod;
    }

    private static Task RemoveAsync(World world, ModPackage mod, params string[] agreed) =>
        World.Within(world.Manager.RemoveModAsync(mod.Id, agreed, World.Ct), "RemoveModAsync");

    [Theory(DisplayName = "坏了的话：你自己放进 mod 库的文件，没有问过你就随着移除或更新一起删了，或者把程序自己放的当成你的")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Files_put_into_the_library_are_named_and_kept_until_the_player_agrees(bool update)
    {
        await using var world = await World.CreateAsync(scenario: $"library-files-{update}");
        var mod = await InstallAsync(world);
        Assert.Contains(mod.Files, f => f.Generated);
        File.WriteAllText(InLibrary(world, mod, "readme.txt"), "changed by the player");
        await world.RestartAppAsync();
        Assert.Empty(await world.Manager.ListAddedFilesAsync(mod.Id, World.Ct));

        FileTools.Write(InLibrary(world, mod, "Regen/mine.txt"), Text("MINE"));
        Assert.Equal(["Regen/mine.txt"], await world.Manager.ListAddedFilesAsync(mod.Id, World.Ct));
        FileTools.Write(InLibrary(world, mod, "late.txt"), Text("LATE"));
        var before = Everything(world);
        Task Act(params string[] agreed) => update ? ImportAsync(world, Archive("2-0"), mod.Id, agreed) : RemoveAsync(world, mod, agreed);

        // Not asked, or one more since the question: not a single file is touched, in the library or in the game.
        foreach (var agreed in new string[][] { [], ["Regen/mine.txt"] })
        {
            var error = await Assert.ThrowsAsync<ManagerException>(() => Act(agreed));
            Assert.Contains("late.txt", error.Message);
            Assert.Contains("什么都没有改动", error.Message);
            Assert.Empty(Everything(world).DifferencesFrom(before));
            Assert.True(world.Row(mod) is { Enabled: true, Applied: true });
        }
        if (!update) await Assert.ThrowsAsync<ManagerException>(() => world.Manager.RemoveModAsync(mod.Id, World.Ct));

        await Act("Regen/mine.txt", "late.txt");
        Assert.False(File.Exists(InLibrary(world, mod, "late.txt")));
        Assert.Equal(update, world.State.Mods.Any(m => m.Mod.Id == mod.Id));
        if (update) Assert.Empty(await world.Manager.ListAddedFilesAsync(mod.Id, World.Ct));
        else Assert.False(Directory.Exists(InLibrary(world, mod, "")));
    }

    [Fact(DisplayName = "坏了的话：从 1.2.0 升级来的 mod，库里程序自己存的文件被当成你放的来问")]
    public async Task A_mod_from_an_older_version_has_no_files_of_the_player()
    {
        await using var world = await World.CreateAsync();
        var mod = await InstallAsync(world);
        await world.CloseAppAsync();
        // Up to 1.2.0 only what is installed was unpacked. The record named the rest, but not what a Mac left.
        foreach (var path in new[] { "readme.txt", "Install.exe", "__MACOSX/Regen/._settings.txt" }) File.Delete(InLibrary(world, mod, path));
        foreach (var path in new[] { Path.Combine(world.Sandbox.DataRoot, "library.json"), InLibrary(world, mod, "ronmods-mod.json") })
        {
            var json = JsonNode.Parse(File.ReadAllText(path))!;
            var entries = json["mods"] is JsonArray all ? all.Select(m => m!.AsObject()) : [json["mod"]!.AsObject()];
            Assert.True(entries.Single(m => (Guid?)m["id"] == mod.Id).Remove("otherFiles"));
            File.WriteAllText(path, json.ToJsonString());
        }
        await world.OpenAppAsync();
        Assert.Empty(await world.Manager.ListAddedFilesAsync(mod.Id, World.Ct));
        await ImportAsync(world, Archive("2-0"), mod.Id);
        await RemoveAsync(world, mod);
        Assert.False(Directory.Exists(InLibrary(world, mod, "")));
    }

    [Theory(DisplayName = "坏了的话：移除后留下 1.2.0 收起来的设置，或者动了游戏里别人的文件")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Settings_that_1_2_0_kept_go_with_the_mod(bool usedAgainSince)
    {
        await using var world = await World.CreateAsync(scenario: $"unclear-settings-{usedAgainSince}");
        var neighbour = world.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/ByHand/settings.txt");
        FileTools.Write(neighbour, Text("not of this mod"));
        var mod = await InstallAsync(world);
        File.WriteAllText(InGame(world, "settings.txt"), "speed=9, changed");
        async Task Switch(bool on)
        {
            await world.Manager.SetEnabledAsync([mod.Id], on);
            await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        }
        await Switch(false);
        var kept = Assert.Single(world.State.StoredPlayerFiles, s => s.Folder == "Regen");
        await world.CloseAppAsync();
        var index = Path.Combine(kept.Location, "index.json");
        var notes = JsonNode.Parse(File.ReadAllText(index))!;
        foreach (var file in notes["Files"]!.AsArray()) Assert.True(file!.AsObject().Remove("Found"));
        File.WriteAllText(index, notes.ToJsonString());
        await world.OpenAppAsync();
        if (usedAgainSince)
        {
            await Switch(true);
            Assert.Equal("speed=9, changed", File.ReadAllText(InGame(world, "settings.txt")));
        }

        await RemoveAsync(world, mod);
        var left = Directory.EnumerateFiles(world.Outer, "settings.txt", SearchOption.AllDirectories).Where(f => File.ReadAllText(f) == "speed=9, changed").ToArray();
        Assert.Empty(left);
        Assert.DoesNotContain(world.State.StoredPlayerFiles, s => s.Folder == "Regen");
        Assert.Equal("not of this mod", File.ReadAllText(neighbour));
    }
}
