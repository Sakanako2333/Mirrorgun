using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>Mods whose authors changed the settings of the UE4SS they bring along. What World checks after every apply includes whose settings are in the game.</summary>
public sealed class Ue4ssSettingsScenarios
{
    private const string FileName = "UE4SS-settings.ini";

    /// <param name="settings">Null: brings UE4SS without settings of its own.</param>
    private static ModArchive Mod(string name, int number, string? settings, Ue4ssLayout layout = Ue4ssLayout.New, string top = "ReadyOrNot/Binaries/Win64/")
    {
        var builder = new ModArchiveCatalog.Builder("settings-" + name, number);
        var root = top + (layout == Ue4ssLayout.New ? "ue4ss/" : "");
        List<ArchiveEntry> entries =
        [
            builder.Script($"{root}Mods/{name}/Scripts/main.lua"), builder.Script($"{root}Mods/{name}/enabled.txt"),
            builder.Ignored(top + "dwmapi.dll", FileKind.Ue4ssCore), builder.Ignored(root + "UE4SS.dll", FileKind.Ue4ssCore),
        ];
        if (settings is not null) entries.Add(new(root + FileName, Encoding.UTF8.GetBytes(settings), FileKind.Ue4ssCore, Place.NotInstalled));
        return new("settings-" + name, $"{name}-99{number}-1-0-17900000{number}.zip", "", entries);
    }

    private static string InGame(World world, Ue4ssLayout layout = Ue4ssLayout.New) => File.ReadAllText(world.Sandbox.GameFile($"{Ue4ssPaths.Root(layout)}/{FileName}"));

    private static string Own(World world) => File.ReadAllText(Path.Combine(world.State.LibraryRoot, "ue4ss", world.State.Ue4ss.Loader!.Files.Single(f => f.LibraryPath.EndsWith(FileName, StringComparison.Ordinal)).LibraryPath));

    private static (Ue4ssSettingsUse, string?, bool)? Shown(World world, ModPackage mod) => world.Row(mod).Ue4ssSettings is { } s ? (s.Use, s.Winner, s.IsPending) : null;

    [Theory(DisplayName = "坏了的话：mod 带的 UE4SS 设置没有用上、放错目录，或者停用、移除后没有换回来")]
    [InlineData(Ue4ssLayout.New, Ue4ssLayout.New)]
    [InlineData(Ue4ssLayout.New, Ue4ssLayout.Old)]
    [InlineData(Ue4ssLayout.Old, Ue4ssLayout.New)]
    public async Task Settings_come_and_go_with_their_mod(Ue4ssLayout ours, Ue4ssLayout packed)
    {
        await using var world = await World.CreateAsync(scenario: $"settings-{ours}-{packed}");
        await world.ImportAsync(ScriptArchives.Small(ours));
        var plain = await world.ImportAsync(Mod("Plain", 1, null));
        var mod = await world.ImportAsync(Mod("Tuned", 2, "[General]\nbUseUObjectArrayCache = false\n", packed));
        // Not one of its files: an older program would try to install it.
        Assert.DoesNotContain(mod.InstallFiles, f => f.LibraryPath.EndsWith(FileName, StringComparison.Ordinal));
        await world.EnableAsync(plain);
        await world.DisableAsync(mod);
        await world.ApplyAsync();
        var own = Own(world);
        Assert.Equal(own, InGame(world, ours));

        await world.EnableAsync(mod);
        Assert.Equal((Ue4ssSettingsUse.InUse, null, true), Shown(world, mod));
        await world.ApplyAsync();
        Assert.Contains("ArrayCache = false", InGame(world, ours));
        Assert.Equal((Ue4ssSettingsUse.InUse, null, false), Shown(world, mod));
        Assert.Null(world.Row(plain).Ue4ssSettings);
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);

        await world.DisableAsync(mod);
        await world.ApplyAsync();
        Assert.Equal(own, InGame(world, ours));

