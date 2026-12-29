using System.Text;
using System.Text.RegularExpressions;

namespace RonMods.EndToEnd.Tests;

public sealed partial class ZipExportScenarios(ITestOutputHelper output)
{
    [Theory(DisplayName = "坏了的话：把一个 mod 导出成 zip 发给朋友，朋友导入后装出来的文件和我的不一样")]
    [InlineData("flashlight")]
    [InlineData("vest")]
    [InlineData("weapons")]
    [InlineData("voice-judge")]
    [InlineData("voice-loose")]
    [InlineData("gunsounds-b")]
    [InlineData("menu")]
    [InlineData("map")]
    [InlineData("map-evil")]
    [InlineData("modbanks")]
    [InlineData("ue4ss")]
    [InlineData("logicmods")]
    [InlineData("scripts")]
    [InlineData("mixed")]
    [InlineData("chinese")]
    [InlineData("chinese-gbk")]
    public async Task Imported_again_it_installs_the_same_files(string archive)
    {
        await using var mine = await World.CreateAsync(scenario: "zip-mine-" + archive);
        await using var friends = await World.CreateAsync(scenario: "zip-friend-" + archive);
        foreach (var world in new[] { mine, friends }) await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await mine.ImportAsync(archive);
        await mine.Manager.SetNotesAsync(mod.Id, "只给自己看的备注");
        await mine.EnableAsync(mod);
        await mine.ApplyAsync();

        var plan = mine.Manager.PlanModExport(mod.Id);
        Assert.EndsWith(".zip", plan.FileName);
        var zip = Path.Combine(friends.Sandbox.Root, plan.FileName);
        var before = mine.Snapshot();
        await World.Within(mine.Manager.ExportModAsync(mod.Id, plan.CurrentLanguage, zip, null, World.Ct), "ExportModAsync");
        mine.AssertUnchangedSince(before, "exporting a mod");
        var entries = GroupScenarios.ReadZip(zip);
        output.WriteLine(string.Join('\n', entries.Select(e => e.Name)));
        Assert.All(entries, e => Assert.False(Encoding.UTF8.GetString(e.Data).Contains("只给自己看的备注", StringComparison.Ordinal)));
        Assert.DoesNotContain(entries, e => e.Name.Contains("MetaGameProfile") || e.Name.Contains("UE4SS.dll") || e.Name.Contains("dwmapi.dll"));
        // Only a mod that brings settings hands them on.
        Assert.Equal(archive == "ue4ss" ? 1 : 0, entries.Count(e => e.Name.Contains("UE4SS-settings.ini")));

        await using (var session = await friends.Manager.BeginImportAsync([zip], World.Ct))
        {
            Assert.DoesNotContain(session.Analysis.Issues, i => i.Severity == IssueSeverity.Blocking);
            Assert.Empty(session.Analysis.VoiceQuestions);
            Assert.Equal(mod.Source.NexusModId, session.Analysis.Source.NexusModId);
            var choices = ImportChoices.Defaults(session.Analysis) with
            {
                SelectedOptions = session.Analysis.Variants.ToDictionary(v => v.Id, v => (IReadOnlySet<string>)v.Options.Select(o => o.Id).ToHashSet()),
            };
            var copy = await friends.Manager.CommitImportAsync(session, choices, replaceModId: null, null, World.Ct);
            await friends.EnableAsync(copy);
        }
        await friends.ApplyAsync();
        var here = Installed(mine);
        var there = Installed(friends);
        Assert.Equal(here.Keys.Order(StringComparer.Ordinal), there.Keys.Order(StringComparer.Ordinal));
        foreach (var (key, bytes) in here) Assert.True(bytes.AsSpan().SequenceEqual(there[key]), $"{key} differs between the two players.");

        // Unpacked by hand over a game, everything except the map cache and the texts lies where the game looks for it.
        foreach (var (name, data) in entries.Where(e => e.Name.StartsWith("ReadyOrNot/", StringComparison.Ordinal)))
            Assert.True(here.Values.Any(v => v.AsSpan().SequenceEqual(data)) || data.Length == 0, $"{name} is in the zip but not in the game.");
        await friends.RestoreAsync();
        await mine.RestoreAsync();
        friends.AssertNothingElseWasTouched();
        mine.AssertNothingElseWasTouched();
    }

