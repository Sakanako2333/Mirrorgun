using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>Files that were in the game before us and that we only recorded because a mod brings the same ones.</summary>
public class FoundFileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string LogicPak = GameFolders.LogicMods + "/Thing.pak";
    private const string Voice = GameFolders.VoiceMod + "/SWATJudge/a.ogg";

    private static DesiredFile[] Mixed(ScriptBox box, string version = "v1") =>
    [
        .. box.Foo(version),
        Fixed(box, $"Foo-{version}", "Thing.pak", FileKind.LogicModPak, LogicPak, $"MOD logic {version}"),
        Fixed(box, $"Foo-{version}", "a.ogg", FileKind.VoiceOver, Voice, $"MOD voice {version}"),
    ];

    private static DesiredFile Fixed(ScriptBox box, string mod, string file, FileKind kind, string target, string content) =>
        box.Box.Want(mod, file, kind, target, File.Exists(Path.Combine(box.Box.Library, "mods", mod, file)) ? null : content) with { ModId = Sandbox.IdOf("Foo"), ModName = "Foo" };

    /// <summary>The same mod unpacked by hand, with a file it wrote, and another mod that has nothing to do with us.</summary>
    private static (ScriptBox Box, string Hand) ByHand()
    {
        var box = new ScriptBox();
        Mixed(box, "v2");
        foreach (var file in Mixed(box)) ScriptBox.Write(box.Box.Install.Resolve(file.Target), File.ReadAllText(file.SourcePath));
        ScriptBox.Write(box.InMods("Foo/made.txt"), "PLAYER made");
        ScriptBox.Write(box.InMods("Own/Scripts/main.lua"), "own");
        return (box, Game(box));
    }

    private static string Game(ScriptBox box) => string.Join('\n', box.Box.Snapshot().Split('\n').Where(l => !l.StartsWith("library", StringComparison.Ordinal)));

    private static async Task PutAllBack(ScriptBox box)
    {
        foreach (var entry in box.Box.Engine().SetAside) await box.Box.Engine().PutBackAsync(entry.Id, null, Ct);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("restore")]
    [InlineData("remove")]
    [InlineData("update")]
    public async Task They_are_set_aside_in_one_entry_and_never_deleted(string how)
    {
        var (box, hand) = ByHand();
        using var _ = box;
        var time = File.GetLastWriteTimeUtc(box.Box.G(LogicPak));
        await box.Apply(Mixed(box));
        Assert.Equal(hand, Game(box));
        Assert.Empty(box.Box.Engine().SetAside);

        var result = how switch
        {
            "off" => await box.Apply(),
            "restore" => await box.Restore(),
            "remove" => await box.Box.Engine().RemoveModAsync(Sandbox.IdOf("Foo"), null, Ct),
            _ => await box.Apply(Mixed(box, "v2")),
        };

        var entry = Assert.Single(box.Box.Engine().SetAside);
        // util.lua and enabled.txt are the same in both versions, so an update has no reason to touch them.
        Assert.Equal(how == "update" ? 5 : 7, entry.Files.Count);
        var notice = Assert.Single(result.Warnings, w => w.Contains("不是管理器放的"));
        Assert.Contains(entry.Files[0], notice);
        Assert.Contains("放回游戏", notice);
        Assert.Contains(entry.Folder, notice);
        // What only lies in the folder was there before us as well and stays.
        Assert.Equal("PLAYER made", File.ReadAllText(box.InMods("Foo/made.txt")));
        if (how == "update") Assert.Equal("MOD logic v2", File.ReadAllText(box.Box.G(LogicPak)));

        // From now on the copy in the game is ours: it comes and goes without another entry.
        await box.Apply(Mixed(box, "v2"));
        await box.Apply();
        Assert.Equal(how == "update" ? 2 : 1, box.Box.Engine().SetAside.Count);
        await PutAllBack(box);
        Assert.Equal(hand, Game(box));
        Assert.Equal(time, File.GetLastWriteTimeUtc(box.Box.G(LogicPak)));
        Assert.Empty(box.Box.Engine().SetAside);
    }

    [Fact]
    public async Task Put_back_they_are_the_players_again()
    {
        var (box, hand) = ByHand();
        using var _ = box;
        for (var round = 0; round < 3; round++)
        {
            await box.Apply(Mixed(box));
            await box.Apply();
            Assert.Single(box.Box.Engine().SetAside);
            await PutAllBack(box);
            Assert.Equal(hand, Game(box));
        }
    }

    [Fact]
    public async Task Records_without_the_mark_are_treated_as_before()
    {
        var (box, _) = ByHand();
        using var __ = box;
        await box.Apply(Mixed(box));
        var records = File.ReadAllText(box.Box.ManifestFile);
        Assert.Contains("\"Found\": true", records);
        File.WriteAllText(box.Box.ManifestFile, records.Replace("\"Found\": true", "\"RequestedLink\": false"));
        await box.Apply();
        Assert.Empty(box.Box.Engine().SetAside);
        Assert.False(File.Exists(box.Box.G(LogicPak)));
    }

    [Fact]
    public async Task Saving_space_does_not_replace_them_by_a_link()
    {
        var (box, _) = ByHand();
        using var __ = box;
        await box.Apply([.. Mixed(box).Select(f => f with { SeparateCopy = true })]);
        Assert.False(box.Box.Engine().Preview(Mixed(box)).NeedsApply);
    }

    [Fact]
    public async Task Without_the_library_they_stay_in_the_game()
    {
        var (box, hand) = ByHand();
        using var _ = box;
        await box.Apply(Mixed(box));
        Directory.Move(box.Box.Library, box.Box.Library + "-away");
        var result = await box.Restore();
        Assert.Equal(hand, Game(box));
        Assert.Contains(result.Warnings, w => w.Contains("Thing.pak") && w.Contains("留在了原处"));
        Assert.False(Directory.Exists(box.Box.Library));
    }

    [Fact]
    public async Task A_shared_library_stays_because_mods_put_in_by_hand_may_use_it()
    {
        using var box = new ScriptBox();
        DesiredFile[] files = [.. box.Foo(), box.Script("Foo", "v1", "shared/Lib/lib.lua", "MOD lib")];
        var lib = box.InMods("shared/Lib/lib.lua");
        ScriptBox.Write(lib, "MOD lib");
        await box.Apply(files);
        Assert.Equal([files[^1].Target], box.Box.Engine().StayingFiles);
        await box.Box.Engine().RemoveModAsync(Sandbox.IdOf("Foo"), null, Ct);
        Assert.True(File.Exists(lib));
        Assert.Empty(box.Box.Engine().SetAside);
        Assert.Empty(box.Box.Engine().ManagedTargets);
    }

    [Fact]
    public async Task A_bank_that_an_update_replaces_is_set_aside()
    {
        using var box = new ScriptBox();
        Sandbox.Outside(box.Box.G(Sandbox.WeaponsBank), "MOD bank 1");
        var v1 = box.Box.Want("B", "1.bank", FileKind.FmodBank, Sandbox.WeaponsBank, "MOD bank 1");
        await box.Apply(v1);
        var v2 = box.Box.Want("B", "2.bank", FileKind.FmodBank, Sandbox.WeaponsBank, "MOD bank 2");
        await box.Apply(v2);
        Assert.Equal("MOD bank 2", File.ReadAllText(box.Box.G(Sandbox.WeaponsBank)));
        Assert.Equal([Sandbox.WeaponsBank], Assert.Single(box.Box.Engine().SetAside).Files);
    }

    // ---------- leftover settings ----------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Leftover_settings_survive_an_update_that_brings_them(bool changedMeanwhile)
    {
        using var box = new ScriptBox();
        ScriptBox.Write(box.InMods("Foo/state.txt"), "PLAYER state");
        await box.Apply(box.Foo());
        Assert.Equal([InstallTarget.Create(TargetRoot.Game, Ue4ssPaths.ModsRoot(Ue4ssLayout.New) + "/Foo/state.txt")], box.Box.Engine().StayingFiles);
        var mine = "PLAYER state";
        if (changedMeanwhile) ScriptBox.Write(box.InMods("Foo/state.txt"), mine = "PLAYER state after playing");

        var result = await box.Apply(box.Foo("v2"));
        Assert.Contains(result.Warnings, w => w.Contains("保留了你改过的 Foo/state.txt"));
        Assert.Equal(mine, File.ReadAllText(box.InMods("Foo/state.txt")));
        Assert.False(box.Box.Engine().Preview(box.Foo("v2")).NeedsApply);
        for (var round = 0; round < 2; round++)
        {
            await box.Apply();
            // Nothing is left that would make the folder look like somebody else's.
            Assert.False(Directory.Exists(box.InMods("Foo")));
            box.AssertOnce("off", mine);
            await box.Apply(box.Foo("v2"));
            Assert.Equal(mine, File.ReadAllText(box.InMods("Foo/state.txt")));
        }
    }

    // ---------- put back beside ours ----------

    [Fact]
    public async Task A_script_folder_is_not_put_back_into_ours()
    {
        using var box = new ScriptBox();
        foreach (var name in new[] { "Scripts/main.lua", "saves/a.bin", "config.ini" }) ScriptBox.Write(box.InMods("Foo/" + name), "PLAYER " + name);
        ScriptBox.Write(box.InMods("Own/Scripts/main.lua"), "own");
        ScriptBox.Write(box.InRoot("UE4SS.log"), "PLAYER log");
        var hand = Game(box);
        await box.Box.Engine().SetAsideAsync([InstallTarget.Create(TargetRoot.Game, Ue4ssPaths.Root(Ue4ssLayout.New))], null, Ct);
        await box.Apply([.. box.Loader(), .. box.Foo()]);
        var ours = Game(box);

        var result = await box.Box.Engine().PutBackAsync(Assert.Single(box.Box.Engine().SetAside).Id, null, Ct);
        Assert.Contains(result.Warnings, w => w.Contains("Mods/Foo 没有放回") && w.Contains("停用 Foo"));
        Assert.Contains(result.Warnings, w => w.Contains("UE4SS.log 没有放回") && w.Contains("需要 UE4SS 的 mod"));
        Assert.Equal(4, Assert.Single(box.Box.Engine().SetAside).Files.Count);
        // The other mod in the entry is not held back.
        Assert.Equal("own", File.ReadAllText(box.InMods("Own/Scripts/main.lua")));
        File.Delete(box.InMods("Own/Scripts/main.lua"));
        Directory.Delete(box.InMods("Own"), recursive: true);
        Assert.Equal(ours, Game(box));

        await box.Apply();
        await PutAllBack(box);
        ScriptBox.Write(box.InMods("Own/Scripts/main.lua"), "own");
        Assert.Equal(hand, Game(box));
        Assert.Empty(box.Box.Engine().StoredPlayerFiles);
    }

    // ---------- changed code of another version ----------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Changed_code_comes_back_with_the_version_it_was_made_for(bool offBetween)
    {
        using var box = new ScriptBox();
        await box.Apply(box.Foo());
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main 1");
        ScriptBox.Write(box.InMods("Foo/Scripts/old.lua"), "PLAYER old");
        if (offBetween) await box.Apply();
        var said = (await box.Apply(box.Foo("v2"))).Warnings;
        Assert.Contains(said, w => w.Contains("main.lua 换成了新版") && w.Contains("自动放回"));
        Assert.Equal("MOD main v2", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main 2");

        for (var round = 0; round < 2; round++)
        {
            if (offBetween) await box.Apply();
            await box.Apply(box.Foo());
            Assert.Equal("PLAYER main 1", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
            Assert.Equal("PLAYER old", File.ReadAllText(box.InMods("Foo/Scripts/old.lua")));
            Assert.False(box.Box.Engine().Preview(box.Foo()).NeedsApply);
            if (offBetween) await box.Apply();
            await box.Apply(box.Foo("v2"));
            Assert.Equal("PLAYER main 2", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
            box.AssertOnce($"round {round}", "PLAYER main 1", "PLAYER main 2", "PLAYER old");
        }
    }

    [Fact]
    public async Task Changed_code_does_not_replace_the_version_that_stays_installed()
    {
        using var box = new ScriptBox();
        await box.Apply(box.Foo());
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main 1");
        await box.Apply(box.Foo("v2"));
        await box.Apply(box.Foo());
        // The player goes back to the mod's own file, by hand: an outdated copy of an earlier try must not come instead.
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main 1b");
        await box.Apply(box.Foo("v2"));
        await box.Apply(box.Foo());
        Assert.Equal("PLAYER main 1b", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "MOD main v1");
        await box.Apply(box.Foo());
        Assert.Equal("MOD main v1", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
    }

    // ---------- interrupted ----------

    [Theory]
    [InlineData("off", false)]
    [InlineData("off", true)]
    [InlineData("update", false)]
    [InlineData("update", true)]
    [InlineData("put back", false)]
    [InlineData("revive", false)]
    public async Task A_stop_at_any_point_leaves_the_state_before_or_after(string action, bool otherVolume)
    {
        async Task<ScriptBox> Prepare()
        {
            var (box, _) = ByHand();
            if (otherVolume) box.Box.SplitVolumes();
            await box.Apply(Mixed(box));
            if (action is "put back") await box.Apply();
            if (action is "revive")
            {
                ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main 1");
                await box.Apply(Mixed(box, "v2"));
                ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main 2");
            }
            return box;
        }
        Task Act(ScriptBox box, IDeploymentEngine engine) => action switch
        {
            "off" => engine.ApplyAsync([], null, Ct),
            "update" => engine.ApplyAsync(Mixed(box, "v2"), null, Ct),
            "revive" => engine.ApplyAsync(Mixed(box), null, Ct),
            _ => engine.PutBackAsync(engine.SetAside.Single().Id, null, Ct),
        };
        // The folder of the entry has the time and a random part in its name, and so has its manifest.
        static string Look(ScriptBox box) => string.Join('\n', System.Text.RegularExpressions.Regex.Replace(box.Snapshot(), @"\d{8}-\d{6}-[0-9a-f]+", "RUN").Split('\n').Where(l => l.Contains('/')).Order(StringComparer.Ordinal))
            .Replace("manifest.json = {", "manifest.json");
        string[] hand = ["PLAYER made", "MOD logic v1", "MOD voice v1"];

        string after;
        int calls;
        using (var clean = await Prepare())
        {
            var engine = clean.Box.Engine();
            await Act(clean, engine);
            (after, calls) = (Look(clean), clean.Box.Fs.Calls);
        }
        var box = await Prepare();
        try
        {
            var before = Look(box);
            Assert.NotEqual(before, after);
            for (var at = 0; at < calls; at++)
            {
                var engine = box.Box.Engine();
                box.Box.Fs.CrashAt = at;
                try { await Act(box, engine); } catch (Exception) { }
                if (at % 2 == 1) box.Box.Fs.LosePower();
                await box.Box.Engine().RecoverAsync(Ct);
                var now = Look(box);
                Assert.True(now == before || now == after, $"{action} stopped at {at}:\n{now}\n--- before\n{before}\n--- after\n{after}");
                foreach (var content in hand) Assert.True(box.Places(content).Length >= (content[0] == 'P' ? 1 : 2), $"{action} stopped at {at}: {content}");
                Assert.False(box.Box.HasJournal);
                if (now == before) continue;
                box.Dispose();
                box = await Prepare();
            }
        }
        finally
        {
            box.Dispose();
        }
    }
}
