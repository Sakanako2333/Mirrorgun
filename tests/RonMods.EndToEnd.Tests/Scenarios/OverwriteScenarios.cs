namespace RonMods.EndToEnd.Tests;

/// <summary>Players who copy files into the game folder instead of using the manager.</summary>
public sealed class OverwriteScenarios(ITestOutputHelper output)
{
    private const string WeaponsBank = $"{GameFolders.Fmod}/Weapons.bank";
    private static readonly string WeaponsKey = Oracle.KeyOf(TargetRoot.Game, WeaponsBank);

    private static bool SaysModified(World world, string file) => world.State.Environment.Findings.Any(f =>
        f.Kind == EnvironmentFindingKind.GameFilesModified && f.Paths.Any(p => p.Replace('\\', '/').EndsWith("/" + file, StringComparison.Ordinal)));

    [Theory(DisplayName = "坏了的话：玩家把新 pak 直接盖到游戏里的旧 pak 上，点应用也换不回来，或者他的文件没了")]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Pak_copied_over_the_installed_one(bool shared, bool intoTheSameFile)
    {
        await using var world = await World.CreateAsync(scenario: $"overwrite-{shared}-{intoTheSameFile}");
        var mod = await world.ImportAsync("nightvision");
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        if (shared) await world.UpgradeWithSharedPaksAsync();
        var pak = Assert.Single(Directory.GetFiles(world.Sandbox.GameFile(GameFolders.ManagedPaks), "*.pak", SearchOption.AllDirectories));
        var original = world.Sandbox.Archive("nightvision").Entry(".pak").Data;
        var bytes = ModArchiveCatalog.PakBytes("the player's newer download", ModArchiveCatalog.RootMount, [ModArchiveCatalog.FlashlightAsset], 3, null);
        if (!intoTheSameFile) File.Delete(pak);
        FileTools.OverwriteInPlace(pak, bytes, DateTime.UtcNow);

        await world.Manager.RefreshAsync(World.Ct);
        var libraryLost = shared && intoTheSameFile;
        Assert.Equal(!libraryLost, world.SnapshotOwnData().WithContent(original).Any());
        // Applying repairs it from the library. When the library has the player's pak too, that is what the mod is from now on.
        Assert.Null(world.Row(mod).Blocked);
        Assert.True(world.State.Preview.NeedsApply, "The installed pak was overwritten, but the manager shows nothing. " + world.WhatThePlayerSees());
        Assert.False(world.Row(mod).Applied);
        if (libraryLost)
        {
            // One file on disk under two names. Its size is another one than at the import, and nobody judges why.
            await world.ApplyAsync();
            Assert.True(world.Row(mod).Applied);
            Assert.Equal(bytes, File.ReadAllBytes(pak));
            await world.RestoreAsync();
            world.AssertSurvives(bytes, "The pak the player copied over the installed one");
            return;
        }
        await world.ApplyAsync();
        var kept = world.SnapshotOwnData().WithContent(bytes).ToList();
        Assert.True(kept.Any(f => f.Key.Contains("_superseded")), $"The player's pak is not in _superseded; found at: {string.Join(", ", kept.Select(f => f.Key).DefaultIfEmpty("nowhere"))}. {world.WhatThePlayerSees()}");
        Assert.True(world.State.Notices.Any(n => n.Contains(Path.GetFileName(pak))), "Nobody tells the player where their pak went. " + world.WhatThePlayerSees());
        output.WriteLine($"shared={shared} sameFile={intoTheSameFile}: {string.Join(" | ", world.State.Notices)}");
        await world.RestoreAsync();
        world.AssertSurvives(bytes, "The player's pak after the restore");
    }

