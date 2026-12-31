using System.Text;

namespace RonMods.EndToEnd.Tests;

public sealed class HealthScenarios(ITestOutputHelper output)
{
    [Fact(DisplayName = "坏了的话：体检改动了文件，冤枉了没问题的 mod，或没认出报错的那个")]
    public async Task The_health_check_names_the_mod_whose_script_failed()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var broken = await world.ImportAsync("scripts");
        var fine = await world.ImportAsync("mixed");
        var bank = await world.ImportAsync("gunsounds-b");
        await world.EnableAsync(broken, fine, bank);
        await world.ApplyAsync();
        var before = world.Snapshot();
        var own = world.SnapshotOwnData();

        var good = await world.Manager.CheckHealthAsync(World.Ct);
        output.WriteLine(good.ForSharing);
        Assert.Empty(good.Suspects);
        Assert.DoesNotContain(good.Items, i => i.Level is HealthLevel.Problem or HealthLevel.Warning);
        Assert.Equal(Enum.GetValues<HealthArea>(), good.Items.Select(i => i.Area).Distinct().Order());
        world.AssertUnchangedSince(before, "a health check");
        Assert.Empty(world.SnapshotOwnData().DifferencesFrom(own));

        // The game ran: normal lines that contain the word error, and one script that failed.
        var mods = Path.Combine(world.Sandbox.GameRoot, "ReadyOrNot", "Binaries", "Win64", "ue4ss", "Mods");
        FileTools.Write(world.Sandbox.GameFile(ScriptArchives.Win64 + "ue4ss/UE4SS.log"), Encoding.UTF8.GetBytes(string.Join("\r\n",
            "[2026-12-27 03:54:50.9660607] UE4SS - v4.0.0 - Git SHA #30afe5ff",
            "[2026-12-27 03:54:51.1441727] [PS] Failed to find ConsoleManagerSingleton: found 2 unique values",
            "[2026-12-27 03:54:57.5922536] FArchiveState::ArIsError = 0x29",
            "[2026-12-27 03:54:57.6524416] Mod 'WeaponsFree' has enabled.txt, starting mod.",
            "[2026-12-27 03:54:57.6524417] Mod 'TacMenu' has enabled.txt, starting mod.",
            $"[2026-12-27 03:55:10.0000000] [Lua] Error: {mods}{Path.DirectorySeparatorChar}WeaponsFree{Path.DirectorySeparatorChar}Scripts{Path.DirectorySeparatorChar}main.lua:12: attempt to index a nil value (local 'pawn')")));
        File.SetLastWriteTimeUtc(world.Sandbox.GameFile(ScriptArchives.Win64 + "ue4ss/UE4SS.log"), DateTime.UtcNow.AddMinutes(5));
        var after = await world.Manager.CheckHealthAsync(World.Ct);
        output.WriteLine(after.ForSharing);
        var suspect = Assert.Single(after.Suspects);
        Assert.Equal((broken.Id, SuspectConfidence.Likely), (suspect.ModId!.Value, suspect.Confidence));
        Assert.DoesNotContain(Environment.UserName + Path.DirectorySeparatorChar, after.ForSharing);
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：替换老音效的 mod 装了没效果，体检不说；或把正常的也说成没效果")]
    public async Task A_bank_the_game_no_longer_has_is_mentioned()
    {
        await using var world = await World.CreateAsync();
        File.Delete(world.Sandbox.GameFile(GameFolders.Fmod + "/MainMenu.bank"));
        world.Rebaseline();
        await world.Manager.RefreshAsync(World.Ct);
        var old = await world.ImportAsync("menu");
        var sounds = await world.ImportAsync("gunsounds-a");
        var extra = await world.ImportAsync("modbanks");
        await world.EnableAsync(old, sounds, extra);
        await world.ApplyAsync();
        var report = await world.Manager.CheckHealthAsync(World.Ct);
        output.WriteLine(report.ForSharing);
        var item = Assert.Single(report.Items, i => i.Details.Any(d => d.Contains("MainMenu.bank")) || i.Message.Contains("MainMenu.bank"));
        Assert.Equal((HealthArea.Mods, old.Id), (item.Area, item.ModId!.Value));
        Assert.DoesNotContain(report.Items, i => i.Details.Any(d => d.Contains("Weapons.bank")) && i.Level == HealthLevel.Warning);
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：和游戏目录比较不了时，体检说启用的 Mod 都装进了游戏")]
    public async Task What_could_not_be_compared_is_not_called_good()
    {
        if (OperatingSystem.IsWindows()) { Assert.Skip("Making a link needs a right that not every account has."); return; }
        await using var world = await World.CreateAsync();
        await world.EnableAsync(await world.ImportAsync("gunsounds-b"), await world.ImportAsync("hud-a"));
        var elsewhere = Path.Combine(world.Sandbox.Root, "another drive");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateSymbolicLink(world.Sandbox.GameFile(GameFolders.ManagedPaks), elsewhere);
        await world.Manager.RefreshAsync(World.Ct);
        Assert.True(world.State.ComparisonFailed);
        var report = await world.Manager.CheckHealthAsync(World.Ct);
        output.WriteLine(report.ForSharing);
        Assert.DoesNotContain(report.Items, i => i.Message.Contains("都装进了游戏") || i.Message.Contains("文件都在"));
        Assert.Contains(report.Items, i => i.Message.Contains("链接"));
    }
}
