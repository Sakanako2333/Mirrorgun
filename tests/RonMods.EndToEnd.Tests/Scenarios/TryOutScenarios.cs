namespace RonMods.EndToEnd.Tests;

/// <summary>What tools/try-out/步骤.txt tells the tester to expect has to be what the program shows.</summary>
public sealed class TryOutScenarios
{
    private static string Scenes([System.Runtime.CompilerServices.CallerMemberName] string scenario = "")
    {
        var folder = Path.Combine(TestRun.NewFolder(scenario), "scenes");
        Assert.Equal(0, TryOut.Run([TryOut.Switch, folder]));
        return folder;
    }

    private static async Task<IModManager> OpenAsync(string scene)
    {
        var sandbox = GameSandbox.Open(scene);
        var manager = Composition.Compose(sandbox, new SandboxPaths(sandbox, onlyInside: sandbox.Root)).Manager;
        await World.Within(manager.StartAsync(World.Ct), "StartAsync");
        if (manager.State!.Game is null) await manager.SetGameFolderAsync(sandbox.GameRoot);
        return manager;
    }

    [Fact(DisplayName = "坏了的话：沙箱的说明和程序里看到的不一样，试的人分不清是不是出了问题")]
    public async Task The_scene_with_mods_put_in_by_hand()
    {
        var scene = Path.Combine(Scenes(), "1-手动放的");
        var manager = await OpenAsync(scene);
        await using (var session = await manager.BeginImportAsync([Path.Combine(scene, "Downloads", "干净界面.zip")], World.Ct))
            await manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), (Guid?)null, null, World.Ct);
        var plan = await World.Within(manager.PlanTakeOverAsync(null, World.Ct), "PlanTakeOverAsync");
        Assert.Equal((11, 3), (plan.Mods.Count(m => m.Kind == HandPlacedKind.Pak), plan.Mods.Count(m => m.Kind == HandPlacedKind.Script)));
        Assert.Equal(["CleanHUD"], plan.Mods.Where(m => m.SameAs is not null).Select(m => m.Name));
        Assert.Equal(["OldGamepadFix", "QuietSteps"], plan.Mods.Where(m => m.IsOff).Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(plan.Mods, m => m.Place.Contains("mod.io") || m.Place.Contains("version") || m.Place.Contains("VO_MOD") || m.Place.Contains("notes"));

        // The list for the check names every file once, and everything that may be taken over is called a mod there.
        var list = (await File.ReadAllLinesAsync(scene + ".txt", World.Ct)).Where(l => l.Length > 0).Select(l => l.Split('\t')).ToDictionary(p => p[2], p => p[0]);
        var game = Path.GetRelativePath(scene, GameSandbox.Open(scene).GameRoot).Replace('/', '\\') + "\\";
        Assert.All(plan.Mods.SelectMany(m => m.Files), f => Assert.Equal("mod", list[game + f.Path.Replace('/', '\\')]));
        Assert.Equal(list.Values.Count(k => k == "mod"), plan.Mods.Sum(m => m.Files.Count));
        Assert.Contains("save", list.Values);
    }

    [Fact(DisplayName = "坏了的话：沙箱里 Vortex 的场景锁不住，或者搬过来的数量和说明不一样")]
    public async Task The_scene_with_Vortex()
    {
        var scene = Path.Combine(Scenes(), "2-Vortex和手动放的");
        var manager = await OpenAsync(scene);
        Assert.Contains(manager.State!.Environment.Findings, f => f.Kind == EnvironmentFindingKind.VortexManaged);
        Assert.Contains("Vortex", (await Assert.ThrowsAsync<ManagerException>(() => manager.PlanTakeOverAsync(null, World.Ct))).Message);

        // The program looks in this folder, see SandboxStart. The settings in there have to lead to the archives.
        var data = Path.Combine(scene, "AppData", "Vortex");
        using var settings = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(data, "temp", "state_backups_full", "hourly.json"), World.Ct));
        var downloads = Path.GetFullPath(settings.RootElement.GetProperty("settings").GetProperty("downloads").GetProperty("path").GetString()!, data);
        var archives = Directory.GetFiles(Path.Combine(downloads, "readyornot"), "*.zip").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(4, archives.Count);
        foreach (var archive in archives)
        {
            await using var session = await manager.BeginImportAsNewAsync(archive, World.Ct);
            Assert.Null(session.SameContent);
            await manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { ImportDisabled = true }, (Guid?)null, null, World.Ct);
        }
        Assert.Equal(4, manager.State.Mods.Count);
    }
}
