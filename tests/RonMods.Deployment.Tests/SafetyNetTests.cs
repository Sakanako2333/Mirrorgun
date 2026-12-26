using System.Runtime.InteropServices;
using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

public class WindowsDetailsTests
{
    [Fact]
    public void File_information_structure_has_the_layout_windows_fills_in()
    {
        Assert.Equal(52, Marshal.SizeOf<Native.ByHandleFileInformation>());
        Assert.Equal(28, (int)Marshal.OffsetOf<Native.ByHandleFileInformation>(nameof(Native.ByHandleFileInformation.VolumeSerialNumber)));
        Assert.Equal(40, (int)Marshal.OffsetOf<Native.ByHandleFileInformation>(nameof(Native.ByHandleFileInformation.Links)));
        Assert.Equal(44, (int)Marshal.OffsetOf<Native.ByHandleFileInformation>(nameof(Native.ByHandleFileInformation.IndexHigh)));
        Assert.Equal(48, (int)Marshal.OffsetOf<Native.ByHandleFileInformation>(nameof(Native.ByHandleFileInformation.IndexLow)));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(32)]
    [InlineData(33)]
    public void A_short_lock_is_waited_out(int win32Error)
    {
        var attempts = 0;
        var slept = new List<int>();
        LockRetry.Run(() => { if (++attempts <= 3) throw new IOException("locked", unchecked((int)0x80070000 | win32Error)); }, enabled: true, slept.Add);
        Assert.Equal(4, attempts);
        Assert.Equal(LockRetry.DelaysMs[..3], slept);

        attempts = 0;
        LockRetry.Run(() => { if (++attempts == 1) throw new UnauthorizedAccessException(); }, enabled: true, _ => { });
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void A_lock_that_stays_fails_after_about_two_seconds_and_other_errors_fail_at_once()
    {
        var attempts = 0;
        var slept = new List<int>();
        Assert.Throws<IOException>(() => LockRetry.Run(() => { attempts++; throw Errors.SharingViolation(); }, enabled: true, slept.Add));
        Assert.Equal(LockRetry.DelaysMs.Length + 1, attempts);
        Assert.InRange(slept.Sum(), 1500, 2500);

        attempts = 0;
        Assert.Throws<IOException>(() => LockRetry.Run(() => { attempts++; throw Errors.DiskFull(); }, enabled: true, _ => { }));
        Assert.Throws<FileNotFoundException>(() => LockRetry.Run(() => { attempts++; throw new FileNotFoundException(); }, enabled: true, _ => { }));
        Assert.Throws<CrossVolumeException>(() => LockRetry.Run(() => { attempts++; throw new CrossVolumeException(); }, enabled: true, _ => { }));
        Assert.Throws<IOException>(() => LockRetry.Run(() => { attempts++; throw Errors.SharingViolation(); }, enabled: false, _ => { }));
        Assert.Equal(4, attempts);
    }

    [Fact]
    public void The_real_file_system_retries_rename_delete_and_atomic_save()
    {
        using var box = new Sandbox();
        var slept = 0;
        var fs = new RealFileSystem { Durable = false, RetryLocks = true, Sleep = _ => slept++ };
        var missing = Path.Combine(box.Root, "no-such-folder", "a");
        // A missing folder is not a lock: no waiting.
        Assert.ThrowsAny<IOException>(() => fs.Rename(missing, missing + "2"));
        Assert.ThrowsAny<IOException>(() => fs.WriteAtomic(missing, [1]));
        Assert.Equal(0, slept);

        var file = Path.Combine(box.Root, "f");
        fs.WriteAtomic(file, [1, 2, 3]);
        fs.WriteAtomic(file, [4]);
        fs.RenameOver(file, Path.Combine(box.Root, "g"));
        fs.Rename(Path.Combine(box.Root, "g"), Path.Combine(box.Root, "h"));
        fs.Delete(Path.Combine(box.Root, "h"));
        Assert.Empty(Directory.GetFiles(box.Root));
    }

    [Fact]
    public void Opening_a_file_waits_for_a_program_that_lets_go_of_it_in_a_moment()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "只有 Windows 会因为别的程序打开着文件而拒绝");
        using var box = new Sandbox();
        var file = Path.Combine(box.Root, "f");
        File.WriteAllText(file, "x");
        FileStream? holder = null;
        var fs = new RealFileSystem { Durable = false, RetryLocks = true, Sleep = _ => { holder?.Dispose(); holder = null; } };
        void Held(Action action)
        {
            holder = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            action();
            Assert.Null(holder);
        }
        Held(() => Assert.Equal("x", System.Text.Encoding.ASCII.GetString(fs.ReadAll(file)!)));
        Held(() => fs.Append(file, "S 1", durable: false));
        Held(() => fs.Hash(file, Ct));
        Held(() => fs.Copy(file, file + "2", Ct));
        Assert.Equal(File.ReadAllText(file), File.ReadAllText(file + "2"));
        // One that really stays open is still reported.
        using var stays = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Throws<IOException>(() => fs.ReadAll(file));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}

