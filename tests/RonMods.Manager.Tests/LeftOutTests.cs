using RonMods.Contracts;

namespace RonMods.Manager.Tests;

/// <summary>A file is gone from the library, or a virus scanner takes it while it is installed: only the mods that need it stay out.</summary>
public class LeftOutTests : TestBase
{
    private const string Win64 = GameFolders.Binaries + "/";

    private ModPackage Script(string name, string folder) =>
        W.Store.Seed(name, true, ("s.pak", "X/" + name), ($"Mods/{folder}/Scripts/main.lua", "code " + name), ($"Mods/{folder}/enabled.txt", ""));

    private async Task ImportLoader()
    {
        await using var session = await M.BeginImportAsync([W.Archive("UE4SS_v4.0.0.zip", ScriptModTests.NewLoader)], Ct);
        await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
    }

    private string[] Installed(ModPackage? mod = null) => W.Engine.Installed.Where(i => mod is null || i.Value.Id == mod.Id).Select(i => i.Key.RelativePath).Order(StringComparer.Ordinal).ToArray();

    [Theory]
    [InlineData("a.pak", false)]
    [InlineData("a.pak", true)]
    [InlineData("a.bank", true)]
    [InlineData("Presets/a.ini", true)]
    [InlineData("a.sav", false)]
    [InlineData("Mods/Foo/Scripts/main.lua", true)]
    [InlineData(Win64 + "version.dll", true)]
    public async Task A_mod_that_lost_a_file_stays_out_or_comes_out_as_a_whole(string file, bool installed)
    {
        var robbed = W.Store.Seed("Robbed", true, ("other.pak", "X/o"), (file, "X/a"));
        var plain = W.Store.Seed("Plain", true, ("p.pak", "X/p"));
        await Start();
        await ImportLoader();
        if (installed) await Apply();
        File.Delete(W.Store.GetSourcePath(robbed, robbed.Files[1]));
        await M.RefreshAsync(Ct);
        var row = W.Row(robbed);
        Assert.Equal((true, false, BlockReason.ReimportNeeded, true), (row.Enabled, row.Applied, row.Blocked?.Reason, row.Blocked?.FileGone));
        Assert.Contains($"少了这个 Mod 的文件 {Path.GetFileName(file)}", row.Blocked!.Message);
        Assert.Contains("重新导入", row.Blocked.Message);
        await Apply();
        Assert.Equal([PakTarget(1, plain, "p.pak")], Installed());
        Assert.True(W.Row(plain).Applied);
        Assert.Equal(0, W.State.PendingChanges);
    }

    /// <summary>The player may have put it there. Nobody can tell that from a damaged one.</summary>
    [Theory]
    [InlineData("a.pak")]
    [InlineData("Mods/Foo/Scripts/main.lua")]
    [InlineData(Win64 + "version.dll")]
    public async Task A_file_of_another_size_is_installed_as_it_is(string file)
    {
        var mod = W.Store.Seed("A", true, (file, "X/a"));
        await Start();
        await ImportLoader();
        File.WriteAllText(W.Store.GetSourcePath(mod, mod.Files[0]), "X/a\nX/longer");
        await M.RefreshAsync(Ct);
        Assert.Null(W.Row(mod).Blocked);
        await Apply();
        Assert.True(W.Row(mod).Applied);
        Assert.Equal("X/a\nX/longer", W.Engine.Installed.Single(i => i.Value.Id == mod.Id).Value.Content);
        Assert.Empty(W.State.Notices);
    }

