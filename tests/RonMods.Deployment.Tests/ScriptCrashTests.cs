using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>Stops every kind of run that moves player files at every disk call. Afterwards each of them exists exactly once.</summary>
public abstract class ScriptCrashBase
{
    private protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private protected static readonly string[] Player =
        ["PLAYER main", "PLAYER config", "PLAYER state", "PLAYER save", "PLAYER settings", "PLAYER kept earlier"];

    private protected static async Task<(ScriptBox Box, string Untouched, string Before)> Prepare(string action, bool split)
    {
        var box = new ScriptBox();
        // Everything a later step wants must be in the library before the first snapshot.
        box.Foo(); box.Foo("v2"); box.Loader(); box.Loader("5"); box.Box.Pak(1, "P");
        ScriptBox.Write(box.InMods("Own/Scripts/main.lua"), "own");
        ScriptBox.Write(box.InMods("Foo/notes.txt"), "there before us");
        var untouched = box.Box.Snapshot();
        if (split) box.SplitVolumes();
        await box.Apply([.. box.Loader(), .. box.Foo(), box.Box.Pak(1, "P")]);
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main");
        ScriptBox.Write(box.InMods("Foo/Scripts/config.lua"), "PLAYER config");
        ScriptBox.Write(box.InMods("Foo/state.txt"), "PLAYER state");
        ScriptBox.Write(box.InMods("Foo/saves/a.bin"), "PLAYER save");
        ScriptBox.Write(box.InRoot("UE4SS-settings.ini"), "PLAYER settings");
        ScriptBox.Write(box.InRoot("UE4SS.log"), "log 1");
        if (action.StartsWith("on", StringComparison.Ordinal))
        {
            await box.Apply();
            ScriptBox.Write(box.Stored("Foo/made.txt"), "PLAYER kept earlier");
        }
        else
        {
            ScriptBox.Write(box.Stored("Foo/Scripts/config.lua"), "PLAYER kept earlier");
            ScriptBox.Write(box.Stored("UE4SS/_日志/UE4SS.log"), "log 0");
        }
        return (box, untouched, box.Snapshot());
    }

    private protected static Task Act(string action, ScriptBox box, IDeploymentEngine engine)
    {
        if (action is "layout") box.Layout = Ue4ssLayout.Old;
        try
        {
            return action switch
            {
                "off" => engine.ApplyAsync([box.Box.Pak(1, "P")], null, Ct),
                "restore" => engine.RestoreAllAsync(null, Ct),
                "remove" => engine.RemoveModAsync(Sandbox.IdOf("Foo"), null, Ct),
                "on" => engine.ApplyAsync([.. box.Loader(), .. box.Foo()], null, Ct),
                _ => engine.ApplyAsync([.. box.Loader("5"), .. box.Foo("v2")], null, Ct),
            };
        }
        finally
        {
            box.Layout = Ue4ssLayout.New;
        }
    }

    private protected static async Task<(string After, int Calls)> CleanRun(string action, bool split)
    {
        var (box, _, before) = await Prepare(action, split);
        using (box)
        {
            var engine = box.Box.Engine();
            await Act(action, box, engine);
            box.AssertOnce(action, Player);
            Assert.NotEqual(before, box.Snapshot());
            return (box.Snapshot(), box.Box.Fs.Calls);
        }
    }

    /// <summary>Before any recovery: whatever happened, a complete copy is somewhere.</summary>
    private protected static void AssertNothingLost(ScriptBox box, string label)
    {
        var all = box.Contents();
        foreach (var content in Player) Assert.True(all[content].Any(), $"{label}: '{content}' is gone");
    }

    /// <summary>
    /// A sandbox that is back in the prepared state is used again: preparing takes most of the time. Every sixth one,
    /// and every one whose run was committed, is instead taken to the end.
    /// </summary>
    private protected sealed class Boxes(string action, bool split) : IDisposable
    {
        private (ScriptBox Box, string Untouched, string Before)? _current;
        private int _checks;

        public async Task<(ScriptBox Box, string Before)> Next()
        {
            _current ??= await Prepare(action, split);
            return (_current.Value.Box, _current.Value.Before);
        }

