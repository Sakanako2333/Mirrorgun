namespace RonMods.EndToEnd.Tests;

/// <summary>The player and Steam change files behind the manager's back.</summary>
public sealed class OutsideChangesScenarios
{
    private const string WeaponsBank = $"{GameFolders.Fmod}/Weapons.bank";
    private static readonly string WeaponsKey = Oracle.KeyOf(TargetRoot.Game, WeaponsBank);

    [Theory(DisplayName = "坏了的话：Steam 更新后，旧版原文件盖掉了新版，游戏可能崩溃")]
    [InlineData("restore", false)]
    [InlineData("restore", true)]
    [InlineData("apply", false)]
    [InlineData("apply", true)]
    [InlineData("disable", false)]
    [InlineData("disable", true)]
    [InlineData("remove", false)]
    [InlineData("remove", true)]
    public async Task Newer_original_survives_a_game_update(string then, bool appWasOpen)
    {
        await using var world = await World.CreateAsync(scenario: $"steam-{then}-{appWasOpen}");
        var mod = await world.ImportAsync("gunsounds-a");
        var pak = await world.ImportAsync("flashlight", InstallScenarios.AllOptions);
        await world.EnableAsync(mod, pak);
        await world.ApplyAsync();

        if (!appWasOpen) await world.CloseAppAsync();
        var newer = world.Sandbox.SteamUpdates("17000001", WeaponsBank, $"{GameFolders.Paks}/pakchunk0-Windows.pak");
        foreach (var (relative, bytes) in newer) world.RebaselineFile(Oracle.KeyOf(TargetRoot.Game, relative), bytes);
        if (appWasOpen) await world.Manager.RefreshAsync(World.Ct);
        else await world.StartAppAsync();

        Assert.Equal("17000001", world.State.Game!.BuildId);
        Assert.True(world.State.Preview.Drifted.Any(d => d.Target.RelativePath.EndsWith("Weapons.bank", StringComparison.Ordinal)) || world.State.PendingChanges > 0,
            "Steam replaced the installed bank, but the manager shows nothing.");
        switch (then)
        {
            case "apply":
                await world.ApplyAsync();
                break;
            case "disable":
                await world.DisableAsync(mod);
                await world.ApplyAsync();
                Assert.True(world.Snapshot().Find(WeaponsKey)?.SameBytes(newer[WeaponsBank]) == true, "The bank from the game update is not in place after switching the mod off.");
                break;
            case "remove":
                await world.Manager.RemoveModAsync(mod.Id, World.Ct);
                Assert.True(world.Snapshot().Find(WeaponsKey)?.SameBytes(newer[WeaponsBank]) == true, "The bank from the game update is not in place after removing the mod.");
                break;
        }
        world.AssertSurvives(newer[WeaponsBank], "The new original from the game update");
        await world.RestoreAsync();
        await world.RestartAppAsync();
        world.AssertPristine("after a restart");
    }

