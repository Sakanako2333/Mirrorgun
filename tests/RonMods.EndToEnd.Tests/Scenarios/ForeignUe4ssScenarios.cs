using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>A UE4SS that is in the game already belongs to somebody else and is never changed.</summary>
public sealed class ForeignUe4ssScenarios(ITestOutputHelper output)
{
    private static void Put(World world, string win64Path, byte[] bytes) => FileTools.Write(world.Sandbox.GameFile(ScriptArchives.Win64 + win64Path), bytes);

    private static void PutUe4ss(World world, Ue4ssLayout layout, bool bpModLoaderOn = true, bool vortex = false)
    {
        var files = ScriptArchives.LoaderFiles("by hand", layout, bpModLoaderOn: bpModLoaderOn);
        foreach (var (path, bytes) in files) Put(world, path, bytes);
        if (vortex)
            Put(world, "vortex.deployment.json", Encoding.UTF8.GetBytes("""{"version":1,"instance":"x","deploymentMethod":"hardlink_activator","files":[""" +
                string.Join(",", files.Keys.Select(p => $$"""{"relPath":"{{p.Replace("/", "\\\\")}}","source":"UE4SS","time":1}""")) + "]}"));
    }

    private static byte[] Own(string path) => Content.Bytes(path, "by hand " + path, 4);

    /// <summary>What the player already had: a script mod of their own beside UE4SS, with its own settings and log.</summary>
    private static void PutOwnMods(World world, Ue4ssLayout layout)
    {
        var root = layout == Ue4ssLayout.New ? "ue4ss/" : "";
        foreach (var path in new[] { "Mods/Theirs/Scripts/main.lua", "Mods/Theirs/config.ini", "Mods/Theirs/enabled.txt", "Mods/shared/TheirLib.lua", "UE4SS.log" }) Put(world, root + path, Own(root + path));
    }

    /// <summary>Nothing is written beside mods of Vortex, until the player says that Vortex is gone and its records are left over.</summary>
    private static async Task UnlockAsync(World world)
    {
        var before = world.Snapshot();
        var refused = await Assert.ThrowsAsync<ManagerException>(() => world.Manager.ApplyAsync(null, World.Ct));
        Assert.Contains("Vortex", refused.Message);
        world.AssertUnchangedSince(before, "a refused apply");
        await world.Manager.UpdateSettingsAsync(s => s with { IgnoredVortexRecords = VortexRecords.NameOf(VortexRecords.In(world.State.Environment)) });
    }

    [Theory(DisplayName = "坏了的话：玩家自己（或 Vortex）装的 UE4SS 和里面的 mod 被管理器改了")]
    [InlineData(Ue4ssLayout.New, false, true)]
    [InlineData(Ue4ssLayout.New, false, false)]
    [InlineData(Ue4ssLayout.Old, false, true)]
    [InlineData(Ue4ssLayout.Old, false, false)]
    [InlineData(Ue4ssLayout.New, true, false)]
    [InlineData(Ue4ssLayout.Old, true, true)]
    public async Task An_existing_UE4SS_is_used_and_stays_untouched(Ue4ssLayout layout, bool vortex, bool bpModLoaderOn)
    {
        await using var world = await World.CreateAsync(start: false, scenario: $"theirs-{layout}-{vortex}-{bpModLoaderOn}");
        PutUe4ss(world, layout, bpModLoaderOn, vortex);
        PutOwnMods(world, layout);
        world.Rebaseline();
        await world.StartAppAsync();
        Assert.Equal((vortex ? Ue4ssOwner.Vortex : Ue4ssOwner.ByHand, layout), (world.State.Ue4ss.Game.Owner, world.State.Ue4ss.Game.Layout!.Value));
        var mod = await world.ImportAsync("mixed");
        // The UE4SS in this archive must not be offered, and never lands on top of theirs.
        await using (var session = await world.Manager.BeginImportAsync([world.Sandbox.ArchivePath("ue4ss")], World.Ct)) Assert.False(session.CanUseBundledLoader);
        var bundled = await world.ImportAsync("ue4ss");
        Assert.Null(world.State.Ue4ss.Loader);
        var scripts = await world.ImportAsync("scripts");
        await world.EnableAsync(mod, bundled, scripts);
        if (vortex) await UnlockAsync(world);
        await world.ApplyAsync();
        Assert.DoesNotContain(world.State.Mods, r => r.Blocked is not null);

        PlayerFileScenarios.EditAll(world);
        await world.ImportAsync("mixed-v2", replaceExisting: true);
        // A copy of our own in the library changes nothing while theirs is there.
        await world.ImportAsync(ScriptArchives.Small(layout == Ue4ssLayout.New ? Ue4ssLayout.Old : Ue4ssLayout.New));
        await world.ApplyAsync();
        await world.DisableAsync(mod);
        await world.ApplyAsync();
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        await world.RestartAppAsync();
        await world.RemoveAsync(scripts);
        await world.ApplyAsync();
        await world.RestoreAsync();
        await world.BackToModsAsync();
        await world.ApplyAsync();

        var plan = await world.Manager.PlanFullResetAsync(World.Ct);
        output.WriteLine($"foreign: {string.Join(", ", plan.ForeignFiles)}; left alone: {string.Join(" | ", plan.LeftAlone)}");
        Assert.DoesNotContain(plan.ForeignFiles, f => f.Contains("TacMenu"));
        await world.Manager.FullResetAsync(plan.ForeignFiles, null, World.Ct);
        world.Edits.Settle(ScriptPlan.Nothing);
        world.AssertEditsKept("a full reset");
        if (vortex) Assert.True(world.Snapshot().Find($"game/{ScriptArchives.Win64}dwmapi.dll") is not null, "Files of Vortex were moved.");
        if (world.State.SetAside.Count > 0) await world.Manager.PutBackAsync(Assert.Single(world.State.SetAside).Id, null, World.Ct);
        world.AssertPristine("a full reset, and everything put back");
        world.AssertNothingElseWasTouched();
    }

