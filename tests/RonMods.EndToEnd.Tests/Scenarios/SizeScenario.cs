using System.Diagnostics;

namespace RonMods.EndToEnd.Tests;

/// <summary>Runs alone, after the parallel scenarios, so that the times mean something.</summary>
[CollectionDefinition("alone", DisableParallelization = true)]
public sealed class Alone;

[Collection("alone")]
public sealed class SizeScenario(ITestOutputHelper output)
{
    [Fact(DisplayName = "坏了的话：mod 多了以后，每点一下开关都要卡一阵")]
    public async Task Three_hundred_mods_stay_quick()
    {
        await using var world = await World.CreateAsync(new SandboxOptions { WriteArchives = false });
        var clock = Stopwatch.StartNew();
        var mods = new List<ModPackage>();
        for (var i = 0; i < 300; i++)
        {
            var builder = new ModArchiveCatalog.Builder($"m{i:000}", 3);
            // 250 voice packs with 20 lines each; every pack shares its character folder and some lines with four others.
            ModArchive archive = i < 250
                ? new($"m{i:000}", $"Voice Pack {i:000}-{20000 + i}-1-0-1790000000.zip", "", [.. Enumerable.Range(0, 20).Select(n => builder.Voice($"VO_MOD/{Character(i / 5)}/line_{(i % 5) * 18 + n:000}.ogg", Character(i / 5)))])
                : new($"m{i:000}", $"Pak Mod {i:000}-{20000 + i}-1-0-1790000000.zip", "", [builder.Pak($"pakchunk99-Mods_M{i:000}_P.pak", ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/Mods/M{i / 2:000}/A.uasset"])]);
            mods.Add(await world.ImportAsync(archive));
        }
        output.WriteLine($"import of 300 mods: {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(300, world.State.Mods.Count);
        await world.EnableAsync([.. mods]);

        var toggles = new List<double>();
        async Task Toggle(ModPackage mod)
        {
            clock.Restart();
            await world.Manager.SetEnabledAsync([mod.Id], !world.Row(mod).Enabled);
            toggles.Add(clock.Elapsed.TotalSeconds);
        }
        for (var i = 0; i < 4; i++) await Toggle(mods[i * 70]);
        output.WriteLine($"toggle before apply: {string.Join(", ", toggles.Select(t => $"{t:0.000}"))} s");

        // RONMODS_PATIENCE=3: a computer with a slow disk, such as those of GitHub, gets more time. How fast those copy differs a
        // lot from one to the next: the same version took less than 60 s on one and 77 s on another.
        var patience = int.TryParse(Environment.GetEnvironmentVariable("RONMODS_PATIENCE"), out var times) ? times : 1;
        var copying = patience > 1 ? 150 : 20;
        clock.Restart();
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync", Math.Max(120, copying * 2));
        var apply = clock.Elapsed.TotalSeconds;
        output.WriteLine($"apply: {apply:0.0} s");
        world.AssertApplied("300 mods");

        for (var i = 0; i < 4; i++) await Toggle(mods[i * 70 + 1]);
        output.WriteLine($"toggles: {string.Join(", ", toggles.Select(t => $"{t:0.000}"))} s");
        clock.Restart();
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync", Math.Max(120, copying * 2));
        output.WriteLine($"restore: {clock.Elapsed.TotalSeconds:0.0} s");
        world.AssertPristine("300 mods");
        Assert.True(toggles.Max() < 1 * patience, $"The slowest toggle took {toggles.Max():0.00} s.");
        Assert.True(apply < copying, $"Apply took {apply:0.0} s.");
    }

    private static string Character(int n) => $"SWATTest_{n:00}";
}
