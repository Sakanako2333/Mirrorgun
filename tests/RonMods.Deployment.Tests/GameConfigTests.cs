using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>
/// Settings of the game (ReadyOrNot/Config). Here two rules meet on one file: the original of the game is backed up like that of a bank, and
/// what the player changes is kept like the settings of a script. There are up to three contents, and none may ever be lost.
/// </summary>
public abstract class GameConfigBase
{
    private protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private protected const string Levels = "AILevelData.ini", Hard = "Difficulties/HardDifficulty.ini", New = "Difficulties/Mine.ini";
    private protected const string Stock = "stock levels", StockHard = "stock hard";

    private protected static string InGame(ScriptBox box, string name) => box.Box.G($"{GameConfigPaths.Root}/{name}");
    private protected static string Kept(ScriptBox box, string mod, string name) => box.Stored($"{GameConfigPaths.StoreFolder(mod)}/{name}");
    private protected static string? Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;
    private protected static string Original(ScriptBox box, string name) => box.Box.Original($"{GameConfigPaths.Root}/{name}");

    /// <summary>One library folder per mod and version, as after an update the same folder has other files.</summary>
    private protected static DesiredFile Config(ScriptBox box, string mod, string name, string? content = null) =>
        box.Box.Want(mod, $"{GameConfigPaths.Root}/{name}", FileKind.GameConfig, $"{GameConfigPaths.Root}/{name}", content);

    private protected static ScriptBox NewBox()
    {
        var box = new ScriptBox();
        ScriptBox.Write(InGame(box, Levels), Stock);
        ScriptBox.Write(InGame(box, Hard), StockHard);
        return box;
    }

    /// <summary>A replaces both files of the game and adds one, B replaces one of them.</summary>
    private protected static DesiredFile[] A(ScriptBox box) => [Config(box, "A", Levels), Config(box, "A", Hard), Config(box, "A", New)];
    private protected static DesiredFile[] B(ScriptBox box) => [Config(box, "B", Levels)];
}

public class GameConfigTests : GameConfigBase
{
    [Fact]
    public async Task In_and_out_again_with_the_original_kept_and_folders_only_while_needed()
    {
        using var box = new ScriptBox();
        ScriptBox.Write(InGame(box, Levels), Stock);
        var untouched = box.Snapshot();
        A(box);
        var before = box.Snapshot();
        Assert.Contains(box.Box.Engine().Preview(A(box)).Steps, s => s is { Action: DeployAction.Replace, BacksUpOriginal: true });
        await box.Apply(A(box));
        Assert.Equal((Stock, true), (Read(Original(box, Levels)), Read(InGame(box, New))!.StartsWith("MOD A", StringComparison.Ordinal)));
        Assert.False(box.Box.Engine().Preview(A(box)).NeedsApply);
        await box.Apply();
        Assert.Equal(before, box.Snapshot());
        Assert.NotEqual(untouched, before);
        Assert.False(Directory.Exists(InGame(box, "Difficulties")));
    }

