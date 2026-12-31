using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>docs/UE4SS设计.md 3.5: files the player changed or a mod wrote.</summary>
public class ScriptTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<ScriptBox> Changed()
    {
        var box = new ScriptBox();
        await box.Apply(box.Foo());
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main");
        ScriptBox.Write(box.InMods("Foo/Scripts/config.lua"), "PLAYER config");
        ScriptBox.Write(box.InMods("Foo/state.txt"), "PLAYER state");
        ScriptBox.Write(box.InMods("Foo/saves/deep/a.bin"), "PLAYER save");
        return box;
    }

    private static readonly string[] All = ["PLAYER main", "PLAYER config", "PLAYER state", "PLAYER save"];

    [Fact]
    public async Task Changed_and_created_files_are_no_drift_and_no_reason_to_apply()
    {
        using var box = await Changed();
        var before = box.Snapshot();
        Assert.Empty(box.Box.Engine().CheckDrift());
        var preview = box.Box.Engine().Preview(box.Foo());
        Assert.False(preview.NeedsApply);
        Assert.Equal([(PlayerFileAction.Keep, "Scripts/config.lua"), (PlayerFileAction.Keep, "Scripts/main.lua")],
            preview.PlayerFiles.Select(f => (f.Action, f.Path)).Order());
        Assert.Empty((await box.Apply(box.Foo())).Warnings);
        Assert.Equal(before, box.Snapshot());
    }

    [Fact]
    public async Task A_deleted_script_file_is_missing_and_comes_back()
    {
        using var box = await Changed();
        File.Delete(box.InMods("Foo/enabled.txt"));
        Assert.Equal(DriftKind.Missing, Assert.Single(box.Box.Engine().CheckDrift()).Kind);
        await box.Apply(box.Foo());
        Assert.True(File.Exists(box.InMods("Foo/enabled.txt")));
        box.AssertOnce("after repair", All);
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("remove")]
    [InlineData("restore")]
    public async Task Leaving_keeps_the_players_files_and_coming_back_puts_all_of_them_back(string how)
    {
        using var box = await Changed();
        var installed = box.Snapshot();
        using var clean = new ScriptBox();
        clean.Foo();
        var result = how switch
        {
            "apply" => await box.Apply(),
            "remove" => await box.Box.Engine().RemoveModAsync(Sandbox.IdOf("Foo"), null, Ct),
            _ => await box.Restore(),
        };
        Assert.Equal(clean.Box.Snapshot(), box.Box.Snapshot());
        box.AssertOnce("stored", All);
        Assert.Equal("PLAYER main", File.ReadAllText(box.Stored("Foo/Scripts/main.lua")));
        Assert.Contains(result.Warnings, w => w.Contains(box.Stored("Foo")));
        var stored = Assert.Single(box.Box.Engine().StoredPlayerFiles);
        Assert.Equal(("Foo", box.Stored("Foo"), All.Sum(c => c.Length)), (stored.Folder, stored.Location, (int)stored.TotalSize));
        Assert.Equal(["saves/deep/a.bin", "Scripts/config.lua", "Scripts/main.lua", "state.txt"], stored.Files.Order(StringComparer.OrdinalIgnoreCase));

        Assert.All(box.Box.Engine().Preview(box.Foo()).PlayerFiles, f => Assert.Equal(PlayerFileAction.PutBack, f.Action));
        await box.Apply(box.Foo());
        Assert.Equal(installed, box.Snapshot());
        Assert.False(Directory.Exists(box.Store));
        Assert.False(box.Box.Engine().Preview(box.Foo()).NeedsApply);
        Assert.Empty(box.Box.Engine().StoredPlayerFiles);
    }

    /// <summary>While installed and by way of switched off: the outcome is the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_update_keeps_settings_and_sets_changed_code_apart(bool switchedOffBetween)
    {
        using var box = await Changed();
        ScriptBox.Write(box.InMods("Foo/Scripts/util.lua"), "PLAYER util");
        ScriptBox.Write(box.InMods("Foo/Scripts/old.lua"), "PLAYER old");
        string[] all = [.. All, "PLAYER util", "PLAYER old"];
        if (switchedOffBetween) await box.Apply();
        box.AssertOnce("between", all);
        var preview = box.Box.Engine().Preview(box.Foo("v2"));
        Assert.Equal(["Scripts/main.lua", "Scripts/old.lua"], preview.PlayerFiles.Where(f => f.Action == PlayerFileAction.Outdated).Select(f => f.Path).Order());
        var result = await box.Apply(box.Foo("v2"));

        box.AssertOnce("after update", all);
        Assert.Equal("MOD main v2", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
        Assert.Equal("PLAYER config", File.ReadAllText(box.InMods("Foo/Scripts/config.lua")));
        Assert.Equal("PLAYER util", File.ReadAllText(box.InMods("Foo/Scripts/util.lua"))); // the original of this one did not change
        Assert.Equal("PLAYER state", File.ReadAllText(box.InMods("Foo/state.txt"))); // made at run time before, shipped by v2
        Assert.Equal("PLAYER save", File.ReadAllText(box.InMods("Foo/saves/deep/a.bin")));
        Assert.Equal("MOD extra", File.ReadAllText(box.InMods("Foo/Scripts/extra.lua")));
        Assert.False(File.Exists(box.InMods("Foo/Scripts/old.lua")));
        Assert.Equal(2, Directory.GetFiles(box.Outdated("Foo"), "*", SearchOption.AllDirectories).Length);
        Assert.Contains(result.Warnings, w => w.Contains("保留了你改过的 Foo/Scripts/config.lua"));
        Assert.Contains(result.Warnings, w => w.Contains("Foo/Scripts/main.lua 换成了新版") && w.Contains(box.Outdated("Foo")));
        Assert.False(box.Box.Engine().Preview(box.Foo("v2")).NeedsApply);
        Assert.Empty(box.Box.Engine().CheckDrift());

        await box.Restore();
        box.AssertOnce("after restore", all);
        await box.Apply(box.Foo("v2"));
        Assert.Equal("PLAYER config", File.ReadAllText(box.InMods("Foo/Scripts/config.lua")));
        Assert.Equal("MOD main v2", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
    }

    [Fact]
    public async Task Settings_the_new_version_no_longer_brings_stay_and_leave_with_the_folder()
    {
        using var box = await Changed();
        var without = box.Foo("v2").Where(f => !f.Target.RelativePath.EndsWith("config.lua")).ToArray();
        await box.Apply(without);
        Assert.Equal("PLAYER config", File.ReadAllText(box.InMods("Foo/Scripts/config.lua")));
        Assert.False(box.Box.Engine().Preview(without).NeedsApply);
        await box.Apply();
        Assert.False(Directory.Exists(box.InMods("Foo")));
        box.AssertOnce("off", All);
    }

    [Theory]
    [InlineData(Ue4ssLayout.New)]
    [InlineData(Ue4ssLayout.Old)]
    public async Task Changing_the_layout_takes_everything_along(Ue4ssLayout from)
    {
        using var box = new ScriptBox { Layout = from };
        await box.Apply(box.Foo());
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main");
        ScriptBox.Write(box.InMods("Foo/Scripts/config.lua"), "PLAYER config");
        ScriptBox.Write(box.InMods("Foo/saves/a.bin"), "PLAYER save");
        box.Layout = from == Ue4ssLayout.New ? Ue4ssLayout.Old : Ue4ssLayout.New;
        await box.Apply(box.Foo());
        Assert.Equal("PLAYER main", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
        Assert.Equal("PLAYER config", File.ReadAllText(box.InMods("Foo/Scripts/config.lua")));
        Assert.Equal("PLAYER save", File.ReadAllText(box.InMods("Foo/saves/a.bin")));
        Assert.Equal("MOD util", File.ReadAllText(box.InMods("Foo/Scripts/util.lua")));
        Assert.False(Directory.Exists(box.InMods("Foo", from)));
        Assert.False(Directory.Exists(box.Store));
        box.AssertOnce("moved", "PLAYER main", "PLAYER config", "PLAYER save");
        Assert.False(box.Box.Engine().Preview(box.Foo()).NeedsApply);

        // Layout and version in one run.
        box.Layout = from;
        await box.Apply(box.Foo("v2"));
        Assert.Equal("MOD main v2", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
        Assert.Equal("PLAYER config", File.ReadAllText(box.InMods("Foo/Scripts/config.lua")));
        box.AssertOnce("moved and updated", "PLAYER main", "PLAYER config", "PLAYER save");
        await box.Restore();
        Assert.False(Directory.Exists(box.Box.G(GameFolders.Binaries)));
    }

    /// <summary>The settings of UE4SS can come from the folder of a mod. For the engine that is the same file with another source.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Settings_from_another_source_replace_ours_but_never_the_players_wherever_it_stops(bool changed)
    {
        for (var step = 0; ; step++)
        {
            using var box = new ScriptBox();
            DesiredFile[] own = [.. box.Loader(), .. box.Foo()];
            var source = Path.Combine(box.Box.Library, "mods", "Tuned", "ue4ss", "UE4SS-settings.ini");
            ScriptBox.Write(source, "MOD settings of a mod");
            DesiredFile[] tuned = [.. own.Select(f => f.Target.RelativePath.EndsWith("UE4SS-settings.ini", StringComparison.Ordinal) ? f with { SourcePath = source, Size = new FileInfo(source).Length } : f)];
            await box.Apply(own);
            if (changed) ScriptBox.Write(box.InRoot("UE4SS-settings.ini"), "PLAYER settings");
            string Now() => File.ReadAllText(box.InRoot("UE4SS-settings.ini"));

            var engine = box.Box.Engine();
            box.Box.Fs.CrashAt = box.Box.Fs.Calls + step;
            var crashed = false;
            try { await engine.ApplyAsync(tuned, null, Ct); }
            catch (Exception) when (box.Box.Fs.Dead) { crashed = true; }
            await box.Box.Engine().RecoverAsync(Ct);
            if (changed) box.AssertOnce("stopped", "PLAYER settings");
            Assert.Contains(Now(), changed ? ["PLAYER settings"] : new[] { "MOD settings 4", "MOD settings of a mod" });
            var result = await box.Apply(tuned);
            Assert.Equal(changed ? "PLAYER settings" : "MOD settings of a mod", Now());
            Assert.Empty(box.Box.Engine().Preview(tuned).Steps);

            // The mod is deleted from the library before the next run.
            File.Delete(source);
            result = await box.Apply(own);
            Assert.Equal(changed ? "PLAYER settings" : "MOD settings 4", Now());
            if (changed) Assert.Contains(result.Warnings, w => w.Contains("UE4SS 用的是你这份"));
            if (!crashed) return;
        }
    }

    [Fact]
    public async Task A_new_version_of_ue4ss_gets_its_own_settings_and_the_same_version_keeps_the_players()
    {
        using var box = new ScriptBox();
        await box.Apply([.. box.Loader(), .. box.Foo()]);
        ScriptBox.Write(box.InRoot("UE4SS-settings.ini"), "PLAYER settings");
        ScriptBox.Write(box.InRoot("UE4SS.log"), "log 1");
        ScriptBox.Write(box.InRoot("cache/sub/x.bin"), "cache 1");
        ScriptBox.Write(box.InMods("BPModLoaderMod/made.txt"), "PLAYER made");
        await box.Apply();
        Assert.Equal("log 1", File.ReadAllText(box.Stored("UE4SS/_日志/UE4SS.log")));
        Assert.False(Directory.Exists(box.Box.G(GameFolders.Binaries)));
        box.AssertOnce("off", "PLAYER settings", "PLAYER made");

        await box.Apply([.. box.Loader(), .. box.Foo()]);
        Assert.Equal("PLAYER settings", File.ReadAllText(box.InRoot("UE4SS-settings.ini")));
        Assert.Equal("PLAYER made", File.ReadAllText(box.InMods("BPModLoaderMod/made.txt")));
        Assert.False(File.Exists(box.InRoot("UE4SS.log"))); // logs do not come back

        ScriptBox.Write(box.InRoot("UE4SS.log"), "log 2");
        await box.Apply(box.Foo());
        Assert.Equal("log 2", File.ReadAllText(box.Stored("UE4SS/_日志/UE4SS.log")));
        Assert.Empty(box.Places("log 1"));
        Assert.Empty(box.Places("cache 1"));

        // Switched off with version 4, back with version 5.
        await box.Apply([.. box.Loader("5"), .. box.Foo()]);
        Assert.Equal("MOD settings 5", File.ReadAllText(box.InRoot("UE4SS-settings.ini")));
        box.AssertOnce("version 5", "PLAYER settings", "PLAYER made");
        Assert.StartsWith(box.Outdated("UE4SS"), box.Places("PLAYER settings")[0]);

        // Replaced while installed, into the other layout.
        ScriptBox.Write(box.InRoot("UE4SS-settings.ini"), "PLAYER settings 5");
        ScriptBox.Write(box.InMods("Foo/Scripts/config.lua"), "PLAYER config");
        box.Layout = Ue4ssLayout.Old;
        var result = await box.Apply([.. box.Loader("3"), .. box.Foo()]);
        Assert.Equal("MOD settings 3", File.ReadAllText(box.InRoot("UE4SS-settings.ini")));
        Assert.Equal("PLAYER config", File.ReadAllText(box.InMods("Foo/Scripts/config.lua")));
        Assert.Equal("PLAYER made", File.ReadAllText(box.InMods("BPModLoaderMod/made.txt")));
        box.AssertOnce("version 3", "PLAYER settings", "PLAYER settings 5", "PLAYER made", "PLAYER config");
        Assert.Contains(result.Warnings, w => w.Contains("UE4SS/UE4SS-settings.ini 换成了新版"));
        Assert.False(Directory.Exists(box.InRoot("", Ue4ssLayout.New)));
    }

    [Fact]
    public async Task Two_mods_with_the_same_folder_follow_each_other()
    {
        using var box = await Changed();
        DesiredFile[] other = [box.Script("Bar", "v1", "Foo/Scripts/main.lua", "MOD bar main"), box.Script("Bar", "v1", "Foo/Scripts/config.lua", "MOD bar config")];
        await box.Apply(other);
        box.AssertOnce("other mod", All);
        Assert.Equal("MOD bar main", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
        Assert.Equal("PLAYER config", File.ReadAllText(box.InMods("Foo/Scripts/config.lua")));
        Assert.All(box.Box.Engine().ManagedOwners.Values, id => Assert.Equal(Sandbox.IdOf("Bar"), id));
        await box.Restore();
        Assert.False(Directory.Exists(box.InMods("Foo")));
        box.AssertOnce("off", All);
    }

    [Fact]
    public async Task A_kept_file_of_the_same_name_is_never_overwritten()
    {
        using var box = await Changed();
        await box.Apply();
        // A second game folder with the same mod shares the kept files.
        var second = new GameInstall(Path.Combine(box.Box.Root, "game2"), box.Box.AppData, "100", null);
        Directory.CreateDirectory(second.RootPath);
        var engine = new DeploymentEngineFactory(box.Box.State, Sandbox.NewFs()).Create(second, box.Box.Library);
        await engine.ApplyAsync(box.Foo(), null, Ct);
        await box.Apply(box.Foo());
        var config = Path.Combine(second.RootPath, Ue4ssPaths.ModsRoot(Ue4ssLayout.New), "Foo", "Scripts", "config.lua");
        ScriptBox.Write(box.InMods("Foo/Scripts/config.lua"), "PLAYER first game");
        await box.Apply();
        await engine.RestoreAllAsync(null, Ct);
        Assert.False(File.Exists(config));
        box.AssertOnce("both off", [.. All, "PLAYER first game"]);
        Assert.Equal("PLAYER config", File.ReadAllText(box.Stored("Foo/Scripts/config.lua")));
        Assert.StartsWith(box.Outdated("Foo"), box.Places("PLAYER first game")[0]);
    }

    [Fact]
    public async Task Restore_works_without_the_library()
    {
        using var box = await Changed();
        await box.Apply([.. box.Loader(), .. box.Foo()]);
        ScriptBox.Write(box.InRoot("UE4SS-settings.ini"), "PLAYER settings");
        Directory.Move(box.Box.Library, box.Box.Library + "-gone");
        await box.Restore();
        Assert.False(Directory.Exists(box.Box.G(GameFolders.Binaries)));
        box.AssertOnce("restored", [.. All, "PLAYER settings"]);
        Directory.Move(box.Box.Library + "-gone", box.Box.Library);
        await box.Apply([.. box.Loader(), .. box.Foo()]);
        Assert.Equal("PLAYER main", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
        Assert.Equal("PLAYER settings", File.ReadAllText(box.InRoot("UE4SS-settings.ini")));
    }

    [Fact]
    public async Task A_damaged_index_loses_no_file_and_brings_no_old_code_back()
    {
        using var box = await Changed();
        await box.Apply();
        File.WriteAllText(box.Stored("Foo/index.json"), "{ nonsense");
        await box.Apply(box.Foo());
        box.AssertOnce("back", All);
        Assert.Equal("MOD main v1", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
        Assert.Equal("PLAYER config", File.ReadAllText(box.InMods("Foo/Scripts/config.lua")));
    }

    [Fact]
    public async Task Files_named_like_our_own_and_a_mod_called_UE4SS_do_not_collide()
    {
        using var box = new ScriptBox();
        DesiredFile[] files = [.. box.Loader(), .. box.Foo(), box.Script("U", "v1", "UE4SS/UE4SS-settings.ini", "MOD u"), box.Script("U", "v1", "UE4SS/Scripts/main.lua", "MOD u main")];
        await box.Apply(files);
        string[] written = ["Foo/index.json", "Foo/_旧版/a.txt", "Foo/_日志/b.txt", "UE4SS/UE4SS-settings.ini", "UE4SS/made.txt"];
        foreach (var name in written) ScriptBox.Write(box.InMods(name), "PLAYER " + name);
        ScriptBox.Write(box.InRoot("UE4SS-settings.ini"), "PLAYER settings");
        var installed = box.Snapshot();
        await box.Apply();
        Assert.False(Directory.Exists(box.Box.G(GameFolders.Binaries)));
        box.AssertOnce("off", [.. written.Select(n => "PLAYER " + n), "PLAYER settings"]);
        await box.Apply(files);
        Assert.Equal(installed, box.Snapshot());
    }

    [Fact]
    public async Task Only_our_files_leave_the_shared_folder()
    {
        using var box = new ScriptBox();
        DesiredFile[] files = [box.Script("Lib", "v1", "shared/MyLib/a.lua", "MOD a"), box.Script("Lib", "v1", "shared/MyLib/b.lua", "MOD b")];
        await box.Apply(files);
        ScriptBox.Write(box.InMods("shared/MyLib/a.lua"), "PLAYER a");
        ScriptBox.Write(box.InMods("shared/MyLib/other.lua"), "PLAYER other");
        await box.Apply();
        Assert.Equal("PLAYER a", File.ReadAllText(box.Stored("shared/MyLib/a.lua")));
        Assert.True(File.Exists(box.InMods("shared/MyLib/other.lua")));
        Assert.False(File.Exists(box.InMods("shared/MyLib/b.lua")));
        await box.Apply(files);
        Assert.Equal("PLAYER a", File.ReadAllText(box.InMods("shared/MyLib/a.lua")));
    }

    /// <summary>A UE4SS installed by hand: we use it, add an enabled.txt to one of its folders, and leave it as it was.</summary>
    [Theory]
    [InlineData(Ue4ssLayout.New)]
    [InlineData(Ue4ssLayout.Old)]
    public async Task A_ue4ss_of_the_player_is_byte_for_byte_the_same_afterwards(Ue4ssLayout layout)
    {
        using var box = new ScriptBox { Layout = layout };
        var ours = box.Loader();
        // The same release as the one in our library, plus things of the player's own.
        foreach (var file in ours) ScriptBox.Write(box.Box.Install.Resolve(file.Target), File.ReadAllText(file.SourcePath));
        ScriptBox.Write(box.InMods("Own/enabled.txt"), "");
        ScriptBox.Write(box.InMods("Own/Scripts/main.lua"), "own");
        ScriptBox.Write(box.InRoot("UE4SS.log"), "log");
        ScriptBox.Write(box.InMods("Foo/notes.txt"), "there before us");
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "another main");
        box.Foo();
        var enabled = box.Core("4", "Mods/BPModLoaderMod/enabled.txt", "");
        var before = box.Snapshot();

        await box.Apply([.. box.Foo(), enabled]);
        ScriptBox.Write(box.InMods("Foo/made.txt"), "PLAYER made");
        ScriptBox.Write(box.InMods("BPModLoaderMod/log.txt"), "written by the player's UE4SS");
        await box.Restore();
        box.AssertOnce("restored", "PLAYER made");
        File.Delete(box.InMods("BPModLoaderMod/log.txt"));
        Directory.Delete(box.Store, recursive: true);
        Assert.Equal(before, box.Snapshot());
    }

    [Fact]
    public async Task Files_beside_the_exe_that_were_there_before_ue4ss_stay()
    {
        using var box = new ScriptBox { Layout = Ue4ssLayout.Old };
        ScriptBox.Write(box.InRoot("imgui.ini"), "of another tool");
        ScriptBox.Write(box.InMods("Own/Scripts/main.lua"), "own");
        box.Loader();
        var before = box.Box.Snapshot();
        await box.Apply(box.Loader());
        ScriptBox.Write(box.InRoot("UE4SS.log"), "log");
        await box.Apply(box.Loader("5"));
        box.Loader();
        var result = await box.Restore();
        Assert.Contains(result.Warnings, w => w.Contains("不是管理器装的脚本 Mod：Own"));
        Assert.Equal("of another tool", File.ReadAllText(box.InRoot("imgui.ini")));
        Assert.Equal("own", File.ReadAllText(box.InMods("Own/Scripts/main.lua")));
        Assert.Equal(["imgui.ini", "main.lua"], Directory.GetFiles(box.InRoot(""), "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order());
        Assert.True(File.Exists(box.Stored("UE4SS/_日志/UE4SS.log")));
        Assert.Contains("of another tool", before);
    }

    [Theory]
    [InlineData(Ue4ssLayout.New, false)]
    [InlineData(Ue4ssLayout.Old, false)]
    [InlineData(Ue4ssLayout.New, true)]
    public async Task Without_records_script_and_logic_mod_files_stay_until_they_are_taken_over(Ue4ssLayout layout, bool changed)
    {
        using var box = new ScriptBox { Layout = layout };
        var logic = box.Box.Want("L", "Logic.pak", FileKind.LogicModPak, GameFolders.LogicMods + "/Logic.pak");
        await box.Apply([.. box.Loader(), .. box.Foo(), logic]);
        if (changed) ScriptBox.Write(box.InMods("Foo/Scripts/config.lua"), "PLAYER config");
        ScriptBox.Write(box.InMods("Own/enabled.txt"), "");
        ScriptBox.Write(box.InMods("Own/Scripts/main.lua"), "own");
        ScriptBox.Write(box.Box.G(GameFolders.LogicMods + "/Own.pak"), "own pak");
        File.Delete(box.Box.ManifestFile);
        // A script folder or a LogicMods pak installed by hand looks exactly the same: without records nothing is removed.
        await box.Restore();
        Assert.True(File.Exists(box.InMods("Foo/Scripts/main.lua")));
        Assert.True(File.Exists(box.Box.G(GameFolders.LogicMods + "/Logic.pak")));
        Assert.True(File.Exists(box.InMods("BPModLoaderMod/Scripts/main.lua")));
        // Applying takes them over again, and then they can be removed.
        await box.Apply([.. box.Loader(), .. box.Foo(), logic]);
        await box.Restore();
        // With a file that is not the mod's, nobody can tell it from a mod put in by hand, and that comes back as it was.
        Assert.Equal((changed, changed), (File.Exists(box.InMods("Foo/Scripts/main.lua")), File.Exists(box.InMods("Foo/enabled.txt"))));
        Assert.False(File.Exists(box.Box.G(GameFolders.LogicMods + "/Logic.pak")));
        Assert.True(File.Exists(box.InMods("Own/enabled.txt")));
        Assert.True(File.Exists(box.Box.G(GameFolders.LogicMods + "/Own.pak")));
        Assert.False(File.Exists(box.InMods("BPModLoaderMod/Scripts/main.lua")));
        if (changed) box.AssertOnce("restored", "PLAYER config");
    }

    [Fact]
    public async Task After_lost_records_a_folder_is_taken_over_and_emptied_later()
    {
        using var box = new ScriptBox();
        await box.Apply(box.Foo());
        ScriptBox.Write(box.InMods("Foo/made.txt"), "PLAYER made");
        // Damaged, not deleted: without a file nothing says that we were ever here, see FoundFileTests.
        File.WriteAllText(box.Box.ManifestFile, "not json");
        Assert.Equal(5, box.Box.Engine().Preview(box.Foo()).Unrecorded);
        await box.Apply(box.Foo());
        // Changed after the take-over: the original has to be known although nothing was copied.
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main");
        await box.Apply();
        Assert.False(Directory.Exists(box.InMods("Foo")));
        await box.Apply(box.Foo());
        Assert.Equal("PLAYER main", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
        Assert.Equal("PLAYER made", File.ReadAllText(box.InMods("Foo/made.txt")));
    }

    [Theory]
    [InlineData(FileKind.Ue4ssMod, "ReadyOrNot/Binaries/Win64/dwmapi.dll")]
    [InlineData(FileKind.Ue4ssMod, "ReadyOrNot/Binaries/Win64/ue4ss/Mods/BPModLoaderMod/enabled.txt")]
    [InlineData(FileKind.Ue4ssMod, "ReadyOrNot/Content/Paks/x.lua")]
    [InlineData(FileKind.Ue4ssCore, "ReadyOrNot/Binaries/Win64/version.dll")]
    [InlineData(FileKind.Ue4ssCore, "ReadyOrNot/Binaries/Win64/ReadyOrNot-Win64-Shipping.exe")]
    [InlineData(FileKind.LogicModPak, "ReadyOrNot/Content/Paks/~mods/x.pak")]
    public async Task New_kinds_go_only_where_they_belong(FileKind kind, string target)
    {
        using var box = new ScriptBox();
        var file = box.Box.Want("M", "x", kind, target);
        var before = box.Snapshot();
        var error = await Assert.ThrowsAsync<DeploymentException>(() => box.Apply(file));
        Assert.Contains("没有做任何改动", error.Message);
        Assert.Equal(before, box.Snapshot());
    }

    [Fact]
    public async Task Links_are_neither_entered_nor_written_through()
    {
        using var box = await Changed();
        var outside = Path.Combine(box.Box.Root, "outside");
        ScriptBox.Write(Path.Combine(outside, "precious.txt"), "precious");
        Directory.CreateSymbolicLink(box.InMods("Foo/link"), outside);
        var result = await box.Apply();
        Assert.Contains(result.Warnings, w => w.Contains("link") && w.Contains("链接"));
        Assert.Equal("precious", File.ReadAllText(Path.Combine(outside, "precious.txt")));
        Assert.True(Directory.Exists(box.InMods("Foo/link")));
        box.AssertOnce("off", All);

        // The place for kept files leads elsewhere: refused before anything changes.
        await box.Apply(box.Foo());
        Directory.CreateDirectory(box.Store);
        Directory.CreateSymbolicLink(box.Stored("Foo"), outside);
        var before = box.Box.Snapshot();
        await Assert.ThrowsAsync<DeploymentException>(() => box.Apply());
        await Assert.ThrowsAsync<DeploymentException>(() => box.Box.Engine().DeletePlayerFilesAsync("Foo", Ct));
        Assert.Equal(before, box.Box.Snapshot());
        Assert.Equal(["precious.txt"], Directory.GetFiles(outside).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Kept_files_are_deleted_only_for_the_named_folder()
    {
        using var box = await Changed();
        await box.Apply([.. box.Loader(), .. box.Foo()]);
        ScriptBox.Write(box.InRoot("UE4SS-settings.ini"), "PLAYER settings");
        await box.Apply();
        var before = box.Snapshot();
        foreach (var bad in new[] { "", " ", ".", "..", "../state", "..\\state", "/", "\\", "Foo/Scripts", "a/b", "C:", "C:\\Windows", "/etc", "a\\b", "Foo/", "Foo/..", Path.Combine(box.Store, "Foo") })
            await Assert.ThrowsAsync<DeploymentException>(() => box.Box.Engine().DeletePlayerFilesAsync(bad, Ct));
        await box.Box.Engine().DeletePlayerFilesAsync("NoSuchFolder", Ct);
        Assert.Equal(before, box.Snapshot());
        // Another window has put more here than this one shows.
        var shown = box.Box.Engine().StoredPlayerFiles.Single(s => s.Folder == "Foo").Files;
        Assert.Contains("没有清除任何文件", (await Assert.ThrowsAsync<DeploymentException>(() => box.Box.Engine().DeletePlayerFilesAsync("Foo", [.. shown.Skip(1)], Ct))).Message);
        Assert.Equal(before, box.Snapshot());
        ScriptBox.Write(Path.Combine(box.Stored("Foo"), "_日志", "Foo.log"), "nobody is shown this one");
        await box.Box.Engine().DeletePlayerFilesAsync("Foo", shown, Ct);
        Assert.Equal("UE4SS", Assert.Single(box.Box.Engine().StoredPlayerFiles).Folder);
        await box.Box.Engine().DeletePlayerFilesAsync("Foo", Ct);
        Assert.Equal("UE4SS", Assert.Single(box.Box.Engine().StoredPlayerFiles).Folder);
        Assert.Empty(box.Places("PLAYER main"));
        box.AssertOnce("other folder", "PLAYER settings");
    }

    /// <summary>The player saves a file between the plan and the step that would delete our unchanged copy of it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_change_made_during_the_run_stops_it(bool update)
    {
        using var box = new ScriptBox();
        await box.Apply(box.Foo());
        var next = update ? box.Foo("v2") : [];
        var engine = box.Box.Engine();
        var config = box.InMods("Foo/Scripts/config.lua");
        box.Box.Fs.Fail = (operation, path) =>
        {
            if (operation == "write" && path.EndsWith("journal.json")) ScriptBox.Write(config, "PLAYER late");
            return null;
        };
        await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(next, null, Ct));
        Assert.Equal("PLAYER late", File.ReadAllText(config));
        Assert.False(box.Box.HasJournal);
        await box.Apply(next);
        box.AssertOnce("again", "PLAYER late");
    }

    [Fact]
    public async Task Too_little_space_for_the_kept_files_stops_the_run_before_it_starts()
    {
        using var box = await Changed();
        box.SplitVolumes();
        var before = box.Snapshot();
        var engine = box.Box.Engine();
        box.Box.Fs.Free = 5;
        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.RestoreAllAsync(null, Ct));
        Assert.Contains("磁盘空间不够", error.Message);
        Assert.Equal(before, box.Snapshot());
    }

    [Fact]
    public async Task A_foreign_file_under_a_changed_one_comes_back()
    {
        using var box = new ScriptBox();
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "original main");
        await box.Apply(box.Foo());
        ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main");
        box.Layout = Ue4ssLayout.Old;
        await box.Apply(box.Foo());
        Assert.Equal("original main", File.ReadAllText(box.InMods("Foo/Scripts/main.lua", Ue4ssLayout.New)));
        Assert.Equal("PLAYER main", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
        box.Layout = Ue4ssLayout.New;
        await box.Apply(box.Foo());
        await box.Restore();
        box.AssertOnce("restored", "PLAYER main", "original main");
        Assert.Equal("original main", File.ReadAllText(box.InMods("Foo/Scripts/main.lua")));
    }

    [Fact]
    public async Task A_moved_game_is_recognised_with_changed_scripts_but_not_with_missing_ones()
    {
        foreach (var missing in new[] { true, false })
        {
            for (var crashAt = 0; ; crashAt++)
            {
                using var box = await Changed();
                await box.Apply([.. box.Loader(), .. box.Foo()]);
                ScriptBox.Write(box.InMods("Foo/Scripts/main.lua"), "PLAYER main"); // same size as before, other content than ours
                if (missing) File.Delete(box.InMods("Foo/enabled.txt"));
                var moved = new GameInstall(Path.Combine(box.Box.Root, "moved"), box.Box.AppData, "100", null);
                Directory.Move(box.Box.Game, moved.RootPath);
                var fs = Sandbox.NewFs();
                fs.CrashAt = missing ? null : crashAt;
                var done = false;
                try { done = new DeploymentEngineFactory(box.Box.State, fs).TryFollowMovedGame(box.Box.Game, moved, box.Box.Library); }
                catch (CrashException) { }
                if (missing)
                {
                    Assert.False(done);
                    break;
                }
                var factory = new DeploymentEngineFactory(box.Box.State, Sandbox.NewFs());
                if (fs.Dead) Assert.True(factory.TryFollowMovedGame(box.Box.Game, moved, box.Box.Library));
                else Assert.True(done);
                var engine = factory.Create(moved, box.Box.Library);
                Assert.False(engine.Preview([.. box.Loader(), .. box.Foo()]).NeedsApply);
                await engine.RestoreAllAsync(null, Ct);
                Assert.False(Directory.Exists(Path.Combine(moved.RootPath, GameFolders.Binaries)));
                box.AssertOnce("moved", All);
                if (!fs.Dead) break;
            }
        }
    }
}
