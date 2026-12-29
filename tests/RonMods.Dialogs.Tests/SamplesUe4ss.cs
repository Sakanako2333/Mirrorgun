using RonMods.Contracts;

namespace RonMods.Dialogs.Tests;

/// <summary>Script mods and UE4SS itself.</summary>
internal static class SamplesUe4ss
{
    private const string NewRoot = GameFolders.Binaries + "/ue4ss";
    public const string CodeSentence = "这个 Mod 含有会在你电脑上运行的代码，请只使用你信任的来源。";

    private static InstallTarget Game(string path) => InstallTarget.Create(TargetRoot.Game, path);

    public static PlannedFile Script(string path, long kilobytes = 4) =>
        new(path, kilobytes * 1024, FileKind.Ue4ssMod, Game(NewRoot + "/" + path[path.IndexOf("Mods/", StringComparison.Ordinal)..]));

    private static PlannedFile Core(string path, long size) => new(path, size, FileKind.Ue4ssCore, Game($"{GameFolders.Binaries}/{path}"));

    public static BundledLoader Loader(string? version, bool complete = true) => new(Ue4ssLayout.New, version, complete,
    [
        Core("dwmapi.dll", 279_552), Core("ue4ss/UE4SS.dll", 20_713_984), Core("ue4ss/UE4SS-settings.ini", 4_100),
        Core("ue4ss/Mods/BPModLoaderMod/Scripts/main.lua", 12_000), Core("ue4ss/Mods/Keybinds/Scripts/main.lua", 3_000),
    ]);

    /// <summary>In the plain file list UE4SS's files have no target.</summary>
    private static IEnumerable<PlannedFile> Untargeted(BundledLoader loader) => loader.Files.Select(f => f with { Target = null });

    /// <summary>A pak, a LogicMods pak and a script, with or without its own UE4SS.</summary>
    public const string SettingsSentence = "它带了自己的 UE4SS 设置（UE4SS-settings.ini）。启用后，管理器装的 UE4SS 会用这份设置，停用后换回来。几个 Mod 都带设置时，用优先级最高的那个。";

    public static PackageAnalysis Mixed(BundledLoader? loader = null)
    {
        List<AnalysisIssue> issues =
        [
            Samples.Issue(IssueSeverity.Info, IssueCode.NeedsUe4ss, "这个 Mod 需要 UE4SS 才能运行。"),
            Samples.Issue(IssueSeverity.Info, IssueCode.ContainsCode, CodeSentence),
        ];
        if (loader is not null) issues.Add(Samples.Issue(IssueSeverity.Info, IssueCode.BundledUe4ss, "压缩包里自带 UE4SS，它不算 Mod 的一部分，不会随 Mod 导入。"));
        if (loader is not null) issues.Add(Samples.Issue(IssueSeverity.Info, IssueCode.BundledUe4ssSettings, SettingsSentence));
        return Samples.Analysis("RPG-7", "2.0", "RPG-7-9339-2-0-1797480690.zip",
        [
            Samples.Pak("Paks/pakchunk99-RPG7_P.pak", 84),
            new PlannedFile("Paks/LogicMods/RPG7.pak", 1_400_000, FileKind.LogicModPak, Game(GameFolders.LogicMods + "/RPG7.pak")),
            Script("ue4ss/Mods/RPG7/Scripts/main.lua", 32), Script("ue4ss/Mods/RPG7/Scripts/rpg7_config.lua"), Script("ue4ss/Mods/RPG7/enabled.txt", 1),
            .. loader is null ? [] : Untargeted(loader),
        ], issues: issues) with { Loader = loader };
    }

    public static PackageAnalysis LoaderOnly(string? version = "4.0.0")
    {
        var loader = Loader(version);
        return Samples.Analysis("UE4SS", version, version is null ? "UE4SS_v3.0.1-1212-g0a5e0b3.zip" : $"UE4SS_v{version}.zip",
            [.. Untargeted(loader), Samples.Other("README.md", FileKind.Document)]) with { Loader = loader, IsLoaderOnly = true };
    }

