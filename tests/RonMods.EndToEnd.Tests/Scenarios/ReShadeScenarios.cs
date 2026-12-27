using System.IO.Compression;
using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>ReShade comes and goes with the presets that need it, what the player tuned in the game is kept, and somebody else's dxgi.dll is never touched.</summary>
public sealed class ReShadeScenarios
{
    private const string Win64 = GameFolders.Binaries + "/";
    private const string Shaders = Win64 + "reshade-shaders/Shaders/";
    private const string Textures = Win64 + "reshade-shaders/Textures/";
    private const string Presets = Win64 + "reshade-presets/";

    /// <summary>As far as anybody looks at it: a 64 bit program with ReShade's name in it.</summary>
    private static byte[] Dll(string build)
    {
        var bytes = Encoding.ASCII.GetBytes($"MZ{new string('\0', 58)}@\0\0\0PE\0\0d?{new string('\0', 40)}{Content.Tag}{build}|Initializing crosire's ReShade version '{build}'|{new string('x', 900)}");
        bytes[0x45] = 0x86;
        return bytes;
    }

    private static byte[] Preset(string look, params string[] effects) => Encoding.UTF8.GetBytes(
        $"PreprocessorDefinitions=\r\nTechniques={string.Join(',', effects.Select(e => $"{e}@{e}.fx"))}\r\nTechniqueSorting=\r\n\r\n[{effects[0]}.fx]\r\nLook={look}\r\n");

    private static ArchiveEntry Entry(string path, string text) => Entry(path, Encoding.UTF8.GetBytes(text));
    private static ArchiveEntry Entry(string path, byte[] bytes) => new(path, bytes, null, Place.NotInstalled);
    private static byte[] Shader(string name, string version = "1") => Encoding.UTF8.GetBytes($"// {Content.Tag}{name} {version}\n#include \"ReShade.fxh\"\ntechnique {name} {{ }}\n");

    /// <summary>Built like the pack the player asked about: everything in a folder "Files", the texture in a folder the shader names, and no ReShade.fxh.</summary>
    private static ModArchive Bodycam(string look = "1") => new("bodycam", $"CX BODYCAM-6911-{look}-0-1796000000.zip", "",
    [
        Entry("CX_BODYCAM/02_SETUP.pdf", "%PDF how to"),
        Entry("CX_BODYCAM/Files/CX_BODYCAM.ini", Preset(look, "CX_Lens", "CX_Overlay")),
        Entry("CX_BODYCAM/Files/reshade-shaders/Shaders/CX4/CX_Lens.fx", Shader("CX_Lens")),
        Entry("CX_BODYCAM/Files/reshade-shaders/Shaders/CX4/CX_Overlay.fx", Shader("CX_Overlay")),
        Entry("CX_BODYCAM/Files/reshade-shaders/Textures/CX4/0.png", Content.Bytes("0.png", "digit", 3)),
    ]);

    private static ModArchive Cinema(string helper = "1") => new("cinema", "Dark Cinema-7724-1-0-1796000001.zip", "",
    [
        Entry("ReShadePreset.ini", Preset("dark", "Curves", "MXAO")),
        Entry("ReShade.ini", "[GENERAL]\r\nPresetPath=C:\\Users\\author\\x.ini\r\n"),
        Entry("reshade-shaders/Shaders/Curves.fx", Shader("Curves")),
        Entry("reshade-shaders/Shaders/ReShade.fxh", Shader("ReShade", helper)),
    ]);

