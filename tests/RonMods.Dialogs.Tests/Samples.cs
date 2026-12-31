using RonMods.Contracts;

namespace RonMods.Dialogs.Tests;

/// <summary>Realistic data for tests and for the gallery pictures, modelled on the archives described in docs/调研.md.</summary>
internal static class Samples
{
    private const long Kb = 1024;
    private const long Mb = 1024 * 1024;

    // ---------- files ----------

    public static PlannedFile Pak(string path, double megabytes) =>
        new(path, (long)(megabytes * Mb), FileKind.Pak, InstallTarget.Create(TargetRoot.Game, $"{GameFolders.ManagedPaks}/{FileName(path)}"));

    public static PlannedFile Bank(string path, double megabytes) =>
        new(path, (long)(megabytes * Mb), FileKind.FmodBank, InstallTarget.Create(TargetRoot.Game, $"{GameFolders.Fmod}/{FileName(path)}"));

    public static PlannedFile Movie(string path, double megabytes) =>
        new(path, (long)(megabytes * Mb), FileKind.Movie, InstallTarget.Create(TargetRoot.Game, $"{GameFolders.Movies}/{FileName(path)}"));

    public static PlannedFile Voice(string path, string character, long kilobytes) =>
        new(path, kilobytes * Kb, FileKind.VoiceOver, InstallTarget.Create(TargetRoot.Game, $"{GameFolders.VoiceMod}/{character}/{FileName(path)}"));

    /// <summary>A voice file without a character folder: the target is only known after the question is answered.</summary>
    public static PlannedFile LooseVoice(string path, long kilobytes) => new(path, kilobytes * Kb, FileKind.VoiceOver, null);

    public static PlannedFile WorldGen(string path, double megabytes) =>
        new(path, (long)(megabytes * Mb), FileKind.WorldGenSave, InstallTarget.Create(TargetRoot.LocalAppData, $"{GameFolders.SaveGames}/{FileName(path)}"));

    public static PlannedFile Other(string path, FileKind kind, long kilobytes = 4) => new(path, kilobytes * Kb, kind, null);

    public static PackageAnalysis Analysis(
        string name,
        string? version,
        string? archive,
        IEnumerable<PlannedFile> files,
        IEnumerable<VariantGroup>? variants = null,
        IEnumerable<VoiceFolderQuestion>? voices = null,
        IEnumerable<AnalysisIssue>? issues = null) =>
        new(name, version, new ModSource(archive, null, null, version, null), files.ToList(),
            (variants ?? []).ToList(), (voices ?? []).ToList(), (issues ?? []).ToList());

    public static AnalysisIssue Issue(IssueSeverity severity, IssueCode code, string message, params string[] paths) => new(severity, code, message, paths);

    public static ModPackage Mod(string name, string? version = "1.0") =>
        new(Guid.NewGuid(), name, name.Replace(' ', '-'), version, new ModSource(null, null, null, version, null),
            new DateTimeOffset(2026, 11, 2, 20, 15, 0, TimeSpan.FromHours(8)), [], null);

    // ---------- archives ----------

    /// <summary>A dll beside the game's exe, with its settings and a script.</summary>
    public static PackageAnalysis WithDll(bool optional = false)
    {
        PlannedFile Beside(string name, long kilobytes) => new(GameFolders.Binaries + "/" + name, kilobytes * Kb, FileKind.GameDll, InstallTarget.Create(TargetRoot.Game, GameFolders.Binaries + "/" + name));
        PlannedFile[] dll = [Beside("version.dll", 92), Beside("ImmersiveComms.ini", 7), Beside("ImmersiveComms_beep.wav", 21)];
        var pak = Simple().Files[0];
        return Analysis("Immersive Comms", "0.4", "Immersive Comms (BETA)-9165-0-4-1796505534.zip", optional ? [.. dll, pak] : dll,
            optional ? [new VariantGroup("g1", "选择可选的部分", SelectionMode.AnyNumber, [new VariantOption("g1.o1", "Radio", [.. dll.Select(f => f.SourcePath)], false)])] : null,
            issues: [Issue(IssueSeverity.Warning, IssueCode.ContainsCode, "这个 Mod 会把 version.dll 放在游戏程序旁边，游戏每次启动都会运行里面的代码。请只使用你信任的来源。", dll[0].SourcePath)]);
    }