    [Theory]
    [InlineData("a.bank")]
    public async Task A_missing_file_that_another_mod_covers_is_only_mentioned(string file)
    {
        var robbed = W.Store.Seed("Robbed", true, ("other.pak", "X/o"), (file, "X/a"));
        var winner = W.Store.Seed("Winner", true, (file, "X/w"));
        await Start();
        await ImportLoader();
        File.Delete(W.Store.GetSourcePath(robbed, robbed.Files[1]));
        await M.RefreshAsync(Ct);
        Assert.Null(W.Row(robbed).Blocked);
        Assert.Contains("现在用不上", Assert.Single(W.State.Notices, n => n.Contains("“Robbed”")));
        await Apply();
        Assert.True(W.Row(robbed).Applied && W.Row(winner).Applied);
        // Now it is needed.
        await M.SetEnabledAsync([winner.Id], false);
        Assert.True(W.Row(robbed).Blocked?.FileGone);
    }

    [Fact]
    public async Task A_missing_library_is_said_once_and_blocks_no_mod()
    {
        var mod = W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        Directory.Delete(Path.Combine(W.Store.LibraryRoot, "mods"), true);
        await M.RefreshAsync(Ct);
        Assert.Null(W.Row(mod).Blocked);
        Assert.Single(W.State.Notices);
    }

    [Fact]
    public async Task Without_UE4SS_nothing_of_the_script_mods_is_installed_but_everything_else()
    {
        var one = Script("One", "Foo");
        var two = Script("Two", "Bar");
        var plain = W.Store.Seed("Plain", true, ("p.pak", "X/p"));
        await Start();
        await ImportLoader();
        W.Engine.Scanned.Add("UE4SS.dll");
        var error = await Assert.ThrowsAsync<ModsLeftOutException>(() => M.ApplyAndLaunchAsync(W.State, null, Ct));
        Assert.Equal(0, W.Locator.Launched);
        Assert.Equal(2, W.Engine.Tries.Count);
        // The number that it has when the script mods are in the game too.
        Assert.Equal([PakTarget(3, plain, "p.pak")], Installed());
        Assert.True(W.Row(plain).Applied);
        Assert.False(W.Row(one).Applied || W.Row(two).Applied);
        var said = Assert.Single(W.State.Notices, n => n.Contains("UE4SS.dll"));
        Assert.Contains("“One”、“Two”", said);
        Assert.Contains("在杀毒软件里允许它", said);
        Assert.Equal([said], error.Mods);
        Assert.Empty(error.Tools);
        // The player wants to play all the same.
        await M.LaunchAsync(Ct);
        Assert.Equal((1, 2), (W.Locator.Launched, W.Engine.Tries.Count));

        W.Engine.Scanned.Clear();
        await M.ApplyAsync(W.State, null, Ct);
        Assert.True(W.Row(one).Applied && W.Row(two).Applied && W.Row(plain).Applied);
        Assert.Contains(PakTarget(3, plain, "p.pak"), Installed());
    }

    [Fact]
    public async Task Several_are_left_out_one_after_the_other()
    {
        var script = Script("Script", "Foo");
        var dll = W.Store.Seed("Dll", true, (Win64 + "version.dll", "d"), (Win64 + "d.ini", "i"));
        var other = W.Store.Seed("Other", true, (Win64 + "hid.dll", "h"));
        var plain = W.Store.Seed("Plain", true, ("p.pak", "X/p"));
        await Start();
        await ImportLoader();
        W.Engine.Scanned.UnionWith(["main.lua", "version.dll", "UE4SS.dll"]);
        await Apply();
        Assert.InRange(W.Engine.Tries.Count, 2, 4);
        // Only a mod with a pak has a number in the real game; the one of the tests counts all.
        Assert.Equal([Win64 + "hid.dll", PakTarget(4, plain, "p.pak")], Installed());
        Assert.False(W.Row(script).Applied || W.Row(dll).Applied);
        Assert.True(W.Row(other).Applied && W.Row(plain).Applied);
        Assert.Contains(W.State.Notices, n => n.StartsWith("version.dll（“Dll”）没能留在游戏里"));
    }