    [Fact(DisplayName = "坏了的话：新版原文件和 mod 文件恰好一样大时，更新没被发现，还原时丢掉新版")]
    public async Task Newer_original_of_the_same_size_survives()
    {
        await using var world = await World.CreateAsync();
        var mod = await world.ImportAsync("gunsounds-a");
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        var newer = Content.Bytes(WeaponsBank, "steam same size", 1, world.Sandbox.Archive("gunsounds-a").Entry("Weapons.bank").Data.Length);
        FileTools.OverwriteInPlace(world.Sandbox.GameFile(WeaponsBank), newer, DateTime.UtcNow);
        world.RebaselineFile(WeaponsKey, newer);
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Single(world.State.Preview.Drifted, d => d.Kind == DriftKind.Changed);
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：先还原、再更新游戏、再装回 mod，之后还原成了旧版本文件")]
    public async Task Backup_is_taken_again_after_an_update()
    {
        await using var world = await World.CreateAsync();
        var mod = await world.ImportAsync("gunsounds-a");
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.Sandbox.SteamUpdates("17000001", WeaponsBank);
        world.Rebaseline();
        await world.Manager.RefreshAsync(World.Ct);
        await world.BackToModsAsync();
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：玩家自己放进游戏的文件被管理器删掉")]
    public async Task Files_added_by_the_player_stay()
    {
        await using var world = await World.CreateAsync();
        var mods = await LibraryScenarios.InstallMix(world);
        var ordered = Directory.GetDirectories(world.Sandbox.GameFile(GameFolders.ManagedPaks))[0];
        string[] added =
        [
            Path.GetRelativePath(world.Sandbox.GameRoot, Path.Combine(ordered, "players-own.pak")).Replace('\\', '/'),
            $"{GameFolders.ManagedPaks}/another.pak",
            $"{GameFolders.VoiceMod}/SWATJudge/players_own.ogg",
            $"{GameFolders.Movies}/players_own.mp4",
        ];
        foreach (var relative in added)
        {
            var bytes = Content.Bytes(relative, "added by the player " + relative, 5);
            FileTools.Write(world.Sandbox.GameFile(relative), bytes);
        }
        void AllThere(string when)
        {
            foreach (var relative in added)
                Assert.True(File.Exists(world.Sandbox.GameFile(relative)) && File.ReadAllBytes(world.Sandbox.GameFile(relative)).AsSpan().SequenceEqual(Content.Bytes(relative, "added by the player " + relative, 5)),
                    $"{relative}, which the player added, is gone or changed after {when}.");
        }

        await world.Manager.RefreshAsync(World.Ct);
        await world.OrderLastAsync([.. mods.Reverse()]);
        await world.Manager.ApplyAsync(null, World.Ct);
        AllThere("a new order and apply");
        await world.Manager.RemoveModAsync(mods[0].Id, World.Ct);
        AllThere("removing a mod");
        foreach (var relative in added) world.RebaselineFile(Oracle.KeyOf(TargetRoot.Game, relative), File.ReadAllBytes(world.Sandbox.GameFile(relative)));
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        AllThere("restore");
        var differences = world.Snapshot().DifferencesFrom(world.Baseline, compareFolders: false);
        Assert.True(differences.Count == 0, TreeSnapshot.Format(differences));
    }

    [Theory(DisplayName = "坏了的话：玩家改过的文件被直接盖掉，找不回来")]
    [InlineData("restore")]
    [InlineData("apply")]
    [InlineData("disable")]
    [InlineData("remove")]
    public async Task An_installed_file_the_player_replaced_is_kept(string then)
    {
        await using var world = await World.CreateAsync(scenario: "edited-" + then);
        var voice = await world.ImportAsync("voice-judge");
        var bank = await world.ImportAsync("gunsounds-a");
        await world.EnableAsync(voice, bank);
        await world.ApplyAsync();
        var edited = new[] { $"{GameFolders.VoiceMod}/SWATJudge/arrest_003.ogg", WeaponsBank }
            .Select(path => (Path: path, Bytes: Content.Bytes(path, "edited by the player " + path, 9))).ToArray();
        foreach (var (path, bytes) in edited)
        {
            // A new file under the old name, as an editor or a drag from Explorer onto a deleted file leaves it.
            File.Delete(world.Sandbox.GameFile(path));
            FileTools.Write(world.Sandbox.GameFile(path), bytes);
        }
        var original = world.Baseline.Find(WeaponsKey)!.Bytes;
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Equal(2, world.State.Preview.Drifted.Count(d => d.Kind == DriftKind.Changed));
        switch (then)
        {
            case "restore": await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync"); break;
            case "apply": await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync"); break;
            case "disable":
                await world.DisableAsync(voice, bank);
                await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
                break;
            case "remove":
                await world.Manager.RemoveModAsync(voice.Id, World.Ct);
                await world.Manager.RemoveModAsync(bank.Id, World.Ct);
                break;
        }
        foreach (var (path, bytes) in edited) world.AssertSurvives(bytes, $"The player's version of {path}");
        world.AssertSurvives(original, "The game's own Weapons.bank");
        world.AssertPlayerFilesUntouched(then);
    }

    [Fact(DisplayName = "坏了的话：玩家误删了已安装的文件，重新应用也补不回来")]
    public async Task Deleted_files_are_noticed_and_put_back()
    {
        await using var world = await World.CreateAsync();
        await LibraryScenarios.InstallMix(world);
        var pak = Directory.GetFiles(world.Sandbox.GameFile(GameFolders.ManagedPaks), "*.pak", SearchOption.AllDirectories)[0];
        string[] deleted = [pak, world.Sandbox.GameFile(WeaponsBank), world.Sandbox.GameFile($"{GameFolders.VoiceMod}/TOC/TOCPort_1.ogg")];
        foreach (var path in deleted) File.Delete(path);
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Equal(3, world.State.Preview.Drifted.Count(d => d.Kind == DriftKind.Missing));
        await world.ApplyAsync();
        Assert.Empty(world.State.Preview.Drifted);

        // And once more with a restore instead: the originals must come back although our copies are gone.
        foreach (var path in deleted) File.Delete(path);
        await world.RestoreAsync();
    }
}