    [Fact(DisplayName = "坏了的话：被换下来的旧文件在设置里看不到、放不回去，或者没让删就不见了")]
    public async Task What_was_replaced_can_be_put_back_or_deleted()
    {
        await using var world = await World.CreateAsync(scenario: "replaced-files");
        var mod = await world.ImportAsync("nightvision");
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        var pak = Assert.Single(Directory.GetFiles(world.Sandbox.GameFile(GameFolders.ManagedPaks), "*.pak", SearchOption.AllDirectories));
        var players = ModArchiveCatalog.PakBytes("the player's newer download", ModArchiveCatalog.RootMount, [ModArchiveCatalog.FlashlightAsset], 3, null);
        File.Delete(pak);
        FileTools.OverwriteInPlace(pak, players, DateTime.UtcNow);
        await world.Manager.RefreshAsync(World.Ct);
        await world.ApplyAsync();

        await world.RestartAppAsync();
        var kept = Assert.Single(world.State.Superseded);
        Assert.Equal((1, (long)players.Length), (kept.Files.Count, kept.TotalSize));
        // The mod has the place, so its file stays as it is.
        await world.Manager.PutBackSupersededAsync(kept.Id, null, World.Ct);
        Assert.Single(world.State.Superseded);
        Assert.False(File.ReadAllBytes(pak).AsSpan().SequenceEqual(players));

        await world.RestoreAsync();
        await world.Manager.PutBackSupersededAsync(kept.Id, null, World.Ct);
        Assert.Empty(world.State.Superseded);
        Assert.Equal(players, File.ReadAllBytes(pak));

        // From now on it is a file of the player like any other. Set aside, it goes only when they say so.
        await world.Manager.FullResetAsync([Path.GetRelativePath(world.Sandbox.GameFile(""), pak).Replace('\\', '/')], null, World.Ct);
        var aside = Assert.Single(world.State.SetAside);
        await world.RestartAppAsync();
        world.AssertSurvives(players, "The player's pak before anybody asked to delete it");
        await world.Manager.DeleteSetAsideAsync(aside.Id, await world.Manager.ListAddedToSetAsideAsync(aside.Id, World.Ct), World.Ct);
        Assert.Empty(world.State.SetAside);
        Assert.Empty(world.SnapshotOwnData().WithContent(players));
    }

