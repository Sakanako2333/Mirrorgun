using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>
/// Stops or fails every kind of run with ReShade, a preset mod or both in it at every disk call. Several classes, because the
/// tests of one class run one after the other.
/// </summary>
public class ReShadeCrashTests
{
    [Theory]
    [InlineData("on", false)]
    [InlineData("on", true)]
    public Task A_run_that_brings_them_is_undone_or_finished(string action, bool split) => ReShadeCrash.Everywhere(action, split);
}

public class ReShadeUpdateCrashTests
{
    [Theory]
    [InlineData("update", false)]
    [InlineData("update", true)]
    [InlineData("update replaced", true)]
    public Task An_update_is_undone_or_finished(string action, bool split) => ReShadeCrash.Everywhere(action, split);
}

public class ReShadeDowngradeCrashTests
{
    [Fact]
    public Task Going_back_to_an_older_version_is_undone_or_finished() => ReShadeCrash.Everywhere("back", split: false);
}

public class ReShadeRemovalCrashTests
{
    [Theory]
    [InlineData("off", false)]
    [InlineData("restore", true)]
    [InlineData("remove mod", true)]
    [InlineData("restore replaced", false)]
    public Task A_run_that_takes_them_out_is_undone_or_finished(string action, bool split) => ReShadeCrash.Everywhere(action, split);
}

public class ReShadeRecoveryTests
{
    [Theory]
    [InlineData("off", true)]
    [InlineData("on", false)]
    [InlineData("update", false)]
    public Task A_recovery_that_is_interrupted_is_recovered_too(string action, bool split) => ReShadeCrash.InRecovery(action, split);
}

