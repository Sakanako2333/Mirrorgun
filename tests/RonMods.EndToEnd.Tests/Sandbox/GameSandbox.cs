using System.Globalization;
using System.Text;

namespace RonMods.EndToEnd.Tests;

internal sealed record SandboxOptions
{
    public int Seed { get; init; } = 20261223;
    public string BuildId { get; init; } = "16543210";
    /// <summary>False leaves the Downloads folder empty (scenarios that bring their own archives).</summary>
    public bool WriteArchives { get; init; } = true;
    /// <summary>Steam's list of the original files. Without it nobody knows for certain what belongs to the game.</summary>
    public bool WriteDepotList { get; init; } = true;
    /// <summary>Below the sandbox. Its first folder can play a drive that is unplugged.</summary>
    public string LibraryFolder { get; init; } = "ModLibrary";
}

/// <summary>
/// A fake Steam library with a fake "Ready Or Not" installation, the player's fake %LocalAppData%\ReadyOrNot, and a
/// Downloads folder full of mod archives, all inside one folder. Nothing in it is a real game file.
/// </summary>
internal sealed class GameSandbox
{
    public const string MarkerFileName = ".ronmods-sandbox";
    private static readonly DateTime InstalledAt = new(2026, 10, 15, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime LastPlayedAt = new(2026, 12, 20, 21, 30, 0, DateTimeKind.Utc);

    private readonly Lazy<IReadOnlyList<ModArchive>> _archives;

    private GameSandbox(string root, SandboxOptions options)
    {
        Root = Path.GetFullPath(root);
        SteamLibrary = Path.Combine(Root, "SteamLibrary");
        Options = options;
        _archives = new(() => ModArchiveCatalog.Build(options.Seed, Root));
    }

    public string Root { get; }
    public SandboxOptions Options { get; }
    public int Seed => Options.Seed;

    public string SteamLibrary { get; private set; }
    public string SteamApps => Path.Combine(SteamLibrary, "steamapps");
    public string ManifestPath => Path.Combine(SteamApps, $"appmanifest_{GameFolders.SteamAppId}.acf");
    /// <summary>RONMODS_GAME</summary>
    public string GameRoot => Path.Combine(SteamApps, "common", "Ready Or Not");
    /// <summary>RONMODS_LOCALAPPDATA: stands for %LocalAppData%\ReadyOrNot.</summary>
    public string LocalAppData => Path.Combine(Root, "LocalAppData", "ReadyOrNot");
    /// <summary>RONMODS_DATA: stands for %LocalAppData%\Mirrorgun.</summary>
    public string DataRoot => Path.Combine(Root, "LocalAppData", "Mirrorgun");
    /// <summary>RONMODS_LIBRARY</summary>
    public string LibraryRoot => Path.Combine([Root, .. Options.LibraryFolder.Split('/')]);
    public string Downloads => Path.Combine(Root, "Downloads");

    public IReadOnlyList<ModArchive> Archives => _archives.Value;

    public IReadOnlyDictionary<string, string> EnvironmentVariables => new Dictionary<string, string>
    {
        ["RONMODS_GAME"] = GameRoot,
        ["RONMODS_LOCALAPPDATA"] = LocalAppData,
        ["RONMODS_DATA"] = DataRoot,
        ["RONMODS_LIBRARY"] = LibraryRoot,
    };

    public ModArchive Archive(string key) => Archives.Single(a => a.Key == key);
    public string ArchivePath(string key) => Path.Combine(Downloads, Archive(key).FileName);
    public string GameFile(string relative) => Path.Combine(GameRoot, relative.Replace('/', Path.DirectorySeparatorChar));
    public string SaveFile(string relative) => Path.Combine(LocalAppData, relative.Replace('/', Path.DirectorySeparatorChar));

    public bool Contains(string path)
    {
        var full = Path.GetFullPath(path);
        return full.Equals(Root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds the sandbox. The folder must be new, empty, or an earlier sandbox (which is replaced); anything else is
    /// refused so that a mistyped path can never wipe real files.
    /// </summary>
    public static GameSandbox Create(string folder, SandboxOptions? options = null)
    {
        var sandbox = new GameSandbox(folder, options ?? new SandboxOptions());
        if (Directory.Exists(sandbox.Root) && Directory.EnumerateFileSystemEntries(sandbox.Root).Any())
        {
            if (!File.Exists(Path.Combine(sandbox.Root, MarkerFileName)))
                throw new IOException($"文件夹 {sandbox.Root} 里已经有别的东西，而且不是之前建的沙盒。为了不误删文件，请换一个空文件夹。");
            FileTools.DeleteTree(sandbox.Root);
        }
        Directory.CreateDirectory(sandbox.Root);
        File.WriteAllText(Path.Combine(sandbox.Root, MarkerFileName),
            $"seed={sandbox.Seed}\nbuild={sandbox.Options.BuildId}\narchives={sandbox.Options.WriteArchives}\n" +
            "Fake Ready or Not installation for testing Mirrorgun. Safe to delete.\n");

        sandbox.WriteSteamFiles(sandbox.Options.BuildId, InstalledAt);
        if (sandbox.Options.WriteDepotList) FileTools.Write(sandbox.DepotList, DepotLists.Build(1144201, 7265411398120945561, sandbox.StockGameFiles().Select(f => (f.Key, (long)f.Value.Length))));
        var minute = 0;
        foreach (var (relative, bytes) in sandbox.StockGameFiles())
            FileTools.Write(sandbox.GameFile(relative), bytes, InstalledAt.AddMinutes(minute++));
        foreach (var (relative, bytes) in sandbox.StockSaveFiles())
            FileTools.Write(sandbox.SaveFile(relative), bytes, LastPlayedAt.AddMinutes(minute++));
        Directory.CreateDirectory(sandbox.Downloads);
        if (sandbox.Options.WriteArchives)
            foreach (var archive in sandbox.Archives)
                File.WriteAllBytes(Path.Combine(sandbox.Downloads, archive.FileName), archive.ToZip());
        return sandbox;
    }

    /// <summary>Opens a sandbox that <see cref="Create"/> made earlier, for example from another process.</summary>
    public static GameSandbox Open(string folder)
    {
        var marker = Path.Combine(Path.GetFullPath(folder), MarkerFileName);
        if (!File.Exists(marker)) throw new IOException($"{folder} 不是沙盒文件夹（找不到 {MarkerFileName}）。");
        var values = File.ReadAllLines(marker).Where(l => l.Contains('=')).ToDictionary(l => l[..l.IndexOf('=')], l => l[(l.IndexOf('=') + 1)..]);
        return new GameSandbox(folder, new SandboxOptions
        {
            Seed = int.Parse(values["seed"], CultureInfo.InvariantCulture),
            BuildId = values["build"],
            WriteArchives = bool.Parse(values["archives"]),
        });
    }

    public string DepotList => Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(GameRoot)))!, "depotcache", "1144201_7265411398120945561.manifest");

