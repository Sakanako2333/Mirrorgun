using RonMods.Contracts;

namespace RonMods.App.Demo;

/// <summary>A made-up but typical library: the kinds, sizes and file names follow what players download from Nexus.</summary>
internal static class DemoData
{
    public const string GameRoot = @"C:\Program Files (x86)\Steam\steamapps\common\Ready Or Not";
    public const string ForeignPak = "ReadyOrNot/Content/Paks/pakchunk99-OldLaserSight_P.pak";

    public static readonly string[] ChangedGameFiles =
    [
        "ReadyOrNot/Content/Paks/pakchunk0-WindowsNoEditor.pak",
        "ReadyOrNot/Content/FMOD/Desktop/SFX_Weapons.bank",
    ];

    private const long Mb = 1024 * 1024;
    private static readonly DateTimeOffset Imported = new(2026, 12, 6, 20, 15, 0, TimeSpan.FromHours(8));

    public sealed record Entry(ModPackage Mod, bool Enabled, bool Deployed, IReadOnlyList<string> Assets, int FileNameRank = 0);

    public static IReadOnlyList<Entry> Build()
    {
        var entries = new List<Entry>();
        var day = 0;

        void Add(string name, string folder, string? version, int? nexus, bool enabled, bool deployed, IReadOnlyList<ModFile> files,
            string? notes = null, IReadOnlyList<string>? assets = null, int fileNameRank = 0, string? archive = null)
        {
            var source = new ModSource(archive ?? $"{folder}-{nexus ?? 0}-{(version ?? "1-0").Replace('.', '-')}-1797480690.zip", null, nexus, version, nexus is null ? null : Imported.AddDays(-30 - day));
            var id = new Guid(0x524F4E00 + entries.Count, 0x4D4F, 0x4453, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7);
            entries.Add(new Entry(new ModPackage(id, name, folder, version, source, Imported.AddDays(day++ % 17).AddMinutes(7 * entries.Count), files, notes) { Tags = TagsOf(folder) }, enabled, deployed, assets ?? [], fileNameRank));
        }

        Add(Tr("MK18 CQBR 重制"), "MK18_CQBR", "1.4.2", 3467, true, true, [Pak("pakchunk99-Mods_MK18_CQBR_P.pak", 412)], Tr("替换 MK18，带三种涂装。"));
        Add(Tr("HK416D 高精度模型"), "HK416D", "2.0", 4120, true, true, [Pak("pakchunk99-Mods_HK416D_P.pak", 388)]);
        Add("Glock 19 Gen5 MOS", "Glock19Gen5", "1.1", 2876, true, true, [Pak("pakchunk99-Glock19Gen5_P.pak", 96)]);
        Add(Tr("MP5SD6 替换 MP5A2"), "MP5SD6", "1.0.3", 5312, true, true, [Pak("pakchunk99-Mods_MP5SD6_P.pak", 141)]);
        Add(Tr("Benelli M4 Super 90 纹理包"), "BenelliM4", "1.2", 1904, false, false, [Pak("pakchunk99-Mods_BenelliM4_Textures_P.pak", 203)]);
        Add(Tr("SCAR-H 战术改装"), "SCARH_Tactical", "3.1", 6021, true, true,
            [Pak("pakchunk99-Mods_SCARH_P.pak", 367), Pak("pakchunk99-Mods_SCARH_Attachments_P.pak", 153)]);
        Add(Tr("EOTech EXPS3 清晰镜片"), "EOTech_Clear", "1.0", 2210, true, false, [Pak("pakchunk99-EOTechClearLens_P.pak", 18)]);
        Add(Tr("激光与战术手电增强"), "LaserFlashlight", "2.3", 3098, true, true, [Pak("pakchunk99-Mods_LaserFlashlight_P.pak", 6)],
            assets: LaserAssets);
        Add(Tr("LSPD SWAT 制服包"), "LSPD_SWAT", "1.6", 1477, true, true, [Pak("pakchunk99-Mods_LSPD_SWAT_Uniforms_P.pak", 1147)],
            Tr("没装 mod 的朋友要打开 Join Modded Servers，才能进我的房间。"), VestAssets);
        Add(Tr("多地形迷彩作战服（MultiCam / MultiCam Black / AOR1 / AOR2 / Ranger Green 全套）"), "Camo_Uniforms", "4.0.1", 2650, false, false,
            [Pak("pakchunk99-Mods_CamoUniformsComplete_P.pak", 760)]);
        Add(Tr("FBI HRT 装备包"), "FBI_HRT", "2.2", 3911, true, true, [Pak("pakchunk99-Mods_FBI_HRT_Gear_P.pak", 934)], assets: VestAssets);
        Add(Tr("Ops-Core FAST 头盔合集"), "OpsCore_FAST", "1.3", 4455, true, true,
        [
            Pak("pakchunk99-FAST_Black_P.pak", 64),
            Pak("pakchunk99-FAST_RangerGreen_P.pak", 64),
            Pak("pakchunk99-FAST_Tan_P.pak", 64, selected: false) with { Kept = true },
        ]);
        entries[^1] = entries[^1] with
        {
            Mod = entries[^1].Mod with
            {
                Choices = [new ModChoice("demo.g1", Tr("选择可选的部分"), SelectionMode.AnyNumber,
                [
                    new ModOption("demo.g1.o1", "FAST Black", ["pakchunk99-FAST_Black_P.pak"], true),
                    new ModOption("demo.g1.o2", "FAST Ranger Green", ["pakchunk99-FAST_RangerGreen_P.pak"], true),
                    new ModOption("demo.g1.o3", "FAST Tan", ["pakchunk99-FAST_Tan_P.pak"], false),
                ])],
            },
        };
        Add(Tr("Forest House 林间别墅"), "Forest_House", "1.0.1", 1235, true, true,
        [
            Pak("pakchunk99-Mods_ForestHouse.pak", 3287),
            new ModFile("Forest_House_WorldGen_155543.sav", FileKind.WorldGenSave, Target(TargetRoot.LocalAppData, $"{GameFolders.SaveGames}/Forest_House_WorldGen_155543.sav"), 48 * Mb, true),
            Doc("README_ZH_CN.txt"), Doc("README_EN.txt"), Doc("CHANGELOG.md"),
        ], Tr("第一次进图要等地图缓存生成，已经带了缓存文件。"), archive: "Forest House-1235-1-0-1-1797480690.zip");
        Add(Tr("Hotel Rooftop 酒店天台"), "Hotel_Rooftop", "0.9", 5870, false, false, [Pak("pakchunk99-Mods_HotelRooftop.pak", 1413)]);
        Add(Tr("真实枪声（Weapons.bank）"), "Real_Gunfire", "5.2", 811, true, true, [Bank("Weapons.bank", 912)]);
        Add(Tr("Tactical Gunfire 枪声重制"), "Tactical_Gunfire", "2.4", 2302, true, true, [Bank("Weapons.bank", 644), Pak("pakchunk99-Mods_TacticalGunfire_P.pak", 22)]);
        Add(Tr("主菜单音乐替换"), "MainMenu_Music", "1.0", 3340, false, true, [Bank("Music.bank", 84)]);
        Add(Tr("Judge 中文语音包"), "Judge_CN_Voice", "1.8", 5243, true, true, Voice("SWATJudge", 1204, 310));
        Add(Tr("TOC 无线电女声"), "TOC_Female", "1.1", 4790, true, true, Voice("TOC", 620, 142));
        Add(Tr("跳过开场动画"), "Skip_Intro", "1.0", 1090, true, true, [Movie("VOID_Logo.mp4", 1), Movie("Intro_Sequence.mp4", 1)]);
        Add(Tr("Gunfighter AI 增强"), "Gunfighter_AI", "7.3", 797, true, true, [Pak("pakchunk99-Mods_GunfighterAI_P.pak", 12)],
            Tr("作者要求 Paks 里只放一个 AI mod。"), AiAssets, fileNameRank: 1);
        Add("Everyone Is A Threat AI", "EIAT_AI", "1.5", 3672, true, true, [Pak("pakchunk999-Mods_EIAT_AI_1_P.pak", 3)], assets: AiAssets, fileNameRank: 2);
        Add(Tr("简洁 HUD"), "Minimal_HUD", "2.1", null, true, true, [Pak("pakchunk99-Mods_MinimalHUD_P.pak", 9)], archive: "MinimalHUD.zip");
        Add(Tr("中文字体修正"), "CN_Font_Fix", "1.2", 4301, true, false, [Pak("pakchunk99-Mods_CNFontFix_P.pak", 22)]);
        Add(Tr("血迹与弹孔高清化"), "HD_Blood_Decals", "3.0", 1688, true, true, [Pak("pakchunk99-Mods_HDBloodDecals_P.pak", 340)]);
        Add(Tr("夜视仪白磷效果"), "NVG_WhitePhosphor", "1.0", 3550, false, false, [Pak("pakchunk99-Mods_NVGWhitePhosphor_P.pak", 14)]);
        Add(Tr("警用无线电音效包"), "Police_Radio", "1.4", 5076, true, true,
        [
            Bank("Modding.bank", 58),
            Pak("pakchunk99-Mods_PoliceRadio_P.pak", 31),
            Movie("Loading_Briefing.mp4", 27),
        ]);
        Add(Tr("自由视角相机（含 UE4SS 脚本）"), "FreeCam", "0.8", 6402, false, false,
        [
            Pak("pakchunk99-Mods_FreeCam_P.pak", 4),
            new ModFile("ue4ss/Mods/FreeCam/Scripts/main.lua", FileKind.Ue4ssMod, null, 18 * 1024, true),
            new ModFile("ue4ss/Mods/FreeCam/enabled.txt", FileKind.Ue4ssMod, null, 1, true),
            Doc("README.md"),
        ], Tr("旧版本导入的，脚本要重新导入才能用。"));

        return entries;
    }

