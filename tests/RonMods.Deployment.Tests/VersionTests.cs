using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>A script folder in several versions: each has its own settings, and what an update left to do is done with the next apply or not at all.</summary>
public abstract class VersionBase
{
    private protected static CancellationToken Ct => TestContext.Current.CancellationToken;
    private protected const string Kept = "Foo (版本 A)", Other = "Foo (版本 B)";

    private protected static DesiredFile[] Foo(ScriptBox box, string files, string? version) => [.. box.Loader(), .. box.Foo(files).Select(f => f with { Version = version })];

    private protected static IDeploymentEngine Engine(ScriptBox box, params ResetTask[] resets)
    {
        var engine = box.Box.Engine();
        engine.Settings = new(resets, []);
        return engine;
    }

    /// <summary>The mod was updated and has these versions now.</summary>
    private protected static ResetTask Reset(string id, params string[] versions) => new(id, Sandbox.IdOf("Foo"), "Foo", ["Foo"], versions.ToLookup(_ => "Foo", v => v), _ => false);

    private protected static Task Apply(ScriptBox box, DesiredFile[] files, params ResetTask[] resets) => Engine(box, resets).ApplyAsync(files, null, Ct);

    private protected static void Edit(ScriptBox box, string who)
    {
        foreach (var path in new[] { "Scripts/main.lua", "Scripts/config.lua", "state.txt", "saves/a.bin" }) ScriptBox.Write(box.InMods("Foo/" + path), $"PLAYER {who} {path}");
    }

    private protected static readonly string[] Edited = ["Scripts/main.lua", "Scripts/config.lua", "state.txt", "saves/a.bin"];

    private protected static string? Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;
}

public class VersionTests : VersionBase
{
    [Fact]
    public async Task Each_version_gets_back_what_was_changed_in_it()
    {
        using var box = new ScriptBox();
        box.Foo("v1"); box.Foo("v2"); box.Loader();
        var untouched = box.Box.Snapshot();
        await Apply(box, Foo(box, "v1", "A"));
        Edit(box, "a");
        await Apply(box, Foo(box, "v2", "B"));
        // v2 has a state.txt of its own; the one the script had written in A must not be taken for a file of the game.
        Assert.Equal(("MOD main v2", "MOD config v2", "MOD state v2", null), (Read(box.InMods("Foo/Scripts/main.lua")), Read(box.InMods("Foo/Scripts/config.lua")), Read(box.InMods("Foo/state.txt")), Read(box.InMods("Foo/saves/a.bin"))));
        foreach (var path in Edited) Assert.Equal($"PLAYER a {path}", Read(box.Stored($"{Kept}/{path}")));
        Edit(box, "b");
        await Apply(box, Foo(box, "v1", "A"));
        foreach (var path in Edited) Assert.Equal($"PLAYER a {path}", Read(box.InMods("Foo/" + path)));
        foreach (var path in Edited) Assert.Equal($"PLAYER b {path}", Read(box.Stored($"{Other}/{path}")));
        Assert.False(Directory.Exists(box.Stored(Kept)));
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
    }

    [Theory]
    [InlineData(Ue4ssLayout.Old, "B")]
    [InlineData(Ue4ssLayout.Old, "A")]
    public async Task Another_layout_at_the_same_time_mixes_nothing(Ue4ssLayout layout, string next)
    {
        using var box = new ScriptBox();
        await Apply(box, Foo(box, "v1", "A"));
        Edit(box, "a");
        box.Layout = layout;
        await Apply(box, Foo(box, next == "A" ? "v1" : "v2", next));
        foreach (var path in Edited)
        {
            if (next == "A") Assert.Equal($"PLAYER a {path}", Read(box.InMods("Foo/" + path)));
            else Assert.Equal($"PLAYER a {path}", Read(box.Stored($"{Kept}/{path}")));
        }
        box.AssertOnce("layout", [.. Edited.Select(p => $"PLAYER a {p}")]);
    }

    /// <summary>Where v1 has a file, where only v2 has one, and where neither has.</summary>
    private static readonly string[] There = ["Scripts/config.lua", "Scripts/main.lua", "state.txt", "notes.txt"];

