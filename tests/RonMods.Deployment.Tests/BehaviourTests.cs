using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

public class BehaviourTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Apply_then_restore_leaves_every_folder_and_byte_as_found()
    {
        using var box = new Sandbox();
        var pristine = box.Snapshot();
        var engine = box.Engine();
        DesiredFile[] wanted =
        [
            box.Pak(1, "MapMod"), box.Bank("GunSounds"), box.Voice("JudgeVoice", "SWATJudge", "a.ogg"),
            box.Voice("JudgeVoice", "SWATJudge", "b.ogg"), box.Want("Intro", "intro.mp4", FileKind.Movie, Sandbox.Intro), box.WorldGen("MapMod"),
        ];
        var withLibrary = box.Snapshot();

        var preview = engine.Preview(wanted);
        Assert.Equal(withLibrary, box.Snapshot());
        Assert.Equal(4, preview.Steps.Count(s => s.Action == DeployAction.Add));
        Assert.Equal(2, preview.Steps.Count(s => s is { Action: DeployAction.Replace, BacksUpOriginal: true }));
        Assert.All(preview.Steps, s => Assert.Equal(Sandbox.IdOf(s.ModName!), s.ModId));

        var result = await engine.ApplyAsync(wanted, null, Ct);

        Assert.Equal((4, 2, 0, 0), (result.Added, result.Replaced, result.Removed, result.Restored));
        Assert.Empty(result.Warnings);
        foreach (var file in wanted) Assert.Equal(File.ReadAllText(file.SourcePath), File.ReadAllText(box.Install.Resolve(file.Target)));
        Assert.Equal("stock weapons bank", File.ReadAllText(box.Original(Sandbox.WeaponsBank)));
        Assert.Equal(wanted.Select(w => w.Target).ToHashSet(), engine.ManagedTargets);
        Assert.Equal(wanted.ToDictionary(w => w.Target, w => w.ModId), engine.ManagedOwners);
        Assert.False(engine.Preview(wanted).HasChanges);
        Assert.Empty(engine.CheckDrift());

        var restorePreview = box.Engine().Preview([]);
        Assert.Contains(restorePreview.Steps, s => s.Action == DeployAction.RestoreOriginal && s.ModId == Sandbox.IdOf("GunSounds"));
        var restored = await box.Engine().RestoreAllAsync(null, Ct);

        Assert.Equal((0, 0, 4, 2), (restored.Added, restored.Replaced, restored.Removed, restored.Restored));
        Assert.Equal(withLibrary, box.Snapshot());
        Assert.Empty(box.Engine().ManagedTargets);
        Directory.Delete(Path.Combine(box.Library, "mods"), true);
        Directory.CreateDirectory(Path.Combine(box.Library, "mods"));
        Assert.Equal(pristine, box.Snapshot());
    }

    [Fact]
    public async Task Paks_are_hard_links_and_files_steam_may_patch_are_copies()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        var bank = box.Bank("GunSounds");
        var real = new RealFileSystem();
        await box.Engine().ApplyAsync([pak, bank], null, Ct);

        Assert.True(real.SameFile(pak.SourcePath, box.Install.Resolve(pak.Target)));
        Assert.False(real.SameFile(bank.SourcePath, box.Install.Resolve(bank.Target)));

        // Steam patching the bank in place must not reach the library copy.
        File.AppendAllText(box.Install.Resolve(bank.Target), " patched");
        Assert.Equal("MOD GunSounds/Weapons.bank", File.ReadAllText(bank.SourcePath));

        await box.Engine().ApplyAsync([bank], null, Ct);
        Assert.False(File.Exists(box.Install.Resolve(pak.Target)));
        Assert.Equal("MOD MapMod/x.pak", File.ReadAllText(pak.SourcePath));
    }

    [Fact]
    public async Task Linking_that_fails_falls_back_to_a_copy()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        var engine = box.Engine();
        box.Fs.Fail = (operation, _) => operation == "link" ? new IOException("no hard links on exFAT") : null;

        await engine.ApplyAsync([pak], null, Ct);

        Assert.Equal("MOD MapMod/x.pak", File.ReadAllText(box.Install.Resolve(pak.Target)));
        Assert.False(new RealFileSystem().SameFile(pak.SourcePath, box.Install.Resolve(pak.Target)));
        Assert.Empty(Directory.GetFiles(box.Game, "*.ronmods-*", SearchOption.AllDirectories));
        Assert.False(box.Engine().Preview([pak]).HasChanges);
    }

    [Theory]
    [InlineData("pak")]
    [InlineData("voice")]
    public async Task A_file_the_player_put_over_ours_is_set_aside_and_ours_is_installed_again(string kind)
    {
        using var box = new Sandbox();
        var file = kind == "pak" ? box.Pak(1, "MapMod") : box.Voice("JudgeVoice", "SWATJudge", "a.ogg");
        var pristine = box.Snapshot();
        await box.Engine().ApplyAsync([file], null, Ct);
        var path = box.Install.Resolve(file.Target);
        Sandbox.Outside(path, "a newer version the player copied over it");

        var preview = box.Engine().Preview([file]);
        Assert.Equal(DriftKind.Changed, Assert.Single(preview.Drifted).Kind);
        Assert.Equal((DeployAction.Update, false), (Assert.Single(preview.Steps).Action, preview.Steps[0].BacksUpOriginal));
        var result = await box.Engine().ApplyAsync([file], null, Ct);

        Assert.Equal(File.ReadAllText(file.SourcePath), File.ReadAllText(path));
        var parked = Assert.Single(box.SupersededFiles);
        Assert.Equal("a newer version the player copied over it", File.ReadAllText(parked));
        Assert.Contains(result.Warnings, w => w.Contains(parked) && w.Contains("压缩包拖进管理器"));
        Assert.Empty(box.Engine().CheckDrift());

        // There never was an original in this place, so restore leaves it empty and the player's file where it was parked.
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
        Assert.Equal("a newer version the player copied over it", File.ReadAllText(parked));
        File.Delete(parked);
        Directory.Delete(Path.Combine(box.Library, "originals"), recursive: true);
        Assert.Equal(pristine, box.Snapshot());
    }

    [Theory]
    [InlineData("restore")]
    [InlineData("apply")]
    [InlineData("remove")]
    public async Task A_file_the_player_put_over_ours_does_not_stay_in_the_game_when_the_mod_is_switched_off(string how)
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        await box.Engine().ApplyAsync([pak], null, Ct);
        var path = box.Install.Resolve(pak.Target);
        Sandbox.Outside(path, "edited by the player");

        var result = how switch
        {
            "restore" => await box.Engine().RestoreAllAsync(null, Ct),
            "apply" => await box.Engine().ApplyAsync([], null, Ct),
            _ => await box.Engine().RemoveModAsync(Sandbox.IdOf("MapMod"), null, Ct),
        };

        Assert.False(Directory.Exists(box.G(GameFolders.ManagedPaks)));
        var parked = Assert.Single(box.SupersededFiles);
        Assert.Equal("edited by the player", File.ReadAllText(parked));
        Assert.Contains(result.Warnings, w => w.Contains(parked));
        Assert.Equal(1, result.Removed);
        Assert.Empty(box.Engine().ManagedTargets);
        Assert.Equal("MOD MapMod/x.pak", File.ReadAllText(pak.SourcePath));
    }

    [Fact]
    public async Task After_a_game_update_the_new_file_stays_and_the_old_backup_is_not_put_back()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);
        Sandbox.Outside(box.G(Sandbox.WeaponsBank), "weapons bank of game version 2");

        Assert.Contains(box.Engine().CheckDrift(), d => d.Kind == DriftKind.Changed);
        var result = await box.Engine().RestoreAllAsync(null, Ct);

        Assert.Equal("weapons bank of game version 2", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.False(File.Exists(box.Original(Sandbox.WeaponsBank)));
        var parked = Assert.Single(Directory.GetFiles(box.Superseded, "*", SearchOption.AllDirectories));
        Assert.Equal("stock weapons bank", File.ReadAllText(parked));
        // It may have been Steam or the player; the message names both and says how to get the real original.
        Assert.Contains(result.Warnings, w => w.Contains(parked) && w.Contains("游戏更新") && w.Contains("手动复制") && w.Contains("当作原文件") && w.Contains("还原成原版"));
        Assert.Equal(0, result.Restored);
    }

    [Fact]
    public async Task Applying_again_after_a_game_update_backs_up_the_new_original()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);
        Sandbox.Outside(box.G(Sandbox.WeaponsBank), "weapons bank of game version 2");

        var step = Assert.Single(box.Engine().Preview([bank]).Steps);
        Assert.True(step is { Action: DeployAction.Replace, BacksUpOriginal: true });
        var result = await box.Engine().ApplyAsync([bank], null, Ct);

        Assert.Equal("MOD GunSounds/Weapons.bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.Equal("weapons bank of game version 2", File.ReadAllText(box.Original(Sandbox.WeaponsBank)));
        Assert.Contains(result.Warnings, w => w.Contains("_superseded"));

        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("weapons bank of game version 2", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
    }

    [Fact]
    public async Task A_backup_is_put_back_while_the_installed_file_is_still_ours()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);

        var step = Assert.Single(box.Engine().Preview([]).Steps);
        Assert.Equal(DeployAction.RestoreOriginal, step.Action);
        await box.Engine().ApplyAsync([], null, Ct);

        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.False(Directory.Exists(Path.Combine(box.Library, "originals")));
    }

    [Fact]
    public async Task After_steam_verify_the_restored_stock_file_stays_and_the_duplicate_backup_goes()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);
        Sandbox.Outside(box.G(Sandbox.WeaponsBank), "stock weapons bank");

        await box.Engine().RestoreAllAsync(null, Ct);

        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.False(Directory.Exists(Path.Combine(box.Library, "originals")));
    }

    [Fact]
    public async Task After_steam_verify_applying_again_reuses_the_identical_backup()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);
        Sandbox.Outside(box.G(Sandbox.WeaponsBank), "stock weapons bank");

        await box.Engine().ApplyAsync([bank], null, Ct);

        Assert.Equal("MOD GunSounds/Weapons.bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.Equal("stock weapons bank", File.ReadAllText(box.Original(Sandbox.WeaponsBank)));
        Assert.False(Directory.Exists(box.Superseded));
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
    }

    [Fact]
    public async Task A_deleted_file_of_ours_is_reported_and_installed_again()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);
        File.Delete(box.G(Sandbox.WeaponsBank));

        Assert.Equal(DriftKind.Missing, Assert.Single(box.Engine().CheckDrift()).Kind);
        Assert.Equal(DeployAction.Add, Assert.Single(box.Engine().Preview([bank]).Steps).Action);
        await box.Engine().ApplyAsync([bank], null, Ct);
        Assert.Equal("MOD GunSounds/Weapons.bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));

        File.Delete(box.G(Sandbox.WeaponsBank));
        var result = await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.Equal(1, result.Restored);
    }

    [Fact]
    public async Task Restore_works_when_the_mod_library_is_gone()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        var voice = box.Voice("JudgeVoice", "SWATJudge", "a.ogg");
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([pak, voice, bank], null, Ct);
        Directory.Delete(box.Library, recursive: true);

        Assert.Contains(box.Engine().CheckDrift(), d => d.Kind == DriftKind.BackupMissing && d.Target.Equals(bank.Target));
        var result = await box.Engine().RestoreAllAsync(null, Ct);

        // The stock bank cannot come back, so the mod's bank stays: a game with a modded file works, one without it may not.
        Assert.Equal("MOD GunSounds/Weapons.bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.False(Directory.Exists(box.G(GameFolders.ManagedPaks)));
        Assert.False(Directory.Exists(box.G(GameFolders.VoiceMod)));
        Assert.Contains(result.Warnings, w => w.Contains("Weapons.bank") && w.Contains("Steam") && w.Contains("留在了原处"));
        Assert.Equal((2, 0), (result.Removed, result.Restored));
        Assert.Empty(box.Engine().ManagedTargets);
        Assert.False(box.Engine().Preview([]).HasChanges);
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("remove")]
    public async Task Without_its_backup_a_replaced_file_is_left_in_place_by_apply_and_remove_too(string how)
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        var voice = box.Voice("GunSounds", "TOC", "t.ogg");
        await box.Engine().ApplyAsync([bank, voice], null, Ct);
        File.Delete(box.Original(Sandbox.WeaponsBank));

        Assert.DoesNotContain(box.Engine().Preview([]).Steps, s => s.Target.Equals(bank.Target));
        var result = how == "apply"
            ? await box.Engine().ApplyAsync([], null, Ct)
            : await box.Engine().RemoveModAsync(Sandbox.IdOf("GunSounds"), null, Ct);

        Assert.Equal("MOD GunSounds/Weapons.bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.False(Directory.Exists(box.G(GameFolders.VoiceMod)));
        Assert.Contains(result.Warnings, w => w.Contains("Steam"));
        Assert.Equal((1, 0), (result.Removed, result.Restored));
        Assert.Empty(box.Engine().ManagedTargets);
    }

    [Fact]
    public async Task A_lost_backup_is_remembered_when_another_mod_takes_over_the_file()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Bank("GunSounds")], null, Ct);
        File.Delete(box.Original(Sandbox.WeaponsBank));

        await box.Engine().ApplyAsync([box.Bank("OtherSounds")], null, Ct);
        Assert.Equal("MOD OtherSounds/Weapons.bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.Contains(box.Engine().CheckDrift(), d => d.Kind == DriftKind.BackupMissing);

        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("MOD OtherSounds/Weapons.bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
    }

    [Fact]
    public async Task A_linked_pak_overwritten_in_place_is_reported_and_its_damaged_library_copy_is_never_installed()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "NightVision");
        var other = box.Pak(2, "MapMod");
        await box.Engine().ApplyAsync([pak, other], null, Ct);
        var path = box.Install.Resolve(pak.Target);
        // Written through the hard link: the library copy now has the same bytes.
        File.WriteAllText(path, "the player's newer download");
        Assert.Equal("the player's newer download", File.ReadAllText(pak.SourcePath));

        var preview = box.Engine().Preview([pak, other]);
        Assert.Equal((DriftKind.Changed, pak.Target), (Assert.Single(preview.Drifted).Kind, preview.Drifted[0].Target));
        var engine = box.Engine();
        var result = await engine.ApplyAsync([pak, other], null, Ct);

        Assert.Contains(result.Warnings, w => w.Contains("重新导入 NightVision"));
        Assert.Equal("the player's newer download", File.ReadAllText(path));
        Assert.DoesNotContain(box.Fs.Log, l => l.StartsWith("link", StringComparison.Ordinal) || l.StartsWith("copy", StringComparison.Ordinal) || l.StartsWith("rename", StringComparison.Ordinal));
        Assert.Contains(box.Engine().CheckDrift(), d => d.Kind == DriftKind.Changed);

        // Moving it in the load order must not pass it off as the mod either.
        var moved = box.Pak(3, "NightVision") with { Size = pak.Size };
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().ApplyAsync([moved, other], null, Ct));
        Assert.False(File.Exists(box.Install.Resolve(moved.Target)));

        // Imported again (a new file in the library): the player's file is kept as a backup, the mod is installed.
        var again = box.Want("NightVision", "x.pak", FileKind.Pak, pak.Target.RelativePath, "MOD NightVision imported again");
        await box.Engine().ApplyAsync([again, other], null, Ct);
        Assert.Equal("MOD NightVision imported again", File.ReadAllText(path));
        Assert.Equal("the player's newer download", File.ReadAllText(Assert.Single(box.SupersededFiles)));
        Assert.Empty(box.Engine().CheckDrift());
    }

    [Fact]
    public async Task A_linked_file_that_only_got_a_new_time_is_still_ours()
    {
        using var box = new Sandbox();
        var voice = box.Voice("V", "TOC", "t.ogg");
        await box.Engine().ApplyAsync([voice], null, Ct);
        File.SetLastWriteTimeUtc(box.Install.Resolve(voice.Target), DateTime.UtcNow);

        Assert.Empty(box.Engine().CheckDrift());
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.False(Directory.Exists(box.G(GameFolders.VoiceMod)));
    }

    [Fact]
    public async Task Restore_with_damaged_library_files_still_removes_our_copies()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);
        File.WriteAllText(bank.SourcePath, "corrupted");

        await box.Engine().RestoreAllAsync(null, Ct);

        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
    }

    [Fact]
    public async Task Save_folder_files_are_never_replaced_and_player_saves_never_installed()
    {
        using var box = new Sandbox();
        var save = box.WorldGen("MapMod");
        var existing = box.Install.Resolve(save.Target);
        Sandbox.Outside(existing, "the player's own cache");
        var before = box.Snapshot();

        Assert.False(box.Engine().Preview([save]).HasChanges);
        var result = await box.Engine().ApplyAsync([save], null, Ct);

        Assert.Equal(before, box.Snapshot());
        Assert.Contains(result.Warnings, w => w.Contains(existing) && w.Contains("没有安装"));
        Assert.Empty(box.Engine().ManagedTargets);

        var progress = box.Want("Cheat", "MetaGameProfile.sav", FileKind.PlayerSave, Sandbox.PlayerSave + ".new");
        progress = progress with { Target = InstallTarget.Create(TargetRoot.LocalAppData, Sandbox.PlayerSave) };
        var error = await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().ApplyAsync([progress], null, Ct));
        Assert.Contains("存档", error.Message);
        var disguised = progress with { Kind = FileKind.WorldGenSave };
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().ApplyAsync([disguised], null, Ct));
        var config = box.Want("Cfg", "Engine.ini", FileKind.Config, "ReadyOrNot/Engine.ini");
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().ApplyAsync([config], null, Ct));
        var misplaced = box.Bank("GunSounds") with { Target = InstallTarget.Create(TargetRoot.LocalAppData, "Saved/SaveGames/x.bank") };
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().ApplyAsync([misplaced], null, Ct));
        Assert.Equal("the player's progress", File.ReadAllText(box.A(Sandbox.PlayerSave)));
    }

    [Fact]
    public async Task A_world_gen_save_we_installed_is_removed_again_and_nothing_else_in_the_save_folder_moves()
    {
        using var box = new Sandbox();
        var save = box.WorldGen("MapMod");
        var before = box.Snapshot();
        await box.Engine().ApplyAsync([save], null, Ct);
        Assert.Equal("MOD MapMod/Map_WorldGen_155543.sav", File.ReadAllText(box.Install.Resolve(save.Target)));

        // The game rewrote the cache: it is the player's now.
        Sandbox.Outside(box.Install.Resolve(save.Target), "regenerated by the game");
        var first = await box.Engine().ApplyAsync([save], null, Ct);
        Assert.Equal("regenerated by the game", File.ReadAllText(box.Install.Resolve(save.Target)));
        // Said once, and not as "was not installed": we did install it, the game took it over.
        Assert.Contains("游戏已经更新了 MapMod 的地图缓存", Assert.Single(first.Warnings));
        Assert.Empty((await box.Engine().ApplyAsync([save], null, Ct)).Warnings);
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("regenerated by the game", File.ReadAllText(box.Install.Resolve(save.Target)));
        File.Delete(box.Install.Resolve(save.Target));

        await box.Engine().ApplyAsync([save], null, Ct);
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal(before, box.Snapshot());
    }

    [Fact]
    public async Task A_target_behind_a_link_is_refused_before_anything_changes()
    {
        using var box = new Sandbox();
        var elsewhere = Path.Combine(box.Root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateSymbolicLink(box.G(GameFolders.VoiceMod), elsewhere);
        var voice = box.Voice("JudgeVoice", "SWATJudge", "a.ogg");
        var pak = box.Pak(1, "MapMod");

        var error = await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().ApplyAsync([pak, voice], null, Ct));

        Assert.Contains("链接", error.Message);
        Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        Assert.False(File.Exists(box.Install.Resolve(pak.Target)));
        Assert.Throws<DeploymentException>(() => box.Engine().Preview([voice]));
    }

    [Fact]
    public async Task A_folder_that_became_a_link_after_install_is_left_alone_on_restore()
    {
        using var box = new Sandbox();
        var voice = box.Voice("JudgeVoice", "SWATJudge", "a.ogg");
        await box.Engine().ApplyAsync([voice], null, Ct);
        var elsewhere = Path.Combine(box.Root, "elsewhere");
        Directory.Move(box.G(GameFolders.VoiceMod), elsewhere);
        Directory.CreateSymbolicLink(box.G(GameFolders.VoiceMod), elsewhere);

        var result = await box.Engine().RestoreAllAsync(null, Ct);

        Assert.True(File.Exists(Path.Combine(elsewhere, "SWATJudge", "a.ogg")));
        Assert.Contains(result.Warnings, w => w.Contains("链接"));
    }

    [Fact]
    public async Task A_path_over_the_windows_limit_is_refused_before_anything_changes()
    {
        using var box = new Sandbox();
        var shortOne = box.Pak(1, "A");
        var longOne = box.Pak(2, "ModWithAVeryLongFolderNameThatPushesThePathOverTheLimit");
        box.MaxPath = box.Install.Resolve(longOne.Target).Length + ".ronmods-tmp".Length;
        var before = box.Snapshot();

        var error = await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().ApplyAsync([shortOne, longOne], null, Ct));

        Assert.Contains("上限", error.Message);
        Assert.Contains("没有做任何改动", error.Message);
        Assert.Equal(before, box.Snapshot());
        box.MaxPath++;
        await box.Engine().ApplyAsync([shortOne, longOne], null, Ct);
    }

    [Fact]
    public async Task A_missing_or_resized_library_file_stops_the_run_before_it_starts()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        var bank = box.Bank("GunSounds");
        var before = box.Snapshot();

        var error = await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().ApplyAsync([pak, bank with { Size = bank.Size + 1 }], null, Ct));
        Assert.Contains("大小", error.Message);
        Assert.Equal(before, box.Snapshot());

        File.Delete(pak.SourcePath);
        before = box.Snapshot();
        error = await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().ApplyAsync([pak, bank], null, Ct));
        Assert.Contains("找不到", error.Message);
        Assert.Equal(before, box.Snapshot());
    }

    [Fact]
    public async Task Too_little_free_space_stops_the_run_before_it_starts()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        var pak = box.Pak(1, "MapMod");
        var before = box.Snapshot();
        var engine = box.Engine();
        box.Fs.Free = bank.Size - 1;

        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync([bank], null, Ct));

        Assert.Contains("磁盘空间不够", error.Message);
        Assert.Equal(before, box.Snapshot());
        // Hard links need no space.
        await engine.ApplyAsync([pak], null, Ct);
    }

    [Theory]
    [InlineData("sharing", "占用")]
    [InlineData("denied", "没有权限")]
    [InlineData("full", "磁盘空间不够")]
    [InlineData("vanished", "杀毒软件")]
    [InlineData("toolong", "路径太长")]
    public async Task A_failure_half_way_rolls_everything_back_and_says_why(string kind, string expected)
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Pak(1, "A"), box.Bank("GunSounds")], null, Ct);
        DesiredFile[] next = [box.Voice("V", "TOC", "t.ogg"), box.Pak(1, "B"), box.Pak(2, "A"), box.Bank("OtherSounds", "UI.bank")];
        var before = box.Snapshot();
        var engine = box.Engine();
        var voicePath = box.Install.Resolve(next[0].Target);
        box.Fs.Fail = (operation, path) =>
        {
            if (kind == "vanished")
            {
                if (operation is "append" or "link" or "copy" && File.Exists(voicePath)) File.Delete(voicePath);
                return null;
            }
            // The link fails first, then the copy the engine falls back to.
            if (operation is not ("link" or "copy") || !path.StartsWith(voicePath, StringComparison.Ordinal)) return null;
            return kind switch
            {
                "sharing" => Errors.SharingViolation(),
                "denied" => new UnauthorizedAccessException(),
                "full" => Errors.DiskFull(),
                _ => new PathTooLongException(),
            };
        };

        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(next, null, Ct));

        Assert.Contains(expected, error.Message);
        Assert.Contains("已全部撤回", error.Message);
        Assert.Equal(before, box.Snapshot());
        Assert.False(box.HasJournal);
        Assert.Null(await box.Engine().RecoverAsync(Ct));
        Assert.False(Directory.Exists(box.G(GameFolders.VoiceMod)));
    }

    [Fact]
    public async Task When_the_rollback_fails_too_the_journal_stays_and_recovery_finishes_it()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Pak(1, "A"), box.Bank("GunSounds")], null, Ct);
        DesiredFile[] next = [box.Pak(2, "A"), box.Pak(1, "B")];
        var before = box.Snapshot();
        var engine = box.Engine();
        var failing = false;
        box.Fs.Fail = (operation, _) =>
        {
            if (operation == "link") failing = true;
            return failing && operation != "append" ? Errors.SharingViolation() : null;
        };

        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(next, null, Ct));

        Assert.Contains("操作记录已保留", error.Message);
        Assert.True(box.HasJournal);
        Assert.NotEqual(before, box.Snapshot());

        var recovered = await box.Engine().RecoverAsync(Ct);
        Assert.NotNull(recovered);
        Assert.Contains(recovered.Warnings, w => w.Contains("撤回"));
        Assert.Equal(before, box.Snapshot());
        Assert.False(box.HasJournal);
    }

    [Fact]
    public async Task Cancelling_rolls_back()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Bank("GunSounds")], null, Ct);
        using var cancel = new CancellationTokenSource();
        var seen = 0;
        var progress = new InlineProgress(() => { if (++seen == 3) cancel.Cancel(); });
        DesiredFile[] next = [box.Pak(1, "A"), box.Pak(2, "B"), box.Voice("V", "TOC", "t.ogg"), box.Voice("V", "TOC", "u.ogg")];
        var before = box.Snapshot();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => box.Engine().ApplyAsync(next, progress, cancel.Token));

        Assert.Equal(before, box.Snapshot());
        Assert.False(box.HasJournal);
    }

    private sealed class InlineProgress(Action onReport) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => onReport();
    }

    [Fact]
    public async Task A_second_instance_gets_a_clear_error()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        await box.Engine().ApplyAsync([pak], null, Ct);
        var before = box.Snapshot();
        var lockFile = Directory.GetFiles(box.State, "lock", SearchOption.AllDirectories).Single();

        using (new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var error = await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().RestoreAllAsync(null, Ct));
            Assert.Contains("另一个管理器窗口", error.Message);
            Assert.Equal(before, box.Snapshot());
        }
        await box.Engine().RestoreAllAsync(null, Ct);
    }

    [Fact]
    public async Task A_file_of_another_mod_manager_is_backed_up_and_comes_back()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        Sandbox.Outside(box.Install.Resolve(pak.Target), "deployed by Vortex");
        var before = box.Snapshot();

        await box.Engine().ApplyAsync([pak], null, Ct);
        Assert.Equal("MOD MapMod/x.pak", File.ReadAllText(box.Install.Resolve(pak.Target)));
        await box.Engine().RestoreAllAsync(null, Ct);

        Assert.Equal(before, box.Snapshot());
    }

    [Fact]
    public async Task A_folder_we_created_stays_when_someone_else_put_a_file_in_it()
    {
        using var box = new Sandbox();
        var voice = box.Voice("JudgeVoice", "SWATJudge", "a.ogg");
        await box.Engine().ApplyAsync([voice], null, Ct);
        var foreign = box.G($"{GameFolders.VoiceMod}/SWATJudge/mine.ogg");
        Sandbox.Outside(foreign, "the player's own line");

        var result = await box.Engine().RestoreAllAsync(null, Ct);

        Assert.Equal("the player's own line", File.ReadAllText(foreign));
        Assert.False(File.Exists(box.Install.Resolve(voice.Target)));
        // Only the folder that holds the other file is named, not every folder above it.
        Assert.Contains("SWATJudge", Assert.Single(result.Warnings, w => w.Contains("文件夹")));
    }

    [Fact]
    public async Task A_save_folder_we_created_stays_without_a_word_when_the_game_saved_into_it()
    {
        using var box = new Sandbox();
        Directory.Delete(box.AppData, recursive: true);
        var save = box.WorldGen("MapMod");
        await box.Engine().ApplyAsync([save], null, Ct);
        Sandbox.Outside(box.A(Sandbox.PlayerSave), "first progress of a new player");

        var result = await box.Engine().RestoreAllAsync(null, Ct);

        Assert.Empty(result.Warnings);
        Assert.False(File.Exists(box.Install.Resolve(save.Target)));
        Assert.Equal("first progress of a new player", File.ReadAllText(box.A(Sandbox.PlayerSave)));
    }

    [Fact]
    public async Task No_empty_voice_folder_is_left_after_removing_one_of_two_characters()
    {
        using var box = new Sandbox();
        var judge = box.Voice("Voices", "SWATJudge", "a.ogg");
        var toc = box.Voice("Voices", "TOC", "b.ogg");
        await box.Engine().ApplyAsync([judge, toc], null, Ct);

        await box.Engine().ApplyAsync([toc], null, Ct);
        Assert.False(Directory.Exists(box.G($"{GameFolders.VoiceMod}/SWATJudge")));
        Assert.True(File.Exists(box.Install.Resolve(toc.Target)));

        // The player deleted our last file by hand: the folder we made must not stay behind empty.
        File.Delete(box.Install.Resolve(toc.Target));
        await box.Engine().ApplyAsync([], null, Ct);
        Assert.False(Directory.Exists(box.G(GameFolders.VoiceMod)));
    }

    [Fact]
    public async Task A_damaged_manifest_deletes_nothing_and_matching_files_are_taken_back()
    {
        using var box = new Sandbox();
        var pristine = box.Snapshot();
        DesiredFile[] wanted = [box.Pak(1, "MapMod"), box.Bank("GunSounds"), box.Voice("V", "TOC", "t.ogg")];
        var withLibrary = box.Snapshot();
        await box.Engine().ApplyAsync(wanted, null, Ct);
        var applied = box.Snapshot();
        File.WriteAllText(box.ManifestFile, "{ \"Version\": 1, \"Entries\": [ { \"Root\": ");

        Assert.Empty(box.Engine().ManagedTargets);
        var unrecorded = box.Engine().Preview(wanted);
        Assert.Equal((false, 3, true), (unrecorded.HasChanges, unrecorded.Unrecorded, unrecorded.NeedsApply));
        var engine = box.Engine();
        var result = await engine.ApplyAsync(wanted, null, Ct);
        Assert.Equal((0, false), (box.Engine().Preview(wanted).Unrecorded, box.Engine().Preview(wanted).NeedsApply));

        Assert.Equal(applied, box.Snapshot());
        Assert.DoesNotContain(box.Fs.Log, l => l.StartsWith("copy", StringComparison.Ordinal) || l.StartsWith("delete", StringComparison.Ordinal) || l.StartsWith("link", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.Contains("部署记录损坏"));
        Assert.Single(Directory.GetFiles(box.State, "manifest.damaged-*", SearchOption.AllDirectories));
        Assert.Equal(3, box.Engine().ManagedTargets.Count);

        await box.Engine().RestoreAllAsync(null, Ct);
        // The folders the first run created are no longer known to be ours, so they stay, with nothing in them deleted.
        Assert.NotEqual(pristine, withLibrary);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.Empty(Directory.GetFiles(box.G(GameFolders.Paks), "x.pak", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Restore_after_a_lost_manifest_removes_nothing_and_only_fills_empty_places()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        var ui = box.Bank("UiSounds", "UI.bank");
        await box.Engine().ApplyAsync([box.Pak(1, "MapMod"), bank, ui], null, Ct);
        File.WriteAllText(box.ManifestFile, "not json at all");
        File.Delete(box.G(Sandbox.UiBank));

        var result = await box.Engine().RestoreAllAsync(null, Ct);

        // The UI bank's place was empty, and the weapons bank is byte for byte a file of the library, so it is a
        // mod file: both originals go back. The pak in our numbered folder is byte for byte a library file too.
        Assert.Equal("stock ui bank", File.ReadAllText(box.G(Sandbox.UiBank)));
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.False(Directory.Exists(box.G($"{GameFolders.ManagedPaks}/0001-MapMod")));
        Assert.Equal((1, 2), (result.Removed, result.Restored));
        Assert.False(Directory.Exists(Path.Combine(box.Library, "originals")));
    }

    [Fact]
    public async Task After_a_lost_manifest_an_unknown_file_in_the_game_is_the_original_and_the_old_backup_is_set_aside()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        var ui = box.Bank("UiSounds", "UI.bank");
        await box.Engine().ApplyAsync([bank, ui], null, Ct);
        File.WriteAllText(box.ManifestFile, "not json at all");
        Sandbox.Outside(box.G(Sandbox.WeaponsBank), "weapons bank of game version 2");
        Sandbox.Outside(box.G(Sandbox.UiBank), "ui bank of game version 2");

        // Installing over it: the file in the game is backed up, not the stale backup reused.
        var applied = await box.Engine().ApplyAsync([bank], null, Ct);
        Assert.Equal("MOD GunSounds/Weapons.bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.Equal("weapons bank of game version 2", File.ReadAllText(box.Original(Sandbox.WeaponsBank)));
        Assert.Contains(applied.Warnings, w => w.Contains("_superseded"));

        var restored = await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("weapons bank of game version 2", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.Equal("ui bank of game version 2", File.ReadAllText(box.G(Sandbox.UiBank)));
        Assert.Contains(restored.Warnings, w => w.Contains("UI.bank") && w.Contains("_superseded"));
        var parked = Directory.GetFiles(box.Superseded, "*", SearchOption.AllDirectories).Select(File.ReadAllText).Order().ToArray();
        Assert.Equal(["stock ui bank", "stock weapons bank"], parked);
        Assert.False(Directory.Exists(Path.Combine(box.Originals, "Game")));
    }

    [Fact]
    public async Task After_a_lost_manifest_another_mod_replaces_the_old_mod_file_and_keeps_the_true_original()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Bank("GunSounds")], null, Ct);
        File.WriteAllText(box.ManifestFile, "not json at all");

        var result = await box.Engine().ApplyAsync([box.Bank("OtherSounds")], null, Ct);

        Assert.Equal("MOD OtherSounds/Weapons.bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.Equal("stock weapons bank", File.ReadAllText(box.Original(Sandbox.WeaponsBank)));
        Assert.False(Directory.Exists(box.Superseded));
        Assert.DoesNotContain(result.Warnings, w => w.Contains("_superseded"));
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
    }

    [Fact]
    public async Task A_manifest_from_a_newer_version_is_not_touched()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        await box.Engine().ApplyAsync([pak], null, Ct);
        File.WriteAllText(box.ManifestFile, File.ReadAllText(box.ManifestFile).Replace("\"Version\": 1", "\"Version\": 99"));
        var before = box.Snapshot();
        var state = File.ReadAllText(box.ManifestFile);

        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().RestoreAllAsync(null, Ct));
        Assert.Throws<DeploymentException>(() => box.Engine().Preview([]));

        Assert.Equal(before, box.Snapshot());
        Assert.Equal(state, File.ReadAllText(box.ManifestFile));
    }

    [Fact]
    public async Task A_damaged_journal_is_set_aside_without_touching_the_game()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Pak(1, "MapMod")], null, Ct);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(box.ManifestFile)!, "journal.json"), "{{{");
        var before = box.Snapshot();

        var result = await box.Engine().RecoverAsync(Ct);

        Assert.NotNull(result);
        Assert.Contains(result.Warnings, w => w.Contains("损坏"));
        Assert.Equal(before, box.Snapshot());
        Assert.False(box.HasJournal);
        Assert.Null(await box.Engine().RecoverAsync(Ct));
    }

    [Fact]
    public async Task An_updated_library_file_replaces_the_installed_one_and_keeps_the_backup()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);
        var updated = box.Want("GunSounds", "Weapons.bank", FileKind.FmodBank, Sandbox.WeaponsBank, "MOD GunSounds version 2");

        var step = Assert.Single(box.Engine().Preview([updated]).Steps);
        Assert.Equal((DeployAction.Update, false), (step.Action, step.BacksUpOriginal));
        await box.Engine().ApplyAsync([updated], null, Ct);
        Assert.Equal("MOD GunSounds version 2", File.ReadAllText(box.G(Sandbox.WeaponsBank)));

        var other = box.Bank("OtherSounds");
        Assert.Equal(DeployAction.Replace, Assert.Single(box.Engine().Preview([other]).Steps).Action);
        await box.Engine().ApplyAsync([other], null, Ct);
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
    }

    [Fact]
    public async Task A_file_the_player_updated_by_hand_to_the_new_version_is_taken_over_with_its_backup()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Bank("GunSounds")], null, Ct);
        var updated = box.Want("GunSounds", "Weapons.bank", FileKind.FmodBank, Sandbox.WeaponsBank, "MOD GunSounds version 2");
        Sandbox.Outside(box.G(Sandbox.WeaponsBank), "MOD GunSounds version 2");

        Assert.False(box.Engine().Preview([updated]).HasChanges);
        var result = await box.Engine().ApplyAsync([updated], null, Ct);

        Assert.Empty(result.Warnings);
        Assert.Empty(box.Engine().CheckDrift());
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.False(Directory.Exists(Path.Combine(box.Library, "originals")));
    }

    [Fact]
    public async Task With_the_library_on_another_volume_files_are_copied_and_backups_verified()
    {
        using var box = new Sandbox();
        DesiredFile[] wanted = [box.Pak(1, "MapMod"), box.Bank("GunSounds")];
        var before = box.Snapshot();
        box.SplitVolumes();
        var engine = box.Engine();

        await engine.ApplyAsync(wanted, null, Ct);

        Assert.False(new RealFileSystem().SameFile(wanted[0].SourcePath, box.Install.Resolve(wanted[0].Target)));
        Assert.DoesNotContain(box.Fs.Log, l => l.StartsWith("link", StringComparison.Ordinal));
        Assert.Equal("stock weapons bank", File.ReadAllText(box.Original(Sandbox.WeaponsBank)));
        Assert.Empty(Directory.GetFiles(box.Root, "*.ronmods-*", SearchOption.AllDirectories));

        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal(before, box.Snapshot());
    }

    [Fact]
    public async Task Removing_one_mod_takes_only_its_files_and_ignores_everything_else()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        var voice = box.Voice("GunSounds", "TOC", "t.ogg");
        var pak = box.Pak(1, "MapMod");
        var otherVoice = box.Voice("MapMod", "SWATJudge", "j.ogg");
        var ui = box.Bank("UiSounds", "UI.bank");
        await box.Engine().ApplyAsync([bank, voice, pak, otherVoice, ui], null, Ct);
        // Other mods have drifted and lost their library files; none of that is this call's business.
        File.Delete(pak.SourcePath);
        File.Delete(ui.SourcePath);
        Sandbox.Outside(box.Install.Resolve(otherVoice.Target), "changed by the player");

        var result = await box.Engine().RemoveModAsync(Sandbox.IdOf("GunSounds"), null, Ct);

        Assert.Equal((1, 1), (result.Removed, result.Restored));
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.False(Directory.Exists(box.G($"{GameFolders.VoiceMod}/TOC")));
        Assert.Equal("changed by the player", File.ReadAllText(box.Install.Resolve(otherVoice.Target)));
        Assert.True(File.Exists(box.Install.Resolve(pak.Target)));
        Assert.Equal("MOD UiSounds/UI.bank", File.ReadAllText(box.G(Sandbox.UiBank)));
        var engine = box.Engine();
        Assert.Equal(new[] { pak.Target, otherVoice.Target, ui.Target }.ToHashSet(), engine.ManagedTargets);
        Assert.Contains(engine.CheckDrift(), d => d.Kind == DriftKind.Changed && d.Target.Equals(otherVoice.Target));

        var again = await box.Engine().RemoveModAsync(Sandbox.IdOf("GunSounds"), null, Ct);
        Assert.Equal((0, 0), (again.Removed, again.Restored));
    }

    [Fact]
    public async Task Removing_one_mod_keeps_its_changed_files_and_works_without_its_library_files()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        var voice = box.Voice("GunSounds", "TOC", "t.ogg");
        var extra = box.Voice("GunSounds", "TOC", "u.ogg");
        await box.Engine().ApplyAsync([bank, voice, extra], null, Ct);
        Directory.Delete(Path.Combine(box.Library, "mods"), recursive: true);
        Sandbox.Outside(box.G(Sandbox.WeaponsBank), "weapons bank of game version 2");
        Sandbox.Outside(box.Install.Resolve(voice.Target), "changed by the player");

        var result = await box.Engine().RemoveModAsync(Sandbox.IdOf("GunSounds"), null, Ct);

        Assert.Equal("weapons bank of game version 2", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        // The voice file the player changed never had an original: it is set aside, not left in the game.
        Assert.False(Directory.Exists(box.G(GameFolders.VoiceMod)));
        Assert.Equal(["changed by the player", "stock weapons bank"], box.SupersededFiles.Select(File.ReadAllText).Order().ToArray());
        Assert.Equal((2, 0), (result.Removed, result.Restored));
        Assert.Contains(result.Warnings, w => w.Contains("_superseded"));
        Assert.Empty(box.Engine().ManagedTargets);
    }
}
