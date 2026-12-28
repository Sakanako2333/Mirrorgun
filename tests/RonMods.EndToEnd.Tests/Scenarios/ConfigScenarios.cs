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

    private static async Task<ModPackage> DropAsync(World world, ModArchive archive, string? pick, bool keep = true)
    {
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", archive.FileName);
        FileTools.Write(path, archive.ToZip());
        await using var session = await World.Within(world.Manager.BeginImportAsync([path], World.Ct), "BeginImportAsync");
        var choices = ImportChoices.Defaults(session.Analysis) with { KeepOthers = keep };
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

    [Theory(DisplayName = "坏了的话：换了配置，游戏里还是旧的那个，或者几个版本同时在游戏里"), InlineData(false), InlineData(true)]
    public async Task Every_profile_has_its_own_version(bool saveSpace)
    {
        await using var world = await World.CreateAsync(saveSpace: saveSpace, scenario: $"config-profiles-{saveSpace}");
        var archive = Vest();
        var (with, without, shared) = (archive.Entries[0], archive.Entries[1], archive.Entries[2]);
        var mod = await DropAsync(world, archive, "With Bomb");
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        AssertInGame(world, with, shared);

        await ChooseAsync(world, mod, "Without Bomb");
        Assert.True(world.State.Preview.HasChanges);
        Assert.False(world.Row(mod).Applied);
        AssertInGame(world, with, shared);
        await world.ApplyAsync();
        AssertInGame(world, without, shared);

        // A copy starts with the same answer, and then goes its own way.
        var first = world.State.ActiveProfile.Id;
        var second = (await world.Manager.CreateProfileAsync("单人", true)).Id;
        await world.Manager.SwitchProfileAsync(second);
        Assert.Equal("Without Bomb", Picked(world, mod));
        await ChooseAsync(world, mod, "With Bomb");
        await world.ApplyAsync();
        AssertInGame(world, with, shared);

        await world.Manager.SwitchProfileAsync(first);
        Assert.Equal("Without Bomb", Picked(world, mod));
        await world.RestartAppAsync();
        Assert.Equal("Without Bomb", Picked(world, mod));
        await world.ApplyAsync();
        AssertInGame(world, without, shared);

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

    [Fact(DisplayName = "坏了的话：不想多占空间，没选的版本还是存进了 mod 库")]
    public async Task Without_the_tick_only_the_picked_version_is_kept()
    {
        await using var world = await World.CreateAsync();
        var mod = await DropAsync(world, Vest(), "With Bomb", keep: false);
        Assert.Empty(world.Row(mod).Mod.Choices);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(world.State.LibraryRoot, "mods", mod.FolderName), "*.pak", SearchOption.AllDirectories).Length);
        // Importing it again brings the others.
        await DropAsync(world, Vest(), null);
        Assert.Equal("With Bomb", Picked(world, mod));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(world.State.LibraryRoot, "mods", mod.FolderName), "*.pak", SearchOption.AllDirectories).Length);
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
}
