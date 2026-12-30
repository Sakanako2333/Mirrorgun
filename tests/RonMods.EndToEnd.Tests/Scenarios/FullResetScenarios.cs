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
        $"{GameFolders.Binaries}/version.dll",
        $"{GameFolders.Fmod}/NewGun.bank",
        $"{GameFolders.Movies}/mine.mp4",
        "ReadyOrNot/Config/Difficulties/Hard.ini",
        "Engine/tool/readme.txt",
        "loose.txt",
    ];

    [Theory(DisplayName = "坏了的话：“还原成原版”后游戏里还有不属于原版的文件，或者少了原版的文件")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Full_reset(bool refreshWhileSteamWorks)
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
        output.WriteLine($"plan: ours {plan.OurFiles}; foreign: {string.Join(", ", plan.ExtraFiles)}; modified: {string.Join(", ", plan.ModifiedGameFiles)}; left alone: {string.Join(" | ", plan.LeftAlone)}");
        world.AssertUnchangedSince(before, "only planning a full reset");
        var forgotten = HandMade.Where(path => !plan.ExtraFiles.Any(f => f.Equals(path, StringComparison.OrdinalIgnoreCase) || f.EndsWith('/') && path.StartsWith(f, StringComparison.OrdinalIgnoreCase))).ToList();
        Assert.True(forgotten.Count == 0, "Not in the plan: " + string.Join(", ", forgotten));
        Assert.Contains(plan.ModifiedGameFiles, f => f.EndsWith("UI.bank", StringComparison.Ordinal));

        var result = await World.Within(world.Manager.FullResetAsync(plan.ExtraFiles, null, World.Ct), "FullResetAsync");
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

        world.AssertOriginalGame();
        Assert.Empty(world.State.SetAside);

        // The mods can be used again.
        await world.BackToModsAsync();
        world.Rebaseline();
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
        Assert.True(folders.Count == 0, $"The full reset left empty folders behind; an empty one below VO_MOD silences that character:{Environment.NewLine}{TreeSnapshot.Format(folders)}");

        void AssertNoAlarm(string when) =>
            Assert.True(world.State.Environment.Findings.All(f => f.Kind != EnvironmentFindingKind.GameFilesModified), $"False alarm {when}: {world.WhatThePlayerSees()}");
    }

    [Fact(DisplayName = "坏了的话：没给玩家看过的文件也被删掉")]
    public async Task Only_what_was_shown_is_deleted()
    {
        await using var world = await World.CreateAsync();
        foreach (var path in HandMade) FileTools.Write(world.Sandbox.GameFile(path), Bytes(path));
        await world.Manager.RefreshAsync(World.Ct);
        var before = world.Snapshot();
        var plan = await world.Manager.PlanFullResetAsync(World.Ct);
        world.App.Locator.GameRunning = true;
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.FullResetAsync(plan.ExtraFiles, null, World.Ct));
        world.App.Locator.GameRunning = false;
        await Assert.ThrowsAsync<ManagerException>(() => world.Manager.FullResetAsync([HandMade[0]], null, World.Ct));
        world.AssertUnchangedSince(before, "a reset that was refused");
        Assert.Equal(HandMade.Length, (await World.Within(world.Manager.FullResetAsync(plan.ExtraFiles, null, World.Ct), "FullResetAsync")).Deleted);
        world.AssertOriginalGame();
    }

    [Fact(DisplayName = "坏了的话：复制出来的和游戏里的不一样，或者复制时动了游戏里的文件")]
    public async Task A_copy_has_everything_and_changes_nothing()
    {
        await using var world = await World.CreateAsync(new SandboxOptions { WriteArchives = false });
        foreach (var path in HandMade) FileTools.Write(world.Sandbox.GameFile(path), Bytes(path));
        await world.Manager.RefreshAsync(World.Ct);
        var before = world.Snapshot();
        var plan = await world.Manager.PlanFullResetAsync(World.Ct);
        var copy = await World.Within(world.Manager.CopyExtraFilesAsync(plan.ExtraFiles, null, World.Ct), "CopyExtraFilesAsync");
        try
        {
            Assert.Equal((HandMade.Length, 0), (copy.Count, copy.Left.Count));
            world.AssertUnchangedSince(before, "copying");
            await World.Within(world.Manager.FullResetAsync(plan.ExtraFiles, null, World.Ct), "FullResetAsync");
            foreach (var path in HandMade) Assert.Equal(Bytes(path), File.ReadAllBytes(Path.Combine(copy.Folder, path)));
        }
        finally { FileTools.DeleteTree(copy.Folder); }

        // Stopped, nothing is left of it.
        var folders = Directory.GetDirectories(world.App.Locator.TempFolder, "Mirrorgun-*").Length;
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        FileTools.Write(world.Sandbox.GameFile(HandMade[0]), Bytes(HandMade[0]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => world.Manager.CopyExtraFilesAsync([HandMade[0]], null, cancel.Token));
        Assert.Equal(folders, Directory.GetDirectories(world.App.Locator.TempFolder, "Mirrorgun-*").Length);
    }

    /// <summary>One of our voices lies over the player's own. The player's is what will be deleted, so it is what they want a copy of.</summary>
    [Fact(DisplayName = "坏了的话：“先复制一份”复制到的是 mod 的文件，玩家自己被盖住的那份删掉就没了")]
    public async Task The_copy_is_of_what_will_be_deleted()
    {
        await using var world = await World.CreateAsync();
        const string voice = GameFolders.VoiceMod + "/SWATJudge/arrest_001.ogg";
        var own = Bytes("the player's own voice");
        FileTools.Write(world.Sandbox.GameFile(voice), own);
        var mod = await world.ImportAsync(new ModArchive("voice", "Voice-9200-1-0-1790000000.zip", "", [new("VO_MOD/SWATJudge/arrest_001.ogg", Bytes("the voice of a mod"), null, Place.NotInstalled)]));
        await world.EnableAsync(mod);
        await World.Within(world.Manager.ApplyAsync(null, World.Ct), "ApplyAsync");
        Assert.NotEqual(own, File.ReadAllBytes(world.Sandbox.GameFile(voice)));
        var plan = await world.Manager.PlanFullResetAsync(World.Ct);
        Assert.Contains(voice, plan.ExtraFiles);
        Assert.Equal(own.Length, plan.Entries.Single(e => e.Path == voice).Size);
        var copy = await world.Manager.CopyExtraFilesAsync(plan.ExtraFiles, null, World.Ct);
        Assert.Empty(copy.Left);
        Assert.Equal(own, File.ReadAllBytes(Path.Combine(copy.Folder, voice)));
        await world.Manager.FullResetAsync(plan.ExtraFiles, null, World.Ct);
        world.AssertOriginalGame();
        Assert.Equal(own, File.ReadAllBytes(Path.Combine(copy.Folder, voice)));
    }

    [Fact(DisplayName = "坏了的话：确认以后被换掉的文件照样被删，或者复制时漏掉的文件不说")]
    public async Task What_changed_after_it_was_shown_is_not_deleted_and_what_is_not_copied_is_named()
    {
        await using var world = await World.CreateAsync(new SandboxOptions { WriteArchives = false });
        foreach (var path in HandMade) FileTools.Write(world.Sandbox.GameFile(path), Bytes(path));
        await world.Manager.RefreshAsync(World.Ct);
        var plan = await world.Manager.PlanFullResetAsync(World.Ct);
        FileTools.Write(world.Sandbox.GameFile(HandMade[0]), Bytes("another one of the same name"));
        Assert.Contains("不一样了", (await Assert.ThrowsAsync<ManagerException>(() => world.Manager.FullResetAsync(plan.ExtraFiles, null, World.Ct))).Message);
        File.Delete(world.Sandbox.GameFile(HandMade[1]));
        var copy = await world.Manager.CopyExtraFilesAsync(plan.ExtraFiles, null, World.Ct);
        Assert.Equal(HandMade.Length - 1, copy.Count);
        Assert.StartsWith(HandMade[1], Assert.Single(copy.Left));
        plan = await world.Manager.PlanFullResetAsync(World.Ct);
        await world.Manager.FullResetAsync(plan.ExtraFiles, null, World.Ct);
        world.AssertOriginalGame();
    }

    /// <summary>Steam downloads again what it misses. What nobody could bring back has to stay.</summary>
    [Fact(DisplayName = "坏了的话：读不到 Steam 的清单时，认不出的文件没有删，或者连存档、原版的 pak 也删了")]
    public async Task Without_the_list_of_Steam()
    {
        await using var world = await World.CreateAsync(new SandboxOptions { WriteArchives = false, WriteDepotList = false });
        foreach (var path in HandMade) FileTools.Write(world.Sandbox.GameFile(path), Bytes(path));
        await world.Manager.RefreshAsync(World.Ct);
        var plan = await world.Manager.PlanFullResetAsync(World.Ct);
        Assert.False(plan.KnowsOriginals);
        Assert.All(HandMade.Where(p => !p.StartsWith("Engine/", StringComparison.Ordinal)), p => Assert.Contains(p, plan.ExtraFiles));
        Assert.DoesNotContain(plan.ExtraFiles, f => f.EndsWith(".exe", StringComparison.Ordinal) || (f.EndsWith("-Windows.pak", StringComparison.Ordinal) && !f.Contains("~mods")));
        await World.Within(world.Manager.FullResetAsync(plan.ExtraFiles, null, World.Ct), "FullResetAsync");
        // What Steam does then.
        foreach (var (path, bytes) in world.Sandbox.StockGameFiles())
            if (!File.Exists(world.Sandbox.GameFile(path))) FileTools.Write(world.Sandbox.GameFile(path), bytes);
        FileTools.DeleteTree(world.Sandbox.GameFile("Engine/tool"));
        world.AssertOriginalGame();
    }

    private static byte[] Bytes(string path) => path.EndsWith(".pak", StringComparison.Ordinal)
        ? ModArchiveCatalog.PakBytes("hand-made " + path, ModArchiveCatalog.RootMount, [$"ReadyOrNot/Content/Mods/Hand/{Path.GetFileNameWithoutExtension(path)}.uasset"], 8, null)
        : Content.Bytes(path, "hand-made " + path, 8);
}