        await world.EnableAsync(mod);
        await world.ApplyAsync();
        // Taken out of the library at once. What it left in the game is replaced with the next apply.
        await world.RemoveAsync(mod);
        Assert.True(world.State.Preview.NeedsApply);
        await world.ApplyAsync();
        Assert.Equal(own, InGame(world, ours));
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：两个 mod 都带 UE4SS 设置时，用的不是优先级高的那份，或者另一个装不上")]
    public async Task The_highest_priority_wins_and_the_other_is_installed_all_the_same()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var a = await world.ImportAsync(Mod("Alpha", 1, "alpha=1"));
        var b = await world.ImportAsync(Mod("Beta", 2, "beta=1"));
        var twin = await world.ImportAsync(Mod("Twin", 3, "alpha=1"));
        await world.EnableAsync(a, b, twin);
        foreach (var (order, content) in new[] { (new[] { twin, a, b }, "beta=1"), (new[] { b, twin, a }, "alpha=1"), (new[] { a, twin, b }, "beta=1") })
        {
            await world.OrderLastAsync(order);
            // Nothing but the settings changes, and that has to be applied too.
            Assert.True(world.State.Preview.NeedsApply);
            await world.ApplyAsync();
            Assert.Equal(content, InGame(world));
            Assert.All(world.State.Mods, r => Assert.True(r is { Applied: true, Blocked: null }));
            Assert.Empty(world.State.Conflicts.Conflicts);
            var betaWins = content == "beta=1";
            Assert.Equal(betaWins ? (Ue4ssSettingsUse.InUse, null, false) : (Ue4ssSettingsUse.Covered, a.Name, false), Shown(world, b));
            // The same content is no conflict: both are in use.
            foreach (var mod in new[] { a, twin }) Assert.Equal(betaWins ? (Ue4ssSettingsUse.Covered, b.Name, false) : (Ue4ssSettingsUse.InUse, null, false), Shown(world, mod));
        }
        await world.DisableAsync(b);
        await world.ApplyAsync();
        Assert.Equal("alpha=1", InGame(world));
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：玩家改过的 UE4SS 设置被 mod 带的盖掉，或者换来换去以后丢了")]
    public async Task What_the_player_changed_stays_in_use()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var plain = await world.ImportAsync(Mod("Plain", 1, null));
        var a = await world.ImportAsync(Mod("Alpha", 2, "alpha=1"));
        var b = await world.ImportAsync(Mod("Beta", 3, "beta=1"));
        await world.EnableAsync(plain);
        await world.DisableAsync(a, b);
        await world.ApplyAsync();

