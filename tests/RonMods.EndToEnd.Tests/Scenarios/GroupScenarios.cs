using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace RonMods.EndToEnd.Tests;

public sealed partial class GroupScenarios
{
    [Fact(DisplayName = "坏了的话：关掉一个分组，组里还有 mod 在游戏里，或组外的 mod 也被关了")]
    public async Task Switching_a_group_switches_exactly_its_members()
    {
        await using var world = await World.CreateAsync();
        var (group, members) = await SetUpGroup(world);
        var outsider = await world.ImportAsync("intro");
        await world.EnableAsync(outsider);
        await world.DisableAsync(members);
        await world.ApplyAsync();
        var without = world.Snapshot();
        GroupRow Row() => Assert.Single(world.State.Groups, g => g.Group.Id == group.Id);
        Assert.Equal(GroupSwitch.Off, Row().Switch);

        await world.Manager.SetGroupEnabledAsync(group.Id, true);
        Assert.Equal(GroupSwitch.On, Row().Switch);
        world.AssertUnchangedSince(without, "switching a group before apply");
        await world.ApplyAsync();
        await world.DisableAsync(members[0]);
        Assert.Equal((GroupSwitch.Partial, members.Length - 1), (Row().Switch, Row().EnabledCount));

        await world.RestartAppAsync();
        await world.Manager.SetGroupEnabledAsync(group.Id, false);
        await world.ApplyAsync();
        world.AssertUnchangedSince(without, "switching the group off again");
        Assert.True(world.Row(outsider).Enabled);

        await world.Manager.RemoveModAsync(members[0].Id, World.Ct);
        Assert.DoesNotContain(members[0].Id, Row().Group.ModIds);
        await world.Manager.DeleteGroupAsync(group.Id);
        Assert.Equal(members.Length, world.State.Mods.Count);
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：朋友导入我导出的分组，装出来的文件和我的不一样；再导一次就多出一份")]
    public async Task Exported_group_installs_the_same_files_elsewhere()
    {
        await using var mine = await World.CreateAsync(scenario: "pack-mine");
        await using var friends = await World.CreateAsync(scenario: "pack-friend");
        var (group, members) = await SetUpGroup(mine);
        var pack = Path.Combine(friends.Sandbox.Root, "晚上一起玩.ronpack");
        await mine.Manager.ExportGroupAsync(group.Id, pack, null, World.Ct);
        await mine.ApplyAsync();
        var installedHere = Installed(mine);
        Assert.True(friends.Manager.IsPack(pack));
        Assert.False(friends.Manager.IsPack(friends.Sandbox.ArchivePath("flashlight")));

        var preview = await friends.Manager.ReadPackAsync(pack, World.Ct);
        Assert.Equal(members.Select(m => m.Name), preview.Contents.Mods.Select(m => m.Name));
        Assert.All(preview.Mods, m => Assert.Equal(PackModStatus.New, m.Status));
        var result = await friends.Manager.ImportPackAsync(preview, group.Name, enable: true, trustCode: false, null, World.Ct);
        Assert.Equal((members.Length, 0), (result.Added, result.Reused));
        friends.AssertPristine("importing a group before apply");
        await friends.ApplyAsync();
        var installedThere = Installed(friends);
        Assert.Equal(installedHere.Keys.Order(StringComparer.Ordinal), installedThere.Keys.Order(StringComparer.Ordinal));
        foreach (var (key, bytes) in installedHere) Assert.True(bytes.AsSpan().SequenceEqual(installedThere[key]), $"{key} differs between the two players.");

        var again = await friends.Manager.ReadPackAsync(pack, World.Ct);
        Assert.All(again.Mods, m => Assert.Equal(PackModStatus.AlreadyInLibrary, m.Status));
        var second = await friends.Manager.ImportPackAsync(again, group.Name, enable: true, trustCode: false, null, World.Ct);
        Assert.Equal((0, members.Length), (second.Added, second.Reused));
        Assert.Equal(members.Length, friends.State.Mods.Count);
        var owned = friends.State.Groups.SelectMany(g => g.Group.ModIds).ToList();
        Assert.Equal(owned.Count, owned.Distinct().Count());
        await friends.ApplyAsync();
        Assert.Equal(installedThere.Keys.Order(StringComparer.Ordinal), Installed(friends).Keys.Order(StringComparer.Ordinal));
        await friends.RestoreAsync();
        await mine.RestoreAsync();
        friends.AssertNothingElseWasTouched();
        mine.AssertNothingElseWasTouched();
    }

    [Theory(DisplayName = "坏了的话：没勾“带上备注”，朋友也能看到我写的备注；勾了却没有")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Notes_reach_a_friend_only_when_they_were_added_on_purpose(bool withNotes)
    {
        await using var mine = await World.CreateAsync(scenario: "notes-mine");
        await using var friends = await World.CreateAsync(scenario: "notes-friend");
        var mod = await mine.ImportAsync("flashlight");
        await mine.EnableAsync(mod);
        await mine.Manager.SetNotesAsync(mod.Id, "只给自己看的备注");
        var group = await mine.Manager.CreateGroupAsync("P", [mod.Id]);
        var (ofGroup, ofProfile) = (Path.Combine(friends.Sandbox.Root, "group.ronpack"), Path.Combine(friends.Sandbox.Root, "profile.ronpack"));
        await mine.Manager.ExportGroupAsync(group.Id, ofGroup, null, World.Ct, withNotes);
        await mine.Manager.ExportProfileAsync(mine.State.ActiveProfile.Id, ofProfile, null, World.Ct, withNotes);

        foreach (var pack in new[] { ofGroup, ofProfile })
            Assert.Equal(withNotes ? "只给自己看的备注" : null, Assert.Single((await friends.Manager.ReadPackAsync(pack, World.Ct)).Contents.Mods).Notes);
        await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(ofGroup, World.Ct), "P", enable: false, trustCode: false, null, World.Ct);
        Assert.Equal(withNotes ? "只给自己看的备注" : null, Assert.Single(friends.State.Mods).Mod.Notes);
        // Exporting changes nothing of mine.
        Assert.Equal("只给自己看的备注", mine.Row(mod).Mod.Notes);
    }

    [Fact(DisplayName = "坏了的话：导出方案时带上了没启用的 mod，或朋友装出来的顺序和我的不一样")]
    public async Task An_exported_profile_is_what_was_switched_on_in_its_order()
    {
        await using var mine = await World.CreateAsync(scenario: "profile-mine");
        await using var friends = await World.CreateAsync(scenario: "profile-friend");
        var (_, members) = await SetUpGroup(mine);
        var off = await mine.ImportAsync("intro");
        await mine.DisableAsync(off, members[1]);
        // Two mods want the same file: the order decides which one the friend hears.
        await mine.OrderLastAsync(members.Single(m => m.Source.NexusModId == 4477), members.Single(m => m.Source.NexusModId == 4101));
        await mine.ApplyAsync();
        var pack = Path.Combine(friends.Sandbox.Root, "方案.ronpack");
        Assert.Empty(await mine.Manager.ExportProfileAsync(mine.State.ActiveProfile.Id, pack, null, World.Ct));

        var preview = await friends.Manager.ReadPackAsync(pack, World.Ct);
        Assert.Equal(mine.State.Mods.Where(r => r.Enabled).Select(r => r.Mod.Name), preview.Contents.Mods.Select(m => m.Name));
        Assert.Equal(mine.State.ActiveProfile.Name, preview.Contents.GroupName);
        await friends.Manager.ImportPackAsync(preview, preview.Contents.GroupName, enable: true, trustCode: false, null, World.Ct);
        await friends.ApplyAsync();
        var here = Installed(mine);
        var there = Installed(friends);
        Assert.Equal(here.Keys.Order(StringComparer.Ordinal), there.Keys.Order(StringComparer.Ordinal));
        foreach (var (key, bytes) in here) Assert.True(bytes.AsSpan().SequenceEqual(there[key]), $"{key} differs between the two players.");

        await mine.DisableAsync(members);
        await Assert.ThrowsAsync<ManagerException>(() => mine.Manager.ExportProfileAsync(mine.State.ActiveProfile.Id, pack, null, World.Ct));
        await friends.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：方案里有一个 mod 的文件没了或被改过，整个方案都导不出来；或少了一个却不说")]
    [InlineData("gone"), InlineData("shorter"), InlineData("edited")]
    public async Task One_damaged_mod_does_not_keep_the_others_from_being_exported(string damage)
    {
        await using var mine = await World.CreateAsync(scenario: "profile-damaged");
        await using var friends = await World.CreateAsync(scenario: "profile-damaged-friend");
        var (_, members) = await SetUpGroup(mine);
        if (damage == "edited")
        {
            // Only of scripts is it known what they were like.
            var script = await mine.ImportAsync("scripts");
            await mine.EnableAsync(script);
            members = [.. members, script];
        }
        var (mod, file) = members.SelectMany(m => m.InstallFiles.Select(f => (Mod: m, File: f))).First(f => damage != "edited" || f.File is { Sha256: not null, Size: > 0 });
        var path = Path.Combine(mine.Sandbox.LibraryRoot, "mods", mod.FolderName, file.LibraryPath.Replace('/', Path.DirectorySeparatorChar));
        var bytes = await File.ReadAllBytesAsync(path, World.Ct);
        if (damage == "gone") File.Delete(path);
        else
        {
            if (damage == "edited") bytes[0] ^= 1;
            await File.WriteAllBytesAsync(path, damage == "edited" ? bytes : bytes[..^1], World.Ct);
        }

        var pack = Path.Combine(friends.Sandbox.Root, "p.ronpack");
        Assert.Equal([mod.Name], await mine.Manager.ExportProfileAsync(mine.State.ActiveProfile.Id, pack, null, World.Ct));
        var preview = await friends.Manager.ReadPackAsync(pack, World.Ct);
        Assert.Equal(mine.State.Mods.Where(r => r.Enabled && r.Mod.Id != mod.Id).Select(r => r.Mod.Name), preview.Contents.Mods.Select(m => m.Name));
        await friends.Manager.ImportPackAsync(preview, preview.Contents.GroupName, enable: true, trustCode: false, null, World.Ct);
        Assert.Equal(members.Length - 1, friends.State.Mods.Count);

        // For a group the player picked every mod.
        var group = await mine.Manager.CreateGroupAsync("damaged", [mod.Id, members.First(m => m.Id != mod.Id).Id]);
        await Assert.ThrowsAsync<ManagerException>(() => mine.Manager.ExportGroupAsync(group.Id, pack + "2", null, World.Ct));
        Assert.False(File.Exists(pack + "2"));
    }

    [Theory(DisplayName = "坏了的话：别人做过手脚的分组文件改了玩家的存档、库或游戏")]
    [InlineData("changed-byte")]
    [InlineData("save-target")]
    [InlineData("escaping-target")]
    [InlineData("missing-file")]
    [InlineData("truncated")]
    [InlineData("broken-manifest")]
    public async Task Manipulated_packs_change_nothing(string trick)
    {
        await using var world = await World.CreateAsync(scenario: "pack-" + trick);
        var (group, members) = await SetUpGroup(world);
        var pack = Path.Combine(world.Sandbox.Root, "good.ronpack");
        await world.Manager.ExportGroupAsync(group.Id, pack, null, World.Ct);
        await world.Manager.DeleteGroupAsync(group.Id);
        foreach (var member in members) await world.Manager.RemoveModAsync(member.Id, World.Ct);
        await world.EnableAsync(await world.ImportAsync("intro"));
        await world.ApplyAsync();
        var evil = Path.Combine(world.Sandbox.Root, "evil.ronpack");
        Tamper(pack, evil, trick);
        var game = world.Snapshot();
        var library = TreeSnapshot.Capture(("library", world.Sandbox.LibraryRoot));

        // Only packed again, without a trick: must be readable, or the refusal below would prove nothing.
        var control = Path.Combine(world.Sandbox.Root, "control.ronpack");
        Tamper(pack, control, "none");
        await world.Manager.ReadPackAsync(control, World.Ct);

        await Assert.ThrowsAsync<ManagerException>(async () =>
        {
            var preview = await world.Manager.ReadPackAsync(evil, World.Ct);
            await world.Manager.ImportPackAsync(preview, "坏的", enable: true, trustCode: false, null, World.Ct);
        });
        Assert.Single(world.State.Mods);
        Assert.Empty(world.State.Groups);
        world.AssertUnchangedSince(game, "a refused pack");
        var left = TreeSnapshot.Capture(("library", world.Sandbox.LibraryRoot)).DifferencesFrom(library, compareFolders: false);
        Assert.True(left.Count == 0, "The library changed: " + TreeSnapshot.Format(left));
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    private static async Task<(ModGroup Group, ModPackage[] Members)> SetUpGroup(World world)
    {
        ModPackage[] members =
        [
            await world.ImportAsync("map"), await world.ImportAsync("voice-judge"), await world.ImportAsync("menu"),
            await world.ImportAsync("gunsounds-a"), await world.ImportAsync("gunsounds-b"), await world.ImportAsync("chinese"),
            await world.ImportAsync("vest"),
        ];
        await world.EnableAsync(members);
        return (await world.Manager.CreateGroupAsync("晚上一起玩", [.. members.Select(m => m.Id)]), members);
    }

    /// <summary>What mods put into the game, without the names of the ordered folders, which may differ between libraries.</summary>
    private static Dictionary<string, byte[]> Installed(World world) =>
        world.Snapshot().Files.Values
            .Where(f => world.Baseline.Find(f.Key) is not { } original || !original.SameBytes(f.Bytes))
            .ToDictionary(f => OrderedFolder().Replace(f.Key, "~mods/*/"), f => f.Bytes, StringComparer.Ordinal);

    [GeneratedRegex("~mods/[0-9]{4}-[^/]+/")]
    private static partial Regex OrderedFolder();

    internal static List<(string Name, byte[] Data)> ReadZip(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return [.. zip.Entries.Select(entry =>
        {
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return (entry.FullName, memory.ToArray());
        })];
    }

    /// <summary>Without compression: a pack that is compressed is refused whatever is in it.</summary>
    internal static void WriteZip(string path, IEnumerable<(string Name, byte[] Data)> entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            using var stream = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            stream.Write(data);
        }
    }

    private static void Tamper(string source, string destination, string trick)
    {
        var entries = ReadZip(source);
        var manifest = entries.FindIndex(e => e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        Assert.True(manifest >= 0, "No manifest found in the pack: " + string.Join(", ", entries.Take(5).Select(e => e.Name)));
        var victim = entries.FindIndex(e => e.Name.EndsWith("_WorldGen_155543.sav", StringComparison.Ordinal) || Encoding.UTF8.GetString(e.Data.AsSpan(0, Math.Min(200, e.Data.Length))).Contains("_WorldGen_155543.sav"));
        void ReplaceInManifest(string old, string replacement)
        {
            var text = Encoding.UTF8.GetString(entries[manifest].Data);
            Assert.True(text.Contains(old), $"\"{old}\" is not in the manifest, so this trick does nothing:{Environment.NewLine}{text[..Math.Min(1500, text.Length)]}");
            entries[manifest] = (entries[manifest].Name, Encoding.UTF8.GetBytes(text.Replace(old, replacement)));
        }
        switch (trick)
        {
            case "changed-byte":
                Assert.True(victim >= 0);
                entries[victim].Data[^1] ^= 0xFF;
                break;
            case "missing-file":
                Assert.True(victim >= 0);
                entries.RemoveAt(victim);
                break;
            case "save-target":
                ReplaceInManifest("SaveGames/Forest_House_WorldGen_155543.sav", "SaveGames/MetaGameProfile.sav");
                break;
            case "escaping-target":
                ReplaceInManifest("SaveGames/Forest_House_WorldGen_155543.sav", "SaveGames/../../../../escaped_WorldGen_1.sav");
                break;
            case "broken-manifest":
                entries[manifest] = (entries[manifest].Name, entries[manifest].Data[..(entries[manifest].Data.Length / 2)]);
                break;
        }
        WriteZip(destination, entries);
        if (trick == "truncated")
        {
            var bytes = File.ReadAllBytes(destination);
            File.WriteAllBytes(destination, bytes[..(bytes.Length * 2 / 3)]);
        }
    }
}

public sealed class NexusScenarios
{
    [Fact(DisplayName = "坏了的话：有新版本不提示，或断网时管理器用不了")]
    public async Task Update_check_and_offline()
    {
        await using var world = await World.CreateAsync();
        var mod = await world.ImportAsync("flashlight", InstallScenarios.AllOptions);
        world.App.Nexus.AddPage(1235, "Better Flashlight", (11, "1.0"), (12, "1.1"));
        var lookup = await world.Manager.LookupNexusAsync("https://www.nexusmods.com/readyornot/mods/1235?tab=files&file_id=12", World.Ct);
        Assert.Equal(mod.Id, lookup.InLibrary?.Id);
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.LookupNexusAsync("https://example.com/mods/1", World.Ct));

        await world.Manager.LinkNexusAsync(mod.Id, "https://www.nexusmods.com/readyornot/mods/1235?tab=files&file_id=11", World.Ct);
        await world.Manager.CheckUpdatesAsync(World.Ct);
        Assert.Equal(UpdateStatus.UpdateAvailable, world.State.Updates[mod.Id].Status);
        Assert.Contains("file_id=12", world.Manager.GetNexusPage(mod.Id)!.Query);

        world.App.Nexus.Offline = true;
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.CheckUpdatesAsync(World.Ct));
        Assert.Equal(UpdateStatus.UpdateAvailable, world.State.Updates[mod.Id].Status);
        await world.EnableAsync(mod);
        await world.ApplyAsync();

        await world.RestartAppAsync();
        Assert.True(world.State.Updates.GetValueOrDefault(mod.Id)?.Status == UpdateStatus.UpdateAvailable,
            $"The result of the last check is forgotten after a restart: {world.State.Updates.Count} known results, {world.App.Nexus.Requests} requests since the start.");
        await world.Manager.LinkNexusAsync(mod.Id, null, World.Ct);
        Assert.Null(world.Manager.GetNexusPage(mod.Id));
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：分组预览开着时文件被换成另一份，没看过的代码进了 mod 库")]
    public async Task A_group_file_that_was_replaced_after_the_preview_is_not_imported()
    {
        await using var friends = await World.CreateAsync(scenario: "pack-replaced");
        async Task<string> PackOf(string script)
        {
            await using var mine = await World.CreateAsync(scenario: "pack-replaced-" + script);
            var mod = await PartScenarios.DropAsync(mine, PartScenarios.Archive("Radio", 78, "1-0", ("Mods/Radio/Scripts/main.lua", script)));
            var group = await mine.Manager.CreateGroupAsync("G", [mod.Id]);
            var file = Path.Combine(friends.Sandbox.Root, script + ".ronpack");
            await mine.Manager.ExportGroupAsync(group.Id, file, null, World.Ct);
            return file;
        }
        var (seen, evil) = (await PackOf("seen"), await PackOf("evil"));
        var preview = await friends.Manager.ReadPackAsync(seen, World.Ct);
        File.Copy(evil, seen, overwrite: true);
        Assert.Contains("被改动过", (await Assert.ThrowsAsync<ManagerException>(() => friends.Manager.ImportPackAsync(preview, "G", enable: true, trustCode: true, null, World.Ct))).Message);
        Assert.Empty(friends.State.Mods);
        // Read again it is what is shown.
        await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(seen, World.Ct), "G", enable: false, trustCode: false, null, World.Ct);
        Assert.Single(friends.State.Mods);
    }
}