    [Theory(DisplayName = "坏了的话：新旧两份 UE4SS 混在一起时，管理器往里面再装一份，或接管之后放不回去")]
    [InlineData("both")]
    [InlineData("no-proxy")]
    [InlineData("old-proxy")]
    [InlineData("vortex-both")]
    [InlineData("other-tool")]
    public async Task A_broken_UE4SS_is_taken_over_only_when_asked(string how)
    {
        await using var world = await World.CreateAsync(start: false, scenario: "broken-" + how);
        if (how == "other-tool") Put(world, "dwmapi.dll", Own("dwmapi.dll"));
        else
        {
            PutUe4ss(world, Ue4ssLayout.New, vortex: how == "vortex-both");
            PutOwnMods(world, Ue4ssLayout.New);
        }
        if (how is "both" or "vortex-both") foreach (var (path, bytes) in ScriptArchives.LoaderFiles("older", Ue4ssLayout.Old).Where(f => f.Key != "dwmapi.dll")) Put(world, path, bytes);
        if (how == "no-proxy") File.Delete(world.Sandbox.GameFile(Ue4ssPaths.Proxy));
        if (how == "old-proxy") Put(world, "dwmapi.dll", new byte[58_368]);
        world.Rebaseline();
        var theirs = world.Baseline;
        await world.StartAppAsync();
        await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        var mod = await world.ImportAsync("mixed");
        var pak = await world.ImportAsync("flashlight");
        await world.EnableAsync(mod, pak);
        if (how == "vortex-both") await UnlockAsync(world);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.Equal(BlockReason.Ue4ssBroken, world.Row(mod).Blocked?.Reason);
        Assert.True(world.Row(pak).Applied);
        output.WriteLine(world.Row(mod).Blocked!.Message);
        // Nothing of the mod is in the game, and what was there before is unchanged.
        var blocked = world.Snapshot();
        Assert.DoesNotContain(blocked.Files.Keys, k => k.Contains("TacMenu"));
        Assert.All(theirs.Files, f => Assert.True(blocked.Find(f.Key)?.SameBytes(f.Value.Bytes)));

        if (how is "vortex-both" or "other-tool")
        {
            Assert.False(world.State.Ue4ss.CanTakeOver);
            await Assert.ThrowsAsync<ManagerException>(() => world.Manager.TakeOverUe4ssAsync(null, World.Ct));
            world.AssertUnchangedSince(blocked, "a refused take-over");
            await world.RestoreAsync();
            return;
        }
        Assert.True(world.State.Ue4ss.CanTakeOver);
        await world.Manager.TakeOverUe4ssAsync(null, World.Ct);
        Assert.Contains(world.State.Notices, n => n.Contains("Theirs"));
        // What the take-over left is the new "before".
        await world.DisableAsync(mod, pak);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        world.Rebaseline();
        Assert.DoesNotContain(world.Baseline.Files.Keys, k => k.Contains("ue4ss", StringComparison.OrdinalIgnoreCase) || k.Contains("/Win64/Mods/"));
        await world.EnableAsync(mod, pak);
        await world.ApplyAsync();
        PlayerFileScenarios.EditAll(world);

        var entry = Assert.Single(world.State.SetAside);
        if (how == "both")
        {
            // Put back while ours is there: every file of theirs still exists, and ours can still be taken out.
            await world.Manager.PutBackAsync(entry.Id, null, World.Ct);
            foreach (var file in theirs.Files.Values.Where(f => f.Bytes.Length > 0)) world.AssertSurvives(file.Bytes, "Put back beside ours: " + file.Key);
            output.WriteLine($"put back beside ours: {world.State.Ue4ss.Game}, still set aside {world.State.SetAside.Count}, {world.WhatThePlayerSees()}");
        }
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        foreach (var rest in world.State.SetAside.ToList()) await world.Manager.PutBackAsync(rest.Id, null, World.Ct);
        Assert.True(world.State.SetAside.Count == 0, "Not everything went back: " + string.Join(", ", world.State.SetAside.SelectMany(s => s.Files)) + " " + world.WhatThePlayerSees());
        var differences = world.Snapshot().DifferencesFrom(theirs);
        Assert.True(differences.Count == 0, "After taking over and putting back:" + Environment.NewLine + TreeSnapshot.Format(differences));
        world.Edits.Settle(ScriptPlan.Nothing);
        world.AssertEditsKept("taking over and putting back");
    }

