namespace RonMods.EndToEnd.Tests;

public sealed class FullResetScenarios(ITestOutputHelper output)
{
    private const string UiBank = $"{GameFolders.Fmod}/UI.bank";

    private static readonly string[] HandMade =
    [
        $"{GameFolders.Paks}/handmade_P.pak",
        $"{GameFolders.ManagedPaks}/loose.pak",
        $"{GameFolders.ManagedPaks}/some mod/nested.pak",
        $"{GameFolders.LogicMods}/BlueprintThing.pak",
        $"{GameFolders.VoiceMod}/SWATKing/hello_01.ogg",
        $"{GameFolders.VoiceMod}/SWATJudge/my_own_line.ogg",
        $"{GameFolders.Binaries}/dwmapi.dll",
        $"{GameFolders.Binaries}/ue4ss/UE4SS.dll",
        $"{GameFolders.Binaries}/ue4ss/UE4SS-settings.ini",
        $"{GameFolders.Binaries}/ue4ss/Mods/FreeCam/Scripts/main.lua",
        $"{RonbankPaths.ModBanks}/MyGun.bank",
        $"{GameFolders.Binaries}/Zoom.asi",
        $"{GameFolders.Binaries}/hid.dll",
        $"{GameFolders.Paks}/switched-off_P.pak.disabled",
    ];