    /// <summary>An installer: a program with a zip at its end.</summary>
    private static string Setup(World world, string build)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, bytes) in new[] { ("ReShade32.dll", Content.Bytes("32", "32", 2)), ("ReShade64.dll", Dll(build)) })
            {
                using var stream = archive.CreateEntry(name).Open();
                stream.Write(bytes);
            }
        var path = Path.Combine(world.Sandbox.Root, "MoreDownloads", $"ReShade_Setup_{build}.exe");
        FileTools.Write(path, [.. "MZ this is an installer "u8, .. new byte[5000], .. zip.ToArray()]);
        return path;
    }

    private static async Task<ModPackage> ImportSetup(World world, string build, bool trust = true)
    {
        await using var session = await world.Manager.BeginImportAsync([Setup(world, build)], World.Ct);
        Assert.True(session.Analysis.IsReShadeOnly, string.Join(" | ", session.Analysis.Issues.Select(i => i.Message)));
        Assert.False(session.ReShade!.IsKnown);
        return await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis) with { TrustReShade = trust }, replaceModId: null, null, World.Ct);
    }

    private static string InGame(World world, string path) => world.Sandbox.GameFile(path);
    private static string CurrentPreset(World world) => File.ReadAllLines(InGame(world, ReShadePaths.Settings)).Single(l => l.StartsWith("PresetPath=", StringComparison.Ordinal))["PresetPath=".Length..];

    private static void PickInGame(World world, string preset)
    {
        var path = InGame(world, ReShadePaths.Settings);
        File.WriteAllLines(path, File.ReadAllLines(path).Select(l => l.StartsWith("PresetPath=", StringComparison.Ordinal) ? "PresetPath=.\\reshade-presets\\" + preset : l));
    }

    [Fact(DisplayName = "坏了的话：拖进画面预设和 ReShade 后效果出不来，或停用后留在游戏里，或玩家调过的参数丢了")]
    public async Task It_comes_and_goes_with_the_presets()
    {
        await using var world = await World.CreateAsync();
        var bodycam = await world.ImportAsync(Bodycam());
        var pak = await world.ImportAsync("flashlight");
        await world.EnableAsync(bodycam, pak);
        await world.ApplyAsync();
        Assert.True(world.State.ReShade.IsMissing);
        foreach (var path in new[] { Presets + "CX_BODYCAM.ini", Shaders + "CX4/CX_Lens.fx", Textures + "CX4/0.png" }) Assert.True(File.Exists(InGame(world, path)), path);
        Assert.Empty(world.Row(bodycam).MissingShaders);

        await Assert.ThrowsAsync<ManagerException>(() => ImportSetup(world, "9.1", trust: false));
        Assert.Null(world.State.ReShade.Core);
        await ImportSetup(world, "9.1");
        await world.ApplyAsync();
        Assert.Equal(ReShadeFound.Managed, world.State.ReShade.Game);
        Assert.Equal(Dll("9.1"), File.ReadAllBytes(InGame(world, ReShadePaths.Dll)));
        Assert.Equal(@".\reshade-presets\CX_BODYCAM.ini", CurrentPreset(world));
        // Nearly every effect includes it, and the author did not bring it. The rest of the standard shaders is offered for download.
        Assert.Contains("CC0-1.0", File.ReadAllText(InGame(world, Shaders + "ReShade.fxh")));
        Assert.True(world.State.ReShade.IsMissing && world.State.ReShade.LacksStandard);
        Assert.Empty(world.Row(bodycam).MissingShaders);

        // The game ran: a log, the preset tuned in the overlay, and ReShade wrote its settings anew.
        FileTools.Write(InGame(world, ReShadePaths.Log), "12:00:00 | INFO | Initializing"u8.ToArray());
        var tuned = world.Edits.Presets["CX_BODYCAM.ini"] = Preset("tuned by the player", "CX_Lens");
        FileTools.Write(InGame(world, Presets + "CX_BODYCAM.ini"), tuned);
        var settings = world.Edits.ReShadeSettings = Encoding.UTF8.GetBytes("[GENERAL]\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\nPresetPath=.\\reshade-presets\\CX_BODYCAM.ini\n\n[INPUT]\nKeyOverlay=45,0,0,0\n\n[MIRRORGUN]\nPreset=CX_BODYCAM.ini\n");
        FileTools.Write(InGame(world, ReShadePaths.Settings), settings);
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);
        await world.DisableAsync(bodycam);
        await world.ApplyAsync();
        Assert.False(Directory.Exists(InGame(world, Win64 + "reshade-presets")) || Directory.Exists(InGame(world, Win64 + "reshade-shaders")));
        Assert.False(File.Exists(InGame(world, ReShadePaths.Dll)) || File.Exists(InGame(world, ReShadePaths.Settings)) || File.Exists(InGame(world, ReShadePaths.Log)));
        world.AssertSurvives(tuned, "The tuned preset");
        world.AssertSurvives(settings, "The changed ReShade.ini");

        await world.EnableAsync(bodycam);
        await world.ApplyAsync();
        await ImportSetup(world, "9.2");
        await world.ApplyAsync();
        Assert.Equal(Dll("9.2"), File.ReadAllBytes(InGame(world, ReShadePaths.Dll)));
        Assert.Equal(tuned, File.ReadAllBytes(InGame(world, Presets + "CX_BODYCAM.ini")));
        Assert.Equal(settings, File.ReadAllBytes(InGame(world, ReShadePaths.Settings)));

        await world.Manager.RemoveReShadeAsync();
        await world.ApplyAsync();
        Assert.False(File.Exists(InGame(world, ReShadePaths.Dll)));
        Assert.True(world.Row(bodycam).Applied);
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：作者更新预设后，玩家看到的还是旧画面，或玩家调过的旧版没有留底")]
    public async Task A_new_version_of_a_preset_is_used()
    {
        await using var world = await World.CreateAsync();
        await ImportSetup(world, "9.1");
        var bodycam = await world.ImportAsync(Bodycam());
        await world.EnableAsync(bodycam);
        await world.ApplyAsync();
        var tuned = Preset("tuned by the player", "CX_Lens");
        FileTools.Write(InGame(world, Presets + "CX_BODYCAM.ini"), tuned);
        await world.Manager.RefreshAsync(World.Ct);
        await world.ImportAsync(Bodycam("2"), replaceExisting: true);
        await world.ApplyAsync();
        Assert.Equal(Preset("2", "CX_Lens", "CX_Overlay"), File.ReadAllBytes(InGame(world, Presets + "CX_BODYCAM.ini")));
        world.AssertSurvives(tuned, "The tuned preset of the old version");
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "坏了的话：几个预设一起用时没有选中优先级最高的，或把玩家在游戏里换的预设改了回去")]
    public async Task The_preset_with_the_highest_priority_is_chosen_until_the_player_picks_one()
    {
        await using var world = await World.CreateAsync();
        await ImportSetup(world, "9.1");
        var bodycam = await world.ImportAsync(Bodycam());
        var cinema = await world.ImportAsync(Cinema());
        await world.EnableAsync(bodycam, cinema);
        await world.OrderLastAsync(cinema);
        await world.ApplyAsync();
        var name = Path.GetFileName(cinema.InstallFiles.Single(f => f.Kind == FileKind.ReShadePreset).Target!.RelativePath);
        Assert.DoesNotContain("ReShadePreset", name);
        Assert.Equal(name, world.State.ReShade.Preset);
        Assert.Equal(@".\reshade-presets\" + name, CurrentPreset(world));
        Assert.Equal(["MXAO.fx"], world.Row(cinema).MissingShaders);
        Assert.Empty(world.Row(cinema).OverriddenBy.Concat(world.Row(bodycam).OverriddenBy));

        PickInGame(world, "CX_BODYCAM.ini");
        await world.ApplyAsync();
        Assert.Equal(@".\reshade-presets\CX_BODYCAM.ini", CurrentPreset(world));
        await world.OrderLastAsync(bodycam);
        await world.ApplyAsync();
        await world.OrderLastAsync(cinema);
        await world.ApplyAsync();
        Assert.Equal(@".\reshade-presets\" + name, CurrentPreset(world));
        await world.DisableAsync(cinema);
        await world.ApplyAsync();
        Assert.Equal(@".\reshade-presets\CX_BODYCAM.ini", CurrentPreset(world));
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：只调换两个预设的先后，界面说没有要应用的，默认的预设一直不变")]
    public async Task Another_order_alone_can_be_applied()
    {
        await using var world = await World.CreateAsync();
        await ImportSetup(world, "9.1");
        var bodycam = await world.ImportAsync(Bodycam());
        var cinema = await world.ImportAsync(Cinema());
        await world.EnableAsync(bodycam, cinema);
        await world.OrderLastAsync(cinema);
        await world.ApplyAsync();
        Assert.False(world.State.Preview.NeedsApply);
        // Their helper files differ, so an order that changes those is no order of presets alone.
        var other = await world.ImportAsync(new ModArchive("other", "Other Look-7725-1-0-1796000002.zip", "", [Entry("Other Look.ini", Preset("other", "Curves"))]));
        await world.EnableAsync(other);
        await world.OrderLastAsync(cinema);
        await world.ApplyAsync();
        await world.OrderLastAsync(other);
        Assert.Equal((0, "Other Look.ini", true), (world.State.PendingChanges, world.State.Preview.NextPreset, world.State.Preview.NeedsApply));
        await world.Manager.ApplyAsync(world.State, null, World.Ct);
        Assert.Equal(@".\reshade-presets\Other Look.ini", CurrentPreset(world));
        Assert.False(world.State.Preview.NeedsApply);
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：两个 mod 在不同文件夹里带同名效果，画面效果叠加两次，或停用一个后另一个也没了")]
    public async Task An_effect_is_installed_once()
    {
        await using var world = await World.CreateAsync();
        var bodycam = await world.ImportAsync(Bodycam());
        var twin = await world.ImportAsync(new ModArchive("twin", "Twin Look-7726-1-0-1796000003.zip", "",
        [
            Entry("Twin Look.ini", Preset("twin", "CX_Lens")),
            Entry("reshade-shaders/Shaders/Twin/CX_Lens.fx", Shader("CX_Lens", "2")),
        ]));
        await world.EnableAsync(bodycam, twin);
        await world.OrderLastAsync(twin);
        await world.ApplyAsync();
        string Old = InGame(world, Shaders + "CX4/CX_Lens.fx"), New = InGame(world, Shaders + "Twin/CX_Lens.fx");
        Assert.Equal((false, true), (File.Exists(Old), File.Exists(New)));
        Assert.Equal([twin.Name], world.Row(bodycam).OverriddenBy);
        Assert.True(world.Row(bodycam) is { Applied: true, MissingShaders.Count: 0 });
        Assert.False(world.State.Preview.NeedsApply);
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);
        await world.DisableAsync(twin);
        await world.ApplyAsync();
        Assert.Equal((true, false), (File.Exists(Old), File.Exists(New)));
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：脚本 mod 没有外层文件夹时，旁边的画面预设被装进脚本文件夹，不起作用")]
    public async Task A_preset_beside_a_script_without_a_folder_is_a_preset()
    {
        await using var world = await World.CreateAsync();
        await using var session = await world.Manager.BeginImportAsync([ZipOf(world, "Helmet Cam-7727-1-0-1796000004.zip",
            ("Scripts/main.lua", "print('x')"u8.ToArray()), ("helmet.ini", "[Helmet]\r\nkey=1\r\n"u8.ToArray()), ("Cam Look.ini", Preset("cam", "Cam")), ("presets/Night Cam.ini", Preset("night", "Cam")), ("reshade-shaders/Shaders/Cam.fx", Shader("Cam")))], World.Ct);
        var files = session.Analysis.Files.ToDictionary(f => f.SourcePath);
        Assert.Equal((FileKind.ReShadePreset, Presets + "Cam Look.ini"), (files["Cam Look.ini"].Kind, files["Cam Look.ini"].Target?.RelativePath));
        Assert.Equal(FileKind.ReShadeShader, files["reshade-shaders/Shaders/Cam.fx"].Kind);
        Assert.Equal(FileKind.Ue4ssMod, files["Scripts/main.lua"].Kind);
        Assert.NotEqual(FileKind.ReShadePreset, files["helmet.ini"].Kind);
        var mod = await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replaceModId: null, null, World.Ct);
        Assert.Equal([Presets + "Cam Look.ini", Presets + "Night Cam.ini"], mod.InstallFiles.Where(f => f.Kind == FileKind.ReShadePreset).Select(f => f.Target!.RelativePath).Order(StringComparer.Ordinal));
        Assert.True(mod.NeedsReShade && mod.Ue4ss is not null);
    }

    private static string ZipOf(World world, string name, params (string Path, byte[] Bytes)[] files)
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, bytes) in files)
            {
                using var stream = archive.CreateEntry(path).Open();
                stream.Write(bytes);
            }
        var target = Path.Combine(world.Sandbox.Root, "MoreDownloads", name);
        FileTools.Write(target, zip.ToArray());
        return target;
    }

    [Theory(DisplayName = "坏了的话：玩家自己装的 ReShade，或别的工具的 dxgi.dll，被管理器换掉、改了设置或删掉")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_dll_that_is_not_ours_stays(bool isReShade)
    {
        await using var world = await World.CreateAsync(start: false, scenario: $"dxgi-{isReShade}");
        FileTools.Write(InGame(world, ReShadePaths.Dll), isReShade ? Dll("by hand") : Content.Bytes("dxgi.dll", "frame generation tool", 4));
        FileTools.Write(InGame(world, ReShadePaths.Settings), "[GENERAL]\r\nPresetPath=.\\Mine.ini\r\n"u8.ToArray());
        FileTools.Write(InGame(world, Win64 + "Mine.ini"), Preset("mine", "Tonemap"));
        FileTools.Write(InGame(world, Shaders + "Tonemap.fx"), Shader("Tonemap"));
        FileTools.Write(InGame(world, Shaders + "ReShade.fxh"), Shader("ReShade", "theirs"));
        world.Rebaseline();
        await world.StartAppAsync();
        await ImportSetup(world, "9.1");
        var bodycam = await world.ImportAsync(Bodycam());
        await world.EnableAsync(bodycam);
        await world.ApplyAsync();
        Assert.Equal(isReShade ? ReShadeFound.ByHand : ReShadeFound.OtherTool, world.State.ReShade.Game);
        Assert.Equal(!isReShade, world.State.ReShade.IsBlocked);
        Assert.Equal(@".\Mine.ini", CurrentPreset(world));
        await world.RestartAppAsync();
        await world.DisableAsync(bodycam);
        await world.ApplyAsync();
        world.AssertPristine("the preset was switched off");
        await world.EnableAsync(bodycam);
        await world.ApplyAsync();
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Theory(DisplayName = "坏了的话：玩家用官方安装程序升级 ReShade，或别的工具盖掉 dxgi.dll 之后，它或它的设置被管理器删掉，或一直提示")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_dll_put_over_ours_stays_with_its_settings(bool isReShade)
    {
        await using var world = await World.CreateAsync(scenario: $"dxgi-over-{isReShade}");
        await ImportSetup(world, "9.1");
        var bodycam = await world.ImportAsync(Bodycam());
        await world.EnableAsync(bodycam);
        await world.ApplyAsync();
        string dll = InGame(world, ReShadePaths.Dll), ini = InGame(world, ReShadePaths.Settings);
        var theirs = isReShade ? Dll("9.9 by hand") : Content.Bytes("dxgi.dll", "frame generation tool", 4);
        var settings = Encoding.UTF8.GetBytes("[GENERAL]\r\nPresetPath=.\\reshade-presets\\CX_BODYCAM.ini\r\n\r\n[INPUT]\r\nKeyOverlay=45,0,0,0\r\n");
        FileTools.Write(dll, theirs);
        FileTools.Write(ini, settings);
        void AssertTheirs() => Assert.Equal((Convert.ToHexString(theirs), Convert.ToHexString(settings)), (Convert.ToHexString(File.ReadAllBytes(dll)), Convert.ToHexString(File.ReadAllBytes(ini))));

        await world.Manager.RefreshAsync(World.Ct);
        Assert.Equal(isReShade ? ReShadeFound.ByHand : ReShadeFound.OtherTool, world.State.ReShade.Game);
        Assert.True(world.State.Preview.NeedsApply);
        await world.Manager.ApplyAsync(world.State, null, World.Ct);
        Assert.Contains(world.State.Notices, n => n.Contains("别的程序换掉了"));
        Assert.False(world.State.Preview.NeedsApply);
        Assert.True(world.Row(bodycam).Applied);
        AssertTheirs();
        await world.Manager.RefreshAsync(World.Ct);
        Assert.DoesNotContain(world.State.Notices, n => n.Contains("别的程序换掉了"));
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);

        await world.Manager.RestoreAllAsync(null, World.Ct);
        AssertTheirs();
        File.Delete(dll);
        File.Delete(ini);
        // Theirs needs it as well.
        Assert.Equal(isReShade, File.Exists(InGame(world, Shaders + "ReShade.fxh")));
        if (isReShade) Directory.Delete(InGame(world, Win64 + "reshade-shaders"), recursive: true);
        world.AssertPristine("restoring, and taking the other ReShade away");
    }

    [Theory(DisplayName = "坏了的话：别的程序盖掉 dxgi.dll 后直接还原成原版，中途出错或残留文件")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_full_reset_right_after_it_was_replaced_works(bool isReShade)
    {
        await using var world = await World.CreateAsync(scenario: $"dxgi-reset-{isReShade}");
        await ImportSetup(world, "9.1");
        await world.EnableAsync(await world.ImportAsync(Bodycam()));
        await world.ApplyAsync();
        FileTools.Write(InGame(world, ReShadePaths.Dll), isReShade ? Dll("9.9 by hand") : Content.Bytes("dxgi.dll", "frame generation tool", 4));
        FileTools.Write(InGame(world, ReShadePaths.Log), "log"u8.ToArray());
        var plan = await world.Manager.PlanFullResetAsync(World.Ct);
        await world.Manager.FullResetAsync(plan.ForeignFiles, null, World.Ct);
        // A ReShade put in by hand is moved out as a whole, another tool and what lies beside it stay.
        foreach (var path in new[] { ReShadePaths.Dll, ReShadePaths.Settings, ReShadePaths.Log }) Assert.Equal(!isReShade, File.Exists(InGame(world, path)));
        Assert.False(Directory.Exists(InGame(world, Win64 + "reshade-presets")) || Directory.Exists(InGame(world, Win64 + "reshade-shaders")));
    }

    [Theory(DisplayName = "坏了的话：补齐的着色器没有跟着预设装进游戏，停用后留在游戏里，重启后又说缺，或随 mod 传给了别人")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_shaders_are_fetched_and_come_and_go_with_the_preset(bool byHand)
    {
        await using var world = await World.CreateAsync(start: false, scenario: $"shader-packages-{byHand}");
        if (byHand) FileTools.Write(InGame(world, ReShadePaths.Dll), Dll("by hand"));
        world.Rebaseline();
        await world.StartAppAsync();
        await ImportSetup(world, "9.1");
        var look = await world.ImportAsync(new ModArchive("plain", "Plain Look-7797-1-0-1796000002.zip", "", [Entry("Plain.ini", Preset("plain", "DownsampleSSAA", "AdvancedAutoHDR", "Nobody"))]));
        var bodycam = await world.ImportAsync(Bodycam());
        await world.EnableAsync(look, bodycam);
        await world.ApplyAsync();
        Assert.Equal(3, world.Row(look).MissingShaders.Count);
        Assert.Equal(["advancedautohdr", "ptho-fx"], world.State.ReShade.Fetchable.Select(p => p.Id));

        await world.Manager.DownloadShadersAsync(null, World.Ct);
        Assert.True(world.State.Preview.NeedsApply);
        await world.ApplyAsync();
        var effect = InGame(world, Shaders + "Ptho-FX/DownsampleSSAA.fx");
        Assert.True(File.Exists(effect) && File.Exists(InGame(world, Shaders + "Pumbo/Color.fxh")));
        await world.RestartAppAsync();
        Assert.False(world.State.Preview.NeedsApply);
        Assert.Equal(["Nobody.fx"], world.Row(look).MissingShaders);
        Assert.Empty(world.State.ReShade.Fetchable);

        var zip = Path.Combine(world.Sandbox.Root, "look.zip");
        await world.Manager.ExportModAsync(look.Id, null, zip, null, World.Ct);
        using (var archive = ZipFile.OpenRead(zip)) Assert.DoesNotContain(archive.Entries, e => e.FullName.EndsWith(".fx", StringComparison.OrdinalIgnoreCase));

        await world.DisableAsync(look);
        await world.ApplyAsync();
        Assert.False(Directory.Exists(Path.GetDirectoryName(effect)));
        await ImportSetup(world, "9.2");
        await world.EnableAsync(look);
        await world.ApplyAsync();
        Assert.True(File.Exists(effect));
        await world.RestoreAsync();
        world.AssertNothingElseWasTouched();
    }

    [Fact(DisplayName = "坏了的话：朋友收到导出的画面预设后，装出来和我的不一样")]
    public async Task Exported_it_installs_the_same_files()
    {
        await using var mine = await World.CreateAsync(scenario: "reshade-mine");
        await using var friends = await World.CreateAsync(scenario: "reshade-friend");
        var mod = await mine.ImportAsync(Bodycam());
        await mine.EnableAsync(mod);
        await mine.ApplyAsync();
        var plan = mine.Manager.PlanModExport(mod.Id);
        Assert.True(plan.NeedsReShade);
        var zip = Path.Combine(friends.Sandbox.Root, plan.FileName);
        await mine.Manager.ExportModAsync(mod.Id, null, zip, null, World.Ct);
        await using (var session = await friends.Manager.BeginImportAsync([zip], World.Ct))
            await friends.EnableAsync(await friends.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replaceModId: null, null, World.Ct));
        await friends.ApplyAsync();
        Assert.Empty(friends.Snapshot().DifferencesFrom(mine.Snapshot()));

        var pack = Path.Combine(friends.Sandbox.Root, "look.ronpack");
        await mine.Manager.ExportProfileAsync(mine.State.ActiveProfile.Id, pack, null, World.Ct);
        await friends.RestoreAsync();
        await friends.BackToModsAsync();
        await friends.RemoveAsync(friends.State.Mods.Single().Mod);
        await friends.Manager.ImportPackAsync(await friends.Manager.ReadPackAsync(pack, World.Ct), "look", true, true, null, World.Ct);
        await friends.ApplyAsync();
        Assert.Empty(friends.Snapshot().DifferencesFrom(mine.Snapshot()));
        await friends.RestoreAsync();
    }

    /// <summary>Goes online, only when a folder for the result is given: the game's Win64 as it would be, for trying it with the real ReShade.</summary>
    [Theory(DisplayName = "真实的着色器包能下载和安装（没有指定输出文件夹时跳过）")]
    [InlineData("usual", "LumaSharpen", "PD80_04_Contrast_Brightness_Saturation", "FilmicAnamorphSharpen", "qUINT_mxao", "Clarity2")]
    [InlineData("astray", "RadiantGI", "Temporal_AA")]
    [InlineData("uniq", "UniqFX_FakeBumpMap")]
    public async Task The_real_packages_are_fetched(string name, params string[] effects)
    {
        var output = Environment.GetEnvironmentVariable("RONMODS_SHADERS");
        Assert.SkipWhen(output is null, "RONMODS_SHADERS is not set");
        await using var world = await World.CreateAsync(scenario: "real-shaders-" + name);
        var look = await world.ImportAsync(new ModArchive(name, "Real Look-1-1-0-1796000003.zip", "", [Entry(name + ".ini", Preset(name, effects))]));
        await world.EnableAsync(look);
        await world.Manager.DownloadReShadeAsync(null, World.Ct);
        await world.ApplyAsync();
        Assert.Empty(world.Row(look).MissingShaders);
        foreach (var file in Directory.GetFiles(InGame(world, GameFolders.Binaries), "*", SearchOption.AllDirectories).Where(f => f.Contains("reshade", StringComparison.OrdinalIgnoreCase) || f.EndsWith("dxgi.dll")))
            FileTools.Write(Path.Combine(output!, name, Path.GetRelativePath(InGame(world, GameFolders.Binaries), file)), File.ReadAllBytes(file));
        await world.RestoreAsync();
    }

    [Fact(DisplayName = "真实的 ReShade 安装包和预设包能导入和安装（没有提供文件时跳过）")]
    public async Task The_real_installer_is_known()
    {
        var setup = Environment.GetEnvironmentVariable("RONMODS_RESHADE");
        Assert.SkipWhen(setup is null, "RONMODS_RESHADE is not set");
        await using var world = await World.CreateAsync();
        await world.EnableAsync(await world.ImportAsync(Bodycam()));
        await using var session = await world.Manager.BeginImportAsync([setup!], World.Ct);
        Assert.True(session.Analysis.IsReShadeOnly && session.ReShade!.IsKnown);
        await world.Manager.CommitImportAsync(session, ImportChoices.Defaults(session.Analysis), replaceModId: null, null, World.Ct);
        await world.ApplyAsync();
        Assert.Equal(ReShadePaths.KnownReleases[0].DllSha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(InGame(world, ReShadePaths.Dll)))));
        await world.RestoreAsync();
    }
}