    /// <summary>Nothing to decide: three paks, one bank and a readme.</summary>
    public static PackageAnalysis Simple() => Analysis("Gunfighter Sounds", "2.1", "Gunfighter Sounds-5076-2-1-1797480690.zip",
    [
        Pak("pakchunk99-Mods_GunfighterSounds_P.pak", 412),
        Pak("pakchunk99-Mods_GunfighterFoley_P.pak", 38.4),
        Pak("pakchunk99-Mods_GunfighterUI_P.pak", 6.2),
        Bank("FMOD/Desktop/Weapons.bank", 912),
        Other("readme.txt", FileKind.Document),
    ]);

    /// <summary>An author's update pack for a character mod: parts of it, and the voices in two languages.</summary>
    public static PackageAnalysis UpdatePack()
    {
        var pack = Analysis("AsteriaRedOne V10.1 Update Pack", "1", "AsteriaRedOne V10.1 Update Pack-9442-1-1797984000.zip",
        [
            Pak("Char/pakchunk99-AsteriaCharRuntime_114_P.pak", 412),
            Pak("Char/pakchunk99-AsteriaGear_150_P.pak", 118),
            Pak("VoiceCN/pakchunk99-AsteriaVoiceCNSupport_126_P.pak", 140),
            Pak("VoiceJP/pakchunk99-AsteriaVoiceJPSupport_121_P.pak", 151),
        ]);
        return pack with
        {
            Variants =
            [
                new VariantGroup("g1", "选择一种语言：Voice", SelectionMode.ExactlyOne,
                [
                    new VariantOption("g1.o1", "中文（VoiceCN）", ["VoiceCN/pakchunk99-AsteriaVoiceCNSupport_126_P.pak"], false) { Language = "zh" },
                    new VariantOption("g1.o2", "日文（VoiceJP）", ["VoiceJP/pakchunk99-AsteriaVoiceJPSupport_121_P.pak"], true) { Language = "ja" },
                    new VariantOption("g1.o3", "都不装", [], false),
                ]),
            ],
        };
    }

    public static Dictionary<string, PatchedMod> UpdatePackIsFor()
    {
        var (looks, chinese, japanese) = (new PatchedMod(Mod("AsteriaRedOne_Char_V10", null), true), new PatchedMod(Mod("AsteriaRedOne_VoiceCN_V10", null), false), new PatchedMod(Mod("AsteriaRedOne_VoiceJP_V10", null), true));
        return UpdatePack().Files.ToDictionary(f => f.SourcePath, f => f.SourcePath.Contains("VoiceCN") ? chinese : f.SourcePath.Contains("VoiceJP") ? japanese : looks);
    }

    /// <summary>Mod 8536: two folders with a pak of the same name, no default.</summary>
    public static PackageAnalysis TwoVersions() => Analysis("Bomb Vest Suspects", "1.2", "Bomb Vest Suspects-8536-1-2-1797480690.zip",
    [
        Pak("With Bomb/pakchunk99-Mods_BombVest_P.pak", 86.3),
        Pak("Without Bomb/pakchunk99-Mods_BombVest_P.pak", 84.1),
        Other("readme.txt", FileKind.Document),
    ],
    variants:
    [
        new VariantGroup("version", "要安装哪个版本", SelectionMode.ExactlyOne,
        [
            new VariantOption("with", "With Bomb", ["With Bomb/pakchunk99-Mods_BombVest_P.pak"], false),
            new VariantOption("without", "Without Bomb", ["Without Bomb/pakchunk99-Mods_BombVest_P.pak"], false),
        ]),
    ]);

