using System.Text;
using System.Text.Json.Nodes;
using static RonMods.EndToEnd.Tests.PartScenarios;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// Files of an installed mod cannot be taken out of the game or replaced, because it is not allowed. The mod stays as it is, ticked, with a
/// notice, and everything else is done. The folder without write access is the Mac's way to get there; the engine's own tests do without.
/// </summary>
public sealed class LeftInScenarios
{
    private static bool OnlyOnAMac => !OperatingSystem.IsWindows();

    /// <summary>Paks, and more files by their place.</summary>
    private static ModArchive Mod(string name, int id, string version, params (string Path, string Content)[] more) => new(name, $"{name}-{id}-{version}-1797480690.zip", "",
        [new ArchiveEntry($"{name}_P.pak", ModArchiveCatalog.PakBytes(name + version, ModArchiveCatalog.RootMount, [ModArchiveCatalog.FlashlightAsset], 11, null), FileKind.Pak, Place.ManagedPak),
         .. more.Select(f => new ArchiveEntry(f.Path, Encoding.UTF8.GetBytes(f.Content), FileKind.Unknown, Place.GameFile))]);

    private static async Task<(ModPackage First, ModPackage Stuck, ModPackage Last)> SetUpAsync(World world, params (string Path, string Content)[] more)
    {
        var mods = (await DropAsync(world, Mod("First", 1, "1-0"), trust: true), await DropAsync(world, Mod("Stuck", 2, "1-0", more), trust: true), await DropAsync(world, Mod("Last", 3, "1-0"), trust: true));
        await world.EnableAsync(mods.Item1, mods.Item2, mods.Item3);
        await world.OrderLastAsync(mods.Item1, mods.Item2, mods.Item3);
        await ApplyAsync(world);
        return mods;
    }

    private static string Paks(World world) => world.Sandbox.GameFile(GameFolders.ManagedPaks);
    /// <summary>The numbered folder of a mod, null when it is not in the game.</summary>
    private static string? FolderOf(World world, ModPackage mod) => Directory.GetDirectories(Paks(world)).Select(d => Path.GetFileName(d)!).SingleOrDefault(d => d[5..] == mod.FolderName);
    private static void AssertNumbersDiffer(World world) => Assert.Equal(Directory.GetDirectories(Paks(world)).Length, Directory.GetDirectories(Paks(world)).Select(d => Path.GetFileName(d)![..4]).Distinct().Count());

    /// <summary>Nobody may move or replace the pak of this mod while this is in use.</summary>
    private static Locked Lock(World world, ModPackage mod) => new(Path.Combine(Paks(world), FolderOf(world, mod)!));

    private sealed class Locked : IDisposable
    {
        private readonly string _folder;
        private readonly UnixFileMode _mode;