    [Theory(DisplayName = "坏了的话：玩家自己换过枪声，装过 mod 再还原后，他换的文件没了")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Bank_overwritten_before_the_mod(bool beforeTheFirstStart)
    {
        await using var world = await World.CreateAsync(start: !beforeTheFirstStart, scenario: $"bank-before-{beforeTheFirstStart}");
        var players = Content.Bytes(WeaponsBank, "the player's bank", 4);
        FileTools.OverwriteInPlace(world.Sandbox.GameFile(WeaponsBank), players, DateTime.UtcNow);
        world.Rebaseline();
        if (beforeTheFirstStart) await world.StartAppAsync();
        else
        {
            await world.Manager.RefreshAsync(World.Ct);
            Assert.True(SaysModified(world, "Weapons.bank"), "An original file was overwritten, but the manager does not say so. " + world.WhatThePlayerSees());
        }
        await world.EnableAsync(await world.ImportAsync("gunsounds-a"));
        await world.ApplyAsync();
        await world.RestoreAsync();
        if (beforeTheFirstStart) return;
        await world.Manager.RefreshAsync(World.Ct);
        Assert.True(SaysModified(world, "Weapons.bank"), "After the restore the overwritten file is back, but the warning is not.");
    }

    [Theory(DisplayName = "坏了的话：装好 mod 后玩家又手动换了枪声，应用或还原把他的文件弄没了")]
    [InlineData("apply")]
    [InlineData("restore")]
    public async Task Bank_overwritten_after_the_mod(string then)
    {
        await using var world = await World.CreateAsync(scenario: $"bank-after-{then}");
        var mod = await world.ImportAsync("gunsounds-a");
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        var players = Content.Bytes(WeaponsBank, "the player's bank", 4);
        var stock = world.Baseline.Find(WeaponsKey)!.Bytes;
        FileTools.OverwriteInPlace(world.Sandbox.GameFile(WeaponsBank), players, DateTime.UtcNow);
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Single(world.State.Preview.Drifted, d => d.Kind == DriftKind.Changed);
        if (then == "apply")
        {
            await world.ApplyAsync();
            output.WriteLine("notices after apply: " + string.Join(" | ", world.State.Notices));
        }
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        var now = world.Snapshot().Find(WeaponsKey);
        output.WriteLine($"after {then} and restore the game has {now}; notices: {string.Join(" | ", world.State.Notices)}");
        Assert.True(now is not null && (now.SameBytes(stock) || now.SameBytes(players)), $"The game's Weapons.bank is {now?.ToString() ?? "gone"}.");
        world.AssertSurvives(players, "The player's bank");
        world.AssertSurvives(stock, "The game's own bank");
        if (now!.SameBytes(stock)) return;
        // "All mods removed", yet the sound is not the original one: the player has to hear about it, now and after a restart.
        await world.Manager.RefreshAsync(World.Ct);
        Assert.True(SaysModified(world, "Weapons.bank"), "All mods are removed, the bank is still the player's, and the manager does not say so. " + world.WhatThePlayerSees());
        await world.RestartAppAsync();
        Assert.True(SaysModified(world, "Weapons.bank"), "After a restart the manager no longer says that the bank is not the original.");
    }

    [Fact(DisplayName = "坏了的话：玩家手动换了原文件没人提醒，或者点了“没问题”还一直提醒")]
    public async Task Stock_file_overwritten_without_any_mod()
    {
        await using var world = await World.CreateAsync();
        Assert.False(SaysModified(world, "Weapons.bank"));
        var pak = $"{GameFolders.Paks}/pakchunk0-Windows.pak";
        FileTools.OverwriteInPlace(world.Sandbox.GameFile(WeaponsBank), Content.Bytes(WeaponsBank, "the player's bank", 4), DateTime.UtcNow);
        FileTools.OverwriteInPlace(world.Sandbox.GameFile(pak), ModArchiveCatalog.PakBytes("the player's pak", ModArchiveCatalog.RootMount, [ModArchiveCatalog.HudAsset], 4, null), DateTime.UtcNow);
        world.Rebaseline();
        await world.RestartAppAsync();
        Assert.True(SaysModified(world, "Weapons.bank") && SaysModified(world, "pakchunk0-Windows.pak"), "Overwritten original files are not reported. " + world.WhatThePlayerSees());
        await world.Manager.AcceptGameFilesAsync();
        Assert.DoesNotContain(world.State.Environment.Findings, f => f.Kind == EnvironmentFindingKind.GameFilesModified);
        await world.RestartAppAsync();
        await world.Manager.RefreshAsync(World.Ct);
        Assert.DoesNotContain(world.State.Environment.Findings, f => f.Kind == EnvironmentFindingKind.GameFilesModified);
        world.AssertPristine("looking and accepting");

        // Installing and removing a mod on top must not wake the warning up again.
        await world.EnableAsync(await world.ImportAsync("gunsounds-a"));
        await world.ApplyAsync();
        await world.RestoreAsync();
        await world.RestartAppAsync();
        Assert.DoesNotContain(world.State.Environment.Findings, f => f.Kind == EnvironmentFindingKind.GameFilesModified);
    }

    [Fact(DisplayName = "坏了的话：以前开着“省空间”的人升级后，pak 还和 mod 库共用一个文件，或者库里的文件被弄坏")]
    public async Task Paks_shared_by_1_2_0_get_a_copy_of_their_own()
    {
        await using var world = await World.CreateAsync();
        var mods = await LibraryScenarios.InstallMix(world);
        var library = TreeSnapshot.Capture(("mods", Path.Combine(world.State.LibraryRoot, "mods")));
        var installed = world.Snapshot();
        await world.UpgradeWithSharedPaksAsync();
        Assert.NotEmpty(SharedPaks.In(world));
        // Nothing happens before the player applies, and until then all of it works.
        world.AssertUnchangedSince(installed, "the update of the program");
        Assert.True(world.State.PendingChanges > 0);
        Assert.Empty(world.State.Preview.Drifted);
        Assert.All(world.State.Mods, m => Assert.Null(m.Blocked));
        await world.ApplyAsync();
        Assert.Empty(SharedPaks.In(world));
        world.AssertUnchangedSince(installed, "the copies");
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);

        // Taken out before anything was applied.
        await world.UpgradeWithSharedPaksAsync();
        await world.RemoveAsync(mods[1]);
        await world.RestoreAsync();
        var now = TreeSnapshot.Capture(("mods", Path.Combine(world.State.LibraryRoot, "mods")));
        Assert.All(now.DifferencesFrom(library), d => Assert.Contains(mods[1].FolderName, d));
        Assert.Contains("\"keepSeparateCopies\": false", File.ReadAllText(Path.Combine(world.Sandbox.DataRoot, "settings.json")));
        world.AssertNothingElseWasTouched();
    }