    private static IReadOnlyList<string> TagsOf(string folder) => folder switch
    {
        "MK18_CQBR" or "HK416D" or "SCARH_Tactical" => [Tr("枪械"), Tr("常用")],
        "Glock19Gen5" or "MP5SD6" or "BenelliM4" => [Tr("枪械")],
        "LaserFlashlight" or "NVG_WhitePhosphor" => [Tr("夜战")],
        "FBI_HRT" => [Tr("常用"), Tr("夜战"), Tr("开黑时大家都要装的")],
        "Forest_House" or "Hotel_Rooftop" => [Tr("地图")],
        _ => [],
    };

    /// <summary>Script mods of every shape: lua only, with a pak, with a dll, with LogicMods, and one that is switched off.</summary>
    public static IEnumerable<Entry> Scripts()
    {
        var n = 0;
        yield return Mod(Tr("击杀提示 Kill Feed"), "KillFeed", "1.4", 9825, Script("KillFeed", ("Scripts/main.lua", 18), ("Scripts/config.lua", 2), ("enabled.txt", 0)));
        yield return Mod(Tr("弹道与后坐力"), "RealBallistics", "3.2", 9473,
            [Pak("pakchunk99-Mods_RealBallistics_P.pak", 26), .. Script("RealBallistics", ("dlls/main.dll", 940), ("dlls/RealBallistics.ini", 3), ("Scripts/main.lua", 41), ("Scripts/config.lua", 6), ("enabled.txt", 0))]);
        yield return Mod(Tr("RPG-7 火箭筒"), "RPG7", "2.0", 9339,
        [
            Pak("pakchunk99-Mods_RPG7_P.pak", 84),
            new ModFile("LogicMods/RPG7.pak", FileKind.LogicModPak, Target(TargetRoot.Game, $"{GameFolders.LogicMods}/RPG7.pak"), 2 * Mb, true),
            .. Script("RPG7", ("Scripts/main.lua", 32), ("Scripts/rpg7_config.lua", 4), ("enabled.txt", 0)),
        ]);
        yield return Mod(Tr("队友 CQB 站位"), "RonCQB", "1.1", 9698, Script("RonCQB", ("Scripts/main.lua", 55), ("settings.ini", 2), ("enabled.txt", 0)));
        yield return Mod(Tr("安静开门"), "QuietDoors", "1.0", 9528, Script("QuietDoors", ("Scripts/main.lua", 9), ("Scripts/config.lua", 1), ("enabled.txt", 0)), enabled: false);

        Entry Mod(string name, string folder, string version, int nexus, IReadOnlyList<ModFile> files, bool enabled = true)
        {
            var id = new Guid(0x53435200 + n++, 0x4950, 0x5400, 0xD0, 0xD1, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7);
            var source = new ModSource($"{folder}-{nexus}-{version.Replace('.', '-')}-1797480690.zip", null, nexus, version, Imported.AddDays(-9));
            return new Entry(new ModPackage(id, name, folder, version, source, Imported.AddDays(n), files, null), enabled, enabled, []);
        }
    }