        public Locked(string folder)
        {
            _folder = folder;
            if (OperatingSystem.IsWindows()) return;
            _mode = File.GetUnixFileMode(folder);
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        public void Dispose()
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_folder, _mode);
        }
    }

    /// <summary>As the game has it: ticked, in its old place in the order, and nothing waits.</summary>
    private static void AssertStays(World world, ModPackage mod, IReadOnlyList<Guid> order)
    {
        Assert.True(world.Row(mod) is { Enabled: true, Applied: true, Blocked: null }, world.WhatThePlayerSees());
        Assert.False(world.State.Preview.NeedsApply, world.WhatThePlayerSees());
        Assert.Equal(order, world.State.ActiveProfile.Order);
    }

    [Theory(DisplayName = "坏了的话：停用一个移不走的 mod，别的改动也全都没做，或者列表写着已停用、其实还在游戏里")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Switched_off_but_stuck(bool launch)
    {
        if (!OnlyOnAMac) return;
        await using var world = await World.CreateAsync(scenario: $"stuck-off-{launch}");
        var (first, stuck, last) = await SetUpAsync(world);
        var order = world.State.ActiveProfile.Order;
        var folder = FolderOf(world, stuck)!;
        await world.DisableAsync(first, stuck);
        using (Lock(world, stuck))
        {
            if (launch)
            {
                var error = await Assert.ThrowsAsync<ModsLeftOutException>(() => world.Manager.ApplyAndLaunchAsync(world.State, null, World.Ct));
                Assert.Contains("没能停用“Stuck”", Assert.Single(error.Kept));
                Assert.Empty(error.Mods);
                Assert.Equal(0, world.App.Locator.Launches);
            }
            else await ApplyAsync(world);
            Assert.Equal([stuck.Id], world.State.KeptInGame);
            var said = Assert.Single(world.State.Notices, n => n.Contains("“Stuck”"));
            Assert.Contains("Stuck_P.pak", said);
            Assert.Contains("权限", said);
            Assert.Contains("再取消勾选", said);
            // The first one is gone; the last one keeps behind the one that stays.
            Assert.Equal((null, folder, "0003-" + last.FolderName), (FolderOf(world, first), FolderOf(world, stuck), FolderOf(world, last)));
            AssertStays(world, stuck, order);
            Assert.False(world.Row(first).Enabled);
            await world.RestartAppAsync();
            AssertStays(world, stuck, order);
            Assert.Empty(world.State.KeptInGame);
            // The same again, and nothing else to do this time.
            await world.DisableAsync(stuck);
            Assert.True(world.State.Preview.NeedsApply);
            await ApplyAsync(world);
            AssertStays(world, stuck, order);
        }
        await world.DisableAsync(stuck);
        await ApplyAsync(world);
        Assert.Equal((null, "0001-" + last.FolderName), (FolderOf(world, stuck), FolderOf(world, last)));
        Assert.True(world.Row(stuck) is { Enabled: false, Applied: true });
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：更新一个换不掉的 mod，新旧文件混在一起，或者没说游戏里还是旧版")]
    public async Task Updated_but_stuck()
    {
        if (!OnlyOnAMac) return;
        await using var world = await World.CreateAsync();
        const string sound = GameFolders.Fmod + "/Weapons.bank";
        var (first, stuck, last) = await SetUpAsync(world, (sound, "sound 1"));
        var pak = Path.Combine(Paks(world), FolderOf(world, stuck)!, "Stuck_P.pak");
        var old = File.ReadAllBytes(pak);
        await DropAsync(world, Mod("Stuck", 2, "2-0", (sound, "sound 2")), trust: true);
        await world.DisableAsync(first);
        using (Lock(world, stuck))
        {
            await ApplyAsync(world);
            Assert.Equal((null, "0003-" + last.FolderName), (FolderOf(world, first), FolderOf(world, last)));
            Assert.Equal(old, File.ReadAllBytes(pak));
            Assert.Equal("sound 1", Read(world, sound));
            Assert.True(world.Row(stuck) is { Enabled: true, Applied: false, Blocked: null }, $"{world.Row(stuck).Applied} {world.Row(stuck).Blocked} {world.WhatThePlayerSees()}");
            Assert.True(world.State.Preview.NeedsApply);
            Assert.Contains(world.State.Notices, n => n.Contains("没能换掉“Stuck”") && n.Contains("Stuck_P.pak") && n.Contains("原来的那一份"));
            await world.RestartAppAsync();
            Assert.True(world.Row(stuck) is { Enabled: true, Applied: false } && world.State.Preview.NeedsApply);
        }
        await ApplyAsync(world);
        Assert.NotEqual(old, File.ReadAllBytes(pak));
        Assert.Equal("sound 2", Read(world, sound));
        Assert.True(world.Row(stuck).Applied && !world.State.Preview.NeedsApply);
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：移除移不走的 mod 后，库里没了、游戏里还在，再也取不出来；或者别的也没移除")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removed_but_stuck(bool enabled)
    {
        if (!OnlyOnAMac) return;
        await using var world = await World.CreateAsync(scenario: $"stuck-removed-{enabled}");
        const string mine = "speed=mine";
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var (first, stuck, last) = await SetUpAsync(world, ("Mods/Foo/Scripts/main.lua", "main"), ("Mods/Foo/settings.txt", "speed=1"));
        Write(world, Mods + "Foo/settings.txt", mine);
        var order = world.State.ActiveProfile.Order;
        // Switched off, but not applied yet.
        if (!enabled) await world.DisableAsync(stuck);
        using (Lock(world, stuck))
        {
            var failed = new List<string>();
            foreach (var mod in new[] { first, stuck, last })
                try { await world.Manager.RemoveModAsync(mod.Id, World.Ct); }
                catch (ManagerException e) { failed.Add(e.Message); }
            Assert.Contains("没能移除“Stuck”", Assert.Single(failed));
            Assert.Contains("Stuck_P.pak", failed[0]);
            Assert.Equal(stuck.Id, Assert.Single(world.State.Mods).Mod.Id);
            Assert.True(world.Row(stuck).Enabled);
            Assert.Equal((mine, "main"), (Read(world, Mods + "Foo/settings.txt"), Read(world, Mods + "Foo/Scripts/main.lua")));
            Assert.True(File.Exists(Path.Combine(world.Sandbox.LibraryRoot, "mods", stuck.FolderName, "Stuck_P.pak")));
            Assert.Equal(order.Where(id => id == stuck.Id), world.State.ActiveProfile.Order);
        }
        await World.Within(world.Manager.RemoveModAsync(stuck.Id, World.Ct), "RemoveModAsync");
        Assert.Empty(world.State.Mods);
        Assert.Empty(Everywhere(world, mine));
        await ApplyAsync(world);
        world.AssertPristine("after everything was removed");
    }

    [Fact(DisplayName = "坏了的话：别的 mod 要用移不走的文件占着的位置，两份混在一起，或者没说为什么没装上")]
    public async Task Another_mod_needs_the_place_of_one_that_is_stuck()
    {
        if (!OnlyOnAMac) return;
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var (_, stuck, _) = await SetUpAsync(world, ("Mods/Foo/Scripts/main.lua", "of Stuck"));
        var order = world.State.ActiveProfile.Order;
        var other = await DropAsync(world, Mod("Other", 4, "1-0", ("Mods/Foo/Scripts/main.lua", "of Other"), ("Mods/Foo/Scripts/more.lua", "more")), trust: true);
        var plain = await DropAsync(world, Mod("Plain", 5, "1-0"), trust: true);
        await world.DisableAsync(stuck);
        await world.EnableAsync(other, plain);
        void AssertOnlyOtherWaits()
        {
            Assert.True(world.Row(stuck) is { Enabled: true, Applied: true, Blocked: null }, world.WhatThePlayerSees());
            Assert.True(world.Row(plain).Applied && FolderOf(world, plain) is not null);
            Assert.Equal((BlockReason.Conflict, true), (world.Row(other).Blocked?.Reason, world.Row(other).Blocked?.Message.Contains("“Stuck”的文件移不走")));
            Assert.Null(FolderOf(world, other));
            Assert.Equal(("of Stuck", null), (Read(world, Mods + "Foo/Scripts/main.lua"), Read(world, Mods + "Foo/Scripts/more.lua")));
            Assert.False(world.State.Preview.NeedsApply, world.WhatThePlayerSees());
        }
        using (Lock(world, stuck))
        {
            await ApplyAsync(world);
            Assert.Contains(world.State.Notices, n => n.StartsWith("“Other”这次没有装") && n.Contains("Foo"));
            AssertOnlyOtherWaits();
            AssertNumbersDiffer(world);
            await world.RestartAppAsync();
            AssertOnlyOtherWaits();
        }
        // As the notice says.
        await world.DisableAsync(stuck);
        await ApplyAsync(world);
        Assert.Equal(("of Other", "more"), (Read(world, Mods + "Foo/Scripts/main.lua"), Read(world, Mods + "Foo/Scripts/more.lua")));
        Assert.True(world.Row(other) is { Applied: true, Blocked: null });
        Assert.Equal(order, world.State.ActiveProfile.Order.Take(order.Count));
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：和移不走的 mod 用同一个声音文件时没有拦下，或者文件一模一样也不让装")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_sound_in_the_place_of_one_that_is_stuck(bool same)
    {
        if (!OnlyOnAMac) return;
        await using var world = await World.CreateAsync(scenario: $"stuck-sound-{same}");
        const string sound = GameFolders.Fmod + "/Weapons.bank";
        var (_, stuck, _) = await SetUpAsync(world, (sound, "sound of Stuck"));
        var other = await DropAsync(world, Mod("Other", 4, "1-0", (sound, same ? "sound of Stuck" : "sound of Other")));
        await world.DisableAsync(stuck);
        await world.EnableAsync(other);
        using (Lock(world, stuck)) await ApplyAsync(world);
        Assert.Equal("sound of Stuck", Read(world, sound));
        Assert.Equal((same, same ? null : BlockReason.Conflict), (world.Row(other).Applied, world.Row(other).Blocked?.Reason));
        Assert.Equal(same, FolderOf(world, other) is not null);
        AssertStays(world, stuck, world.State.ActiveProfile.Order);
        await world.DisableAsync(stuck);
        await ApplyAsync(world);
        Assert.Equal(same ? "sound of Stuck" : "sound of Other", Read(world, sound));
        Assert.True(world.Row(other) is { Applied: true, Blocked: null } && world.Row(stuck) is { Enabled: false, Applied: true });
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：整组停用时有一个移不走，整组都没停用，或者分组的方框和实际不一样")]
    public async Task Of_a_group_only_the_stuck_one_is_ticked_again()
    {
        if (!OnlyOnAMac) return;
        await using var world = await World.CreateAsync();
        var (first, stuck, last) = await SetUpAsync(world);
        var group = await world.Manager.CreateGroupAsync("night", [first.Id, stuck.Id, last.Id]);
        await world.Manager.SetGroupEnabledAsync(group.Id, false);
        using (Lock(world, stuck)) await ApplyAsync(world);
        var row = Assert.Single(world.State.Groups);
        Assert.Equal((GroupSwitch.Partial, 1), (row.Switch, row.EnabledCount));
        Assert.Equal((false, true, false), (world.Row(first).Enabled, world.Row(stuck).Enabled, world.Row(last).Enabled));
        Assert.Equal((null, null), (FolderOf(world, first), FolderOf(world, last)));
        await world.Manager.SetGroupEnabledAsync(group.Id, false);
        await ApplyAsync(world);
        Assert.Equal(GroupSwitch.Off, Assert.Single(world.State.Groups).Switch);
        world.AssertPristine("after the group was switched off");
    }

    [Fact(DisplayName = "坏了的话：换方案后移不走的 mod 还在游戏里，新方案却没勾，或者把原来的方案也改了")]
    public async Task In_another_profile_the_stuck_one_is_ticked_as_well()
    {
        if (!OnlyOnAMac) return;
        await using var world = await World.CreateAsync();
        var (first, stuck, last) = await SetUpAsync(world);
        var before = world.State.ActiveProfile;
        var other = await world.Manager.CreateProfileAsync("other", copyCurrent: true);
        await world.Manager.SwitchProfileAsync(other.Id);
        await world.DisableAsync(first, stuck);
        var order = world.State.ActiveProfile.Order;
        using (Lock(world, stuck)) await ApplyAsync(world);
        AssertStays(world, stuck, order);
        Assert.Contains(world.State.Notices, n => n.Contains("没能停用“Stuck”"));
        Assert.False(world.Row(first).Enabled);
        var old = world.State.Profiles.Single(p => p.Id == before.Id);
        Assert.True(old.Enabled.SetEquals(before.Enabled) && old.Order.SequenceEqual(before.Order));
        // Not applied yet, so nothing says what this profile will find.
        await world.Manager.SwitchProfileAsync(before.Id);
        await world.RestartAppAsync();
        Assert.True(world.State.ActiveProfile.Enabled.SetEquals(before.Enabled));
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：“移除所有 mod”或“还原成原版”碰到一个移不走的，别的也都留在游戏里，或者没列出来")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Taking_everything_out_leaves_only_the_stuck_one(bool fullReset)
    {
        if (!OnlyOnAMac) return;
        await using var world = await World.CreateAsync(scenario: $"stuck-all-{fullReset}");
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var (first, stuck, last) = await SetUpAsync(world, ("Mods/Foo/Scripts/main.lua", "main"));
        var intro = await world.ImportAsync("intro");
        await world.EnableAsync(intro);
        await ApplyAsync(world);
        var before = world.State.ActiveProfile;
        using (Lock(world, stuck))
        {
            if (fullReset)
            {
                var result = await world.Manager.FullResetAsync([], null, World.Ct);
                Assert.True(result.SteamStarted);
                Assert.Contains(result.Warnings, w => w.Contains("没能取出“Stuck”"));
            }
            else await world.Manager.RestoreAllAsync(null, World.Ct);
        }
        Assert.Contains(world.State.Notices, n => n.Contains("没能取出“Stuck”") && n.Contains("Stuck_P.pak"));
        Assert.Contains(stuck.Id, world.State.KeptInGame);
        Assert.Equal((null, null), (FolderOf(world, first), FolderOf(world, last)));
        var movie = $"{GameFolders.Movies}/ReadyOrNot_StartupMovie.mp4";
        Assert.Equal(world.Baseline.Find(Oracle.KeyOf(InstallTarget.Create(TargetRoot.Game, movie)))!.Bytes, File.ReadAllBytes(world.Sandbox.GameFile(movie)));
        // UE4SS stays with the script that needs it, so what is ticked is what works.
        Assert.True(world.OnVanilla);
        Assert.Equal([stuck.Id], world.State.ActiveProfile.Enabled);
        Assert.True(world.Row(stuck) is { Applied: true, Blocked: null } && !world.State.Preview.NeedsApply, world.WhatThePlayerSees());
        Assert.True(world.State.Profiles.Single(p => p.Id == before.Id).Enabled.SetEquals(before.Enabled));

        await world.Manager.RestoreAllAsync(null, World.Ct);
        world.AssertPristine("once it can be moved");
    }

    [Fact(DisplayName = "坏了的话：UE4SS 自己的文件移不走时，脚本 mod 也停用不了，或者没说是 UE4SS")]
    public async Task UE4SS_itself_is_stuck()
    {
        if (!OnlyOnAMac) return;
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var (first, script, last) = await SetUpAsync(world, ("Mods/Foo/Scripts/main.lua", "main"));
        await world.DisableAsync(first, script);
        var dll = world.Sandbox.GameFile(Ue4ssPaths.Root(Ue4ssLayout.New) + "/UE4SS.dll");
        using (new Locked(Path.GetDirectoryName(dll)!))
        {
            await ApplyAsync(world);
            Assert.True(File.Exists(dll));
            Assert.Equal((null, null, null), (FolderOf(world, first), FolderOf(world, script), Read(world, Mods + "Foo/Scripts/main.lua")));
            Assert.False(world.Row(script).Enabled);
            Assert.Contains(world.State.Notices, n => n.StartsWith("UE4SS 没有动：") && n.Contains("ue4ss"));
            // There is no tick for it, so it goes on waiting.
            Assert.True(world.State.Preview.NeedsApply && world.Row(last).Applied);
        }
        await ApplyAsync(world);
        Assert.False(File.Exists(dll) || world.State.Preview.NeedsApply);
        await world.RestoreAsync();
    }

    /// <summary>The records in the game folder's state and the profile are two files. What is in the first counts.</summary>
    [Fact(DisplayName = "坏了的话：程序在恢复勾选之前断掉，移不走的 mod 之后一直显示已停用；或者以后自己又勾上")]
    public async Task Stopped_before_the_tick_it_is_put_back_with_the_next_start_and_only_once()
    {
        if (!OnlyOnAMac) return;
        await using var world = await World.CreateAsync();
        var (_, stuck, _) = await SetUpAsync(world);
        await world.DisableAsync(stuck);
        var profiles = Path.Combine(world.Sandbox.DataRoot, "profiles.json");
        var before = File.ReadAllText(profiles);
        using (Lock(world, stuck)) await ApplyAsync(world);
        Assert.True(world.Row(stuck).Enabled);
        await world.CloseAppAsync();
        File.WriteAllText(profiles, before);
        await world.OpenAppAsync();
        Assert.True(world.Row(stuck) is { Enabled: true, Applied: true }, world.WhatThePlayerSees());
        Assert.Contains(world.State.Notices, n => n.Contains("上次没能停用“Stuck”"));
        // From now on the player's word counts.
        await world.DisableAsync(stuck);
        await world.RestartAppAsync();
        Assert.True(world.Row(stuck) is { Enabled: false, Applied: false });
        await ApplyAsync(world);
        Assert.Null(FolderOf(world, stuck));
        await world.RestoreAsync();
    }
}
