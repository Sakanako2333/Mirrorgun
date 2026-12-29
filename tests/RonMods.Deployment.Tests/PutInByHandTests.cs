using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>
/// A script folder and a dll that the player had put into the game by hand, where a mod now brings the same names with other content. Theirs
/// is backed up file by file and comes back. With what they change afterwards there are three contents of one file, and none may be lost.
/// </summary>
public abstract class PutInByHandBase
{
    private protected static CancellationToken Ct => TestContext.Current.CancellationToken;
    private protected const string Main = "Foo/Scripts/main.lua", Settings = "Foo/Scripts/config.lua", Same = "Foo/Scripts/util.lua", Own = "Foo/own.lua", Dll = "version.dll", Ini = "loader.ini";

    /// <summary>The names stand for what lies in the game by hand; util.lua is the very same as the mod's.</summary>
    private protected static readonly string[] Hand = ["HAND main", "HAND config", "HAND own", "HAND dll", "HAND ini"];

    private protected static string InGame(ScriptBox box, string path) => path is Dll or Ini ? box.Box.G($"{GameFolders.Binaries}/{path}") : box.InMods(path);
    private protected static string? Read(ScriptBox box, string path) => File.Exists(InGame(box, path)) ? File.ReadAllText(InGame(box, path)) : null;

    private protected static ScriptBox NewBox(params string[] versions)
    {
        var box = new ScriptBox();
        // In the library before the first snapshot.
        foreach (var version in versions) Mod(box, version);
        foreach (var (path, content) in new[] { (Main, Hand[0]), (Settings, Hand[1]), (Same, "MOD util"), (Own, Hand[2]), (Dll, Hand[3]), (Ini, Hand[4]) }) ScriptBox.Write(InGame(box, path), content);
        return box;
    }

    private protected static DesiredFile[] Mod(ScriptBox box, string version = "v1")
    {
        DesiredFile Beside(string name, string content)
        {
            // One library folder for all versions, as after an update: what the player changed is kept by the name of that folder.
            var source = Path.Combine(box.Box.Library, "mods", "Foo", version, name);
            return box.Box.Want("Foo", $"{version}/{name}", FileKind.GameDll, $"{GameFolders.Binaries}/{name}", File.Exists(source) ? null : content);
        }
        return [.. box.Foo(version), Beside(Dll, $"MOD dll {version}"), Beside(Ini, $"MOD ini {version}")];
    }

    private protected static void AssertByHandAgain(ScriptBox box, string label = "")
    {
        Assert.Equal((Hand[0], Hand[1], "MOD util", Hand[2], Hand[3], Hand[4]), (Read(box, Main), Read(box, Settings), Read(box, Same), Read(box, Own), Read(box, Dll), Read(box, Ini)));
        Assert.True(!File.Exists(InGame(box, "Foo/enabled.txt")) && !File.Exists(InGame(box, "Foo/Scripts/old.lua")), label);
    }
}

public class PutInByHandTests : PutInByHandBase
{
    [Theory]
    [InlineData("off")]
    [InlineData("restore")]
    [InlineData("remove")]
    public async Task It_makes_room_with_a_backup_and_comes_back_complete(string how)
    {
        using var box = NewBox("v1");
        var before = box.Snapshot();
        var steps = box.Box.Engine().Preview(Mod(box)).Steps;
        // Shown before it is done, and also the file that is the same: with the others it is one folder of the player.
        Assert.Equal(new[] { Main, Settings, Same, Dll, Ini }.Select(p => InGame(box, p)).Order(StringComparer.Ordinal), steps.Where(s => s.BacksUpOriginal).Select(s => box.Box.G(s.Target.RelativePath)).Order(StringComparer.Ordinal));
        await box.Apply(Mod(box));
        Assert.Equal(("MOD main v1", "MOD config v1", Hand[2], "MOD dll v1", "MOD ini v1"), (Read(box, Main), Read(box, Settings), Read(box, Own), Read(box, Dll), Read(box, Ini)));
        Assert.False(box.Box.Engine().Preview(Mod(box)).NeedsApply);
        _ = how switch { "off" => await box.Apply(), "restore" => await box.Restore(), _ => await box.Box.Engine().RemoveModAsync(Sandbox.IdOf("Foo"), null, Ct) };
        AssertByHandAgain(box);
        Assert.Equal(before, box.Snapshot());
    }

    [Fact]
    public async Task What_is_changed_afterwards_is_kept_apart_from_what_was_there_before()
    {
        using var box = NewBox("v1", "v2");
        await box.Apply(Mod(box));
        ScriptBox.Write(InGame(box, Settings), "PLAYER config");
        ScriptBox.Write(InGame(box, Ini), "PLAYER ini");
        await box.Apply();
        AssertByHandAgain(box);
        foreach (var content in new[] { "PLAYER config", "PLAYER ini" }) Assert.Single(box.Places(content));
        await box.Apply(Mod(box));
        Assert.Equal(("PLAYER config", "PLAYER ini", "MOD main v1"), (Read(box, Settings), Read(box, Ini), Read(box, Main)));
        await box.Apply(Mod(box, "v2"));
        Assert.Equal(("PLAYER config", "PLAYER ini", "MOD main v2", "MOD dll v2"), (Read(box, Settings), Read(box, Ini), Read(box, Main), Read(box, Dll)));
        foreach (var content in Hand) Assert.Single(box.Places(content));
        await box.Restore();
        AssertByHandAgain(box);
    }