    [Theory(DisplayName = "坏了的话：玩家自己放的同名脚本文件夹被覆盖时没有备份，停用后换不回来，或者他后来改的丢了")]
    [InlineData(Ue4ssLayout.New)]
    [InlineData(Ue4ssLayout.Old)]
    public async Task A_folder_of_the_same_name_makes_room_and_comes_back(Ue4ssLayout layout)
    {
        await using var world = await World.CreateAsync(start: false, scenario: "taken-" + layout);
        PutUe4ss(world, layout);
        PutOwnMods(world, layout);
        var folder = (layout == Ue4ssLayout.New ? "ue4ss/" : "") + "Mods/TacMenu/";
        foreach (var path in new[] { "Scripts/main.lua", "Scripts/config.lua", "notes.txt" }) Put(world, folder + path, Own(folder + path));
        world.Rebaseline();
        var theirs = world.Baseline;
        await world.StartAppAsync();
        var mod = await world.ImportAsync("mixed");
        await world.EnableAsync(mod);
        Assert.Contains(world.State.Preview.Steps, s => s.BacksUpOriginal && s.Target.RelativePath.EndsWith("TacMenu/Scripts/main.lua", StringComparison.Ordinal));
        await world.ApplyAsync();
        Assert.True(world.Row(mod) is { Applied: true, Blocked: null });
        // What has no counterpart in the mod does not move.
        Assert.Equal(Own(folder + "notes.txt"), File.ReadAllBytes(world.Sandbox.GameFile($"{GameFolders.Binaries}/{folder}notes.txt")));
        PlayerFileScenarios.EditAll(world);
        await world.RestoreAsync();
        Assert.Empty(world.State.SetAside);
        var differences = world.Snapshot().DifferencesFrom(theirs);
        Assert.True(differences.Count == 0, TreeSnapshot.Format(differences));
    }

    [Fact(DisplayName = "坏了的话：玩家手动解压过同一个 mod，接手后再还原，原来的 UE4SS 或日志没了")]
    public async Task The_same_mod_installed_by_hand_is_taken_over()
    {
        await using var world = await World.CreateAsync(start: false);
        PutUe4ss(world, Ue4ssLayout.New);
        foreach (var entry in world.Sandbox.Archive("mixed").Entries.Where(e => e.Kind == FileKind.Ue4ssMod)) FileTools.Write(world.Sandbox.GameFile(entry.Target!), entry.Data);
        Put(world, "ue4ss/Mods/TacMenu/run.log", Own("run.log"));
        await world.StartAppAsync();
        var mod = await world.ImportAsync("mixed");
        await world.EnableAsync(mod);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.True(world.Row(mod).Applied);
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        var log = world.Edits.Everywhere().WithContent(Own("run.log")).Select(f => f.Key).ToList();
        output.WriteLine("the log is at " + string.Join(", ", log));
        Assert.Single(log);
        foreach (var (path, bytes) in ScriptArchives.LoaderFiles("by hand", Ue4ssLayout.New))
            Assert.True(world.Snapshot().Find($"game/{ScriptArchives.Win64}{path}")?.SameBytes(bytes), path + " of the UE4SS put in by hand changed.");
    }

