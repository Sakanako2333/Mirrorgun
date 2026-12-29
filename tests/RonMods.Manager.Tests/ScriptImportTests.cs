using RonMods.Contracts;

namespace RonMods.Manager.Tests;

public class ScriptImportTests : TestBase
{
    private async Task<ModPackage> Import(params (string, string)[] files)
    {
        await using var session = await M.BeginImportAsync([W.Archive("Mod.zip", files)], Ct);
        return await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
    }

    private static string[] Generated(ModPackage mod) => mod.Files.Where(f => f.Generated).Select(f => f.LibraryPath).ToArray();
    private void NothingLeft() => Assert.Empty(Directory.Exists(W.Store.StagingRoot) ? Directory.GetFileSystemEntries(W.Store.StagingRoot) : []);

    [Fact]
    public async Task Folders_get_an_enabled_txt_when_none_has_one()
    {
        await Start();
        var mod = await Import(("Mods/A/Scripts/main.lua", "a"), ("Mods/B/dlls/main.dll", "b"), ("Mods/mods.txt", "B : 0"));
        Assert.Equal(["Mods/A/enabled.txt", "Mods/B/enabled.txt"], Generated(mod));
        Assert.All(mod.Files.Where(f => f.Generated), f => Assert.Equal(0, new FileInfo(W.Store.GetSourcePath(mod, f)).Length));
        Assert.DoesNotContain(mod.InstallFiles, f => f.LibraryPath == "Mods/mods.txt");
        NothingLeft();
    }

    [Fact]
    public async Task When_only_some_have_one_the_mods_txt_of_the_author_decides()
    {
        await Start();
        var mod = await Import(("Mods/A/Scripts/main.lua", "a"), ("Mods/A/enabled.txt", ""), ("Mods/On/Scripts/main.lua", "b"), ("Mods/Off/Scripts/main.lua", "c"), ("Mods/mods.txt", "On : 1\r\nOff : 0\r\n"));
        Assert.Equal(["Mods/On/enabled.txt"], Generated(mod));
        NothingLeft();
        Assert.Empty(Generated(await Import(("Mods/A/Scripts/main.lua", "a"), ("Mods/A/enabled.txt", ""), ("Mods/B/Scripts/main.lua", "b"))));
    }

    [Fact]
    public async Task UE4SS_itself_becomes_the_one_copy_and_no_mod()
    {
        await Start();
        await using var session = await M.BeginImportAsync([W.Archive("UE4SS_v4.0.0.zip", ScriptModTests.NewLoader)], Ct);
        Assert.Null(session.CurrentLoader);
        await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
        Assert.Empty(W.State.Mods);
        var loader = W.State.Ue4ss.Loader!;
        Assert.Equal("4.0.0", loader.Version);
        var modsTxt = loader.Files.Single(f => f.Generated);
        Assert.Equal(Ue4ssPaths.StandardModsTxt(["BPModLoaderMod", "Keybinds"]), File.ReadAllText(W.Store.GetSourcePath(loader, modsTxt)));
        NothingLeft();

        await using var again = await M.BeginImportAsync([W.Archive("UE4SS_v4.0.0.zip", ScriptModTests.NewLoader)], Ct);
        Assert.Equal(loader, again.CurrentLoader);
        Assert.False(again.CanUseBundledLoader);
    }

    [Fact]
    public async Task A_bundled_UE4SS_is_kept_only_when_there_is_none()
    {
        await Start();
        (string, string)[] files = [("Mods/A/Scripts/main.lua", "a"), .. ScriptModTests.NewLoader];
        var mod = await Import(files);
        Assert.DoesNotContain(mod.InstallFiles, f => f.Kind == FileKind.Ue4ssCore);
        Assert.NotNull(W.State.Ue4ss.Loader);
        Assert.Null(W.Row(mod).Blocked);
        await Import(files);
        Assert.Equal(1, W.Probe.Count("store.SetLoader"));

        await M.RemoveUe4ssAsync();
        W.Inspector.ByOthers = new Ue4ssState(Ue4ssOwner.ByHand, Ue4ssLayout.New, null, Ue4ssProblem.None);
        await M.RefreshAsync(Ct);
        await Import(files);
        Assert.Null(W.State.Ue4ss.Loader);
    }

    [Fact]
    public async Task The_player_can_decline_the_bundled_UE4SS()
    {
        await Start();
        await using var session = await M.BeginImportAsync([W.Archive("Mod.zip", [("Mods/A/Scripts/main.lua", "a"), .. ScriptModTests.NewLoader])], Ct);
        Assert.True(session.CanUseBundledLoader);
        var mod = await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { UseBundledLoader = false }, false, null, Ct);
        Assert.Null(W.State.Ue4ss.Loader);
        Assert.Equal(BlockReason.Ue4ssMissing, W.Row(mod).Blocked?.Reason);
    }

    [Fact]
    public async Task The_mod_stays_when_its_UE4SS_cannot_be_kept()
    {
        await Start();
        W.Probe.FailAt = "store.SetLoader";
        var mod = await Import([("Mods/A/Scripts/main.lua", "a"), .. ScriptModTests.NewLoader]);
        Assert.Equal(mod.Id, Assert.Single(W.State.Mods).Mod.Id);
        Assert.Contains(W.State.Notices, n => n.Contains("已经导入") && n.Contains($"下载 {Ue4ssPaths.DownloadName}，不用解压，直接拖进来"));
        NothingLeft();
    }
}
