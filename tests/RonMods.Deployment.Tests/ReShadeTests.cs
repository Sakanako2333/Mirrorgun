using System.Text;
using System.Text.Json;
using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary>ReShade follows the rules of ronbank (<see cref="RonbankTests"/>); here is what is its own, and that the rules really hold for it.</summary>
public class ReShadeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Ways => new("apply", "remove", "restore");

    private static string Read(string path) => File.ReadAllText(path);

    private static void Write(string path, string content) => Sandbox.Outside(path, content);

    // ---------- in and out ----------

    [Theory, MemberData(nameof(Ways))]
    public async Task Everything_is_copied_and_leaves_nothing_behind(string how)
    {
        using var box = new ReShadeBox();
        DesiredFile[] all = [.. box.Core(), .. box.Look(), box.Sound()];
        var untouched = box.Box.Snapshot();

        Assert.Empty((await box.Apply(all)).Warnings);
        foreach (var file in all)
        {
            Assert.Equal(Read(file.SourcePath), Read(box.Box.Install.Resolve(file.Target)));
            Assert.False(new RealFileSystem().SameFile(file.SourcePath, box.Box.Install.Resolve(file.Target)));
        }
        var engine = box.Box.Engine();
        Assert.Equal(IModStore.ReShadeId, engine.ManagedOwners[all[0].Target]);
        Assert.Equal(all.Length, engine.ManagedTargets.Count);
        Assert.False(engine.Preview(all).NeedsApply);
        Assert.Empty(engine.CheckDrift());

        Write(box.Log, "log 1");
        await box.Leave(how);
        Assert.False(File.Exists(box.Dll) || File.Exists(box.Ini) || File.Exists(box.Log));
        Assert.Equal("log 1", Read(box.StoredLog));
        Assert.False(Directory.Exists(box.Box.G(ReShadePaths.Presets)) || Directory.Exists(box.Box.G(ReShadePaths.ShaderRoot)));
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
    }

    [Fact]
    public async Task Presets_and_shaders_are_installed_without_ReShade_and_stay_when_it_goes()
    {
        using var box = new ReShadeBox();
        await box.Apply(box.Look());
        Assert.Equal(ReShadeBox.PresetText(), Read(box.Preset()));
        await box.Apply([.. box.Core(), .. box.Look()]);
        Write(box.Preset(), "PLAYER look");
        await box.Remove(IModStore.ReShadeId);
        Assert.Equal("PLAYER look", Read(box.Preset()));
        Assert.True(File.Exists(box.Shader) && !File.Exists(box.Dll) && !File.Exists(box.Ini));
        Assert.False(box.Box.Engine().Preview(box.Look()).NeedsApply);
    }

    [Theory]
    [InlineData(FileKind.ReShadeCore, "ReadyOrNot/Binaries/Win64/d3d11.dll")]
    [InlineData(FileKind.ReShadeCore, "ReadyOrNot/Binaries/Win64/dsound.dll")]
    [InlineData(FileKind.ReShadeCore, "ReadyOrNot/Binaries/Win64/ReShade.log")]
    [InlineData(FileKind.BankLoader, "ReadyOrNot/Binaries/Win64/dxgi.dll")]
    [InlineData(FileKind.ReShadePreset, "ReadyOrNot/Binaries/Win64/Look.ini")]
    [InlineData(FileKind.ReShadePreset, "ReadyOrNot/Binaries/Win64/ReShade.ini")]
    [InlineData(FileKind.ReShadePreset, "ReadyOrNot/Binaries/Win64/reshade-presets/sub/Look.ini")]
    [InlineData(FileKind.ReShadePreset, "ReadyOrNot/Binaries/Win64/reshade-presets/Look.dll")]
    [InlineData(FileKind.ReShadeShader, "ReadyOrNot/Binaries/Win64/reshade-shaders/A.fx")]
    [InlineData(FileKind.ReShadeShader, "ReadyOrNot/Binaries/Win64/dxgi.dll")]
    public async Task No_other_place_is_written_to(FileKind kind, string target)
    {
        using var box = new ReShadeBox();
        var file = box.Look()[0] with { Kind = kind, Target = InstallTarget.Create(TargetRoot.Game, target) };
        var before = box.Box.Snapshot();
        Assert.Contains("没有做任何改动", (await Assert.ThrowsAsync<DeploymentException>(() => box.Apply(file))).Message);
        Assert.Equal(before, box.Box.Snapshot());
    }

    [Fact]
    public void Paths_that_are_too_long_are_reported_for_the_mod_and_for_ReShade()
    {
        using var box = new ReShadeBox();
        box.Box.MaxPath = box.Shader.Length;
        Assert.Contains(box.Shader, box.Box.Engine().FindTooLong([.. box.Core(), .. box.Look()]).Single(r => r.ModId == ReShadeBox.LookId).Message);
        box.Box.MaxPath = box.Dll.Length;
        Assert.Contains(box.Box.Engine().FindTooLong([.. box.Core(), .. box.Look()]), r => r.ModId == IModStore.ReShadeId);
    }

    // ---------- a dxgi.dll of somebody else ----------

    [Theory]
    [InlineData("other tool", true)]
    [InlineData("other tool", false)]
    [InlineData("same", true)]
    public async Task A_dll_that_is_not_ours_is_never_touched_and_the_presets_are_installed(string content, bool settings)
    {
        using var box = new ReShadeBox();
        DesiredFile[] all = [.. box.Core(), .. box.Look(), .. box.Bank.Loader(), box.Sound()];
        Write(box.Dll, content == "same" ? ReShadeBox.DllText() : content);
        if (settings) Write(box.Ini, "THEIR ini");
        Write(box.Log, "their log");
        var untouched = box.Box.Snapshot();

        var skipped = Assert.Single(box.Box.Engine().Preview(all).Skipped);
        Assert.Equal((all[0].Target, IModStore.ReShadeId), (skipped.Target, skipped.ModId));
        Assert.Contains("预设和着色器不会起作用", Assert.Single((await box.Apply(all)).Warnings));
        // Not even the settings beside it.
        Assert.Null(box.Box.Engine().ChooseReShadePreset("Look.ini"));
        Assert.Equal(settings ? "THEIR ini" : null, File.Exists(box.Ini) ? Read(box.Ini) : null);
        Assert.True(File.Exists(box.Preset()) && File.Exists(box.Shader) && File.Exists(box.Bank.Dll));
        Assert.DoesNotContain(all[0].Target, box.Box.Engine().ManagedTargets);
        Assert.False(box.Box.Engine().Preview(all).NeedsApply);
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
    }

    [Fact]
    public async Task A_dll_put_over_ours_is_no_longer_ours_and_stays()
    {
        using var box = new ReShadeBox();
        DesiredFile[] all = [.. box.Core(), .. box.Look(), .. box.Bank.Loader()];
        await box.Apply(all);
        // The same engine has looked at the dll before.
        var engine = box.Box.Engine();
        Assert.Contains(all[0].Target, engine.ManagedTargets);
        Write(box.Dll, "other tool");
        Write(box.Ini, "PLAYER ini");
        Assert.DoesNotContain(all[0].Target, engine.ManagedTargets);
        Assert.DoesNotContain(all[0].Target, engine.ManagedOwners.Keys);
        Assert.Contains(InstallTarget.Create(TargetRoot.Game, RonbankPaths.Dll), engine.ManagedTargets);
        Assert.Null(engine.ChooseReShadePreset("Look.ini"));
        // No file is to be moved, but there is something to apply; once.
        DesiredFile[] rest = all[2..];
        Assert.True(engine.Preview(rest) is { NeedsApply: true, HasChanges: false });
        Assert.Contains("别的程序换掉了", Assert.Single((await box.Apply(rest)).Warnings, w => w.Contains(box.Dll)));
        Assert.False(box.Box.Engine().Preview(rest).NeedsApply);
        Assert.Empty(box.Box.Engine().CheckDrift());
        await box.Restore();
        Assert.Equal(("other tool", "PLAYER ini"), (Read(box.Dll), Read(box.Ini)));
        Assert.Empty(box.Box.Engine().StoredPlayerFiles);
        File.Delete(box.Dll);
        await box.Apply(all);
        Assert.Equal((ReShadeBox.DllText(), ReShadeBox.IniText()), (Read(box.Dll), Read(box.Ini)));
    }

    [Fact]
    public async Task Shader_packages_stay_ours_when_another_ReShade_is_put_over_ours()
    {
        using var box = new ReShadeBox();
        var package = box.Package();
        await box.Apply([.. box.Core(), package, .. box.Look()]);
        Write(box.Dll, "MOD " + ReShadePaths.ContentMark + " of the player");
        Assert.Contains(package.Target, box.Box.Engine().ManagedTargets);
        await box.Apply([package, .. box.Look()]);
        Assert.True(File.Exists(box.Box.G(ReShadeBox.PackagePath)));
        await box.Apply();
        Assert.False(File.Exists(box.Box.G(ReShadeBox.PackagePath)));
        Assert.True(File.Exists(box.Dll));
    }

    /// <summary>The installer of ReShade writes the very same shaders. Taking "ours" away would leave the player's ReShade without them.</summary>
    [Theory]
    [InlineData(false), InlineData(true)]
    public async Task The_standard_shaders_stay_with_another_ReShade_put_over_ours(bool restore)
    {
        using var box = new ReShadeBox();
        DesiredFile[] look = box.Look();
        await box.Apply([.. box.Core(), box.Standard(), .. look]);
        var shader = box.Box.G(ReShadeBox.StandardPath);
        Assert.Equal("MOD standard", Read(shader));
        Write(box.Dll, "MOD " + ReShadePaths.ContentMark + " of the player");
        Assert.DoesNotContain(box.Standard().Target, box.Box.Engine().ManagedTargets);
        await (restore ? box.Restore() : box.Apply(look));
        Assert.Equal("MOD standard", Read(shader));
        await box.Restore();
        Assert.Equal("MOD standard", Read(shader));
        Assert.False(File.Exists(box.Shader));

        // Another tool has no use for them.
        File.Delete(shader);
        File.Delete(box.Dll);
        await box.Apply([.. box.Core(), box.Standard(), .. look]);
        Write(box.Dll, "other tool");
        await (restore ? box.Restore() : box.Apply(look));
        Assert.False(File.Exists(shader));
        await box.Restore();

        // While the dll is ours they leave with it.
        File.Delete(box.Dll);
        await box.Apply([.. box.Core(), box.Standard(), .. look]);
        await box.Apply();
        Assert.False(File.Exists(shader) || File.Exists(box.Dll));
    }

    /// <summary>The player ran ReShade's own installer, which leaves the settings that are there.</summary>
    [Theory]
    [InlineData("apply", false)]
    [InlineData("restore", false)]
    [InlineData("restore", true)]
    [InlineData("set aside", true)]
    public async Task Settings_stay_with_a_newer_ReShade_put_over_ours(string how, bool changed)
    {
        using var box = new ReShadeBox();
        DesiredFile[] all = [.. box.Core(), .. box.Look()];
        // From an even earlier one; ours took its place.
        Write(box.Ini, "PLAYER old ini");
        await box.Apply(all);
        Write(box.Dll, ReShadeBox.DllText("new"));
        if (changed) Write(box.Ini, "PLAYER ini");
        var (settings, time) = (Read(box.Ini), File.GetLastWriteTimeUtc(box.Ini));

        Assert.DoesNotContain(box.Box.Engine().Preview(all).Steps, s => s.Target.Equals(all[1].Target));
        if (how == "set aside")
        {
            await box.Box.Engine().SetAsideAsync([all[0].Target, all[1].Target], null, Ct);
            Assert.DoesNotContain("ReShadeCore", Read(box.Box.ManifestFile));
            await box.Restore();
            // The place is free again, so what was there first comes back.
            Assert.Equal("PLAYER old ini", Read(box.Ini));
            box.Scripts.AssertOnce("set aside", "PLAYER ini", "PLAYER old ini");
            return;
        }
        if (how == "apply") await box.Apply(all);
        await box.Restore();
        Assert.Equal((ReShadeBox.DllText("new"), settings, time), (Read(box.Dll), Read(box.Ini), File.GetLastWriteTimeUtc(box.Ini)));
        box.Scripts.AssertOnce("restored", ["PLAYER old ini", .. changed ? new[] { "PLAYER ini" } : []]);
        Assert.Contains("_superseded", box.Scripts.Places("PLAYER old ini").Single());
    }

    // ---------- undoing ----------

    /// <summary>Size and time of the file are the same as of ours; only the content tells.</summary>
    [Theory]
    [InlineData(ReShadePaths.Dll, false)]
    [InlineData(ReShadePaths.Settings, false)]
    [InlineData(ReShadePaths.Presets + "/Look.ini", false)]
    [InlineData(RonbankPaths.Dll, false)]
    [InlineData(RonbankPaths.Settings, false)]
    [InlineData(ReShadePaths.Dll, true)]
    [InlineData(ReShadePaths.Presets + "/Look.ini", true)]
    public async Task Undoing_deletes_only_what_is_proven_to_be_ours(string place, bool update)
    {
        var met = 0;
        for (var crashAt = 0; ; crashAt++)
        {
            using var box = new ReShadeBox();
            DesiredFile[] old = [.. box.Core(), .. box.Look(), .. box.Bank.Loader()];
            DesiredFile[] all = update ? [.. box.Core("2"), .. box.Look("2"), .. box.Bank.Loader()] : old;
            if (update) await box.Apply(old);
            var engine = box.Box.Engine();
            box.Box.Fs.CrashAt = crashAt;
            try
            {
                await engine.ApplyAsync(all, null, Ct);
                Assert.True(met > 0);
                return;
            }
            catch (Exception) when (box.Box.Fs.Dead)
            {
            }
            var path = box.Box.G(place);
            var source = all.Single(f => f.Target.RelativePath == place).SourcePath;
            // Committed runs are not undone.
            if (!File.Exists(path) || Read(path) != Read(source) || File.Exists(box.Box.ManifestFileOrNull) && Read(box.Box.ManifestFileOrNull).Contains(JsonSerializer.Serialize(source))) continue;
            met++;
            var time = File.GetLastWriteTimeUtc(path);
            var theirs = "PLAYER".PadRight((int)new FileInfo(path).Length, '!');
            File.WriteAllText(path, theirs);
            File.SetLastWriteTimeUtc(path, time);
            await box.Box.Engine().RecoverAsync(Ct);
            Assert.Equal(theirs, Read(path));
            Assert.False(box.Box.HasJournal);
        }
    }

    [Fact]
    public async Task Undoing_needs_no_library_to_prove_it()
    {
        for (var crashAt = 0; ; crashAt++)
        {
            using var box = new ReShadeBox();
            DesiredFile[] all = [.. box.Look(), .. box.Core()];
            var game = Directory.GetFiles(box.Box.Game, "*", SearchOption.AllDirectories).Order().ToArray();
            var engine = box.Box.Engine();
            box.Box.Fs.CrashAt = crashAt;
            try
            {
                await engine.ApplyAsync(all, null, Ct);
                Assert.True(crashAt > 10);
                return;
            }
            catch (Exception) when (box.Box.Fs.Dead)
            {
            }
            if (File.Exists(box.Box.ManifestFileOrNull)) continue;
            foreach (var file in all) File.Delete(file.SourcePath);
            await box.Box.Engine().RecoverAsync(Ct);
            Assert.Equal(game, Directory.GetFiles(box.Box.Game, "*", SearchOption.AllDirectories).Order());
        }
    }

    // ---------- the virus scanner ----------

    [Theory]
    [InlineData("gone")]
    [InlineData("denied")]
    [InlineData("infected")]
    public async Task A_dll_that_cannot_stay_does_not_keep_the_rest_out(string how)
    {
        using var box = new ReShadeBox();
        DesiredFile[] all = [.. box.Core(), .. box.Look(), .. box.Bank.Loader(), box.Sound()];
        var untouched = box.Box.Snapshot();
        var engine = box.Box.Engine();
        box.Box.Fs.Fail = (operation, path) =>
        {
            if (how == "gone" && !path.StartsWith(box.Dll, StringComparison.Ordinal)) File.Delete(box.Dll);
            if (!path.StartsWith(box.Dll, StringComparison.Ordinal)) return null;
            return (how, operation) switch
            {
                ("denied", "copy") => new UnauthorizedAccessException(),
                ("infected", "copy") => new IOException("virus", unchecked((int)0x800700E1)),
                _ => null,
            };
        };
        var said = Assert.Single((await engine.ApplyAsync(all, null, Ct)).Warnings);
        Assert.Contains(how == "denied" ? "没有写入权限" : "隔离", said);
        Assert.Contains("ReShade", said);
        Assert.False(File.Exists(box.Dll) || File.Exists(box.Ini) || box.Box.HasJournal);
        Assert.True(File.Exists(box.Preset()) && File.Exists(box.Shader) && File.Exists(box.Bank.Dll));
        Assert.Null(box.Box.Engine().ChooseReShadePreset("Look.ini"));

        Assert.True(box.Box.Engine().Preview(all).NeedsApply);
        await box.Apply(all);
        Assert.Equal(ReShadeBox.DllText(), Read(box.Dll));
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
    }

    /// <summary>Whatever it is: the player closes the other program and applies again.</summary>
    [Theory]
    [InlineData("dll", "copy")]
    [InlineData("dll", "rename")]
    [InlineData("settings", "rename")]
    [InlineData("preset", "copy")]
    [InlineData("shader", "copy")]
    [InlineData("ronbank.ini", "copy")]
    public async Task A_new_file_that_another_program_holds_undoes_everything(string what, string at)
    {
        using var box = new ReShadeBox();
        DesiredFile[] all = [.. box.Core(), .. box.Look(), .. box.Bank.Loader(), box.Sound()];
        var untouched = box.Box.Snapshot();
        var held = what switch { "dll" => box.Dll, "settings" => box.Ini, "preset" => box.Preset(), "shader" => box.Shader, _ => box.Bank.Ini };
        var engine = box.Box.Engine();
        box.Box.Fs.Fail = (operation, path) => operation == at && path.StartsWith(held, StringComparison.Ordinal) ? Errors.SharingViolation() : null;
        var error = await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(all, null, Ct));
        Assert.Contains(held, error.Message);
        Assert.Contains("占用", error.Message);
        Assert.Contains("请关闭", error.Message);
        Assert.Null(error.Taken);
        Assert.Equal(untouched, box.Box.Snapshot());
        Assert.False(box.Box.HasJournal);
        Assert.Empty((await box.Box.Engine().ApplyAsync(all, null, Ct)).Warnings);
    }

    [Fact]
    public async Task Both_programs_can_be_taken_away_in_one_run()
    {
        using var box = new ReShadeBox();
        DesiredFile[] all = [.. box.Core(), .. box.Look(), .. box.Bank.Loader(), box.Sound()];
        var engine = box.Box.Engine();
        box.Box.Fs.Fail = (operation, path) => operation == "copy" && (path.StartsWith(box.Dll, StringComparison.Ordinal) || path.StartsWith(box.Bank.Dll, StringComparison.Ordinal)) ? new UnauthorizedAccessException() : null;
        var result = await engine.ApplyAsync(all, null, Ct);
        Assert.Equal(2, result.Warnings.Count);
        Assert.Equal(result.Warnings, result.ToolsLeftOut);
        Assert.Contains(result.Warnings, w => w.StartsWith("ReShade 的 dxgi.dll", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.StartsWith("ronbank 的 dsound.dll", StringComparison.Ordinal));
        Assert.Equal(all.Length - 4, box.Box.Engine().ManagedTargets.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task While_the_running_game_holds_our_dll_nothing_changes(bool update)
    {
        using var box = new ReShadeBox();
        box.Core("2");
        await box.Apply([.. box.Core(), .. box.Look()]);
        Write(box.Ini, "PLAYER ini");
        Write(box.Preset(), "PLAYER look");
        var before = box.Scripts.Snapshot();
        var engine = box.Box.Engine();
        box.Box.Fs.Fail = (_, path) => path.StartsWith(box.Dll, StringComparison.Ordinal) ? Errors.SharingViolation() : null;
        Assert.Contains("占用", (await Assert.ThrowsAsync<DeploymentException>(() => engine.ApplyAsync(update ? [.. box.Core("2"), .. box.Look()] : [], null, Ct))).Message);
        Assert.Equal(before, box.Scripts.Snapshot());
    }

    // ---------- presets ----------

    [Theory, MemberData(nameof(Ways))]
    public async Task What_the_player_changed_leaves_and_comes_back(string how)
    {
        using var box = new ReShadeBox();
        DesiredFile[] all = [.. box.Core(), .. box.Look(), box.Sound()];
        await box.Apply(all);
        Write(box.Ini, "PLAYER ini");
        Write(box.Preset(), "PLAYER look");
        Assert.Empty(box.Box.Engine().CheckDrift());
        Assert.False(box.Box.Engine().Preview(all).NeedsApply);

        var result = await box.Leave(how);
        Assert.Equal(("PLAYER ini", "PLAYER look"), (Read(box.StoredIni), Read(box.StoredPreset())));
        Assert.False(Directory.Exists(box.Box.G(ReShadePaths.Presets)));
        Assert.Contains(result.Warnings, w => w.Contains(box.Store));
        Assert.Equal(["ReShade.ini", "reshade-presets/Look.ini"], Assert.Single(box.Box.Engine().StoredPlayerFiles).Files.Order(StringComparer.Ordinal));

        await box.Apply(all);
        Assert.Equal(("PLAYER ini", "PLAYER look"), (Read(box.Ini), Read(box.Preset())));
        Assert.Empty(box.Box.Engine().StoredPlayerFiles);
        Assert.False(box.Box.Engine().Preview(all).NeedsApply);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_preset_is_used_and_the_changed_old_one_returns_with_its_version(bool switchedOffBetween)
    {
        using var box = new ReShadeBox();
        await box.Apply([.. box.Core(), .. box.Look()]);
        Write(box.Ini, "PLAYER ini");
        Write(box.Preset(), "PLAYER look");
        if (switchedOffBetween) await box.Apply();
        var result = await box.Apply([.. box.Core("2"), .. box.Look("2")]);
        // The settings are the player's in every version, a preset belongs to its own.
        Assert.Equal(("PLAYER ini", ReShadeBox.PresetText("2")), (Read(box.Ini), Read(box.Preset())));
        var said = Assert.Single(result.Warnings, w => w.Contains("Look.ini") && w.Contains("换成了新版"));
        Assert.Contains("自动放回", said);
        Assert.Contains("_旧版", Assert.Single(box.Scripts.Places("PLAYER look")));
        Assert.False(box.Box.Engine().Preview([.. box.Core("2"), .. box.Look("2")]).NeedsApply);

        await box.Apply([.. box.Core("2"), .. box.Look()]);
        Assert.Equal("PLAYER look", Read(box.Preset()));
        box.Scripts.AssertOnce("back", "PLAYER ini", "PLAYER look");
    }

    [Fact]
    public async Task The_same_preset_from_a_new_import_keeps_the_change()
    {
        using var box = new ReShadeBox();
        await box.Apply(box.Look());
        Write(box.Preset(), "PLAYER look");
        DesiredFile[] again = [box.LookFile("again", FileKind.ReShadePreset, $"{ReShadePaths.Presets}/Look.ini", ReShadeBox.PresetText()), .. box.Look()[1..]];
        await box.Apply(again);
        Assert.Equal("PLAYER look", Read(box.Preset()));
        Assert.False(box.Box.Engine().Preview(again).NeedsApply);
        await box.Restore();
        Assert.Equal("PLAYER look", Read(box.StoredPreset()));
    }

    [Fact]
    public async Task A_changed_preset_that_the_new_version_does_not_have_is_kept()
    {
        using var box = new ReShadeBox();
        await box.Apply(box.Look());
        Write(box.Preset("Only.ini"), "PLAYER only");
        var result = await box.Apply(box.Look("2"));
        Assert.Contains(result.Warnings, w => w.Contains("新版不再包含") && w.Contains("Only.ini"));
        Assert.False(File.Exists(box.Preset("Only.ini")));
        await box.Apply(box.Look());
        Assert.Equal("PLAYER only", Read(box.Preset("Only.ini")));
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task Presets_the_player_made_stay_where_they_are(string how)
    {
        using var box = new ReShadeBox();
        await box.Apply([.. box.Core(), .. box.Look(), box.Sound()]);
        Write(box.Preset("Mine.ini"), "PLAYER mine");
        await box.Leave(how);
        Assert.Equal([box.Preset("Mine.ini")], Directory.GetFiles(box.Box.G(ReShadePaths.Presets)));
        Assert.Empty(box.Box.Engine().SetAside);
        // Emptied by the player, the folder goes with the next mod, though we did not make it this time.
        await box.Apply(box.Look());
        File.Delete(box.Preset("Mine.ini"));
        await box.Restore();
        Assert.False(Directory.Exists(box.Box.G(ReShadePaths.Presets)));
    }

    [Fact]
    public async Task A_file_of_the_player_in_the_place_of_a_preset_comes_back()
    {
        using var box = new ReShadeBox();
        box.Look();
        Write(box.Preset(), "by hand");
        var untouched = box.Box.Snapshot();
        await box.Apply(box.Look());
        Write(box.Preset(), "PLAYER look");
        await box.Apply();
        Assert.Equal("by hand", Read(box.Preset()));
        Assert.Equal("PLAYER look", Read(box.StoredPreset()));
        await box.Apply(box.Look());
        Assert.Equal("PLAYER look", Read(box.Preset()));
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
    }

    [Fact]
    public async Task A_script_mod_with_the_name_used_here_keeps_its_own_files()
    {
        using var box = new ReShadeBox();
        var script = box.Scripts.Script("Odd", "v1", "reshade-loader/reshade-presets/Look.ini", "MOD odd");
        DesiredFile[] all = [.. box.Core(), .. box.Look(), script];
        await box.Apply(all);
        Write(box.Preset(), "PLAYER look");
        Write(box.Scripts.InMods("reshade-loader/reshade-presets/Look.ini"), "PLAYER odd");
        await box.Apply();
        await box.Apply(all[..^1]);
        Assert.Equal("PLAYER look", Read(box.Preset()));
        Assert.False(Directory.Exists(box.Scripts.InMods("reshade-loader")));
        await box.Apply(all);
        Assert.Equal("PLAYER odd", Read(box.Scripts.InMods("reshade-loader/reshade-presets/Look.ini")));
        box.Scripts.AssertOnce("end", "PLAYER look", "PLAYER odd");
    }

    // ---------- shaders ----------

    [Fact]
    public async Task A_shader_put_in_by_hand_is_backed_up_and_comes_back()
    {
        using var box = new ReShadeBox();
        box.Look(); box.Look("2");
        Write(box.Shader, "by hand");
        Write(box.Box.G(ReShadePaths.Shaders + "/Own.fx"), "own");
        var untouched = box.Box.Snapshot();
        await box.Apply(box.Look());
        Assert.Equal("by hand", Read(box.Box.Original(ReShadeBox.ShaderPath)));
        await box.Apply(box.Look("2"));
        Assert.Equal("MOD shader 2", Read(box.Shader));
        await box.Restore();
        Assert.Equal(untouched, box.Box.Snapshot());
    }

    /// <summary>The player's own presets may use it, and by itself it does nothing. A preset is what the player switched off.</summary>
    [Fact]
    public async Task The_same_shader_put_in_by_hand_stays_when_the_mod_leaves()
    {
        using var box = new ReShadeBox();
        box.Look();
        Write(box.Shader, "MOD shader 1");
        Write(box.Preset(), ReShadeBox.PresetText());
        await box.Apply(box.Look());
        Assert.Equal(InstallTarget.Create(TargetRoot.Game, ReShadeBox.ShaderPath), Assert.Single(box.Box.Engine().StayingFiles));
        await box.Apply();
        Assert.Equal("MOD shader 1", Read(box.Shader));
        Assert.False(File.Exists(box.Preset()));
        Assert.Equal([$"{ReShadePaths.Presets}/Look.ini"], Assert.Single(box.Box.Engine().SetAside).Files);
        Assert.Empty(box.Box.Engine().ManagedTargets);
    }

    [Fact]
    public async Task A_changed_shader_is_replaced_and_kept_aside()
    {
        using var box = new ReShadeBox();
        await box.Apply(box.Look());
        Write(box.Shader, "PLAYER shader");
        Assert.Equal(DriftKind.Changed, Assert.Single(box.Box.Engine().CheckDrift()).Kind);
        await box.Apply(box.Look());
        Assert.Equal("MOD shader 1", Read(box.Shader));
        Assert.Contains("_superseded", Assert.Single(box.Scripts.Places("PLAYER shader")));
    }

    // ---------- records ----------

    private static int VersionOf(string json) => JsonDocument.Parse(json).RootElement.GetProperty("Version").GetInt32();

    [Fact]
    public async Task Records_have_version_3_only_with_ReShade_files_and_nothing_an_older_program_stumbles_over()
    {
        using var box = new ReShadeBox();
        foreach (var some in new[] { box.Core(), box.Look() })
        {
            await box.Apply([.. some, .. box.Bank.Loader(), box.Sound()]);
            var text = Read(box.Box.ManifestFile);
            Assert.Equal(3, VersionOf(text));
            using (var json = JsonDocument.Parse(text))
            {
                Assert.Equal("FmodBank", Assert.Single(json.RootElement.GetProperty("Entries").EnumerateArray()).GetProperty("Kind").GetString());
                Assert.Equal((2, some.Length), (json.RootElement.GetProperty("BankLoader").GetArrayLength(), json.RootElement.GetProperty("ReShade").GetArrayLength()));
            }
            Assert.Equal(some.Length + 3, box.Box.Engine().ManagedTargets.Count);
        }
        await box.Apply([.. box.Bank.Loader(), box.Sound()]);
        Assert.Equal(2, VersionOf(Read(box.Box.ManifestFile)));
        await box.Apply(box.Sound());
        Assert.Equal(1, VersionOf(Read(box.Box.ManifestFile)));
        Assert.DoesNotContain("ReShade", Read(box.Box.ManifestFile));
    }

    [Fact]
    public async Task The_journal_has_version_3_when_ReShade_files_come_or_leave()
    {
        using var box = new ReShadeBox();
        async Task<int> JournalVersion(params DesiredFile[] files)
        {
            var engine = box.Box.Engine();
            var version = 0;
            box.Box.Fs.Fail = (operation, path) =>
            {
                if (version == 0 && operation == "append") version = VersionOf(Read(Path.Combine(Path.GetDirectoryName(path)!, "journal.json")));
                return null;
            };
            await engine.ApplyAsync(files, null, Ct);
            return version;
        }
        Assert.Equal(2, await JournalVersion([.. box.Bank.Loader()]));
        Assert.Equal(3, await JournalVersion([.. box.Bank.Loader(), .. box.Look()]));
        Assert.Equal(3, await JournalVersion([.. box.Bank.Loader()]));
        Assert.Equal(2, await JournalVersion());
    }

    [Fact]
    public async Task Lost_records_find_the_files_again_and_leave_what_is_unsure()
    {
        using var box = new ReShadeBox();
        DesiredFile[] all = [.. box.Core(), .. box.Look()];
        await box.Apply(all);
        File.WriteAllText(box.Box.ManifestFile, "{ broken");
        Assert.Contains((await box.Restore()).Warnings, w => w.Contains("ReShade 的文件夹里有 4 个文件"));
        Assert.True(File.Exists(box.Dll) && File.Exists(box.Preset()) && File.Exists(box.Shader));

        File.WriteAllText(box.Box.ManifestFile, "{ broken");
        await box.Apply(all);
        await box.Restore();
        Assert.False(File.Exists(box.Preset()) || File.Exists(box.Shader));
        // Whose dll it is cannot be known any more.
        Assert.Equal(ReShadeBox.DllText(), Read(box.Dll));
    }

    [Fact]
    public async Task Records_follow_a_moved_game_though_the_player_changed_a_preset()
    {
        using var box = new ReShadeBox();
        await box.Apply([.. box.Core(), .. box.Look()]);
        Write(box.Preset(), "PLAYER look");
        var game = Path.Combine(box.Box.Root, "game 2");
        Directory.Move(box.Box.Game, game);
        var install = box.Box.Install with { RootPath = game };
        var factory = new DeploymentEngineFactory(box.Box.State, Sandbox.NewFs());
        Assert.True(factory.TryFollowMovedGame(box.Box.Game, install, box.Box.Library));
        Assert.False(factory.Create(install, box.Box.Library).Preview([.. box.Core(), .. box.Look()]).NeedsApply);
    }

    // ---------- set aside ----------

    [Fact]
    public async Task One_put_in_by_hand_can_be_set_aside_and_only_comes_back_when_ours_is_gone()
    {
        using var box = new ReShadeBox();
        box.Core();
        Write(box.Dll, "by hand");
        Write(box.Ini, "PLAYER ini");
        Write(box.Log, "their log");
        Write(box.Shader, "by hand shader");
        Write(box.Preset("Mine.ini"), "PLAYER mine");
        var untouched = box.Box.Snapshot();
        InstallTarget[] files = [.. new[] { ReShadePaths.Dll, ReShadePaths.Settings, ReShadePaths.Log, ReShadeBox.ShaderPath, ReShadePaths.Presets + "/Mine.ini" }.Select(p => InstallTarget.Create(TargetRoot.Game, p))];
        var entry = await box.Box.Engine().SetAsideAsync(files, null, Ct);
        // No empty folders are left.
        Assert.False(Directory.Exists(box.Box.G(ReShadePaths.ShaderRoot)) || Directory.Exists(box.Box.G(ReShadePaths.Presets)));

        await box.Apply(box.Core());
        Assert.Contains("需要 ReShade 的 Mod", Assert.Single((await box.Box.Engine().PutBackAsync(entry.Id, null, Ct)).Warnings));
        Assert.Equal(ReShadeBox.DllText(), Read(box.Dll));
        Assert.Equal("PLAYER mine", Read(box.Preset("Mine.ini")));
        await box.Apply();
        Assert.Empty((await box.Box.Engine().PutBackAsync(entry.Id, null, Ct)).Warnings);
        Assert.Equal(untouched, box.Box.Snapshot());
    }
}
