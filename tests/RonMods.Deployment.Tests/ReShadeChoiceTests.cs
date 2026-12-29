using System.Text;
using RonMods.Contracts;

namespace RonMods.Deployment.Tests;

/// <summary><see cref="IDeploymentEngine.ChooseReShadePreset"/>.</summary>
public class ReShadeChoiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Read(string path) => File.ReadAllText(path);

    private static async Task<(ReShadeBox Box, DesiredFile[] All)> Installed()
    {
        var box = new ReShadeBox();
        DesiredFile[] all = [.. box.Core(), .. box.Look(), box.Sound()];
        await box.Apply(all);
        return (box, all);
    }

    [Fact]
    public async Task The_preset_is_chosen_and_nothing_is_pending_afterwards()
    {
        var (box, all) = await Installed();
        using var _ = box;
        Assert.Null(box.Box.Engine().ChooseReShadePreset("Look.ini"));
        Assert.Equal("[GENERAL]\r\nPresetPath=.\\reshade-presets\\Look.ini\r\nMod=1\r\n\r\n[MIRRORGUN]\r\nPreset=Look.ini\r\n", Read(box.Ini));
        Assert.Equal((byte)'[', File.ReadAllBytes(box.Ini)[0]); // no mark at the start

        var engine = box.Box.Engine();
        Assert.False(engine.Preview(all).NeedsApply);
        Assert.Empty(engine.CheckDrift());
        Assert.Contains(all[1].Target, engine.ManagedTargets);
        var chosen = File.ReadAllBytes(box.Ini);
        Assert.Empty((await box.Apply(all)).Warnings);
        Assert.Equal(chosen, File.ReadAllBytes(box.Ini));

        // Again: not even looked at for writing.
        engine = box.Box.Engine();
        Assert.Null(engine.ChooseReShadePreset("Look.ini"));
        Assert.Equal(0, box.Box.Fs.Calls);

        await box.Apply([.. box.Core("2"), .. box.Look()]);
        Assert.Equal(chosen, File.ReadAllBytes(box.Ini));
        await box.Restore();
        Assert.Equal(chosen, File.ReadAllBytes(box.StoredIni));
    }

    [Theory]
    [InlineData("ours", false)]
    [InlineData("library gone", false)]
    [InlineData("edited", true)]
    [InlineData("picked", true)]
    [InlineData("saved by ReShade", true)]
    public async Task Only_what_the_player_changed_is_called_changed(string how, bool said)
    {
        var (box, all) = await Installed();
        using var _ = box;
        if (how == "library gone")
        {
            // Made from the default settings, as the manager does.
            Sandbox.Outside(all[1].SourcePath, ReShadePaths.DefaultSettings);
            all[1] = all[1] with { Size = new FileInfo(all[1].SourcePath).Length };
            await box.Apply(all);
        }
        Assert.Null(box.Box.Engine().ChooseReShadePreset("Look.ini"));
        var text = Read(box.Ini);
        if (how == "edited") Sandbox.Outside(box.Ini, text.Replace("Mod=1", "Mod=5"));
        if (how == "picked") Sandbox.Outside(box.Ini, text.Replace(@"\Look.ini", @"\Only.ini"));
        if (how == "saved by ReShade") Sandbox.Outside(box.Ini, text.Replace("[MIRRORGUN]", "[OVERLAY]\r\nTutorialProgress=4\r\n\r\n[MIRRORGUN]"));
        var kept = Read(box.Ini);
        if (how == "library gone") File.Delete(all[1].SourcePath);

        var result = await box.Apply([.. box.Look(), box.Sound()]);
        Assert.Equal(said, result.Warnings.Any(w => w.Contains("ReShade.ini")));
        Assert.Equal(kept, Read(box.StoredIni));
        if (how == "library gone") return;
        Assert.Equal(said, (await box.Apply(all)).Warnings.Any(w => w.Contains("ReShade.ini")));
        Assert.Equal(kept, Read(box.Ini));
    }

    [Theory]
    [InlineData(@".\reshade-presets\Mine.ini", true)]
    [InlineData(@".\reshade-presets\Mine,, two.ini", true)]
    [InlineData(@".\reshade-presets\Gone.ini", false)]
    [InlineData(@".\reshade-presets", false)]
    public async Task What_the_player_picked_in_the_game_stays_while_it_is_there(string picked, bool stays)
    {
        var (box, _) = await Installed();
        using var _box = box;
        Sandbox.Outside(box.Preset("Mine.ini"), "PLAYER mine");
        Sandbox.Outside(box.Preset("Mine, two.ini"), "PLAYER mine 2");
        box.Box.Engine().ChooseReShadePreset("Look.ini");
        Sandbox.Outside(box.Ini, Read(box.Ini).Replace(@".\reshade-presets\Look.ini", picked));
        Assert.Null(box.Box.Engine().ChooseReShadePreset("Look.ini"));
        Assert.Contains("PresetPath=" + (stays ? picked : @".\reshade-presets\Look.ini") + "\r\n", Read(box.Ini));
        // Another one has the highest priority now.
        Assert.Null(box.Box.Engine().ChooseReShadePreset("Only.ini"));
        Assert.Contains(@"PresetPath=.\reshade-presets\Only.ini", Read(box.Ini));
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("mark")]
    [InlineData("other")]
    public async Task The_encoding_and_every_other_byte_survive(string how)
    {
        using var box = new ReShadeBox();
        await box.Apply([.. box.Core(), box.LookFile("zh", FileKind.ReShadePreset, $"{ReShadePaths.Presets}/夜晚.ini", "Techniques=")]);
        // "other": the same path in GBK, which is no UTF-8.
        byte[] name = how == "other" ? [0xD2, 0xB9, 0xCD, 0xED] : Encoding.UTF8.GetBytes("截图");
        byte[] before = [.. how == "mark" ? Encoding.UTF8.Preamble : [], .. "[SCREENSHOT]\r\nSavePath=C:\\"u8, .. name, .. "\r\n[GENERAL]\r\nPresetPath=\r\n"u8];
        File.WriteAllBytes(box.Ini, before);
        Assert.Null(box.Box.Engine().ChooseReShadePreset("夜晚.ini"));
        byte[] expected = [.. before[..^2], .. ".\\reshade-presets\\夜晚.ini\r\n\r\n[MIRRORGUN]\r\nPreset=夜晚.ini\r\n"u8];
        Assert.Equal(expected, File.ReadAllBytes(box.Ini));
        Assert.Null(box.Box.Engine().ChooseReShadePreset("夜晚.ini"));
        Assert.Equal(expected, File.ReadAllBytes(box.Ini));
    }

    [Fact]
    public async Task Whether_a_preset_would_be_chosen_is_known_beforehand_without_writing()
    {
        var (box, all) = await Installed();
        using var _ = box;
        var before = box.Scripts.Snapshot();
        var engine = box.Box.Engine();
        Assert.True(engine.WouldChooseReShadePreset("Look.ini"));
        Assert.True(engine.WouldChooseReShadePreset("Only.ini"));
        foreach (var name in new[] { "Gone.ini", "", "../ReShade.ini" }) Assert.False(engine.WouldChooseReShadePreset(name));
        Assert.Equal((0, before), (box.Box.Fs.Calls, box.Scripts.Snapshot()));

        // The order of the two is changed and changed back.
        foreach (var (chosen, other) in new[] { ("Look.ini", "Only.ini"), ("Only.ini", "Look.ini"), ("Look.ini", "Only.ini") })
        {
            Assert.Null(engine.ChooseReShadePreset(chosen));
            Assert.False(engine.WouldChooseReShadePreset(chosen));
            Assert.True(engine.WouldChooseReShadePreset(other));
        }
        // Another window holds the lock: it only reads.
        using (new FileStream(Directory.GetFiles(box.Box.State, "lock", SearchOption.AllDirectories).Single(), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.True(box.Box.Engine().WouldChooseReShadePreset("Only.ini"));

        // Where choosing would fail or do nothing, it is not promised.
        foreach (var held in new[] { box.Dll, box.Ini })
        {
            engine = box.Box.Engine();
            box.Box.Fs.Loaded = held;
            Assert.False(engine.WouldChooseReShadePreset("Only.ini"));
        }
        foreach (var unreadable in new[] { "manifest.json", "ReShade.ini" })
        {
            engine = box.Box.Engine();
            box.Box.Fs.FailRead = path => path.EndsWith(unreadable, StringComparison.Ordinal) ? new UnauthorizedAccessException() : null;
            Assert.False(engine.WouldChooseReShadePreset("Only.ini"));
        }
        Sandbox.Outside(box.Dll, "by hand");
        Assert.False(box.Box.Engine().WouldChooseReShadePreset("Only.ini"));
        File.Delete(box.Dll);
        await box.Apply(all[2..]);
        Assert.False(box.Box.Engine().WouldChooseReShadePreset("Only.ini"));
    }

    [Fact]
    public async Task Only_settings_that_are_ours_are_written_and_only_for_a_preset_that_is_there()
    {
        using var box = new ReShadeBox();
        // Left by an earlier ReShade; no dll at all.
        Sandbox.Outside(box.Ini, "THEIR ini");
        await box.Apply(box.Look());
        Assert.Null(box.Box.Engine().ChooseReShadePreset("Look.ini"));
        Assert.Equal("THEIR ini", Read(box.Ini));

        await box.Apply([.. box.Core(), .. box.Look()]);
        foreach (var name in new[] { "Gone.ini", "", "..", "../ReShade.ini", "sub/Look.ini", "Look.txt", "a:b.ini" }) Assert.Null(box.Box.Engine().ChooseReShadePreset(name));
        Assert.Equal(ReShadeBox.IniText(), Read(box.Ini));
        File.Delete(box.Ini);
        Assert.Null(box.Box.Engine().ChooseReShadePreset("Look.ini"));
        Assert.False(File.Exists(box.Ini));
    }

    [Fact]
    public async Task While_the_game_runs_nothing_is_written_and_that_is_said_only_when_it_matters()
    {
        var (box, _) = await Installed();
        using var _box = box;
        var engine = box.Box.Engine();
        box.Box.Fs.Loaded = box.Dll;
        Assert.Contains("看起来游戏正在运行", engine.ChooseReShadePreset("Look.ini"));
        Assert.Equal(ReShadeBox.IniText(), Read(box.Ini));
        box.Box.Engine().ChooseReShadePreset("Look.ini");
        engine = box.Box.Engine();
        box.Box.Fs.Loaded = box.Dll;
        Assert.Null(engine.ChooseReShadePreset("Look.ini"));
    }

    [Theory]
    [InlineData("write", false)]
    [InlineData("replace", false)]
    [InlineData("replace", true)]
    public async Task Settings_that_cannot_be_written_stay_as_they_are(string at, bool denied)
    {
        var (box, all) = await Installed();
        using var _box = box;
        var before = box.Scripts.Snapshot();
        var engine = box.Box.Engine();
        box.Box.Fs.Fail = (operation, _) => operation != at ? null : denied ? new UnauthorizedAccessException() : Errors.SharingViolation();
        var said = engine.ChooseReShadePreset("Look.ini");
        Assert.Contains("Look.ini", said);
        Assert.Contains(box.Ini, said);
        Assert.Equal(before, box.Scripts.Snapshot());
        Assert.False(box.Box.Engine().Preview(all).NeedsApply);
    }

    [Fact]
    public async Task Settings_that_change_meanwhile_or_are_no_text_or_cannot_be_reached_are_left_alone()
    {
        var (box, _) = await Installed();
        using var _box = box;
        var engine = box.Box.Engine();
        box.Box.Fs.Fail = (operation, _) =>
        {
            if (operation == "write") Sandbox.Outside(box.Ini, "PLAYER ini");
            return null;
        };
        Assert.Contains("刚刚被别的程序改动了", engine.ChooseReShadePreset("Look.ini"));
        Assert.Equal("PLAYER ini", Read(box.Ini));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(box.Ini)!, "*.ronmods-*"));

        File.WriteAllBytes(box.Ini, Encoding.Unicode.GetBytes("[GENERAL]\r\n"));
        Assert.Contains("不是普通的文字文件", box.Box.Engine().ChooseReShadePreset("Look.ini"));
        File.Delete(box.Ini);
        Directory.CreateDirectory(box.Ini);
        Assert.Contains("文件夹", box.Box.Engine().ChooseReShadePreset("Look.ini"));

        using (new FileStream(Directory.GetFiles(box.Box.State, "lock", SearchOption.AllDirectories).Single(), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Contains("另一个管理器窗口", box.Box.Engine().ChooseReShadePreset("Look.ini"));
        File.WriteAllText(box.Box.ManifestFile, "{ \"Version\": 9 }");
        Assert.Contains("更新版本", box.Box.Engine().ChooseReShadePreset("Look.ini"));
    }

    /// <summary>The next run has to find the settings as the stopped one left them.</summary>
    [Fact]
    public async Task Before_an_interrupted_run_is_dealt_with_nothing_is_written()
    {
        for (var crashAt = 0; ; crashAt++)
        {
            using var box = new ReShadeBox();
            DesiredFile[] all = [.. box.Look(), .. box.Core()];
            var untouched = box.Box.Snapshot();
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
            var committed = File.Exists(box.Box.ManifestFileOrNull);
            Assert.Equal(committed, box.Box.Engine().WouldChooseReShadePreset("Look.ini"));
            box.Box.Engine().ChooseReShadePreset("Look.ini");
            await box.Box.Engine().RecoverAsync(Ct);
            if (committed) Assert.Contains("Look.ini", Read(box.Ini));
            else Assert.Equal(untouched, box.Box.Snapshot());
        }
    }

    [Fact]
    public async Task A_stop_anywhere_leaves_the_old_or_the_new_settings_and_nothing_else()
    {
        var (sawOld, sawNew) = (false, false);
        for (var at = 0; ; at++)
        {
            var (box, all) = await Installed();
            using var _box = box;
            Sandbox.Outside(box.Ini, "[GENERAL]\r\nPLAYER=1\r\n");
            var old = box.Scripts.Snapshot();
            var engine = box.Box.Engine();
            box.Box.Fs.CrashAt = at;
            try { engine.ChooseReShadePreset("Look.ini"); }
            catch (CrashException) { }
            var finished = !box.Box.Fs.Dead;
            // No journal, so whoever only asks for one would not know; every start and every run cleans up.
            if (at % 2 == 0) Assert.Null(await box.Box.Engine().RecoverAsync(Ct));
            else await box.Apply(all);
            Assert.Empty(Directory.GetFiles(box.Box.Root, "*.ronmods-*", SearchOption.AllDirectories));
            if (box.Scripts.Snapshot() == old) sawOld = true;
            else
            {
                Assert.Equal("[GENERAL]\r\nPresetPath=.\\reshade-presets\\Look.ini\r\nPLAYER=1\r\n\r\n[MIRRORGUN]\r\nPreset=Look.ini\r\n", Read(box.Ini));
                sawNew = true;
            }
            Assert.False(box.Box.Engine().Preview(all).NeedsApply);
            if (!finished) continue;
            Assert.True(sawOld && sawNew && at >= 2);
            return;
        }
    }
}
