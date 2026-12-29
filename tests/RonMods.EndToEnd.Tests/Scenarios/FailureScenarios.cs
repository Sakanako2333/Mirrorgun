using System.Diagnostics;

namespace RonMods.EndToEnd.Tests;

public sealed class FailureScenarios
{
    [Fact(DisplayName = "坏了的话：应用到一半点取消或出错，游戏停在半装状态")]
    public async Task Cancelled_apply_is_rolled_back()
    {
        await using var world = await World.CreateAsync();
        var big = await world.ImportAsync(BigArchive("cancel", 150));
        var bank = await world.ImportAsync("gunsounds-b");
        await world.EnableAsync(big, bank);
        foreach (var at in new[] { 1, 40, 120 })
        {
            using var cancel = new CancellationTokenSource();
            var reports = 0;
            var before = world.Snapshot();
            var progress = new Immediate(_ => { if (++reports == at) cancel.Cancel(); });
            try
            {
                await World.Within(world.Manager.ApplyAsync(progress, cancel.Token), "ApplyAsync");
                Assert.False(reports >= at + 20, $"Cancelled at progress report {at}, but the run went on to report {reports} and finished.");
                await world.DisableAsync(big, bank);
                await world.ApplyAsync();
                await world.EnableAsync(big, bank);
            }
            catch (Exception e) when (e is OperationCanceledException or ManagerException)
            {
                world.AssertUnchangedSince(before, $"a run cancelled at progress report {at}");
            }
        }
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：某个文件被别的程序占用时，只装了一半还不告诉玩家")]
    public async Task A_file_in_use_rolls_everything_back()
    {
        await using var world = await World.CreateAsync();
        var voice = await world.ImportAsync("voice-judge");
        var intro = await world.ImportAsync("intro");
        await world.EnableAsync(voice, intro);
        var before = world.Snapshot();
        var movie = world.Sandbox.GameFile($"{GameFolders.Movies}/ReadyOrNot_StartupMovie.mp4");
        var error = await WhileInUse(movie, progress => Assert.ThrowsAsync<ManagerException>(() => world.Manager.ApplyAsync(progress, World.Ct)));
        Assert.Contains("占用", error.Message);
        world.AssertUnchangedSince(before, "a failed run");
        await world.ApplyAsync();

        var installed = world.Snapshot();
        await WhileInUse(movie, progress => Assert.ThrowsAsync<ManagerException>(() => world.Manager.RestoreAllAsync(progress, World.Ct)));
        world.AssertUnchangedSince(installed, "a failed restore");
        await world.RestoreAsync();
    }

    /// <summary>Only Windows knows files that nobody else may touch. Elsewhere the run gets the same error on its way.</summary>
    internal static async Task<T> WhileInUse<T>(string file, Func<IProgress<OperationProgress>?, Task<T>> action)
    {
        if (!OperatingSystem.IsWindows())
            return await action(new Immediate(p => { if (p.Done * 2 > p.Total) throw new IOException("in use", unchecked((int)0x80070020)); }));
        await using var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        return await action(null);
    }

    [Fact(DisplayName = "坏了的话：游戏正在运行时改了它的文件")]
    public async Task Nothing_is_written_while_the_game_runs()
    {
        await using var world = await World.CreateAsync();
        await world.EnableAsync(await world.ImportAsync("menu"));
        world.App.Locator.GameRunning = true;
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.ApplyAsync(null, World.Ct));
        world.AssertPristine("a refused apply");
        world.App.Locator.GameRunning = false;
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    internal static async Task<T> WithoutWriteAccess<T>(string folder, string file, Func<Task<T>> action)
    {
        if (OperatingSystem.IsWindows())
        {
            await using var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            return await action();
        }
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            return await action();
        }
        finally
        {
            File.SetUnixFileMode(folder, mode);
        }
    }