internal static class ReShadeCrash
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The settings, a changed preset, one the player made, and a shader that was there before the mod's.
    private static readonly string[] Player = ["PLAYER ini", "PLAYER look", "PLAYER mine", "PLAYER old shader"];
    private const string OtherTool = "other tool";

    /// <summary>The player changed settings and preset, and the game wrote its log.</summary>
    private static async Task<(ReShadeBox Box, string Untouched, string Before)> Prepare(string action, bool split)
    {
        var box = new ReShadeBox();
        box.Core(); box.Core("2"); box.Look(); box.Look("2"); box.Sound();
        Sandbox.Outside(box.Preset("Mine.ini"), "PLAYER mine");
        Sandbox.Outside(box.Shader, "PLAYER old shader");
        var untouched = box.Box.Snapshot();
        if (split) box.Scripts.SplitVolumes();
        await box.Apply([.. box.Core(), .. box.Look(), box.Sound()]);
        Sandbox.Outside(box.Ini, "PLAYER ini");
        Sandbox.Outside(box.Preset(), "PLAYER look");
        Sandbox.Outside(box.Log, "log 1");
        if (action.EndsWith("replaced", StringComparison.Ordinal)) Sandbox.Outside(box.Dll, OtherTool);
        if (action == "back")
        {
            await box.Apply([.. box.Core("2"), .. box.Look("2"), box.Sound()]);
        }
        else if (action == "on") await box.Apply(box.Sound());
        else Sandbox.Outside(box.StoredLog, "log 0");
        return (box, untouched, box.Scripts.Snapshot());
    }

    /// <param name="action">With "replaced" at the end, another program has put its dll over ours before the run.</param>
    /// <param name="without">As if ReShade itself were not in the library.</param>
    private static Task Act(string action, ReShadeBox box, IDeploymentEngine engine, bool without = false)
    {
        DesiredFile[]? files = action.Replace(" replaced", "") switch
        {
            "off" => [box.Sound()],
            "on" or "back" => [.. box.Core(), .. box.Look(), box.Sound()],
            "update" => [.. box.Core("2"), .. box.Look("2"), box.Sound()],
            _ => null,
        };
        if (files is not null && action is "update" or "back" && !without) return Sandbox.ApplyAround(engine, files!);
        if (files is not null) return engine.ApplyAsync(without ? [.. files.Where(f => f.Kind != FileKind.ReShadeCore)] : files, null, Ct);
        return action == "remove mod" ? engine.RemoveModAsync(ReShadeBox.LookId, null, Ct) : engine.RestoreAllAsync(null, Ct);
    }

    public static async Task Everywhere(string action, bool split)
    {
        var replaced = action.EndsWith("replaced", StringComparison.Ordinal);
        string after;
        int calls;
        {
            var (box, _, before) = await Prepare(action, split);
            using var _box = box;
            await Act(action, box, box.Box.Engine());
            (after, calls) = (box.Scripts.Snapshot(), box.Box.Fs.Calls);
            Assert.NotEqual(before, after);
        }
        // A refused file of ReShade leaves only ReShade out.
        string? without = null;
        // One that is there and cannot be replaced stays, with all the rest of it.
        var stayed = new List<string>();
        foreach (var mod in action is "update" or "back" ? new[] { IModStore.ReShadeId, ReShadeBox.LookId } : [])
        {
            var (box, _, _) = await Prepare(action, split);
            using var _box = box;
            await Sandbox.ApplyAround(box.Box.Engine(), action == "back" ? [.. box.Core(), .. box.Look(), box.Sound()] : [.. box.Core("2"), .. box.Look("2"), box.Sound()], mod);
            stayed.Add(box.Scripts.Snapshot());
        }
        if (action is "on" or "update" or "back")
        {
            var (box, _, _) = await Prepare(action, split);
            using var _box = box;
            await Act(action, box, box.Box.Engine(), without: true);
            without = box.Scripts.Snapshot();
        }
        var (sawBefore, sawAfter, sawWithout) = (false, false, false);
        for (var at = 0; at < calls; at++)
            foreach (var error in new Exception?[] { null, Errors.SharingViolation(), new UnauthorizedAccessException() })
            {
                // Only a refused file makes a difference between the two errors.
                if (error is IOException && (without is null || split)) continue;
                var crash = error is null;
                var label = $"{action} split={split} {error?.GetType().Name ?? "crash"} at {at}";
                var (box, untouched, before) = await Prepare(action, split);
                using var _box = box;
                var engine = box.Box.Engine();
                if (crash) box.Box.Fs.CrashAt = at;
                else (box.Box.Fs.FailAt, box.Box.Fs.FailWith) = (at, error!);
                try { await Act(action, box, engine); }
                catch (Exception e) when (box.Box.Fs.Dead || e is DeploymentException) { }
                var contents = box.Scripts.Contents();
                foreach (var content in Player) Assert.True(contents[content].Any(), $"{label}: '{content}' is gone");
                await box.Box.Engine().RecoverAsync(Ct);

                var now = box.Scripts.Snapshot();
                Assert.True(now == before || now == after || (!crash && (now == without || stayed.Contains(now))), $"{label}: neither before nor after.\n--- now\n{now}\n--- before\n{before}\n--- after\n{after}");
                sawBefore |= now == before;
                sawAfter |= now == after;
                sawWithout |= stayed.Count > 0 ? stayed.Contains(now) : now == without;
                if (replaced) Assert.Equal(OtherTool, File.ReadAllText(box.Dll));
                box.Scripts.AssertOnce(label, Player);
                Assert.False(box.Box.HasJournal, label);
                Assert.Empty(Directory.GetFiles(box.Box.Root, "*.ronmods-*", SearchOption.AllDirectories));
                // The same files as after a crash, whose end is looked at below.
                if (!crash) continue;
                await box.Restore();
                if (replaced)
                {
                    // It stays, with the settings and the log beside it.
                    Assert.Equal((OtherTool, "PLAYER ini"), (File.ReadAllText(box.Dll), File.ReadAllText(box.Ini)));
                    box.Scripts.AssertOnce(label + ", restored", Player);
                    File.Delete(box.Ini);
                    File.Delete(box.Dll);
                    File.Delete(box.Log);
                }
                Assert.True(untouched == box.Box.Snapshot(), $"{label}: not the untouched game\n{box.Box.Snapshot()}");
                if (!replaced) box.Scripts.AssertOnce(label + ", restored", Player);
            }
        Assert.True(sawBefore && sawAfter && (without is null || sawWithout));
    }

    public static async Task InRecovery(string action, bool split)
    {
        for (var crashAt = 1; ; crashAt += 4)
        {
            for (var recoveryCrashAt = 0; ; recoveryCrashAt += 2)
            {
                var (box, untouched, _) = await Prepare(action, split);
                using var _box = box;
                var engine = box.Box.Engine();
                box.Box.Fs.CrashAt = crashAt;
                try
                {
                    await Act(action, box, engine);
                    Assert.True(crashAt > 12);
                    return;
                }
                catch (Exception) when (box.Box.Fs.Dead)
                {
                }
                var interrupted = box.Box.Engine();
                box.Box.Fs.CrashAt = recoveryCrashAt;
                try { await interrupted.RecoverAsync(Ct); }
                catch (Exception) when (box.Box.Fs.Dead) { }
                var finished = !box.Box.Fs.Dead;
                await box.Box.Engine().RecoverAsync(Ct);
                box.Scripts.AssertOnce($"{action} {crashAt} {recoveryCrashAt}", Player);
                await box.Restore();
                Assert.Equal(untouched, box.Box.Snapshot());
                box.Scripts.AssertOnce($"{action} {crashAt} {recoveryCrashAt}, restored", Player);
                if (finished) break;
            }
        }
    }

}

