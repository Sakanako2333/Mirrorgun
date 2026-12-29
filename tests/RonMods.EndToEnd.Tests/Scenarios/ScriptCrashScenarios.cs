using System.Diagnostics;

namespace RonMods.EndToEnd.Tests;

public abstract class ScriptCrashScenarios(ITestOutputHelper output)
{
    private const string Folder = "Big";
    private const int Parts = 120;

    /// <summary>
    /// Kills the process while script folders with files of the player come, go, change their place or are updated.
    /// The moment is a random number of files moved, or a random time. RONMODS_E2E_CRASH_OFFSET tries other moments.
    /// </summary>
    protected async Task KillRounds(int seed, bool shared)
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("RONMODS_E2E_CRASH_OFFSET"), out var offset)) seed += offset;
        await using var world = await World.CreateAsync(scenario: $"script-crash-{seed}");
        var random = new SplitMix64((ulong)seed);
        var layout = Ue4ssLayout.New;
        var version = 1;
        await world.ImportAsync(ScriptArchives.Small(layout));
        var big = await world.ImportAsync(ScriptArchives.Big("1", Parts));
        var bank = await world.ImportAsync("gunsounds-a");
        await world.EnableAsync(big, bank);
        await world.ApplyAsync();
        var middle = 0;
        var start = random.Next(6);
        for (var round = 0; round < 7; round++)
        {
            // Back to "installed, with changes of the player", whatever the last round left.
            if (world.OnVanilla) await world.BackToModsAsync();
            if (world.State.Mods.All(r => r.Mod.Id != big.Id)) big = await world.ImportAsync(ScriptArchives.Big(version.ToString(), Parts));
            await world.EnableAsync(big);
            await world.ApplyAsync();
            foreach (var i in Enumerable.Range(0, 12)) world.Edits.Write(Folder, $"Config/config_{random.Next(Parts / 4):000}.ini");
            foreach (var i in Enumerable.Range(0, 4)) world.Edits.Write(Folder, $"Scripts/part_{random.Next(Parts):000}.lua");
            foreach (var i in Enumerable.Range(0, 6)) world.Edits.Write(Folder, $"Saved/state {random.Next(20)}.txt");
            world.Edits.Write(ScriptPlan.LoaderFolder, "UE4SS-settings.ini");

            var what = new[] { "disable", "put back", "layout", "update", "restore", "remove" }[(round + start) % 6];
            switch (what)
            {
                case "disable": await world.DisableAsync(big); break;
                case "put back":
                    await world.DisableAsync(big);
                    await world.ApplyAsync();
                    await world.EnableAsync(big);
                    break;
                case "layout":
                    layout = layout == Ue4ssLayout.New ? Ue4ssLayout.Old : Ue4ssLayout.New;
                    await world.ImportAsync(ScriptArchives.Small(layout));
                    break;
                case "update": big = await world.ImportAsync(ScriptArchives.Big((version = 3 - version).ToString(), Parts), replaceExisting: true); break;
            }
            var before = world.Snapshot();
            await world.CloseAppAsync();
            if (shared) SharedPaks.Make(world.Sandbox);
            string how;
            await using (var child = await ChildProcess.StartAsync(world.Sandbox, what is "restore" ? what : what is "remove" ? $"remove:{big.Id}" : "apply"))
            {
                child.Go();
                how = await KillAfter(world, child, random);
            }

            var crashed = world.Snapshot();
            var everything = world.Edits.Everywhere();
            foreach (var file in world.Edits.All) Assert.True(everything.WithContent(file.Bytes).Any(), $"Round {round} ({what} killed {how}): {file} is gone at the moment of the crash.");
            foreach (var original in world.Baseline.Files.Values.Where(f => f.Bytes.Length > 0)) world.AssertSurvives(original.Bytes, $"Round {round}: {original.Key}");
            var inTheMiddle = crashed.DifferencesFrom(before, compareFolders: false).Count > 0;
            if (inTheMiddle && random.Next(2) == 0)
            {
                await using var recovering = ChildProcess.Launch(world.Sandbox, "apply");
                how += ", then the recovery killed " + await KillAfter(world, recovering, random);
            }
            await world.StartAppAsync();
            var once = world.Edits.Problems(onlyOnce: true);
            Assert.True(once.Count == 0, $"Round {round} ({what} killed {how}), after the recovery:{Environment.NewLine}{TreeSnapshot.Format(once)}");

            var toBefore = world.Snapshot().DifferencesFrom(before);
            var result = "before";
            if (toBefore.Count > 0)
            {
                result = "after";
                if (what == "update") world.Edits.SettleApplied(ScriptPlan.Of(world.State, world.Baseline));
                else world.Edits.Settle(what is "restore" ? ScriptPlan.Nothing : what is "remove" ? world.Edits.Installed with { Folders = new Dictionary<string, IReadOnlyDictionary<string, byte[]>>() } : ScriptPlan.Of(world.State, world.Baseline));
                IReadOnlyList<string> toAfter = what switch
                {
                    "restore" => world.Snapshot().DifferencesFrom(world.Baseline),
                    // The library entry may still be there; then the player removes it once more.
                    "remove" => [.. world.Snapshot().Files.Keys.Where(k => k.Contains("/Mods/Big/", StringComparison.Ordinal) || k.Contains("Big.pak", StringComparison.Ordinal))],
                    _ => Oracle.Check(world.State, world.Baseline, world.Snapshot(), world.Edits).Problems,
                };
                Assert.True(toAfter.Count == 0, $"Round {round}: {what} was killed {how}. After the restart the game is neither as before nor finished.{Environment.NewLine}The app says: {string.Join(" | ", world.State.Notices)}{Environment.NewLine}Compared with before:{Environment.NewLine}{TreeSnapshot.Format(toBefore, 12)}{Environment.NewLine}Compared with finished:{Environment.NewLine}{TreeSnapshot.Format(toAfter, 12)}");
            }
            world.AssertEditsKept($"round {round} ({what} killed {how}, recovered to {result})");
            world.AssertPlayerFilesUntouched($"round {round}");
            if (what == "remove" && result == "after" && world.State.Mods.Any(r => r.Mod.Id == big.Id))
            {
                // Out of the game but still in the list, perhaps without its files: deleting it once more has to work.
                how += $", still listed ({world.Row(big).Blocked?.Reason.ToString() ?? "complete"})";
                await world.RemoveAsync(big);
            }
            if (inTheMiddle) middle++;
            output.WriteLine($"round {round}: {what} killed {how}; {(inTheMiddle ? "in the middle" : "nothing changed yet")}; recovered to {result}");
        }
        Assert.True(middle > 1, "Hardly any round was killed in the middle of a run; the scenario proves nothing.");
        if (world.OnVanilla) await world.BackToModsAsync();
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    private static async Task<string> KillAfter(World world, ChildProcess child, SplitMix64 random)
    {
        var clock = Stopwatch.StartNew();
        string how;
        if (random.Next(5) == 0)
        {
            var delay = random.Next(100);
            how = $"after {delay} ms";
            while (clock.ElapsedMilliseconds < delay) Thread.SpinWait(100);
        }
        else
        {
            var moved = random.Next(130) + 1;
            how = $"after {moved} file moves";
            var before = Count(world);
            while (!child.HasExited && clock.Elapsed.TotalSeconds < 4 && Count(world).Zip(before, (a, b) => Math.Abs(a - b)).Sum() < moved) Thread.SpinWait(50);
        }
        await child.KillAsync();
        return how;
    }

    private static int[] Count(World world)
    {
        string[] folders = [world.Sandbox.GameFile(Ue4ssPaths.ModsRoot(Ue4ssLayout.New)), world.Sandbox.GameFile(Ue4ssPaths.ModsRoot(Ue4ssLayout.Old)), Path.Combine(world.Sandbox.DataRoot, "deploy", "player-files")];
        return [.. folders.Select(f =>
        {
            try { return Directory.Exists(f) ? Directory.EnumerateFiles(f, "*", SearchOption.AllDirectories).Count() : 0; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; } // a folder that is just being removed
        })];
    }
}