    /// <summary>What "export as zip" gives: the archive that was imported, whatever of it is installed.</summary>
    [Theory(DisplayName = "坏了的话：导出的 zip 和当初导入的压缩包不一样，少了没装的语言、版本或说明")]
    [InlineData("flashlight")]
    [InlineData("vest")]
    [InlineData("weapons")]
    [InlineData("voice-judge")]
    [InlineData("voice-loose")]
    [InlineData("gunsounds-b")]
    [InlineData("map")]
    [InlineData("map-evil")]
    [InlineData("modbanks")]
    [InlineData("ue4ss")]
    [InlineData("logicmods")]
    [InlineData("scripts")]
    [InlineData("mixed")]
    [InlineData("chinese")]
    public async Task The_whole_zip_is_the_archive_that_was_imported(string key)
    {
        await using var world = await World.CreateAsync(scenario: "whole-" + key);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var archive = GroupScenarios.ReadZip(world.Sandbox.ArchivePath(key)).Where(e => !e.Name.EndsWith('/')).ToDictionary(e => e.Name, e => e.Data, StringComparer.Ordinal);
        var mod = await world.ImportAsync(key);
        // Neither what is installed nor what the player put beside it changes what the author packed.
        await world.DisableAsync(mod);
        File.WriteAllText(Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, "my own notes.txt"), "mine");
        var plan = world.Manager.PlanModExport(mod.Id);
        Assert.Equal(0, plan.Whole!.Missing);
        var zip = Path.Combine(world.Sandbox.Root, "whole.zip");
        await World.Within(world.Manager.ExportWholeModAsync(mod.Id, zip, null, World.Ct), "ExportWholeModAsync");
        var entries = GroupScenarios.ReadZip(zip).ToDictionary(e => e.Name, e => e.Data, StringComparer.Ordinal);
        Assert.Equal(archive.Keys.Order(StringComparer.Ordinal), entries.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, data) in archive) Assert.True(data.AsSpan().SequenceEqual(entries[name]), $"{name} is not what was imported.");
        Assert.Equal(entries.Count, plan.Whole.Files);
    }

    [Fact(DisplayName = "坏了的话：两种语言的补丁只能导出正在用的那种；或者旧版本没存的文件缺了也不说")]
    public async Task A_patch_with_two_languages_comes_out_with_both()
    {
        await using var world = await World.CreateAsync();
        ArchiveEntry Pak(string path, int seed) => new ModArchiveCatalog.Builder(path, seed).Pak(path, ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/{seed}.uasset"], 1500);
        var archive = new ModArchive("Red One V10.1 Update Pack.zip", "red", "", [Pak("Char/pakchunk99-RedCharRuntime_114_P.pak", 1), Pak("VoiceCN/pakchunk99-RedVoiceCN_1_P.pak", 2), Pak("VoiceJP/pakchunk99-RedVoiceJP_1_P.pak", 3), new("更新说明.txt", Encoding.UTF8.GetBytes("read"), null, Place.NotInstalled)]);
        var path = Path.Combine(world.Sandbox.Root, archive.FileName);
        FileTools.Write(path, archive.ToZip());
        ModPackage mod;
        await using (var session = await world.Manager.BeginImportAsync([path], World.Ct))
            mod = await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), (Guid?)null, null, World.Ct);
        var zip = Path.Combine(world.Sandbox.Root, "out.zip");
        await World.Within(world.Manager.ExportWholeModAsync(mod.Id, zip, null, World.Ct), "ExportWholeModAsync");
        Assert.Equal(archive.Entries.Select(e => e.Path).Order(StringComparer.Ordinal), GroupScenarios.ReadZip(zip).Select(e => e.Name).Order(StringComparer.Ordinal));

        // As a version that did not keep everything left it.
        File.Delete(Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, "更新说明.txt"));
        Assert.Equal((3, 1), (world.Manager.PlanModExport(mod.Id).Whole!.Files, world.Manager.PlanModExport(mod.Id).Whole!.Missing));
        await World.Within(world.Manager.ExportWholeModAsync(mod.Id, zip, null, World.Ct), "ExportWholeModAsync");
        Assert.Equal(3, GroupScenarios.ReadZip(zip).Count());
    }

    /// <summary>As in <see cref="GroupScenarios"/>: without the names of the ordered folders.</summary>
    private static Dictionary<string, byte[]> Installed(World world) =>
        world.Snapshot().Files.Values
            .Where(f => world.Baseline.Find(f.Key) is not { } original || !original.SameBytes(f.Bytes))
            .ToDictionary(f => OrderedFolder().Replace(f.Key, "~mods/*/"), f => f.Bytes, StringComparer.Ordinal);

    [GeneratedRegex("~mods/[0-9]{4}-[^/]+/")]
    private static partial Regex OrderedFolder();
}
