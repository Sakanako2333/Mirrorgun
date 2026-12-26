using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace RonMods.EndToEnd.Tests;

/// <summary>Packs with code from somebody else, libraries of the version before UE4SS, and players who do not use it at all.</summary>
public sealed class ScriptPackScenarios(ITestOutputHelper output)
{
    /// <summary>A player with UE4SS exports a group with a script mod they changed, a mixed mod and a plain pak.</summary>
    private static async Task<string> ExportAsync(World mine, string folder)
    {
        await mine.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        ModPackage[] mods = [await mine.ImportAsync("mixed"), await mine.ImportAsync("scripts"), await mine.ImportAsync("flashlight")];
        await mine.EnableAsync(mods);
        await mine.ApplyAsync();
        PlayerFileScenarios.EditAll(mine);
        var group = await mine.Manager.CreateGroupAsync("带脚本的", [.. mods.Select(m => m.Id)]);
        var pack = Path.Combine(folder, "带脚本的.ronpack");
        await mine.Manager.ExportGroupAsync(group.Id, pack, null, World.Ct);
        return pack;
    }

    [Theory(DisplayName = "坏了的话：朋友分享的脚本没问过就在我电脑上运行，或者把他的私人设置和 UE4SS 一起带了过来")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_code_runs_only_when_trusted(bool trust)
    {
        await using var mine = await World.CreateAsync(scenario: "code-mine-" + trust);
        await using var friends = await World.CreateAsync(scenario: "code-friend-" + trust);
        var pack = await ExportAsync(mine, friends.Sandbox.Root);
        var packed = GroupScenarios.ReadZip(pack);
        Assert.DoesNotContain(packed, e => e.Name.EndsWith("dwmapi.dll", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith("UE4SS.dll", StringComparison.OrdinalIgnoreCase));
        foreach (var edit in mine.Edits.All) Assert.DoesNotContain(packed, e => e.Data.AsSpan().SequenceEqual(edit.Bytes));

        await friends.ImportAsync(ScriptArchives.Small(Ue4ssLayout.Old));
        var preview = await friends.Manager.ReadPackAsync(pack, World.Ct);
        Assert.Equal([true, true, false], preview.Mods.Select(m => m.Mod.HasCode));
        await friends.Manager.ImportPackAsync(preview, "带脚本的", enable: true, trustCode: trust, null, World.Ct);
        Assert.Equal([trust, trust, true], preview.Mods.Select(m => friends.State.Mods.Single(r => r.Mod.Name == m.Mod.Name).Enabled));
        friends.AssertPristine("importing a pack before apply");
        await friends.ApplyAsync();
        Assert.Equal(trust, File.Exists(friends.Sandbox.GameFile($"{Ue4ssPaths.ModsRoot(Ue4ssLayout.Old)}/TacMenu/Scripts/main.lua")));
        // The same mod by both ways of getting it is one mod.
        Assert.All((await friends.Manager.ReadPackAsync(pack, World.Ct)).Mods, m => Assert.Equal(PackModStatus.AlreadyInLibrary, m.Status));
        await friends.RestoreAsync();
        await mine.RestoreAsync();
        friends.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：分享包冒充我已经有的 mod，换成别的代码后悄悄生效")]
    public async Task Changed_code_under_a_known_name_stays_off()
    {
        await using var world = await World.CreateAsync();
        var pack = await ExportAsync(world, world.Sandbox.Root);
        var before = world.Snapshot();
        var entries = GroupScenarios.ReadZip(pack);
        var main = entries.FindIndex(e => e.Name.StartsWith("mods/0/", StringComparison.Ordinal) && e.Name.EndsWith("main.lua", StringComparison.Ordinal));
        var original = Convert.ToHexString(SHA256.HashData(entries[main].Data));
        entries[main].Data[^3] ^= 1;
        var hashes = entries.FindIndex(e => e.Name == "hashes.json");
        var text = Encoding.UTF8.GetString(entries[hashes].Data);
        Assert.Contains(original, text, StringComparison.OrdinalIgnoreCase);
        entries[hashes] = ("hashes.json", Encoding.UTF8.GetBytes(text.Replace(original, Convert.ToHexString(SHA256.HashData(entries[main].Data)).ToLowerInvariant(), StringComparison.OrdinalIgnoreCase)));
        var evil = Path.Combine(world.Sandbox.Root, "evil.ronpack");
        GroupScenarios.WriteZip(evil, entries);

        var preview = await world.Manager.ReadPackAsync(evil, World.Ct);
        Assert.Equal([PackModStatus.OtherVersionInLibrary, PackModStatus.AlreadyInLibrary, PackModStatus.AlreadyInLibrary], preview.Mods.Select(m => m.Status));
        await world.Manager.ImportPackAsync(preview, "坏的", enable: true, trustCode: false, null, World.Ct);
        Assert.Equal(4, world.State.Mods.Count);
        Assert.Single(world.State.Mods, r => !r.Enabled);
        await world.ApplyAsync();
        world.AssertUnchangedSince(before, "importing changed code without trusting it");
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：做过手脚的分享包把文件写到 UE4SS 本体、别人的脚本或游戏目录里")]
    [InlineData("control")]
    [InlineData("proxy")]
    [InlineData("bundled-script")]
    [InlineData("bundled-short-name")]
    [InlineData("old-layout")]
    [InlineData("escape")]
    [InlineData("loader-kind")]
    [InlineData("old-format")]
    [InlineData("logicmod-elsewhere")]
    [InlineData("other-extension")]
    [InlineData("document-with-target")]
    public async Task Manipulated_script_packs_change_nothing(string trick)
    {
        await using var mine = await World.CreateAsync(scenario: "trick-mine-" + trick);
        await using var world = await World.CreateAsync(scenario: "trick-" + trick);
        var entries = GroupScenarios.ReadZip(await ExportAsync(mine, world.Sandbox.Root));
        var at = entries.FindIndex(e => e.Name == "manifest.json");
        var manifest = JsonNode.Parse(entries[at].Data)!;
        var files = manifest["mods"]![0]!["files"]!.AsArray();
        JsonNode Of(string end) => files.Single(f => f!["path"]!.GetValue<string>().EndsWith(end, StringComparison.Ordinal))!;
        var mods = Ue4ssPaths.ModsRoot(Ue4ssLayout.New);
        switch (trick)
        {
            case "proxy": Of("main.dll")["target"] = Ue4ssPaths.Proxy; break;
            case "bundled-script": Of("main.lua")["target"] = mods + "/BPModLoaderMod/Scripts/main.lua"; break;
            case "bundled-short-name": Of("main.lua")["target"] = mods + "/BPMODL~1/Scripts/main.lua"; break;
            case "old-layout": Of("main.lua")["target"] = Ue4ssPaths.ModsRoot(Ue4ssLayout.Old) + "/TacMenu/Scripts/main.lua"; break;
            case "escape": Of("main.lua")["target"] = mods + "/TacMenu/../../../main.lua"; break;
            case "loader-kind": Of("main.dll")["kind"] = "Ue4ssCore"; break;
            case "old-format": manifest["formatVersion"] = 1; break;
            case "logicmod-elsewhere": files.Single(f => f!["kind"]!.GetValue<string>() == "LogicModPak")!["target"] = GameFolders.Paks + "/pakchunk0-Windows.pak"; break;
            case "other-extension": Of("main.lua")["target"] = mods + "/TacMenu/dlls/evil.dll"; break;
            case "document-with-target": Of("main.lua")["kind"] = "Document"; break;
        }
        entries[at] = ("manifest.json", Encoding.UTF8.GetBytes(manifest.ToJsonString()));
        var pack = Path.Combine(world.Sandbox.Root, trick + ".ronpack");
        GroupScenarios.WriteZip(pack, entries);
        if (trick == "control")
        {
            Assert.Equal(3, (await world.Manager.ReadPackAsync(pack, World.Ct)).Mods.Count);
            return;
        }
        var library = world.SnapshotOwnData();
        var error = await Assert.ThrowsAsync<ManagerException>(async () =>
        {
            var preview = await world.Manager.ReadPackAsync(pack, World.Ct);
            await world.Manager.ImportPackAsync(preview, "坏的", enable: true, trustCode: true, null, World.Ct);
        });
        output.WriteLine(error.Message);
        Assert.Empty(world.State.Mods);
        world.AssertPristine("a refused pack");
        Assert.Empty(world.SnapshotOwnData().DifferencesFrom(library, compareFolders: false));
        world.AssertNothingElseWasTouched();
    }

    [Theory(DisplayName = "坏了的话：升级管理器后，旧库里的混合 mod 只装了一半，或者重新导入也不管用")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_library_of_the_version_before(bool wasInstalled)
    {
        await using var world = await World.CreateAsync(scenario: "upgrade-" + wasInstalled);
        // That version installed the pak alone. Without UE4SS here a pak-only import gives the same records.
        var full = world.Sandbox.Archive("mixed");
        var mod = await world.ImportAsync(full with { Entries = [.. full.Entries.Where(e => e.Kind == FileKind.Pak)] });
        await world.EnableAsync(mod);
        if (wasInstalled) await world.ApplyAsync();
        await world.CloseAppAsync();
        // It kept the names of what it did not install, without a target, and had none of the new fields.
        foreach (var file in new[] { Path.Combine(world.Sandbox.DataRoot, "library.json"), Path.Combine(world.Sandbox.LibraryRoot, "mods", mod.FolderName, "ronmods-mod.json") })
        {
            Assert.True(File.Exists(file), "Not found: " + file + "; there are " + string.Join(", ", world.SnapshotOwnData().Files.Keys.Where(k => k.EndsWith(".json", StringComparison.Ordinal))));
            var json = JsonNode.Parse(File.ReadAllBytes(file))!;
            var entry = (json["mod"] ?? json["mods"]![0])!.AsObject();
            entry.Remove("parts");
            entry.Remove("ue4ss");
            var files = entry["files"]!.AsArray();
            foreach (var old in files) foreach (var name in new[] { "part", "editable", "generated", "sha256" }) old!.AsObject().Remove(name);
            foreach (var e in full.Entries.Where(e => e.Kind != FileKind.Pak))
                files.Add(new JsonObject { ["path"] = e.Path, ["kind"] = e.Kind!.Value.ToString(), ["targetRoot"] = null, ["target"] = null, ["size"] = e.Data.Length, ["selected"] = false });
            File.WriteAllText(file, json.ToJsonString());
        }
        await world.StartAppAsync();
        output.WriteLine($"{world.Row(mod).Blocked}; {world.WhatThePlayerSees()}");
        Assert.Equal(BlockReason.ReimportNeeded, world.Row(mod).Blocked?.Reason);
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        world.AssertPristine("a mod that has to be imported again");
        Assert.Equal(mod.Id, (await world.ImportAsync("mixed", replaceExisting: true)).Id);
        await world.ApplyAsync();
        world.AssertInstalledWhereTheGameLooks(world.Row(mod).Mod, "mixed");
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：只用普通 pak 的玩家被 UE4SS 的提示打扰，或多出一堆相关文件夹")]
    public async Task A_player_without_scripts_notices_nothing()
    {
        await using var world = await World.CreateAsync();
        var mods = await LibraryScenarios.InstallMix(world);
        var group = await world.Manager.CreateGroupAsync("普通", [.. mods.Select(m => m.Id)]);
        var pack = Path.Combine(world.Sandbox.Root, "plain.ronpack");
        await world.Manager.ExportGroupAsync(group.Id, pack, null, World.Ct);
        Assert.Contains("\"formatVersion\":1", Encoding.UTF8.GetString(GroupScenarios.ReadZip(pack).Single(e => e.Name == "manifest.json").Data).Replace(" ", ""));
        Silent("after apply");
        await world.RestartAppAsync();
        Silent("after a restart");
        await world.RestoreAsync();
        Silent("after restore");
        await world.Manager.FullResetAsync((await world.Manager.PlanFullResetAsync(World.Ct)).ForeignFiles, null, World.Ct);
        Silent("after a full reset");
        await using (var session = await world.Manager.BeginImportAsync([world.Sandbox.ArchivePath("flashlight-v2")], World.Ct))
        {
            Assert.False(session.CanUseBundledLoader);
            Assert.DoesNotContain(session.Analysis.Issues, i => i.Code is IssueCode.ContainsCode or IssueCode.NeedsUe4ss or IssueCode.BundledUe4ss);
        }
        var left = world.SnapshotOwnData();
        Assert.DoesNotContain(left.Folders.Concat(left.Files.Keys), k => k.Contains("ue4ss", StringComparison.OrdinalIgnoreCase) || k.Contains("player-files"));

        void Silent(string when)
        {
            var said = world.State.Notices.Concat(world.State.Environment.Findings.Select(f => f.Message)).Where(t => t.Contains("UE4SS", StringComparison.OrdinalIgnoreCase) || t.Contains("脚本")).ToList();
            Assert.True(said.Count == 0, $"UE4SS is mentioned {when}: {string.Join(" | ", said)}");
            Assert.Equal((0, (ModPackage?)null, Ue4ssOwner.None), (world.State.Ue4ss.NeededBy, world.State.Ue4ss.Loader, world.State.Ue4ss.Game.Owner));
            Assert.Empty(world.State.StoredPlayerFiles);
            Assert.DoesNotContain(world.State.Mods, r => r.Blocked is not null);
            Assert.Empty(world.State.Preview.PlayerFiles);
        }
    }
}