    /// <summary>The files a fresh installation has, relative to the game root.</summary>
    public IReadOnlyDictionary<string, byte[]> StockGameFiles()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["ReadyOrNot.exe"] = [],
        };
        void Add(string relative) => files[relative] = Content.Bytes(relative, "stock " + relative, Seed);

        Add("Manifest_NonUFSFiles_Win64.txt");
        Add("Engine/Binaries/ThirdParty/Steamworks/Steamv153/Win64/steam_api64.dll");
        // Sources disagree on the name of the shipping executable, so both are here.
        Add($"{GameFolders.Binaries}/ReadyOrNotSteam-Win64-Shipping.exe");
        Add($"{GameFolders.Binaries}/ReadyOrNot-Win64-Shipping.exe");
        foreach (var bank in new[] { "Master.bank", "Master.strings.bank", "Weapons.bank", "MainMenu.bank", "UI.bank", "SWAT.bank", "Club.bank", "Music.bank" })
            Add($"{GameFolders.Fmod}/{bank}");
        foreach (var movie in new[] { "ReadyOrNot_StartupMovie.mp4", "SinsMoviescreen.mp4", "Sins_MovieScreen_Cherade1963_film_B.mp4" })
            Add($"{GameFolders.Movies}/{movie}");
        foreach (var voice in new[] { "TOC/TOCPort_1.ogg", "TOC/TOCPort_2.ogg", "SWATJudge/arrest_001.ogg", "SWATJudge/arrest_002.ogg" })
            Add($"ReadyOrNot/Content/VO/{voice}");
        Add("ReadyOrNot/Content/Splash/Splash.bmp");

        foreach (var (name, assets) in StockPaks)
            files[$"{GameFolders.Paks}/{name}"] = ModArchiveCatalog.PakBytes("stock " + name, ModArchiveCatalog.RootMount, assets, Seed, null);
        return files;
    }

    /// <summary>Asset lists of the paks that ship with the fake game. The mods in the catalog override some of them.</summary>
    public static IReadOnlyDictionary<string, string[]> StockPaks { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["pakchunk0-Windows.pak"] =
        [
            ModArchiveCatalog.HudAsset,
            ModArchiveCatalog.FlashlightAsset,
            "ReadyOrNot/Content/ReadyOrNot/UI/MainMenu/W_MainMenu.uasset",
            "ReadyOrNot/Content/ReadyOrNot/Effects/NVG/M_NVG_PostProcess.uasset",
            "ReadyOrNot/Content/ReadyOrNot/Characters/Suspects/Vest/T_Vest_D.uasset",
        ],
        ["pakchunk1-Windows.pak"] = ["ReadyOrNot/Content/ReadyOrNot/Maps/Gas/RoN_Gas_Core.umap", "ReadyOrNot/Content/ReadyOrNot/Maps/Meth/RoN_Meth_Core.umap"],
        ["pakchunk2-Windows.pak"] = ["ReadyOrNot/Content/ReadyOrNot/Characters/SWAT/SK_SWAT_Body.uasset"],
        ["pakchunk3-Windows.pak"] = ["ReadyOrNot/Content/ReadyOrNot/Data/Items/Weapons/M4A1.uasset", "ReadyOrNot/Content/ReadyOrNot/Data/Items/Weapons/G19.uasset"],
        ["pakchunk4-Windows.pak"] = ["ReadyOrNot/Content/ReadyOrNot/Audio/Legacy/SC_Ambience.uasset"],
    };

    /// <summary>The player's own files, relative to %LocalAppData%\ReadyOrNot. No mod may ever change them.</summary>
    public IReadOnlyDictionary<string, byte[]> StockSaveFiles()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var save in new[] { "MetaGameProfile.sav", "CommanderSlot000.sav", "CommanderSlot001.sav", "Achievements.sav", "LevelStats.sav", "GameSettings.sav", "ModData.sav" })
            files[$"{GameFolders.SaveGames}/{save}"] = Content.Bytes(save, "player " + save, Seed);
        foreach (var ini in new[] { "GameUserSettings.ini", "Engine.ini", "Input.ini", "Game.ini" })
            files[$"{GameFolders.Config}/{ini}"] = Content.Bytes(ini, "player " + ini, Seed);
        files["Saved/Logs/ReadyOrNot.log"] = Content.Bytes("ReadyOrNot.log", "player ReadyOrNot.log", Seed);
        return files;
    }

    /// <summary>
    /// What Steam does when the game gets an update: a new build id in the manifest and new content written into the
    /// existing files (same file, not a new one, which is the harder case for anything that hard-linked them).
    /// </summary>
    /// <returns>The new content per game-relative path.</returns>
    public IReadOnlyDictionary<string, byte[]> SteamUpdates(string newBuildId, params string[] gameFiles)
    {
        var updated = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var now = DateTime.UtcNow;
        foreach (var relative in gameFiles)
        {
            var bytes = relative.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)
                ? ModArchiveCatalog.PakBytes($"steam build {newBuildId} {relative}", ModArchiveCatalog.RootMount, StockPaks[Path.GetFileName(relative)], Seed, null)
                : Content.Bytes(relative, $"steam build {newBuildId} {relative}", Seed);
            FileTools.OverwriteInPlace(GameFile(relative), bytes, now);
            updated[relative] = bytes;
        }
        WriteSteamFiles(newBuildId, now);
        return updated;
    }

    /// <summary>Steam's "move install folder": the game folder and its manifest go to another library.</summary>
    public void SteamMovesTheGameTo(string libraryName)
    {
        var (oldRoot, oldManifest, build) = (GameRoot, ManifestPath, ReadBuildId());
        SteamLibrary = Path.Combine(Root, libraryName);
        Directory.CreateDirectory(Path.GetDirectoryName(GameRoot)!);
        Directory.Move(oldRoot, GameRoot);
        WriteSteamFiles(build, DateTime.UtcNow);
        File.Delete(oldManifest);
    }

    public string ReadBuildId() =>
        File.ReadLines(ManifestPath).Select(l => l.Split('"', StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 3 && parts[0].Trim() == "" && parts[1] == "buildid").Select(parts => parts[^1]).First();

    private void WriteSteamFiles(string buildId, DateTime lastUpdatedUtc)
    {
        Directory.CreateDirectory(SteamApps);
        static string Quote(string path) => path.Replace("\\", "\\\\");
        var seconds = new DateTimeOffset(lastUpdatedUtc).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        File.WriteAllText(Path.Combine(SteamApps, "libraryfolders.vdf"), $$"""
            "libraryfolders"
            {
            	"0"
            	{
            		"path"		"{{Quote(SteamLibrary)}}"
            		"label"		""
            		"contentid"		"4208737164771530297"
            		"totalsize"		"0"
            		"update_clean_bytes_tally"		"0"
            		"time_last_update_verified"		"{{seconds}}"
            		"apps"
            		{
            			"{{GameFolders.SteamAppId}}"		"55834574848"
            		}
            	}
            }

            """.ReplaceLineEndings("\n"), new UTF8Encoding(false));
        File.WriteAllText(ManifestPath, $$"""
            "AppState"
            {
            	"appid"		"{{GameFolders.SteamAppId}}"
            	"universe"		"1"
            	"name"		"Ready or Not"
            	"StateFlags"		"4"
            	"installdir"		"Ready Or Not"
            	"LastUpdated"		"{{seconds}}"
            	"LastPlayed"		"{{new DateTimeOffset(LastPlayedAt).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}}"
            	"SizeOnDisk"		"55834574848"
            	"StagingSize"		"0"
            	"buildid"		"{{buildId}}"
            	"LastOwner"		"76561190000000000"
            	"UpdateResult"		"0"
            	"BytesToDownload"		"0"
            	"BytesDownloaded"		"0"
            	"AutoUpdateBehavior"		"0"
            	"AllowOtherDownloadsWhileRunning"		"0"
            	"ScheduledAutoUpdate"		"0"
            	"InstalledDepots"
            	{
            		"1144201"
            		{
            			"manifest"		"7265411398120945561"
            			"size"		"55834574848"
            		}
            	}
            	"UserConfig"
            	{
            		"language"		"schinese"
            	}
            	"MountedConfig"
            	{
            		"language"		"schinese"
            	}
            }

            """.ReplaceLineEndings("\n"), new UTF8Encoding(false));
    }
}

/// <summary>File operations the sandbox and the scenarios share.</summary>
internal static class FileTools
{
    public static void Write(string path, byte[] bytes, DateTime? lastWriteUtc = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        if (lastWriteUtc is { } time) File.SetLastWriteTimeUtc(path, time);
    }

    /// <summary>Writes into the existing file object, the way a patcher or an editor that saves in place does.</summary>
    public static void OverwriteInPlace(string path, byte[] bytes, DateTime lastWriteUtc)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
        {
            stream.SetLength(0);
            stream.Write(bytes);
        }
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
    }

    /// <summary>Deletes a folder even when something in it was marked read-only.</summary>
    public static void DeleteTree(string folder)
    {
        if (!Directory.Exists(folder)) return;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    var attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 5)
            {
                Thread.Sleep(100 * (attempt + 1));
            }
        }
    }
}
