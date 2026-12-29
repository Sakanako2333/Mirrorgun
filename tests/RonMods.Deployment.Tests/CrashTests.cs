using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>Stops the engine at every single disk call, as a crash and as an error, and compares the whole tree afterwards.</summary>
public abstract class CrashTestBase
{
    private protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>What there is at the beginning: library on the same volume, on another one, or paks that 1.2.0 shared with the library.</summary>
    public enum From { SameVolume, OtherVolume, Shared }

    private protected sealed record Scenario(DesiredFile[] First, DesiredFile[] Second);

    /// <summary>
    /// The second state swaps two paks (renames, folders created and removed), puts an original back, updates a
    /// replaced file, backs up another original, removes a voice folder, adds one, and adds a save.
    /// </summary>
    private protected static Scenario Build(Sandbox box) => new(
        [
            box.Pak(1, "A"), box.Pak(2, "B"), box.Bank("GunSounds"), box.Voice("V", "SWATJudge", "j.ogg"),
            box.Want("Intro", "intro.mp4", FileKind.Movie, Sandbox.Intro),
        ],
        [
            box.Pak(1, "B"), box.Pak(2, "A"), box.Want("Intro2", "intro.mp4", FileKind.Movie, Sandbox.Intro),
            box.Voice("V", "TOC", "t.ogg"), box.Bank("Ui", "UI.bank"), box.WorldGen("A"),
        ]);

    private protected static Task Act(string action, IDeploymentEngine engine, Scenario scenario) => action switch
    {
        "apply" => engine.ApplyAsync(scenario.Second, null, Ct),
        "restore" => engine.RestoreAllAsync(null, Ct),
        _ => engine.RemoveModAsync(Sandbox.IdOf("GunSounds"), null, Ct),
    };

    private protected static async Task<(Sandbox Box, Scenario Scenario, string Library, string Before)> Prepare(From start)
    {
        var box = new Sandbox();
        var scenario = Build(box);
        var library = box.Snapshot();
        if (start == From.OtherVolume) box.SplitVolumes();
        await box.Engine().ApplyAsync(scenario.First, null, Ct);
        if (start == From.Shared) box.ShareAsBefore();
        return (box, scenario, library, box.Snapshot());
    }

    /// <summary>What a run without faults leaves behind, and how many disk calls it makes.</summary>
    private protected static async Task<(string After, int Calls)> CleanRun(string action, From start)
    {
        var (box, scenario, _, _) = await Prepare(start);
        using (box)
        {
            var engine = box.Engine();
            await Act(action, engine, scenario);
            return (box.Snapshot(), box.Fs.Calls);
        }
    }

    private protected static async Task CheckEnd(Sandbox box, Scenario scenario, string library, string before, string after, string label)
    {
        var now = box.Snapshot();
        Assert.True(now == before || now == after, $"{label}: the tree is neither the state before nor the state after.\n--- now\n{now}\n--- before\n{before}");
        Assert.False(box.HasJournal, label);
        Assert.Empty(Directory.GetFiles(box.Root, "*.ronmods-*", SearchOption.AllDirectories));
        Assert.Null(await box.Engine().RecoverAsync(Ct));
        // The records must match the disk: going on from here ends where a clean run ends.
        await box.Engine().ApplyAsync(scenario.Second, null, Ct);
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.True(library == box.Snapshot(), $"{label}: restore did not bring back the untouched game.");
    }
}