        public async Task<string> Check(string after, string label)
        {
            var (box, untouched, before) = _current!.Value;
            var now = box.Snapshot();
            var toTheEnd = now != before || _checks++ % 6 == 0;
            await CheckEnd(box, now, toTheEnd ? untouched : null, before, after, label);
            if (toTheEnd) Dispose();
            return now;
        }

        public void Dispose()
        {
            _current?.Box.Dispose();
            _current = null;
        }
    }

    private static async Task CheckEnd(ScriptBox box, string now, string? untouched, string before, string after, string label)
    {
        Assert.True(now == before || now == after, $"{label}: neither before nor after.\n--- now\n{now}\n--- before\n{before}\n--- after\n{after}");
        box.AssertOnce(label, Player);
        Assert.False(box.Box.HasJournal, label);
        Assert.Empty(Directory.GetFiles(box.Box.Root, "*.ronmods-*", SearchOption.AllDirectories));
        Assert.Null(await box.Box.Engine().RecoverAsync(Ct));
        if (untouched is null) return;
        await box.Restore();
        Assert.True(untouched == box.Box.Snapshot(), $"{label}: restore did not bring back the untouched game.\n{box.Box.Snapshot()}");
        box.AssertOnce(label + ", restored", Player);
    }
}

public class ScriptCrashTests : ScriptCrashBase
{
    // Every call is covered for each kind of run; where the other volume setting covers it already, every fourth is enough.
    [Theory]
    [InlineData("off", false, 4)]
    [InlineData("off", true, 1)]
    [InlineData("restore", true, 1)]
    [InlineData("remove", false, 1)]
    [InlineData("on", false, 1)]
    [InlineData("on newer", true, 1)]
    [InlineData("update", false, 4)]
    [InlineData("update", true, 1)]
    [InlineData("layout", false, 1)]
    [InlineData("layout", true, 4)]
    public async Task A_crash_at_any_disk_call_leaves_every_player_file_exactly_once(string action, bool split, int stride)
    {
        var (after, calls) = await CleanRun(action, split);
        using var boxes = new Boxes(action, split);
        var (sawBefore, sawAfter) = (false, false);
        for (var crashAt = 0; crashAt < calls; crashAt += stride)
        {
            var (box, before) = await boxes.Next();
            var label = $"{action} split={split} crash at {crashAt}";
            var engine = box.Box.Engine();
            box.Box.Fs.CrashAt = crashAt;
            await Assert.ThrowsAnyAsync<Exception>(() => Act(action, box, engine));
            AssertNothingLost(box, label);
            await box.Box.Engine().RecoverAsync(Ct);
            var now = await boxes.Check(after, label);
            sawBefore |= now == before;
            sawAfter |= now == after;
        }
        Assert.True(sawBefore && (sawAfter || stride > 1));
    }
}

public class ScriptErrorTests : ScriptCrashBase
{
    [Theory]
    [InlineData("off", true)]
    [InlineData("on newer", false)]
    [InlineData("update", true)]
    [InlineData("layout", false)]
    public async Task An_error_at_any_disk_call_rolls_back_or_finishes(string action, bool split)
    {
        var (after, calls) = await CleanRun(action, split);
        using var boxes = new Boxes(action, split);
        Exception[] errors = [Errors.SharingViolation(), new UnauthorizedAccessException(), Errors.DiskFull()];
        for (var failAt = 0; failAt < calls; failAt++)
        {
            var (box, before) = await boxes.Next();
            var label = $"{action} split={split} error at {failAt}";
            var engine = box.Box.Engine();
            box.Box.Fs.FailAt = failAt;
            box.Box.Fs.FailWith = errors[failAt % errors.Length];
            try
            {
                await Act(action, box, engine);
                await box.Box.Engine().RecoverAsync(Ct);
                Assert.True(box.Snapshot() == after, label);
            }
            catch (DeploymentException)
            {
                Assert.True(box.Snapshot() == before, $"{label}: not rolled back");
            }
            await boxes.Check(after, label);
        }
    }
}