    private static readonly string[] Guns =
    [
        "M4A1", "MK18", "HK416", "SCAR-H", "MCX", "MP5A3", "MPX", "UMP-45", "P90", "G36C", "SA-58", "AK-102", "ARWC", "SR-16",
        "MK17", "SLR47", "GA51", "870 CQB", "M1014", "B1301", "Super 90", "R7 Launcher", "TAC700", "M320", "G19", "M45A1",
        "P92X", "USP45", "57 USG", "357 Magnum", "Five-seveN MK3", "MK1 Carbine", "BCM MK1", "LVAR", "ARN-180", "SBR-300",
        "TRPL Brixia", "MK16",
    ];

    /// <summary>Mod 3467: one pak per gun, any number can be installed.</summary>
    /// <summary>The first part of the collection lies beside a dll that cannot be installed.</summary>
    public static PackageAnalysis BesideRefused()
    {
        var analysis = Collection();
        var first = analysis.Variants.First(v => v.Mode == SelectionMode.AnyNumber).Options[0];
        return analysis with { Files = [.. analysis.Files.Select(f => first.SourcePaths.Contains(f.SourcePath) ? f with { BesideRefused = "version.dll" } : f)] };
    }

    public static PackageAnalysis Collection()
    {
        var files = Guns.Select((gun, i) => Pak($"Skins/pakchunk99-Mods_Skin_{gun.Replace(' ', '_')}_P.pak", 9.5 + i % 7 * 3.25)).ToList();
        var options = Guns.Select((gun, i) => new VariantOption($"gun{i}", gun, [files[i].SourcePath], true)).ToList();
        return Analysis("Tactical Weapon Skins", "3.0", "Tactical Weapon Skins-3467-3-0-1797480690.7z",
            files.Append(Other("preview.png", FileKind.Document, 820)),
            variants: [new VariantGroup("skins", Language.IsEnglish ? "Choose the skins to install" : "要安装哪些皮肤", SelectionMode.AnyNumber, options)]);
    }

    /// <summary>Mod 5243: a pile of .ogg files without a character folder.</summary>
    public static PackageAnalysis LooseVoices(int count = 420, bool withSuggestions = true)
    {
        var files = Enumerable.Range(1, count).Select(i => LooseVoice($"Judge JP Voice/Judge_Line_{i:0000}.ogg", 80 + i % 40))
            .Append(LooseVoice("Judge JP Voice/sub_en.csv", 38)).ToList();
        return Analysis("Judge Japanese Voice", "1.0", "Judge Japanese Voice-5243-1-0-1797480690.zip", files,
            voices:
            [
                new VoiceFolderQuestion("voice", "Judge JP Voice", files.Select(f => f.SourcePath).ToList(),
                    withSuggestions ? ["SWATJudge", "SWATElite", "TOC"] : []),
            ]);
    }