public class ReShadeRandomTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Random runs, versions, edits, choices of a preset, crashes, and other tools that put their dll there or take it away.
    /// The dll of another tool and what the player made always stay, and nothing anybody wrote is ever lost.
    /// </summary>
    [Theory]
    [InlineData(81, false)]
    [InlineData(690100, true)]
    public async Task Random_sequences_lose_nothing(int seed, bool split)
    {
        var random = new Random(seed);
        using var box = new ReShadeBox();
        foreach (var version in new[] { "1", "2", "3" }) { box.Core(version); box.Look(version); }
        box.Sound(); box.Bank.Loader();
        if (split) box.Scripts.SplitVolumes();
        var written = new HashSet<string>();
        var (counter, foreignRuns, choices) = (0, 0, 0);
        // The dll of another tool; over ours, it ends our record.
        string? foreign = null;

        void PlayerWrites(string path, string content)
        {
            if (File.Exists(path)) written.Remove(File.ReadAllText(path));
            Sandbox.Outside(path, content);
            written.Add(content);
        }

        bool IsOurs(string target) => box.Box.Engine().ManagedTargets.Contains(InstallTarget.Create(TargetRoot.Game, target));

        DesiredFile[] Desired()
        {
            var version = random.Next(1, 4).ToString();
            var files = new List<DesiredFile>();
            if (random.Next(3) > 0) files.AddRange(box.Core(version));
            if (random.Next(3) > 0) files.AddRange(box.Look(random.Next(1, 4).ToString()));
            if (random.Next(3) == 0) files.AddRange(box.Bank.Loader());
            if (random.Next(2) == 0) files.Add(box.Sound());
            return [.. files];
        }

        var mine = 0;
        for (var step = 0; step < 600; step++)
        {
            var label = $"seed {seed} step {step}";
            switch (random.Next(13))
            {
                case 0 or 1 or 2:
                    var applied = Desired();
                    await box.Apply(applied);
                    if (foreign is not null && applied.Any(f => f.Kind == FileKind.ReShadeCore)) foreignRuns++;
                    Assert.False(box.Box.Engine().Preview(applied).NeedsApply, $"{label}: applying twice must change nothing");
                    break;
                case 3 when IsOurs(ReShadePaths.Dll):
                    PlayerWrites(box.Ini, $"PLAYER ini {counter++}");
                    break;
                case 4 or 5 when IsOurs(ReShadePaths.Presets + "/Look.ini"):
                    PlayerWrites(box.Preset(random.Next(3) == 0 && File.Exists(box.Preset("Only.ini")) ? "Only.ini" : "Look.ini"), $"PLAYER look {counter++}");
                    break;
                case 6 when mine < 5:
                    PlayerWrites(box.Preset($"Mine {mine++}.ini"), $"PLAYER mine {counter++}");
                    break;
                case 7 when !File.Exists(box.Dll) || IsOurs(ReShadePaths.Dll):
                    PlayerWrites(box.Dll, $"PLAYER dll {counter++}");
                    foreign = File.ReadAllText(box.Dll);
                    break;
                case 8 when File.Exists(box.Dll):
                    written.Remove(File.ReadAllText(box.Dll));
                    File.Delete(box.Dll);
                    foreign = null;
                    break;
                case 9 or 10 or 12:
                {
                    var engine = box.Box.Engine();
                    var choosing = random.Next(3) == 0 && File.Exists(box.Ini);
                    if (random.Next(2) == 0) box.Box.Fs.CrashAt = random.Next(choosing ? 6 : 50);
                    else box.Box.Fs.FailAt = random.Next(choosing ? 6 : 50);
                    var before = choosing ? File.ReadAllText(box.Ini) : "";
                    try
                    {
                        if (choosing) engine.ChooseReShadePreset("Look.ini");
                        else await engine.ApplyAsync(Desired(), null, Ct);
                    }
                    catch (Exception e) when (box.Box.Fs.Dead || e is DeploymentException) { }
                    await box.Box.Engine().RecoverAsync(Ct);
                    if (choosing && File.ReadAllText(box.Ini) is var chosen && chosen != before)
                    {
                        Assert.Contains(@"PresetPath=.\reshade-presets\Look.ini", chosen);
                        if (written.Remove(before)) written.Add(chosen);
                        choices++;
                    }
                    break;
                }
                case 11:
                    await (random.Next(3) switch { 0 => box.Restore(), 1 => box.Remove(IModStore.ReShadeId), _ => box.Remove(ReShadeBox.LookId) });
                    break;
            }
            box.Scripts.AssertOnce(label, [.. written]);
            for (var i = 0; i < mine; i++) Assert.True(File.Exists(box.Preset($"Mine {i}.ini")), label);
            if (foreign is not null) Assert.True(foreign == File.ReadAllText(box.Dll), $"{label}: the dll of the other tool was touched");
            Assert.False(File.Exists(box.Box.Original(ReShadePaths.Dll)), label);
            Assert.DoesNotContain(box.Box.SupersededFiles, f => f.EndsWith("dxgi.dll", StringComparison.Ordinal));
            Assert.False(box.Box.HasJournal, label);
            Assert.Empty(Directory.GetFiles(box.Box.Game, "*.ronmods-*", SearchOption.AllDirectories));
        }
        Assert.True(counter > 40 && foreignRuns > 5 && choices > 2, $"{counter} writes, {foreignRuns} runs beside another tool, {choices} choices");
        await box.Restore();
        Assert.False(Directory.Exists(box.Box.G(ReShadePaths.ShaderRoot)));
        Assert.Equal(mine, Directory.GetFiles(box.Box.G(ReShadePaths.Presets)).Length);
    }
}
