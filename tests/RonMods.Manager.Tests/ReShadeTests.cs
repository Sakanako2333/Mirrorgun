using System.Security.Cryptography;
using System.Text;
using RonMods.Contracts;

namespace RonMods.Manager.Tests;

/// <summary>What ReShade does not share with <see cref="RonbankTests"/>, and its presets and shaders.</summary>
public class ReShadeTests : TestBase
{
    private const string SetupName = "ReShade_Setup_6.9.1.exe";
    private static readonly string Unknown = World.ReShadeDll("7.0.0");

    private static string Preset(params string[] effects) => "PreprocessorDefinitions=\nTechniques=" + string.Join(",", effects.Select(e => $"T_{e}@{e}")) + "\n[A.fx]\nx=1\n";

    private ModPackage Look(string name = "Look", bool enabled = true, params string[] effects) => W.Store.Seed(name, enabled, ($"Presets/{name}.ini", Preset(effects)));

    private async Task<ModPackage> Import(string path, Func<ImportChoices, ImportChoices>? change = null)
    {
        await using var session = await M.BeginImportAsync([path], Ct);
        var choices = ImportChoices.Defaults(session.Analysis);
        return await M.CommitImportAsync(session, change?.Invoke(choices) ?? choices, false, null, Ct);
    }

    private Task<ModPackage> ImportSetup() => Import(W.Setup(SetupName, World.KnownReShade));

    private string[] Ours() => W.Engine.Installed.Where(i => i.Value.Id == IModStore.ReShadeId).Select(i => i.Key.RelativePath).Order(StringComparer.Ordinal).ToArray();
    private void NothingLeft() => Assert.Empty(Directory.Exists(W.Store.StagingRoot) ? Directory.GetFileSystemEntries(W.Store.StagingRoot) : []);

    private void InGame(string relative, string content = "x")
    {
        var path = Path.Combine(W.Game.RootPath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, Encoding.Latin1);
    }

    // ---- import of ReShade ----

