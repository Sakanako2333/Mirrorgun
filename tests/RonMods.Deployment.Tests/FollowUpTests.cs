using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>What the preview says about things that applying does not do, and leftovers of interrupted runs.</summary>
public class FollowUpTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---------- 3-9 ----------

    [Fact]
    public async Task A_map_cache_the_game_already_has_is_reported_as_skipped_every_time()
    {
        using var box = new Sandbox();
        var map = box.WorldGen("Map");
        var pak = box.Pak(1, "Map");
        Sandbox.Outside(box.Install.Resolve(map.Target), "made by the game");

        for (var round = 0; round < 3; round++)
        {
            var preview = box.Engine().Preview([pak, map]);
            var skipped = Assert.Single(preview.Skipped);
            Assert.Equal((map.Target, map.ModId), (skipped.Target, skipped.ModId));
            Assert.Contains("已经有", skipped.Reason);
            Assert.EndsWith("。", skipped.Reason);
            Assert.Equal(round == 0, preview.NeedsApply);
            await box.Engine().ApplyAsync([pak, map], null, Ct);
        }
        Assert.Equal("made by the game", File.ReadAllText(box.Install.Resolve(map.Target)));
    }

    [Fact]
    public async Task A_map_cache_the_game_has_rewritten_is_reported_as_skipped_too()
    {
        using var box = new Sandbox();
        var map = box.WorldGen("Map");
        await box.Engine().ApplyAsync([map], null, Ct);
        Assert.Empty(box.Engine().Preview([map]).Skipped);
        Sandbox.Outside(box.Install.Resolve(map.Target), "rewritten by the game");

        Assert.Contains("游戏自己", Assert.Single(box.Engine().Preview([map]).Skipped).Reason);
        await box.Engine().ApplyAsync([map], null, Ct);
        var after = box.Engine().Preview([map]);
        Assert.Single(after.Skipped);
        Assert.False(after.NeedsApply);
    }

    // ---------- 3-10 ----------

    [Fact]
    public async Task A_lost_backup_does_not_ask_to_be_applied_again_and_again()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);
        var backup = box.Original(Sandbox.WeaponsBank);
        File.Move(backup, box.Root + "/elsewhere");

        for (var round = 0; round < 2; round++)
        {
            var preview = box.Engine().Preview([bank]);
            var lost = Assert.Single(preview.Drifted);
            Assert.Equal((DriftKind.BackupMissing, false), (lost.Kind, lost.FixedByApply));
            Assert.False(preview.NeedsApply);
            Assert.False(Assert.Single(box.Engine().CheckDrift()).FixedByApply);
            await box.Engine().ApplyAsync([bank], null, Ct);
        }
        // Another change is still offered, and the loss is still not something it repairs.
        var more = box.Engine().Preview([bank, box.Pak(1, "A")]);
        Assert.True(more.NeedsApply);
        Assert.False(Assert.Single(more.Drifted).FixedByApply);
        // Switched off, applying ends it: the file is given up and forgotten.
        var off = box.Engine().Preview([]);
        Assert.Equal((false, true), (off.HasChanges, off.NeedsApply));

        File.Move(box.Root + "/elsewhere", backup);
        Assert.Empty(box.Engine().Preview([bank]).Drifted);
        await box.Engine().ApplyAsync([], null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
    }

    // ---------- 3-14 ----------

    [Fact]
    public async Task Mods_with_a_path_over_the_limit_are_named_and_the_others_can_be_installed()
    {
        using var box = new Sandbox();
        var fine = box.Pak(1, "A");
        // 𠮷 is one character to the reader and two to Windows.
        var longMod = box.Pak(2, "战术夜视仪和武器音效合集𠮷", "很长很长很长很长很长很长的文件名.pak");
        var alsoLongMod = box.Pak(2, "战术夜视仪和武器音效合集𠮷", "x.pak");
        var path = box.Install.Resolve(longMod.Target);
        box.MaxPath = path.Length + ".ronmods-tmp".Length + 1;
        Assert.Empty(box.Engine().FindTooLong([fine, longMod, alsoLongMod]));
        box.MaxPath--;

        var before = box.Snapshot();
        var refused = Assert.Single(box.Engine().FindTooLong([fine, longMod, alsoLongMod]));
        Assert.Equal(before, box.Snapshot());

        Assert.Equal(longMod.ModId, refused.ModId);
        Assert.Contains(path, refused.Message);
        Assert.Contains($"{path.Length} 个字符", refused.Message);
        Assert.Contains("整个", refused.Message);
        Assert.Contains("更短的", refused.Message);
        Assert.Contains("改名没有用", refused.Message);

        var error = Assert.Throws<DeploymentException>(() => box.Engine().Preview([fine, longMod]));
        Assert.DoesNotContain("起短一点", error.Message);
        await box.Engine().ApplyAsync([fine], null, Ct);
    }

    [Fact]
    public void A_too_long_path_in_the_save_folder_gives_no_advice_about_the_game_folder()
    {
        using var box = new Sandbox();
        var cache = box.WorldGen("Map", "A_very_long_map_name_WorldGen_155543.sav");
        box.MaxPath = box.Install.Resolve(cache.Target).Length;

        var refused = Assert.Single(box.Engine().FindTooLong([cache]));
        Assert.Contains("存档", refused.Message);
        Assert.DoesNotContain("Steam", refused.Message);
    }

    // ---------- records of player files ----------

    [Fact]
    public async Task A_player_file_that_only_gets_a_newer_record_is_not_counted_as_unrecorded()
    {
        using var box = new ScriptBox();
        await box.Apply(box.Foo());
        var config = box.InMods("Foo/Scripts/config.lua");
        ScriptBox.Write(config, "PLAYER config");
        ScriptBox.Write(box.InMods("Foo/state.txt"), "PLAYER state");

        var update = box.Box.Engine().Preview(box.Foo("v2"));
        Assert.Contains(update.PlayerFiles, f => f is { Action: PlayerFileAction.Keep, Path: "Scripts/config.lua" });
        Assert.True(update.NeedsApply);
        // util.lua and enabled.txt have the same content in both versions; only their source is new.
        Assert.Equal(2, update.Unrecorded);

        // Nothing but the player's own files is touched by this version: no reason to apply, and nothing goes wrong without it.
        DesiredFile[] onlyConfig = [.. box.Foo().Select(f => f.Target.RelativePath.EndsWith("config.lua", StringComparison.Ordinal)
            ? box.Script("Foo", "v1b", "Foo/Scripts/config.lua", "MOD config v1b") : f)];
        var small = box.Box.Engine().Preview(onlyConfig);
        Assert.Equal((0, false), (small.Unrecorded, small.NeedsApply));

        await box.Apply(box.Foo("v2"));
        Assert.Equal((0, false), (box.Box.Engine().Preview(box.Foo("v2")).Unrecorded, box.Box.Engine().Preview(box.Foo("v2")).NeedsApply));
        await box.Restore();
        box.AssertOnce("restored", "PLAYER config", "PLAYER state");
    }

    [Fact]
    public async Task A_player_file_whose_record_names_another_mod_still_needs_an_apply()
    {
        using var box = new ScriptBox();
        var first = box.Script("First", "v1", "Foo/Scripts/config.lua", "MOD config");
        await box.Apply(first);
        ScriptBox.Write(box.InMods("Foo/Scripts/config.lua"), "PLAYER config");
        var second = box.Script("Second", "v1", "Foo/Scripts/config.lua", "MOD other config");

        Assert.True(box.Box.Engine().Preview([second]).NeedsApply);
        await box.Apply(second);
        Assert.Equal(second.ModId, box.Box.Engine().ManagedOwners[second.Target]);
        Assert.False(box.Box.Engine().Preview([second]).NeedsApply);
    }

    // ---------- files kept under a temporary name ----------

    [Theory]
    [InlineData("update")]
    [InlineData("remove")]
    [InlineData("reorder")]
    public async Task A_leftover_under_our_temporary_name_is_neither_lost_nor_in_the_way(string change)
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "A") with { SeparateCopy = true };
        await box.Engine().ApplyAsync([pak], null, Ct);
        var path = box.Install.Resolve(pak.Target);
        var name = path + (change == "reorder" ? ".ronmods-mv" : ".ronmods-old");
        Sandbox.Outside(name, "kept by an earlier version");
        DesiredFile[] next = change switch
        {
            "update" => [box.Want("A", "x.pak", FileKind.Pak, pak.Target.RelativePath, "MOD A version 2") with { SeparateCopy = true }],
            "remove" => [],
            _ => [box.Pak(2, "A") with { SeparateCopy = true }],
        };
        var before = box.Snapshot();

        // Undone at any point it is back in its place; done, it is in the folder for kept files.
        for (var crashAt = 0; ; crashAt++)
        {
            var engine = box.Engine();
            box.Fs.CrashAt = crashAt;
            try { await engine.ApplyAsync(next, null, Ct); }
            catch (Exception) when (box.Fs.Dead) { }
            if (!box.Fs.Dead) break;
            box.Fs.LosePower();
            await box.Engine().RecoverAsync(Ct);
            if (box.SupersededFiles.Length == 0) Assert.True(before == box.Snapshot(), $"crash at {crashAt}");
            else break;
        }
        await box.Engine().ApplyAsync(next, null, Ct);

        Assert.Equal("kept by an earlier version", File.ReadAllText(Assert.Single(box.SupersededFiles)));
        Assert.False(File.Exists(name));
        foreach (var file in next) Assert.Equal(File.ReadAllText(file.SourcePath), File.ReadAllText(box.Install.Resolve(file.Target)));
        if (change == "remove") Assert.False(Directory.Exists(box.G(GameFolders.ManagedPaks)));
    }

    [Fact]
    public async Task A_kept_file_stays_where_it_is_when_the_library_cannot_take_it()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "A") with { SeparateCopy = true };
        await box.Engine().ApplyAsync([pak], null, Ct);
        var parked = box.Install.Resolve(pak.Target) + ".ronmods-old";
        var engine = box.Engine();
        box.Fs.Fail = (operation, path) =>
        {
            if (operation == "write" && path.EndsWith("manifest.json", StringComparison.Ordinal)) Sandbox.Outside(parked, "changed late");
            return operation == "mkdir" && path.Contains("_superseded", StringComparison.Ordinal) ? Errors.DiskFull() : null;
        };

        var result = await engine.ApplyAsync([], null, Ct);

        Assert.Contains(result.Warnings, w => w.Contains(parked) && w.Contains("没有删除"));
        Assert.Equal("changed late", File.ReadAllText(parked));
        Assert.False(box.HasJournal);
        // The next change at that place takes it along.
        await box.Engine().ApplyAsync([pak], null, Ct);
        await box.Engine().ApplyAsync([], null, Ct);
        Assert.Equal("changed late", File.ReadAllText(Assert.Single(box.SupersededFiles)));
        Assert.False(Directory.Exists(Path.GetDirectoryName(parked)));
    }

    // ---------- library deleted while a run was interrupted ----------

    /// <summary>
    /// Every kind of change in one run, stopped at every point, then the library folder is deleted. Recovery ends, and
    /// no content that was still on disk outside the library is gone afterwards.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_run_interrupted_before_the_library_was_deleted_can_be_ended_without_deleting_anything(bool powerFailure)
    {
        var (withMissing, withLeft) = (0, 0);
        for (var crashAt = 0; ; crashAt++)
        {
            using var box = new Sandbox();
            var (first, next) = await Mixed(box);
            var engine = box.Engine();
            box.Fs.CrashAt = crashAt;
            try { await engine.ApplyAsync(next, null, Ct); }
            catch (Exception) when (box.Fs.Dead) { }
            if (!box.Fs.Dead) break;
            if (powerFailure) box.Fs.LosePower();
            Directory.Delete(box.Library, recursive: true);
            var hadJournal = box.HasJournal;
            var committed = hadJournal && File.ReadAllText(box.ManifestFile).Contains("OtherSounds", StringComparison.Ordinal);
            var contents = Contents(box);

            // Stopped again on the way, too.
            for (var again = 0; ; again++)
            {
                var recovering = box.Engine();
                box.Fs.CrashAt = again;
                try { await recovering.RecoverAsync(Ct); }
                catch (Exception) when (box.Fs.Dead) { }
                if (powerFailure) box.Fs.LosePower();
                if (!box.Fs.Dead) break;
            }

            Assert.False(box.HasJournal, $"crash at {crashAt}");
            Assert.Null(await box.Engine().RecoverAsync(Ct));
            Assert.False(Directory.Exists(box.Library));
            if (!hadJournal || committed) continue;
            var after = Contents(box);
            foreach (var content in contents) Assert.True(after.Contains(content), $"crash at {crashAt}: '{content}' is gone");
            Assert.Equal("the player's progress", File.ReadAllText(box.A(Sandbox.PlayerSave)));
            if (Notes(box) is not [var note]) continue;
            var text = File.ReadAllText(note);
            Assert.Contains("验证游戏文件的完整性", text);
            if (!File.Exists(box.G(Sandbox.UiBank)))
            {
                withMissing++;
                Assert.Contains(box.G(Sandbox.UiBank), text);
            }
            if (text.Contains("留在游戏里", StringComparison.Ordinal)) withLeft++;
            // The manager can work again: whatever is recorded can be taken out.
            await box.Engine().RestoreAllAsync(null, Ct);
            Assert.Empty(box.Engine().ManagedTargets);
            _ = first;
        }
        Assert.True(withMissing > 0 && withLeft > 0);
    }

    [Fact]
    public async Task Originals_of_a_library_that_was_only_moved_away_come_back_with_it()
    {
        var tried = 0;
        for (var crashAt = 0; ; crashAt++)
        {
            using var box = new Sandbox();
            var bank = box.Bank("GunSounds");
            var engine = box.Engine();
            box.Fs.CrashAt = crashAt;
            try { await engine.ApplyAsync([bank], null, Ct); }
            catch (Exception) when (box.Fs.Dead) { }
            if (!box.Fs.Dead) break;
            if (!box.HasJournal || !File.Exists(box.Original(Sandbox.WeaponsBank)) || File.Exists(box.ManifestFileOrNull)) continue;
            tried++;
            Directory.Move(box.Library, box.Library + "-moved");

            var result = await box.Engine().RecoverAsync(Ct);
            var said = Assert.Single(result!.Warnings);
            Assert.Contains(box.Library, said);
            Assert.Contains("没有删除任何", said);
            Assert.Contains("验证游戏文件的完整性", said);
            Assert.Contains(Assert.Single(Notes(box)), said);

            Directory.Move(box.Library + "-moved", box.Library);
            await box.Engine().RestoreAllAsync(null, Ct);
            Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        }
        Assert.True(tried > 1);
    }

    // ---------- start markers written for several steps at once ----------

    [Fact]
    public async Task A_power_failure_at_any_point_of_a_mixed_run_leaves_the_state_before_or_after()
    {
        // Rotated places and a new order on top of the other changes: many steps use a path of an earlier one.
        async Task<(Sandbox Box, DesiredFile[] Next)> Start()
        {
            var box = new Sandbox();
            var (first, next) = await Mixed(box);
            DesiredFile At(string mod, int slot) => box.Want(mod, "x.pak", FileKind.Pak, $"{GameFolders.ManagedPaks}/{slot:0000}-slot/x.pak");
            await box.Engine().ApplyAsync([.. first, At("A", 11), At("B", 12), At("C", 13)], null, Ct);
            return (box, [.. next, At("A", 12), At("B", 13), At("C", 11)]);
        }
        string after;
        {
            var (box, next) = await Start();
            using var _ = box;
            await box.Engine().ApplyAsync(next, null, Ct);
            after = box.Snapshot();
        }
        for (var crashAt = 0; ; crashAt++)
        {
            var (box, next) = await Start();
            using var _ = box;
            var before = box.Snapshot();
            var engine = box.Engine();
            box.Fs.CrashAt = crashAt;
            try { await engine.ApplyAsync(next, null, Ct); }
            catch (Exception) when (box.Fs.Dead) { }
            if (!box.Fs.Dead) break;
            box.Fs.LosePower();
            await box.Engine().RecoverAsync(Ct);
            var now = box.Snapshot();
            Assert.True(now == before || now == after, $"crash at {crashAt}:\n{now}");
        }
    }

    [Fact]
    public async Task A_thousand_small_files_do_not_cost_a_thousand_flushes()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync(Enumerable.Range(0, 1000).Select(i => box.Pak(i + 1, $"Mod{i}")).ToList(), null, Ct);
        var moved = Enumerable.Range(0, 1000).Select(i => box.Pak(i + 2, $"Mod{i}")).ToList();
        var engine = box.Engine();
        await engine.ApplyAsync(moved, null, Ct);
        Assert.InRange(box.Fs.Flushes, 1, 60);
        engine = box.Engine();
        await engine.ApplyAsync([], null, Ct);
        Assert.InRange(box.Fs.Flushes, 1, 30);
    }

    [Fact]
    public async Task Setting_files_aside_can_be_ended_too_and_leaves_no_empty_voice_folder()
    {
        var lost = 0;
        for (var crashAt = 0; ; crashAt++)
        {
            using var box = new Sandbox();
            var voice = box.G($"{GameFolders.VoiceMod}/SWATJudge/a.ogg");
            Sandbox.Outside(voice, "by hand");
            var engine = box.Engine();
            box.Fs.CrashAt = crashAt;
            try { await engine.SetAsideAsync([InstallTarget.Create(TargetRoot.Game, GameFolders.VoiceMod)], null, Ct); }
            catch (Exception) when (box.Fs.Dead) { }
            if (!box.Fs.Dead) break;
            Directory.Delete(box.Library, recursive: true);
            var folderWasGone = !Directory.Exists(Path.GetDirectoryName(voice));
            await box.Engine().RecoverAsync(Ct);
            Assert.False(box.HasJournal);
            // Empty it would mute the character.
            if (folderWasGone) Assert.False(Directory.Exists(Path.GetDirectoryName(voice)));
            if (Notes(box) is not [var note]) continue;
            lost++;
            Assert.Contains(voice, File.ReadAllText(note));
        }
        Assert.True(lost > 0);
    }

    private static string[] Notes(Sandbox box) => Directory.GetFiles(box.State, "恢复说明-*.txt", SearchOption.AllDirectories);

    /// <summary>What is in the game and save folders. Half-written copies are nobody's.</summary>
    private static HashSet<string> Contents(Sandbox box) =>
        [.. new[] { box.Game, box.AppData }.SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories))
            .Where(f => !f.EndsWith(".ronmods-tmp", StringComparison.Ordinal) && !f.EndsWith(".ronmods-new", StringComparison.Ordinal)).Select(File.ReadAllText)];

    /// <summary>Second run: replaces an original, puts one back, updates, removes, moves in the load order and adds.</summary>
    private static async Task<(DesiredFile[] First, DesiredFile[] Next)> Mixed(Sandbox box)
    {
        DesiredFile Copy(DesiredFile f) => f with { SeparateCopy = true };
        DesiredFile[] first = [Copy(box.Pak(1, "Stays")), Copy(box.Pak(2, "Moves")), Copy(box.Pak(3, "Goes")), box.Bank("GunSounds")];
        await box.Engine().ApplyAsync(first, null, Ct);
        DesiredFile[] next =
        [
            Copy(box.Want("Stays-v2", "x.pak", FileKind.Pak, first[0].Target.RelativePath)), Copy(box.Pak(4, "Moves")), Copy(box.Pak(5, "New")),
            box.Bank("OtherSounds", "UI.bank"),
        ];
        return (first, next);
    }
}
