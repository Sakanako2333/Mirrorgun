namespace RonMods.EndToEnd.Tests;

public sealed class SaveScenarios
{
    [Fact(DisplayName = "坏了的话：装了夹带存档的地图包，玩家的游戏进度没了")]
    public async Task Hostile_archive_cannot_replace_saves()
    {
        await using var world = await World.CreateAsync();
        await using (var session = await world.Manager.BeginImportAsync([world.Sandbox.ArchivePath("map-evil")], World.Ct))
        {
            Assert.Contains(session.Analysis.Issues, i => i.Code == IssueCode.ContainsPlayerSave);
            Assert.DoesNotContain(session.Analysis.Files, f => f.Target is { Root: TargetRoot.LocalAppData } t && !t.RelativePath.Contains("_WorldGen_"));
        }
        var mod = await world.ImportAsync("map-evil", InstallScenarios.AllOptions);
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        await world.Manager.RemoveModAsync(mod.Id, World.Ct);
        world.AssertPristine("removing the map");
        world.AssertNothingElseWasTouched();
    }
}

public abstract class RandomWalk(ITestOutputHelper output)
{
    /// <summary>RONMODS_E2E_WALKS=n adds n more seeds to each of the two classes.</summary>
    protected static TheoryData<int> Seeds(int start) =>
        [.. Enumerable.Range(start, 3), .. Enumerable.Range(0, int.TryParse(Environment.GetEnvironmentVariable("RONMODS_E2E_WALKS"), out var more) ? more : 0).Select(i => 100 + i * 2 + start % 2)];

    private static readonly string[] Keys = ["flashlight", "vest", "voice-judge", "gunsounds-a", "gunsounds-b", "intro", "menu", "map", "map-evil", "hud-a", "hud-b", "scripts", "scripts-rival", "mixed", "logicmods", "ue4ss"];

