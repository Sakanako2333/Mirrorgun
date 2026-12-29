using Pack = RonMods.EndToEnd.Tests.ModArchiveCatalog.Builder;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// "--demo-files &lt;folder&gt;": what the tutorial video is recorded with. A fake game in which a player has put mods by hand,
/// invented downloads of believable size, and a friend's group. Nothing in it belongs to a real mod or a real player.
/// </summary>
internal static class DemoFiles
{
    public const string Switch = "--demo-files";
    private const string M4 = "ReadyOrNot/Content/Weapons/M4A1/T_M4A1_Body.uasset";
    private static readonly Pack Make = new("demo", 11);

    private static ArchiveEntry Pak(string path, int megabytes, params string[] assets) =>
        Make.Pak(path, ModArchiveCatalog.RootMount, assets, megabytes * 1024 * 1024 / assets.Length / 2);

    private static ModArchive Zip(string name, params ArchiveEntry[] entries) => new(name, name + ".zip", "", entries);

    private static ArchiveEntry Spark(string folder, string part, int number, int size) =>
        Pak($"{folder}/pakchunk99-SparkSquad{part}_{number}_P.pak", size, $"ReadyOrNot/Content/SparkSquad/{part}.uasset");

    /// <summary>Lying loose in Paks, as after a year of following instructions from comment sections.</summary>
    private static readonly (string Name, Func<byte[]> Bytes)[] ByHand =
    [
        ("pakchunk99-Mods_NightPatrol_M4_P.pak", () => Pak("m4", 24, M4).Data),
        ("pakchunk99-Mods_NightPatrol_M4_P(1).pak", () => Pak("m4", 24, M4).Data),
        ("pakchunk99-Mods_CleanHUD_P.pak", () => Pak("hud", 3, ModArchiveCatalog.HudAsset).Data),
        ("pakchunk999-Mods_QuietSteps_P.pak", () => Pak("steps", 6, "ReadyOrNot/Content/Audio/Steps/SC_Steps.uasset").Data),
    ];

    private static ModArchive[] Downloads() =>
    [
        Zip("M4A1 沙色涂装", Pak("pakchunk99-Mods_DesertM4_P.pak", 28, M4)),
        Zip("更响的枪声", Make.Bank("FMOD/Desktop/Weapons.bank")),
        Zip("仓库之夜 地图", Pak("WarehouseNight/pakchunk99-Mods_WarehouseNight_P.pak", 46, "ReadyOrNot/Content/Maps/WarehouseNight/WarehouseNight.umap"), Make.Movie("WarehouseNight/WarehouseNight.mp4")),
        Zip("星火小队 角色包 V1", Spark("SparkSquad_Char_V1", "CharBody", 210, 30), Spark("SparkSquad_Char_V1", "CharHair", 211, 12), Spark("SparkSquad_Char_V1", "CharRuntime", 214, 8)),
        Zip("星火小队 中文语音 V1", Spark("SparkSquad_VoiceCN_V1", "VoiceCNMain", 226, 14), Spark("SparkSquad_VoiceCN_V1", "VoiceCNMap", 227, 10)),
        Zip("星火小队 日文语音 V1", Spark("SparkSquad_VoiceJP_V1", "VoiceJPMain", 221, 14), Spark("SparkSquad_VoiceJP_V1", "VoiceJPMap", 222, 10)),
        Zip("星火小队 V1.1 更新包", Spark("SparkSquad_Char_V1", "CharRuntime", 214, 5), Spark("SparkSquad_VoiceCN_V1", "VoiceCNMain", 226, 6), Spark("SparkSquad_VoiceJP_V1", "VoiceJPMain", 221, 6)),
        Zip("战术平板 脚本", Make.Script("TacticalTablet/Scripts/main.lua"), Make.Script("TacticalTablet/Scripts/config.lua"), Make.Script("TacticalTablet/enabled.txt")),
    ];

    private static ModArchive[] FriendsGuns() =>
    [
        Zip("MP5 复古木托", Pak("pakchunk99-Mods_RetroMP5_P.pak", 18, "ReadyOrNot/Content/Weapons/MP5/T_MP5.uasset")),
        Zip("G19 竞赛版", Pak("pakchunk99-Mods_RaceG19_P.pak", 9, "ReadyOrNot/Content/Weapons/G19/T_G19.uasset")),
        Zip("M1014 夜光准星", Pak("pakchunk99-Mods_GlowM1014_P.pak", 7, "ReadyOrNot/Content/Weapons/M1014/T_M1014.uasset")),
    ];

    public static async Task<int> RunAsync(string[] args)
    {
        var root = Path.GetFullPath(args[1]);
        var sandbox = GameSandbox.Create(root, new SandboxOptions { WriteArchives = false, LibraryFolder = "SteamLibrary/Mirrorgun/Library" });
        Directory.Delete(sandbox.Downloads);
        foreach (var (name, bytes) in ByHand) FileTools.Write(sandbox.GameFile($"{GameFolders.Paks}/{name}"), bytes());
        var downloads = Path.Combine(root, "下载好的Mod");
        foreach (var archive in Downloads()) FileTools.Write(Path.Combine(downloads, archive.FileName), archive.ToZip());

        // The friend's file comes out of the program itself.
        await using (var world = await World.CreateAsync(scenario: "demo"))
        {
            var guns = new List<Guid>();
            foreach (var archive in FriendsGuns()) guns.Add((await world.ImportAsync(archive)).Id);
            var group = await world.Manager.CreateGroupAsync("老王的枪柜", guns);
            await world.Manager.ExportGroupAsync(group.Id, Path.Combine(downloads, "老王的枪柜.ronpack"), null, World.Ct);
        }
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) Console.WriteLine($"{new FileInfo(file).Length,12:N0}  {Path.GetRelativePath(root, file)}");
        foreach (var (name, value) in sandbox.EnvironmentVariables) Console.WriteLine($"{name}={Path.GetRelativePath(root, value)}");
        return 0;
    }
}
