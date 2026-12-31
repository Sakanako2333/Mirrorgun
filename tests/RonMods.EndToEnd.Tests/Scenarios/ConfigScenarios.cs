using System.Text;
using Pack = RonMods.EndToEnd.Tests.ModArchiveCatalog.Builder;

namespace RonMods.EndToEnd.Tests;

/// <summary>One archive with several versions: all of them are in the library, one is in the game, and every profile has its own.</summary>
public sealed class ConfigScenarios
{
    private static ArchiveEntry Pak(Pack pack, string path, string asset, int size) => pack.Pak(path, ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/Vest/{asset}.uasset"], size);

    /// <summary>The paks have the same name, as in the real mod 8536, and one more is needed with every version.</summary>
    private static ModArchive Vest(string version = "1-0", string with = "With Bomb", string without = "Without Bomb", bool third = false)
    {
        var pack = new Pack($"vest-{version}", 7);
        List<ArchiveEntry> entries =
        [
            Pak(pack, $"Vest/{with}/pakchunk99-Mods_BombVest_P.pak", "Vest", 2000),
            Pak(pack, $"Vest/{without}/pakchunk99-Mods_BombVest_P.pak", "Vest", 2000),
            Pak(pack, "Vest/pakchunk99-Mods_BombVestShared_P.pak", "Shared", 1500),
        ];
        if (third) entries.Add(Pak(pack, "Vest/Heavy/pakchunk99-Mods_BombVest_P.pak", "Vest", 2000));
        return new($"vest-{version}", $"Bomb Vest-8536-{version}-1797480690.zip", "", entries);
    }

    private static async Task<ModPackage> DropAsync(World world, ModArchive archive, string? pick)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        var choices = ImportChoices.Defaults(session.Analysis);
        if (pick is not null)
            choices = choices with { SelectedOptions = session.Analysis.Variants.ToDictionary(v => v.Id, v => (IReadOnlySet<string>)v.Options.Where(o => o.Title == pick).Select(o => o.Id).ToHashSet()) };
        return await World.Within(world.Manager.CommitImportAsync(session, choices, session is { Relation: ExistingRelation.SameMod } ? session.ExistingMod?.Id : null, null, World.Ct), "CommitImportAsync");
    }