    /// <summary>Both need the same dll name. Without the one that was taken the other can be installed.</summary>
    [Fact]
    public async Task The_rest_is_planned_anew()
    {
        var low = W.Store.Seed("Low", true, (Win64 + "version.dll", "low"), (Win64 + "low.ini", "i"));
        var high = W.Store.Seed("High", true, (Win64 + "version.dll", "high"), (Win64 + "bad.dll", "b"));
        await Start();
        Assert.Equal(BlockReason.Conflict, W.Row(low).Blocked?.Reason);
        W.Engine.Scanned.Add("bad.dll");
        await Apply();
        Assert.Equal([Win64 + "low.ini", Win64 + "version.dll"], Installed(low));
        Assert.Empty(Installed(high));
        Assert.False(W.Row(high).Applied);
    }

    [Theory]
    [InlineData("p.pak")]
    [InlineData("a.bank")]
    [InlineData("a.ini")]
    public async Task Any_file_that_is_taken_leaves_out_only_its_mod(string file)
    {
        var robbed = W.Store.Seed("Robbed", true, (file == "a.ini" ? "Presets/a.ini" : file, "X/p"), ("q.pak", "X/q"));
        var other = W.Store.Seed("Other", true, ("o.pak", "X/o"));
        await Start();
        W.Engine.Scanned.Add(file);
        await Apply();
        Assert.Equal([PakTarget(2, other, "o.pak")], Installed());
        Assert.False(W.Row(robbed).Applied);
        Assert.True(W.Row(other).Applied);
        Assert.Contains(W.State.Notices, n => n.StartsWith($"{file}（“Robbed”）没能留在游戏里"));
    }

    [Fact]
    public async Task Without_permission_both_reasons_are_named()
    {
        W.Store.Seed("A", true, ("a.pak", "X/a"));
        await Start();
        W.Engine.Scanned.Add("a.pak");
        W.Engine.ScannedBy = TakenCause.Refused;
        await Apply();
        var said = Assert.Single(W.State.Notices);
        Assert.Contains("没有写入权限", said);
        Assert.Contains("杀毒软件", said);
    }

    private async Task GetTools()
    {
        await M.DownloadRonbankAsync(await M.FindRonbankAsync(Ct), null, Ct);
        await M.DownloadReShadeAsync(null, Ct);
    }

    /// <summary>The mods are installed all the same, so only the start of the game asks.</summary>
    [Theory]
    [InlineData("ronbank", "taken")]
    [InlineData("ronbank", "unusable")]
    [InlineData("ronbank", "other tool")]
    [InlineData("ronbank", "too long")]
    [InlineData("ReShade", "taken")]
    [InlineData("ReShade", "unusable")]
    [InlineData("ReShade", "other tool")]
    [InlineData("ReShade", "too long")]
    public async Task The_game_does_not_start_without_a_tool_that_mods_need_before_the_player_knows(string tool, string why)
    {
        var isRonbank = tool == "ronbank";
        var mod = isRonbank ? W.Store.Seed("Bank", true, ("ModBanks/a.bank", "a")) : W.Store.Seed("Look", true, ("Presets/a.ini", "Techniques=A@A.fx"));
        await Start();
        await GetTools();
        var dll = isRonbank ? "dsound.dll" : "dxgi.dll";
        switch (why)
        {
            case "taken": W.Engine.Scanned.Add(dll); break;
            case "unusable":
                var core = isRonbank ? W.Store.BankLoader! : W.Store.ReShade!;
                File.WriteAllText(W.Store.GetSourcePath(core, core.Files[0]), "changed");
                break;
            case "too long": W.Engine.TooLong = dll; break;
            default: (W.Inspector.RonbankByOthers, W.Inspector.ReShadeByOthers) = (RonbankFound.OtherTool, ReShadeFound.OtherTool); break;
        }
        await M.RefreshAsync(Ct);
        // Also when nothing is left to be applied.
        for (var i = 0; i < 2; i++)
        {
            var error = await Assert.ThrowsAsync<ModsLeftOutException>(() => M.ApplyAndLaunchAsync(W.State, null, Ct));
            Assert.Empty(error.Mods);
            Assert.Contains(tool, Assert.Single(error.Tools));
            Assert.Equal(0, W.Locator.Launched);
            Assert.True(W.Row(mod).Applied);
        }
        await M.LaunchAsync(Ct);
        Assert.Equal(1, W.Locator.Launched);
        // Nobody needs it any more.
        await M.SetEnabledAsync([mod.Id], false);
        await M.ApplyAndLaunchAsync(W.State, null, Ct);
        Assert.Equal(2, W.Locator.Launched);
    }

