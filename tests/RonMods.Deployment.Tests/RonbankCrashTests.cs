using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>Stops or fails every kind of run with ronbank in it at every disk call.</summary>
public class RonbankCrashTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Player = ["PLAYER ini"];
    private const string OtherTool = "other tool";

    /// <summary>The player changed the settings, and the game wrote its log.</summary>
    private static async Task<(RonbankBox Box, string Untouched, string Before)> Prepare(string action, bool split)
    {
        var box = new RonbankBox();
        box.Loader(); box.Loader("2"); box.Sound(); box.Pak();
        var untouched = box.Box.Snapshot();
        if (split) box.Scripts.SplitVolumes();
        await box.Apply([.. box.Loader(), box.Sound()]);
        Sandbox.Outside(box.Ini, "PLAYER ini");
        Sandbox.Outside(box.Log, "log 1");
        if (action.EndsWith("replaced", StringComparison.Ordinal)) Sandbox.Outside(box.Dll, OtherTool);
        if (action.StartsWith("on", StringComparison.Ordinal)) await box.Apply(box.Sound());
        else Sandbox.Outside(box.StoredLog, "log 0");
        return (box, untouched, box.Scripts.Snapshot());
    }

    /// <param name="action">With "replaced" at the end, another program has put its dll over ours before the run.</param>
    private static Task Act(string action, RonbankBox box, IDeploymentEngine engine) => action.Replace(" replaced", "") switch
    {
        "without" => engine.ApplyAsync([box.Sound(), box.Pak()], null, Ct),
        "off" => engine.ApplyAsync([box.Sound()], null, Ct),
        "restore" => engine.RestoreAllAsync(null, Ct),
        "remove" => engine.RemoveModAsync(IModStore.BankLoaderId, null, Ct),
        "on" => engine.ApplyAsync([.. box.Loader(), box.Sound(), box.Pak()], null, Ct),
        // Of a replaced dll nothing is touched, so something else has to change.
        _ => Sandbox.ApplyAround(engine, action.EndsWith("replaced", StringComparison.Ordinal) ? [.. box.Loader("2"), box.Sound(), box.Pak()] : [.. box.Loader("2"), box.Sound()]),
    };

    [Theory]
    [InlineData("off", false)]
    [InlineData("off", true)]
    [InlineData("restore", true)]
    [InlineData("remove", false)]
    [InlineData("on", false)]
    [InlineData("on newer", true)]
    [InlineData("update", false)]
    [InlineData("update", true)]
    [InlineData("update replaced", true)]
    [InlineData("restore replaced", false)]
    public async Task A_run_that_stops_anywhere_is_undone_or_finished(string action, bool split)
    {
        string after;
        int calls;
        {
            var (box, _, before) = await Prepare(action, split);
            using var _box = box;
            await Act(action, box, box.Box.Engine());
            (after, calls) = (box.Scripts.Snapshot(), box.Box.Fs.Calls);
            Assert.NotEqual(before, after);
        }
        // A refused file of ronbank leaves only ronbank out. One that is there and cannot be replaced stays, with all the rest of it.
        string? without = null;
        if (action.StartsWith("on", StringComparison.Ordinal) || action == "update")
        {
            var (box, _, _) = await Prepare(action, split);
            using var _box = box;
            if (action == "update") await Sandbox.ApplyAround(box.Box.Engine(), [box.Sound()], IModStore.BankLoaderId);
            else await Act(action == "on" ? "without" : "off", box, box.Box.Engine());
            without = box.Scripts.Snapshot();
        }
        var (sawBefore, sawAfter, sawWithout) = (false, false, false);
        for (var at = 0; at < calls; at++)
            foreach (var crash in new[] { true, false })
            {
                var label = $"{action} split={split} {(crash ? "crash" : "error")} at {at}";
                var (box, untouched, before) = await Prepare(action, split);
                using var _box = box;
                var engine = box.Box.Engine();
                if (crash) box.Box.Fs.CrashAt = at;
                else (box.Box.Fs.FailAt, box.Box.Fs.FailWith) = (at, at % 2 == 0 ? Errors.SharingViolation() : new UnauthorizedAccessException());
                try { await Act(action, box, engine); }
                catch (Exception e) when (box.Box.Fs.Dead || e is DeploymentException) { }
                foreach (var content in Player) Assert.True(box.Scripts.Places(content).Length > 0, $"{label}: '{content}' is gone");
                await box.Box.Engine().RecoverAsync(Ct);

                var now = box.Scripts.Snapshot();
                Assert.True(now == before || now == after || (!crash && now == without), $"{label}: neither before nor after.\n--- now\n{now}\n--- before\n{before}\n--- after\n{after}");
                sawBefore |= now == before;
                sawAfter |= now == after;
                sawWithout |= now == without;
                if (action.EndsWith("replaced", StringComparison.Ordinal)) Assert.Equal(OtherTool, File.ReadAllText(box.Dll));
                box.Scripts.AssertOnce(label, Player);
                Assert.False(box.Box.HasJournal, label);
                Assert.Empty(Directory.GetFiles(box.Box.Root, "*.ronmods-*", SearchOption.AllDirectories));
                await box.Restore();
                if (action.EndsWith("replaced", StringComparison.Ordinal))
                {
                    // It stays, with the settings and the log beside it.
                    Assert.Equal((OtherTool, "PLAYER ini"), (File.ReadAllText(box.Dll), File.ReadAllText(box.Ini)));
                    box.Scripts.AssertOnce(label + ", restored", Player);
                    File.Delete(box.Ini);
                    File.Delete(box.Dll);
                    File.Delete(box.Log);
                }
                Assert.True(untouched == box.Box.Snapshot(), $"{label}: not the untouched game\n{box.Box.Snapshot()}");
                if (!action.EndsWith("replaced", StringComparison.Ordinal)) box.Scripts.AssertOnce(label + ", restored", Player);
            }
        Assert.True(sawBefore && sawAfter && (without is null || sawWithout));
    }

    [Theory]
    [InlineData("off", true)]
    [InlineData("on", false)]
    [InlineData("update", false)]
    public async Task A_recovery_that_is_interrupted_is_recovered_too(string action, bool split)
    {
        for (var crashAt = 1; ; crashAt += 2)
        {
            for (var recoveryCrashAt = 0; ; recoveryCrashAt++)
            {
                var (box, untouched, _) = await Prepare(action, split);
                using var _box = box;
                var engine = box.Box.Engine();
                box.Box.Fs.CrashAt = crashAt;
                try
                {
                    await Act(action, box, engine);
                    Assert.True(crashAt > 8);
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

    /// <summary>
    /// Random runs, versions, edits, crashes, and other tools that put their dll there or take it away. The dll of
    /// another tool always stays where it is, and nothing anybody wrote is ever lost.
    /// </summary>
    [Theory]
    [InlineData(70, false)]
    [InlineData(1144200, true)]
    [InlineData(9485, false)]
    public async Task Random_sequences_lose_nothing(int seed, bool split)
    {
        var random = new Random(seed);
        using var box = new RonbankBox();
        foreach (var version in new[] { "1", "2", "3" }) box.Loader(version, settings: version != "3");
        box.Sound(); box.Pak();
        if (split) box.Scripts.SplitVolumes();
        var written = new HashSet<string>();
        var (counter, foreignRuns) = (0, 0);
        // The dll of another tool; over ours, it ends our record.
        string? foreign = null;
        var leftBeside = new HashSet<string>();

        void PlayerWrites(string path, string content)
        {
            if (File.Exists(path)) written.Remove(File.ReadAllText(path));
            Sandbox.Outside(path, content);
            written.Add(content);
        }

        DesiredFile[] Desired()
        {
            var version = random.Next(1, 4).ToString();
            var files = new List<DesiredFile>();
            if (random.Next(3) > 0) files.AddRange(box.Loader(version, settings: version != "3"));
            if (random.Next(2) == 0) files.Add(box.Sound());
            if (random.Next(2) == 0) files.Add(box.Pak());
            return [.. files];
        }

        for (var step = 0; step < 700; step++)
        {
            var label = $"seed {seed} step {step}";
            var ours = box.Box.Engine().ManagedTargets.Contains(InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll));
            switch (random.Next(9))
            {
                case 0 or 1 or 2:
                    var applied = Desired();
                    await box.Apply(applied);
                    if (foreign is not null && applied.Any(f => f.Kind == FileKind.BankLoader)) foreignRuns++;
                    Assert.False(box.Box.Engine().Preview(applied).NeedsApply, $"{label}: applying twice must change nothing");
                    break;
                case 3 when ours:
                    PlayerWrites(box.Ini, $"PLAYER ini {counter++}");
                    break;
                case 4 when !File.Exists(box.Dll) || ours:
                    if (File.Exists(box.Ini)) leftBeside.Add(File.ReadAllText(box.Ini));
                    PlayerWrites(box.Dll, $"PLAYER dll {counter++}");
                    foreign = File.ReadAllText(box.Dll);
                    break;
                case 5 when File.Exists(box.Dll):
                    written.Remove(File.ReadAllText(box.Dll));
                    File.Delete(box.Dll);
                    foreign = null;
                    break;
                case 6 or 7:
                {
                    var engine = box.Box.Engine();
                    if (random.Next(2) == 0) box.Box.Fs.CrashAt = random.Next(40);
                    else box.Box.Fs.FailAt = random.Next(40);
                    try { await engine.ApplyAsync(Desired(), null, Ct); }
                    catch (Exception e) when (box.Box.Fs.Dead || e is DeploymentException) { }
                    await box.Box.Engine().RecoverAsync(Ct);
                    break;
                }
                case 8:
                    await (random.Next(2) == 0 ? box.Restore() : box.Remove());
                    Assert.Equal(foreign is not null, File.Exists(box.Dll));
                    // Settings beside ours stay with a dll that another program put over it.
                    Assert.True(!File.Exists(box.Ini) || leftBeside.Contains(File.ReadAllText(box.Ini)) || written.Contains(File.ReadAllText(box.Ini)), label);
                    break;
            }
            box.Scripts.AssertOnce(label, [.. written]);
            if (foreign is not null) Assert.True(foreign == File.ReadAllText(box.Dll), $"{label}: the dll of the other tool was touched");
            // Settings that were left beside the other dll may be, the dll never.
            Assert.False(File.Exists(box.Box.Original(RonbankPaths.Dll)), label);
            Assert.DoesNotContain(box.Box.SupersededFiles, f => f.EndsWith("dsound.dll", StringComparison.Ordinal));
            Assert.False(box.Box.HasJournal, label);
        }
        Assert.True(counter > 25 && foreignRuns > 5, $"{counter} writes, {foreignRuns} runs beside another tool");
    }
}