    private static async Task ChooseAsync(World world, ModPackage mod, string title)
    {
        var choice = Assert.Single(world.Row(mod).Mod.Choices);
        await world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [choice.Options.Single(o => o.Title == title).Id]);
    }

    private static string Picked(World world, ModPackage mod) => world.Row(mod).Mod.Choices.Single().Options.Single(o => o.Picked).Title;

    private static void AssertInGame(World world, params ArchiveEntry[] expected)
    {
        var paks = Directory.GetFiles(Path.Combine(world.Sandbox.GameRoot, "ReadyOrNot", "Content", "Paks"), "*Mods_BombVest*.pak", SearchOption.AllDirectories);
        Assert.Equal(expected.Select(e => e.FileName).Order(), paks.Select(p => Path.GetFileName(p)!).Order());
        foreach (var entry in expected) Assert.Equal(entry.Data, File.ReadAllBytes(paks.Single(p => Path.GetFileName(p) == entry.FileName)));
    }

    [Fact(DisplayName = "坏了的话：开着两个窗口时，后操作的那个盖掉了另一个窗口刚换的配置或刚排的顺序")]
    public async Task A_second_window_never_overwrites_what_the_first_just_changed()
    {
        await using var world = await World.CreateAsync(scenario: "config-windows");
        var archive = Vest();
        var mod = await DropAsync(world, archive, "With Bomb");
        var a = await world.ImportAsync("gunsounds-a");
        var b = await world.ImportAsync("gunsounds-b");
        await world.EnableAsync(mod, a, b);
        await world.OrderLastAsync(a, b);
        await using var other = Composition.Compose(world.Sandbox, new SandboxPaths(world.Sandbox));
        var seen = await other.Manager.StartAsync(World.Ct);
        ManagerState? now = null;
        other.Manager.StateChanged += (_, state) => now = state;
        ModPackage InOther() => now!.Mods.Single(r => r.Mod.Id == mod.Id).Mod;
        var choice = seen.Mods.Single(r => r.Mod.Id == mod.Id).Mod.Choices.Single();
        string OptionId(string title) => choice.Options.Single(o => o.Title == title).Id;

        // The other window still shows the old list. It is refused, reads again, and then has what the first one did.
        await ChooseAsync(world, mod, "Without Bomb");
        await Assert.ThrowsAsync<ManagerException>(() => other.Manager.SetEnabledAsync([a.Id], false));
        Assert.Equal("Without Bomb", InOther().Choices.Single().Options.Single(o => o.Picked).Title);
        Assert.Contains(a.Id, now!.ActiveProfile.Enabled);

        // The first window sorts. Neither a configuration nor a sorting from the old list goes over it.
        OrderChoice[] choices = [new(b.Id, a.Id)];
        await world.Manager.SortAsync(world.Manager.PlanOrder(choices), choices);
        var sorted = world.State.ActiveProfile.Order;
        await Assert.ThrowsAsync<ManagerException>(() => other.Manager.ChooseConfigAsync(mod.Id, choice.Id, [OptionId("With Bomb")]));
        Assert.Equal(sorted, now!.ActiveProfile.Order);
        await world.Manager.UndoSortAsync();
        var undone = world.State.ActiveProfile.Order;
        OrderChoice[] opposite = [new(a.Id, b.Id)];
        await Assert.ThrowsAsync<ManagerException>(() => other.Manager.SortAsync(other.Manager.PlanOrder(opposite), opposite));
        Assert.Equal(undone, now!.ActiveProfile.Order);

        // Having read again it may go on, and now the first window is the one that is refused. Its undo goes over nothing either.
        await world.Manager.SortAsync(world.Manager.PlanOrder(choices), choices);
        await Assert.ThrowsAsync<ManagerException>(() => other.Manager.SetEnabledAsync([a.Id], false));
        await other.Manager.ChooseConfigAsync(mod.Id, choice.Id, [OptionId("With Bomb")]);
        await Assert.ThrowsAsync<ManagerException>(world.Manager.UndoSortAsync);
        Assert.Equal("With Bomb", Picked(world, mod));
        Assert.Equal(sorted, world.State.ActiveProfile.Order);

        await world.RestartAppAsync();
        Assert.Equal("With Bomb", Picked(world, mod));
        Assert.Equal(sorted, world.State.ActiveProfile.Order);
        await world.ApplyAsync();
        AssertInGame(world, archive.Entries[0], archive.Entries[2]);
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：两个窗口同时不停地操作，方案文件坏了或丢了改动")]
    public async Task Two_windows_at_the_same_time_lose_nothing_they_reported_as_done()
    {
        await using var world = await World.CreateAsync(scenario: "config-race");
        var mod = await DropAsync(world, Vest(), "With Bomb");
        var menu = await world.ImportAsync("menu");
        await world.EnableAsync(menu);
        await using var other = Composition.Compose(world.Sandbox, new SandboxPaths(world.Sandbox));
        var choice = (await other.Manager.StartAsync(World.Ct)).Mods.Single(r => r.Mod.Id == mod.Id).Mod.Choices.Single();
        string? option = null;
        bool? enabled = null;
        async Task<int> Repeat(Func<int, Task> change)
        {
            var refused = 0;
            // An even number: both end with something else than they started with, or a lost change would not show.
            for (var i = 0; i < 24; i++)
                while (true)
                    try { await change(i); break; }
                    catch (ManagerException) { if (++refused > 2000) throw; }
            return refused;
        }
        // Each window changes something of its own in the same file and repeats what was refused, like a player would.
        await World.Within(Task.WhenAll(
            Task.Run(() => Repeat(async i => { var id = choice.Options[i % 2].Id; await world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [id]); option = id; })),
            Task.Run(() => Repeat(async i => { await other.Manager.SetEnabledAsync([menu.Id], i % 2 == 0); enabled = i % 2 == 0; }))), "two windows");

        await world.RestartAppAsync();
        Assert.Equal(option, world.Row(mod).Mod.Choices.Single().Options.Single(o => o.Picked).Id);
        Assert.Equal(enabled, world.State.ActiveProfile.Enabled.Contains(menu.Id));
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：换了配置，游戏里还是旧的那个，或者几个版本同时在游戏里"), InlineData(false), InlineData(true)]
    public async Task Every_profile_has_its_own_version(bool shared)
    {
        await using var world = await World.CreateAsync(scenario: $"config-profiles-{shared}");
        var archive = Vest();
        var (with, without, both) = (archive.Entries[0], archive.Entries[1], archive.Entries[2]);
        var mod = await DropAsync(world, archive, "With Bomb");
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        AssertInGame(world, with, both);
        if (shared) await world.UpgradeWithSharedPaksAsync();

        await ChooseAsync(world, mod, "Without Bomb");
        Assert.True(world.State.Preview.HasChanges);
        Assert.False(world.Row(mod).Applied);
        AssertInGame(world, with, both);
        await world.ApplyAsync();
        AssertInGame(world, without, both);

        // A copy starts with the same answer, and then goes its own way.
        var first = world.State.ActiveProfile.Id;
        var second = (await world.Manager.CreateProfileAsync("单人", true)).Id;
        await world.Manager.SwitchProfileAsync(second);
        Assert.Equal("Without Bomb", Picked(world, mod));
        await ChooseAsync(world, mod, "With Bomb");
        await world.ApplyAsync();
        AssertInGame(world, with, both);

        await world.Manager.SwitchProfileAsync(first);
        Assert.Equal("Without Bomb", Picked(world, mod));
        await world.RestartAppAsync();
        Assert.Equal("Without Bomb", Picked(world, mod));
        await world.ApplyAsync();
        AssertInGame(world, without, both);

        // An empty profile starts with the answer from the import.
        await world.Manager.SwitchProfileAsync((await world.Manager.CreateProfileAsync("空的", false)).Id);
        Assert.Equal("With Bomb", Picked(world, mod));

        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：更新 mod 以后，别的方案里选的配置悄悄变了")]
    public async Task An_update_keeps_the_version_of_every_profile()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Vest(), "With Bomb");
        await world.EnableAsync(mod);
        var first = world.State.ActiveProfile.Id;
        var second = (await world.Manager.CreateProfileAsync("单人", true)).Id;
        await world.Manager.SwitchProfileAsync(second);
        await ChooseAsync(world, mod, "Without Bomb");

        // The window starts with what this profile uses, although the folders have new names.
        var newer = Vest("1-1", "With Bomb v1.1", "Without Bomb v1.1", third: true);
        Assert.Equal(mod.Id, (await DropAsync(world, newer, null)).Id);
        Assert.Equal("Without Bomb v1.1", Picked(world, mod));
        await world.ApplyAsync();
        AssertInGame(world, newer.Entries[1], newer.Entries[2]);
        await world.Manager.SwitchProfileAsync(first);
        Assert.Equal("With Bomb v1.1", Picked(world, mod));
        Assert.DoesNotContain(world.State.Notices, n => n.Contains("对不上"));

        // Now the version of the other profile is gone.
        var last = Vest("1-2", "Light", "Without Bomb v1.1");
        await DropAsync(world, last, "Without Bomb v1.1");
        Assert.DoesNotContain(world.State.Notices, n => n.Contains("对不上"));
        await world.Manager.SwitchProfileAsync(second);
        Assert.Equal("Without Bomb v1.1", Picked(world, mod));
        await DropAsync(world, Vest("1-3", "Light", "Dark"), "Dark");
        Assert.Equal("Dark", Picked(world, mod));
        await world.Manager.SwitchProfileAsync(first);
        Assert.Equal("Dark", Picked(world, mod));
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：别的方案选的版本在新版里没有了，却没有告诉玩家")]
    public async Task A_version_that_is_gone_is_told()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Vest(), "With Bomb");
        await world.EnableAsync(mod);
        await world.Manager.SwitchProfileAsync((await world.Manager.CreateProfileAsync("单人", true)).Id);
        await ChooseAsync(world, mod, "Without Bomb");
        await DropAsync(world, Vest("1-1", "Light"), "Without Bomb");
        var notice = Assert.Single(world.State.Notices, n => n.Contains("对不上"));
        Assert.DoesNotContain("“单人”", notice);
        Assert.Contains($"“{world.State.Profiles.First(p => p.Name != "单人").Name}”", notice);
    }

    [Fact(DisplayName = "坏了的话：导出的 zip 或分组里带着没有用的配置，对方装上就是两个版本")]
    public async Task Only_the_version_in_use_is_exported()
    {
        await using var world = await World.CreateAsync();
        var archive = Vest();
        var mod = await DropAsync(world, archive, "With Bomb");
        await world.EnableAsync(mod);
        var first = world.State.ActiveProfile.Id;
        await world.Manager.SwitchProfileAsync((await world.Manager.CreateProfileAsync("单人", true)).Id);
        await ChooseAsync(world, mod, "Without Bomb");

        var plan = world.Manager.PlanModExport(mod.Id);
        Assert.True(plan.LeavesConfigsOut);
        Assert.False(plan.LeftOutOnImport);
        var zip = Path.Combine(world.Sandbox.Root, "out.zip");
        await world.Manager.ExportModAsync(mod.Id, null, zip, null, World.Ct);
        Assert.Equal([archive.Entries[1].Data, archive.Entries[2].Data], PaksIn(zip));

        // Of the profile that is exported, not of the one that is active.
        var pack = Path.Combine(world.Sandbox.Root, "out.ronpack");
        await world.Manager.ExportProfileAsync(first, pack, null, World.Ct);
        Assert.Equal([archive.Entries[0].Data, archive.Entries[2].Data], PaksIn(pack));

        static List<byte[]> PaksIn(string path)
        {
            using var file = System.IO.Compression.ZipFile.OpenRead(path);
            return [.. file.Entries.Where(e => e.Name.EndsWith(".pak", StringComparison.Ordinal)).OrderBy(e => e.Name.Contains("Shared")).Select(e =>
            {
                using var stream = e.Open();
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                return bytes.ToArray();
            })];
        }
    }

    [Fact(DisplayName = "坏了的话：换到一个文件已经丢了的配置，应用到一半才出错")]
    public async Task What_cannot_be_used_is_refused_and_changes_nothing()
    {
        await using var world = await World.CreateAsync();
        var archive = Vest();
        var mod = await DropAsync(world, archive, "With Bomb");
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        var choice = world.Row(mod).Mod.Choices[0];
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.ChooseConfigAsync(mod.Id, choice.Id, []));
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [.. choice.Options.Select(o => o.Id)]));
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.ChooseConfigAsync(mod.Id, "old.g1", [choice.Options[1].Id]));
        File.Delete(Path.Combine(world.State.LibraryRoot, "mods", mod.FolderName, archive.Entries[1].Path));
        Assert.Contains("重新导入", (await Assert.ThrowsAsync<ManagerException>(() => ChooseAsync(world, mod, "Without Bomb"))).Message);
        Assert.Equal("With Bomb", Picked(world, mod));
        Assert.False(world.State.Preview.HasChanges);
        AssertInGame(world, archive.Entries[0], archive.Entries[2]);
    }

    [Fact(DisplayName = "坏了的话：没选的那个版本在压缩包里坏了，整个 mod 就导入不了，或者还让人换过去")]
    public async Task A_damaged_version_that_was_not_picked_does_not_keep_the_mod_out()
    {
        await using var world = await World.CreateAsync();
        var archive = Vest();
        var zip = archive.ToZip();
        var name = Encoding.UTF8.GetBytes(archive.Entries[1].Path);
        var data = zip.AsSpan().IndexOf(name) + name.Length;
        for (var i = 40; i < 60; i++) zip[data + i] ^= 0xFF;
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, zip);
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        var choices = ImportChoices.Defaults(session.Analysis);
        choices = choices with { SelectedOptions = session.Analysis.Variants.ToDictionary(v => v.Id, v => (IReadOnlySet<string>)v.Options.Where(o => o.Title == "With Bomb").Select(o => o.Id).ToHashSet()) };
        var mod = await World.Within(world.Manager.CommitImportAsync(session, choices, null, null, World.Ct), "CommitImportAsync");
        Assert.False(session.KeptEverything);
        Assert.Empty(world.Row(mod).Mod.Choices);
        await world.EnableAsync(mod);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        AssertInGame(world, archive.Entries[0], archive.Entries[2]);
    }

    [Fact(DisplayName = "坏了的话：合集里关掉几个，更新以后又全部打开了")]
    public async Task Parts_of_a_collection_can_be_taken_out_and_stay_out()
    {
        await using var world = await World.CreateAsync();
        static ModArchive Guns(string version, params string[] names)
        {
            var pack = new Pack($"guns-{version}", 7);
            return new($"guns-{version}", $"Skins-3467-{version}-1797480690.zip", "", [.. names.Select(n => Pak(pack, $"Skins/pakchunk99-Mods_BombVest{n}_P.pak", n, 1500))]);
        }
        var archive = Guns("1-0", "Alpha", "Bravo", "Charlie", "Delta");
        var mod = await DropAsync(world, archive, null);
        await world.EnableAsync(mod);
        var choice = Assert.Single(world.Row(mod).Mod.Choices);
        Assert.Equal((SelectionMode.AnyNumber, 4), (choice.Mode, choice.Picked.Count));
        await world.Manager.ChooseConfigAsync(mod.Id, choice.Id, [choice.Options[0].Id, choice.Options[3].Id]);
        await world.ApplyAsync();
        AssertInGame(world, archive.Entries[0], archive.Entries[3]);

        var newer = Guns("1-1", "Alpha", "Bravo", "Charlie", "Delta", "Echo");
        await DropAsync(world, newer, null);
        await world.ApplyAsync();
        AssertInGame(world, newer.Entries[0], newer.Entries[3], newer.Entries[4]);
        await world.DisableAsync(mod);
        await world.ApplyAsync();
        AssertInGame(world);
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：更新 Mod 后保存新名字时出错，别的方案选的配置就丢了")]
    public async Task The_choices_are_brought_along_before_anything_else_can_fail()
    {
        await using var world = await World.CreateAsync(scenario: "config-late-failure");
        var mod = await DropAsync(world, Vest(), "With Bomb");
        await world.EnableAsync(mod);
        var first = world.State.ActiveProfile.Id;
        await world.Manager.SwitchProfileAsync((await world.Manager.CreateProfileAsync("单人", true)).Id);
        await ChooseAsync(world, mod, "Without Bomb");
        // A name with the version in it is brought up to date by the update. That is a second write, and it fails.
        await world.Manager.RenameModAsync(mod.Id, "Bomb Vest 1.0");
        var store = world.App.Store;
        var fault = store.GetType().GetProperty("Fault", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var writes = 0;
        fault.SetValue(store, (Action<string>)(s => { if (s == "write:temp-written:library.json" && ++writes == 2) throw new IOException("disk full"); }));
        await Record.ExceptionAsync(() => DropAsync(world, Vest("1-1", "With Bomb v1.1", "Without Bomb v1.1"), null));
        fault.SetValue(store, null);
        Assert.Equal(2, writes);
        await world.RestartAppAsync();
        await world.Manager.SwitchProfileAsync(first);
        Assert.Equal("With Bomb v1.1", Picked(world, mod));
    }
}