public class SafetyNetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly RealFileSystem Real = new();

    private static bool Writes(string line) => line.StartsWith("copy ", StringComparison.Ordinal) || line.StartsWith("link ", StringComparison.Ordinal);

    // ---------- several game folders, moved game, lost records ----------

    [Fact]
    public async Task Two_game_folders_with_one_library_keep_their_originals_apart()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        var second = new GameInstall(Path.Combine(box.Root, "game2"), Path.Combine(box.Root, "appdata2"), "100", null);
        var secondBank = second.Resolve(bank.Target);
        Sandbox.Outside(secondBank, "weapons bank of the second installation");
        var factory = new DeploymentEngineFactory(box.State, Sandbox.NewFs());

        await factory.Create(box.Install, box.Library).ApplyAsync([bank], null, Ct);
        await factory.Create(second, box.Library).ApplyAsync([bank], null, Ct);
        await factory.Create(second, box.Library).RestoreAllAsync(null, Ct);

        Assert.Equal("weapons bank of the second installation", File.ReadAllText(secondBank));
        Assert.Equal("MOD GunSounds/Weapons.bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.True(factory.HasInstalledFiles(box.Game));
        Assert.False(factory.HasInstalledFiles(second.RootPath));
        await factory.Create(box.Install, box.Library).RestoreAllAsync(null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.False(factory.HasInstalledFiles(box.Game));
    }

    private static async Task<(DesiredFile[] Wanted, string Pristine, string Applied)> Install(Sandbox box, bool separate = false)
    {
        DesiredFile[] wanted =
        [
            box.Pak(1, "MapMod") with { SeparateCopy = separate }, box.Bank("GunSounds"), box.Voice("V", "TOC", "t.ogg"), box.WorldGen("MapMod"),
        ];
        var pristine = box.Snapshot();
        await box.Engine().ApplyAsync(wanted, null, Ct);
        return (wanted, pristine, box.Snapshot());
    }

    private static (GameInstall Moved, DesiredFile[] Wanted) MoveGame(Sandbox box, DesiredFile[] wanted, bool copyWithNewTimes = false)
    {
        var moved = new GameInstall(Path.Combine(box.Root, "other-drive", "Ready Or Not"), box.AppData, "100", null);
        Directory.CreateDirectory(Path.GetDirectoryName(moved.RootPath)!);
        if (!copyWithNewTimes)
        {
            Directory.Move(box.Game, moved.RootPath);
            return (moved, wanted);
        }
        foreach (var file in Directory.GetFiles(box.Game, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(moved.RootPath, Path.GetRelativePath(box.Game, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
            File.SetLastWriteTimeUtc(to, DateTime.UtcNow);
        }
        Directory.Delete(box.Game, recursive: true);
        return (moved, wanted);
    }

    private static string GameTree(string root) => string.Join('\n', Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
        .Select(e => Path.GetRelativePath(root, e) + (Directory.Exists(e) ? "/" : " = " + File.ReadAllText(e))).Order(StringComparer.Ordinal));

    [Fact]
    public async Task A_moved_game_folder_takes_its_records_and_originals_along()
    {
        using var box = new Sandbox();
        var (wanted, _, _) = await Install(box);
        var stock = "";
        using (var untouched = new Sandbox()) stock = GameTree(untouched.Game);
        var (moved, _) = MoveGame(box, wanted);
        var factory = new DeploymentEngineFactory(box.State, Sandbox.NewFs());

        Assert.True(factory.HasInstalledFiles(box.Game));
        Assert.True(factory.TryFollowMovedGame(box.Game, moved, box.Library));

        Assert.False(factory.HasInstalledFiles(box.Game));
        Assert.True(factory.HasInstalledFiles(moved.RootPath));
        var engine = factory.Create(moved, box.Library);
        Assert.Equal(4, engine.ManagedTargets.Count);
        Assert.Empty(engine.CheckDrift());
        var preview = engine.Preview(wanted);
        Assert.Equal((false, 0), (preview.HasChanges, preview.Unrecorded));
        Assert.False(factory.TryFollowMovedGame(box.Game, moved, box.Library));

        await engine.RestoreAllAsync(null, Ct);
        Assert.Equal(stock, GameTree(moved.RootPath));
        Assert.False(Directory.Exists(Path.Combine(box.Library, "originals")));
    }

    [Fact]
    public async Task Records_are_not_taken_over_unless_the_files_are_really_there_and_the_old_folder_is_gone()
    {
        using var box = new Sandbox();
        var (wanted, _, _) = await Install(box);
        var factory = new DeploymentEngineFactory(box.State, Sandbox.NewFs());
        var elsewhere = new GameInstall(Path.Combine(box.Root, "other-drive", "Ready Or Not"), box.AppData, "100", null);

        // A second installation that has the stock files: not the same game folder.
        Sandbox.Outside(elsewhere.Resolve(wanted[1].Target), "stock weapons bank");
        Assert.False(factory.TryFollowMovedGame(box.Game, elsewhere, box.Library));
        Directory.Delete(elsewhere.RootPath, recursive: true);

        // The old folder still exists.
        Directory.CreateDirectory(elsewhere.RootPath);
        Assert.False(factory.TryFollowMovedGame(box.Game, elsewhere, box.Library));
        Directory.Delete(elsewhere.RootPath, recursive: true);

        // Moved, but one installed file is different there.
        var (moved, _) = MoveGame(box, wanted);
        Sandbox.Outside(moved.Resolve(wanted[2].Target), "something else");
        Assert.False(factory.TryFollowMovedGame(box.Game, moved, box.Library));
        Assert.True(factory.HasInstalledFiles(box.Game));
        Assert.Empty(factory.Create(moved, box.Library).ManagedTargets);
    }

    [Fact]
    public async Task Taking_over_the_records_can_be_interrupted_at_any_step_and_repeated()
    {
        for (var crashAt = 0; ; crashAt++)
        {
            using var box = new Sandbox();
            var (wanted, _, _) = await Install(box);
            var (moved, _) = MoveGame(box, wanted);
            var fs = Sandbox.NewFs();
            fs.CrashAt = crashAt;
            try { new DeploymentEngineFactory(box.State, fs).TryFollowMovedGame(box.Game, moved, box.Library); }
            catch (Exception) when (fs.Dead) { }

            var factory = new DeploymentEngineFactory(box.State, Sandbox.NewFs());
            Assert.True(fs.Dead ? factory.TryFollowMovedGame(box.Game, moved, box.Library) : factory.HasInstalledFiles(moved.RootPath), $"crash at {crashAt}");
            Assert.False(factory.HasInstalledFiles(box.Game), $"crash at {crashAt}");
            await factory.Create(moved, box.Library).RestoreAllAsync(null, Ct);
            Assert.Equal("stock weapons bank", File.ReadAllText(moved.Resolve(wanted[1].Target)));
            Assert.False(Directory.Exists(moved.Resolve(InstallTarget.Create(TargetRoot.Game, GameFolders.ManagedPaks))), $"crash at {crashAt}");
            if (!fs.Dead) break;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_records_installed_files_are_counted_recorded_by_apply_and_removed_by_restore(bool gameWasCopied)
    {
        using var box = new Sandbox();
        var (wanted, _, _) = await Install(box, separate: true);
        var stock = "";
        using (var untouched = new Sandbox()) stock = GameTree(untouched.Game);
        // Copied to another disk with new times: nothing is taken over, the files have to be recognised by content.
        var game = box.Install;
        if (gameWasCopied) (game, _) = MoveGame(box, wanted, copyWithNewTimes: true);
        else File.Delete(box.ManifestFile);
        var foreignPak = game.Resolve(InstallTarget.Create(TargetRoot.Game, $"{GameFolders.ManagedPaks}/0001-MapMod/extra.pak"));
        Sandbox.Outside(foreignPak, "a pak the player added to our folder");
        // TryFollowMovedGame is not called here: this is what is left when it cannot be (e.g. the old folder still exists).
        var factory = new DeploymentEngineFactory(box.State, Sandbox.NewFs());

        var preview = factory.Create(game, box.Library).Preview(wanted);
        // The save is not counted: in the save folder nothing is ever taken for ours.
        Assert.Equal((false, 3, true), (preview.HasChanges, preview.Unrecorded, preview.NeedsApply));

        // Restore before anything was recorded. Left-behind backups prove that records were lost; then the pak in our
        // numbered folder is ours. A copied game has no such proof, so everything in it counts as the player's.
        var fs = Sandbox.NewFs();
        var result = await new DeploymentEngineFactory(box.State, fs).Create(game, box.Library).RestoreAllAsync(null, Ct);
        Assert.Equal(gameWasCopied ? 0 : 1, result.Removed);
        Assert.Equal("a pak the player added to our folder", File.ReadAllText(foreignPak));
        Assert.Equal(gameWasCopied, File.Exists(game.Resolve(wanted[0].Target)));
        // The voice file could as well be one the player installed by hand.
        Assert.True(File.Exists(game.Resolve(wanted[2].Target)));
        Assert.Contains(result.Warnings, w => w.Contains(gameWasCopied ? "没有移除" : "都保留了"));
        File.Delete(foreignPak);

        // The save stayed (nothing in the save folder is ever taken for ours), so it is skipped from now on.
        await factory.Create(game, box.Library).ApplyAsync(wanted, null, Ct);
        Assert.Equal(3, factory.Create(game, box.Library).ManagedTargets.Count);
        await factory.Create(game, box.Library).ApplyAsync([], null, Ct);
        Assert.False(Directory.Exists(game.Resolve(InstallTarget.Create(TargetRoot.Game, GameFolders.VoiceMod + "/TOC"))));
        // The backups belong to the old folder's records. Without them the bank is left in place, not removed.
        Assert.Equal(gameWasCopied ? "MOD GunSounds/Weapons.bank" : "stock weapons bank", File.ReadAllText(game.Resolve(wanted[1].Target)));
        Assert.Empty(factory.Create(game, box.Library).ManagedTargets);
        _ = stock;
    }

    [Fact]
    public async Task Recording_installed_files_writes_no_file_into_the_game()
    {
        using var box = new Sandbox();
        var (wanted, _, applied) = await Install(box, separate: true);
        File.Delete(box.ManifestFile);

        var engine = box.Engine();
        await engine.ApplyAsync(wanted, null, Ct);

        Assert.DoesNotContain(box.Fs.Log, l => Writes(l) || l.StartsWith("rename", StringComparison.Ordinal) || l.StartsWith("delete", StringComparison.Ordinal));
        Assert.Equal(applied, box.Snapshot());
        Assert.Equal(3, box.Engine().ManagedTargets.Count);
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        // The records no longer say who created the folders; the ones that only ever hold mods go when they are empty.
        Assert.False(Directory.Exists(box.G($"{GameFolders.ManagedPaks}/0001-MapMod")));
        Assert.False(Directory.Exists(box.G($"{GameFolders.VoiceMod}/TOC")));
    }

    // ---------- link or copy ----------

    [Fact]
    public async Task Only_paks_are_ever_linked_and_only_when_no_separate_copy_is_asked_for()
    {
        using var box = new Sandbox();
        var linked = box.Pak(1, "Linked");
        var copied = box.Pak(2, "Copied") with { SeparateCopy = true };
        var voice = box.Voice("V", "TOC", "t.ogg");
        var save = box.WorldGen("Linked");
        await box.Engine().ApplyAsync([linked, copied, voice, save], null, Ct);

        Assert.True(Real.SameFile(linked.SourcePath, box.Install.Resolve(linked.Target)));
        foreach (var file in new[] { copied, voice, save }) Assert.False(Real.SameFile(file.SourcePath, box.Install.Resolve(file.Target)));

        // What Unreal does to a save: open the existing file and write. The library copy must not notice.
        using (var stream = new FileStream(box.Install.Resolve(save.Target), FileMode.Create, FileAccess.Write)) stream.Write("regenerated"u8);
        File.WriteAllText(box.Install.Resolve(copied.Target), "overwritten in place");
        Assert.Equal("MOD Linked/Map_WorldGen_155543.sav", File.ReadAllText(save.SourcePath));
        Assert.Equal("MOD Copied/x.pak", File.ReadAllText(copied.SourcePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Switching_between_link_and_copy_converts_the_file_on_the_next_apply(bool toCopy)
    {
        using var box = new Sandbox();
        var before = box.Pak(1, "MapMod") with { SeparateCopy = !toCopy };
        var after = before with { SeparateCopy = toCopy };
        await box.Engine().ApplyAsync([before], null, Ct);
        var path = box.Install.Resolve(before.Target);
        Assert.Equal(toCopy, Real.SameFile(before.SourcePath, path));

        var step = Assert.Single(box.Engine().Preview([after]).Steps);
        Assert.Equal((DeployAction.Update, false), (step.Action, step.BacksUpOriginal));
        var result = await box.Engine().ApplyAsync([after], null, Ct);

        Assert.Equal(1, result.Replaced);
        Assert.Equal(!toCopy, Real.SameFile(after.SourcePath, path));
        Assert.Equal("MOD MapMod/x.pak", File.ReadAllText(path));
        Assert.Equal("MOD MapMod/x.pak", File.ReadAllText(after.SourcePath));
        Assert.Empty(Directory.GetFiles(box.Game, "*.ronmods-*", SearchOption.AllDirectories));
        Assert.False(box.Engine().Preview([after]).NeedsApply);
        Assert.Empty(box.Engine().CheckDrift());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_crash_while_converting_never_leaves_the_game_without_the_file(bool toCopy)
    {
        for (var crashAt = 0; ; crashAt++)
        {
            using var box = new Sandbox();
            var before = box.Pak(1, "MapMod") with { SeparateCopy = !toCopy };
            var after = before with { SeparateCopy = toCopy };
            await box.Engine().ApplyAsync([before], null, Ct);
            var path = box.Install.Resolve(before.Target);
            var engine = box.Engine();
            box.Fs.CrashAt = crashAt;
            try { await engine.ApplyAsync([after], null, Ct); }
            catch (Exception) when (box.Fs.Dead) { }
            var finished = !box.Fs.Dead;

            // Before any recovery: the player may start the game right now.
            Assert.True(File.Exists(path) && File.ReadAllText(path) == "MOD MapMod/x.pak", $"crash at {crashAt}: the pak is missing or broken before recovery");

            await box.Engine().RecoverAsync(Ct);
            Assert.Equal("MOD MapMod/x.pak", File.ReadAllText(path));
            Assert.Equal("MOD MapMod/x.pak", File.ReadAllText(after.SourcePath));
            Assert.Empty(Directory.GetFiles(box.Game, "*.ronmods-*", SearchOption.AllDirectories));
            Assert.False(box.HasJournal);
            await box.Engine().ApplyAsync([after], null, Ct);
            Assert.Equal(!toCopy, Real.SameFile(after.SourcePath, path));
            await box.Engine().RestoreAllAsync(null, Ct);
            Assert.False(Directory.Exists(box.G(GameFolders.ManagedPaks)));
            Assert.Equal("MOD MapMod/x.pak", File.ReadAllText(after.SourcePath));
            if (finished) break;
        }
    }

    [Fact]
    public async Task Reordering_separate_copies_is_still_a_rename_and_can_convert_in_the_same_run()
    {
        using var box = new Sandbox();
        var a = box.Pak(1, "A") with { SeparateCopy = true };
        var b = box.Pak(2, "B") with { SeparateCopy = true };
        await box.Engine().ApplyAsync([a, b], null, Ct);

        var engine = box.Engine();
        DesiredFile[] swapped = [box.Pak(1, "B") with { SeparateCopy = true }, box.Pak(2, "A") with { SeparateCopy = true }];
        await engine.ApplyAsync(swapped, null, Ct);
        Assert.DoesNotContain(box.Fs.Log, Writes);
        foreach (var file in swapped) Assert.False(Real.SameFile(file.SourcePath, box.Install.Resolve(file.Target)));

        // Back to the first order and to links, in one run.
        DesiredFile[] linked = [box.Pak(1, "A"), box.Pak(2, "B")];
        await box.Engine().ApplyAsync(linked, null, Ct);
        foreach (var file in linked)
        {
            Assert.True(Real.SameFile(file.SourcePath, box.Install.Resolve(file.Target)));
            Assert.Equal($"MOD {file.ModName}/x.pak", File.ReadAllText(box.Install.Resolve(file.Target)));
        }
        Assert.False(box.Engine().Preview(linked).NeedsApply);
        Assert.Equal(2, Directory.GetDirectories(box.G(GameFolders.ManagedPaks)).Length);
    }

    [Fact]
    public async Task Where_linking_does_not_work_the_copy_is_kept_and_not_tried_again_on_every_apply()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        var engine = box.Engine();
        box.Fs.Fail = (operation, _) => operation == "link" ? new IOException("no hard links on exFAT") : null;
        await engine.ApplyAsync([pak], null, Ct);

        Assert.False(box.Engine().Preview([pak]).NeedsApply);
    }

    [Fact]
    public async Task A_full_disk_says_how_much_is_missing_and_that_saving_space_helps()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod") with { SeparateCopy = true };
        var before = box.Snapshot();
        var engine = box.Engine();
        box.Fs.Free = 3;

        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync([pak, box.Bank("GunSounds")], null, Ct));

        Assert.Contains("还差", error.Message);
        Assert.Contains("省空间", error.Message);
        Assert.Equal(before, box.Snapshot().Replace("library/mods/GunSounds/\nlibrary/mods/GunSounds/Weapons.bank = MOD GunSounds/Weapons.bank\n", ""));
        var bankOnly = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync([box.Bank("GunSounds")], null, Ct));
        Assert.DoesNotContain("省空间", bankOnly.Message);
    }

    [Fact]
    public async Task Progress_moves_while_a_large_file_is_copied_and_ends_at_the_total()
    {
        using var box = new Sandbox();
        var big = box.Want("BigMap", "big.pak", FileKind.Pak, $"{GameFolders.ManagedPaks}/0001-BigMap/big.pak", new string('x', 5 << 20)) with { SeparateCopy = true };
        var reports = new List<OperationProgress>();
        var progress = new Collect(reports);

        await box.Engine().ApplyAsync([big, box.Pak(2, "Small")], progress, Ct);

        Assert.True(reports.Count(r => r.Message == "big.pak") >= 5, $"{reports.Count} reports");
        Assert.All(reports.Zip(reports.Skip(1)), pair => Assert.True(pair.First.Done <= pair.Second.Done));
        Assert.All(reports, r => Assert.True(r.Total == reports[0].Total && r.Done <= r.Total));
        Assert.Equal(reports[^1].Total, reports[^1].Done);
    }

    private sealed class Collect(List<OperationProgress> into) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) => into.Add(value);
    }

    // ---------- set aside ----------

    private static InstallTarget T(string relative) => InstallTarget.Create(TargetRoot.Game, relative);

    private static string[] HandInstalled(Sandbox box)
    {
        string[] files =
        [
            "ReadyOrNot/Content/Paks/SomeMod_P.pak", "ReadyOrNot/Content/Paks/LogicMods/Blueprint.pak",
            "ReadyOrNot/Content/Paks/LogicMods/data/config.txt", "ReadyOrNot/Binaries/Win64/dwmapi.dll",
        ];
        foreach (var file in files) Sandbox.Outside(box.G(file), $"by hand: {file}");
        Directory.CreateDirectory(box.G("ReadyOrNot/Content/Paks/LogicMods/empty"));
        return files;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Files_and_whole_folders_are_set_aside_and_put_back(bool otherVolume)
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        await box.Engine().ApplyAsync([pak], null, Ct);
        var clean = box.Snapshot();
        HandInstalled(box);
        var withMods = box.Snapshot();
        if (otherVolume) box.SplitVolumes();

        var entry = await box.Engine().SetAsideAsync([T("ReadyOrNot/Content/Paks/SomeMod_P.pak"), T(GameFolders.LogicMods), T("ReadyOrNot/Binaries/Win64/dwmapi.dll")], null, Ct);

        Assert.Equal(4, entry.Files.Count);
        Assert.Contains("ReadyOrNot/Content/Paks/LogicMods/data/config.txt", entry.Files);
        Assert.Equal(entry.Files.Sum(f => new FileInfo(Path.Combine(entry.Folder, "files", f)).Length), entry.TotalSize);
        Assert.StartsWith(Path.Combine(box.Library, "set-aside"), entry.Folder);
        Assert.False(Directory.Exists(box.G(GameFolders.LogicMods)));
        Assert.False(File.Exists(box.G("ReadyOrNot/Binaries/Win64/dwmapi.dll")));
        Assert.True(File.Exists(box.Install.Resolve(pak.Target)));
        var listed = Assert.Single(box.Engine().SetAside);
        Assert.Equal((entry.Id, entry.Folder, 4), (listed.Id, listed.Folder, listed.Files.Count));
        Assert.Empty(Directory.GetFiles(box.Root, "*.ronmods-*", SearchOption.AllDirectories));

        var result = await box.Engine().PutBackAsync(entry.Id, null, Ct);

        Assert.Equal(4, result.Restored);
        Assert.Empty(result.Warnings);
        Assert.Equal(withMods, box.Snapshot());
        Assert.Empty(box.Engine().SetAside);
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().PutBackAsync(entry.Id, null, Ct));
        _ = clean;
    }

    [Fact]
    public async Task Setting_aside_leaves_no_empty_mod_folder_behind_and_putting_back_recreates_them()
    {
        using var box = new Sandbox();
        var voice = box.Voice("V", "TOC", "ours.ogg");
        await box.Engine().ApplyAsync([voice], null, Ct);
        string[] byHand = [$"{GameFolders.VoiceMod}/TOC/mine.ogg", $"{GameFolders.VoiceMod}/SWATJudge/deep/line.ogg", $"{GameFolders.ManagedPaks}/hand/x.pak", $"{GameFolders.LogicMods}/bp.pak"];
        foreach (var file in byHand) Sandbox.Outside(box.G(file), $"by hand: {file}");
        Sandbox.Outside(box.G($"{GameFolders.LogicMods}/keep/readme.txt"), "not selected");
        // Full reset: our files leave first, then what was put in by hand.
        await box.Engine().RestoreAllAsync(null, Ct);
        Assert.True(Directory.Exists(box.G($"{GameFolders.VoiceMod}/TOC")));
        var before = box.Snapshot();

        var entry = await box.Engine().SetAsideAsync(byHand.Select(T).ToList(), null, Ct);

        Assert.False(Directory.Exists(box.G(GameFolders.VoiceMod)));
        Assert.False(Directory.Exists(box.G(GameFolders.ManagedPaks)));
        // A folder that still has something in it stays, with its content.
        Assert.Equal("not selected", File.ReadAllText(box.G($"{GameFolders.LogicMods}/keep/readme.txt")));
        Assert.True(Directory.Exists(box.G(GameFolders.Paks)));

        await box.Engine().PutBackAsync(entry.Id, null, Ct);
        Assert.Equal(before, box.Snapshot());
    }

    [Fact]
    public async Task A_backup_that_can_be_read_again_is_announced_and_then_used()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);
        // The drive with the library is not there.
        var away = Path.Combine(box.Root, "unplugged");
        Directory.Move(Path.Combine(box.Library, "originals"), away);
        var left = await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Contains(left.Warnings, w => w.Contains("留在了原处"));
        // Applying with nothing wanted is "remove all mods"; with something wanted it only says what that would do.
        var pak = box.Pak(1, "A");
        Assert.DoesNotContain((await box.Engine().ApplyAsync([pak], null, Ct)).Warnings, w => w.Contains("移除所有 mod"));

        Directory.Move(away, Path.Combine(box.Library, "originals"));
        var back = await box.Engine().ApplyAsync([pak], null, Ct);
        Assert.Contains(back.Warnings, w => w.Contains("Weapons.bank") && w.Contains("移除所有 mod"));
        Assert.Equal("MOD GunSounds/Weapons.bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));

        var restored = await box.Engine().RestoreAllAsync(null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(Sandbox.WeaponsBank)));
        Assert.Equal(1, restored.Restored);
        Assert.Empty((await box.Engine().ApplyAsync([], null, Ct)).Warnings);
    }

    [Fact]
    public async Task Putting_back_skips_a_place_that_is_taken_and_keeps_that_file_set_aside()
    {
        using var box = new Sandbox();
        HandInstalled(box);
        var entry = await box.Engine().SetAsideAsync([T("ReadyOrNot/Content/Paks/SomeMod_P.pak"), T("ReadyOrNot/Binaries/Win64/dwmapi.dll")], null, Ct);
        Sandbox.Outside(box.G("ReadyOrNot/Binaries/Win64/dwmapi.dll"), "a newer one the player installed meanwhile");

        var result = await box.Engine().PutBackAsync(entry.Id, null, Ct);

        Assert.Equal(1, result.Restored);
        Assert.Contains(result.Warnings, w => w.Contains("dwmapi.dll") && w.Contains("没有放回"));
        Assert.Equal("a newer one the player installed meanwhile", File.ReadAllText(box.G("ReadyOrNot/Binaries/Win64/dwmapi.dll")));
        Assert.Equal("by hand: ReadyOrNot/Content/Paks/SomeMod_P.pak", File.ReadAllText(box.G("ReadyOrNot/Content/Paks/SomeMod_P.pak")));
        var left = Assert.Single(box.Engine().SetAside);
        Assert.Equal(["ReadyOrNot/Binaries/Win64/dwmapi.dll"], left.Files);

        File.Delete(box.G("ReadyOrNot/Binaries/Win64/dwmapi.dll"));
        await box.Engine().PutBackAsync(entry.Id, null, Ct);
        Assert.Equal("by hand: ReadyOrNot/Binaries/Win64/dwmapi.dll", File.ReadAllText(box.G("ReadyOrNot/Binaries/Win64/dwmapi.dll")));
        Assert.False(Directory.Exists(Path.Combine(box.Library, "set-aside")));
    }

    [Theory]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk0-Windows.pak", "游戏自带")]
    [InlineData("ReadyOrNot/Content/Paks/pakchunk12optional-Windows.pak", "游戏自带")]
    [InlineData("ReadyOrNot/Content/Paks/global.utoc", "游戏自带")]
    [InlineData("ReadyOrNot.exe", "程序文件")]
    [InlineData("installer.exe", "程序文件")]
    [InlineData("ReadyOrNot/Binaries/Win64/ReadyOrNot-Win64-Shipping.exe", "程序文件")]
    [InlineData("ReadyOrNot/Content/Paks", "游戏自带")]
    [InlineData("ReadyOrNot/Content/Paks/~mods", "管理器装的")]
    [InlineData("ReadyOrNot/Content/Paks/~mods/0001-MapMod/x.pak", "管理器装的")]
    [InlineData("ReadyOrNot/Content/linked", "链接")]
    [InlineData("ReadyOrNot/Content/holder", "链接")]
    [InlineData("ReadyOrNot/Content/linked/inside.txt", "链接")]
    [InlineData("ReadyOrNot/Content/nothing-here.pak", "找不到")]
    public async Task Stock_files_our_files_programs_and_links_are_not_set_aside(string relative, string reason)
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Pak(1, "MapMod")], null, Ct);
        foreach (var stock in new[] { "ReadyOrNot/Content/Paks/pakchunk0-Windows.pak", "ReadyOrNot/Content/Paks/pakchunk12optional-Windows.pak", "ReadyOrNot/Content/Paks/global.utoc", "ReadyOrNot.exe", "installer.exe", "ReadyOrNot/Binaries/Win64/ReadyOrNot-Win64-Shipping.exe" })
            Sandbox.Outside(box.G(stock), "ships with the game");
        var outside = Path.Combine(box.Root, "outside");
        Sandbox.Outside(Path.Combine(outside, "inside.txt"), "not in the game folder");
        Directory.CreateSymbolicLink(box.G("ReadyOrNot/Content/linked"), outside);
        Directory.CreateDirectory(box.G("ReadyOrNot/Content/holder"));
        File.CreateSymbolicLink(box.G("ReadyOrNot/Content/holder/link.txt"), Path.Combine(outside, "inside.txt"));
        Sandbox.Outside(box.G("ReadyOrNot/Content/Paks/Fine_P.pak"), "a mod put in by hand");
        var before = box.Snapshot();

        // One refused target stops the whole request, the harmless file included.
        var error = await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().SetAsideAsync([T("ReadyOrNot/Content/Paks/Fine_P.pak"), T(relative)], null, Ct));

        Assert.Contains(reason, error.Message);
        Assert.Contains("没有做任何改动", error.Message);
        Assert.Equal(before, box.Snapshot());
        Assert.Empty(box.Engine().SetAside);
        Assert.Equal("not in the game folder", File.ReadAllText(Path.Combine(outside, "inside.txt")));
    }

    [Fact]
    public async Task Save_folder_files_and_an_empty_request_are_refused()
    {
        using var box = new Sandbox();
        var before = box.Snapshot();
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().SetAsideAsync([InstallTarget.Create(TargetRoot.LocalAppData, Sandbox.PlayerSave)], null, Ct));
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().SetAsideAsync([], null, Ct));
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().PutBackAsync("../../game", null, Ct));
        Assert.Equal(before, box.Snapshot());
    }

    [Theory]
    [InlineData(false, "aside")]
    [InlineData(true, "aside")]
    [InlineData(false, "back")]
    [InlineData(true, "back")]
    public async Task Setting_aside_and_putting_back_survive_a_crash_or_an_error_at_any_disk_call(bool otherVolume, string action)
    {
        InstallTarget[] targets = [T("ReadyOrNot/Content/Paks/SomeMod_P.pak"), T(GameFolders.LogicMods), T("ReadyOrNot/Binaries/Win64/dwmapi.dll")];
        foreach (var crash in new[] { true, false })
        {
            for (var at = 0; ; at++)
            {
                using var box = new Sandbox();
                await box.Engine().ApplyAsync([box.Pak(1, "MapMod"), box.Bank("GunSounds")], null, Ct);
                var files = HandInstalled(box);
                if (otherVolume) box.SplitVolumes();
                var inGame = box.Snapshot();
                var id = action == "back" ? (await box.Engine().SetAsideAsync(targets, null, Ct)).Id : "";
                var before = box.Snapshot();
                var engine = box.Engine();
                if (crash) box.Fs.CrashAt = at;
                else (box.Fs.FailAt, box.Fs.FailWith) = (at, at % 2 == 0 ? Errors.SharingViolation() : new UnauthorizedAccessException());
                var label = $"{action} other volume={otherVolume} {(crash ? "crash" : "error")} at {at}";
                var failed = false;
                try
                {
                    if (action == "aside") id = (await engine.SetAsideAsync(targets, null, Ct)).Id;
                    else await engine.PutBackAsync(id, null, Ct);
                }
                catch (Exception e) when (box.Fs.Dead || e is DeploymentException)
                {
                    failed = true;
                }
                var finished = box.Fs.Calls <= at;

                await box.Engine().RecoverAsync(Ct);
                Assert.False(box.HasJournal, label);
                Assert.Empty(Directory.GetFiles(box.Root, "*.ronmods-*", SearchOption.AllDirectories));
                var now = box.Snapshot();
                var aside = box.Engine().SetAside;
                // Every file is in exactly one place, complete: all in the game, or all set aside.
                var allInGame = now == inGame;
                Assert.True(allInGame || aside.Count == 1 && aside[0].Files.Count == files.Length && files.All(f => !File.Exists(box.G(f))), $"{label}: half moved.\n{now}");
                if (!crash && failed) Assert.True(now == before, $"{label}: an error must leave everything as it was");
                foreach (var file in files)
                {
                    var path = allInGame ? box.G(file) : Path.Combine(aside[0].Folder, "files", file);
                    Assert.True(File.Exists(path) && File.ReadAllText(path) == $"by hand: {file}", $"{label}: {file} is lost");
                }
                if (!allInGame) await box.Engine().PutBackAsync(aside[0].Id, null, Ct);
                Assert.True(inGame == box.Snapshot(), $"{label}: putting back did not bring everything back");
                if (finished) break;
            }
        }
    }
}