    private static void AssertThere(ScriptBox box)
    {
        foreach (var path in There) Assert.Equal("PLAYER before us " + path, Read(box.InMods("Foo/" + path)));
        foreach (var path in Edited.Except(There)) Assert.Null(Read(box.InMods("Foo/" + path)));
    }

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    [InlineData(null)]
    public async Task What_was_there_before_the_mod_is_never_deleted(string? last)
    {
        using var box = new ScriptBox();
        foreach (var path in There) ScriptBox.Write(box.InMods("Foo/" + path), "PLAYER before us " + path);
        for (var i = 0; i < 2; i++)
        {
            await Apply(box, Foo(box, "v1", "A"));
            // Nobody brings this one, so it is in the game all the time. The other version puts its own in the place of the next.
            Assert.Equal(("MOD config v1", "PLAYER before us notes.txt", "PLAYER before us state.txt"), (Read(box.InMods("Foo/Scripts/config.lua")), Read(box.InMods("Foo/notes.txt")), Read(box.InMods("Foo/state.txt"))));
            await Apply(box, Foo(box, "v2", "B"));
            Assert.Equal(("MOD config v2", "PLAYER before us notes.txt", "MOD state v2"), (Read(box.InMods("Foo/Scripts/config.lua")), Read(box.InMods("Foo/notes.txt")), Read(box.InMods("Foo/state.txt"))));
        }
        await Apply(box, last switch { "A" => Foo(box, "v1", "A"), "B" => Foo(box, "v2", "B"), _ => Foo(box, "v2", null) }, last is null ? Reset("1") : Reset("1", last));
        box.AssertOnce("after the update", [.. There.Select(p => "PLAYER before us " + p)]);
        await box.Restore();
        AssertThere(box);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("A")]
    public async Task A_file_the_player_took_over_from_before_the_mod_comes_back(string? version)
    {
        using var box = new ScriptBox();
        // The same as the mod's, so it was taken over as it was. Then the player changed it.
        ScriptBox.Write(box.InMods("Foo/Scripts/config.lua"), "MOD config v1");
        await Apply(box, Foo(box, "v1", version));
        ScriptBox.Write(box.InMods("Foo/Scripts/config.lua"), "PLAYER before us");
        await Apply(box, Foo(box, "v2", version), version is null ? Reset("1") : Reset("1", version));
        Assert.Equal("MOD config v2", Read(box.InMods("Foo/Scripts/config.lua")));
        box.AssertOnce("after the update", "PLAYER before us");
        await box.Restore();
        Assert.Equal("PLAYER before us", Read(box.InMods("Foo/Scripts/config.lua")));
    }