    /// <summary>A gun with sounds of its own, a voice pack in two languages, and a patch.</summary>
    /// <param name="deployed">In the game from the start.</param>
    public static IEnumerable<Entry> Sounds(bool deployed)
    {
        var n = 0;
        yield return Mod(Tr("M110 狙击枪（自带枪声）"), "M110", "1.1", 9443,
            [Pak("pakchunk99-Mods_M110_P.pak", 118), Pak("pakchunk99-Mods_M110_Tan_P.pak", 40, selected: false), SoundBank("ModBanks/M110.bank", 12)], Tr("朋友推荐的，配消音器用。"));
        yield return Mod(Tr("队友语音（中文和日文）"), "Teammate_Voices", "2.0", 9512, [VoicePak("CN", "zh", 96), VoicePak("JP", "ja", 104)]);
        yield return Mod(Tr("M110 换色补丁"), "M110_Patch", "1.0", 9443, [Pak("pakchunk99-Mods_M110_Colour_P.pak", 9)], patch: true);

        Entry Mod(string name, string folder, string version, int nexus, IReadOnlyList<ModFile> files, string? notes = null, bool patch = false)
        {
            var id = new Guid(0x534E4400 + n++, 0x4F55, 0x4E44, 0xE0, 0xE1, 0xE2, 0xE3, 0xE4, 0xE5, 0xE6, 0xE7);
            var source = new ModSource($"{folder}-{nexus}-{version.Replace('.', '-')}-1797480690.zip", null, nexus, version, Imported.AddDays(-4)) { IsPatch = patch };
            return new Entry(new ModPackage(id, name, folder, version, source, Imported.AddDays(n), files, notes), true, deployed, []);
        }

        static ModFile SoundBank(string path, long megabytes) => new(path, FileKind.FmodBank, Target(TargetRoot.Game, $"{GameFolders.Fmod}/{path}"), megabytes * Mb, true);
        static ModFile VoicePak(string suffix, string language, long megabytes) => Pak($"pakchunk99-Mods_TeamVoice{suffix}_P.pak", megabytes) with { Language = new FileLanguage("voice", language) };
    }