    /// <summary>A pak next to things that version 1 leaves alone.</summary>
    public static PackageAnalysis WithIssues() => Analysis("Realistic AI Overhaul", "4.5", "Realistic AI Overhaul-797-4-5-1797480690.zip",
    [
        Pak("pakchunk99-Mods_RealisticAI_P.pak", 2.3),
        Movie("Movies/Intro.mp4", 48),
        SamplesUe4ss.Script("ue4ss/Mods/AITweaks/Scripts/main.lua", 12),
        SamplesUe4ss.Script("ue4ss/Mods/AITweaks/Scripts/config.lua", 2),
        SamplesUe4ss.Script("ue4ss/Mods/AITweaks/enabled.txt", 1),
        Other("Save/MetaGameProfile.sav", FileKind.PlayerSave, 96),
        Other("Config/Engine.ini", FileKind.Config, 3),
        Other("install.bat", FileKind.Executable, 1),
        Other("readme.txt", FileKind.Document),
    ],
    issues:
    [
        Issue(IssueSeverity.Info, IssueCode.ContainsConfig, "Engine.ini 是配置文件，不会自动改动你的游戏设置。需要的话可以按作者的说明手动修改。", "Config/Engine.ini"),
        Issue(IssueSeverity.Warning, IssueCode.MayNeedExactUe4ss, "这个 Mod 有 dll，可能只能配作者指定的 UE4SS 版本，请看 Mod 页面上的说明。", "ue4ss/Mods/AITweaks/Scripts/main.lua"),
        Issue(IssueSeverity.Info, IssueCode.ContainsCode, SamplesUe4ss.CodeSentence),
        Issue(IssueSeverity.Info, IssueCode.ContainsExecutable, "install.bat 不会被运行，也不会被安装。", "install.bat"),
        Issue(IssueSeverity.Warning, IssueCode.ContainsPlayerSave, "压缩包里有游戏存档 MetaGameProfile.sav。为了不覆盖你的进度，它不会被安装。", "Save/MetaGameProfile.sav"),
    ]);

    /// <summary>Something that makes the whole archive unusable.</summary>
    public static PackageAnalysis Blocked() => Analysis("Station Remaster", "0.9", "Station Remaster-9443-0-9-1797480690.zip",
    [
        Pak("pakchunk99-Mods_Station_P.pak", 1.2),
        Other("pakchunk99-Mods_Station_P.ucas", FileKind.Unknown, 2_400_000),
        Other("pakchunk99-Mods_Station_P.utoc", FileKind.Unknown, 3_100),
        Other("readme.txt", FileKind.Document),
    ],
    issues:
    [
        Issue(IssueSeverity.Warning, IssueCode.UnknownFiles, "有 2 个文件无法识别，不会被安装。", "pakchunk99-Mods_Station_P.ucas", "pakchunk99-Mods_Station_P.utoc"),
        Issue(IssueSeverity.Blocking, IssueCode.ContainsIoStore, "这个 Mod 是 IoStore 格式（.ucas / .utoc），本工具还不能安装这种格式，装了也不会生效。没有文件被导入。",
            "pakchunk99-Mods_Station_P.ucas", "pakchunk99-Mods_Station_P.utoc"),
    ]);

    /// <summary>A script without a folder name: nobody can tell where it belongs.</summary>
    public static PackageAnalysis OnlyUe4ss() => Analysis("Kill Feed", "1.4", "Kill Feed-9825-1-4-1797480690.zip",
    [
        Other("main.lua", FileKind.Unknown, 18),
        Other("config.lua", FileKind.Unknown, 2),
        Other("readme.txt", FileKind.Document),
    ],
    issues:
    [
        Issue(IssueSeverity.Warning, IssueCode.NothingInstallable, "这个压缩包里的 UE4SS 脚本没有放在自己的文件夹里，不知道该装到哪里。"),
    ]);

