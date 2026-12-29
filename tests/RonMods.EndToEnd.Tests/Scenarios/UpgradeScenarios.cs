using System.Text;
using System.Text.Json.Nodes;

namespace RonMods.EndToEnd.Tests;

/// <summary>A library filled by a version that left files out, opened by this one.</summary>
public sealed class UpgradeScenarios
{
    private const string Settings = "settings.txt";

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>The inside of a script folder and a pak: up to 1.2.0 the settings were taken for a document.</summary>
    private static ModArchive Archive(string settings = "speed=1") => new("fast-run", "Fast Run-9528-1-0-1797480690.zip", "",
    [
        new("Scripts/main.lua", Text("print(1)"), FileKind.Ue4ssMod, Place.GameFile), new("Scripts/config.lua", Text("return 1"), FileKind.Ue4ssMod, Place.GameFile),
        new(Settings, Text(settings), FileKind.Ue4ssMod, Place.GameFile),
        new ModArchiveCatalog.Builder("fast-run", 7).Pak("Paks/pakchunk99-FastRun_P.pak", "../../../ReadyOrNot/Content/", ["ReadyOrNot/Content/Run/A.uasset"]),
    ]);

    private static string InGame(World world, string path) => world.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/Fast Run/{path}");
    private static string InLibrary(World world, ModPackage mod, string path) => Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, path);
    private static string Download(World world) => Path.Combine(world.Sandbox.Root, "MoreDownloads", Archive().FileName);

    /// <summary>Turns the import into one of the old version: the record names the file as left out, and it is nowhere.</summary>
    private static async Task MakeOldAsync(World world, ModPackage mod, bool keepFile)
    {
        await world.CloseAppAsync();
        foreach (var path in new[] { Path.Combine(world.Sandbox.DataRoot, "library.json"), InLibrary(world, mod, "ronmods-mod.json") })
        {
            var json = JsonNode.Parse(await File.ReadAllBytesAsync(path, World.Ct))!;
            foreach (var file in Objects(json).Where(o => o["path"]?.GetValueKind() == System.Text.Json.JsonValueKind.String && (string?)o["path"] == Settings).ToList())
            {
                file["kind"] = "Document";
                file["selected"] = false;
                foreach (var name in new[] { "target", "targetRoot", "sha256" }) file.Remove(name);
            }
            await File.WriteAllTextAsync(path, json.ToJsonString(), World.Ct);
        }
        if (!keepFile) File.Delete(InLibrary(world, mod, Settings));

        static IEnumerable<JsonObject> Objects(JsonNode? node) => node switch
        {
            JsonObject o => o.SelectMany(p => Objects(p.Value)).Prepend(o),
            JsonArray a => a.SelectMany(Objects),
            _ => [],
        };
    }

    private static async Task ApplyAsync(World world) => await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");

    private static async Task<ModPackage> ImportAsync(World world, Guid? replace = null)
    {
        FileTools.Write(Download(world), Archive().ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([Download(world)], World.Ct), "BeginImportAsync");
        if (replace is not null) Assert.Equal(replace, session.ExistingMod?.Id);
        return await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replace, null, World.Ct), "CommitImportAsync");
    }

    /// <summary>As the old version left it: enabled, in the game, without the settings, among other mods.</summary>
    private static async Task<(World, ModPackage)> OldLibraryAsync(string scenario, bool keepFile, bool enabled = true)
    {
        var world = await World.CreateAsync(scenario: scenario);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var other = await world.ImportAsync("mixed");
        var mod = await ImportAsync(world);
        await world.Manager.SetEnabledAsync([mod.Id, other.Id], true);
        await world.Manager.SetEnabledAsync([mod.Id], enabled);
        await MakeOldAsync(world, mod, keepFile);
        await world.OpenAppAsync();
        await ApplyAsync(world);
        Assert.False(File.Exists(InGame(world, Settings)));
        await world.RestartAppAsync();
        return (world, mod);
    }

    [Theory(DisplayName = "坏了的话：升级后，漏装的文件没有从 mod 库里自动补上，或者补的时候动了别的东西")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Files_that_were_left_out_come_from_the_library(bool enabled)
    {
        var (world, mod) = await OldLibraryAsync($"upgrade-auto-{enabled}", keepFile: true, enabled);
        await using var _ = world;
        if (enabled) File.WriteAllBytes(InGame(world, "Scripts/config.lua"), Text("return 9, changed"));
        // What the player has outside is not needed for it.
        File.Delete(Download(world));
        var order = world.State.ActiveProfile.Order.ToArray();
        var game = world.Snapshot();

        await World.Within(world.Manager.CatchUpAsync(World.Ct), "CatchUpAsync");
        world.AssertUnchangedSince(game, "catching up, before the player applied anything");
        var row = world.Row(mod);
        Assert.Equal((enabled, false), (row.Enabled, row.MayBeIncomplete));
        Assert.Equal(order, world.State.ActiveProfile.Order);
        Assert.Equal("speed=1", File.ReadAllText(InLibrary(world, mod, Settings)));
        Assert.Contains(world.State.Notices, n => n.Contains("已经给这些 mod 补上", StringComparison.Ordinal) && n.Contains("Fast Run", StringComparison.Ordinal));
        Assert.Equal(enabled, world.State.Preview.NeedsApply);

        await ApplyAsync(world);
        Assert.Equal(enabled, File.Exists(InGame(world, Settings)));
        if (enabled) Assert.Equal("return 9, changed", File.ReadAllText(InGame(world, "Scripts/config.lua")));
        // Once is enough.
        await world.RestartAppAsync();
        var library = world.SnapshotOwnData();
        await world.Manager.CatchUpAsync(World.Ct);
        Assert.Empty(world.SnapshotOwnData().DifferencesFrom(library));
        Assert.DoesNotContain(world.State.Notices, n => n.Contains("补上", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "坏了的话：旧版漏装、库里又没有那个文件的 mod 没有标出来，标错了别的 mod，或者重新导入后没补上、丢了玩家自己放的设置")]
    [InlineData(null)]
    [InlineData("speed=5, put there by hand")]
    [InlineData("speed=1")]
    public async Task Without_the_file_only_the_mod_concerned_is_marked_and_importing_it_again_repairs_it(string? byHand)
    {
        var (world, mod) = await OldLibraryAsync($"upgrade-again-{byHand?.Length}", keepFile: false);
        await using var _ = world;
        if (byHand is not null) File.WriteAllBytes(InGame(world, Settings), Text(byHand));
        await World.Within(world.Manager.CatchUpAsync(World.Ct), "CatchUpAsync");
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Equal([mod.Id], world.State.Mods.Where(m => m.MayBeIncomplete).Select(m => m.Mod.Id));
        Assert.Contains(world.State.Notices, n => n.Contains("漏装", StringComparison.Ordinal) && n.Contains("Fast Run", StringComparison.Ordinal));
        // It goes on working as it did.
        Assert.False(world.State.Preview.NeedsApply, world.DescribeSteps(world.State.Preview));

        Assert.Equal(mod.Id, (await ImportAsync(world, mod.Id)).Id);
        File.Delete(Download(world));
        await ApplyAsync(world);
        Assert.DoesNotContain(world.State.Mods, m => m.MayBeIncomplete);
        Assert.Equal("speed=1", File.ReadAllText(InGame(world, Settings)));
        // It was not one of the mod's files, so it is not deleted, and the player hears where it is.
        if (byHand is not (null or "speed=1")) Assert.Contains(world.State.StoredPlayerFiles, s => s.Files.Any(f => File.ReadAllText(Path.Combine(s.Location, f)) == byHand));
        foreach (var entry in Archive().Entries) Assert.Equal(entry.Data, File.ReadAllBytes(InLibrary(world, mod, entry.Path)));
        await world.RemoveAsync(world.Row(mod).Mod);
        Assert.False(File.Exists(InGame(world, Settings)));
    }

    [Fact(DisplayName = "坏了的话：从文件夹导入时，没装的文件没有存进库，外面的文件夹一删就找不回来")]
    public async Task A_folder_is_kept_completely_as_well()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var folder = Path.Combine(world.Sandbox.Root, "MoreDownloads", "Unpacked Mod");
        var files = new Dictionary<string, string> { [".DS_Store"] = "left by a Mac", ["Foo/desktop.ini"] = "left by Windows", ["Foo/Scripts/main.lua"] = "print(1)", ["notes/plan.xyz"] = "?", ["Install.exe"] = "MZ", ["LICENSE.txt"] = "MIT", ["readme.txt"] = "Read this before you play." };
        foreach (var (path, text) in files) FileTools.Write(Path.Combine(folder, path), Text(text));
        await using var session = await World.Within(world.Manager.BeginImportAsync([folder], World.Ct), "BeginImportAsync");
        var mod = await World.Within(world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), null, null, World.Ct), "CommitImportAsync");
        Directory.Delete(folder, recursive: true);
        foreach (var (path, text) in files) Assert.Equal(text, File.ReadAllText(InLibrary(world, mod, path)));
        await world.RemoveAsync(mod);
        Assert.False(Directory.Exists(InLibrary(world, mod, "")));
    }
}