    /// <summary>Our copy of ronbank.</summary>
    public static ModPackage BankLoader(string? version) => new(IModStore.BankLoaderId, "ronbank", "ronbank", version, new ModSource(RonbankPaths.KnownFileName, null, null, null, null), Imported,
    [
        new ModFile(RonbankPaths.DllName, FileKind.BankLoader, Target(TargetRoot.Game, RonbankPaths.Dll), 313_344, true),
        new ModFile(RonbankPaths.SettingsName, FileKind.BankLoader, Target(TargetRoot.Game, RonbankPaths.Settings), 1_100, true),
    ], null);

    public const string PresetWithGaps = "Night_Raid";

    /// <summary>What the preset of <see cref="PresetWithGaps"/> uses and nobody brings.</summary>
    public static readonly string[] MissingShaders =
        ["AmbientLight.fx", "ChromaticEdge.fx", "Clarity2.fx", "FilmGrainPlus.fx", "LumaSharpen.fx", "NightTint.fx", "SoftBloom.fx", "Vignette_HQ.fx"];

    /// <summary>A preset with its shaders, one of which others are missing, and shaders alone.</summary>
    /// <param name="deployed">In the game from the start.</param>
    public static IEnumerable<Entry> Pictures(bool deployed)
    {
        var n = 0;
        yield return Mod(Tr("夜间突袭画面"), PresetWithGaps, "1.3", 9611, [Preset("Night Raid.ini", 14)]);
        yield return Mod(Tr("电影感画面（带着色器）"), "Cinematic_Look", "2.0", 9655,
        [
            Preset("Cinematic Bright.ini", 11), Preset("Cinematic Dark.ini", 12),
            .. new[] { "Shaders/Cine/Tonemap.fx", "Shaders/Cine/Grain.fx", "Shaders/Cine/Common.fxh", "Shaders/ReShade.fxh", "Shaders/Letterbox.fx", "Textures/Cine/lut.png" }.Select((path, i) => Shader(path, 18 + 40 * i)),
        ]);
        yield return Mod(Tr("常用着色器合集"), "Shader_Collection", "4.1", 9702, [.. Enumerable.Range(1, 260).Select(i => Shader($"Shaders/Pack{i % 7}/Effect{i:000}.fx", 9 + i % 30))]);

        Entry Mod(string name, string folder, string version, int nexus, IReadOnlyList<ModFile> files)
        {
            var id = new Guid(0x50494300 + n++, 0x5455, 0x5245, 0xF0, 0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7);
            var source = new ModSource($"{folder}-{nexus}-{version.Replace('.', '-')}-1797480690.zip", null, nexus, version, Imported.AddDays(-3));
            return new Entry(new ModPackage(id, name, folder, version, source, Imported.AddDays(n), files, null), true, deployed, []);
        }

        static ModFile Preset(string name, long kilobytes) => new(name, FileKind.ReShadePreset, Target(TargetRoot.Game, $"{ReShadePaths.Presets}/{name}"), kilobytes * 1024, true);
        static ModFile Shader(string path, long kilobytes) => new("reshade-shaders/" + path, FileKind.ReShadeShader, Target(TargetRoot.Game, $"{ReShadePaths.ShaderRoot}/{path}"), kilobytes * 1024, true);
    }