    private sealed class Immediate(Action<OperationProgress> action) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => action(value);
    }

    /// <summary>Many small files plus two replaced originals, so that a run takes long enough to be interrupted.</summary>
    internal static ModArchive BigArchive(string key, int voices)
    {
        var builder = new ModArchiveCatalog.Builder(key, 7);
        return new(key, $"Big Mix {key}-9900-1-0-1790000000.zip", "", [
            .. Enumerable.Range(1, voices).Select(i => builder.Voice($"VO_MOD/{(i % 2 == 0 ? "SWATKing" : "SWATSwan")}/line_{i:0000}.ogg", i % 2 == 0 ? "SWATKing" : "SWATSwan")),
            .. Enumerable.Range(1, 30).Select(i => builder.Pak($"Core/pakchunk99-Mods_{key}_{i:00}_P.pak", ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/Mods/{key}/A{i:00}.uasset"])),
            builder.Bank("Master.bank"),
            builder.Movie("Movies/ReadyOrNot_StartupMovie.mp4"),
        ]);
    }
}

public abstract class CrashScenarios(ITestOutputHelper output)
{
    /// <summary>Five rounds; alternately kills an apply and a restore, by time or as soon as a random number of files changed.</summary>
    /// <param name="seed">RONMODS_E2E_CRASH_OFFSET is added to it, to try other moments than the fixed ones.</param>
    /// <param name="shared">Each time from what 1.2.0 with "save space" left behind, see <see cref="SharedPaks"/>.</param>
    protected async Task KillRounds(int seed, bool shared)
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("RONMODS_E2E_CRASH_OFFSET"), out var offset)) seed += offset;
        await using var world = await World.CreateAsync(scenario: $"crash-{seed}");
        var random = new SplitMix64((ulong)seed);
        var big = await world.ImportAsync(FailureScenarios.BigArchive("crash", 300));
        var bank = await world.ImportAsync("gunsounds-b");
        var menu = await world.ImportAsync("menu");
        await world.EnableAsync(big, bank, menu);
        await world.OrderLastAsync(big, bank, menu);
        var middle = 0;
        for (var round = 0; round < 5; round++)
        {
            var operation = round % 2 == 0 ? "apply" : "restore";
            // Restore needs something installed, apply something to do.
            if (world.OnVanilla) await world.BackToModsAsync();
            if (operation == "restore") await world.ApplyAsync();
            else
            {
                await world.RestoreAsync();
                await world.BackToModsAsync();
            }
            var before = world.Snapshot();
            await world.CloseAppAsync();
            if (shared && operation == "restore") SharedPaks.Make(world.Sandbox);

            string how;
            await using (var child = await ChildProcess.StartAsync(world.Sandbox, operation))
            {
                child.Go();
                var clock = Stopwatch.StartNew();
                if (random.Next(4) == 0)
                {
                    var delay = random.Next(120);
                    how = $"after {delay} ms";
                    while (clock.ElapsedMilliseconds < delay) Thread.SpinWait(100);
                }
                else
                {
                    var changed = random.Next(290) + 1;
                    how = $"after {changed} voice files";
                    var target = operation == "apply" ? changed : 300 - changed;
                    while (!child.HasExited && clock.Elapsed.TotalSeconds < 20 && (operation == "apply" ? Voices(world) < target : Voices(world) > target)) Thread.SpinWait(100);
                }
                await child.KillAsync();
            }

            var crashed = world.Snapshot();
            foreach (var original in world.Baseline.Files.Values.Where(f => f.Bytes.Length > 0)) world.AssertSurvives(original.Bytes, $"Round {round} ({operation} killed {how}): {original.Key}");
            world.AssertPlayerFilesUntouched($"round {round}");
            if (Voices(crashed) is > 0 and < 300 && random.Next(2) == 0)
            {
                // The power fails again while the next start is cleaning up.
                var voices = Voices(crashed);
                var moved = random.Next(30);
                await using var recovering = ChildProcess.Launch(world.Sandbox, "apply");
                var clock = Stopwatch.StartNew();
                while (!recovering.HasExited && clock.Elapsed.TotalSeconds < 3 && Math.Abs(Voices(world) - voices) <= moved) Thread.SpinWait(100);
                await recovering.KillAsync();
                how += $", then the recovery killed with {Voices(world)} voice files on disk";
            }
            await world.StartAppAsync();

            var now = world.Snapshot();
            var toBefore = now.DifferencesFrom(before);
            IReadOnlyList<string> toAfter;
            if (operation == "restore") toAfter = now.DifferencesFrom(world.Baseline);
            else
            {
                var verdict = Oracle.Check(world.State, world.Baseline, now);
                toAfter = [.. verdict.Problems, .. verdict.Notes];
            }
            if (crashed.DifferencesFrom(before, compareFolders: false).Count > 0 && Voices(crashed) is > 0 and < 300) middle++;
            output.WriteLine($"round {round}: {operation} killed {how}; {Voices(crashed)} voice files on disk; recovered to {(toBefore.Count == 0 ? "before" : toAfter.Count == 0 ? "after" : "NEITHER")}");
            Assert.True(toBefore.Count == 0 || toAfter.Count == 0,
                $"Round {round}: {operation} was killed {how}. After the restart the game is neither as before nor finished.{Environment.NewLine}The app says: {string.Join(" | ", world.State.Notices)}{Environment.NewLine}Compared with before:{Environment.NewLine}{TreeSnapshot.Format(toBefore, 12)}{Environment.NewLine}Compared with finished:{Environment.NewLine}{TreeSnapshot.Format(toAfter, 12)}");
            world.AssertTruthful($"round {round}");
        }
        Assert.True(middle > 0, "No round was killed in the middle of a run; the scenario proves nothing.");
        if (world.OnVanilla) await world.BackToModsAsync();
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    private static int Voices(World world)
    {
        try
        {
            var folder = world.Sandbox.GameFile(GameFolders.VoiceMod);
            return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "line_*.ogg", SearchOption.AllDirectories).Count() : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) // a folder that is just being removed
        {
            return 0;
        }
    }

    private static int Voices(TreeSnapshot tree) => tree.Files.Keys.Count(k => k.Contains("/line_") && k.EndsWith(".ogg", StringComparison.Ordinal));
}