/// <summary>Stops the engine at every single disk call, as a crash, and compares the whole tree afterwards.</summary>
public class CrashTests : CrashTestBase
{
    /// <summary>
    /// 1.2.0 stopped in the middle, sharing paks with the library, and this version is the next to start. Its journal names steps that
    /// link, and what it put into the game is the library file itself: undoing must take away the name and leave the file.
    /// </summary>
    [Theory]
    [InlineData("apply")]
    [InlineData("restore")]
    [InlineData("remove")]
    public async Task An_interrupted_run_of_1_2_0_that_shared_paks_is_undone_or_finished(string action)
    {
        var (after, calls) = await CleanRun(action, From.Shared);
        var (undone, finished, links) = (0, 0, 0);
        for (var crashAt = 0; crashAt < calls; crashAt++)
        {
            var (box, scenario, library, before) = await Prepare(From.Shared);
            using (box)
            {
                var engine = box.Engine();
                box.Fs.CrashAt = crashAt;
                await Assert.ThrowsAnyAsync<Exception>(() => Act(action, engine, scenario));
                box.ShareAsBefore();
                if (box.HasJournal && File.ReadAllText(Directory.GetFiles(box.State, "journal.json", SearchOption.AllDirectories).Single()).Contains("\"Link\":true", StringComparison.Ordinal)) links++;
                await box.Engine().RecoverAsync(Ct);
                var now = box.Snapshot();
                if (now == before) undone++; else if (now == after) finished++;
                await CheckEnd(box, scenario, library, before, after, $"{action} of 1.2.0, crash at {crashAt}");
            }
        }
        Assert.True(undone > 0 && finished > 0);
        if (action == "apply") Assert.True(links > 0);
    }

    [Theory]
    [InlineData("apply", From.SameVolume)]
    [InlineData("apply", From.OtherVolume)]
    [InlineData("restore", From.SameVolume)]
    [InlineData("restore", From.OtherVolume)]
    [InlineData("remove", From.SameVolume)]
    [InlineData("remove", From.OtherVolume)]
    [InlineData("apply", From.Shared)]
    [InlineData("restore", From.Shared)]
    [InlineData("remove", From.Shared)]
    public async Task A_crash_at_any_disk_call_is_recovered_to_the_state_before_or_after(string action, From start)
    {
        var (after, calls) = await CleanRun(action, start);
        Assert.True(calls > 8, $"only {calls} calls");
        var sawBefore = false;
        var sawAfter = false;
        for (var crashAt = 0; crashAt < calls; crashAt++)
        {
            var (box, scenario, library, before) = await Prepare(start);
            using (box)
            {
                var engine = box.Engine();
                box.Fs.CrashAt = crashAt;
                await Assert.ThrowsAnyAsync<Exception>(() => Act(action, engine, scenario));
                Assert.True(box.Fs.Dead);

                var recovered = await box.Engine().RecoverAsync(Ct);
                var now = box.Snapshot();
                sawBefore |= now == before;
                sawAfter |= now == after && now != before;
                if (now != before && now != after) Assert.NotNull(recovered);
                await CheckEnd(box, scenario, library, before, after, $"{action} {start} crash at {crashAt}");
            }
        }
        Assert.True(sawBefore && sawAfter, "both outcomes must occur: undone before the commit, finished after it");
    }