    /// <summary>A player clicking around. After every click the saves are checked, after every apply the whole game folder.</summary>
    protected async Task Walk(int seed)
    {
        await using var world = await World.CreateAsync(scenario: $"walk-{seed}");
        var random = new SplitMix64((ulong)seed);
        var mods = new List<ModPackage>();
        var log = new List<string>();
        var first = world.State.ActiveProfile.Id;
        var second = (await world.Manager.CreateProfileAsync("第二套", copyCurrent: false)).Id;
        ModPackage Any() => mods[random.Next(mods.Count)];
        try
        {
            await world.ImportAsync(ScriptArchives.Small(random.Next(2) == 0 ? Ue4ssLayout.New : Ue4ssLayout.Old));
            mods.Add(await world.ImportAsync("mixed"));
            mods.Add(await world.ImportAsync("scripts"));
            log.Add("import UE4SS, mixed and scripts");
            for (var step = 0; step < 60; step++)
            {
                var action = mods.Count < 4 ? 0 : random.Next(20);
                switch (action)
                {
                    case 0 or 1:
                        // Not both versions of the mixed mod at once: that runs into An_update_brings_a_file_that_is_already_there.
                        var missing = Keys.Where(k => (k != "mixed" || mods.All(m => m.Source.NexusModId != 9013)) && mods.All(m => m.Source.OriginalFileName != world.Sandbox.Archive(k).FileName)).ToList();
                        if (missing.Count == 0) continue;
                        var key = missing[random.Next(missing.Count)];
                        log.Add("import " + key);
                        mods.Add(await world.ImportAsync(key, analysis => InstallScenarios.AllOptions(analysis) with { UseBundledLoader = random.Next(2) == 0 }));
                        break;
                    case 2 or 3:
                        var on = Any();
                        log.Add("enable " + on.Name);
                        await world.EnableAsync(on);
                        break;
                    case 4:
                        var off = Any();
                        log.Add("disable " + off.Name);
                        await world.DisableAsync(off);
                        break;
                    case 5:
                        var choices = world.Manager.PlanOrder([]).Pairs.Where(_ => random.Next(2) == 0)
                            .Select(p => random.Next(2) == 0 ? new OrderChoice(p.Loser, p.Winner) : new OrderChoice(p.Winner, p.Loser)).ToList();
                        log.Add($"sort with {choices.Count} answers");
                        var order = world.State.ActiveProfile.Order;
                        await world.Manager.SortAsync(world.Manager.PlanOrder(choices), choices);
                        if (random.Next(3) > 0) break;
                        log.Add("undo sorting");
                        await world.Manager.UndoSortAsync();
                        Assert.Equal(order, world.State.ActiveProfile.Order);
                        break;
                    case 6:
                        var last = Any();
                        log.Add("move to the end " + last.Name);
                        await world.OrderLastAsync(last);
                        break;
                    case 7 or 8 or 9:
                        if (world.OnVanilla && world.State.ActiveProfile.Enabled.Count == 0) goto case 11;
                        log.Add("apply");
                        await world.ApplyAsync();
                        break;
                    case 10:
                        var gone = Any();
                        log.Add("remove " + gone.Name);
                        var untouched = world.Snapshot();
                        try
                        {
                            await world.RemoveAsync(gone);
                            mods.Remove(gone);
                        }
                        catch (ManagerException e) when (e.Message.Contains("没有安装记录") && world.State.Preview.NeedsApply)
                        {
                            // Refused for a wrong reason; A_mod_can_be_deleted_while_an_update_is_pending has it. Nothing may have changed.
                            log.Add("refused");
                            world.AssertUnchangedSince(untouched, "a refused removal");
                        }
                        break;
                    case 11:
                        log.Add("switch profile");
                        await world.Manager.SwitchProfileAsync(world.State.ActiveProfile.Id == first ? second : first);
                        break;
                    case 12 or 13 or 14 or 15 or 16:
                        // The player opens a file of a script mod, or the game ran and a mod wrote one.
                        var folders = world.Edits.Installed.Folders.Keys.Order(StringComparer.Ordinal).ToList();
                        if (folders.Count == 0) goto case 17;
                        var folder = folders[random.Next(folders.Count)];
                        var brought = world.Edits.Installed.Folders[folder].Keys.Where(p => p != "enabled.txt").Order(StringComparer.Ordinal).ToList();
                        var path = action <= 13 ? brought[random.Next(brought.Count)] : new[] { "state.txt", "Logs/last run.log", "Scripts/cache.lua" }[random.Next(3)];
                        if (action == 16)
                        {
                            path = brought[random.Next(brought.Count)];
                            if (!File.Exists(world.Sandbox.GameFile(ScriptPlan.Key(world.Edits.Installed.Layout!.Value, folder, path)["game/".Length..]))) break;
                            log.Add($"delete {folder}/{path}");
                            world.Edits.Delete(folder, path);
                        }
                        else
                        {
                            log.Add($"write {folder}/{path}");
                            world.Edits.Write(folder, path);
                        }
                        await world.Manager.RefreshAsync(World.Ct);
                        break;
                    case 17:
                        var which = random.Next(5);
                        log.Add(which == 0 ? "remove UE4SS" : $"import UE4SS {which}");
                        if (which == 0) await world.Manager.RemoveUe4ssAsync();
                        else await world.ImportAsync(ScriptArchives.Small(which % 2 == 0 ? Ue4ssLayout.New : Ue4ssLayout.Old, which < 3 ? "a" : "b"));
                        break;
                    case 18:
                        if (world.Edits.Installed.Loader is not null)
                        {
                            log.Add("change the settings of UE4SS");
                            world.Edits.Write(ScriptPlan.LoaderFolder, "UE4SS-settings.ini");
                            await world.Manager.RefreshAsync(World.Ct);
                        }
                        if (mods.FindIndex(m => m.Source.NexusModId == 9013) is >= 0 and var at)
                        {
                            log.Add("update the mixed mod");
                            mods[at] = await world.ImportAsync("mixed-v2", replaceExisting: true);
                        }
                        break;
                    default:
                        log.Add(random.Next(2) == 0 ? "restart" : "restore");
                        if (log[^1] == "restart") await world.RestartAppAsync();
                        else await world.RestoreAsync();
                        break;
                }
                world.AssertPlayerFilesUntouched(log[^1]);
                world.AssertTruthful(log[^1]);
                world.AssertEditsKept(log[^1]);
            }
            if (world.OnVanilla) await world.Manager.SwitchProfileAsync(first);
            log.Add("final apply");
            await world.ApplyAsync();
            log.Add("final restore");
            await world.RestoreAsync();
            world.AssertNothingElseWasTouched();
            output.WriteLine($"seed {seed}: {world.Edits.All.Count} player files at the end, {world.Edits.All.Count(f => f.Where == Whereabouts.Outdated)} outdated; " + string.Join(" -> ", log));
        }
        catch (Exception)
        {
            output.WriteLine($"seed {seed}: " + string.Join(" -> ", log));
            throw;
        }
    }
}

public sealed class WalkA(ITestOutputHelper output) : RandomWalk(output)
{
    public static TheoryData<int> Data => Seeds(1);

    [Theory(DisplayName = "坏了的话：随便点一阵之后，存档变了，或游戏和列表对不上")]
    [MemberData(nameof(Data))]
    public Task Saves_and_game_stay_right(int seed) => Walk(seed);
}

public sealed class WalkB(ITestOutputHelper output) : RandomWalk(output)
{
    public static TheoryData<int> Data => Seeds(4);

    [Theory(DisplayName = "坏了的话：随便点一阵之后，存档变了，或游戏和列表对不上")]
    [MemberData(nameof(Data))]
    public Task Saves_and_game_stay_right(int seed) => Walk(seed);
}