// One class per seed: xunit runs classes in parallel.
public sealed class CrashA(ITestOutputHelper output) : CrashScenarios(output)
{
    [Fact(DisplayName = "坏了的话：断电或崩溃后，游戏文件半新半旧，原版文件丢失（种子 101）")]
    public Task Killed() => KillRounds(101, shared: false);
}

public sealed class CrashB(ITestOutputHelper output) : CrashScenarios(output)
{
    [Fact(DisplayName = "坏了的话：断电或崩溃后，游戏文件半新半旧，原版文件丢失（种子 202，以前的版本留下的共用文件）")]
    public Task Killed() => KillRounds(202, shared: true);
}

public sealed class CrashC(ITestOutputHelper output) : CrashScenarios(output)
{
    [Fact(DisplayName = "坏了的话：断电或崩溃后，游戏文件半新半旧，原版文件丢失（种子 303）")]
    public Task Killed() => KillRounds(303, shared: false);
}

public sealed class CrashD(ITestOutputHelper output) : CrashScenarios(output)
{
    [Fact(DisplayName = "坏了的话：断电或崩溃后，游戏文件半新半旧，原版文件丢失（种子 404，以前的版本留下的共用文件）")]
    public Task Killed() => KillRounds(404, shared: true);
}

public sealed class CrashThenUpdateScenarios(ITestOutputHelper output)
{
    [Theory(DisplayName = "坏了的话：崩溃之后 Steam 更新了游戏，恢复时旧原版盖掉新原版")]
    [InlineData("apply", 3)]
    [InlineData("apply", 150)]
    [InlineData("apply", 297)]
    [InlineData("restore", 3)]
    [InlineData("restore", 150)]
    [InlineData("restore", 297)]
    public async Task Newer_original_survives_recovery(string operation, int changed)
    {
        const string bank = $"{GameFolders.Fmod}/Master.bank";
        const string movie = $"{GameFolders.Movies}/ReadyOrNot_StartupMovie.mp4";
        await using var world = await World.CreateAsync(scenario: $"crash-update-{operation}-{changed}");
        var big = await world.ImportAsync(FailureScenarios.BigArchive("crashupdate", 300));
        await world.EnableAsync(big);
        if (operation == "restore") await world.ApplyAsync();
        await world.CloseAppAsync();
        await using (var child = await ChildProcess.StartAsync(world.Sandbox, operation))
        {
            child.Go();
            var folder = world.Sandbox.GameFile(GameFolders.VoiceMod);
            var clock = Stopwatch.StartNew();
            while (!child.HasExited && clock.Elapsed.TotalSeconds < 20 && (operation == "apply" ? Count() < changed : Count() > 300 - changed)) Thread.SpinWait(100);
            await child.KillAsync();

            int Count()
            {
                try { return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "line_*", SearchOption.AllDirectories).Count() : 0; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; } // a folder that is just being removed
            }
        }
        output.WriteLine($"{operation} killed after {changed}: bank is {world.Snapshot().Find(Oracle.KeyOf(TargetRoot.Game, bank))}, movie is {world.Snapshot().Find(Oracle.KeyOf(TargetRoot.Game, movie))}");
        var newer = world.Sandbox.SteamUpdates("17000001", bank, movie);
        foreach (var (relative, bytes) in newer) world.RebaselineFile(Oracle.KeyOf(TargetRoot.Game, relative), bytes);
        await world.StartAppAsync();
        var everything = TreeSnapshot.Capture(("game", world.Sandbox.GameRoot), ("library", world.Sandbox.LibraryRoot), ("data", world.Sandbox.DataRoot));
        output.WriteLine($"after the recovery the updated bank is at: {string.Join(", ", everything.WithContent(newer[bank]).Select(f => f.Key).DefaultIfEmpty("nowhere"))}; the game has {everything.Find("game/" + bank)}; {world.WhatThePlayerSees()}");
        foreach (var (relative, bytes) in newer) world.AssertSurvives(bytes, $"After the recovery the updated {relative}");
        await world.RestoreAsync();
        await world.BackToModsAsync();
        await world.ApplyAsync();
        output.WriteLine("after the next apply the updated bank is at: " + string.Join(", ", TreeSnapshot.Capture(("game", world.Sandbox.GameRoot), ("library", world.Sandbox.LibraryRoot), ("data", world.Sandbox.DataRoot)).WithContent(newer[bank]).Select(f => f.Key).DefaultIfEmpty("nowhere")));
        foreach (var (relative, bytes) in newer) world.AssertSurvives(bytes, $"After installing the mod again the updated {relative}");
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }
}

