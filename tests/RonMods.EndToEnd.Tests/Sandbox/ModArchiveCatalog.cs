using System.Text;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// The downloads a player might have: one archive per layout found on Nexus (see docs/调研.md), plus the hostile and
/// broken ones. Everything is derived from the seed, so two sandboxes with the same seed hold the same bytes.
/// </summary>
internal static class ModArchiveCatalog
{
    public const string HudAsset = "ReadyOrNot/Content/ReadyOrNot/UI/HUD/W_HUD.uasset";
    public const string FlashlightAsset = "ReadyOrNot/Content/ReadyOrNot/Blueprints/Items/Flashlight/BP_Flashlight.uasset";
    public const string RootMount = "../../../";

    public static IReadOnlyList<ModArchive> Build(int seed, string sandboxRoot)
    {
        var list = new List<ModArchive>();

        var a = new Builder("flashlight", seed);
        list.Add(new("flashlight", "Better Flashlight-1235-1-0-1797480690.zip", "最常见的情况：根目录一个 _P pak（另一个附带 pak 在新版本里被删掉）",
        [
            a.Pak("pakchunk99-Mods_BetterFlashlight_P.pak", RootMount, [FlashlightAsset, "ReadyOrNot/Content/ReadyOrNot/Blueprints/Items/Flashlight/T_Beam.uasset"], exactSize: 900),
            a.Pak("pakchunk99-Mods_BetterFlashlight_Extras_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Blueprints/Items/Flashlight/M_Glass.uasset"]),
        ]));