    [Fact]
    public async Task What_the_player_changed_is_kept_while_the_mod_is_off_and_through_an_update()
    {
        using var box = NewBox();
        await box.Apply(A(box));
        ScriptBox.Write(InGame(box, Levels), "PLAYER levels");
        ScriptBox.Write(InGame(box, New), "PLAYER new");
        Assert.False(box.Box.Engine().Preview(A(box)).NeedsApply);
        Assert.Empty(box.Box.Engine().Preview(A(box)).Drifted);

        await box.Apply();
        Assert.Equal((Stock, null, "PLAYER levels", "PLAYER new"), (Read(InGame(box, Levels)), Read(InGame(box, New)), Read(Kept(box, "A", Levels)), Read(Kept(box, "A", New))));
        await box.Apply(A(box));
        Assert.Equal(("PLAYER levels", "PLAYER new", Stock, null), (Read(InGame(box, Levels)), Read(InGame(box, New)), Read(Original(box, Levels)), Read(Kept(box, "A", Levels))));

        // A new version: theirs goes on being used, also after the mod was off in between.
        DesiredFile[] newer = [Config(box, "A", Levels, "MOD A v2"), Config(box, "A", Hard), Config(box, "A", New, "MOD A new v2")];
        await box.Apply(newer);
        Assert.Equal(("PLAYER levels", "PLAYER new", Stock), (Read(InGame(box, Levels)), Read(InGame(box, New)), Read(Original(box, Levels))));
        Assert.False(box.Box.Engine().Preview(newer).NeedsApply);
        await box.Apply();
        Assert.Equal(Stock, Read(InGame(box, Levels)));
        await box.Apply(newer);
        Assert.Equal("PLAYER levels", Read(InGame(box, Levels)));
        await box.Restore();
        Assert.Equal((Stock, StockHard, "PLAYER levels"), (Read(InGame(box, Levels)), Read(InGame(box, Hard)), Read(Kept(box, "A", Levels))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Each_mod_has_its_own_changes_of_a_file_that_both_bring(bool atOnce)
    {
        using var box = NewBox();
        async Task Use(DesiredFile[] files)
        {
            if (!atOnce) await box.Apply();
            await box.Apply(files);
            Assert.Equal(Stock, Read(Original(box, Levels)));
            Assert.False(box.Box.Engine().Preview(files).NeedsApply);
        }
        await Use(A(box));
        ScriptBox.Write(InGame(box, Levels), "PLAYER a");
        await Use(B(box));
        Assert.Equal(("MOD B/ReadyOrNot/Config/AILevelData.ini", "PLAYER a", StockHard), (Read(InGame(box, Levels)), Read(Kept(box, "A", Levels)), Read(InGame(box, Hard))));
        ScriptBox.Write(InGame(box, Levels), "PLAYER b");
        await Use(A(box));
        Assert.Equal(("PLAYER a", "PLAYER b"), (Read(InGame(box, Levels)), Read(Kept(box, "B", Levels))));
        await Use(B(box));
        Assert.Equal(("PLAYER b", "PLAYER a"), (Read(InGame(box, Levels)), Read(Kept(box, "A", Levels))));
        await box.Apply();
        Assert.Equal(Stock, Read(InGame(box, Levels)));
    }

    /// <summary>The mod brings a file exactly as the game has it. Switching it off must not leave a hole, whatever the player did meanwhile.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_the_game_has_with_the_same_content_is_an_original_too(bool changed)
    {
        using var box = NewBox();
        DesiredFile[] same = [Config(box, "A", Levels, Stock)];
        await box.Apply(same);
        Assert.False(box.Box.Engine().Preview(same).NeedsApply);
        if (changed) ScriptBox.Write(InGame(box, Levels), "PLAYER levels");
        await box.Apply();
        Assert.Equal((Stock, changed ? "PLAYER levels" : null), (Read(InGame(box, Levels)), Read(Kept(box, "A", Levels))));
        Assert.Empty(Directory.Exists(box.Box.Originals) ? Directory.GetFiles(box.Box.Originals, "*", SearchOption.AllDirectories) : []);
        await box.Apply(same);
        Assert.Equal((changed ? "PLAYER levels" : Stock, Stock), (Read(InGame(box, Levels)), Read(Original(box, Levels))));
        await box.Restore();
        Assert.Equal(Stock, Read(InGame(box, Levels)));
    }

    /// <summary>As with a bank: the mod is installed again, and the original is not taken for something the player wrote.</summary>
    [Fact]
    public async Task When_Steam_brings_the_original_back_the_mod_is_installed_again()
    {
        using var box = NewBox();
        await box.Apply(A(box));
        var installed = box.Snapshot();
        ScriptBox.Write(InGame(box, Levels), Stock);
        var preview = box.Box.Engine().Preview(A(box));
        Assert.True(preview.NeedsApply);
        Assert.Equal(DriftKind.Changed, Assert.Single(preview.Drifted).Kind);
        await box.Apply(A(box));
        Assert.Equal(installed, box.Snapshot());
        // And switched off right after that, nothing is left over.
        ScriptBox.Write(InGame(box, Levels), Stock);
        await box.Apply();
        Assert.Equal((Stock, null, null), (Read(InGame(box, Levels)), Read(Original(box, Levels)), Read(Kept(box, "A", Levels))));
    }

    [Fact]
    public async Task After_an_update_of_the_game_a_changed_file_is_kept_and_the_player_hears_that_it_may_be_the_games()
    {
        using var box = NewBox();
        await box.Apply(A(box));
        ScriptBox.Write(InGame(box, Levels), "from the update, or from the player");
        var updated = new DeploymentEngineFactory(box.Box.State, box.Box.Fs) { MaxPathLength = 1024 }.Create(box.Box.Install with { BuildId = "101" }, box.Box.Library);
        // While the mod is on, the file stays in the game and the first original in the backups.
        Assert.Contains((await updated.ApplyAsync([.. A(box), box.Box.Pak(1, "P")], null, Ct)).Warnings, w => w.Contains("分不清", StringComparison.Ordinal));
        Assert.Equal(("from the update, or from the player", Stock), (Read(InGame(box, Levels)), Read(Original(box, Levels))));
        ScriptBox.Write(InGame(box, Levels), "from the update, or from the player");
        updated = new DeploymentEngineFactory(box.Box.State, box.Box.Fs) { MaxPathLength = 1024 }.Create(box.Box.Install with { BuildId = "102" }, box.Box.Library);
        var result = await updated.ApplyAsync([], null, Ct);
        Assert.Contains(result.Warnings, w => w.Contains("可能是游戏换的", StringComparison.Ordinal) || w.Contains("也可能是游戏换的", StringComparison.Ordinal));
        Assert.Equal((Stock, "from the update, or from the player"), (Read(InGame(box, Levels)), Read(Kept(box, "A", Levels))));
    }

    /// <summary>
    /// The game was updated and brought a new ini, which looks like one the player changed. Then the mod is updated too, and that deletes
    /// what the player changed. That the game was updated has to be known as long as the file is there, not only in the next run.
    /// </summary>
    [Theory]
    [InlineData("at once")]
    [InlineData("another mod is installed before")]
    [InlineData("something is set aside before")]
    [InlineData("another mod is removed before")]
    [InlineData("the mod is off when it is updated")]
    public async Task What_the_game_may_have_brought_is_not_deleted_when_the_mod_is_updated(string way)
    {
        using var box = NewBox();
        IDeploymentEngine Engine(params ResetTask[] resets)
        {
            var engine = new DeploymentEngineFactory(box.Box.State, box.Box.Fs) { MaxPathLength = 1024 }.Create(box.Box.Install with { BuildId = "101" }, box.Box.Library);
            engine.Settings = new(resets, []);
            return engine;
        }
        await box.Apply(Config(box, "A", Levels, "MOD 1"), box.Box.Pak(1, "P"));
        ScriptBox.Write(InGame(box, Levels), "GAME 101");
        DesiredFile old = Config(box, "A", Levels);
        switch (way)
        {
            case "another mod is installed before":
                await Engine().ApplyAsync([old, box.Box.Pak(1, "P"), box.Box.Pak(2, "Q")], null, Ct);
                break;
            case "something is set aside before":
                Sandbox.Outside(box.Box.G($"{GameFolders.Paks}/foreign.pak"), "foreign");
                await Engine().SetAsideAsync([InstallTarget.Create(TargetRoot.Game, $"{GameFolders.Paks}/foreign.pak")], null, Ct);
                break;
            case "another mod is removed before":
                await Engine().RemoveModAsync(Sandbox.IdOf("P"), null, Ct);
                break;
            case "the mod is off when it is updated":
                await Engine().ApplyAsync([], null, Ct);
                Assert.Equal((Stock, "GAME 101"), (Read(InGame(box, Levels)), Read(Kept(box, "A", Levels))));
                break;
        }
        var folder = GameConfigPaths.StoreFolder("A");
        var reset = new ResetTask("1", Sandbox.IdOf("A"), "A", [folder], Array.Empty<string>().ToLookup(v => v), _ => false);
        var result = await Engine(reset).ApplyAsync([Config(box, "A", Levels, "MOD 2, longer")], null, Ct);
        Assert.Equal("MOD 2, longer", Read(InGame(box, Levels)));
        Assert.Single(box.Box.Everywhere("GAME 101"));
        Assert.Contains(result.Warnings, w => w.Contains("没有删除", StringComparison.Ordinal) && w.Contains(Levels, StringComparison.Ordinal));
        // And not with the mod either.
        await Engine().ApplyAsync([], null, Ct);
        Assert.Equal(Stock, Read(InGame(box, Levels)));
    }

    /// <summary>Without an update of the game a changed ini is the player's, and goes with the update of the mod as decided.</summary>
    [Fact]
    public async Task What_the_player_changed_is_deleted_when_only_the_mod_was_updated()
    {
        using var box = NewBox();
        await box.Apply(Config(box, "A", Levels, "MOD 1"));
        ScriptBox.Write(InGame(box, Levels), "PLAYER levels");
        var engine = box.Box.Engine();
        engine.Settings = new([new ResetTask("1", Sandbox.IdOf("A"), "A", [GameConfigPaths.StoreFolder("A")], Array.Empty<string>().ToLookup(v => v), _ => false)], []);
        await engine.ApplyAsync([Config(box, "A", Levels, "MOD 2, longer")], null, Ct);
        Assert.Equal("MOD 2, longer", Read(InGame(box, Levels)));
        Assert.Empty(box.Box.Everywhere("PLAYER levels"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_its_backup_the_file_stays_so_that_the_game_lacks_none(bool changed)
    {
        using var box = NewBox();
        await box.Apply(A(box));
        if (changed) ScriptBox.Write(InGame(box, Levels), "PLAYER levels");
        File.Delete(Original(box, Levels));
        var there = Read(InGame(box, Levels));
        var result = await box.Apply();
        Assert.Equal(there, Read(InGame(box, Levels)));
        Assert.Equal(StockHard, Read(InGame(box, Hard)));
        Assert.Contains(result.Warnings, w => w.Contains(Levels, StringComparison.Ordinal) && w.Contains("验证游戏文件", StringComparison.Ordinal));
        Assert.Empty(box.Box.Engine().ManagedTargets);
    }

    [Fact]
    public async Task After_lost_records_the_files_are_taken_back_and_the_original_still_returns()
    {
        using var box = NewBox();
        await box.Apply(A(box));
        File.WriteAllText(box.Box.ManifestFile, "{ broken");
        await box.Apply(A(box));
        Assert.False(box.Box.Engine().Preview(A(box)).NeedsApply);
        await box.Apply();
        Assert.Equal((Stock, StockHard, null), (Read(InGame(box, Levels)), Read(InGame(box, Hard)), Read(InGame(box, New))));
    }

    /// <summary>
    /// The records are damaged, and a mod that was never installed brings a file exactly as the game has it. It looks like one of ours, but
    /// nobody can know, so leaving with the mod it is set aside instead of deleted.
    /// </summary>
    [Fact]
    public async Task After_damaged_records_a_file_that_may_be_the_games_is_set_aside_and_not_deleted()
    {
        using var box = NewBox();
        await box.Apply(box.Box.Bank("Guns"));
        File.WriteAllText(box.Box.ManifestFile, "{ damaged");
        DesiredFile same = Config(box, "New", Levels, Stock);
        await box.Apply(box.Box.Bank("Guns"), same);
        File.Delete(same.SourcePath);
        var result = await box.Apply(box.Box.Bank("Guns"));
        Assert.Contains(result.Warnings, w => w.Contains(Levels, StringComparison.Ordinal) && w.Contains("从游戏里移出来的文件", StringComparison.Ordinal));
        var aside = Assert.Single(box.Box.Engine().SetAside);
        await box.Box.Engine().PutBackAsync(aside.Id, null, Ct);
        Assert.Equal(Stock, Read(InGame(box, Levels)));
    }

    [Theory]
    [InlineData("ReadyOrNot/Config/readme.txt")]
    [InlineData("ReadyOrNot/Content/AILevelData.ini")]
    [InlineData("ReadyOrNot/ConfigOther/a.ini")]
    [InlineData("Engine/Config/BaseEngine.ini")]
    public async Task Nothing_goes_anywhere_else(string target)
    {
        using var box = NewBox();
        var before = box.Snapshot();
        var file = box.Box.Want("A", "x.ini", FileKind.GameConfig, target);
        await Assert.ThrowsAsync<DeploymentException>(() => box.Apply(file));
        File.Delete(file.SourcePath);
        Directory.Delete(Path.GetDirectoryName(file.SourcePath)!);
        Assert.Equal(before, box.Snapshot());
    }

    /// <summary>An older program must not take the records for damaged, or it would forget what is installed.</summary>
    [Fact]
    public async Task Records_have_version_5_only_with_such_a_file()
    {
        using var box = NewBox();
        JsonElement Records() { using var json = JsonDocument.Parse(File.ReadAllText(box.Box.ManifestFile)); return json.RootElement.Clone(); }
        await box.Apply([box.Box.Pak(1, "P"), .. A(box)]);
        Assert.Equal(5, Records().GetProperty("Version").GetInt32());
        Assert.Equal("Pak", Assert.Single(Records().GetProperty("Entries").EnumerateArray()).GetProperty("Kind").GetString());
        Assert.Equal(4, box.Box.Engine().ManagedTargets.Count);
        await box.Apply(box.Box.Pak(1, "P"));
        Assert.Equal(1, Records().GetProperty("Version").GetInt32());
    }
}

/// <summary>Stops every kind of run at every disk call. Afterwards it is as before or as planned, and all three contents are there.</summary>
public class GameConfigCrashTests : GameConfigBase
{
    private static readonly string[] Precious = [Stock, StockHard, "PLAYER levels", "PLAYER new", "PLAYER b"];

    private static async Task<(ScriptBox Box, string Untouched)> Prepare(string action, bool split)
    {
        var box = NewBox();
        // Everything a later step wants is in the library before the first snapshot.
        A(box); B(box); Config(box, "Same", Levels, Stock);
        var untouched = box.Snapshot();
        if (split) box.SplitVolumes();
        ScriptBox.Write(Kept(box, "B", Levels), "PLAYER b");
        if (action == "adopt")
        {
            ScriptBox.Write(Kept(box, "A", Levels), "PLAYER levels");
            ScriptBox.Write(Kept(box, "A", New), "PLAYER new");
            return (box, untouched);
        }
        await box.Apply(A(box));
        ScriptBox.Write(InGame(box, Levels), "PLAYER levels");
        ScriptBox.Write(InGame(box, New), "PLAYER new");
        if (action == "on") await box.Apply();
        // The library already has the new version, without one of the files.
        if (action is "update" or "reset") _ = (Config(box, "A", Levels, "MOD A v2"), Config(box, "A", Hard, "MOD A hard v2"));
        return (box, untouched);
    }

    private static Task Act(string action, ScriptBox box, IDeploymentEngine engine) => action switch
    {
        "off" => engine.ApplyAsync([], null, Ct),
        "restore" => engine.RestoreAllAsync(null, Ct),
        "remove" => engine.RemoveModAsync(Sandbox.IdOf("A"), null, Ct),
        "other" => engine.ApplyAsync(B(box), null, Ct),
        "adopt" => engine.ApplyAsync([Config(box, "Same", Levels)], null, Ct),
        "update" or "reset" => engine.ApplyAsync([Config(box, "A", Levels), Config(box, "A", Hard)], null, Ct),
        _ => engine.ApplyAsync(A(box), null, Ct),
    };

    /// <summary>The library says that the mod was updated: its changed settings go, and only when all else is done.</summary>
    private static IDeploymentEngine Engine(ScriptBox box, string action)
    {
        var engine = box.Box.Engine();
        if (action == "reset") engine.Settings = new([new ResetTask("1", Sandbox.IdOf("A"), "A", [GameConfigPaths.StoreFolder("A")], Array.Empty<string>().ToLookup(v => v), _ => false)], []);
        return engine;
    }

    private static void AssertAllThere(ScriptBox box, string label)
    {
        var all = box.Contents();
        if (label.StartsWith("reset", StringComparison.Ordinal))
        {
            foreach (var content in new[] { Stock, StockHard, "PLAYER b" }) Assert.True(all[content].Any(), $"{label}: '{content}' is gone");
            var isNew = Read(InGame(box, Levels)) == "MOD A v2" && !box.Box.HasJournal;
            Assert.True(isNew || (all["PLAYER levels"].Any() && all["PLAYER new"].Any()) || box.Box.HasJournal || label.EndsWith("restored", StringComparison.Ordinal), $"{label}: deleted without the new version");
            return;
        }
        foreach (var content in Precious) Assert.True(all[content].Any(), $"{label}: '{content}' is gone");
    }

    public static TheoryData<string, bool> Runs
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var action in new[] { "off", "on", "restore", "remove", "other", "adopt", "update", "reset" })
                foreach (var split in new[] { false, true }) data.Add(action, split);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public async Task Every_step(string action, bool split)
    {
        string after;
        int calls;
        {
            var (box, _) = await Prepare(action, split);
            using var __ = box;
            var engine = Engine(box, action);
            await Act(action, box, engine);
            if (action == "reset") Assert.True(!box.Contents()["PLAYER levels"].Any() && !box.Contents()["PLAYER new"].Any());
            AssertAllThere(box, action);
            (after, calls) = (box.Snapshot(), box.Box.Fs.Calls);
        }
        var (sawBefore, sawAfter) = (false, false);
        for (var at = 0; at < calls * 2; at++)
        {
            var (box, untouched) = await Prepare(action, split);
            using var __ = box;
            var label = $"{action} split={split} {(at < calls ? "crash" : "error")} at {at % calls}";
            var before = box.Snapshot();
            var engine = Engine(box, action);
            if (at < calls) box.Box.Fs.CrashAt = at; else box.Box.Fs.FailAt = at - calls;
            // An error can come so late that the run counts as done.
            try { await Act(action, box, engine); }
            catch (Exception ex) when (ex is CrashException or DeploymentException) { }
            AssertAllThere(box, label);
            await box.Box.Engine().RecoverAsync(Ct);
            var now = box.Snapshot();
            Assert.True(now == before || now == after, $"{label}: neither before nor after.\n--- now\n{now}\n--- before\n{before}\n--- after\n{after}");
            (sawBefore, sawAfter) = (sawBefore || now == before, sawAfter || now == after);
            AssertAllThere(box, label);
            Assert.False(box.Box.HasJournal, label);
            Assert.Empty(Directory.GetFiles(box.Box.Root, "*.ronmods-*", SearchOption.AllDirectories));
            await box.Restore();
            Assert.Equal((Stock, StockHard, null), (Read(InGame(box, Levels)), Read(InGame(box, Hard)), Read(InGame(box, New))));
            AssertAllThere(box, label + ", restored");
            if (action is not ("update" or "reset")) Assert.StartsWith(untouched.Split("\n--- kept")[0], box.Snapshot());
        }
        Assert.True(sawBefore && sawAfter);
    }
}