public sealed class SecondInstanceScenarios(ITestOutputHelper output)
{
    [Fact(DisplayName = "坏了的话：同时开两个管理器，把游戏文件弄乱或弄丢原版")]
    public async Task Second_instance_while_the_first_applies()
    {
        await using var world = await World.CreateAsync();
        var big = await world.ImportAsync(FailureScenarios.BigArchive("twice", 300));
        var bank = await world.ImportAsync("gunsounds-b");
        await world.EnableAsync(big, bank);
        foreach (var wait in new[] { 1, 60, 200 })
        {
            await world.CloseAppAsync();
            await using var first = await ChildProcess.StartAsync(world.Sandbox, "apply");
            var second = Composition.Compose(world.Sandbox, new SandboxPaths(world.Sandbox));
            string secondResult;
            await using (second)
            {
                first.Go();
                var clock = Stopwatch.StartNew();
                while (!first.HasExited && clock.Elapsed.TotalSeconds < 20 && Count(world) < wait) Thread.SpinWait(100);
                try
                {
                    // Starting is the dangerous part: it "recovers" the run the first instance is in the middle of.
                    await World.Within(second.Manager.StartAsync(World.Ct), "StartAsync of the second instance");
                    await World.Within(second.Manager.ApplyAsync(null, World.Ct), "ApplyAsync of the second instance");
                    secondResult = "DONE";
                }
                catch (ManagerException e)
                {
                    secondResult = "refused: " + e.Message;
                }
                var firstResult = await first.ResultAsync();
                output.WriteLine($"after {wait} files: first {firstResult}; second {secondResult}");
                Assert.True(firstResult == "DONE" || firstResult.StartsWith("FAILED ManagerException", StringComparison.Ordinal), "First instance: " + firstResult);
            }
            foreach (var original in world.Baseline.Files.Values.Where(f => f.Bytes.Length > 0)) world.AssertSurvives(original.Bytes, original.Key);
            await world.StartAppAsync();
            world.AssertTruthful("after two instances ran at once");
            await world.ApplyAsync();
            await world.RestoreAsync();
            await world.BackToModsAsync();
        }
        world.AssertNothingElseWasTouched();

        static int Count(World world)
        {
            var folder = world.Sandbox.GameFile(GameFolders.VoiceMod);
            try { return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "line_*", SearchOption.AllDirectories).Count() : 0; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; } // a folder that is just being removed
        }
    }
}