    [Theory]
    [InlineData(null, null, Ue4ssLayout.New)]
    [InlineData(null, null, Ue4ssLayout.Old)]
    [InlineData("A", "A", Ue4ssLayout.New)]
    [InlineData("A", "A", Ue4ssLayout.Old)]
    [InlineData("A", null, Ue4ssLayout.New)]
    [InlineData(null, "A", Ue4ssLayout.New)]
    [InlineData("gone", "A", Ue4ssLayout.Old)]
    public async Task After_an_update_the_settings_are_the_authors(string? before, string? after, Ue4ssLayout layout)
    {
        using var box = new ScriptBox();
        await Apply(box, Foo(box, "v1", before));
        Edit(box, "a");
        box.Layout = layout;
        var result = await Engine(box, after is null ? Reset("1") : Reset("1", after)).ApplyAsync(Foo(box, "v2", after), null, Ct);
        Assert.Equal(("MOD config v2", "MOD main v2", "MOD state v2"), (Read(box.InMods("Foo/Scripts/config.lua")), Read(box.InMods("Foo/Scripts/main.lua")), Read(box.InMods("Foo/state.txt"))));
        Assert.Empty(box.Places("PLAYER a Scripts/config.lua"));
        Assert.Contains(result.Warnings, w => w.Contains("已经删掉") && w.Contains("config.lua") && !w.Contains("state.txt"));
        // The script wrote these. One is in nobody's way, as after copying the new version over the old one; the place of the other is taken.
        Assert.Equal("PLAYER a saves/a.bin", Read(box.InMods("Foo/saves/a.bin")));
        Assert.Contains("_旧版", Assert.Single(box.Places("PLAYER a state.txt")));
        Assert.Contains("_旧版", Assert.Single(box.Places("PLAYER a Scripts/main.lua")));
        // From then on changes are kept as ever.
        Edit(box, "later");
        await Apply(box, [.. box.Loader()]);
        await Apply(box, Foo(box, "v2", after));
        foreach (var path in Edited) Assert.Equal($"PLAYER later {path}", Read(box.InMods("Foo/" + path)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_kept_of_every_version_goes_with_an_update(bool enabled)
    {
        using var box = new ScriptBox();
        foreach (var (version, who) in new[] { ("A", "a"), ("B", "b"), ("gone", "c") })
        {
            await Apply(box, Foo(box, "v1", version));
            Edit(box, who);
        }
        await Apply(box, enabled ? Foo(box, "v2", "B") : box.Loader(), Reset("1", "A", "B"));
        foreach (var who in new[] { "a", "b", "c" })
        {
            Assert.Empty(box.Places($"PLAYER {who} Scripts/config.lua"));
            box.AssertOnce("made by the script or changed code", [.. Edited.Where(p => p != "Scripts/config.lua").Select(p => $"PLAYER {who} {p}")]);
        }
        await Apply(box, Foo(box, "v1", "A"));
        Assert.Equal(("MOD config v1", "PLAYER a saves/a.bin"), (Read(box.InMods("Foo/Scripts/config.lua")), Read(box.InMods("Foo/saves/a.bin"))));
    }

    [Fact]
    public async Task Settings_the_new_version_no_longer_has_go_too()
    {
        using var box = new ScriptBox();
        await Apply(box, Foo(box, "v2", null));
        Edit(box, "a");
        await Apply(box, Foo(box, "v1", null), Reset("1"));
        Assert.Empty(box.Places("PLAYER a state.txt"));
        Assert.Null(Read(box.InMods("Foo/state.txt")));
    }

    [Fact]
    public async Task Without_an_update_nothing_is_deleted()
    {
        using var box = new ScriptBox();
        await Apply(box, Foo(box, "v1", null));
        Edit(box, "a");
        await Apply(box, [.. box.Loader()]);
        await Apply(box, Foo(box, "v1", null));
        foreach (var path in Edited) Assert.Equal($"PLAYER a {path}", Read(box.InMods("Foo/" + path)));
    }

    [Fact]
    public async Task Code_that_nobody_installed_is_shown_before_another_version_takes_its_place()
    {
        using var box = new ScriptBox();
        await Apply(box, Foo(box, "v1", "A"));
        ScriptBox.Write(box.InMods("Foo/Scripts/extra.lua"), "PLAYER by hand");
        var step = Assert.Single(Engine(box).Preview(Foo(box, "v2", "B")).Steps, s => s.BacksUpOriginal);
        Assert.EndsWith("extra.lua", step.Target.RelativePath);
        await Apply(box, Foo(box, "v2", "B"));
        Assert.Equal(("MOD extra", "PLAYER by hand"), (Read(box.InMods("Foo/Scripts/extra.lua")), Read(box.Stored($"{Kept}/Scripts/extra.lua"))));
        await Apply(box, Foo(box, "v1", "A"));
        Assert.Equal("PLAYER by hand", Read(box.InMods("Foo/Scripts/extra.lua")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_another_mod_with_that_folder_uses_as_well_is_kept_for_it(bool installed)
    {
        using var box = new ScriptBox();
        await Apply(box, Foo(box, "v1", null));
        Edit(box, "a");
        if (!installed) await box.Apply(box.Loader());
        await Apply(box, Foo(box, "v2", null), Reset("1") with { Spares = f => f == "Foo" });
        Assert.Equal("MOD config v2", Read(box.InMods("Foo/Scripts/config.lua")));
        Assert.Equal("PLAYER a Scripts/config.lua", Read(box.Stored("Foo/Scripts/config.lua")));
    }

    [Fact]
    public async Task What_was_done_is_not_done_again_while_the_library_still_lists_it()
    {
        using var box = new ScriptBox();
        await Apply(box, Foo(box, "v1", "A"));
        Edit(box, "a");
        var change = Reset("1");
        await Apply(box, Foo(box, "v2", null), change);
        Assert.Empty(box.Places("PLAYER a Scripts/config.lua"));
        // The library could not be saved after that. What the player changes now has nothing to do with the update.
        Edit(box, "later");
        await Apply(box, [.. box.Loader()], change);
        await Apply(box, Foo(box, "v2", null), change);
        foreach (var path in Edited) Assert.Equal($"PLAYER later {path}", Read(box.InMods("Foo/" + path)));
        // Once it is no longer listed the records forget it as well.
        await Apply(box, [.. box.Loader()]);
        Assert.DoesNotContain("SettledSettings", File.ReadAllText(box.Box.ManifestFile));
    }

    [Theory]
    [InlineData("restore")]
    [InlineData("remove")]
    public async Task Only_an_apply_deletes(string how)
    {
        using var box = new ScriptBox();
        await Apply(box, Foo(box, "v1", "A"));
        Edit(box, "a");
        var change = Reset("1", "B");
        if (how == "restore") await Engine(box, change).RestoreAllAsync(null, Ct);
        else await Engine(box, change).RemoveModAsync(Sandbox.IdOf("Foo"), null, Ct);
        foreach (var path in Edited) Assert.Equal($"PLAYER a {path}", Read(box.Stored($"{Kept}/{path}")));
        await Apply(box, Foo(box, "v2", "B"), change);
        Assert.Empty(box.Places("PLAYER a Scripts/config.lua"));
        box.AssertOnce("the rest", [.. Edited.Where(p => p != "Scripts/config.lua").Select(p => $"PLAYER a {p}")]);
    }

    [Fact]
    public async Task Without_a_note_of_the_version_the_library_file_tells_it()
    {
        using var box = new ScriptBox();
        var a = Foo(box, "v1", "A");
        var b = Foo(box, "v2", "B");
        // As 1.2.0 does it: no version anywhere.
        await Apply(box, Foo(box, "v1", null));
        Edit(box, "a");
        var engine = box.Box.Engine();
        engine.Settings = new([], [.. a.Concat(b).Where(f => f.Kind == FileKind.Ue4ssMod).Select(f => new VersionFile(f.SourcePath, f.Version!))]);
        await engine.ApplyAsync(b, null, Ct);
        Assert.Equal("MOD config v2", Read(box.InMods("Foo/Scripts/config.lua")));
        foreach (var path in Edited) Assert.Equal($"PLAYER a {path}", Read(box.Stored($"{Kept}/{path}")));
    }
}

/// <summary>Every kind of run about versions, stopped at every disk call: afterwards it is as before, with every setting, or done.</summary>
public class VersionCrashTests : VersionBase
{
    private static async Task<(ScriptBox Box, DesiredFile[] Files, ResetTask[] Changes, string Before, string[] Player)> Prepare(string action, bool split)
    {
        var box = new ScriptBox();
        box.Foo(); box.Foo("v2"); box.Loader();
        ScriptBox.Write(box.InMods("Foo/notes.txt"), "PLAYER there before us");
        if (split) box.SplitVolumes();
        var named = action is "switch" or "update" or "one";
        if (named)
        {
            await Apply(box, Foo(box, "v2", "B"));
            Edit(box, "b");
        }
        await Apply(box, Foo(box, "v1", named ? "A" : null));
        Edit(box, "a");
        if (action is "kept")
        {
            await box.Apply(box.Loader());
            ScriptBox.Write(box.Stored("Foo/made.txt"), "PLAYER made");
        }
        ResetTask[] changes = action switch { "switch" => [], "one" => [Reset("1")], "update" => [Reset("1", "A", "B")], _ => [Reset("1", "B")] };
        var files = Foo(box, "v2", action == "one" ? null : "B");
        string[] player = ["PLAYER there before us", .. Edited.Select(p => $"PLAYER a {p}"), .. named ? Edited.Select(p => $"PLAYER b {p}") : [], .. action == "kept" ? new[] { "PLAYER made" } : []];
        return (box, files, changes, box.Snapshot(), player);
    }

    /// <summary>What must be there exactly once when the run is through; the rest is deleted.</summary>
    private static string[] Left(string action, string[] player) => action switch
    {
        "switch" => player,
        // v2 has a state.txt, so in b that is one of the mod's settings; in a the script wrote it.
        "update" or "one" => [.. player.Except(["PLAYER a Scripts/config.lua", "PLAYER b Scripts/config.lua", "PLAYER b state.txt"])],
        _ => [.. player.Except(["PLAYER a Scripts/config.lua"])],
    };

    private static void Check(ScriptBox box, string action, string[] player, bool done, string label)
    {
        var left = done ? Left(action, player) : player;
        box.AssertOnce(label, left);
        foreach (var gone in player.Except(left)) Assert.True(box.Places(gone).Length == 0, $"{label}: '{gone}' is still there");
        Assert.False(box.Box.HasJournal, label);
        Assert.Empty(Directory.GetFiles(box.Box.Root, "*.ronmods-*", SearchOption.AllDirectories));
    }

    private static async Task<(string After, int Calls)> CleanRun(string action, bool split)
    {
        var (box, files, changes, before, player) = await Prepare(action, split);
        using (box)
        {
            await Apply(box, files, changes);
            Assert.NotEqual(before, box.Snapshot());
            var calls = box.Box.Fs.Calls;
            Check(box, action, player, done: true, action);
            return (box.Snapshot(), calls);
        }
    }

    public static TheoryData<string, bool> Runs => new() { { "switch", false }, { "switch", true }, { "update", false }, { "update", true }, { "one", false }, { "one", true }, { "several", false }, { "several", true }, { "kept", false }, { "kept", true } };

    [Theory, MemberData(nameof(Runs))]
    public async Task A_crash_at_any_disk_call_deletes_nothing_or_all_that_was_to_go(string action, bool split)
    {
        var (after, calls) = await CleanRun(action, split);
        var (sawBefore, sawAfter) = (false, false);
        for (var crashAt = 0; crashAt < calls; crashAt++)
        {
            var (box, files, changes, before, player) = await Prepare(action, split);
            using var _ = box;
            var label = $"{action} split={split} crash at {crashAt}";
            var engine = Engine(box, changes);
            box.Box.Fs.CrashAt = crashAt;
            await Assert.ThrowsAnyAsync<Exception>(() => engine.ApplyAsync(files, null, Ct));
            await box.Box.Engine().RecoverAsync(Ct);
            var now = box.Snapshot();
            Assert.True(now == before || now == after, $"{label}: neither before nor after.\n--- now\n{now}\n--- before\n{before}\n--- after\n{after}");
            (sawBefore, sawAfter) = (sawBefore || now == before, sawAfter || now == after);
            Check(box, action, player, now == after, label);
            // The next apply finishes it, or has nothing to do any more.
            await Apply(box, files, changes);
            Assert.True(after == box.Snapshot(), $"{label}: applying once more gives something else");
        }
        Assert.True(sawBefore && sawAfter);
    }

    [Theory, MemberData(nameof(Runs))]
    public async Task An_error_at_any_disk_call_undoes_the_run_with_every_setting(string action, bool split)
    {
        var (after, calls) = await CleanRun(action, split);
        Exception[] errors = [Errors.SharingViolation(), new UnauthorizedAccessException(), Errors.DiskFull()];
        for (var failAt = 0; failAt < calls; failAt++)
        {
            var (box, files, changes, before, player) = await Prepare(action, split);
            using var _ = box;
            var label = $"{action} split={split} error at {failAt}";
            var engine = Engine(box, changes);
            (box.Box.Fs.FailAt, box.Box.Fs.FailWith) = (failAt, errors[failAt % errors.Length]);
            var done = true;
            try
            {
                await engine.ApplyAsync(files, null, Ct);
                await box.Box.Engine().RecoverAsync(Ct);
            }
            catch (DeploymentException) { done = false; }
            Assert.True(box.Snapshot() == (done ? after : before), label);
            Check(box, action, player, done, label);
        }
    }

    [Theory]
    [InlineData("switch", true, 9)]
    [InlineData("update", false, 7)]
    [InlineData("kept", true, 7)]
    public async Task A_crash_during_recovery_is_recovered_too(string action, bool split, int stride)
    {
        var (after, calls) = await CleanRun(action, split);
        for (var crashAt = 2; crashAt < calls; crashAt += stride)
            for (var recoveryCrashAt = 0; ; recoveryCrashAt += 2)
            {
                var (box, files, changes, before, player) = await Prepare(action, split);
                using var _ = box;
                var label = $"{action} split={split} crash at {crashAt}, recovery crash at {recoveryCrashAt}";
                var engine = Engine(box, changes);
                box.Box.Fs.CrashAt = crashAt;
                await Assert.ThrowsAnyAsync<Exception>(() => engine.ApplyAsync(files, null, Ct));
                var interrupted = box.Box.Engine();
                box.Box.Fs.CrashAt = recoveryCrashAt;
                try { await interrupted.RecoverAsync(Ct); }
                catch (Exception) when (box.Box.Fs.Dead) { }
                var finished = !box.Box.Fs.Dead;
                await box.Box.Engine().RecoverAsync(Ct);
                var now = box.Snapshot();
                Assert.True(now == before || now == after, $"{label}: neither before nor after.\n{now}");
                Check(box, action, player, now == after, label);
                if (finished) break;
            }
    }
}

public class VersionRandomTests : VersionBase
{
    /// <summary>
    /// Switching, turning off, changing files, updates that drop versions, other layouts, crashes and errors in any order. The game always shows
    /// what was last changed in the version that is on, everything else is kept once, and only versions that are gone take theirs along.
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(6, true)]
    public async Task Random_sequences_never_mix_two_versions(int seed, bool split)
    {
        var random = new Random(seed);
        using var box = new ScriptBox();
        box.Foo("v1"); box.Foo("v2"); box.Loader();
        ScriptBox.Write(box.InMods("Foo/notes.txt"), "there before us");
        var untouched = box.Box.Snapshot();
        if (split) box.SplitVolumes();
        string[] paths = ["Scripts/main.lua", "Scripts/config.lua", "Scripts/util.lua", "Scripts/old.lua", "Scripts/extra.lua", "state.txt", "saves/a.bin", "saves/deep/b.txt", "index.json"];
        // Null is the mod as one without versions; the first two are v1 and v2 of the library, and so on.
        var names = new List<string> { "A", "B" };
        var mine = new Dictionary<(string Version, string Path), string>();
        string? on = null;
        var counter = 0;
        // What versions that are gone left behind.
        var aside = new HashSet<string>();
        // By version: which of the two archives it is made of. Only a changed file of that one can be a setting.
        var origin = new Dictionary<string, int> { ["A"] = 0, ["B"] = 1 };
        bool Settings(string version, string path) => path == "Scripts/config.lua" || (path == "state.txt" && origin[version] == 1);
        var pending = new List<ResetTask>();
        var layout = Ue4ssLayout.New;

        DesiredFile[] Desired(string? version)
        {
            box.Layout = layout;
            return version is null ? box.Loader() : Foo(box, names.IndexOf(version) == 0 ? "v1" : "v2", version);
        }

        void Done(string? version)
        {
            // As after copying the new version over the old one: what is not in its way stays in the folder. Not when it had something of its own.
            if (pending.Count > 0 && on is { } old && !names.Contains(old) && version is not null && mine.Keys.All(k => k.Version != version))
                foreach (var (key, content) in mine.Where(m => m.Key.Version == old && !Settings(old, m.Key.Path)).ToList())
                {
                    mine.Remove(key);
                    var isSame = origin[old] == origin[version];
                    var stays = key.Path is "Scripts/util.lua" or "saves/a.bin" or "saves/deep/b.txt" or "index.json" || isSame || (key.Path is "Scripts/extra.lua" or "state.txt" && origin[version] == 0)
                        || (key.Path == "Scripts/old.lua" && origin[version] == 1);
                    // Code of the mod that the new version has no more, or another one of.
                    if (!isSame && (key.Path == "Scripts/main.lua" || (key.Path == "Scripts/old.lua" && origin[old] == 0) || (key.Path == "Scripts/extra.lua" && origin[old] == 1))) stays = false;
                    if (stays) mine[(version, key.Path)] = content;
                    else aside.Add(content);
                }
            on = version;
            // Settings of all versions go. What else a version that is gone had is put away for good.
            if (pending.Count > 0)
                foreach (var key in mine.Keys.ToList())
                {
                    if (names.Contains(key.Version) && !Settings(key.Version, key.Path)) continue;
                    if (!Settings(key.Version, key.Path)) aside.Add(mine[key]);
                    mine.Remove(key);
                }
            pending.Clear();
        }

        for (var step = 0; step < 140; step++)
        {
            var label = $"seed {seed} step {step}";
            var next = random.Next(5) == 0 ? null : names[random.Next(names.Count)];
            switch (random.Next(9))
            {
                case 0 or 1 or 2:
                    if (random.Next(5) == 0) layout = layout == Ue4ssLayout.New ? Ue4ssLayout.Old : Ue4ssLayout.New;
                    await Apply(box, Desired(next), [.. pending]);
                    Done(next);
                    break;
                case 3 or 4 or 5:
                    if (on is null) break;
                    var path = paths[random.Next(paths.Length)];
                    mine[(on, path)] = $"PLAYER {counter++}";
                    ScriptBox.Write(box.InMods("Foo/" + path), mine[(on, path)]);
                    break;
                case 6:
                    // An update, with or without this version. What is in the game stays until the next apply.
                    if (pending.Count > 0) break;
                    var at = random.Next(2);
                    if (random.Next(2) == 0) names[at] = $"N{step}";
                    origin[names[at]] = at;
                    pending.Add(Reset($"{seed}-{step}", [.. names]));
                    break;
                case 7 or 8:
                    var before = box.Snapshot();
                    var engine = Engine(box, [.. pending]);
                    if (random.Next(2) == 0) box.Box.Fs.CrashAt = random.Next(70);
                    else box.Box.Fs.FailAt = random.Next(70);
                    var desired = Desired(next);
                    try { await engine.ApplyAsync(desired, null, Ct); }
                    catch (Exception e) when (box.Box.Fs.Dead || e is DeploymentException) { }
                    await box.Box.Engine().RecoverAsync(Ct);
                    // Committed or undone; the records say which.
                    if (pending.Count > 0 ? box.Box.ManifestFileOrNull is var file && File.Exists(file) && File.ReadAllText(file).Contains($"\"{pending[0].Id}\"") : box.Snapshot() != before || next == on) Done(next);
                    break;
            }
            foreach (var path in paths)
                if (on is not null && mine.TryGetValue((on, path), out var content)) Assert.True(Read(box.InMods("Foo/" + path)) == content, $"{label}: {path} of {on} should be '{content}' and is '{Read(box.InMods("Foo/" + path))}'");
                else if (on is not null) Assert.False(Read(box.InMods("Foo/" + path))?.StartsWith("PLAYER", StringComparison.Ordinal) == true, $"{label}: {path} of {on} has settings of another version");
            box.AssertOnce(label, [.. mine.Values, .. aside]);
            Assert.True(box.Contents().Count(c => c.Key.StartsWith("PLAYER", StringComparison.Ordinal)) == mine.Count + aside.Count, $"{label}: something is left of a version that is gone");
            Assert.Empty(Directory.GetFiles(box.Box.Root, "*.ronmods-*", SearchOption.AllDirectories));
        }
        await Apply(box, [], [.. pending]);
        Done(null);
        box.Layout = Ue4ssLayout.New;
        Assert.Equal(untouched, box.Box.Snapshot());
        box.AssertOnce("at the end", [.. mine.Values, .. aside]);
    }
}
