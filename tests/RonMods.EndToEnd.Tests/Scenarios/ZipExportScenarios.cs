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

    /// <summary>As in <see cref="GroupScenarios"/>: without the names of the ordered folders.</summary>
    private static Dictionary<string, byte[]> Installed(World world) =>
        world.Snapshot().Files.Values
            .Where(f => world.Baseline.Find(f.Key) is not { } original || !original.SameBytes(f.Bytes))
            .ToDictionary(f => OrderedFolder().Replace(f.Key, "~mods/*/"), f => f.Bytes, StringComparer.Ordinal);

    [GeneratedRegex("~mods/[0-9]{4}-[^/]+/")]
    private static partial Regex OrderedFolder();
}