    /// <summary>Our copy of ReShade.</summary>
    public static ModPackage ReShade(string? version) => new(IModStore.ReShadeId, "ReShade", "reshade", version, new ModSource(ReShadePaths.DownloadName, null, null, null, null), Imported,
    [
        new ModFile(ReShadePaths.DllName, FileKind.ReShadeCore, Target(TargetRoot.Game, ReShadePaths.Dll), 5_395_736, true),
        new ModFile(ReShadePaths.SettingsName, FileKind.ReShadeCore, Target(TargetRoot.Game, ReShadePaths.Settings), 700, true),
        .. ReShadePaths.StandardFiles.Select(f => new ModFile("reshade-shaders/" + f.Path, FileKind.ReShadeShader, Target(TargetRoot.Game, $"{ReShadePaths.ShaderRoot}/{f.Path}"), f.Size, true)),
    ], null);

    public static ModFile[] Script(string folder, params (string Path, int Kilobytes)[] files) => files.Select(f =>
        new ModFile($"ue4ss/Mods/{folder}/{f.Path}", FileKind.Ue4ssMod, Target(TargetRoot.Game, $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{folder}/{f.Path}"), f.Kilobytes * 1024L, true)).ToArray();

    /// <summary>Our copy of UE4SS.</summary>
    public static ModPackage Loader(string? version)
    {
        (string Path, long Size)[] files = [("dwmapi.dll", 279_552), ("ue4ss/UE4SS.dll", 20_713_984), ("ue4ss/UE4SS-settings.ini", 4_100), ("ue4ss/Mods/mods.txt", 220), ("ue4ss/Mods/BPModLoaderMod/Scripts/main.lua", 12_000)];
        return new ModPackage(IModStore.LoaderId, "UE4SS", "ue4ss", version, new ModSource($"UE4SS_v{version}.zip", null, null, null, null), Imported,
            files.Select(f => new ModFile(f.Path, FileKind.Ue4ssCore, Target(TargetRoot.Game, $"{GameFolders.Binaries}/{f.Path}"), f.Size, true)).ToList(), null);
    }

    /// <summary>One group that is on, one that is partly on, one that is off; more are made up from the rest.</summary>
    public static List<ModGroup> Groups(IReadOnlyList<Entry> entries, int count)
    {
        (string Name, string[] Folders)[] first =
        [
            (Tr("周末联机"), ["LSPD_SWAT", "FBI_HRT", "OpsCore_FAST", "Forest_House"]),
            (Tr("武器重制"), ["MK18_CQBR", "HK416D", "BenelliM4", "SCARH_Tactical"]),
            (Tr("备用外观"), ["Camo_Uniforms", "NVG_WhitePhosphor"]),
        ];
        var groups = new List<ModGroup>();
        for (var i = 0; i < count; i++)
        {
            var id = new Guid(0x47525000 + i, 0x4F55, 0x5000, 0xC0, 0xC1, 0xC2, 0xC3, 0xC4, 0xC5, 0xC6, 0xC7);
            var name = i < first.Length ? first[i].Name : Trf($"分组_{i + 1:00}");
            var folders = i < first.Length ? first[i].Folders : [$"WeaponSkin{i * 2:000}", $"WeaponSkin{i * 2 + 1:000}"];
            groups.Add(new ModGroup(id, name, entries.Where(e => folders.Contains(e.Mod.FolderName)).Select(e => e.Mod.Id).ToList()));
        }
        return groups;
    }

    /// <summary>What a check would find: every kind of answer once, everything else current.</summary>
    public static UpdateInfo Update(ModPackage mod, DateTimeOffset now)
    {
        if (mod.Source.NexusModId is not { } page) return new UpdateInfo(mod.Id, UpdateStatus.NotLinked, null, null, now);
        var current = File(page * 10L, mod.Version, 90, NexusFileCategory.Old, 0);
        return mod.FolderName switch
        {
            "MK18_CQBR" => new UpdateInfo(mod.Id, UpdateStatus.UpdateAvailable, current, File(page * 10L + 1, "1.5.0", 5, NexusFileCategory.Main, 431 * Mb), now),
            "Gunfighter_AI" => new UpdateInfo(mod.Id, UpdateStatus.UpdateAvailable, current, File(page * 10L + 1, null, 3, NexusFileCategory.Main, 0), now),
            "Real_Gunfire" => new UpdateInfo(mod.Id, UpdateStatus.MaybeNewer, current, null, now),
            "Hotel_Rooftop" => new UpdateInfo(mod.Id, UpdateStatus.PageGone, null, null, now),
            "CN_Font_Fix" => new UpdateInfo(mod.Id, UpdateStatus.UpToDate, null, null, now),
            _ => new UpdateInfo(mod.Id, UpdateStatus.UpToDate, current, null, now),
        };

        NexusFile File(long id, string? version, int days, NexusFileCategory category, long size) =>
            new(id, page, mod.FolderName.Replace('_', ' '), version, category, now.AddDays(-days), size, page, null);
    }

    /// <summary>Extra rows for trying the list with hundreds of mods.</summary>
    public static IEnumerable<Entry> Filler(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var id = new Guid(0x46494C00 + i, 0x4C45, 0x5200, 0xB0, 0xB1, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7);
            var name = Trf($"武器涂装 {i + 1:000}");
            var files = new[] { Pak($"pakchunk99-Mods_WeaponSkin{i + 1:000}_P.pak", 20 + i % 90) };
            var mod = new ModPackage(id, name, $"WeaponSkin{i + 1:000}", "1.0", new ModSource($"WeaponSkin{i + 1:000}.zip", null, null, null, null), Imported, files, null);
            yield return new Entry(mod, i % 3 != 0, i % 3 != 0, []);
        }
    }

    private static readonly string[] VestAssets =
    [
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Vests/JPC/SK_JPC_Vest.uasset",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Vests/JPC/SK_JPC_Vest.uexp",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Vests/JPC/T_JPC_BaseColor.uasset",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Vests/JPC/T_JPC_BaseColor.uexp",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Vests/JPC/T_JPC_Normal.uasset",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Vests/JPC/T_JPC_Normal.uexp",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Vests/JPC/MI_JPC_Black.uasset",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Vests/JPC/MI_JPC_Black.uexp",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Patches/T_Patch_Unit_BaseColor.uasset",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Patches/T_Patch_Unit_BaseColor.uexp",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Helmets/FAST/MI_FAST_Cover_Default.uasset",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Characters/SWAT/Helmets/FAST/MI_FAST_Cover_Default.uexp",
    ];

    private static readonly string[] AiAssets =
    [
        "ReadyOrNot/Content/ReadyOrNot/Data/AI/DT_SuspectBehaviour.uasset",
        "ReadyOrNot/Content/ReadyOrNot/Data/AI/DT_SuspectBehaviour.uexp",
        "ReadyOrNot/Content/ReadyOrNot/Data/AI/DT_AIAccuracy.uasset",
        "ReadyOrNot/Content/ReadyOrNot/Data/AI/DT_AIAccuracy.uexp",
        "ReadyOrNot/Content/ReadyOrNot/Data/AI/DT_MoraleSettings.uasset",
        "ReadyOrNot/Content/ReadyOrNot/Data/AI/DT_MoraleSettings.uexp",
    ];

    public static readonly string[] LaserAssets =
    [
        "ReadyOrNot/Content/ReadyOrNot/Assets/Weapons/Attachments/Laser/MI_Laser_Beam.uasset",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Weapons/Attachments/Laser/MI_Laser_Beam.uexp",
        "ReadyOrNot/Content/ReadyOrNot/Assets/Weapons/Attachments/Laser/T_Laser_Dot.uasset",
    ];

    public static InstallTarget Target(TargetRoot root, string path) => InstallTarget.Create(root, path);

    public static ModFile Pak(string name, long megabytes, bool selected = true) =>
        new(name, FileKind.Pak, Target(TargetRoot.Game, $"{GameFolders.ManagedPaks}/{name}"), megabytes * Mb, selected);

    private static ModFile Bank(string name, long megabytes) =>
        new(name, FileKind.FmodBank, Target(TargetRoot.Game, $"{GameFolders.Fmod}/{name}"), megabytes * Mb, true);

    private static ModFile Movie(string name, long megabytes) =>
        new(name, FileKind.Movie, Target(TargetRoot.Game, $"{GameFolders.Movies}/{name}"), megabytes * Mb, true);

    private static ModFile Doc(string name) => new(name, FileKind.Document, null, 2 * 1024, true);

    private static ModFile[] Voice(string character, int count, long megabytes)
    {
        var size = megabytes * Mb / count;
        var files = new ModFile[count + 1];
        for (var i = 0; i < count; i++)
        {
            var name = $"{character}_Line_{i + 1:0000}.ogg";
            files[i] = new ModFile($"VO_MOD/{character}/{name}", FileKind.VoiceOver, Target(TargetRoot.Game, $"{GameFolders.VoiceMod}/{character}/{name}"), size, true);
        }
        files[count] = new ModFile($"VO_MOD/{character}/sub_zh.csv", FileKind.VoiceOver, Target(TargetRoot.Game, $"{GameFolders.VoiceMod}/{character}/sub_zh.csv"), 64 * 1024, true);
        return files;
    }
}