    /// <summary>
    /// Killed anywhere while a stock file is being replaced, then Steam writes a newer stock file. From then on that
    /// file is the original: no recovery, apply, removal or restore may bring the older one back.
    /// </summary>
    [Theory]
    [InlineData(false, "apply")]
    [InlineData(true, "apply")]
    [InlineData(false, "restore")]
    [InlineData(false, "remove")]
    public async Task A_game_update_after_a_crash_stays_the_original(bool split, string action)
    {
        const string newer = "weapons bank of game version 2";
        for (var crashAt = 0; ; crashAt++)
        {
            using var box = new Sandbox();
            DesiredFile[] wanted = [box.Bank("GunSounds"), box.Voice("V", "TOC", "t.ogg")];
            if (split) box.SplitVolumes();
            if (action != "apply") await box.Engine().ApplyAsync(wanted, null, Ct);
            var engine = box.Engine();
            box.Fs.CrashAt = crashAt;
            try
            {
                await (action switch
                {
                    "apply" => engine.ApplyAsync(wanted, null, Ct),
                    "restore" => engine.RestoreAllAsync(null, Ct),
                    _ => engine.RemoveModAsync(Sandbox.IdOf("GunSounds"), null, Ct),
                });
            }
            catch (Exception) when (box.Fs.Dead) { }
            var finished = !box.Fs.Dead;
            // Steam overwriting the stock file itself is the one case in which the older one is rightly gone.
            var stockWasInPlace = File.Exists(box.G(Sandbox.WeaponsBank)) && File.ReadAllText(box.G(Sandbox.WeaponsBank)) == "stock weapons bank";
            Sandbox.Outside(box.G(Sandbox.WeaponsBank), newer);
            var label = $"{action} split={split} crash at {crashAt}";

            await box.Engine().RecoverAsync(Ct);
            // Undoing a half-done removal puts the mod back; then the newer file must be the backup that restore will use.
            var inGame = File.ReadAllText(box.G(Sandbox.WeaponsBank));
            Assert.True(inGame == newer || (inGame == "MOD GunSounds/Weapons.bank" && File.ReadAllText(box.Original(Sandbox.WeaponsBank)) == newer), $"{label}: after recovery the game has '{inGame}'");
            Assert.False(box.HasJournal, label);
            Assert.Empty(Directory.GetFiles(box.Root, "*.ronmods-*", SearchOption.AllDirectories));

            await box.Engine().RestoreAllAsync(null, Ct);
            Assert.True(newer == File.ReadAllText(box.G(Sandbox.WeaponsBank)), $"{label}: after restore");
            await box.Engine().ApplyAsync(wanted, null, Ct);
            Assert.True("MOD GunSounds/Weapons.bank" == File.ReadAllText(box.G(Sandbox.WeaponsBank)), $"{label}: after applying again");
            Assert.True(newer == File.ReadAllText(box.Original(Sandbox.WeaponsBank)), $"{label}: the backup must be the newer file");
            await box.Engine().RemoveModAsync(Sandbox.IdOf("GunSounds"), null, Ct);
            Assert.True(newer == File.ReadAllText(box.G(Sandbox.WeaponsBank)), $"{label}: after removing the mod");
            await box.Engine().RestoreAllAsync(null, Ct);
            Assert.False(Directory.Exists(box.G(GameFolders.VoiceMod)), label);
            // The older stock file was never deleted, only set aside.
            if (!stockWasInPlace) Assert.Contains("stock weapons bank", Directory.GetFiles(box.Library, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
            if (finished) break;
        }
    }

    /// <summary>
    /// The replacing file has the size and time of the file it replaces. Looking at an already undone step a second
    /// time would then take the old file, moved back by now, for the new one and delete it.
    /// </summary>
    [Fact]
    public async Task Repeated_recovery_does_not_mistake_a_look_alike_for_the_file_it_placed()
    {
        async Task<(Sandbox Box, DesiredFile[] Next, string Before)> Start()
        {
            var box = new Sandbox();
            var first = box.Bank("W1");
            var second = box.Bank("W2");
            File.SetLastWriteTimeUtc(second.SourcePath, File.GetLastWriteTimeUtc(first.SourcePath));
            Assert.Equal(first.Size, second.Size);
            await box.Engine().ApplyAsync([first], null, Ct);
            return (box, [second], box.Snapshot());
        }

        int calls;
        string after;
        {
            var (box, next, _) = await Start();
            using var _ = box;
            var engine = box.Engine();
            await engine.ApplyAsync(next, null, Ct);
            (calls, after) = (box.Fs.Calls, box.Snapshot());
        }
        for (var crashAt = 0; crashAt < calls; crashAt++)
        {
            for (var recoveryCrashAt = 0; ; recoveryCrashAt++)
            {
                var (box, next, before) = await Start();
                using var _ = box;
                var engine = box.Engine();
                box.Fs.CrashAt = crashAt;
                await Assert.ThrowsAnyAsync<Exception>(() => engine.ApplyAsync(next, null, Ct));
                var interrupted = box.Engine();
                box.Fs.CrashAt = recoveryCrashAt;
                try { await interrupted.RecoverAsync(Ct); }
                catch (Exception) when (box.Fs.Dead) { }
                var finished = !box.Fs.Dead;
                await box.Engine().RecoverAsync(Ct);

                var now = box.Snapshot();
                Assert.True(now == before || now == after, $"crash at {crashAt}, recovery crash at {recoveryCrashAt}:\n{now}");
                if (finished) break;
            }
        }
    }
}

public class CrashDuringRecoveryTests : CrashTestBase
{
    [Theory]
    [InlineData(From.SameVolume)]
    [InlineData(From.OtherVolume)]
    [InlineData(From.Shared)]
    public async Task A_crash_during_recovery_is_recovered_too(From start)
    {
        var (after, calls) = await CleanRun("apply", start);
        // Every boundary of the first crash is covered by the test above; here every boundary of the recovery, for a sample.
        for (var crashAt = start == From.SameVolume ? 1 : 2; crashAt < calls; crashAt += start == From.SameVolume ? 4 : 6)
        {
            for (var recoveryCrashAt = 0; ; recoveryCrashAt++)
            {
                var (box, scenario, library, before) = await Prepare(start);
                using (box)
                {
                    var engine = box.Engine();
                    box.Fs.CrashAt = crashAt;
                    await Assert.ThrowsAnyAsync<Exception>(() => Act("apply", engine, scenario));

                    var interrupted = box.Engine();
                    box.Fs.CrashAt = recoveryCrashAt;
                    try { await interrupted.RecoverAsync(Ct); }
                    catch (Exception) when (box.Fs.Dead) { }
                    var recoveryFinished = !box.Fs.Dead;

                    // Twice more with a crash in the middle of what is left, then to the end.
                    var again = box.Engine();
                    box.Fs.CrashAt = 2;
                    try { await again.RecoverAsync(Ct); }
                    catch (Exception) when (box.Fs.Dead) { }
                    await box.Engine().RecoverAsync(Ct);
                    await CheckEnd(box, scenario, library, before, after, $"{start} crash at {crashAt}, recovery crash at {recoveryCrashAt}");
                    if (recoveryFinished) break;
                }
            }
        }
    }
}

public class ErrorInjectionTests : CrashTestBase
{
    [Theory]
    [InlineData("apply", From.SameVolume)]
    [InlineData("apply", From.OtherVolume)]
    [InlineData("restore", From.OtherVolume)]
    [InlineData("remove", From.SameVolume)]
    [InlineData("apply", From.Shared)]
    public async Task An_error_at_any_disk_call_rolls_back_or_finishes(string action, From start)
    {
        var (after, calls) = await CleanRun(action, start);
        Exception[] errors = [Errors.SharingViolation(), new UnauthorizedAccessException(), Errors.DiskFull()];
        for (var failAt = 0; failAt < calls; failAt++)
        {
            var (box, scenario, library, before) = await Prepare(start);
            using (box)
            {
                var engine = box.Engine();
                box.Fs.FailAt = failAt;
                box.Fs.FailWith = errors[failAt % errors.Length];
                var label = $"{action} {start} error at {failAt}";
                try
                {
                    await Act(action, engine, scenario);
                    // Only a failed second name for the old file (it is renamed then) or a failed cleanup after the commit may end without an error.
                    await box.Engine().RecoverAsync(Ct);
                    Assert.True(box.Snapshot() == after, label);
                }
                catch (DeploymentException error)
                {
                    Assert.True(box.Snapshot() == before, $"{label}: not rolled back. {error.Message}");
                    Assert.False(box.HasJournal, label);
                    Assert.DoesNotContain("!", error.Message);
                }
                await CheckEnd(box, scenario, library, before, after, label);
            }
        }
    }
}

public class RandomSequenceTests : CrashTestBase
{
    /// <summary>
    /// Random runs, changes from outside, crashes and errors. After every step: library files untouched, every file
    /// that is not ours still exists somewhere with its content, no leftovers, no folder of ours left empty.
    /// </summary>
    [Theory]
    [InlineData(20261223, From.SameVolume)]
    [InlineData(7, From.Shared)]
    [InlineData(31, From.Shared)]
    [InlineData(1144200, From.OtherVolume)]
    public async Task Random_sequences_keep_the_invariants(int seed, From start)
    {
        var random = new Random(seed);
        using var box = new Sandbox();
        var pristineDirs = Directory.GetDirectories(box.Root, "*", SearchOption.AllDirectories).ToHashSet();
        var foreign = Directory.GetFiles(box.Root, "*", SearchOption.AllDirectories).Select(File.ReadAllText).ToHashSet();
        string[] pakMods = ["P1", "P2", "P3", "P4"];
        foreach (var mod in pakMods) box.ModFile(mod, "x.pak");
        var fixedFiles = new Func<DesiredFile>[]
        {
            () => box.Bank("W1"), () => box.Bank("W2"), () => box.Bank("U1", "UI.bank"), () => box.Voice("V1", "SWATJudge", "a.ogg"),
            () => box.Voice("V1", "SWATJudge", "b.ogg"), () => box.Voice("V2", "TOC", "t.ogg"),
            () => box.Want("M1", "intro.mp4", FileKind.Movie, Sandbox.Intro), () => box.WorldGen("G1"),
        };
        foreach (var create in fixedFiles) create();
        var libraryMods = Snapshot(Path.Combine(box.Library, "mods"));
        if (start == From.OtherVolume) box.SplitVolumes();
        var counter = 0;

        List<DesiredFile> RandomDesired()
        {
            var list = new List<DesiredFile>();
            var order = 1;
            foreach (var mod in pakMods.OrderBy(_ => random.Next()).Take(random.Next(0, 5))) list.Add(box.Pak(order++, mod));
            foreach (var create in fixedFiles)
                if (random.Next(2) == 0) list.Add(create());
            // Two mods cannot both own the weapons bank.
            if (list.Count(f => f.Target.RelativePath == Sandbox.WeaponsBank) == 2) list.RemoveAll(f => f.ModName == "W1");
            return list;
        }

        string[] GameFiles() => Directory.GetFiles(box.Game, "*", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(box.AppData, "*", SearchOption.AllDirectories)).Order(StringComparer.Ordinal).ToArray();

        void WriteFromOutside(string path, string content)
        {
            if (File.Exists(path)) foreign.Remove(File.ReadAllText(path));
            Sandbox.Outside(path, content);
            foreign.Add(content);
        }

        for (var step = 0; step < 140; step++)
        {
            var label = $"seed {seed} step {step}";
            var cleanedUp = false;
            if (start == From.Shared && random.Next(3) == 0) box.ShareAsBefore();
            List<DesiredFile>? applied = null;
            switch (random.Next(12))
            {
                case 0 or 1 or 2 or 3:
                    applied = RandomDesired();
                    await box.Engine().ApplyAsync(applied, null, Ct);
                    cleanedUp = true;
                    break;
                case 4:
                {
                    var files = GameFiles();
                    WriteFromOutside(files[random.Next(files.Length)], $"FOREIGN {counter++}");
                    break;
                }
                case 5:
                {
                    var ours = GameFiles().Where(f => File.ReadAllText(f).StartsWith("MOD ", StringComparison.Ordinal)).ToArray();
                    if (ours.Length > 0) File.Delete(ours[random.Next(ours.Length)]);
                    break;
                }
                case 6:
                    WriteFromOutside(box.G(Sandbox.WeaponsBank), random.Next(2) == 0 ? "stock weapons bank" : $"FOREIGN weapons bank v{counter++}");
                    break;
                case 7:
                {
                    var engine = box.Engine();
                    box.Fs.CrashAt = random.Next(60);
                    try { await engine.ApplyAsync(RandomDesired(), null, Ct); }
                    catch (Exception) when (box.Fs.Dead) { }
                    if (random.Next(3) == 0)
                    {
                        var interrupted = box.Engine();
                        box.Fs.CrashAt = random.Next(10);
                        try { await interrupted.RecoverAsync(Ct); }
                        catch (Exception) when (box.Fs.Dead) { }
                    }
                    await box.Engine().RecoverAsync(Ct);
                    break;
                }
                case 8:
                    await box.Engine().RestoreAllAsync(null, Ct);
                    cleanedUp = true;
                    foreach (var file in GameFiles()) Assert.False(File.ReadAllText(file).StartsWith("MOD ", StringComparison.Ordinal), $"{label}: {file} is still a mod file after restore");
                    Assert.Empty(box.Engine().ManagedTargets);
                    break;
                case 9:
                {
                    var mod = new[] { "P1", "P2", "W1", "W2", "V1", "M1", "G1" }[random.Next(7)];
                    await box.Engine().RemoveModAsync(Sandbox.IdOf(mod), null, Ct);
                    Assert.DoesNotContain(Sandbox.IdOf(mod), box.Engine().ManagedOwners.Values);
                    break;
                }
                case 10:
                {
                    var engine = box.Engine();
                    box.Fs.FailAt = random.Next(50);
                    box.Fs.FailWith = random.Next(2) == 0 ? Errors.SharingViolation() : new UnauthorizedAccessException();
                    try { await engine.ApplyAsync(RandomDesired(), null, Ct); }
                    catch (DeploymentException) { }
                    await box.Engine().RecoverAsync(Ct);
                    break;
                }
                default:
                {
                    var target = box.Install.Resolve(RandomDesired().FirstOrDefault()?.Target ?? InstallTarget.Create(TargetRoot.Game, "ReadyOrNot/readme.txt"));
                    if (!File.Exists(target)) WriteFromOutside(target, $"FOREIGN {counter++}");
                    break;
                }
            }

            Assert.True(libraryMods == Snapshot(Path.Combine(box.Library, "mods")), $"{label}: a library file changed");
            Assert.False(box.HasJournal, label);
            Assert.Empty(Directory.GetFiles(box.Root, "*.ronmods-*", SearchOption.AllDirectories));
            var present = Directory.GetFiles(box.Root, "*", SearchOption.AllDirectories)
                .Where(f => !f.StartsWith(box.State, StringComparison.Ordinal)).Select(File.ReadAllText).ToHashSet();
            foreach (var content in foreign) Assert.True(present.Contains(content), $"{label}: the file with content '{content}' is lost");
            foreach (var target in box.Engine().ManagedTargets)
                if (File.Exists(box.Install.Resolve(target)) && foreign.Contains(File.ReadAllText(box.Install.Resolve(target))))
                    Assert.Contains(box.Engine().CheckDrift(), d => d.Target.Equals(target));

            if (cleanedUp)
            {
                foreach (var dir in Directory.GetDirectories(box.Game, "*", SearchOption.AllDirectories).Concat(Directory.GetDirectories(box.AppData, "*", SearchOption.AllDirectories)))
                    Assert.True(pristineDirs.Contains(dir) || Directory.EnumerateFileSystemEntries(dir).Any(), $"{label}: empty folder left behind: {dir}");
            }
            if (applied is not null)
            {
                foreach (var file in applied)
                {
                    var content = File.ReadAllText(box.Install.Resolve(file.Target));
                    var expected = File.ReadAllText(file.SourcePath);
                    Assert.True(content == expected || (file.Target.Root == TargetRoot.LocalAppData && foreign.Contains(content)), $"{label}: {file.Target} has '{content}'");
                }
                Assert.False(box.Engine().Preview(applied).HasChanges, $"{label}: applying twice must change nothing");
                Assert.Empty(box.Engine().CheckDrift());
            }
        }

        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Contains(File.ReadAllText(box.A(Sandbox.PlayerSave)), foreign);
    }

    private static string Snapshot(string folder) => string.Join('\n',
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => $"{f} = {File.ReadAllText(f)}"));
}