public class ScriptCrashDuringRecoveryTests : ScriptCrashBase
{
    [Theory]
    [InlineData("off", true, 14)]
    [InlineData("on newer", false, 14)]
    [InlineData("layout", true, 20)]
    public async Task A_crash_during_recovery_is_recovered_too(string action, bool split, int stride)
    {
        var (after, calls) = await CleanRun(action, split);
        using var boxes = new Boxes(action, split);
        for (var crashAt = 3; crashAt < calls; crashAt += stride)
        {
            // Every third call of the recovery, shifted each time.
            for (var recoveryCrashAt = crashAt % 3; ; recoveryCrashAt += 3)
            {
                var (box, _) = await boxes.Next();
                var label = $"{action} split={split} crash at {crashAt}, recovery crash at {recoveryCrashAt}";
                var engine = box.Box.Engine();
                box.Box.Fs.CrashAt = crashAt;
                await Assert.ThrowsAnyAsync<Exception>(() => Act(action, box, engine));
                var interrupted = box.Box.Engine();
                box.Box.Fs.CrashAt = recoveryCrashAt;
                try { await interrupted.RecoverAsync(Ct); }
                catch (Exception) when (box.Box.Fs.Dead) { }
                var finished = !box.Box.Fs.Dead;
                AssertNothingLost(box, label);
                await box.Box.Engine().RecoverAsync(Ct);
                await boxes.Check(after, label);
                if (finished) break;
            }
        }
    }
}