    [Theory(DisplayName = "坏了的话：玩家把另一份 UE4SS 直接解压盖在管理器装的上面，之后还原不干净或他的文件没了")]
    [InlineData(Ue4ssLayout.New)]
    [InlineData(Ue4ssLayout.Old)]
    public async Task Another_UE4SS_copied_over_ours(Ue4ssLayout layout)
    {
        await using var world = await World.CreateAsync(scenario: "over-ours-" + layout);
        var mod = await PlayerFileScenarios.SetUpAsync(world);
        // The log and, in the same layout, the settings the player had are overwritten by their own hand.
        var mine = world.Edits.All.Where(f => f.Folder != ScriptPlan.LoaderFolder || layout == Ue4ssLayout.Old).ToList();
        var copied = ScriptArchives.LoaderFiles("copied", layout);
        foreach (var (path, bytes) in copied) Put(world, path, bytes);
        PutOwnMods(world, layout);
        await world.Manager.RefreshAsync(World.Ct);
        output.WriteLine($"{world.State.Ue4ss.Game}, {world.Row(mod).Blocked}, {world.WhatThePlayerSees()}");
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        output.WriteLine($"after apply: {world.State.Ue4ss.Game}, {world.Row(mod).Blocked}, {world.WhatThePlayerSees()}");
        NothingLost("apply");
        await World.Within(world.Manager.RestoreAllAsync(null, World.Ct), "RestoreAllAsync");
        NothingLost("restore");
        var plan = await world.Manager.PlanFullResetAsync(World.Ct);
        await world.Manager.FullResetAsync(plan.ForeignFiles, null, World.Ct);
        NothingLost("a full reset");
        world.AssertPristine("a full reset");

        void NothingLost(string after)
        {
            var tree = world.Edits.Everywhere();
            foreach (var file in mine) Assert.True(tree.WithContent(file.Bytes).Count() == 1, $"After {after}, {file} exists {tree.WithContent(file.Bytes).Count()} times.");
            foreach (var (path, bytes) in copied) Assert.True(tree.WithContent(bytes).Any(), $"After {after}, {path} of the copied UE4SS is gone.");
            var root = layout == Ue4ssLayout.New ? "ue4ss/" : "";
            foreach (var path in new[] { "Mods/Theirs/Scripts/main.lua", "Mods/Theirs/config.ini", "Mods/shared/TheirLib.lua" }) Assert.True(tree.WithContent(Own(root + path)).Any(), $"After {after}, {path} is gone.");
        }
    }

    [Fact(DisplayName = "坏了的话：玩家放进管理器装的 UE4SS 里的脚本 mod，在停用或还原时被删掉")]
    public async Task Own_script_mods_beside_ours_stay()
    {
        await using var world = await World.CreateAsync();
        var mod = await PlayerFileScenarios.SetUpAsync(world);
        foreach (var path in new[] { "ue4ss/Mods/Theirs/Scripts/main.lua", "ue4ss/Mods/Theirs/config.ini", "ue4ss/Mods/shared/TheirLib/lib.lua" })
        {
            Put(world, path, Own(path));
            world.RebaselineFile($"game/{ScriptArchives.Win64}{path}", Own(path));
        }
        await world.Manager.RefreshAsync(World.Ct);
        Assert.False(world.State.Preview.NeedsApply);
        await world.DisableAsync(mod);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.Contains(world.State.Notices, n => n.Contains("Theirs"));
        world.Edits.Settle(ScriptPlan.Nothing);
        world.AssertApplied("switching ours off");
        world.AssertEditsKept("switching ours off");
        await world.EnableAsync(mod);
        await world.ApplyAsync();
        await world.RestoreAsync();
    }

    [Theory(DisplayName = "坏了的话：杀毒软件拿走了 UE4SS 的 dll，管理器说一切正常，或者再也装不好")]
    [InlineData("game")]
    [InlineData("library")]
    [InlineData("mod")]
    public async Task A_virus_scanner_takes_a_dll(string from)
    {
        await using var world = await World.CreateAsync(scenario: "scanner-" + from);
        var mod = await PlayerFileScenarios.SetUpAsync(world);
        if (from == "game")
        {
            File.Delete(world.Sandbox.GameFile(Ue4ssPaths.Proxy));
            await world.Manager.RefreshAsync(World.Ct);
            Assert.Contains(world.State.Notices, n => n.Contains("dwmapi.dll"));
            Assert.Null(world.Row(mod).Blocked);
            await world.ApplyAsync();
            await world.RestoreAsync();
            return;
        }
        var folder = Path.Combine(world.Sandbox.LibraryRoot, from == "library" ? "ue4ss" : Path.Combine("mods", mod.FolderName));
        File.Delete(Directory.GetFiles(folder, from == "library" ? "dwmapi.dll" : "main.dll", SearchOption.AllDirectories).Single());
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Equal(from == "library" ? BlockReason.Ue4ssMissing : BlockReason.ReimportNeeded, world.Row(mod).Blocked?.Reason);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        world.Edits.Settle(ScriptPlan.Nothing);
        world.AssertEditsKept("a dll that is gone from the library");
        if (from == "library") await world.ImportAsync(ScriptArchives.Small(Ue4ssLayout.New));
        else await world.ImportAsync("mixed", replaceExisting: true);
        await world.ApplyAsync();
        await world.RestoreAsync();
    }
}