    /// <summary>The main window has a notice with a button, but who only wants to play does not look there.</summary>
    [Fact]
    public async Task A_tool_the_player_never_got_is_said_before_the_game_starts()
    {
        var bank = W.Store.Seed("Bank", true, ("ModBanks/a.bank", "a"));
        var look = W.Store.Seed("Look", true, ("Presets/a.ini", "Techniques=A@A.fx"));
        await Start();
        Assert.True(W.State.Ronbank.IsMissing && W.State.ReShade.IsMissing);
        for (var i = 0; i < 2; i++)
        {
            var error = await Assert.ThrowsAsync<ModsLeftOutException>(() => M.ApplyAndLaunchAsync(W.State, null, Ct));
            Assert.Empty(error.Mods);
            Assert.Equal(["下载 ronbank", "下载 ReShade"], error.Tools.Select(t => t[(t.IndexOf("点“", StringComparison.Ordinal) + 2)..t.IndexOf('”')]));
            Assert.True(W.Row(bank).Applied && W.Row(look).Applied);
        }
        // Applying alone has nothing to ask.
        Assert.DoesNotContain(W.State.Notices, n => n.Contains("请先取消", StringComparison.Ordinal));
        // The player has one of the game's own accord, or needs none.
        W.Inspector.RonbankByOthers = RonbankFound.ByHand;
        await M.RefreshAsync(Ct);
        Assert.Contains("ReShade", Assert.Single((await Assert.ThrowsAsync<ModsLeftOutException>(() => M.ApplyAndLaunchAsync(W.State, null, Ct))).Tools));
        await M.SetEnabledAsync([look.Id], false);
        await M.ApplyAndLaunchAsync(W.State, null, Ct);
        Assert.Equal(1, W.Locator.Launched);
    }

    /// <summary>Whatever it is: a mod or a tool that is only in use is not left out, and nothing is taken out of the game for it.</summary>
    [Theory]
    [InlineData("reshade")]
    [InlineData("preset")]
    public async Task A_library_file_that_another_program_holds_stops_the_apply(string what)
    {
        var bank = W.Store.Seed("Bank", true, ("ModBanks/a.bank", "a"));
        var look = W.Store.Seed("Look", true, ("Presets/a.ini", "Techniques=A@A.fx"));
        W.Store.Seed("Plain", true, ("p.pak", "X/p"));
        await Start();
        await GetTools();
        await Apply();
        var installed = Installed();
        await M.SetEnabledAsync([W.Store.Mods.Single(m => m.Name == "Plain").Id], false);
        var path = what == "reshade" ? W.Store.GetSourcePath(W.Store.ReShade!, W.Store.ReShade!.Files[0]) : W.Store.GetSourcePath(look, look.Files[0]);
        // Read again only when it is not the one that was looked at.
        if (what == "preset") File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var error = await Assert.ThrowsAsync<ManagerException>(Apply);
            Assert.Contains(Path.GetFileName(path), error.Message);
            Assert.Contains("占用", error.Message);
            Assert.Contains("再点“应用”", error.Message);
            Assert.Equal(installed, Installed());
        }
        await Apply();
        Assert.Equal(installed.Length - 1, Installed().Length);
        Assert.True(W.Row(bank).Applied);
    }
}