    /// <summary>A dll that somebody puts over the mod's is set aside as ever. It does not become the one that comes back.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_dll_put_over_the_mods_later_is_not_taken_for_the_original(bool stillOn)
    {
        using var box = NewBox("v1");
        await box.Apply(Mod(box));
        ScriptBox.Write(InGame(box, Dll), "LATER dll");
        if (stillOn)
        {
            await box.Apply(Mod(box));
            Assert.Equal("MOD dll v1", Read(box, Dll));
        }
        await box.Apply();
        AssertByHandAgain(box);
        Assert.Single(box.Places("LATER dll"));
        Assert.Single(box.Box.SupersededFiles);
    }

    /// <summary>
    /// Everything is the mod's: it may be ours from before the records were lost with the program's folder. If that came "back", the mod could
    /// never be switched off again. It leaves with the mod and is set aside.
    /// </summary>
    [Fact]
    public async Task Where_everything_is_the_same_it_is_taken_over()
    {
        using var box = new ScriptBox();
        foreach (var file in Mod(box)) ScriptBox.Write(box.Box.G(file.Target.RelativePath), File.ReadAllText(file.SourcePath));
        var preview = box.Box.Engine().Preview(Mod(box));
        Assert.Empty(preview.Steps);
        await box.Apply(Mod(box));
        await box.Apply();
        Assert.Equal((null, null), (Read(box, Main), Read(box, Dll)));
        Assert.Equal(Mod(box).Length, Assert.Single(box.Box.Engine().SetAside).Files.Count);
    }
}

/// <summary>Stops every kind of run at every disk call.</summary>
public class PutInByHandCrashTests : PutInByHandBase
{
    private static async Task<ScriptBox> Prepare(string action, bool split)
    {
        var box = NewBox("v1", "v2");
        if (split) box.SplitVolumes();
        if (action == "on") return box;
        await box.Apply(Mod(box));
        if (action == "just off") return box;
        ScriptBox.Write(InGame(box, Settings), "PLAYER config");
        ScriptBox.Write(InGame(box, Ini), "PLAYER ini");
        ScriptBox.Write(InGame(box, Dll), "LATER dll");
        if (action == "on again") await box.Apply();
        return box;
    }

    private static Task Act(string action, ScriptBox box, IDeploymentEngine engine) => action switch
    {
        "on" or "on again" => engine.ApplyAsync(Mod(box), null, Ct),
        "update" => engine.ApplyAsync(Mod(box, "v2"), null, Ct),
        "restore" => engine.RestoreAllAsync(null, Ct),
        "remove" => engine.RemoveModAsync(Sandbox.IdOf("Foo"), null, Ct),
        _ => engine.ApplyAsync([], null, Ct),
    };

    public static TheoryData<string, bool> Runs
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var action in new[] { "on", "just off", "off", "on again", "update", "restore", "remove" })
                foreach (var split in new[] { false, true }) data.Add(action, split);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public async Task Every_step(string action, bool split)
    {
        string[] precious = action is "on" or "just off" ? Hand : [.. Hand, "PLAYER config", "PLAYER ini", "LATER dll"];
        void AssertAllThere(ScriptBox box, string label)
        {
            var all = box.Contents();
            foreach (var content in precious) Assert.True(all[content].Any(), $"{label}: '{content}' is gone");
        }
        string after;
        int calls;
        using (var box = await Prepare(action, split))
        {
            var engine = box.Box.Engine();
            await Act(action, box, engine);
            AssertAllThere(box, action);
            (after, calls) = (Plain(box), box.Box.Fs.Calls);
        }
        var (sawBefore, sawAfter) = (false, false);
        // A stop and an error by turns; every call gets both, with and without the second volume.
        for (var at = split ? 1 : 0; at < calls * 2; at += 2)
        {
            using var box = await Prepare(action, split);
            var isCrash = at < calls;
            var label = $"{action} split={split} {(isCrash ? "crash" : "error")} at {at % calls}";
            var before = Plain(box);
            var engine = box.Box.Engine();
            if (isCrash) box.Box.Fs.CrashAt = at; else box.Box.Fs.FailAt = at - calls;
            try { await Act(action, box, engine); }
            catch (Exception ex) when (ex is CrashException or DeploymentException) { }
            AssertAllThere(box, label);
            await box.Box.Engine().RecoverAsync(Ct);
            var now = Plain(box);
            Assert.True(now == before || now == after, $"{label}: neither before nor after.\n--- now\n{now}\n--- before\n{before}\n--- after\n{after}");
            (sawBefore, sawAfter) = (sawBefore || now == before, sawAfter || now == after);
            await box.Restore();
            AssertByHandAgain(box, label);
            AssertAllThere(box, label + ", restored");
            Assert.False(box.Box.HasJournal, label);
            Assert.Empty(Directory.GetFiles(box.Box.Root, "*.ronmods-*", SearchOption.AllDirectories));
        }
        Assert.True(sawBefore && sawAfter);
    }

    /// <summary>What is set aside lies in a folder with the random name of the run.</summary>
    private static string Plain(ScriptBox box) => string.Join('\n', System.Text.RegularExpressions.Regex.Replace(box.Snapshot(), @"_superseded/[^/\n]+", "_superseded/RUN").Split('\n').Distinct());
}
