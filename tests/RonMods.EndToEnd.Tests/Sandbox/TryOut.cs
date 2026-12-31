using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pack = RonMods.EndToEnd.Tests.ModArchiveCatalog.Builder;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// "--try-out &lt;folder&gt;": the scenes for trying the program by hand without the real game. Each is a whole made-up installation, with a
/// list of all its files. "scenes.zip" beside them has all of it for Mirrorgun-sandbox.exe (tools/try-out/app), which compares afterwards. Nothing in it belongs to a real mod or a real player.
/// </summary>
internal static class TryOut
{
    public const string Switch = "--try-out";
    private const string Paks = GameFolders.Paks + "/";
    private const string Win64 = GameFolders.Binaries + "/";
    private const string Mods = Win64 + "ue4ss/Mods/";
    private const string M4 = "ReadyOrNot/Content/Weapons/M4A1/T_M4A1_Body.uasset";
    private static readonly Pack Make = new("tryout", 12);

    private static byte[] Pak(string asset, int megabytes = 2) => Make.Pak("x.pak", ModArchiveCatalog.RootMount, [asset], megabytes * 1024 * 1024 / 2).Data;
    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);
    private static byte[] Blob(string label, int kilobytes) => Content.Bytes(label + ".dll", "try-out " + label, 12, kilobytes * 1024);

    /// <param name="Kind">What the file is, for the list: a mod may move, everything else may not.</param>
    private sealed record Extra(string Path, byte[] Data, string Kind);

    /// <summary>What has gathered in a game after a year of following instructions from comment sections.</summary>
    private static IEnumerable<Extra> ByHand()
    {
        Extra Mod(string path, byte[] data) => new(path, data, "mod");
        yield return Mod(Paks + "pakchunk99-Mods_NightPatrol_M4_P.pak", Pak(M4, 6));
        yield return Mod(Paks + "pakchunk99-Mods_NightPatrol_M4_P (1).pak", Pak(M4, 6));
        yield return Mod(Paks + "pakchunk99-Mods_CleanHUD_P.pak", Pak(ModArchiveCatalog.HudAsset));
        yield return Mod(Paks + "pakchunk999-夜巡手电_P.pak", Pak(ModArchiveCatalog.FlashlightAsset));
        yield return Mod(Paks + "pakchunk99-Mods_QuietSteps_P.pak.disabled", Pak("ReadyOrNot/Content/Audio/Steps/SC_Steps.uasset"));
        // Two parts of one mod that lie loose, and one that has a folder.
        yield return Mod(Paks + "pakchunk99-Mods_HarborArmory_Assets_P.pak", Pak("ReadyOrNot/Content/Harbor/Assets.uasset", 5));
        yield return Mod(Paks + "pakchunk99-Mods_HarborArmory_BluePrints_P.pak", Pak("ReadyOrNot/Content/Harbor/BluePrints.uasset"));
        foreach (var (part, number) in new[] { ("CharBody", 210), ("CharHair", 211), ("CharRuntime", 214) })
            yield return Mod($"{Paks}SparkSquad_Char_V1/KEEP_INSIDE/pakchunk99-SparkSquad{part}_{number}_P.pak", Pak($"ReadyOrNot/Content/SparkSquad/{part}.uasset", 3));
        yield return Mod(Paks + "SparkSquad_Char_V1/readme.txt", Text("Keep all files in this folder.\r\n"));
        yield return Mod(Paks + "~mods/pakchunk99-Mods_RetroMP5_P.pak", Pak("ReadyOrNot/Content/Weapons/MP5/T_MP5.uasset"));
        yield return Mod(Paks + "LogicMods/TabletLogic.pak", Pak("ReadyOrNot/Content/Mods/TabletLogic/ModActor.uasset"));
        // A script and its pak, one that only the list switches on, and one that nothing does.
        yield return Mod(Mods + "FreeTargets/Scripts/main.lua", Text("print('FreeTargets')\n"));
        yield return Mod(Mods + "FreeTargets/Scripts/config.lua", Text("return { changed_by_the_player = true }\n"));
        yield return Mod(Mods + "FreeTargets/enabled.txt", []);
        yield return Mod(Paks + "pakchunk99-zz_FreeTargets_Scoring_5_P.pak", Pak("ReadyOrNot/Content/FreeTargets/Scoring.uasset", 1));
        yield return Mod(Mods + "TacticalTablet/Scripts/main.lua", Text("print('TacticalTablet')\n"));
        yield return Mod(Mods + "OldGamepadFix/Scripts/main.lua", Text("print('OldGamepadFix')\n"));
    }

    /// <summary>None of this may ever be touched by a take-over.</summary>
    private static IEnumerable<Extra> Tools()
    {
        foreach (var (path, data) in ScriptArchives.LoaderFiles("4.0.0 (made up)", Ue4ssLayout.New))
            yield return new(Win64 + path, path.EndsWith("mods.txt", StringComparison.Ordinal) ? [.. data, .. Text("TacticalTablet : 1\r\nOldGamepadFix : 0\r\n")] : data, "tool");
        yield return new(Win64 + "version.dll", Blob("version", 900), "tool");
        yield return new(Win64 + "SomeTool.asi", Blob("some tool", 40), "tool");
        yield return new(Mods + "notes/todo.txt", Text("No script, just notes.\r\n"), "tool");
        yield return new(GameFolders.VoiceMod + "/SWATJudge/arrest_001.ogg", Content.Bytes("arrest_001.ogg", "try-out voice", 12), "tool");
        yield return new(Paks + "mod.io/3791/mods/42/subscribed.pak", Pak("ReadyOrNot/Content/ModIo/Subscribed.uasset", 1), "tool");
    }

    private const string VortexDrive = "D盘";
    private static readonly (string Source, string File, string Asset)[] Vortex =
    [
        ("HarborRifle 556-90001-1-3-2-1797000000", "AAA-HarborRifle/pakchunk999-HarborRifle556_R1_P.pak", "ReadyOrNot/Content/Harbor/Rifle556.uasset"),
        ("HarborRifle 762-90001-1-3-3-1797000500", "AAB-HarborRifle/pakchunk999-HarborRifle762_R1_P.pak", "ReadyOrNot/Content/Harbor/Rifle762.uasset"),
        ("Desert M4-90002-2-0-1797000900", "AAC-DesertM4/pakchunk99-Mods_DesertM4_P.pak", M4),
    ];

    public static int Run(string[] args)
    {
        var root = Path.GetFullPath(args[1]);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
        {
            Console.Error.WriteLine($"文件夹 {root} 不是空的，没有生成。");
            return 1;
        }
        Scene(root, "1-手动放的", [.. ByHand(), .. Tools()], withArchives: false);
        var time = new DateTime(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc);
        var record = JsonSerializer.Serialize(new
        {
            instance = "try-out", version = 1, deploymentMethod = "hardlink_activator", gameId = "readyornot", deploymentTime = new DateTimeOffset(time).ToUnixTimeMilliseconds(),
            files = Vortex.Select(v => new { relPath = v.File[4..].Split('/')[1], source = v.Source, target = v.File.Split('/')[0], time = new DateTimeOffset(time).ToUnixTimeMilliseconds() }),
        }, new JsonSerializerOptions { WriteIndented = true });
        Scene(root, "2-Vortex和手动放的", [.. ByHand().Where(e => !e.Path.StartsWith(Paks + "~mods/", StringComparison.Ordinal)), .. Tools(),
            .. Vortex.Select(v => new Extra(Paks + "~mods/" + v.File, Pak(v.Asset, 3), "vortex")), new Extra(Paks + "~mods/vortex.deployment.ue4-sortable-modtype.json", Text(record), "vortex")], withArchives: false, more: WriteVortex);
        Scene(root, "3-干净的游戏和一批压缩包", [], withArchives: true, more: WriteBatch);
        Pack(root);
        return 0;
    }

    /// <summary>A folder to drop as a whole. The paks of two of the mods do not say what is in them, and one of those changes the same file as a third.</summary>
    private static void WriteBatch(string scene)
    {
        void Write(string name, bool withNames, params string[] assets)
        {
            var pak = PakWriter.Build(ModArchiveCatalog.RootMount, [.. assets.Select(a => new PakAsset(a, Content.Bytes(a, "try-out " + name, 12, 200 * 1024)))], withNames: withNames);
            FileTools.Write(Path.Combine(scene, "Downloads", BatchFolder, name + ".zip"), new ModArchive(name, name + ".zip", "", [new($"pakchunk99-Mods_{name}_P.pak", pak, null, Place.NotInstalled)]).ToZip());
        }
        Write("HarborHUD", true, ModArchiveCatalog.HudAsset);
        Write("NightHUD", false, ModArchiveCatalog.HudAsset, "ReadyOrNot/Content/Night/Stars.uasset");
        Write("NightVoices", false, "ReadyOrNot/Content/Night/Voices.uasset");
    }

    public const string BatchFolder = "一批下载";

    /// <summary>The data of Vortex, at a place its settings name: the downloads of the three mods, and an old version that is not in use.</summary>
    private static void WriteVortex(string scene)
    {
        var data = Path.Combine(scene, "AppData", "Vortex");
        var downloads = Path.Combine(scene, VortexDrive, "Vortex下载");
        foreach (var (source, file, asset) in Vortex)
        {
            var pak = file.Split('/')[1];
            FileTools.Write(Path.Combine(downloads, "readyornot", source + ".zip"), new ModArchive(source, source + ".zip", "", [new(pak, Pak(asset, 3), null, Place.NotInstalled), new("说明.txt", Text("原压缩包里的说明\r\n"), null, Place.NotInstalled)]).ToZip());
        }
        const string unused = "HarborRifle 556-90001-1-2-0-1796000000";
        FileTools.Write(Path.Combine(downloads, "readyornot", unused + ".zip"), new ModArchive(unused, unused + ".zip", "", [new("pakchunk999-HarborRifle556_R1_P.pak", Pak(Vortex[0].Asset, 2), null, Place.NotInstalled)]).ToZip());
        // Vortex takes a place that is not a full path from its own folder, so the scene can be unpacked anywhere.
        FileTools.Write(Path.Combine(data, "temp", "state_backups_full", "hourly.json"), Text(JsonSerializer.Serialize(new { settings = new { downloads = new { path = $"../../{VortexDrive}/Vortex下载" } } })));
    }

    /// <summary>Every content once, named by its hash, and index.txt: scene, kind, hash, time and place of each file. Box.Reset reads it.</summary>
    private static void Pack(string root)
    {
        using var zip = System.IO.Compression.ZipFile.Open(Path.Combine(root, "scenes.zip"), System.IO.Compression.ZipArchiveMode.Create);
        var index = new StringBuilder();
        var packed = new HashSet<string>();
        foreach (var scene in Directory.GetDirectories(root).Order(StringComparer.Ordinal))
        {
            var kinds = File.ReadAllLines(scene + ".txt").Select(l => l.Split('\t')).ToDictionary(p => p[2].Replace('\\', '/'), p => p[0]);
            string Name(string path) => Path.GetRelativePath(scene, path).Replace('\\', '/');
            foreach (var folder in Directory.EnumerateDirectories(scene, "*", SearchOption.AllDirectories)) index.Append(CultureInfo.InvariantCulture, $"{Path.GetFileName(scene)}\tfolder\t\t0\t{Name(folder)}\n");
            foreach (var file in Directory.EnumerateFiles(scene, "*", SearchOption.AllDirectories))
            {
                var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
                if (packed.Add(hash)) System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, file, hash);
                index.Append(CultureInfo.InvariantCulture, $"{Path.GetFileName(scene)}\t{kinds.GetValueOrDefault(Name(file), "other")}\t{hash}\t{File.GetLastWriteTimeUtc(file).Ticks}\t{Name(file)}\n");
            }
        }
        using var writer = new StreamWriter(zip.CreateEntry("index.txt").Open());
        writer.Write(index);
    }

    private static void Scene(string root, string name, IReadOnlyList<Extra> extras, bool withArchives, Action<string>? more = null)
    {
        var folder = Path.Combine(root, name);
        var sandbox = GameSandbox.Create(folder, new SandboxOptions { WriteArchives = withArchives });
        // As Vortex notes it, to the second.
        foreach (var extra in extras) FileTools.Write(sandbox.GameFile(extra.Path), extra.Data, new DateTime(2026, 12, 1, 9, 30, 0, DateTimeKind.Utc));

        more?.Invoke(folder);
        var kinds = extras.ToDictionary(e => Path.GetFullPath(sandbox.GameFile(e.Path)), e => e.Kind, StringComparer.OrdinalIgnoreCase);
        var list = new StringBuilder();
        foreach (var (place, kind) in new[] { (sandbox.GameRoot, "game"), (sandbox.LocalAppData, "save"), (Path.Combine(folder, "AppData"), "save"), (Path.Combine(folder, VortexDrive), "save") }.Where(p => Directory.Exists(p.Item1)))
            foreach (var file in Directory.EnumerateFiles(place, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                list.Append(CultureInfo.InvariantCulture, $"{kinds.GetValueOrDefault(Path.GetFullPath(file), kind)}\t{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))}\t{Path.GetRelativePath(folder, file).Replace('/', '\\')}\n");
        // With a mark, or Windows PowerShell takes it for the old Chinese encoding.
        File.WriteAllText(folder + ".txt", list.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Console.WriteLine($"{name}: {list.ToString().Count(c => c == '\n')} files");
    }
}