        // Changed while UE4SS had its own; then mods with settings come, change places and go.
        var mine = world.Edits.Write(ScriptPlan.LoaderFolder, FileName);
        await world.Manager.RefreshAsync(World.Ct);
        foreach (var step in new Func<Task>[] { () => world.EnableAsync(a), () => world.EnableAsync(b), () => world.OrderLastAsync(b, a), () => world.DisableAsync(a, b), () => world.EnableAsync(b) })
        {
            await step();
            await world.ApplyAsync();
            Assert.Equal(mine.Bytes, File.ReadAllBytes(world.Sandbox.GameFile($"{Ue4ssPaths.Root(Ue4ssLayout.New)}/{FileName}")));
            foreach (var mod in new[] { a, b }.Where(m => world.Row(m).Enabled)) Assert.Equal(Ue4ssSettingsUse.ChangedByPlayer, Shown(world, mod)?.Item1);
        }
        // Out of the game with UE4SS, and back with it.
        await world.DisableAsync(plain, b);
        await world.ApplyAsync();
        await world.EnableAsync(a);
        Assert.Equal(Ue4ssSettingsUse.ChangedByPlayer, Shown(world, a)?.Item1);
        await world.ApplyAsync();
        await world.RemoveAsync(a);
        await world.EnableAsync(plain);
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：更新 mod 后还在用旧版带的 UE4SS 设置")]
    public async Task An_update_brings_its_own_settings()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await world.ImportAsync(Mod("Tuned", 1, "version=1"));
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        await world.ImportAsync(Mod("Tuned", 1, "version=2, longer"), replaceExisting: true);
        await world.ApplyAsync();
        Assert.Equal("version=2, longer", InGame(world));
        await world.ImportAsync(Mod("Tuned", 1, null), replaceExisting: true);
        await world.ApplyAsync();
        Assert.Equal(Own(world), InGame(world));
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：分享分组后，朋友那边的 mod 没有带上 UE4SS 设置，或者同一个 mod 重复存了一份")]
    public async Task A_pack_carries_the_settings()
    {
        await using var mine = await World.CreateAsync(scenario: "settings-mine");
        await using var friends = await World.CreateAsync(scenario: "settings-friend");
        var mod = await mine.ImportAsync(Mod("Tuned", 1, "tuned=1"));
        var group = await mine.Manager.CreateGroupAsync("P", [mod.Id]);
        var pack = Path.Combine(friends.Sandbox.Root, "P.ronpack");
        await mine.Manager.ExportGroupAsync(group.Id, pack, null, World.Ct);

        await friends.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "P", enable: true, trustCode: true, null, World.Ct);
        await friends.ApplyAsync();
        Assert.Equal("tuned=1", InGame(friends));
        Assert.Equal(PackModStatus.AlreadyInLibrary, Assert.Single((await friends.Manager.ReadPackAsync(pack, World.Ct)).Mods).Status);
        // And on to the next one.
        var again = Path.Combine(friends.Sandbox.Root, "again.ronpack");
        await friends.Manager.ExportGroupAsync(friends.State.Groups[0].Group.Id, again, null, World.Ct);
        Assert.Equal("tuned=1", Encoding.UTF8.GetString(Assert.Single(Assert.Single((await friends.Manager.ReadPackAsync(again, World.Ct)).Contents.Mods).Settings).Content));
        await friends.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：把 mod 导出成 zip 时，UE4SS 设置没有带上，或者朋友导入后没有用上")]
    [InlineData(Ue4ssLayout.New)]
    [InlineData(Ue4ssLayout.Old)]
    public async Task A_zip_carries_the_settings(Ue4ssLayout packed)
    {
        await using var world = await World.CreateAsync(scenario: $"settings-zip-{packed}");
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await world.ImportAsync(Mod("Tuned", 1, "tuned=1", packed));
        // Not enabled: the settings are the mod's, wherever those in the game are from.
        await world.DisableAsync(mod);
        var zip = Path.Combine(world.Sandbox.Root, "Tuned.zip");
        await world.Manager.ExportModAsync(mod.Id, null, zip, null, World.Ct);
        var entries = GroupScenarios.ReadZip(zip);
        Assert.Equal("tuned=1", Encoding.UTF8.GetString(entries.Single(e => e.Name == $"{Ue4ssPaths.Root(Ue4ssLayout.New)}/{FileName}").Data));
        var guide = Encoding.UTF8.GetString(entries.Single(e => e.Name == "安装说明.txt").Data);
        Assert.Contains("先装 UE4SS，再解压", guide);
        Assert.Contains("install UE4SS first", guide);

        await world.RemoveAsync(mod);
        await using (var session = await world.Manager.BeginImportAsync([zip], World.Ct))
            mod = await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, World.Ct);
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        Assert.Equal("tuned=1", InGame(world));
        await world.DisableAsync(mod);
        await world.EnableAsync(await world.ImportAsync(Mod("Plain", 2, null)));
        await world.ApplyAsync();
        Assert.Equal(Own(world), InGame(world));
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：升级前导入的 mod，库里有 UE4SS 设置却要重新导入才用；库里没有的，反而被当成坏了")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mods_from_before_are_recognised_when_the_file_is_there(bool isThere)
    {
        await using var world = await World.CreateAsync(scenario: $"settings-old-{isThere}");
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await world.ImportAsync(Mod("Tuned", 1, "tuned=1"));
        await world.EnableAsync(mod);
        await world.CloseAppAsync();
        // The records as they were written before, in both places.
        foreach (var file in Directory.GetFiles(world.Sandbox.Root, "*.json", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) is "library.json" or "ronmods-mod.json" or "library.json.bak"))
            File.WriteAllLines(file, File.ReadAllLines(file).Where(l => !l.Contains("\"ue4ssSettings\"", StringComparison.Ordinal)));
        if (!isThere) File.Delete(Directory.GetFiles(Path.Combine(world.Sandbox.LibraryRoot, "mods"), FileName, SearchOption.AllDirectories).Single());