// One class per seed: xunit runs classes in parallel.
public sealed class ScriptCrashA(ITestOutputHelper output) : ScriptCrashScenarios(output)
{
    [Fact(DisplayName = "坏了的话：断电或崩溃后，玩家改过的脚本文件丢了或变成两份（种子 511）")]
    public Task Killed() => KillRounds(511, shared: false);
}

public sealed class ScriptCrashB(ITestOutputHelper output) : ScriptCrashScenarios(output)
{
    [Fact(DisplayName = "坏了的话：断电或崩溃后，玩家改过的脚本文件丢了或变成两份（种子 622，以前的版本留下的共用文件）")]
    public Task Killed() => KillRounds(622, shared: true);
}

public sealed class ScriptCrashC(ITestOutputHelper output) : ScriptCrashScenarios(output)
{
    [Fact(DisplayName = "坏了的话：断电或崩溃后，玩家改过的脚本文件丢了或变成两份（种子 733）")]
    public Task Killed() => KillRounds(733, shared: false);
}

public sealed class ScriptCrashD(ITestOutputHelper output) : ScriptCrashScenarios(output)
{
    [Fact(DisplayName = "坏了的话：断电或崩溃后，玩家改过的脚本文件丢了或变成两份（种子 844，以前的版本留下的共用文件）")]
    public Task Killed() => KillRounds(844, shared: true);
}