    [Fact]
    public async Task The_installer_becomes_the_one_copy_with_settings_of_its_own()
    {
        await Start();
        var setup = W.Setup(SetupName, World.KnownReShade);
        await using (var session = await M.BeginImportAsync([setup], Ct))
        {
            Assert.Equal("6.9.1", session.ReShade?.Version);
            Assert.Equal([setup], session.SourcePaths);
            Assert.Equal(SetupName, session.Analysis.Source.OriginalFileName);
            Assert.Null(session.CurrentReShade);
            Assert.True(Directory.Exists(W.DownloadFolder));
            Assert.Equal(IModStore.ReShadeId, (await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct)).Id);
        }
        Assert.False(Directory.Exists(W.DownloadFolder));
        Assert.Empty(W.State.Mods);
        var kept = W.State.ReShade.Core!;
        Assert.Equal("6.9.1", kept.Version);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(setup))), kept.Source.Sha256);
        Assert.Equal([ReShadePaths.Dll, ReShadePaths.Settings, ReShadePaths.Shaders + "/" + ReShadePaths.StandardMainFile], kept.InstallFiles.Select(f => f.Target!.RelativePath));
        Assert.Equal([false, true, false], kept.Files.Select(f => f.Generated));
        var settings = File.ReadAllText(W.Store.GetSourcePath(kept, kept.Files[1]));
        Assert.Equal(ReShadePaths.DefaultSettings, settings.ReplaceLineEndings("\n"));
        Assert.Contains("SkipLoadingDisabledEffects=1\r\n", settings);
        NothingLeft();
        await using var again = await M.BeginImportAsync([setup], Ct);
        Assert.Equal(kept, again.CurrentReShade);
    }

    [Theory]
    [InlineData("dxgi.dll")]
    [InlineData("x/D3D11.dll")]
    [InlineData("d3d12.dll")]
    [InlineData("ReShade64.dll")]
    public async Task The_dll_alone_is_taken_too_whatever_its_name(string name)
    {
        await Start();
        await Import(W.Archive("r.zip", (name, World.KnownReShade), ("readme.txt", "x")));
        Assert.Equal([ReShadePaths.Dll, ReShadePaths.Settings, ReShadePaths.Shaders + "/" + ReShadePaths.StandardMainFile], W.State.ReShade.Core!.InstallFiles.Select(f => f.Target!.RelativePath));
    }

    [Fact]
    public async Task A_build_nobody_looked_at_needs_an_explicit_yes()
    {
        await Start();
        var setup = W.Setup("ReShade_Setup_7.0.0.exe", Unknown);
        Assert.Contains("mod 库没有改动", (await Assert.ThrowsAsync<ManagerException>(() => Import(setup))).Message);
        Assert.Null(W.Store.ReShade);
        // A yes for ronbank is none for ReShade.
        await Assert.ThrowsAsync<ManagerException>(() => Import(setup, c => c with { TrustBankLoader = true }));
        await Import(setup, c => c with { TrustReShade = true });
        Assert.Null(W.State.ReShade.Core!.Version);
        Assert.False(Directory.Exists(W.DownloadFolder));
    }

    [Fact]
    public async Task A_dll_that_changed_since_it_was_looked_at_is_refused()
    {
        await Start();
        var archive = W.Archive("r.zip", ("dxgi.dll", World.KnownReShade));
        await using var session = await M.BeginImportAsync([archive], Ct);
        W.Archives.Sources[archive]["dxgi.dll"] = Unknown;
        await Assert.ThrowsAsync<ManagerException>(() => M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { TrustReShade = true }, false, null, Ct));
        Assert.Null(W.Store.ReShade);
        NothingLeft();
    }

    [Fact]
    public async Task One_for_32_bit_is_not_taken_and_the_reason_is_said()
    {
        await Start();
        var old = World.ReShadeDll("6.9.1", is64Bit: false);
        W.Analyzer.Issues.Add(new AnalysisIssue(IssueSeverity.Blocking, IssueCode.NothingInstallable, "没有可以安装的内容。", []));
        var error = await Assert.ThrowsAsync<ManagerException>(() => Import(W.Archive("r.zip", ("dxgi.dll", old))));
        Assert.Contains("32 位", error.Message);
        Assert.Contains(ReShadePaths.DownloadName, error.Message);
        W.Analyzer.Issues.Clear();
        // The other one in the same archive is used, and beside a mod it is not worth a word.
        await using (var both = await M.BeginImportAsync([W.Archive("both.zip", ("dxgi.dll", old), ("x/dxgi.dll", World.KnownReShade))], Ct)) Assert.Equal("x/dxgi.dll", both.Analysis.ReShade!.Dll.SourcePath);
        await using (var mod = await M.BeginImportAsync([W.Archive("mod.zip", ("dxgi.dll", old), ("a.pak", "X/a"))], Ct)) Assert.Empty(mod.Analysis.Issues);
        // Neither ReShade nor a dll at all.
        await using (var other = await M.BeginImportAsync([W.Archive("o.zip", ("dxgi.dll", "MZ OptiScaler"), ("d3d11.dll", "crosire's ReShade"))], Ct)) Assert.Null(other.Analysis.ReShade);
    }

    [Fact]
    public async Task Another_program_is_refused_as_before_and_the_installer_comes_alone()
    {
        await Start();
        var other = Path.Combine(W.Root, "Game Trainer.exe");
        File.WriteAllText(other, "MZ");
        Assert.Contains("无法读取", (await Assert.ThrowsAsync<ManagerException>(() => M.BeginImportAsync([other], Ct))).Message);
        Assert.False(Directory.Exists(W.DownloadFolder));

        var setup = W.Setup(SetupName, World.KnownReShade);
        Assert.Contains("单独导入", (await Assert.ThrowsAsync<ManagerException>(() => M.BeginImportAsync([W.Archive("a.zip", ("a.pak", "X/a")), setup], Ct))).Message);
        // What was unpacked does not stay when the import fails later.
        W.Probe.FailAt = "archives.List";
        await Assert.ThrowsAsync<ManagerException>(() => M.BeginImportAsync([setup], Ct));
        Assert.False(Directory.Exists(W.DownloadFolder));
    }

    [Fact]
    public async Task The_one_in_a_mods_archive_is_not_kept()
    {
        await Start();
        var mod = await Import(W.Archive("Look.zip", ("dxgi.dll", World.KnownReShade), ("look.ini", Preset())));
        Assert.Equal([FileKind.ReShadePreset], mod.InstallFiles.Select(f => f.Kind));
        Assert.Null(W.Store.ReShade);
        Assert.True(W.State.ReShade.IsMissing);
        Assert.Null(W.Row(mod).Blocked);
    }

    // ---- download and removal ----

    [Fact]
    public async Task It_is_downloaded_on_request_and_leaves_no_temporary_file()
    {
        Look();
        await Start();
        Assert.True(W.State.ReShade.IsMissing);
        Assert.Empty(W.State.Notices);
        W.DownloadFailure = new ManagerException("现在连不上 reshade.me。");
        await Assert.ThrowsAsync<ManagerException>(() => M.DownloadReShadeAsync(null, Ct));
        Assert.False(Directory.Exists(W.DownloadFolder));

        W.DownloadFailure = null;
        W.Archives.Quarantined = "ReShade64.dll";
        Assert.Contains("杀毒软件", (await Assert.ThrowsAsync<ManagerException>(() => M.DownloadReShadeAsync(null, Ct))).Message);
        W.Archives.Quarantined = null;
        Assert.Equal(IModStore.ReShadeId, (await M.DownloadReShadeAsync(null, Ct)).Id);
        Assert.False(Directory.Exists(W.DownloadFolder));
        Assert.False(W.State.ReShade.IsMissing);
        await Apply();
        Assert.Equal([ReShadePaths.Settings, ReShadePaths.Dll, .. Standard], Ours());

        await M.RemoveReShadeAsync();
        Assert.Equal(2 + Standard.Length, W.State.PendingChanges);
        await Apply();
        Assert.Empty(Ours());
        Assert.True(W.State.ReShade.IsMissing);
        Assert.Single(W.Engine.Installed);
        await M.RemoveReShadeAsync();
        Assert.Equal(1, W.Probe.Count("store.RemoveReShade"));
    }

    // ---- what goes into the game ----

    [Fact]
    public async Task It_comes_and_goes_with_the_mods_that_need_it()
    {
        var look = Look();
        var shaders = W.Store.Seed("Pack", true, ("Shaders/a.fx", "a"));
        W.Store.Seed("Plain", true, ("a.pak", "X/a"));
        await Start();
        await ImportSetup();
        Assert.Equal(2, W.State.ReShade.NeededBy);
        await Apply();
        Assert.Equal(3, Ours().Length);
        Assert.All(W.Engine.Installed.Where(i => i.Value.Id == IModStore.ReShadeId), i => Assert.True(i.Value.Separate));
        Assert.Equal((0, ReShadeFound.Managed), (W.State.PendingChanges, W.State.ReShade.Game));
        await M.SetEnabledAsync([look.Id], false);
        await Apply();
        Assert.Equal(3, Ours().Length);
        await M.SetEnabledAsync([shaders.Id], false);
        await Apply();
        Assert.Empty(Ours());
        Assert.Null(W.State.ReShade.Preset);
    }

    [Theory]
    [InlineData(ReShadeFound.ByHand, false)]
    [InlineData(ReShadeFound.OtherTool, true)]
    public async Task What_is_not_ours_stays_and_is_not_set_up(ReShadeFound found, bool blocked)
    {
        W.Inspector.ReShadeByOthers = found;
        var mod = Look();
        await Start();
        await ImportSetup();
        await Apply();
        Assert.Empty(Ours());
        Assert.True(W.Row(mod).Applied);
        Assert.Empty(W.Engine.Chosen);
        Assert.Equal((blocked, false), (W.State.ReShade.IsBlocked, W.State.ReShade.IsMissing));
        Assert.Contains(blocked ? "dxgi.dll 是别的工具的" : "按 Home 键", Assert.Single(W.State.Notices));
        // How to choose it is said once, when it is new.
        await Apply();
        Assert.Equal(blocked, W.State.Notices.Count > 0);
    }

    [Fact]
    public async Task A_damaged_copy_one_that_disappeared_and_a_path_too_long_are_explained()
    {
        var mod = Look();
        await Start();
        await ImportSetup();
        await Apply();
        W.Engine.Drift.Add(new DriftedFile(Target(ReShadePaths.Dll), DriftKind.Missing, "ReShade"));
        W.Inspector.ReShadeIsGone = true;
        await M.RefreshAsync(Ct);
        Assert.Contains("dxgi.dll 不见了", Assert.Single(W.State.Notices));
        W.Engine.Drift.Clear();
        W.Inspector.ReShadeIsGone = false;

        W.Engine.TooLong = "dxgi.dll";
        await M.RefreshAsync(Ct);
        Assert.Contains("路径太长", Assert.Single(W.State.Notices));
        Assert.Null(W.Row(mod).Blocked);
        W.Engine.TooLong = null;

        File.WriteAllText(W.Store.GetSourcePath(W.Store.ReShade!, W.Store.ReShade!.Files[0]), new string('x', World.KnownReShade.Length));
        await M.RefreshAsync(Ct);
        Assert.Null(W.State.ReShade.Core);
        Assert.Contains(W.State.Notices, n => n.Contains(ReShadePaths.DownloadName) && n.Contains("也会取出来"));
        await Apply();
        Assert.Empty(Ours());
        Assert.True(W.Row(mod).Applied);
    }

    // ---- which preset ----

    [Fact]
    public async Task The_first_preset_of_the_mod_with_the_highest_priority_is_chosen_after_every_apply()
    {
        var low = Look("Low");
        var high = W.Store.Seed("High", true, ("Presets/b.ini", Preset()), ("Presets/A.ini", Preset()), ("Shaders/a.fx", "a"));
        W.Store.Seed("Top", true, ("Shaders/b.fx", "b"));
        Look("Off", enabled: false);
        await Start();
        await ImportSetup();
        Assert.Equal("A.ini", W.State.ReShade.Preset);
        await Apply();
        await Apply();
        Assert.Equal(1, W.Engine.Applies);
        await M.ApplyAndLaunchAsync(null, Ct);
        Assert.Equal(["A.ini", "A.ini", "A.ini"], W.Engine.Chosen);
        Assert.Empty(W.State.Notices);

        await M.SetOrderAsync([high.Id, low.Id]);
        Assert.Equal("Low.ini", W.State.ReShade.Preset);
        W.Engine.ChooseWarning = "ReShade 的设置没有写进去。";
        await Apply();
        Assert.Equal("A.ini", W.Engine.Chosen[^1]);
        Assert.Contains("ReShade 的设置没有写进去。", W.State.Notices);
    }

    [Fact]
    public async Task Nothing_is_chosen_without_our_ReShade_or_after_a_failed_apply()
    {
        Look();
        await Start();
        await Apply();
        Assert.Empty(W.Engine.Chosen);
        await ImportSetup();
        W.Probe.FailAt = "engine.Apply";
        await Assert.ThrowsAsync<ManagerException>(Apply);
        Assert.Empty(W.Engine.Chosen);
    }

    [Fact]
    public async Task Another_order_of_two_presets_alone_is_something_to_apply()
    {
        var low = Look("Low");
        var high = Look("High");
        await Start();
        Assert.Null(W.State.Preview.NextPreset);
        await ImportSetup();
        // The first time the files say enough.
        Assert.Null(W.State.Preview.NextPreset);
        await Apply();
        Assert.False(W.State.Preview.NeedsApply);

        var before = W.State;
        await M.SetOrderAsync([high.Id, low.Id]);
        Assert.Equal((0, "Low.ini", true), (W.State.PendingChanges, W.State.Preview.NextPreset, W.State.Preview.NeedsApply));
        Assert.Contains("Low.ini", (await M.CheckHealthAsync(Ct)).Items.Single(i => i.Message.Contains("默认的画面预设")).Message);
        // Whoever saw the list of before has not seen this.
        Assert.Contains("Low.ini", (await Assert.ThrowsAsync<PlanChangedException>(() => M.ApplyAsync(before, null, Ct))).Message);
        Assert.Equal("High.ini", W.Engine.Chosen[^1]);
        var applies = W.Engine.Applies;
        await M.ApplyAsync(W.State, null, Ct);
        Assert.Equal((applies, "Low.ini"), (W.Engine.Applies, W.Engine.Chosen[^1]));
        Assert.False(W.State.Preview.NeedsApply);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_launch_cancelled_after_choosing_the_preset_says_whether_that_worked(bool works)
    {
        var low = Look("Low");
        var high = Look("High");
        await Start();
        await ImportSetup();
        await Apply();
        await M.SetOrderAsync([high.Id, low.Id]);
        W.Engine.ChooseWarning = works ? null : "ReShade 的设置没有写进去。";
        using var cancel = new CancellationTokenSource();
        W.Probe.OnHit = call => { if (call == "engine.ChooseReShadePreset") cancel.Cancel(); };
        var stopped = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => M.ApplyAndLaunchAsync(W.State, null, cancel.Token));
        Assert.Equal(works, stopped is LaunchCancelledException);
        Assert.Equal(0, W.Locator.Launched);
    }

    [Fact]
    public async Task When_the_preset_cannot_be_chosen_the_game_starts_and_it_stays_to_be_applied()
    {
        var low = Look("Low");
        var high = Look("High");
        await Start();
        await ImportSetup();
        await Apply();
        await M.SetOrderAsync([high.Id, low.Id]);
        W.Engine.ChooseWarning = "ReShade 的设置没有写进去。";
        // Neither is refused for something the player has seen, however often it is tried.
        for (var launched = 1; launched <= 2; launched++)
        {
            await M.ApplyAsync(W.State, null, Ct);
            Assert.Equal(["ReShade 的设置没有写进去。"], W.State.Notices);
            Assert.Equal(("Low.ini", true), (W.State.Preview.NextPreset, W.State.Preview.NeedsApply));
            await M.ApplyAndLaunchAsync(W.State, null, Ct);
            Assert.Equal(["ReShade 的设置没有写进去。"], W.State.Notices);
            Assert.Equal(("Low.ini", launched), (W.State.Preview.NextPreset, W.Locator.Launched));
        }
        W.Engine.ChooseWarning = null;
        await M.ApplyAsync(W.State, null, Ct);
        Assert.Null(W.State.Preview.NextPreset);
        Assert.Empty(W.State.Notices);
    }

    // ---- presets in an archive ----

    [Fact]
    public async Task Only_the_content_makes_an_ini_a_preset()
    {
        await Start();
        var archive = W.Archive("Look.zip", ("x/look.ini", Preset()), ("ReShade.ini", "[GENERAL]\nPresetPath=x\n"), ("Engine.ini", Preset()), ("Big.ini", new string(' ', (int)ReShadePaths.MaxPresetSize) + Preset()),
            ("Mods/Foo/settings.ini", Preset()), ("Mods/Foo/Scripts/main.lua", "x"));
        await using var session = await M.BeginImportAsync([archive], Ct);
        Assert.Equal(["x/look.ini"], W.Analyzer.PresetHints[^1]);
        // Neither what cannot be one nor what belongs to a script is unpacked.
        Assert.Equal(["ReShade.ini", "x/look.ini"], W.Archives.Extracted.Order(StringComparer.Ordinal));
        NothingLeft();
    }

    [Fact]
    public async Task A_preset_beside_a_script_without_a_folder_is_found()
    {
        await Start();
        W.Analyzer.MadeUpFolder = "Cam";
        await using var session = await M.BeginImportAsync([W.Archive("Cam.zip", ("look.ini", Preset()), ("cam.ini", "[Cam]\nx=1"), ("more/night.ini", Preset()), ("Scripts/main.lua", "x"), ("Scripts/inner.ini", Preset()), ("dlls/inner.ini", Preset()))], Ct);
        Assert.Equal(["look.ini", "more/night.ini"], W.Analyzer.PresetHints[^1].Order(StringComparer.Ordinal));
        Assert.Equal(FileKind.ReShadePreset, session.Analysis.Files.Single(f => f.SourcePath == "look.ini").Kind);
        Assert.Equal(FileKind.Ue4ssMod, session.Analysis.Files.Single(f => f.SourcePath == "cam.ini").Kind);
        Assert.DoesNotContain(W.Archives.Extracted, e => e.EndsWith("inner.ini"));
        var mod = await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), false, null, Ct);
        await Apply();
        Assert.Equal([ReShadePaths.Presets + "/look.ini", ReShadePaths.Presets + "/night.ini"], mod.InstallFiles.Where(f => f.Kind == FileKind.ReShadePreset).Select(f => f.Target!.RelativePath));
    }

    [Fact]
    public async Task Not_being_able_to_look_does_not_stop_the_import()
    {
        await Start();
        W.Probe.FailAt = "archives.Extract";
        await using var session = await M.BeginImportAsync([W.Archive("Look.zip", ("look.ini", Preset()), ("a.pak", "X/a"))], Ct);
        Assert.Empty(W.Analyzer.PresetHints[^1]);
        NothingLeft();
    }

    // ---- the standard shaders ----

    private static readonly string[] Standard = [.. ReShadePaths.StandardFiles.Select(f => ReShadePaths.ShaderRoot + "/" + f.Path)];

    [Fact]
    public async Task The_standard_shaders_come_and_go_with_ReShade_and_make_way_for_those_of_a_mod()
    {
        W.Store.Seed("Pack", true, ("Shaders/ReShade.fxh", "of the mod"), ("Shaders/sub/deband.fx", "of the mod"));
        await Start();
        await M.DownloadReShadeAsync(null, Ct);
        Assert.False(W.State.ReShade.IsMissing || W.State.ReShade.LacksStandard);
        await Apply();
        var ours = Ours();
        Assert.Equal(Standard.Where(t => !t.EndsWith("/ReShade.fxh") && !t.EndsWith("/Deband.fx")).Append(ReShadePaths.Settings).Append(ReShadePaths.Dll).Order(StringComparer.Ordinal), ours.Order(StringComparer.Ordinal));

        // A newer installer brings the dll only.
        var setup = W.Setup("ReShade_Setup_6.9.1.exe", World.KnownReShade);
        await using (var session = await M.BeginImportAsync([setup], Ct))
            await M.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), null, null, Ct);
        Assert.False(W.State.ReShade.LacksStandard);
        Assert.Equal(Standard.Length + 2, W.Store.ReShade!.InstallFiles.Count());
    }

    [Fact]
    public async Task Without_GitHub_ReShade_is_kept_with_the_file_that_nearly_every_effect_needs()
    {
        Look();
        await Start();
        W.StandardFailure = new ManagerException("现在连不上 GitHub，ReShade 的公共着色器 没有下载成功。");
        Assert.Contains("GitHub", (await Assert.ThrowsAsync<ManagerException>(() => M.DownloadReShadeAsync(null, Ct))).Message);
        Assert.True(W.State.ReShade is { IsMissing: true, LacksStandard: true, Core: not null });
        await Apply();
        Assert.Contains(ReShadePaths.Shaders + "/ReShade.fxh", Ours());
        Assert.Contains(ReShadePaths.Dll, Ours());
        var kept = Assert.Single(W.Store.ReShade!.InstallFiles, f => f.Kind == FileKind.ReShadeShader);
        var known = ReShadePaths.StandardFiles.Single(f => f.Path.EndsWith("/ReShade.fxh"));
        var content = File.ReadAllBytes(W.Store.GetSourcePath(W.Store.ReShade, kept));
        Assert.Equal((known.Size, known.Sha256), (content.Length, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content))));

        W.StandardFailure = null;
        await M.DownloadReShadeAsync(null, Ct);
        Assert.False(W.State.ReShade.IsMissing);
    }

    [Fact]
    public async Task A_file_that_an_effect_includes_and_nobody_has_is_listed()
    {
        var look = Look("Look", true, "Tint.fx", "Plain.fx");
        W.Store.Seed("Pack", true, ("Shaders/Tint.fx", "#include \"ReShade.fxh\"\n#include \"sub/Common.fxh\"\n"), ("Shaders/sub/Common.fxh", "  # include \"Deep.fxh\"\n#include \"Common.fxh\""),
            ("Shaders/Plain.fx", "// #include \"no.fxh\"\n/*\n#include \"no.fxh\"\n*/\n#if X\n#include \"maybe.fxh\"\n#endif\n"), ("Shaders/Unused.fx", "#include \"unused.fxh\""));
        await Start();
        Assert.Equal(["Deep.fxh"], W.Row(look).MissingShaders);
        W.Inspector.ForeignShaders.Add("deep.FXH");
        await M.RefreshAsync(Ct);
        Assert.Empty(W.Row(look).MissingShaders);
    }

    // ---- shader packages ----

    private static string[] PlacesOf(string id) => [.. ReShadePackages.ById(id)!.Files.Select(f => $"{ReShadePaths.ShaderRoot}/{f.Path}").Order(StringComparer.Ordinal)];
    private string[] Packaged() => [.. Ours().Where(p => p.StartsWith(ReShadePaths.ShaderRoot + "/", StringComparison.Ordinal) && !Standard.Contains(p))];

    [Fact]
    public async Task One_click_brings_the_packages_a_preset_needs_and_they_are_in_the_game_only_with_it()
    {
        var look = Look("Look", true, "DownsampleSSAA.fx", "advancedAUTOhdr.fx", "Nobody.fx");
        W.Store.Seed("Pack", true, ("Shaders/Tint.fx", "t"));
        await Start();
        Assert.Equal(["advancedautohdr", "ptho-fx"], W.State.ReShade.Fetchable.Select(p => p.Id));
        Assert.Equal(["advancedAUTOhdr.fx", "DownsampleSSAA.fx"], W.Row(look).FetchableShaders);
        // ReShade is missing as well: its button does it all.
        await M.DownloadReShadeAsync(null, Ct);
        Assert.False(Directory.Exists(W.DownloadFolder));
        Assert.Empty(W.State.ReShade.Fetchable);
        Assert.Equal(["Nobody.fx"], W.Row(look).MissingShaders);
        await Apply();
        Assert.Equal([.. PlacesOf("ptho-fx").Concat(PlacesOf("advancedautohdr")).Order(StringComparer.Ordinal)], Packaged());

        await M.SetEnabledAsync([look.Id], false);
        await Apply();
        Assert.Empty(Packaged());
        Assert.Contains(ReShadePaths.Dll, Ours());
        W.FetchedPackages.Clear();
        await M.SetEnabledAsync([look.Id], true);
        await Apply();
        Assert.Equal(4, Packaged().Length);
        await M.DownloadShadersAsync(null, Ct);
        Assert.Empty(W.FetchedPackages);

        // A new dll keeps them.
        await ImportSetup();
        Assert.Equal(["advancedautohdr", "ptho-fx"], ReShadePackages.In(W.Store.ReShade).Order());
        Assert.False(W.State.Preview.NeedsApply);
        NothingLeft();
    }

    [Fact]
    public async Task What_cannot_be_downloaded_does_not_keep_the_others_away()
    {
        var look = Look("Look", true, "DownsampleSSAA.fx", "AdvancedAutoHDR.fx");
        await Start();
        await ImportSetup();
        W.StandardFailure = null;
        await M.DownloadReShadeAsync(null, Ct);
        await M.RemoveReShadeAsync();
        await ImportSetup();
        W.UnreachablePackages.Add("ptho-fx");
        var problem = await Assert.ThrowsAsync<ManagerException>(() => M.DownloadShadersAsync(null, Ct));
        Assert.Contains("有 1 个着色器包没有下载成功：Ptho-FX", problem.Message);
        Assert.Contains("只会下载还缺的", problem.Message);
        Assert.Equal(["DownsampleSSAA.fx"], W.Row(look).MissingShaders);
        W.UnreachablePackages.Clear();
        W.FetchedPackages.Clear();
        await M.DownloadShadersAsync(null, Ct);
        Assert.Equal(["ptho-fx"], W.FetchedPackages);
        Assert.Empty(W.Row(look).MissingShaders);
        Assert.False(W.State.ReShade.LacksStandard);
        NothingLeft();
    }

    [Fact]
    public async Task What_a_mod_brings_stays_and_what_it_lacks_comes_from_the_package()
    {
        // The mod has the effect, but not what the effect includes.
        var look = W.Store.Seed("Look", true, ("Presets/look.ini", Preset("qUINT_mxao.fx")), ("Shaders/own/qUINT_mxao.fx", "#include \"qUINT_common.fxh\""));
        await Start();
        await M.DownloadReShadeAsync(null, Ct);
        Assert.Equal(["quint"], W.FetchedPackages);
        Assert.Empty(W.Row(look).MissingShaders);
        await Apply();
        Assert.Equal(PlacesOf("quint").Where(p => !p.EndsWith("/qUINT_mxao.fx")), Packaged());
        Assert.False(W.State.Preview.NeedsApply);
    }

    [Fact]
    public async Task A_package_brings_the_ones_its_effect_leans_on()
    {
        Look("Look", true, "uniqfx_FakeBumpMap.fx");
        await Start();
        await M.DownloadReShadeAsync(null, Ct);
        Assert.Equal(["uniqfx", "immerse"], W.FetchedPackages);
        await Apply();
        Assert.Equal([.. PlacesOf("uniqfx").Concat(PlacesOf("immerse")).Order(StringComparer.Ordinal)], Packaged());
    }

    [Fact]
    public async Task When_the_other_package_cannot_be_had_it_is_offered_again()
    {
        var look = Look("Look", true, "UniqFX_FakeBumpMap.fx", "UniqFX_Demake.fx");
        await Start();
        await ImportSetup();
        W.UnreachablePackages.Add("immerse");
        await Assert.ThrowsAsync<ManagerException>(() => M.DownloadShadersAsync(null, Ct));
        Assert.Equal(["immerse"], W.State.ReShade.Fetchable.Select(p => p.Id));
        Assert.Equal(["UniqFX_FakeBumpMap.fx"], W.Row(look).FetchableShaders);
        W.UnreachablePackages.Clear();
        await M.DownloadShadersAsync(null, Ct);
        Assert.Empty(W.State.ReShade.Fetchable);
        Assert.Empty(W.Row(look).MissingShaders);
    }

    [Fact]
    public async Task A_damaged_package_does_not_take_ReShade_and_the_others_with_it()
    {
        Look("Look", true, "DownsampleSSAA.fx", "AdvancedAutoHDR.fx");
        await Start();
        await M.DownloadReShadeAsync(null, Ct);
        await Apply();
        var core = W.Store.ReShade!;
        File.Delete(W.Store.GetSourcePath(core, core.Files.First(f => ReShadePackages.IdOf(f) == "ptho-fx")));
        await M.RefreshAsync(Ct);
        Assert.NotNull(W.State.ReShade.Core);
        Assert.False(W.State.ReShade.IsMissing);
        Assert.Equal(["ptho-fx"], W.State.ReShade.Fetchable.Select(p => p.Id));
        await Apply();
        Assert.Equal(PlacesOf("advancedautohdr"), Packaged());
        await M.DownloadShadersAsync(null, Ct);
        await Apply();
        Assert.Equal(4, Packaged().Length);
    }

    [Fact]
    public async Task What_the_player_has_beside_a_ReShade_of_their_own_is_not_covered()
    {
        Look("Look", true, "AdvancedAutoHDR.fx");
        W.Inspector.ReShadeByOthers = ReShadeFound.ByHand;
        InGame(ReShadePaths.Shaders + "/Pumbo/Color.fxh", "mine");
        await Start();
        await M.DownloadShadersAsync(null, Ct);
        await Apply();
        Assert.Equal(PlacesOf("advancedautohdr").Where(p => !p.EndsWith("/Color.fxh")), Ours());
    }

    [Fact]
    public async Task With_a_ReShade_put_in_by_hand_only_the_packages_are_added()
    {
        var look = Look("Look", true, "DownsampleSSAA.fx", "Has.fx");
        W.Inspector.ReShadeByOthers = ReShadeFound.ByHand;
        W.Inspector.ForeignShaders.Add("has.fx");
        await Start();
        Assert.False(W.State.ReShade.IsMissing);
        Assert.Equal(["ptho-fx"], W.State.ReShade.Fetchable.Select(p => p.Id));
        await M.DownloadShadersAsync(null, Ct);
        await Apply();
        Assert.Equal(PlacesOf("ptho-fx"), Ours());
        Assert.Empty(W.Row(look).MissingShaders);
        Assert.Contains(W.State.Notices, n => n.Contains("按 Home 键"));
    }

    [Fact]
    public async Task The_import_says_that_missing_shaders_can_be_fetched()
    {
        await Start();
        await using var session = await M.BeginImportAsync([W.Archive("Look.zip", ("look.ini", Preset("DownsampleSSAA.fx", "Nobody.fx")))], Ct);
        var issues = session.Analysis.Issues.Where(i => i.Code == IssueCode.MissingShaders).ToArray();
        Assert.Equal([IssueSeverity.Info, IssueSeverity.Warning], issues.Select(i => i.Severity));
        Assert.Contains("1 个没有带的着色器", issues[0].Message);
        Assert.Contains("有 1 个找不到", issues[1].Message);
        Assert.Contains("Nobody.fx。", issues[1].Message);
    }

    [Fact]
    public void The_list_of_packages_makes_sense()
    {
        Assert.Equal(45, ReShadePackages.All.Count);
        var files = ReShadePackages.All.SelectMany(p => p.Files).ToArray();
        Assert.Equal(files.Length, files.Select(f => f.Path.ToLowerInvariant()).Concat(ReShadePaths.StandardFiles.Select(f => f.Path.ToLowerInvariant())).Distinct().Count() - ReShadePaths.StandardFiles.Count);
        Assert.All(files, f => Assert.True(ReShadePaths.FitsMod(FileKind.ReShadeShader, InstallTarget.Create(TargetRoot.Game, $"{ReShadePaths.ShaderRoot}/{f.Path}")) && f.Sha256.Length == 64 && f.Size >= 0, f.Path));
        Assert.All(ReShadePackages.All, p => Assert.True(p.Commit.Length == 40 && p.Needs.Values.SelectMany(n => n).All(n => ReShadePackages.ById(n) is not null) && p.Needs.Keys.All(p.Effects.Contains), p.Id));
        var effects = ReShadePackages.All.SelectMany(p => p.Effects).ToArray();
        // Never drawn twice, see AddPackages.
        Assert.InRange(effects.Length - effects.Distinct(StringComparer.OrdinalIgnoreCase).Count(), 0, 1);
        Assert.Equal(["uniqfx", "immerse"], ReShadePackages.For(["uniqfx_fakebumpmap.fx"]).Select(p => p.Id));
        Assert.Null(ReShadePackages.Of("Nobody.fx"));
        Assert.Equal(("cshade", "gshade-shaders"), (ReShadePackages.Of("cEnsor.fx")!.Id, ReShadePackages.Of("Censor.fx")!.Id));
    }

    // ---- missing shaders ----

    [Fact]
    public async Task Effects_without_a_file_are_listed_for_the_mod_that_uses_them()
    {
        var look = Look("Look", true, "SMAA.fx", "Tint.fx", "Gone.fx", "Hand.fx");
        var pack = W.Store.Seed("Pack", true, ("Shaders/sub/smaa.FX", "s"), ("Shaders/Tint.fx", "t"));
        var off = Look("Off", false, "Never.fx");
        W.Inspector.ForeignShaders.Add("hand.fx");
        await Start();
        Assert.Equal(["Gone.fx"], W.Row(look).MissingShaders);
        Assert.Empty(W.Row(pack).MissingShaders);
        Assert.Empty(W.Row(off).MissingShaders);
        await M.SetEnabledAsync([pack.Id], false);
        Assert.Equal(["Gone.fx", "SMAA.fx", "Tint.fx"], W.Row(look).MissingShaders);

        // Not known without a look at the game.
        W.Probe.FailAt = "inspector.Inspect";
        await M.RefreshAsync(Ct);
        Assert.Empty(W.Row(look).MissingShaders);
    }

    [Fact]
    public async Task What_the_player_switched_off_or_another_mod_covers_is_not_missing()
    {
        var one = W.Store.Seed("One", true, ("Presets/look.ini", Preset("Gone.fx")));
        await Start();
        await Apply();
        Assert.Equal(["Gone.fx"], W.Row(one).MissingShaders);
        InGame(ReShadePaths.Presets + "/look.ini", Preset());
        await M.RefreshAsync(Ct);
        Assert.Empty(W.Row(one).MissingShaders);
        InGame(ReShadePaths.Presets + "/look.ini", "cut off");
        await M.RefreshAsync(Ct);
        Assert.Equal(["Gone.fx"], W.Row(one).MissingShaders);

        // About to be replaced: what comes counts, not what is there.
        InGame(ReShadePaths.Presets + "/look.ini", Preset("Tuned.fx"));
        File.WriteAllText(W.Store.GetSourcePath(one, one.Files[0]), Preset("Next.fx", "More.fx"));
        await M.RefreshAsync(Ct);
        Assert.Equal(["More.fx", "Next.fx"], W.Row(one).MissingShaders);

        var two = await Import(W.Archive("Two.zip", ("look.ini", Preset("Other.fx"))));
        Assert.Empty(W.Row(one).MissingShaders);
        Assert.Equal(["Other.fx"], W.Row(two).MissingShaders);
    }

    [Fact]
    public async Task A_preset_is_read_again_only_when_it_changed()
    {
        var look = Look("Look", true, "Old.fx");
        await Start();
        var path = W.Store.GetSourcePath(look, look.Files[0]);
        var time = File.GetLastWriteTimeUtc(path);
        File.WriteAllText(path, Preset("New.fx"));
        File.SetLastWriteTimeUtc(path, time);
        await M.RefreshAsync(Ct);
        Assert.Equal(["Old.fx"], W.Row(look).MissingShaders);
        File.SetLastWriteTimeUtc(path, time.AddSeconds(5));
        await M.RefreshAsync(Ct);
        Assert.Equal(["New.fx"], W.Row(look).MissingShaders);
        File.Delete(path);
        await M.RefreshAsync(Ct);
        Assert.Empty(W.Row(look).MissingShaders);
    }

    [Fact]
    public async Task The_import_says_which_shaders_are_missing_and_which_mod_has_them()
    {
        W.Store.Seed("Pack", true, ("Shaders/On.fx", "s"));
        W.Store.Seed("Spare", false, ("Shaders/E1.fx", "s"), ("Shaders/E2.fx", "s"));
        W.Inspector.ForeignShaders.Add("Hand.fx");
        await Start();
        await using (var session = await M.BeginImportAsync([W.Archive("Look.zip", ("look.ini", Preset("On.fx", "Hand.fx", "Own.fx", "E1.fx", "E2.fx", "E3.fx", "E4.fx", "E5.fx", "E6.fx")), ("Shaders/own.fx", "o"))], Ct))
        {
            var issue = Assert.Single(session.Analysis.Issues, i => i.Code == IssueCode.MissingShaders);
            Assert.Equal((IssueSeverity.Warning, "look.ini"), (issue.Severity, Assert.Single(issue.Paths)));
            Assert.Contains("有 6 个找不到", issue.Message);
            Assert.Contains("E1.fx、E2.fx、E3.fx、E4.fx、E5.fx 等。", issue.Message);
            Assert.Contains("其余效果照常", issue.Message);
            Assert.Contains("“Spare”带有其中 2 个", issue.Message);
        }
        await using var complete = await M.BeginImportAsync([W.Archive("Fine.zip", ("fine.ini", Preset("On.fx")))], Ct);
        Assert.Empty(complete.Analysis.Issues);
    }

    // ---- conflicts and matching ----

    [Fact]
    public async Task The_same_shader_in_two_mods_is_no_conflict_and_different_ones_are_one()
    {
        var a = W.Store.Seed("A", true, ("Shaders/same.fx", "s"), ("Shaders/one.fx", "a1"), ("Shaders/two.fx", "a2"), ("Shaders/three.fx", "a3"));
        var b = W.Store.Seed("B", true, ("Shaders/SAME.fx", "s"), ("Shaders/one.fx", "b1"), ("Shaders/two.fx", "b2"), ("Shaders/three.fx", "b3"));
        var c = W.Store.Seed("C", true, ("Shaders/same.fx", "s"), ("Shaders/three.fx", "a3"));
        await Start();
        Assert.Equal(2, W.State.Conflicts.Conflicts.Count);
        var both = W.State.Conflicts.Conflicts.Single(x => x.Items.Count == 2);
        Assert.Equal([a.Id, b.Id], both.Participants.Select(p => p.ModId));
        // A has what C puts there, so only B is without its own.
        var one = W.State.Conflicts.Conflicts.Single(x => x.Items.Count == 1);
        Assert.Equal((ConflictKind.SameTarget, ReShadePaths.Shaders + "/three.fx"), (one.Kind, one.Items[0]));
        Assert.Equal([b.Id, c.Id], one.Participants.Select(p => p.ModId));
        Assert.Equal(["B"], W.Row(a).OverriddenBy);
        await M.SetEnabledAsync([b.Id], false);
        Assert.Empty(W.State.Conflicts.Conflicts);
    }

    private string[] InGameNow() => W.Engine.Installed.Keys.Select(t => t.RelativePath).Where(p => p.StartsWith(ReShadePaths.Shaders)).Select(p => p[(ReShadePaths.Shaders.Length + 1)..]).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Of_effects_with_one_name_in_several_folders_only_the_first_in_line_is_installed()
    {
        var a = W.Store.Seed("A", true, ("Shaders/A/SMAA.fx", "a"), ("Shaders/A/Help.fxh", "a"), ("Textures/A/x.png", "a"));
        var b = W.Store.Seed("B", true, ("Shaders/B/smaa.fx", "b"), ("Shaders/B/Help.fxh", "b"), ("Textures/B/x.png", "b"));
        var c = W.Store.Seed("C", true, ("Shaders/C/SMAA.FX", "b"), ("Presets/c.ini", Preset("SMAA.fx")));
        await Start();
        void Consistent()
        {
            Assert.Equal(0, W.State.PendingChanges);
            Assert.False(W.State.Preview.NeedsApply);
            Assert.All(W.State.Mods, r => Assert.True(r.Applied && r.Blocked is null));
        }
        Assert.Empty(W.State.Mods.SelectMany(r => r.MissingShaders));
        Assert.DoesNotContain(W.State.Preview.Steps, s => s.Target.RelativePath.EndsWith("/smaa.fx", StringComparison.OrdinalIgnoreCase) && s.ModId != c.Id);
        // B has the same content under another path, so only A is without its own.
        var conflict = Assert.Single(W.State.Conflicts.Conflicts);
        Assert.Equal((ConflictKind.SameTarget, ReShadePaths.Shaders + "/C/SMAA.FX"), (conflict.Kind, Assert.Single(conflict.Items)));
        Assert.Equal([a.Id, c.Id], conflict.Participants.Select(p => p.ModId));
        await M.ApplyAsync(W.State, null, Ct);
        Assert.Equal(["A/Help.fxh", "B/Help.fxh", "C/SMAA.FX"], InGameNow());
        Consistent();

        // The other way round, and with a mod of nothing but such a file.
        await M.SetOrderAsync([c.Id, b.Id, a.Id]);
        Assert.Equal(["A"], W.Row(c).OverriddenBy);
        await Apply();
        Assert.Equal(["A/Help.fxh", "A/SMAA.fx", "B/Help.fxh"], InGameNow());
        Consistent();
        await M.SetEnabledAsync([a.Id], false);
        await Apply();
        Assert.Equal(["B/Help.fxh", "B/smaa.fx"], InGameNow());
        Assert.Empty(W.State.Conflicts.Conflicts);
        Consistent();
    }

    [Fact]
    public async Task A_mod_of_nothing_but_a_covered_effect_counts_as_applied()
    {
        var only = W.Store.Seed("Only", true, ("Shaders/a/X.fx", "1"));
        W.Store.Seed("Top", true, ("Shaders/X.fx", "2"), ("Shaders/deep/X.fx", "3"));
        await Start();
        await Apply();
        // Two in one mod: the one nearest the top.
        Assert.Equal(["X.fx"], InGameNow());
        Assert.True(W.Row(only).Applied);
        Assert.Equal(["Top"], W.Row(only).OverriddenBy);
        Assert.Equal(0, W.State.PendingChanges);
    }

    [Fact]
    public async Task An_effect_that_another_shader_includes_stays()
    {
        W.Store.Seed("A", true, ("Shaders/A/Base.fx", "#include \"Sub.fx\""), ("Shaders/A/Sub.fx", "a"), ("Shaders/A/User.fxh", "  # include <../A/Base.fx>\n"), ("Shaders/A/Alone.fx", "a"));
        W.Store.Seed("B", true, ("Shaders/B/Base.fx", "b"), ("Shaders/B/Sub.fx", "b"), ("Shaders/B/Alone.fx", "#include \"ReShade.fxh\""));
        await Start();
        await Apply();
        // Sub is included by A's Base, which only stays because User needs it.
        Assert.Equal(["A/Base.fx", "A/Sub.fx", "A/User.fxh", "B/Alone.fx", "B/Base.fx", "B/Sub.fx"], InGameNow());
        Assert.Equal(0, W.State.PendingChanges);
    }

    [Theory]
    // Two looks of one page.
    [InlineData("Look1", "look1.ini", "Look2", "look2.ini", false)]
    [InlineData("Look", "look1.ini", "Look", "look2.ini", false)]
    [InlineData("Look v1", "Day.ini", "Look v2", "Night.ini", false)]
    // One line of versions.
    [InlineData("Look v1", "Look v1.ini", "Look v2", "Look v2.ini", true)]
    [InlineData("Look", "Look.ini", "Look 2", "look.ini", true)]
    public async Task Two_presets_of_one_page_are_two_mods_unless_the_names_say_otherwise(string first, string firstPreset, string second, string secondPreset, bool same)
    {
        W.Analyzer.NexusId = 7;
        await Start();
        await Import(W.Archive(first + ".zip", (firstPreset, Preset()), ("Shaders/a.fx", "a")));
        Directory.CreateDirectory(Path.Combine(W.Root, "downloads", "x"));
        await using var session = await M.BeginImportAsync([W.Archive("x/" + second + ".zip", (secondPreset, Preset("a.fx")), ("Shaders/a.fx", "a"))], Ct);
        Assert.Equal(same ? ExistingRelation.SameMod : ExistingRelation.OtherFileOfPage, session.Relation);
    }

    [Fact]
    public async Task Common_shaders_do_not_make_two_mods_the_same_one_or_a_patch()
    {
        (string, string)[] shaders = [.. Enumerable.Range(0, 20).Select(n => ($"Shaders/s{n}.fx", "s"))];
        W.Analyzer.NexusId = 7;
        await Start();
        await Import(W.Archive("Night.zip", [("night.ini", Preset()), .. shaders]));
        await using (var other = await M.BeginImportAsync([W.Archive("Day.zip", [("day.ini", Preset()), .. shaders.Take(5)])], Ct))
        {
            Assert.Equal(ExistingRelation.OtherFileOfPage, other.Relation);
            Assert.Empty(other.PatchFor);
        }
        await using var newer = await M.BeginImportAsync([W.Archive("Night v2.zip", [("night.ini", Preset()), .. shaders])], Ct);
        Assert.Equal(ExistingRelation.SameMod, newer.Relation);
    }

    [Fact]
    public async Task The_export_plan_says_that_ReShade_is_needed()
    {
        var look = Look();
        await Start();
        Assert.True(M.PlanModExport(look.Id).NeedsReShade);
        Assert.False(M.PlanModExport(look.Id).LeftOutOnImport);
    }

    // ---- back to the original game ----

    [Fact]
    public async Task Ours_is_not_foreign_and_one_put_in_by_hand_is_set_aside()
    {
        W.Store.Seed("Pack", true, ("Shaders/a.fx", "a"));
        await Start();
        await ImportSetup();
        await Apply();
        foreach (var path in new[] { ReShadePaths.Settings, ReShadePaths.Log, ReShadePaths.Shaders + "/a.fx" }) InGame(path);
        InGame(ReShadePaths.Dll, World.KnownReShade);
        Assert.Empty((await M.PlanFullResetAsync(Ct)).ForeignFiles);
        // What the player put beside ours.
        InGame(ReShadePaths.Shaders + "/own.fx");
        InGame(ReShadePaths.Presets + "/own.ini");
        Assert.Equal([ReShadePaths.Presets + "/", ReShadePaths.Shaders + "/own.fx"], (await M.PlanFullResetAsync(Ct)).ForeignFiles.Order(StringComparer.Ordinal));

        await M.RestoreAllAsync(null, Ct);
        W.Inspector.ReShadeByOthers = ReShadeFound.ByHand;
        Assert.Equal(new[] { ReShadePaths.Dll, ReShadePaths.Settings, ReShadePaths.Log, ReShadePaths.Presets + "/", ReShadePaths.ShaderRoot + "/" }.Order(StringComparer.Ordinal),
            (await M.PlanFullResetAsync(Ct)).ForeignFiles.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task One_without_records_is_mentioned_after_restoring()
    {
        await Start();
        await ImportSetup();
        InGame(ReShadePaths.Dll, World.KnownReShade);
        W.Inspector.ReShadeByOthers = ReShadeFound.ByHand;
        await M.RestoreAllAsync(null, Ct);
        Assert.Contains(W.State.Notices, n => n.Contains("ReShade 还在游戏里"));
    }
}