        await world.OpenAppAsync();
        await World.Within(world.Manager.CatchUpAsync(World.Ct), "CatchUpAsync");
        Assert.Equal(isThere, world.State.Notices.Any(n => n.Contains("带了自己的 UE4SS 设置", StringComparison.Ordinal) && n.Contains(mod.Name, StringComparison.Ordinal)));
        Assert.False(world.Row(mod).MayBeIncomplete);
        Assert.Null(world.Row(mod).Blocked);
        await world.ApplyAsync();
        Assert.Equal(isThere ? "tuned=1" : Own(world), InGame(world));
        var library = world.SnapshotOwnData();
        await world.Manager.CatchUpAsync(World.Ct);
        Assert.Empty(world.SnapshotOwnData().DifferencesFrom(library));
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：mod 库里少了正在用的 UE4SS 设置时，整次应用失败，或者连累别的 mod")]
    public async Task A_lost_settings_file_keeps_out_only_its_mod()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var a = await world.ImportAsync(Mod("Alpha", 1, "alpha=1"));
        var b = await world.ImportAsync(Mod("Beta", 2, "beta=1"));
        await world.EnableAsync(a, b);
        await world.OrderLastAsync(a, b);
        void Lose(ModPackage mod) => File.Delete(Directory.GetFiles(Path.Combine(world.State.LibraryRoot, "mods", mod.FolderName), FileName, SearchOption.AllDirectories).Single());

        // Covered by the other: not needed now.
        Lose(a);
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Null(world.Row(a).Blocked);
        Assert.Contains(world.State.Notices, n => n.Contains(a.Name, StringComparison.Ordinal) && n.Contains("现在用不上", StringComparison.Ordinal));
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.Equal("beta=1", InGame(world));