    [Theory(DisplayName = "坏了的话：地图玩过一次以后，mod 永远显示“未应用”，或每次应用都重复同一个警告")]
    [InlineData("apply")]
    [InlineData("launch")]
    [InlineData("restart")]
    public async Task The_game_rewrites_the_map_cache(string between)
    {
        await using var world = await World.CreateAsync(scenario: "worldgen-" + between);
        var map = await world.ImportAsync("map");
        var other = await world.ImportAsync("flashlight", InstallScenarios.AllOptions);
        await world.EnableAsync(map);
        await world.DisableAsync(other);
        await world.ApplyAsync();
        const string cache = $"{GameFolders.SaveGames}/Forest_House_WorldGen_155543.sav";
        var key = Oracle.KeyOf(TargetRoot.LocalAppData, cache);
        var problems = new List<string>();
        for (var played = 1; played <= 3; played++)
        {
            var bytes = Content.Bytes(cache, $"written by the game, session {played}", played, 5000 + played);
            FileTools.OverwriteInPlace(world.Sandbox.SaveFile(cache), bytes, DateTime.UtcNow);
            if (between == "restart") await world.RestartAppAsync();
            else await world.Manager.RefreshAsync(World.Ct);
            Look($"session {played}, after coming back");
            for (var press = 1; press <= 2; press++)
            {
                if (between == "launch") await World.Within(world.Manager.ApplyAndLaunchAsync(null, World.Ct), "ApplyAndLaunchAsync");
                else await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
                Look($"session {played}, after apply {press}");
            }
            void Look(string when)
            {
                var state = world.State;
                var line = $"{when}: applied {world.Row(map).Applied}, pending {state.PendingChanges}, drifted {state.Preview.Drifted.Count}, needs apply {state.Preview.NeedsApply}, notices [{string.Join(" | ", state.Notices)}]";
                output.WriteLine(line);
                if (world.Snapshot().Find(key)?.SameBytes(bytes) != true) problems.Add($"{when}: the cache the game wrote was changed to {world.Snapshot().Find(key)?.ToString() ?? "nothing"}");
                // The first rewrite may show once and is settled by one apply; from then on the map is an ordinary installed mod.
                if (played == 1 && !when.EndsWith("apply 2", StringComparison.Ordinal)) return;
                if (!world.Row(map).Applied || state.Preview.NeedsApply || state.Notices.Any(n => n.Contains("WorldGen"))) problems.Add(line);
            }
        }
        // Another mod must still go in and out normally, and the cache of the game stays when the map is switched off.
        await world.EnableAsync(other);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        var last = world.Snapshot().Find(key);
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        output.WriteLine($"after restore: cache is {world.Snapshot().Find(key)?.ToString() ?? "gone"}, notices [{string.Join(" | ", world.State.Notices)}]");
        if (last is null || world.Snapshot().Find(key)?.SameBytes(last.Bytes) != true) problems.Add("restore changed or removed the cache the game had written");
        world.AssertPlayerFilesUntouched("playing the map");
        var game = world.Snapshot().DifferencesFrom(world.Baseline).Where(d => !d.Contains("_WorldGen_")).ToList();
        problems.AddRange(game);
        Assert.True(problems.Count == 0, TreeSnapshot.Format(problems));
    }
}
