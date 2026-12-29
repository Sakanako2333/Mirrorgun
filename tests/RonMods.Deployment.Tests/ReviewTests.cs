using System.Text.Json.Nodes;
using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>Cases from the outside review (docs/交接/codex): each one lost or wrongly deleted a file before.</summary>
public class ReviewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static InstallTarget T(string relative) => InstallTarget.Create(TargetRoot.Game, relative);

    /// <summary>Writes into the existing file, as an editor or a patcher does; its other name sees the change too.</summary>
    private static void EditInPlace(string path, string content, DateTime? time = null)
    {
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Write)) file.Write(System.Text.Encoding.UTF8.GetBytes(content));
        File.SetLastWriteTimeUtc(path, time ?? File.GetLastWriteTimeUtc(path).AddMinutes(3));
    }

    // ---------- 1-2 ----------

    /// <summary>
    /// The mod's bank has the size and time of the stock bank. Power fails during recovery: undo markers that were
    /// returned but not flushed are gone, while the moves themselves happened. The stock bank must survive.
    /// </summary>
    [Fact]
    public async Task A_power_failure_during_recovery_never_deletes_the_original_that_was_put_back()
    {
        async Task<(Sandbox Box, DesiredFile[] Next, string Before)> Start()
        {
            var box = new Sandbox();
            var pak = box.Pak(1, "A");
            await box.Engine().ApplyAsync([pak], null, Ct);
            var bank = box.Want("Look", "Weapons.bank", FileKind.FmodBank, Sandbox.WeaponsBank, "alike weapons bank");
            Assert.Equal(new FileInfo(box.G(Sandbox.WeaponsBank)).Length, bank.Size);
            File.SetLastWriteTimeUtc(bank.SourcePath, File.GetLastWriteTimeUtc(box.G(Sandbox.WeaponsBank)));
            // Replaces the bank, updates the pak in place.
            return (box, [bank, box.Want("A", "x.pak", FileKind.Pak, pak.Target.RelativePath, "MOD A version 2")], box.Snapshot());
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
                box.Fs.LosePower();
                var interrupted = box.Engine();
                box.Fs.CrashAt = recoveryCrashAt;
                try { await interrupted.RecoverAsync(Ct); }
                catch (Exception) when (box.Fs.Dead) { }
                var finished = !box.Fs.Dead;
                box.Fs.LosePower();
                await box.Engine().RecoverAsync(Ct);

                var now = box.Snapshot();
                Assert.True(now == before || now == after, $"crash at {crashAt}, power failure in recovery at {recoveryCrashAt}:\n{now}");
                if (finished) break;
            }
        }
    }

    // ---------- 1-5 ----------

    [Fact]
    public async Task A_manifest_that_cannot_be_read_stops_recovery_instead_of_undoing_a_committed_run()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Bank("GunSounds")], null, Ct);
        // Killed after the commit, in the middle of the cleanup.
        var engine = box.Engine();
        box.Fs.Fail = (operation, path) => operation == "delete" && path.EndsWith(".ronmods-old", StringComparison.Ordinal) ? new CrashException() : null;
        await Assert.ThrowsAnyAsync<Exception>(() => engine.RestoreAllAsync(null, Ct));
        Assert.True(box.HasJournal);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        var committed = box.Snapshot();

        var locked = box.Engine();
        box.Fs.FailRead = path => path.EndsWith("manifest.json", StringComparison.Ordinal) ? Errors.SharingViolation() : null;
        var error = await Assert.ThrowsAsync<DeploymentException>(() => locked.RecoverAsync(Ct));
        Assert.Contains("读不到", error.Message);
        Assert.Contains("没有改动任何文件", error.Message);
        Assert.True(box.HasJournal);
        Assert.Equal(committed, box.Snapshot());
        // Nothing else may start from "we own nothing" either.
        await Assert.ThrowsAsync<DeploymentException>(() => locked.ApplyAsync([], null, Ct));
        Assert.Throws<DeploymentException>(() => locked.Preview([]));
        Assert.Throws<DeploymentException>(() => locked.ManagedTargets);
        Assert.Equal(committed, box.Snapshot());

        Assert.NotNull(await box.Engine().RecoverAsync(Ct));
        Assert.False(box.HasJournal);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.Empty(Directory.GetFiles(box.Root, "*.ronmods-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task With_a_damaged_manifest_an_interrupted_run_is_neither_undone_nor_finished()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Bank("GunSounds")], null, Ct);
        var engine = box.Engine();
        box.Fs.Fail = (operation, path) => operation == "delete" && path.EndsWith(".ronmods-old", StringComparison.Ordinal) ? new CrashException() : null;
        await Assert.ThrowsAnyAsync<Exception>(() => engine.RestoreAllAsync(null, Ct));
        File.WriteAllText(box.ManifestFile, "{ not json");
        var before = box.Snapshot();

        var result = await box.Engine().RecoverAsync(Ct);

        Assert.Contains(result!.Warnings, w => w.Contains("没有删除任何文件"));
        Assert.Equal(before, box.Snapshot());
        Assert.False(box.HasJournal);
        Assert.Single(Directory.GetFiles(box.State, "journal.damaged-*", SearchOption.AllDirectories));
    }

    // ---------- 1-6 ----------

    [Fact]
    public async Task Recovery_waits_for_the_library_drive_when_the_moved_original_is_out_of_sight()
    {
        var tried = 0;
        for (var crashAt = 0; ; crashAt++)
        {
            using var box = new Sandbox();
            var bank = box.Bank("GunSounds");
            var before = box.Snapshot();
            box.SplitVolumes();
            var engine = box.Engine();
            box.Fs.CrashAt = crashAt;
            try { await engine.ApplyAsync([bank], null, Ct); }
            catch (Exception) when (box.Fs.Dead) { }
            if (!box.Fs.Dead) break;
            // The moment in question: the original is in the library and the mod's file not yet in the game.
            if (File.Exists(box.G(Sandbox.WeaponsBank)) || !box.HasJournal) continue;
            tried++;

            var unplugged = box.Library + "-unplugged";
            Directory.Move(box.Library, unplugged);
            var noDrive = box.Engine();
            box.Fs.Unplugged = box.Library;
            var error = await Assert.ThrowsAsync<DeploymentException>(() => noDrive.RecoverAsync(Ct));
            Assert.Contains("磁盘", error.Message);
            Assert.True(box.HasJournal, $"crash at {crashAt}");
            Assert.True(box.Engine().HasInterruptedRun);

            Directory.Move(unplugged, box.Library);
            Assert.NotNull(await box.Engine().RecoverAsync(Ct));
            Assert.True(before == box.Snapshot(), $"crash at {crashAt}");
            Assert.False(box.Engine().HasInterruptedRun);
        }
        Assert.True(tried > 0);
    }

    // ---------- 1-7 ----------

    [Theory]
    [InlineData("restore")]
    [InlineData("remove")]
    [InlineData("apply")]
    public async Task A_file_steam_replaces_between_plan_and_run_is_not_removed(string action)
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        var movie = box.Want("Intro", "intro.mp4", FileKind.Movie, Sandbox.Intro);
        var save = box.WorldGen("Map");
        var pak = box.Pak(1, "A");
        await box.Engine().ApplyAsync([bank, movie, save, pak], null, Ct);
        string[] managed = [box.G(Sandbox.WeaponsBank), box.G(Sandbox.Intro), box.Install.Resolve(save.Target), box.Install.Resolve(pak.Target)];

        foreach (var victim in managed)
        {
            var engine = box.Engine();
            box.Fs.Fail = (operation, path) =>
            {
                if (operation == "write" && path.EndsWith("journal.json", StringComparison.Ordinal)) Sandbox.Outside(victim, "written by steam or the game just now");
                return null;
            };
            var error = await Assert.ThrowsAsync<DeploymentException>(() => action switch
            {
                "restore" => engine.RestoreAllAsync(null, Ct),
                "remove" => engine.RemoveModAsync(Sandbox.IdOf(Path.GetFileName(Path.GetDirectoryName(victim)) == "0001-A" ? "A" : victim == managed[0] ? "GunSounds" : victim == managed[1] ? "Intro" : "Map"), null, Ct),
                _ => engine.ApplyAsync([], null, Ct),
            });
            Assert.Contains("已全部撤回", error.Message);
            Assert.Equal("written by steam or the game just now", File.ReadAllText(victim));
            Assert.False(box.HasJournal);
            if (victim == managed[0]) Assert.Equal("stock weapons bank", File.ReadAllText(box.Original(Sandbox.WeaponsBank)));
            // Back to our own file for the next round.
            await box.Engine().ApplyAsync([bank, movie, save, pak], null, Ct);
            if (victim == box.Install.Resolve(save.Target)) File.Delete(victim);
            await box.Engine().ApplyAsync([bank, movie, save, pak], null, Ct);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_replaced_while_its_new_version_is_being_copied_is_not_lost(bool shared)
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "A");
        await box.Engine().ApplyAsync([pak], null, Ct);
        if (shared) box.ShareAsBefore();
        var target = box.Install.Resolve(pak.Target);
        var update = box.Want("A", "x.pak", FileKind.Pak, pak.Target.RelativePath, "MOD A version 2");

        var engine = box.Engine();
        box.Fs.Fail = (operation, path) =>
        {
            if (operation == "copy" && path.EndsWith(".ronmods-new", StringComparison.Ordinal)) Sandbox.Outside(target, "put there during the copy");
            return null;
        };
        await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync([update], null, Ct));

        Assert.Equal("put there during the copy", File.ReadAllText(target));
        Assert.False(box.HasJournal);
        Assert.Empty(Directory.GetFiles(box.Root, "*.ronmods-*", SearchOption.AllDirectories));
    }

    /// <summary>The library then has a new file with the old content; a shared one in the game is the last name of the old file.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task The_same_archive_imported_again_is_settled_with_one_apply(bool shared)
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "A");
        await box.Engine().ApplyAsync([pak], null, Ct);
        if (shared) box.ShareAsBefore();
        var bytes = File.ReadAllBytes(pak.SourcePath);
        for (var round = 1; round <= 2; round++)
        {
            File.Delete(pak.SourcePath);
            File.WriteAllBytes(pak.SourcePath, bytes);
            File.SetLastWriteTimeUtc(pak.SourcePath, new DateTime(2026, 5, round, 0, 0, 0, DateTimeKind.Utc));
            await box.Engine().ApplyAsync([pak], null, Ct);
            Assert.False(box.Engine().Preview([pak]).NeedsApply);
            Assert.False(box.IsShared(pak));
            Assert.Equal(bytes, File.ReadAllBytes(box.Install.Resolve(pak.Target)));
        }
        await box.Engine().ApplyAsync([], null, Ct);
        Assert.Equal(bytes, File.ReadAllBytes(pak.SourcePath));
        Assert.Empty(Directory.GetFiles(box.Root, "*.ronmods-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_parked_file_that_changed_after_the_commit_is_kept()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "A");
        await box.Engine().ApplyAsync([pak], null, Ct);
        var parked = box.Install.Resolve(pak.Target) + ".ronmods-old";

        var engine = box.Engine();
        box.Fs.Fail = (operation, path) =>
        {
            if (operation == "write" && path.EndsWith("manifest.json", StringComparison.Ordinal)) Sandbox.Outside(parked, "written through a handle that was still open");
            return null;
        };
        var result = await engine.ApplyAsync([], null, Ct);

        // Kept, but out of the way: neither the folder nor a later update is held up by it.
        var kept = Assert.Single(box.SupersededFiles);
        Assert.Contains(result.Warnings, w => w.Contains("没有删除") && w.Contains(kept));
        Assert.Equal("written through a handle that was still open", File.ReadAllText(kept));
        Assert.False(Directory.Exists(box.G(GameFolders.ManagedPaks)));
        Assert.False(box.HasJournal);
        await box.Engine().ApplyAsync([pak], null, Ct);
        await box.Engine().ApplyAsync([box.Want("A", "x.pak", FileKind.Pak, pak.Target.RelativePath, "MOD A version 2")], null, Ct);
        Assert.Equal("MOD A version 2", File.ReadAllText(box.Install.Resolve(pak.Target)));
    }

    // ---------- 1-3 (with 1-7) ----------

    [Fact]
    public async Task A_script_edit_that_keeps_size_and_time_is_still_the_players()
    {
        using var box = new ScriptBox();
        await box.Apply(box.Foo());
        var config = box.InMods("Foo/Scripts/config.lua");
        var time = File.GetLastWriteTimeUtc(config);
        EditInPlace(config, "PLAYER fig v1", time);
        Assert.Equal((time, "MOD config v1".Length), (File.GetLastWriteTimeUtc(config), (int)new FileInfo(config).Length));

        Assert.False(box.Box.Engine().Preview(box.Foo()).NeedsApply);
        await box.Apply();
        box.AssertOnce("switched off", "PLAYER fig v1");
        await box.Apply(box.Foo("v2"));
        Assert.Equal("PLAYER fig v1", File.ReadAllText(config));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_script_edit_during_the_run_that_keeps_size_and_time_stops_it(bool duringCopy)
    {
        using var box = new ScriptBox();
        await box.Apply(box.Foo());
        var main = box.InMods("Foo/Scripts/main.lua");
        var time = File.GetLastWriteTimeUtc(main);
        var engine = box.Box.Engine();
        box.Box.Fs.Fail = (operation, path) =>
        {
            var now = duringCopy ? operation == "copy" && path == main + ".ronmods-new" : operation == "write" && path.EndsWith("journal.json", StringComparison.Ordinal);
            if (now) EditInPlace(main, "PLAYER main", time);
            return null;
        };
        await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(box.Foo("v2"), null, Ct));
        Assert.Equal("PLAYER main", File.ReadAllText(main));
        Assert.False(box.Box.HasJournal);
        await box.Apply(box.Foo("v2"));
        box.AssertOnce("again", "PLAYER main");
    }

    // ---------- 1-9 ----------

    [Fact]
    public async Task A_library_pak_damaged_while_1_2_0_shared_it_is_not_installed_anywhere_until_it_is_imported_again()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "NightVision");
        var other = box.Pak(2, "MapMod");
        await box.Engine().ApplyAsync([pak, other], null, Ct);
        box.ShareAsBefore("NightVision");
        var path = box.Install.Resolve(pak.Target);
        EditInPlace(path, "XXX");
        Assert.Equal(pak.Size, new FileInfo(pak.SourcePath).Length);
        Assert.StartsWith("XXX", File.ReadAllText(pak.SourcePath));
        // Applying cannot repair it, so it is not offered; it stays visible as changed.
        Assert.False(Assert.Single(box.Engine().Preview([pak, other]).Drifted).FixedByApply);
        Assert.False(box.Engine().Preview([pak, other]).NeedsApply);
        var seen = await box.Engine().ApplyAsync([pak, other], null, Ct);
        Assert.Contains(seen.Warnings, w => w.Contains("重新导入 NightVision"));

        // Another place in the load order.
        var moved = box.Pak(3, "NightVision");
        var preview = box.Engine().Preview([moved, other]);
        Assert.Equal(moved.Target, Assert.Single(preview.Skipped).Target);
        Assert.DoesNotContain(preview.Steps, s => s.Target.Equals(moved.Target));
        var result = await box.Engine().ApplyAsync([moved, other], null, Ct);
        Assert.Contains(result.Warnings, w => w.Contains("重新导入 NightVision"));
        Assert.False(File.Exists(box.Install.Resolve(moved.Target)));
        Assert.Equal("MOD MapMod/x.pak", File.ReadAllText(box.Install.Resolve(other.Target)));
        // The damaged file left the game, but was not deleted.
        Assert.False(File.Exists(path));
        Assert.StartsWith("XXX", File.ReadAllText(Assert.Single(box.SupersededFiles)));

        // Switched off and on again, and a restart in between: still known.
        await box.Engine().ApplyAsync([other], null, Ct);
        Assert.Single(box.Engine().Preview([pak, other]).Skipped);
        await box.Engine().ApplyAsync([pak, other], null, Ct);
        Assert.False(File.Exists(path));
        Assert.Single(box.Engine().ManagedTargets);

        var again = box.Want("NightVision", "x.pak", FileKind.Pak, pak.Target.RelativePath, "MOD NightVision imported again");
        Assert.Empty(box.Engine().Preview([again, other]).Skipped);
        await box.Engine().ApplyAsync([again, other], null, Ct);
        Assert.Equal("MOD NightVision imported again", File.ReadAllText(path));
    }

    // ---------- 1-10 ----------

    [Fact]
    public async Task A_second_window_sees_what_the_first_installed_and_cannot_apply_a_stale_plan()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "A");
        var bank = box.Bank("GunSounds");
        var (first, second) = (box.Engine(), box.Engine());
        Assert.Empty(second.ManagedTargets);
        var stale = second.RecordsVersion;
        Assert.Equal(stale, first.RecordsVersion);

        await first.ApplyAsync([pak, bank], stale, null, Ct);

        Assert.Equal(2, second.ManagedTargets.Count);
        Assert.Equal(Sandbox.IdOf("A"), second.ManagedOwners[pak.Target]);
        Assert.NotEqual(stale, second.RecordsVersion);
        var applied = box.Snapshot();
        // Made while the game looked empty: it would take the bank out again.
        var error = await Assert.ThrowsAsync<RecordsChangedException>(() => second.ApplyAsync([pak], stale, null, Ct));
        Assert.Contains("没有做任何改动", error.Message);
        Assert.Equal(applied, box.Snapshot());

        await second.ApplyAsync([pak], second.RecordsVersion, null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.Single(first.ManagedTargets);
        // Records that only change (nothing copied) count too.
        var version = first.RecordsVersion;
        File.Delete(box.ManifestFile);
        Assert.NotEqual(version, first.RecordsVersion);
    }

    // ---------- 3-2 ----------

    /// <summary>The same mods installed by hand and imported into the library, in every place a mod can be.</summary>
    private static string[] HandInstalled(ScriptBox scripts)
    {
        var box = scripts.Box;
        (string Library, string Game)[] pairs =
        [
            (box.ModFile("Hand", "hand.pak"), $"{GameFolders.Paks}/hand.pak"),
            (box.ModFile("Hand", "loose.pak"), $"{GameFolders.ManagedPaks}/loose.pak"),
            (box.ModFile("Hand", "named.pak"), $"{GameFolders.ManagedPaks}/Hand/named.pak"),
            (box.ModFile("Hand", "numbered.pak"), $"{GameFolders.ManagedPaks}/0007-Hand/numbered.pak"),
            (box.ModFile("Hand", "Logic.pak"), $"{GameFolders.LogicMods}/Logic.pak"),
            (box.ModFile("Hand", "TOC/t.ogg"), $"{GameFolders.VoiceMod}/TOC/t.ogg"),
            (box.ModFile("Hand", "ue4ss/Mods/Cheats/Scripts/main.lua"), $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/Cheats/Scripts/main.lua"),
            (box.ModFile("Hand", "Weapons2.bank"), $"{GameFolders.Fmod}/Weapons2.bank"),
        ];
        foreach (var (library, game) in pairs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(box.G(game))!);
            File.Copy(library, box.G(game));
        }
        return pairs.Select(p => box.G(p.Game)).ToArray();
    }

    [Theory]
    [InlineData("never applied")]
    [InlineData("with records")]
    [InlineData("damaged records")]
    public async Task Removing_all_mods_leaves_files_the_player_installed_by_hand(string records)
    {
        using var scripts = new ScriptBox();
        var box = scripts.Box;
        DesiredFile[] ours = [box.Pak(1, "MapMod"), box.Bank("GunSounds"), box.Voice("V", "SWATJudge", "j.ogg")];
        if (records != "never applied") await box.Engine().ApplyAsync(ours, null, Ct);
        var byHand = HandInstalled(scripts);
        if (records == "damaged records") File.WriteAllText(box.ManifestFile, "not json");

        var preview = box.Engine().Preview([]);
        var result = await box.Engine().RestoreAllAsync(null, Ct);

        // In our numbered folder scheme, named after a library folder with that very file: ours when the records are lost.
        var taken = records == "damaged records" ? byHand[3] : null;
        foreach (var file in byHand) Assert.True(File.Exists(file) == (file != taken), $"{records}: {file}");
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.False(File.Exists(box.Install.Resolve(ours[0].Target)));
        // The preview said exactly what was done.
        Assert.Equal((preview.Steps.Count(s => s.Action == DeployAction.Remove), preview.Steps.Count(s => s.Action == DeployAction.RestoreOriginal)), (result.Removed, result.Restored));
        Assert.Equal(records switch { "never applied" => 0, "with records" => 2, _ => 2 }, result.Removed);
        if (records == "damaged records")
        {
            // The voice file we did install cannot be told from the player's any more: it stays, and that is said.
            Assert.True(File.Exists(box.Install.Resolve(ours[2].Target)));
            Assert.Contains(result.Warnings, w => w.Contains("都保留了"));
        }
        else
        {
            Assert.Contains(result.Warnings, w => w.Contains("没有移除") && w.Contains("numbered.pak"));
        }
        Assert.False(box.Engine().Preview([]).HasChanges);
    }

    [Fact]
    public async Task Applying_takes_over_only_hand_installed_files_at_wanted_targets_and_deletes_none()
    {
        using var scripts = new ScriptBox();
        var box = scripts.Box;
        var byHand = HandInstalled(scripts);
        var logic = box.Want("Hand", "Logic.pak", FileKind.LogicModPak, $"{GameFolders.LogicMods}/Logic.pak");
        var before = box.Snapshot();

        var preview = box.Engine().Preview([logic]);
        Assert.Equal((false, 1), (preview.HasChanges, preview.Unrecorded));
        await box.Engine().ApplyAsync([logic], null, Ct);

        Assert.Equal(before, box.Snapshot());
        Assert.Equal([logic.Target], box.Engine().ManagedTargets);
        _ = byHand;
    }

    // ---------- 3-7 ----------

    [Theory]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk99-Windows_P.pak", true)]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk0-WindowsNoEditor_P.pak", true)]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk99-Mods_X_P.pak", true)]
    [InlineData("ReadyOrNot/Content/Paks/~mods/pakchunk0-Windows.pak", true)]
    [InlineData("ReadyOrNot/Content/Paks/LogicMods/global.pak", true)]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk0-Windows.pak", false)]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk12optional-Windows.utoc", false)]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk3_s2-Windows.ucas", false)]
    [InlineData("ReadyOrNot/Content/Paks/global.ucas", false)]
    public async Task Setting_aside_uses_the_one_rule_for_stock_pak_names_and_only_directly_in_paks(string relative, bool allowed)
    {
        using var box = new Sandbox();
        Sandbox.Outside(box.G(relative), "content");
        Assert.Equal(!allowed, StockNames.IsStockPak(Path.GetFileName(relative)) && Path.GetDirectoryName(relative)!.EndsWith("Paks", StringComparison.Ordinal));

        if (allowed)
        {
            var entry = await box.Engine().SetAsideAsync([T(relative)], null, Ct);
            Assert.Equal([relative], entry.Files);
            Assert.False(File.Exists(box.G(relative)));
        }
        else
        {
            var error = await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().SetAsideAsync([T(relative)], null, Ct));
            Assert.Contains("游戏自带", error.Message);
            Assert.True(File.Exists(box.G(relative)));
        }
    }

    // ---------- interrupted run, lock ----------

    [Fact]
    public async Task An_interrupted_run_is_seen_without_touching_anything()
    {
        using var box = new Sandbox();
        Assert.False(box.Engine().HasInterruptedRun);
        var engine = box.Engine();
        box.Fs.Fail = (operation, _) => operation == "copy" && (box.Fs.Dead = true) ? new CrashException() : null;
        await Assert.ThrowsAnyAsync<Exception>(() => engine.ApplyAsync([box.Bank("GunSounds")], null, Ct));
        var interrupted = box.Snapshot();

        var look = box.Engine();
        Assert.True(look.HasInterruptedRun);
        Assert.Equal(0, box.Fs.Calls);
        Assert.Equal(interrupted, box.Snapshot());

        await box.Engine().RecoverAsync(Ct);
        Assert.False(box.Engine().HasInterruptedRun);
    }

    [Fact]
    public async Task A_lock_that_is_released_a_moment_later_is_waited_for()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Pak(1, "MapMod")], null, Ct);
        var lockFile = Directory.GetFiles(box.State, "lock", SearchOption.AllDirectories).Single();
        box.LockWaitMs = 5000;

        // The handle of a killed process, as Windows frees it a little late.
        var held = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var release = Task.Delay(300, Ct).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
        await box.Engine().RestoreAllAsync(null, Ct);
        await release;
        Assert.Empty(box.Engine().ManagedTargets);

        // Still held: cancelling ends the wait at once.
        using var stillHeld = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(200);
        var started = DateTime.UtcNow;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => box.Engine().RecoverAsync(cancel.Token));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
    }

    // ---------- after an interrupted run: what somebody else wrote meanwhile ----------

    /// <summary>
    /// The step had no start marker, which may also mean that a power failure took it. A file of the same size and nearly the same time
    /// is not proof that the step ran: only the content is.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task A_file_put_in_after_a_crash_where_nothing_was_installed_yet_is_not_deleted(int secondsApart)
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "P");
        var target = box.Install.Resolve(pak.Target);
        var stopped = false;
        for (var at = 0; !stopped; at++)
        {
            Assert.True(at < 40, "never stopped between the journal and the copy");
            var engine = box.Engine();
            box.Fs.CrashAt = at;
            try { await engine.ApplyAsync([pak], null, Ct); }
            catch (Exception) when (box.Fs.Dead) { }
            stopped = box.HasJournal && !File.Exists(target);
            if (stopped) continue;
            await box.Engine().RecoverAsync(Ct);
            await box.Engine().RestoreAllAsync(null, Ct);
        }
        var players = new string('B', (int)pak.Size);
        Sandbox.Outside(target, players);
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(pak.SourcePath).AddSeconds(secondsApart));
        await box.Engine().RecoverAsync(Ct);
        Assert.NotEmpty(box.Everywhere(players));
    }

    /// <summary>Our old file waits under its temporary name while the new one takes its place. Then the program stops, and others write to both.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task A_parked_file_that_was_written_to_after_a_crash_is_kept_when_it_cannot_go_back(bool swap, bool stopsAgain)
    {
        const string written = "written by another program", other = "OTHER";
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Pak(1, "P")], null, Ct);
        DesiredFile[] next = swap ? [box.Want("P", "x.pak", FileKind.Pak, box.Pak(1, "P").Target.RelativePath, "a newer and longer version")] : [];
        var target = box.Install.Resolve(box.Pak(1, "P").Target);
        var parked = target + ".ronmods-old";
        for (var at = 0; ; at++)
        {
            Assert.True(at < 60, "never parked");
            var engine = box.Engine();
            box.Fs.CrashAt = at;
            try { await engine.ApplyAsync(next, null, Ct); }
            catch (Exception) when (box.Fs.Dead) { }
            if (File.Exists(parked) && box.HasJournal) break;
            await box.Engine().RecoverAsync(Ct);
        }
        // Deleted first: they may be two names of one file, and the test means only this one.
        File.Delete(parked);
        File.WriteAllText(parked, written);
        File.Delete(target);
        File.WriteAllText(target, other);
        // The recovery itself is stopped at every one of its steps, too.
        for (var at = 0; stopsAgain; at++)
        {
            var engine = box.Engine();
            box.Fs.CrashAt = at;
            try { await engine.RecoverAsync(Ct); }
            catch (Exception) when (box.Fs.Dead) { }
            Assert.Equal((1, other), (box.Everywhere(written).Length, File.ReadAllText(target)));
            stopsAgain = box.Fs.Dead;
        }
        var result = await box.Engine().RecoverAsync(Ct);
        var kept = Assert.Single(box.Everywhere(written));
        if (result is not null) Assert.Contains(result.Warnings, w => w.Contains(kept, StringComparison.Ordinal));
        Assert.Equal(other, File.ReadAllText(target));
        // It has left the game folder, where nobody would find it and where the next run needs the name.
        Assert.StartsWith(box.Superseded, kept);
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.NotEmpty(box.Everywhere(written));
    }

    /// <summary>
    /// The run was committed and the mod's file already deleted, then the program stopped, and the records were lost. Taken for "never
    /// committed", undoing it would move the original out of the game again.
    /// </summary>
    [Fact]
    public async Task A_finished_restore_is_not_undone_when_the_records_are_gone()
    {
        using var box = new Sandbox();
        var bank = box.G(Sandbox.WeaponsBank);
        var stock = File.ReadAllText(bank);
        await StopAfterRestore(box, bank, stock);
        File.Delete(box.ManifestFile);
        var result = await box.Engine().RecoverAsync(Ct);
        Assert.Equal(stock, File.Exists(bank) ? File.ReadAllText(bank) : "missing, it is in " + string.Join(", ", box.Everywhere(stock)));
        Assert.Contains(result!.Warnings, w => w.Contains("无法判断", StringComparison.Ordinal));
        Assert.False(box.HasJournal);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(box.JournalFile)!, "journal.damaged-*"));
        // And the program goes on working.
        await box.Engine().ApplyAsync([box.Bank("Guns")], null, Ct);
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal(stock, File.ReadAllText(bank));
    }

    /// <summary>1.2.0 did not note whether there were records before the run. Without that note everything goes as it did there.</summary>
    [Fact]
    public async Task The_same_with_a_journal_of_1_2_0_is_undone_as_before_and_can_still_be_restored()
    {
        using var box = new Sandbox();
        var bank = box.G(Sandbox.WeaponsBank);
        var stock = File.ReadAllText(bank);
        await StopAfterRestore(box, bank, stock);
        var journal = JsonNode.Parse(File.ReadAllText(box.JournalFile))!.AsObject();
        Assert.True(journal.Remove("HadRecords"));
        File.WriteAllText(box.JournalFile, journal.ToJsonString());
        File.Delete(box.ManifestFile);
        await box.Engine().RecoverAsync(Ct);
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal(stock, File.ReadAllText(bank));
    }

    private static async Task StopAfterRestore(Sandbox box, string bank, string stock)
    {
        for (var at = 0; ; at++)
        {
            Assert.True(at < 80, "the clean-up was never interrupted");
            await box.Engine().ApplyAsync([box.Bank("Guns")], null, Ct);
            var engine = box.Engine();
            box.Fs.CrashAt = at;
            try { await engine.RestoreAllAsync(null, Ct); }
            catch (Exception) when (box.Fs.Dead) { }
            if (box.HasJournal && File.Exists(bank) && File.ReadAllText(bank) == stock && Directory.GetFiles(box.Game, "*.ronmods-old", SearchOption.AllDirectories).Length == 0
                && File.ReadAllText(box.ManifestFile).Contains("\"Entries\": []", StringComparison.Ordinal)) return;
            await box.Engine().RecoverAsync(Ct);
            await box.Engine().RestoreAllAsync(null, Ct);
        }
    }

    /// <summary>To another disk a file is copied, checked, and only then deleted. What is written to it meanwhile is not in the copy.</summary>
    [Fact]
    public async Task A_file_that_is_written_to_while_it_moves_to_another_disk_is_not_deleted()
    {
        using var box = new Sandbox();
        box.SplitVolumes();
        var bank = box.G(Sandbox.WeaponsBank);
        // The same size: only the time tells.
        var changed = new string('B', File.ReadAllText(bank).Length);
        var engine = box.Engine();
        box.Fs.OnStat = path =>
        {
            if (path.EndsWith("Weapons.bank.ronmods-tmp", StringComparison.Ordinal) && path.StartsWith(box.Library, StringComparison.Ordinal) && File.Exists(path) && File.ReadAllText(bank) != changed) File.WriteAllText(bank, changed);
        };
        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync([box.Bank("Guns")], null, Ct));
        Assert.Contains("被改动了", error.Message);
        Assert.Equal(changed, File.ReadAllText(bank));
        Assert.False(box.HasJournal);
        Assert.Empty(Directory.GetFiles(box.Library, "*.ronmods-tmp", SearchOption.AllDirectories));
    }
}