    /// <summary>40 versions, a collection and 3,000 loose voice files at once.</summary>
    public static PackageAnalysis Stress(int variants = 40, int voices = 3000)
    {
        var versionFiles = Enumerable.Range(1, variants).Select(i => Pak($"Versions/Preset {i:00}/pakchunk99-Mods_VoicePreset_P.pak", 20 + i)).ToList();
        var extraFiles = Enumerable.Range(1, 12).Select(i => Pak($"Optional/pakchunk99-Mods_Extra{i:00}_P.pak", 4 + i)).ToList();
        var voiceFiles = Enumerable.Range(1, voices).Select(i => LooseVoice($"Voices/Line_{i:00000}.ogg", 60 + i % 90)).ToList();
        var unknown = Enumerable.Range(1, 180).Select(i => Other($"Source/take_{i:000}.flp", FileKind.Unknown, 300)).ToList();
        return Analysis("Complete Voice Overhaul — Extended Community Edition with Every Optional Preset Included", "12.0.1",
            "Complete Voice Overhaul Extended Community Edition-5418-12-0-1-1797480690.7z",
            [.. versionFiles, .. extraFiles, .. voiceFiles, .. unknown],
            variants:
            [
                new VariantGroup("preset", "要安装哪个预设", SelectionMode.ExactlyOne,
                    versionFiles.Select((f, i) => new VariantOption($"p{i}", $"Preset {i + 1:00}{(i == 6 ? " — Long Name To Show How A Very Long Option Title Is Trimmed In The List" : string.Empty)}", [f.SourcePath], false)).ToList()),
                new VariantGroup("extra", "可选的附加内容", SelectionMode.AnyNumber,
                    extraFiles.Select((f, i) => new VariantOption($"e{i}", $"Extra {i + 1:00}", [f.SourcePath], i < 3)).ToList()),
            ],
            voices: [new VoiceFolderQuestion("voice", "Voices", voiceFiles.Select(f => f.SourcePath).ToList(), ["SWATJudge", "TOC"])],
            issues: [Issue(IssueSeverity.Warning, IssueCode.UnknownFiles, "有 180 个文件无法识别，不会被安装。", unknown.Select(f => f.SourcePath).ToArray())]);
    }

    /// <summary>A map with its cache.</summary>
    public static PackageAnalysis Map() => Analysis("Forest House", "1.0", "Forest House-1235-1-0-1797480690.zip",
    [
        Pak("pakchunk99-Mods_ForestHouse.pak", 1480),
        WorldGen("RoN_ForestHouse_WorldGen_155543.sav", 37),
    ]);

    /// <summary>One pak that belongs to a version and to an optional part at the same time.</summary>
    public static PackageAnalysis SharedFile() => Analysis("Shared", null, null,
        [Pak("A/a_P.pak", 10), Pak("B/b_P.pak", 20), Pak("Shared/s_P.pak", 40), Pak("Extra/e_P.pak", 80)],
        variants:
        [
            new VariantGroup("version", "版本", SelectionMode.ExactlyOne,
            [
                new VariantOption("a", "A", ["A/a_P.pak", "Shared/s_P.pak"], true),
                new VariantOption("b", "B", ["B/b_P.pak"], false),
            ]),
            new VariantGroup("extra", "附加内容", SelectionMode.AnyNumber,
            [
                new VariantOption("shared", "共用", ["Shared/s_P.pak"], true),
                new VariantOption("extra", "附加", ["Extra/e_P.pak"], false),
            ]),
        ]);

    /// <summary>Optional alternatives with "none of these", parts that may exclude each other, and a copy of a game file.</summary>
    public static PackageAnalysis OptionalAlternatives() => Analysis("Gunfighter AI", "7.3", "Gunfighter AI-797-7-3-1797480690.zip",
        [Pak("Main/ai_P.pak", 12), Pak("Hard/hard_P.pak", 3), Pak("Easy/easy_P.pak", 4), Pak("Parts/night_P.pak", 5), Pak("Parts/day_P.pak", 6),
         Other("Original/pakchunk0-WindowsNoEditor.pak", FileKind.Unknown, 5_000_000)],
        variants:
        [
            new VariantGroup("level", "难度调整", SelectionMode.ExactlyOne,
            [
                new VariantOption("none", "都不装", [], false),
                new VariantOption("hard", "Hard", ["Hard/hard_P.pak"], false),
                new VariantOption("easy", "Easy", ["Easy/easy_P.pak"], false),
            ]),
            new VariantGroup("parts", "可选内容", SelectionMode.AnyNumber,
            [
                new VariantOption("night", "Night", ["Parts/night_P.pak"], true),
                new VariantOption("day", "Day", ["Parts/day_P.pak"], false),
            ]),
        ],
        issues:
        [
            Issue(IssueSeverity.Warning, IssueCode.PossiblyExclusive, "这几个 pak 可能不能同时装，全部装上游戏可能会闪退。请先看作者页面上的说明，再决定选哪些。", "Parts/night_P.pak", "Parts/day_P.pak"),
            Issue(IssueSeverity.Info, IssueCode.ContainsGameFiles, "里面有游戏自带文件的副本，不会安装。", "Original/pakchunk0-WindowsNoEditor.pak"),
        ]);