public class ScriptRandomTests : ScriptCrashBase
{
    /// <summary>
    /// Random versions, layouts, edits by the player, files made by the mods, crashes and errors. After every step each
    /// thing the player or a mod wrote is on disk exactly once, and what was there before us is where it was.
    /// </summary>
    [Theory]
    [InlineData(20261223, false)]
    [InlineData(42, true)]
    [InlineData(1144200, false)]
    [InlineData(99, true)]
    public async Task Random_sequences_keep_every_player_file(int seed, bool split)
    {
        var random = new Random(seed);
        using var box = new ScriptBox();
        foreach (var version in new[] { "v1", "v2" }) { box.Foo(version); box.Foo(version, "Bar"); }
        foreach (var version in new[] { "4", "5" }) box.Loader(version);
        box.Box.Pak(1, "P");
        ScriptBox.Write(box.InMods("Own/Scripts/main.lua"), "own");
        ScriptBox.Write(box.InMods("Bar/notes.txt"), "there before us");
        ScriptBox.Write(box.InRoot("imgui.ini", Ue4ssLayout.Old), "of another tool");
        var untouched = box.Box.Snapshot();
        if (split) box.SplitVolumes();
        var player = new HashSet<string>();
        var counter = 0;

        DesiredFile[] Desired()
        {
            box.Layout = random.Next(4) == 0 ? Ue4ssLayout.Old : Ue4ssLayout.New;
            var files = new List<DesiredFile>();
            if (random.Next(4) > 0) files.AddRange(box.Loader(random.Next(2) == 0 ? "4" : "5"));
            if (random.Next(3) > 0) files.AddRange(box.Foo(random.Next(2) == 0 ? "v1" : "v2"));
            if (random.Next(3) > 0) files.AddRange(box.Foo(random.Next(2) == 0 ? "v1" : "v2", "Bar"));
            if (random.Next(2) == 0) files.Add(box.Box.Pak(1, "P"));
            return [.. files];
        }

        // As in the game: a mod only runs, and its files are only edited, where it is installed.
        string[] ScriptFolders() => box.Box.Engine().ManagedTargets.Select(t => (Name: Ue4ssPaths.ModFolder(t), Path: box.Box.Install.Resolve(t)))
            .Where(t => t.Name is "Foo" or "Bar" && File.Exists(t.Path)).Select(t => t.Path[..(t.Path.Replace('\\', '/').IndexOf($"/Mods/{t.Name}/", StringComparison.Ordinal) + 9)])
            .Distinct().Order(StringComparer.Ordinal).ToArray();

        void PlayerWrites(string path)
        {
            if (File.Exists(path)) player.Remove(File.ReadAllText(path));
            var content = $"PLAYER {counter++}";
            ScriptBox.Write(path, content);
            player.Add(content);
        }

        for (var step = 0; step < 110; step++)
        {
            var label = $"seed {seed} step {step}";
            DesiredFile[]? applied = null;
            switch (random.Next(11))
            {
                case 0 or 1 or 2:
                    applied = Desired();
                    await box.Apply(applied);
                    break;
                case 3 or 4 or 5:
                {
                    var folders = ScriptFolders();
                    if (folders.Length == 0) break;
                    string[] names = ["Scripts/main.lua", "Scripts/config.lua", "Scripts/util.lua", "Scripts/old.lua", "Scripts/extra.lua", "state.txt", "enabled.txt", "saves/a.bin", "saves/deep/b.txt", "index.json", "_旧版/x.txt"];
                    PlayerWrites(Path.Combine(folders[random.Next(folders.Length)], names[random.Next(names.Length)]));
                    break;
                }
                case 6:
                {
                    var settings = box.Box.Engine().ManagedTargets.Where(t => t.RelativePath.EndsWith("UE4SS-settings.ini")).Select(box.Box.Install.Resolve).FirstOrDefault(File.Exists);
                    if (settings is null) break;
                    PlayerWrites(settings);
                    ScriptBox.Write(Path.Combine(Path.GetDirectoryName(settings)!, "UE4SS.log"), "log " + counter++);
                    break;
                }
                case 7:
                {
                    var engine = box.Box.Engine();
                    box.Box.Fs.CrashAt = random.Next(90);
                    try { await engine.ApplyAsync(Desired(), null, Ct); }
                    catch (Exception) when (box.Box.Fs.Dead) { }
                    if (random.Next(2) == 0)
                    {
                        var interrupted = box.Box.Engine();
                        box.Box.Fs.CrashAt = random.Next(20);
                        try { await interrupted.RecoverAsync(Ct); }
                        catch (Exception) when (box.Box.Fs.Dead) { }
                    }
                    await box.Box.Engine().RecoverAsync(Ct);
                    break;
                }
                case 8:
                {
                    var engine = box.Box.Engine();
                    box.Box.Fs.FailAt = random.Next(90);
                    try { await engine.ApplyAsync(Desired(), null, Ct); }
                    catch (DeploymentException) { }
                    await box.Box.Engine().RecoverAsync(Ct);
                    break;
                }
                case 9 when random.Next(2) == 0:
                    await box.Box.Engine().RemoveModAsync(Sandbox.IdOf("Foo"), null, Ct);
                    Assert.DoesNotContain(Sandbox.IdOf("Foo"), box.Box.Engine().ManagedOwners.Values);
                    break;
                case 9:
                    await box.Restore();
                    Assert.True(untouched == box.Box.Snapshot(), $"{label}: not the untouched game\n{box.Box.Snapshot()}");
                    break;
                default:
                {
                    // The player deletes one of our unchanged files.
                    var ours = box.Box.Engine().ManagedTargets.Select(box.Box.Install.Resolve).Where(f => File.Exists(f) && File.ReadAllText(f).StartsWith("MOD ", StringComparison.Ordinal)).OrderBy(f => f.Replace('\\', '/'), StringComparer.Ordinal).ToArray();
                    if (ours.Length > 0) File.Delete(ours[random.Next(ours.Length)]);
                    break;
                }
            }

            box.AssertOnce(label, [.. player]);
            Assert.False(box.Box.HasJournal, label);
            Assert.Empty(Directory.GetFiles(box.Box.Root, "*.ronmods-*", SearchOption.AllDirectories));
            Assert.Equal("there before us", File.ReadAllText(box.InMods("Bar/notes.txt", Ue4ssLayout.New)));
            Assert.Equal("of another tool", File.ReadAllText(box.InRoot("imgui.ini", Ue4ssLayout.Old)));
            if (applied is null) continue;
            foreach (var file in applied)
            {
                var content = File.ReadAllText(box.Box.Install.Resolve(file.Target));
                Assert.True(content == File.ReadAllText(file.SourcePath) || (file.KeepsPlayerChanges && player.Contains(content)), $"{label}: {file.Target} has '{content}'");
            }
            Assert.False(box.Box.Engine().Preview(applied).NeedsApply, $"{label}: applying twice must change nothing");
        }
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
        box.AssertOnce("end", [.. player]);
        Assert.True(player.Count > 10);
    }
}
