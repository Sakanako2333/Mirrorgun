using RonMods.Contracts;
using static RonMods.Deployment.Tests.Sandbox;

namespace RonMods.Deployment.Tests;

/// <summary>Two windows: one moves the library, the other one changes the game.</summary>
public class LibraryMoveTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static DeploymentEngineFactory Factory(Sandbox box, int wait = 0) => new(box.State, NewFs()) { MaxPathLength = box.MaxPath, LockWaitMs = wait };

    /// <summary>What the store does, without the copying.</summary>
    private static string Move(Sandbox box, DeploymentEngineFactory factory)
    {
        var there = Path.Combine(box.Root, "library 2");
        Directory.Move(box.Library, there);
        factory.FollowMovedLibrary(box.Library, there, copied: false);
        return there;
    }

    [Fact]
    public async Task While_the_game_folders_are_held_no_run_starts_in_any_of_them()
    {
        using var box = new Sandbox();
        var bank = box.Bank("GunSounds");
        var other = box.Install with { RootPath = Path.Combine(box.Root, "game 2") };
        Outside(Path.Combine(other.RootPath, WeaponsBank.Replace('/', Path.DirectorySeparatorChar)), "stock weapons bank");
        var factory = Factory(box);
        var before = box.Snapshot();

        using (factory.HoldGameFolders(Ct))
        {
            foreach (var game in new[] { box.Install, other })
                Assert.Contains("另一个管理器窗口", (await Assert.ThrowsAsync<DeploymentException>(() => factory.Create(game, box.Library).ApplyAsync([bank], null, Ct))).Message);
            Assert.Contains("另一个管理器窗口", Assert.Throws<DeploymentException>(() => Factory(box).HoldGameFolders(Ct)).Message);
            Assert.Equal(before, box.Snapshot());
        }
        await factory.Create(box.Install, box.Library).ApplyAsync([bank], null, Ct);
        await factory.Create(other, box.Library).ApplyAsync([bank], null, Ct);
    }

    [Fact]
    public async Task The_game_folders_cannot_be_held_during_a_run()
    {
        using var box = new Sandbox();
        var engine = box.Engine();
        string? said = null;
        box.Fs.Fail = (_, _) =>
        {
            said ??= Assert.Throws<DeploymentException>(() => Factory(box).HoldGameFolders(Ct)).Message;
            return null;
        };
        await engine.ApplyAsync([box.Bank("GunSounds")], null, Ct);
        Assert.Contains("另一个管理器窗口", said);
        Factory(box).HoldGameFolders(Ct)!.Dispose();
    }

    /// <summary>What <see cref="Sandbox.Snapshot"/> leaves out: the records, and the library in its new place. Not the lock files, which every run opens.</summary>
    private static string Rest(Sandbox box, string library) => string.Join('\n', new[] { box.State, library }
        .SelectMany(top => Directory.EnumerateFileSystemEntries(top, "*", SearchOption.AllDirectories))
        .Where(path => !path.EndsWith("lock", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal)
        .Select(path => Directory.Exists(path) ? path : $"{path} {File.GetLastWriteTimeUtc(path).Ticks} = {File.ReadAllText(path)}"));

    [Theory]
    [InlineData("apply"), InlineData("apply seen"), InlineData("restore"), InlineData("remove")]
    public async Task A_run_that_waited_for_the_move_changes_nothing(string what)
    {
        using var box = new Sandbox { LockWaitMs = 20_000 };
        var original = File.ReadAllText(box.G(WeaponsBank));
        var bank = box.Bank("GunSounds");
        await box.Engine().ApplyAsync([bank], null, Ct);
        var waiting = box.Engine();
        var records = waiting.RecordsVersion;

        var mover = Factory(box);
        Task run;
        string there, moved, rest;
        using (mover.HoldGameFolders(Ct))
        {
            run = what switch
            {
                "apply" => waiting.ApplyAsync([], null, Ct),
                "apply seen" => waiting.ApplyAsync([], records, null, Ct),
                "restore" => waiting.RestoreAllAsync(null, Ct),
                _ => waiting.RemoveModAsync(bank.ModId, null, Ct),
            };
            await Task.Delay(300, Ct);
            Assert.False(run.IsCompleted);
            there = Move(box, mover);
            moved = box.Snapshot();
            rest = Rest(box, there);
        }
        Assert.Contains("Mod 库搬到了别的位置", (await Assert.ThrowsAsync<DeploymentException>(() => run)).Message);
        Assert.Equal(moved, box.Snapshot());
        Assert.False(Directory.Exists(box.Library));
        Assert.Contains("stock weapons bank", rest);
        Assert.Contains("manifest.json", rest);
        Assert.Equal(rest, Rest(box, there));
        Assert.False(box.HasJournal);

        // Also later, until it knows the new place.
        await Assert.ThrowsAsync<DeploymentException>(() => waiting.RestoreAllAsync(null, Ct));
        await Assert.ThrowsAsync<DeploymentException>(() => box.Engine().RestoreAllAsync(null, Ct));
        Assert.Equal(rest, Rest(box, there));
        await mover.Create(box.Install, there).RestoreAllAsync(null, Ct);
        Assert.Equal(original, File.ReadAllText(box.G(WeaponsBank)));
    }

    [Fact]
    public async Task A_move_is_noticed_although_the_note_of_the_one_before_is_in_use()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Bank("GunSounds")], null, Ct);
        var home = box.Library;
        // Moved away and back again earlier.
        Directory.Move(Move(box, Factory(box)), home);
        Factory(box).FollowMovedLibrary(Path.Combine(box.Root, "library 2"), home, copied: false);
        var stale = box.Engine();
        Assert.False(Factory(box).LibraryLeft(home));

        // Another program has it open: it can be read, but neither replaced nor deleted.
        var held = Assert.Single(Directory.GetFiles(box.State, "library-moved*"));
        var fs = NewFs();
        fs.Fail = (_, path) => path == held ? Errors.SharingViolation() : null;
        var there = Move(box, new DeploymentEngineFactory(box.State, fs) { MaxPathLength = box.MaxPath, LockWaitMs = 0 });
        Assert.True(File.Exists(held));
        Assert.True(Factory(box).LibraryLeft(home));
        Assert.Contains("Mod 库搬到了别的位置", (await Assert.ThrowsAsync<DeploymentException>(() => stale.RestoreAllAsync(null, Ct))).Message);
        await Factory(box).Create(box.Install, there).RestoreAllAsync(null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(box.G(WeaponsBank)));

        // Free again, the next move takes it away.
        Directory.Move(there, home);
        Factory(box).FollowMovedLibrary(there, home, copied: false);
        Assert.EndsWith(".4", Assert.Single(Directory.GetFiles(box.State, "library-moved*")));
        Assert.False(Factory(box).LibraryLeft(home));
        Assert.True(Factory(box).LibraryLeft(there));
    }

    [Fact]
    public void The_highest_number_counts_and_an_unfinished_note_does_not()
    {
        using var box = new Sandbox();
        Directory.CreateDirectory(box.State);
        for (var n = 1; n <= 10; n++) File.WriteAllText(Path.Combine(box.State, "library-moved." + n), $"{n}\n{(n == 10 ? box.Library : "/a")}\n/b");
        File.WriteAllText(Path.Combine(box.State, "library-moved.11.tmp"), "half");
        Assert.True(Factory(box).LibraryLeft(box.Library));
        Assert.False(Factory(box).LibraryLeft("/a"));
    }

    [Fact]
    public async Task Without_a_move_a_library_that_is_gone_does_not_stop_a_restore()
    {
        using var box = new Sandbox();
        var pak = box.Pak(1, "MapMod");
        await box.Engine().ApplyAsync([pak], null, Ct);
        var there = Move(box, Factory(box));
        // Moved earlier, and now the drive with the new place is not connected.
        var engine = Factory(box).Create(box.Install, there);
        Directory.Move(there, there + " away");
        await engine.RestoreAllAsync(null, Ct);
        Assert.Empty(engine.ManagedTargets);
        Assert.False(File.Exists(box.G(pak.Target.RelativePath)));
    }

    [Fact]
    public async Task Records_do_not_follow_a_moved_game_while_the_library_moves()
    {
        using var box = new Sandbox();
        await box.Engine().ApplyAsync([box.Bank("GunSounds")], null, Ct);
        var game = box.Install with { RootPath = Path.Combine(box.Root, "game 2") };
        Directory.Move(box.Game, game.RootPath);
        var factory = Factory(box);
        using (factory.HoldGameFolders(Ct))
            Assert.Throws<DeploymentException>(() => Factory(box).TryFollowMovedGame(box.Game, game, box.Library));
        var there = Move(box, factory);
        Assert.Throws<DeploymentException>(() => Factory(box).TryFollowMovedGame(box.Game, game, box.Library));
        Assert.True(Factory(box).TryFollowMovedGame(box.Game, game, there));
        await Factory(box).Create(game, there).RestoreAllAsync(null, Ct);
        Assert.Equal("stock weapons bank", File.ReadAllText(Path.Combine(game.RootPath, WeaponsBank.Replace('/', Path.DirectorySeparatorChar))));
    }
}