    // ---------- group files ----------

    private static PackModPreview PackMod(string name, string? version, double megabytes, PackModStatus status = PackModStatus.New, string? existing = null)
    {
        var target = InstallTarget.Create(TargetRoot.Game, $"{GameFolders.ManagedPaks}/mod_P.pak");
        return new(new PackMod(name, version, new ModSource(null, null, null, version, null), null, [new ModFile("mod_P.pak", FileKind.Pak, target, (long)(megabytes * Mb), true)]), status, existing);
    }

    private static PackPreview PackOf(string name, params PackModPreview[] mods) => new($@"D:\Downloads\{name}.ronpack",
        new PackContents(name, mods.Select(m => m.Mod).ToList(), "24942528", new DateTimeOffset(2026, 12, 20, 21, 0, 0, TimeSpan.FromHours(8)), mods.Sum(m => m.Mod.Files.Sum(f => f.Size))), mods);

    public static PackPreview Pack() => PackOf("周末联机",
        PackMod("MK18 CQBR 重制", "1.4.2", 412, PackModStatus.AlreadyInLibrary, "MK18 CQBR 重制"),
        PackMod("Forest House", "1.1", 3287, PackModStatus.OtherVersionInLibrary, "Forest House 林间别墅"),
        PackMod("多地形迷彩作战服（MultiCam / MultiCam Black / AOR1 / AOR2）", "4.0.1", 760),
        PackMod("简洁 HUD", null, 9));

    public static PackPreview BigPack() => PackOf("全部武器", Enumerable.Range(1, 200).Select(i => PackMod($"武器涂装 {i:000}", "1.0", 20 + i % 40)).ToArray());

    // ---------- Nexus ----------