    public static PackageAnalysis WrongPackage() => Samples.Analysis("zDEV-UE4SS", "4.0.0", "zDEV-UE4SS_v4.0.0.zip",
        [.. Untargeted(Loader("4.0.0")), Samples.Other("ue4ss/UE4SS.pdb", FileKind.Unknown, 90_000)],
        issues: [Samples.Issue(IssueSeverity.Blocking, IssueCode.WrongUe4ssPackage, $"这是给开发者用的 UE4SS。请下载同一页面上的 {Ue4ssPaths.DownloadName}，不用解压，直接拖进来。")]);

    public static ModPackage Installed(string? version) => Samples.Mod("UE4SS", version) with { Id = IModStore.LoaderId };

    public static PackPreview Pack()
    {
        var pack = Samples.Pack();
        PackModPreview Code(string name, PackModStatus status) => new(new PackMod(name, "1.4", new ModSource(null, null, null, null, null), null,
            [new ModFile("ue4ss/Mods/Kill/Scripts/main.lua", FileKind.Ue4ssMod, Game(NewRoot + "/Mods/Kill/Scripts/main.lua"), 18_000, true)]), status, status == PackModStatus.New ? null : name) { NeedsTrust = status == PackModStatus.New };
        IReadOnlyList<PackModPreview> mods = [.. pack.Mods, Code("击杀提示 Kill Feed", PackModStatus.New), Code("弹道与后坐力 Real Ballistics", PackModStatus.New), Code("自由视角相机", PackModStatus.AlreadyInLibrary)];
        return pack with { Mods = mods, Contents = pack.Contents with { Mods = mods.Select(m => m.Mod).ToList() } };
    }

    public static DeploymentPreview Preview() => new(
    [
        new(DeployAction.Add, Game($"{GameFolders.Binaries}/dwmapi.dll"), "UE4SS", 279_552, false) { ModId = IModStore.LoaderId },
        new(DeployAction.Add, Game($"{NewRoot}/UE4SS.dll"), "UE4SS", 20_713_984, false) { ModId = IModStore.LoaderId },
        new(DeployAction.Update, Game($"{NewRoot}/Mods/KillFeed/Scripts/main.lua"), "击杀提示 Kill Feed", 18_000, false),
        new(DeployAction.Add, Game($"{GameFolders.LogicMods}/RPG7.pak"), "RPG-7", 1_400_000, false),
    ], [])
    {
        PlayerFiles =
        [
            new(PlayerFileAction.Keep, "KillFeed", "Scripts/config.lua"), new(PlayerFileAction.PutBack, "RPG7", "Scripts/rpg7_config.lua"),
            new(PlayerFileAction.Store, "FreeCam", "settings.ini"), new(PlayerFileAction.Outdated, "KillFeed", "Scripts/main.lua"),
        ],
    };

    public static Ue4ssStatus Status(Ue4ssOwner owner = Ue4ssOwner.None, string? version = null, Ue4ssProblem problem = Ue4ssProblem.None, ModPackage? loader = null, int needed = 3) =>
        new(new Ue4ssState(owner, owner == Ue4ssOwner.None ? null : Ue4ssLayout.New, version, problem), loader, needed);

    public static FakeManager Manager(Ue4ssStatus status, bool stored = false)
    {
        var manager = new FakeManager();
        manager.State = manager.State! with
        {
            Ue4ss = status,
            StoredPlayerFiles = !stored ? [] :
            [
                new("KillFeed", @"C:\Users\Player\AppData\Local\Mirrorgun\deploy\player-files\KillFeed", ["Scripts/config.lua", "state.txt"], 5_200),
                new("RealBallistics", @"C:\Users\Player\AppData\Local\Mirrorgun\deploy\player-files\RealBallistics", ["RealBallistics.ini"], 900),
            ],
        };
        return manager;
    }
}