    [Theory(DisplayName = "坏了的话：“还原成原版”后游戏里还有手动放的 mod，或者手动放的文件放不回来")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Full_reset_and_put_back(bool refreshWhileSteamWorks)
    {
        await using var world = await World.CreateAsync(scenario: $"reset-{refreshWhileSteamWorks}");
        var untouched = world.Baseline;
        await LibraryScenarios.InstallMix(world);
        foreach (var path in HandMade) FileTools.Write(world.Sandbox.GameFile(path), Bytes(path));
        FileTools.OverwriteInPlace(world.Sandbox.GameFile(UiBank), Content.Bytes(UiBank, "the player's UI.bank", 6), DateTime.UtcNow);
        await world.Manager.RefreshAsync(World.Ct);
        var before = world.Snapshot();
        var profile = world.State.ActiveProfile;

        var plan = await World.Within(world.Manager.PlanFullResetAsync(World.Ct), "PlanFullResetAsync");
        output.WriteLine($"plan: ours {plan.OurFiles}; foreign: {string.Join(", ", plan.ForeignFiles)}; modified: {string.Join(", ", plan.ModifiedGameFiles)}; left alone: {string.Join(" | ", plan.LeftAlone)}");
        world.AssertUnchangedSince(before, "only planning a full reset");
        var forgotten = HandMade.Where(path => !plan.ForeignFiles.Any(f => f.Equals(path, StringComparison.OrdinalIgnoreCase) || f.EndsWith('/') && path.StartsWith(f, StringComparison.OrdinalIgnoreCase))).ToList();
        Assert.True(forgotten.Count == 0, "Not in the plan: " + string.Join(", ", forgotten));
        Assert.Contains(plan.ModifiedGameFiles, f => f.EndsWith("UI.bank", StringComparison.Ordinal));

        var result = await World.Within(world.Manager.FullResetAsync(plan.ForeignFiles, null, World.Ct), "FullResetAsync");
        Assert.True(result.SteamStarted);
        Assert.Equal(1, world.App.Locator.Verifications);
        world.AssertVanillaProfile(profile);
        // Folders are checked at the end, so that a leftover one does not hide the rest of the scenario.
        var folders = world.Snapshot().Folders.Except(untouched.Folders).Order(StringComparer.Ordinal).ToList();
        var left = world.Snapshot().DifferencesFrom(untouched, compareFolders: false).Where(d => !(d.StartsWith("content changed", StringComparison.Ordinal) && d.Contains("/UI.bank"))).ToList();
        Assert.True(left.Count == 0, "Not only what Steam repairs is different from the untouched game:" + Environment.NewLine + TreeSnapshot.Format(left));

        // Steam downloads the original while the player may come back to the window, which refreshes the list.
        if (refreshWhileSteamWorks) await world.Manager.RefreshAsync(World.Ct);
        FileTools.OverwriteInPlace(world.Sandbox.GameFile(UiBank), world.Sandbox.StockGameFiles()[UiBank], DateTime.UtcNow);
        await world.Manager.RefreshAsync(World.Ct);
        Assert.Empty(world.Snapshot().DifferencesFrom(untouched, compareFolders: false));
        AssertNoAlarm("after Steam repaired the files");
        await world.RestartAppAsync();
        AssertNoAlarm("after a restart");

        var entry = Assert.Single(world.State.SetAside);
        await World.Within(world.Manager.PutBackAsync(entry.Id, null, World.Ct), "PutBackAsync");
        var expected = HandMade.Aggregate(untouched, (tree, path) => tree.With(Oracle.KeyOf(TargetRoot.Game, path), Bytes(path)));
        var differences = world.Snapshot().DifferencesFrom(expected);
        Assert.True(differences.Count == 0, "After putting the files back:" + Environment.NewLine + TreeSnapshot.Format(differences));
        Assert.Empty(world.State.SetAside);

        // The mods come back on top of the hand-made files, and a normal restore leaves those alone.
        await world.BackToModsAsync();
        world.Rebaseline();
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
        Assert.True(folders.Count == 0, $"The full reset left empty folders behind; an empty one below VO_MOD silences that character:{Environment.NewLine}{TreeSnapshot.Format(folders)}");

        void AssertNoAlarm(string when) =>
            Assert.True(world.State.Environment.Findings.All(f => f.Kind != EnvironmentFindingKind.GameFilesModified), $"False alarm {when}: {world.WhatThePlayerSees()}");
    }

    [Fact(DisplayName = "坏了的话：玩家没勾选的手动文件也被搬走，或放回时盖掉了新文件")]
    public async Task Only_the_selection_moves_and_a_taken_place_is_respected()
    {
        await using var world = await World.CreateAsync();
        foreach (var path in HandMade) FileTools.Write(world.Sandbox.GameFile(path), Bytes(path));
        await world.Manager.RefreshAsync(World.Ct);
        var before = world.Snapshot();
        world.App.Locator.GameRunning = true;
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.FullResetAsync([HandMade[0]], null, World.Ct));
        world.AssertUnchangedSince(before, "a reset refused because the game runs");
        world.App.Locator.GameRunning = false;

        var result = await World.Within(world.Manager.FullResetAsync([HandMade[0]], null, World.Ct), "FullResetAsync");
        var key = Oracle.KeyOf(TargetRoot.Game, HandMade[0]);
        world.AssertUnchangedSince(before.Without(key), "setting aside one file");

        var newer = Bytes("a newer file in the same place");
        FileTools.Write(world.Sandbox.GameFile(HandMade[0]), newer);
        await World.Within(world.Manager.PutBackAsync(result.SetAside!.Id, null, World.Ct), "PutBackAsync");
        world.AssertUnchangedSince(before.With(key, newer), "putting back onto a taken place");
        world.AssertSurvives(Bytes(HandMade[0]), "The file whose place was taken");
        Assert.Single(world.State.SetAside);
        output.WriteLine("notices: " + string.Join(" | ", world.State.Notices));
        File.Delete(world.Sandbox.GameFile(HandMade[0]));
        await World.Within(world.Manager.PutBackAsync(result.SetAside.Id, null, World.Ct), "PutBackAsync");
        world.AssertUnchangedSince(before, "putting it back once the place is free");
    }

    private static byte[] Bytes(string path) => path.EndsWith(".pak", StringComparison.Ordinal)
        ? ModArchiveCatalog.PakBytes("hand-made " + path, ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/Mods/Hand/{Path.GetFileNameWithoutExtension(path)}.uasset"], 8, null)
        : Content.Bytes(path, "hand-made " + path, 8);
}