    public static NexusLookup Lookup(ModPackage? inLibrary = null, bool available = true, string? summary = null) => new(new NexusLink(8536, null),
        new NexusMod(8536, "Bomb Vest Suspects", "1.2", "Kestrel", summary ?? "Suspects can now wear bomb vests. Comes in two versions: with a working bomb and without. Works with most AI mods.", new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero), available),
        inLibrary, new Uri("https://www.nexusmods.com/readyornot/mods/8536?tab=files"));

    // ---------- apply preview ----------

    private static DeployStep Step(DeployAction action, string path, string? mod, double megabytes, bool backup = false) =>
        new(action, InstallTarget.Create(TargetRoot.Game, path), mod, (long)(megabytes * Mb), backup);

    public static DeploymentPreview Preview() => new(
    [
        Step(DeployAction.Add, $"{GameFolders.ManagedPaks}/0003-gunfighter/pakchunk99-Mods_GunfighterSounds_P.pak", "Gunfighter Sounds", 412),
        Step(DeployAction.Add, $"{GameFolders.ManagedPaks}/0003-gunfighter/pakchunk99-Mods_GunfighterFoley_P.pak", "Gunfighter Sounds", 38),
        Step(DeployAction.Remove, $"{GameFolders.ManagedPaks}/0002-bomb-vest/pakchunk99-Mods_BombVest_P.pak", "Bomb Vest Suspects", 86),
        Step(DeployAction.Replace, $"{GameFolders.Fmod}/Weapons.bank", "Gunfighter Sounds", 912, backup: true),
        Step(DeployAction.Replace, $"{GameFolders.Movies}/ReadyOrNot_StartupMovie.mp4", "Quiet Startup — A Very Long Mod Name That Does Not Fit Into One Line Of The Dialog At All, Extended Edition", 48, backup: true),
        Step(DeployAction.Update, $"{GameFolders.ManagedPaks}/0001-skins/pakchunk99-Mods_Skin_M4A1_P.pak", "Tactical Weapon Skins", 12),
        Step(DeployAction.RestoreOriginal, $"{GameFolders.Fmod}/MainMenu.bank", null, 104),
    ],
    [
        new DriftedFile(InstallTarget.Create(TargetRoot.Game, $"{GameFolders.Fmod}/Weapons.bank"), DriftKind.Changed, "Gunfighter Sounds"),
    ]);

    public static DeploymentPreview Reorder()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        return new(
        [
            Step(DeployAction.Remove, $"{GameFolders.ManagedPaks}/0001-skins/pakchunk99-Mods_Skin_M4A1_P.pak", "Tactical Weapon Skins", 12) with { ModId = a },
            Step(DeployAction.Add, $"{GameFolders.ManagedPaks}/0002-skins/pakchunk99-Mods_Skin_M4A1_P.pak", "Tactical Weapon Skins", 12) with { ModId = a },
            Step(DeployAction.Remove, $"{GameFolders.ManagedPaks}/0002-bomb-vest/pakchunk99-Mods_BombVest_P.pak", "Bomb Vest Suspects", 86) with { ModId = b },
            Step(DeployAction.Add, $"{GameFolders.ManagedPaks}/0001-bomb-vest/pakchunk99-Mods_BombVest_P.pak", "Bomb Vest Suspects", 86) with { ModId = b },
        ], []);
    }

    public static DeploymentPreview BigPreview(int files = 3000) => new(
        Enumerable.Range(1, files).Select(i => Step(DeployAction.Add, $"{GameFolders.VoiceMod}/SWATJudge/Judge_Line_{i:00000}.ogg", "Judge Japanese Voice", 0.1))
            .Prepend(Step(DeployAction.Replace, $"{GameFolders.Fmod}/SWAT.bank", "Judge Japanese Voice", 300, backup: true)).ToList(),
        Enum.GetValues<DriftKind>().SelectMany(kind => Enumerable.Range(1, 20).Select(i =>
            new DriftedFile(InstallTarget.Create(TargetRoot.Game, $"{GameFolders.VoiceMod}/TOC/{kind}_{i:000}.ogg"), kind, "TOC Voice"))).ToList());

    // ---------- back to the original game ----------

    public static IReadOnlyList<SetAsideEntry> SetAside() =>
    [
        new("a", new DateTimeOffset(2026, 12, 2, 20, 15, 0, TimeSpan.FromHours(8)), ["ReadyOrNot/Content/Paks/old_P.pak"], 48 * Mb, @"D:\Mirrorgun\Library\set-aside\a"),
        new("b", new DateTimeOffset(2026, 12, 20, 21, 40, 0, TimeSpan.FromHours(8)),
            ["ReadyOrNot/Content/Paks/pakchunk99-Mods_OldRecoil_P.pak", "ReadyOrNot/Content/Paks/~mods/Pack/a_P.pak", "ReadyOrNot/Content/Paks/~mods/Pack/b_P.pak"], 1310 * Mb, @"D:\Mirrorgun\Library\set-aside\b"),
    ];

    public static IReadOnlyList<SetAsideEntry> Superseded() =>
    [
        new("c", new DateTimeOffset(2026, 12, 21, 19, 5, 0, TimeSpan.FromHours(8)), ["Game/ReadyOrNot/Content/FMOD/Desktop/SFX_Weapons.bank", "LocalAppData/Saved/SaveGames/Map_WorldGen_155543.sav"], 310 * Mb, @"D:\Mirrorgun\Library\originals\x\_superseded\c"),
        new("a", new DateTimeOffset(2026, 12, 2, 20, 15, 0, TimeSpan.FromHours(8)), ["Game/ReadyOrNot/Content/Paks/~mods/0003-Pack/a_P.pak"], 48 * Mb, @"D:\Mirrorgun\Library\originals\x\_superseded\a"),
    ];

    public static FullResetPlan ResetPlan() => new(37,
        ["ReadyOrNot/Content/Paks/pakchunk99-Mods_OldRecoil_P.pak", .. Enumerable.Range(1, 3).Select(n => $"ReadyOrNot/Content/Paks/~mods/some folder with a long name/{n}_P.pak"),
            "ReadyOrNot/Binaries/Win64/dxgi.dll", .. Enumerable.Range(1, 61).Select(n => $"ReadyOrNot/Binaries/Win64/ue4ss/{n}.lua")],
        ["ReadyOrNot/Content/Paks/pakchunk0-WindowsNoEditor.pak", "ReadyOrNot/Content/FMOD/Desktop/SFX_Weapons.bank"],
        ["游戏内置 mod.io 的 Mod 由游戏自己管理，要在游戏里取消订阅。"])
    {
        Entries = [new("ReadyOrNot/Content/Paks/pakchunk99-Mods_OldRecoil_P.pak", 1, 48 << 20), new("ReadyOrNot/Content/Paks/~mods/some folder with a long name/", 3, 310 << 20), new("ReadyOrNot/Binaries/Win64/dxgi.dll", 1, 5 << 20), new("ReadyOrNot/Binaries/Win64/ue4ss/", 61, 24 << 20)],
    };

    // ---------- environment ----------

    public static EnvironmentReport Environment() => new(
    [
        new EnvironmentFinding(EnvironmentFindingKind.LooseVoiceFolder, IssueSeverity.Info, "语音文件夹里有手动放的文件，本工具不会改动它们。", [@"D:\SteamLibrary\steamapps\common\Ready Or Not\ReadyOrNot\Content\VO_MOD\TOC"]),
        new EnvironmentFinding(EnvironmentFindingKind.ForeignPak, IssueSeverity.Warning, "游戏里有 2 个不是由本工具安装的 pak。它们会照常加载，可能和这里的 Mod 冲突。本工具不会改动它们。",
        [
            @"D:\SteamLibrary\steamapps\common\Ready Or Not\ReadyOrNot\Content\Paks\pakchunk99-Mods_OldRecoil_P.pak",
            @"D:\SteamLibrary\steamapps\common\Ready Or Not\ReadyOrNot\Content\Paks\~mods\some folder with a long name\pakchunk99999-Mods_Another_Extremely_Long_File_Name_P.pak",
        ]),
        new EnvironmentFinding(EnvironmentFindingKind.MissingFolder, IssueSeverity.Blocking, "找不到游戏的 Paks 文件夹，现在不能应用 Mod。请在 Steam 里验证游戏文件的完整性。", []),
    ], []);

    // ---------- small pieces ----------

    public static string? ProfileNameRule(string name)
    {
        if (name.Length == 0) return "名称不能为空。";
        if (name == "默认") return "已经有一个叫“默认”的配置方案，换一个名称。";
        return null;
    }

    public const string LongErrorText =
        "应用更改时出错，已经撤销这次改动，游戏文件夹和应用之前一样。\n\n" +
        "原因：无法写入 D:\\SteamLibrary\\steamapps\\common\\Ready Or Not\\ReadyOrNot\\Content\\FMOD\\Desktop\\Weapons.bank，文件正被另一个程序使用。\n\n" +
        "可以这样做：关闭游戏和正在读取这个文件的程序，然后再点一次“应用”。\n\n" +
        "技术信息：System.IO.IOException: The process cannot access the file because it is being used by another process.\n" +
        "   at RonMods.Deployment.DeploymentEngine.ReplaceFile(String source, String target)\n" +
        "   at RonMods.Deployment.DeploymentEngine.ApplyAsync(IReadOnlyList`1 desired, IProgress`1 progress, CancellationToken ct)";

    private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];
}