        await world.DisableAsync(b);
        Assert.Equal(BlockReason.ReimportNeeded, world.Row(a).Blocked?.Reason);
        Assert.Contains(FileName, world.Row(a).Blocked!.Message);
        await world.EnableAsync(b);
        Assert.Null(world.Row(a).Blocked);
        await world.RestoreAsync();
    }

    private const string Win64 = ScriptArchives.Win64;
    private static (string, string) Tuned(string at, string from) => ($"{at}ue4ss/{FileName}", $"[General]\nfrom = {from}\n");

    [Theory(DisplayName = "坏了的话：几个版本各带 UE4SS 设置的 mod，放进分组或方案就导不出来，或者带的是另一个版本的")]
    [InlineData("V1")]
    [InlineData("V2")]
    public async Task A_group_file_has_the_settings_of_the_version_in_use(string pick)
    {
        await using var world = await World.CreateAsync(scenario: "settings-versions-" + pick);
        IEnumerable<(string, string)> Version(string v) => [($"Both/{v}/{Win64}ue4ss/Mods/Foo/Scripts/main.lua", v), ($"Both/{v}/{Win64}ue4ss/UE4SS.dll", "x"), ($"Both/{v}/{Win64}dwmapi.dll", "x"), Tuned($"Both/{v}/{Win64}", v)];
        var mod = await PartScenarios.DropAsync(world, PartScenarios.Archive("Both", 96, "1-0", [.. new[] { "V1", "V2" }.SelectMany(Version)]), [pick]);
        await world.EnableAsync(mod);
        var file = Path.Combine(world.Sandbox.Root, "both.ronpack");
        await world.Manager.ExportProfileAsync(world.State.ActiveProfile.Id, file, null, World.Ct);
        var packed = Assert.Single((await world.Manager.ReadPackAsync(file, World.Ct)).Mods).Mod;
        Assert.Contains("from = " + pick, Encoding.UTF8.GetString(Assert.Single(packed.Settings).Content));
    }

    [Theory(DisplayName = "坏了的话：没勾的可选脚本，它带的 UE4SS 设置还是进了游戏；或者勾上以后没有用上")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Settings_beside_an_optional_script_go_with_it(bool mainHasSome)
    {
        await using var world = await World.CreateAsync(scenario: "settings-optional-" + mainHasSome);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        List<(string, string)> files =
        [
            ("Main/ue4ss/Mods/Main/Scripts/main.lua", "main"),
            ("Optional/Extra/ue4ss/UE4SS.dll", "x"), Tuned("Optional/Extra/", "extra"), ("Optional/Extra/ue4ss/Mods/Foo/Scripts/main.lua", "foo"),
        ];
        if (mainHasSome) files.AddRange([("Main/ue4ss/UE4SS.dll", "x"), Tuned("Main/", "main")]);
        var mod = await PartScenarios.DropAsync(world, PartScenarios.Archive("Parts", 98, "1-0", [.. files]));
        await world.EnableAsync(mod);
        await PartScenarios.ApplyAsync(world);
        var without = InGame(world);
        Assert.DoesNotContain("from = extra", without);
        Assert.Equal(mainHasSome, without.Contains("from = main", StringComparison.Ordinal));
        await PartScenarios.PickAsync(world, mod, Assert.Single(Assert.Single(world.Row(mod).Mod.Choices).Options).Title);
        await PartScenarios.ApplyAsync(world);
        Assert.Contains("from = extra", InGame(world));
        await PartScenarios.PickAsync(world, mod);
        await PartScenarios.ApplyAsync(world);
        Assert.Equal(without, InGame(world));
    }

    private static string PathOf(World world, ModPackage mod) => Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, mod.Files.Single(f => f.SettingsFor is not null).LibraryPath);

    [Fact(DisplayName = "坏了的话：UE4SS 自己的设置没了，mod 带着设置也装不上")]
    public async Task Settings_of_a_mod_do_without_those_of_UE4SS()
    {
        await using var world = await World.CreateAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await world.ImportAsync(Mod("Tuned", 2, "[General]\nx = 1\n"));
        var plain = await world.ImportAsync(Mod("Plain", 1, null));
        await world.EnableAsync(mod, plain);
        await world.ApplyAsync();
        File.Delete(Path.Combine(world.State.LibraryRoot, "ue4ss", world.State.Ue4ss.Loader!.Files.Single(f => f.LibraryPath.EndsWith(FileName, StringComparison.Ordinal)).LibraryPath));
        await world.Manager.RefreshAsync(World.Ct);
        Assert.True(world.Row(mod).Blocked is null && world.Row(plain).Blocked is null);
        Assert.False(world.State.Preview.NeedsApply);
        // Said all the same. And without the mod those of UE4SS are needed.
        Assert.True(world.State.Ue4ss.LacksFiles);
        await world.DisableAsync(mod);
        Assert.Contains("少了文件", world.Row(plain).Blocked!.Message);
    }

    [Theory(DisplayName = "坏了的话：应用时 mod 带的 UE4SS 设置被拿走，别的脚本 mod 也跟着装不上")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Settings_that_disappear_while_applying_keep_only_their_mod_out(bool otherHasSettings)
    {
        await using var world = await World.CreateAsync(scenario: "settings-taken-" + otherHasSettings);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var other = await world.ImportAsync(Mod("Other", 1, otherHasSettings ? "[General]\nx = other\n" : null));
        var tuned = await world.ImportAsync(Mod("Tuned", 2, "[General]\nx = tuned\n"));
        await world.EnableAsync(other, tuned);
        await world.OrderLastAsync(other, tuned);
        var path = PathOf(world, tuned);
        await World.Within(world.Manager.ApplyAsync(world.State, new Taking(path), World.Ct), "ApplyAsync");
        Assert.True(!File.Exists(path) && world.Row(other).Applied && !world.Row(tuned).Applied);
        Assert.Equal(otherHasSettings ? "[General]\nx = other\n" : Own(world), InGame(world));
        Assert.Contains(world.State.Notices, n => n.Contains(FileName, StringComparison.Ordinal) && n.Contains("“Tuned", StringComparison.Ordinal) && !n.Contains("“Other", StringComparison.Ordinal));
    }

    private sealed class Taking(string path) : IProgress<OperationProgress> { public void Report(OperationProgress value) => File.Delete(path); }
}