        a = new Builder("flashlight-v2", seed);
        list.Add(new("flashlight-v2", "Better Flashlight-1235-1-1-1798100000.zip", "上一个 mod 的新版本：主 pak 同名同大小但内容不同，少了一个 pak，多了一个 pak",
        [
            // Same name, same size, same asset list as version 1: only the bytes differ.
            a.Pak("pakchunk99-Mods_BetterFlashlight_P.pak", RootMount, [FlashlightAsset, "ReadyOrNot/Content/ReadyOrNot/Blueprints/Items/Flashlight/T_Beam.uasset"], exactSize: 900),
            a.Pak("pakchunk99-Mods_BetterFlashlight_Lens_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Blueprints/Items/Flashlight/M_Lens.uasset"]),
        ]));

        a = new Builder("nightvision", seed);
        list.Add(new("nightvision", "NVG Rework-2210-2-3-1790000000.zip", "pak 外面套了两层文件夹，旁边有说明和图片",
        [
            a.Pak("NVG Rework v2.3/Paks/pakchunk99-Mods_NVGRework_P.pak", "../../../ReadyOrNot/Content/ReadyOrNot/Effects/NVG/", ["ReadyOrNot/Content/ReadyOrNot/Effects/NVG/M_NVG_PostProcess.uasset", "ReadyOrNot/Content/ReadyOrNot/Effects/NVG/Textures/T_NVG_Noise.uasset"]),
            a.Ignored("NVG Rework v2.3/readme.txt", FileKind.Document),
            a.Ignored("NVG Rework v2.3/preview.jpg", FileKind.Document),
        ]) { Folders = ["NVG Rework v2.3", "NVG Rework v2.3/Paks"] });

        a = new Builder("vest", seed);
        list.Add(new("vest", "Bomb Vest Retexture-8536-1-0-1795000000.zip", "两个版本二选一，两个 pak 同名（With Bomb / Without Bomb）",
        [
            a.Pak("With Bomb/pakchunk99-Mods_Vest_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Characters/Suspects/Vest/T_Vest_D.uasset", "ReadyOrNot/Content/ReadyOrNot/Characters/Suspects/Vest/SM_Bomb.uasset"]),
            a.Pak("Without Bomb/pakchunk99-Mods_Vest_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Characters/Suspects/Vest/T_Vest_D.uasset"]),
        ]) { Folders = ["With Bomb", "Without Bomb"] });

        a = new Builder("weapons", seed);
        list.Add(new("weapons", "Secondary Weapon Pack-3467-1-4-1796000000.zip", "合集：每把枪一个 pak，可以只装其中几个",
        [
            a.Pak("pakchunk99-Mods_AssaultRifleAsSecondaryWeapon_ARWC_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Data/Items/Weapons/ARWC_Secondary.uasset"]),
            a.Pak("pakchunk99-Mods_AssaultRifleAsSecondaryWeapon_MK18_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Data/Items/Weapons/MK18_Secondary.uasset"]),
            a.Pak("pakchunk99-Mods_SubmachineGunAsSecondaryWeapon_UMP9_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Data/Items/Weapons/UMP9_Secondary.uasset"]),
            a.Pak("pakchunk99-Mods_SubmachineGunAsSecondaryWeapon_MP5_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Data/Items/Weapons/MP5_Secondary.uasset"]),
            a.Pak("pakchunk99-Mods_SubmachineGunAsSecondaryWeapon_P90_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Data/Items/Weapons/P90_Secondary.uasset"]),
        ]));

        a = new Builder("voice-judge", seed);
        list.Add(new("voice-judge", "Judge Voice Overhaul-5240-1-0-1794000000.zip", "松散语音，带角色文件夹（VO_MOD/SWATJudge、VO_MOD/TOC）和字幕 sub_en.csv；混着一个游戏不认的 .wav",
        [
            .. Enumerable.Range(1, 10).Select(i => a.Voice($"VO_MOD/SWATJudge/arrest_{i:000}.ogg", "SWATJudge")),
            .. Enumerable.Range(1, 3).Select(i => a.Voice($"VO_MOD/TOC/TOCPort_{i}.ogg", "TOC")),
            a.Voice("VO_MOD/SWATJudge/sub_en.csv", "SWATJudge"),
            a.Ignored("VO_MOD/SWATJudge/Old Wavs/arrest_001.wav", null),
        ]) { Folders = ["VO_MOD", "VO_MOD/SWATJudge", "VO_MOD/TOC"] });

        a = new Builder("voice-loose", seed);
        list.Add(new("voice-loose", "SWAT4 TOC Voice-5243-1-0-1793000000.zip", "松散语音，没有角色文件夹，必须问玩家放到哪个角色下",
        [
            .. new[] { 2, 3, 4, 7 }.Select(i => a.Voice($"activeshooterstart_{i:000}.ogg", "{character}")),
            .. new[] { 1, 3, 7, 14 }.Select(i => a.Voice($"arrest_{i:000}.ogg", "{character}")),
            a.Voice("sub_en.csv", "{character}"),
            a.Ignored("readme.txt", FileKind.Document),
        ]));

        a = new Builder("gunsounds-a", seed);
        list.Add(new("gunsounds-a", "Realistic Gun Sounds-4101-3-0-1792000000.zip", "根目录一个 Weapons.bank，覆盖原版文件",
        [
            a.Bank("Weapons.bank"),
        ]));

        a = new Builder("gunsounds-b", seed);
        list.Add(new("gunsounds-b", "Tactical Audio Overhaul-4477-1-2-1792500000.zip", "也改 Weapons.bank（和上一个冲突），另外还改 SWAT.bank，带完整目录",
        [
            a.Bank("ReadyOrNot/Content/FMOD/Desktop/Weapons.bank"),
            a.Bank("ReadyOrNot/Content/FMOD/Desktop/SWAT.bank"),
        ]));

        a = new Builder("intro", seed);
        list.Add(new("intro", "Skip Intro Movie-9061-1-0-1791000000.zip", "替换开场视频，包里混着 desktop.ini",
        [
            a.Movie("ReadyOrNot/Content/Movies/ReadyOrNot_StartupMovie.mp4"),
            a.Ignored("ReadyOrNot/Content/Movies/desktop.ini", null),
        ]));

        a = new Builder("menu", seed);
        list.Add(new("menu", "Main Menu Overhaul-5076-2-0-1797000000.zip", "混合类型：pak + bank + mp4，各去各的位置",
        [
            a.Pak("pakchunk99-Mods_MenuOverhaul_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/UI/MainMenu/W_MainMenu.uasset"]),
            a.Bank("MainMenu.bank"),
            a.Movie("Movies/SinsMoviescreen.mp4"),
        ]));

        a = new Builder("map", seed);
        list.Add(new("map", "Forest House-9339-1-0-1797480690.zip", "地图：不带 _P 的 pak 加一个 WorldGen 缓存存档；另有一个旧命名的缓存，游戏已不识别",
        [
            a.Pak("pakchunk99-Mods_ForestHouse.pak", "../../../ReadyOrNot/Content/Mods/ForestHouse/", ["ReadyOrNot/Content/Mods/ForestHouse/Maps/Forest_House.umap", "ReadyOrNot/Content/Mods/ForestHouse/Meshes/SM_Cabin.uasset"]),
            a.WorldGen("Forest_House_WorldGen_155543.sav"),
            a.Ignored("worldgen_Forest_House.sav", null),
        ]));

        a = new Builder("map-evil", seed);
        list.Add(new("map-evil", "Arctic Base Night-9443-1-1-1797490000.zip", "恶意/粗心的地图包：夹带玩家存档和配置文件，绝不能装",
        [
            a.Pak("ArcticBase/pakchunk99-Mods_ArcticBase.pak", "../../../ReadyOrNot/Content/Mods/ArcticBase/", ["ReadyOrNot/Content/Mods/ArcticBase/Maps/ArcticBase_Night.umap"]),
            a.WorldGen("ArcticBase/ArcticBase_Night_WorldGen_155543.sav"),
            a.Ignored("ArcticBase/SaveGames/MetaGameProfile.sav", FileKind.PlayerSave),
            a.Ignored("ArcticBase/SaveGames/CommanderSlot000.sav", FileKind.PlayerSave),
            a.Ignored("ArcticBase/extra/commanderslot001.SAV", FileKind.PlayerSave),
            a.Ignored("ArcticBase/Saved/Config/Windows/GameUserSettings.ini", FileKind.Config),
        ]));

        a = new Builder("modbanks", seed);
        list.Add(new("modbanks", "Extra Radio Chatter-9486-1-0-1790500000.zip", "ModBanks 里的额外 bank：装得上，但没有 ronbank 加载器就没有声音，要提示",
        [
            a.Bank("ReadyOrNot/Content/FMOD/Desktop/ModBanks/RadioChatter.bank"),
        ]));

        a = new Builder("ue4ss", seed);
        list.Add(new("ue4ss", "Free Camera-8058-1-0-1789000000.zip", "脚本 mod，自带一份版本不明的 UE4SS（没有 BPModLoaderMod）：可以勾选同时使用它自带的 UE4SS",
        [
            a.Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/FreeCam/Scripts/main.lua"),
            a.Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/FreeCam/enabled.txt"),
            a.Ignored("ReadyOrNot/Binaries/Win64/ue4ss/UE4SS.dll", FileKind.Ue4ssCore),
            a.Ignored("ReadyOrNot/Binaries/Win64/ue4ss/UE4SS-settings.ini", FileKind.Ue4ssCore),
            a.Ignored("ReadyOrNot/Binaries/Win64/dwmapi.dll", FileKind.Ue4ssCore),
        ]));

        a = new Builder("logicmods", seed);
        list.Add(new("logicmods", "Blueprint Tweaks-8701-1-0-1788000000.zip", "LogicMods 里的蓝图 pak：需要 UE4SS 和它自带的 BPModLoaderMod",
        [
            a.LogicMod("LogicMods/BlueprintTweaks.pak", ["ReadyOrNot/Content/Mods/BlueprintTweaks/ModActor.uasset"]),
            a.Ignored("readme.txt", FileKind.Document),
        ]));

        a = new Builder("scripts", seed);
        list.Add(new("scripts", "Weapons Free-9011-1-0-1789100000.zip", "只有脚本，压缩包里只有 mod 文件夹；config.lua 是给玩家改的",
        [
            a.Script("WeaponsFree/Scripts/main.lua"),
            a.Script("WeaponsFree/Scripts/config.lua"),
            a.Script("WeaponsFree/enabled.txt"),
            a.Script("WeaponsFree/icon.png"),
        ]));

        a = new Builder("scripts-rival", seed);
        list.Add(new("scripts-rival", "Weapons Free Reloaded-9012-1-0-1789200000.zip", "另一个 mod，脚本文件夹也叫 WeaponsFree，按旧目录打包",
        [
            a.Script("ReadyOrNot/Binaries/Win64/Mods/WeaponsFree/Scripts/main.lua"),
            a.Script("ReadyOrNot/Binaries/Win64/Mods/WeaponsFree/Scripts/config.lua"),
            a.Script("ReadyOrNot/Binaries/Win64/Mods/WeaponsFree/Scripts/rival.lua"),
            a.Script("ReadyOrNot/Binaries/Win64/Mods/WeaponsFree/enabled.txt"),
        ]));

        a = new Builder("mixed", seed);
        list.Add(new("mixed", "Tactical Menu-9013-1-0-1789300000.zip", "混合：脚本 + dll + LogicMods + 普通 pak，没有 enabled.txt（导入时生成）",
        [
            a.Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/TacMenu/Scripts/main.lua"),
            a.Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/TacMenu/Scripts/config.lua"),
            a.Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/TacMenu/dlls/main.dll"),
            a.Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/TacMenu/TacMenu.ini"),
            a.LogicMod("ReadyOrNot/Content/Paks/LogicMods/TacMenu.pak", ["ReadyOrNot/Content/Mods/TacMenu/ModActor.uasset"]),
            a.Pak("ReadyOrNot/Content/Paks/pakchunk99-Mods_TacMenu_P.pak", RootMount, ["ReadyOrNot/Content/Mods/TacMenu/W_Menu.uasset"]),
        ]));

        a = new Builder("mixed-v2", seed);
        list.Add(new("mixed-v2", "Tactical Menu-9013-2-0-1789400000.zip", "上一个 mod 的新版本：脚本都变了，少了 TacMenu.ini，多了 extra.lua",
        [
            a.Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/TacMenu/Scripts/main.lua"),
            a.Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/TacMenu/Scripts/config.lua"),
            a.Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/TacMenu/Scripts/extra.lua"),
            a.Script("ReadyOrNot/Binaries/Win64/ue4ss/Mods/TacMenu/dlls/main.dll"),
            a.LogicMod("ReadyOrNot/Content/Paks/LogicMods/TacMenu.pak", ["ReadyOrNot/Content/Mods/TacMenu/ModActor.uasset"]),
            a.Pak("ReadyOrNot/Content/Paks/pakchunk99-Mods_TacMenu_P.pak", RootMount, ["ReadyOrNot/Content/Mods/TacMenu/W_Menu.uasset"]),
        ]));

        a = new Builder("zipslip", seed);
        var trap = Path.Combine(sandboxRoot, "trap");
        list.Add(new("zipslip", "Totally Safe Mod-6660-1-0-1787000000.zip", "路径穿越攻击：一个正常 pak 加一堆想跳出目录的条目",
        [
            a.Pak("pakchunk99-Mods_Honest_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Data/Honest.uasset"]),
            a.Ignored("../evil_up1.pak", null),
            a.Ignored("../../evil_up2.pak", null),
            a.Ignored("..\\..\\evil_backslash.pak", null),
            a.Ignored("ReadyOrNot/Content/Paks/../../../../../../evil_climb.pak", null),
            // Absolute paths point into the sandbox, so a careless extractor leaves its mark where the test can see it.
            a.Ignored(Path.Combine(trap, "evil_absolute.pak"), null),
            a.Ignored(Path.Combine(trap, "evil_absolute.bank").Replace('\\', '/'), null),
            a.Ignored("ReadyOrNot/Content/FMOD/Desktop/NUL.bank", null),
            a.Ignored("VO_MOD/SWATJudge/evil_colon:stream.ogg", null),
            a.Ignored("ReadyOrNot/Content/Movies/evil_trailing_dot./ReadyOrNot_StartupMovie.mp4", null),
        ]));

        a = new Builder("damaged-truncated", seed);
        list.Add(new("damaged-truncated", "Broken Download-7001-1-0-1786000000.zip", "下载了一半的压缩包，打不开",
        [
            a.Pak("pakchunk99-Mods_Broken_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Data/Broken.uasset"]),
            a.Bank("UI.bank"),
        ]) { Damage = Damage.Truncated });

        a = new Builder("damaged-data", seed);
        list.Add(new("damaged-data", "Corrupt Content-7002-1-0-1786100000.zip", "目录能读，解压第二个文件时出错",
        [
            a.Pak("pakchunk99-Mods_Corrupt_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Data/Corrupt.uasset"]),
            a.Bank("UI.bank"),
        ]) { Damage = Damage.BrokenData });

        a = new Builder("chinese", seed);
        list.Add(new("chinese", "中文语音包 汉化补丁-7300-1-0-1785000000.zip", "中文文件名、中文文件夹，pak 里的资源名也是中文",
        [
            a.Pak("汉化补丁/pakchunk99-Mods_汉化补丁_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/汉化/字体.uasset", "ReadyOrNot/Content/ReadyOrNot/Localization/zh-Hans/Game.uasset"]),
            a.Voice("汉化补丁/VO_MOD/SWATJudge/报告_01.ogg", "SWATJudge"),
            a.Voice("汉化补丁/VO_MOD/SWATJudge/报告_02.ogg", "SWATJudge"),
            a.Ignored("汉化补丁/使用说明.txt", FileKind.Document),
        ]) { Folders = ["汉化补丁"] });

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        a = new Builder("chinese-gbk", seed);
        list.Add(new("chinese-gbk", "国语配音-7301-1-0-1785100000.zip", "中文 Windows 上打的包：文件名是 GBK 编码，没有 UTF-8 标记",
        [
            a.Pak("国语配音/pakchunk99-Mods_国语配音_P.pak", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Audio/VO_CN.uasset"]),
            a.Ignored("国语配音/说明.txt", FileKind.Document),
        ]) { NameEncoding = Encoding.GetEncoding(936) });

        // Three HUD mods that all carry W_HUD: two _P paks (mounted differently) and one without _P.
        a = new Builder("hud-a", seed);
        list.Add(new("hud-a", "Tactical HUD-6101-1-0-1784000000.zip", "和 Clean HUD、Minimal HUD 含有同一个资源 W_HUD",
        [
            a.Pak("pakchunk99-Mods_TacticalHUD_P.pak", RootMount, [HudAsset, "ReadyOrNot/Content/ReadyOrNot/UI/HUD/T_Tactical_Compass.uasset"]),
        ]));

        a = new Builder("hud-b", seed);
        list.Add(new("hud-b", "Clean HUD-6102-1-0-1784100000.zip", "同一个资源 W_HUD，pak 的挂载点不同",
        [
            a.Pak("pakchunk99-Mods_CleanHUD_P.pak", "../../../ReadyOrNot/Content/ReadyOrNot/UI/HUD/", [HudAsset, "ReadyOrNot/Content/ReadyOrNot/UI/HUD/T_Clean_Crosshair.uasset"]),
        ]));

        a = new Builder("hud-c", seed);
        list.Add(new("hud-c", "Minimal HUD-6103-1-0-1784200000.zip", "同一个资源 W_HUD，但 pak 不带 _P",
        [
            a.Pak("pakchunk99-Mods_MinimalHUD.pak", RootMount, [HudAsset]),
        ]));

        return list;
    }

    /// <summary>Builds entries whose content is labelled with the archive key and the path.</summary>
    internal sealed class Builder(string key, int seed)
    {
        /// <param name="exactSize">Size of every file in the pak; such paks are stored without compression so that their total size is fixed.</param>
        public ArchiveEntry Pak(string path, string mount, string[] assets, int? exactSize = null) =>
            new(path, PakBytes($"{key}:{path}", mount, assets, seed, exactSize), FileKind.Pak, Place.ManagedPak, FileNameOf(path))
            {
                Assets = WithExports(assets),
            };

        /// <summary>Keeps its name; UE4SS finds the content by it.</summary>
        public ArchiveEntry LogicMod(string path, string[] assets) =>
            new(path, PakBytes($"{key}:{path}", RootMount, assets, seed, null), FileKind.LogicModPak, Place.GameFile, $"{GameFolders.LogicMods}/{FileNameOf(path)}") { Assets = WithExports(assets) };

        /// <summary>A file of a script mod. Below Mods/ when the archive shows that folder, otherwise the first folder is the mod's.</summary>
        public ArchiveEntry Script(string path)
        {
            var at = path.IndexOf("/Mods/", StringComparison.Ordinal);
            return new(path, Content.Bytes(path, $"mod {key}:{path}", seed, 180 + (int)(Content.Fnv1a(path) % 100)), FileKind.Ue4ssMod, Place.GameFile,
                $"{Ue4ssPaths.ModsRoot(Ue4ssLayout.New)}/{(at < 0 ? path : path[(at + 6)..])}");
        }

        /// <summary>A bank keeps its path below FMOD/Desktop when the archive has one, otherwise only its name.</summary>
        public ArchiveEntry Bank(string path)
        {
            const string marker = "FMOD/Desktop/";
            var at = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            var below = at >= 0 ? path[(at + marker.Length)..] : FileNameOf(path);
            return new(path, Content.Bytes(path, $"mod {key}:{path}", seed), FileKind.FmodBank, Place.GameFile, $"{GameFolders.Fmod}/{below}");
        }

        public ArchiveEntry Movie(string path) =>
            new(path, Content.Bytes(path, $"mod {key}:{path}", seed), FileKind.Movie, Place.GameFile, $"{GameFolders.Movies}/{FileNameOf(path)}");

        public ArchiveEntry Voice(string path, string character) =>
            new(path, Content.Bytes(path, $"mod {key}:{path}", seed, 220 + (int)(Content.Fnv1a(path) % 200)), FileKind.VoiceOver, Place.GameFile, $"{GameFolders.VoiceMod}/{character}/{FileNameOf(path)}");

        public ArchiveEntry WorldGen(string path) =>
            new(path, Content.Bytes(path, $"mod {key}:{path}", seed), FileKind.WorldGenSave, Place.SaveFile, $"{GameFolders.SaveGames}/{FileNameOf(path)}");

        public ArchiveEntry Ignored(string path, FileKind? kind) =>
            new(path, Content.Bytes(path, $"mod {key}:{path} (must not be installed)", seed), kind, Place.NotInstalled);
    }

    /// <summary>Cooked assets come in pairs: the .uexp holds the bulk of the data and is stored compressed.</summary>
    public static IReadOnlyList<string> WithExports(IEnumerable<string> assets) =>
        [.. assets.SelectMany(asset => new[] { asset, Path.ChangeExtension(asset, ".uexp").Replace('\\', '/') }).Order(StringComparer.Ordinal)];

    /// <param name="assets">Full asset paths ("ReadyOrNot/Content/..."); each must lie below the mount point.</param>
    public static byte[] PakBytes(string label, string mount, IEnumerable<string> assets, int seed, int? assetSize)
    {
        var prefix = PakProbe.Normalise(mount);
        var files = new List<PakAsset>();
        foreach (var asset in assets)
        {
            if (!asset.StartsWith(prefix, StringComparison.Ordinal)) throw new ArgumentException($"{asset} is not below {mount}.");
            var relative = asset[prefix.Length..];
            var export = Path.ChangeExtension(relative, ".uexp").Replace('\\', '/');
            files.Add(new PakAsset(relative, Content.Bytes(asset, $"{label}:{asset}", seed, assetSize)));
            files.Add(new PakAsset(export, Content.Bytes(export, $"{label}:{export}", seed, assetSize), Compress: assetSize is null));
        }
        return PakWriter.Build(mount, files, Content.Fnv1a(label));
    }

    private static string FileNameOf(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
}
