using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RonMods.Cli;
using RonMods.Control;
using RonMods.Game;

namespace RonMods.Cli.Tests;

[CollectionDefinition("Sandbox", DisableParallelization = true)]
public sealed class SandboxCollection;

/// <summary>
/// Fully isolated temporary sandbox for CLI and named-pipe integration tests.
/// Constructs a compliant fake Steam Ready or Not installation and routes every RONMODS_* path
/// inside the temporary sandbox so real game or user folders are never touched.
/// </summary>
public sealed class CliSandboxFixture : IDisposable
{
    public const string BuildId = "16543210";
    private const string RootMount = "../../../";
    private static readonly DateTime InstalledAt = new(2026, 10, 15, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime LastPlayedAt = new(2026, 12, 20, 21, 30, 0, DateTimeKind.Utc);

    private readonly List<IDisposable> _owned = [];
    private bool _disposed;

    public CliSandboxFixture()
    {
        Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mg-cli-test-" + Guid.NewGuid().ToString("N")[..8]));
        SteamLibrary = Path.Combine(Root, "SteamLibrary");
        SteamApps = Path.Combine(SteamLibrary, "steamapps");
        GameRoot = Path.Combine(SteamApps, "common", "Ready Or Not");
        LocalAppData = Path.Combine(Root, "LocalAppData", "ReadyOrNot");
        DataRoot = Path.Combine(Root, "LocalAppData", "Mirrorgun");
        LibraryRoot = Path.Combine(Root, "ModLibrary");
        DownloadsDir = Path.Combine(Root, "Downloads");
        TempDir = Path.Combine(Root, "Temp");

        InitializeSandboxLayout();
    }

    public string Root { get; }
    public string SteamLibrary { get; }
    public string SteamApps { get; }
    public string GameRoot { get; }
    public string LocalAppData { get; }
    public string DataRoot { get; }
    public string LibraryRoot { get; }
    public string DownloadsDir { get; }
    public string TempDir { get; }

    public string ManagedPaksDir => Path.Combine(GameRoot, "ReadyOrNot", "Content", "Paks", "~mods");
    public string Win64Dir => Path.Combine(GameRoot, "ReadyOrNot", "Binaries", "Win64");

    public string ModLibraryFolder(string folderName) => Path.Combine(LibraryRoot, "mods", folderName);

    public IReadOnlyDictionary<string, string> EnvironmentVariables => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["RONMODS_GAME"] = GameRoot,
        ["RONMODS_LOCALAPPDATA"] = LocalAppData,
        ["RONMODS_DATA"] = DataRoot,
        ["RONMODS_LIBRARY"] = LibraryRoot,
        ["RONMODS_SANDBOX"] = Root,
    };

    public bool ContainsPath(string path)
    {
        var full = Path.GetFullPath(path);
        return full.Equals(Root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Hosted manager + named pipe server ------------------------------------------------------------------

    public async Task<HostedPipeInstance> StartPipeHostAsync(CancellationToken ct = default)
    {
        var envScope = new EnvironmentScope(EnvironmentVariables);
        try
        {
            var paths = new AppPaths();
            Assert.True(ContainsPath(paths.DataRoot), $"AppPaths.DataRoot escaped sandbox: {paths.DataRoot}");
            Assert.True(ContainsPath(paths.GameLocalAppData), $"AppPaths.GameLocalAppData escaped sandbox: {paths.GameLocalAppData}");
            Assert.Equal(Root, paths.OnlyInside, ignoreCase: true);

            var locator = new SandboxGameLocator(new GameLocator(paths) { ShellOpen = _ => { } });
            var (manager, resources) = CliComposition.CreateManager(paths, gameLocator: locator);
            var host = new HostedPipeInstance(this, paths, manager, resources, envScope);
            _owned.Add(host);

            await manager.StartAsync(ct).ConfigureAwait(false);
            Assert.NotNull(manager.State?.Game);
            Assert.True(ContainsPath(manager.State!.Game!.RootPath), $"Detected game escaped sandbox: {manager.State.Game.RootPath}");

            host.StartListening();
            await WaitForPipeReadyAsync(ct).ConfigureAwait(false);
            return host;
        }
        catch
        {
            envScope.Dispose();
            throw;
        }
    }

    private async Task WaitForPipeReadyAsync(CancellationToken ct)
    {
        var ping = new ControlRequest("ready-check", "ping");
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var response = await ControlPipeClient.TrySendAsync(DataRoot, ping, connectTimeoutMs: 100, ioTimeout: TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            if (response is { Ok: true })
                return;
            await Task.Delay(50, ct).ConfigureAwait(false);
        }

        throw new TimeoutException($"ControlPipeServer for '{DataRoot}' did not become ready in time.");
    }

    // ---- External mirrorgun-cli process execution ------------------------------------------------------------

    public async Task<CliRunResult> RunCliAsync(
        IReadOnlyList<string> args,
        CancellationToken ct = default,
        IReadOnlyDictionary<string, string?>? extraEnv = null,
        string? workingDirectory = null)
    {
        var (fileName, prefixArgs) = ResolveCliLaunchSpec();
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory ?? Root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };

        foreach (var prefix in prefixArgs)
            psi.ArgumentList.Add(prefix);
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        // Enforce strict sandbox isolation for every child CLI process.
        psi.Environment.Remove("RONMODS_PROGRAM");
        psi.Environment.Remove("RONMODS_VORTEXDATA");
        foreach (var (key, value) in EnvironmentVariables)
            psi.Environment[key] = value;

        psi.Environment["TEMP"] = TempDir;
        psi.Environment["TMP"] = TempDir;

        if (ResolveActiveDotnetRoot() is { } dotnetRoot)
            psi.Environment["DOTNET_ROOT"] = dotnetRoot;

        if (extraEnv is not null)
        {
            foreach (var (key, value) in extraEnv)
            {
                if (value is null)
                    psi.Environment.Remove(key);
                else
                    psi.Environment[key] = value;
            }
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start CLI process '{fileName}'.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"mirrorgun-cli timed out for args: {string.Join(' ', args)}");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new CliRunResult(process.ExitCode, stdout, stderr);
    }

    public Task<CliRunResult> RunCliAsync(params string[] args) =>
        RunCliAsync((IReadOnlyList<string>)args, CancellationToken.None);

    // ---- Deployed pak inspection -----------------------------------------------------------------------------

    public IReadOnlyList<DeployedPakInfo> ListDeployedPaks()
    {
        if (!Directory.Exists(ManagedPaksDir))
            return [];

        var result = new List<DeployedPakInfo>();
        foreach (var file in Directory.EnumerateFiles(ManagedPaksDir, "*.pak", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(ManagedPaksDir, file).Replace('\\', '/');
            var slash = rel.IndexOf('/');
            if (slash <= 5 || rel[4] != '-' || !int.TryParse(rel.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var slot))
                continue;

            var folder = rel[5..slash];
            var pakName = Path.GetFileName(file);
            result.Add(new DeployedPakInfo(slot, folder, pakName, file));
        }

        return result.OrderBy(p => p.Slot).ThenBy(p => p.PakFileName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---- Test archive and pak builders -----------------------------------------------------------------------

    public string CreatePakModZip(string fileName, string pakName, IReadOnlyList<string>? assets = null, string? payloadTag = null)
    {
        var tag = payloadTag ?? $"{fileName}:{pakName}";
        var pakAssets = assets ?? [$"ReadyOrNot/Content/ReadyOrNot/Mods/{SanitizeIdentifier(pakName)}.uasset"];
        var pakBytes = BuildPakBytes(tag, RootMount, pakAssets);
        return WriteZip(Path.Combine(DownloadsDir, fileName), [(pakName, pakBytes)]);
    }

    public string CreateLoosePak(string fileName, IReadOnlyList<string>? assets = null, string? payloadTag = null)
    {
        var tag = payloadTag ?? $"loose:{fileName}";
        var pakAssets = assets ?? [$"ReadyOrNot/Content/ReadyOrNot/Mods/{SanitizeIdentifier(fileName)}.uasset"];
        var pakBytes = BuildPakBytes(tag, RootMount, pakAssets);
        var path = Path.Combine(DownloadsDir, fileName);
        WriteFile(path, pakBytes);
        return path;
    }

    public string CreateUntrustedDllModZip(string fileName, bool includeCompanionPak = false, string? dllLabel = null)
    {
        var entries = new List<(string Path, byte[] Data)>
        {
            ("ReadyOrNot/Binaries/Win64/version.dll", FakePeBytes(dllLabel ?? "untrusted-version-dll", 2048)),
            ("ReadyOrNot/Binaries/Win64/version_mod.ini", Encoding.UTF8.GetBytes("[Settings]\r\nEnabled=1\r\n")),
        };

        if (includeCompanionPak)
        {
            var pakBytes = BuildPakBytes($"dll-companion:{fileName}", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Mods/DllCompanion.uasset"]);
            entries.Add(("pakchunk99-Mods_DllCompanion_P.pak", pakBytes));
        }

        return WriteZip(Path.Combine(DownloadsDir, fileName), entries);
    }

    public string CreateBundledUe4ssModZip(string fileName, string pakName)
    {
        var pakBytes = BuildPakBytes($"bundled-ue4ss:{fileName}", RootMount, [$"ReadyOrNot/Content/ReadyOrNot/Mods/{SanitizeIdentifier(pakName)}.uasset"]);
        var entries = new (string Path, byte[] Data)[]
        {
            (pakName, pakBytes),
            ("ReadyOrNot/Binaries/Win64/dwmapi.dll", FakePeBytes("bundled-ue4ss-proxy", 1500)),
            ("ReadyOrNot/Binaries/Win64/ue4ss/UE4SS.dll", FakePeBytes("bundled-ue4ss-core", 4000)),
            ("ReadyOrNot/Binaries/Win64/ue4ss/UE4SS-settings.ini", Encoding.UTF8.GetBytes("[General]\r\nEnableHotReloadSystem=1\r\n")),
            ("ReadyOrNot/Binaries/Win64/ue4ss/Mods/BPModLoaderMod/Scripts/main.lua", Encoding.UTF8.GetBytes("-- bp loader\n")),
            ("ReadyOrNot/Binaries/Win64/ue4ss/Mods/Keybinds/Scripts/main.lua", Encoding.UTF8.GetBytes("-- keybinds\n")),
            ("ReadyOrNot/Binaries/Win64/ue4ss/Mods/mods.txt", Encoding.UTF8.GetBytes("BPModLoaderMod : 1\r\nKeybinds : 1\r\n")),
        };

        return WriteZip(Path.Combine(DownloadsDir, fileName), entries);
    }

    public string CreatePathTraversalZip(
        string fileName,
        IReadOnlyList<string> maliciousEntries,
        string? subFolder = null,
        string? benignPakName = null)
    {
        var entries = new List<(string Path, byte[] Data)>();
        if (!string.IsNullOrWhiteSpace(benignPakName))
        {
            var pakBytes = BuildPakBytes($"benign:{fileName}", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Mods/Benign.uasset"]);
            entries.Add((benignPakName, pakBytes));
        }

        foreach (var bad in maliciousEntries)
            entries.Add((bad, Encoding.UTF8.GetBytes("MALICIOUS-TRAVERSAL-PAYLOAD")));

        var dir = string.IsNullOrWhiteSpace(subFolder) ? DownloadsDir : Path.Combine(DownloadsDir, subFolder);
        return WriteZip(Path.Combine(dir, fileName), entries);
    }

    public string CreateMultiVariantZip(string fileName)
    {
        var optA = BuildPakBytes("variant:with-bomb", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Characters/Vest/T_Vest_Bomb.uasset"]);
        var optB = BuildPakBytes("variant:without-bomb", RootMount, ["ReadyOrNot/Content/ReadyOrNot/Characters/Vest/T_Vest_Clean.uasset"]);
        var entries = new (string Path, byte[] Data)[]
        {
            ("With Bomb/pakchunk99-Mods_Vest_P.pak", optA),
            ("Without Bomb/pakchunk99-Mods_Vest_P.pak", optB),
        };

        return WriteZip(Path.Combine(DownloadsDir, fileName), entries, explicitFolders: ["With Bomb", "Without Bomb"]);
    }

    public string CreateUnknownRonbankZip(string fileName)
    {
        var dllBytes = FakePe64Bytes($"{RonbankPaths.ContentMark}|untrusted-unknown-build|{fileName}", 4096);
        return WriteZip(Path.Combine(DownloadsDir, fileName), [(RonbankPaths.DllName, dllBytes)]);
    }

    public string CreateUnknownReShadeZip(string fileName)
    {
        var dllBytes = FakePe64Bytes($"{ReShadePaths.ContentMark}|untrusted-unknown-build|{fileName}", 4096);
        return WriteZip(Path.Combine(DownloadsDir, fileName), [(ReShadePaths.DllName, dllBytes)]);
    }

    public string CreateUe4ssOnlyZip(string fileName)
    {
        var entries = new (string Path, byte[] Data)[]
        {
            ("ReadyOrNot/Binaries/Win64/dwmapi.dll", FakePeBytes("ue4ss-only-proxy", 1500)),
            ("ReadyOrNot/Binaries/Win64/ue4ss/UE4SS.dll", FakePeBytes("ue4ss-only-core", 4000)),
            ("ReadyOrNot/Binaries/Win64/ue4ss/UE4SS-settings.ini", Encoding.UTF8.GetBytes("[General]\r\nEnableHotReloadSystem=1\r\n")),
            ("ReadyOrNot/Binaries/Win64/ue4ss/Mods/BPModLoaderMod/Scripts/main.lua", Encoding.UTF8.GetBytes("-- bp loader\n")),
            ("ReadyOrNot/Binaries/Win64/ue4ss/Mods/Keybinds/Scripts/main.lua", Encoding.UTF8.GetBytes("-- keybinds\n")),
            ("ReadyOrNot/Binaries/Win64/ue4ss/Mods/mods.txt", Encoding.UTF8.GetBytes("BPModLoaderMod : 1\r\nKeybinds : 1\r\n")),
        };

        return WriteZip(Path.Combine(DownloadsDir, fileName), entries);
    }

    // ---- Sandbox initialization ------------------------------------------------------------------------------

    private void InitializeSandboxLayout()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(SteamApps);
        Directory.CreateDirectory(GameRoot);
        Directory.CreateDirectory(LocalAppData);
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(LibraryRoot);
        Directory.CreateDirectory(DownloadsDir);
        Directory.CreateDirectory(TempDir);

        File.WriteAllText(
            Path.Combine(Root, ".mg-cli-sandbox"),
            "Isolated Ready or Not CLI test sandbox. Safe to delete.\n",
            new UTF8Encoding(false));

        WriteSteamFiles();

        var stockPak = BuildPakBytes("stock:pakchunk0", RootMount, [
            "ReadyOrNot/Content/ReadyOrNot/UI/HUD/W_HUD.uasset",
            "ReadyOrNot/Content/ReadyOrNot/UI/MainMenu/W_MainMenu.uasset",
        ]);

        var gameFiles = new (string Rel, byte[] Bytes)[]
        {
            ("ReadyOrNot.exe", []),
            ("Manifest_NonUFSFiles_Win64.txt", Encoding.UTF8.GetBytes("Manifest_NonUFSFiles_Win64.txt\n")),
            ("Engine/Binaries/ThirdParty/Steamworks/Steamv153/Win64/steam_api64.dll", FakePeBytes("steam_api64", 512)),
            ("ReadyOrNot/Binaries/Win64/ReadyOrNotSteam-Win64-Shipping.exe", FakePeBytes("shipping-steam", 512)),
            ("ReadyOrNot/Binaries/Win64/ReadyOrNot-Win64-Shipping.exe", FakePeBytes("shipping", 512)),
            ("ReadyOrNot/Content/Paks/pakchunk0-Windows.pak", stockPak),
            ("ReadyOrNot/Content/FMOD/Desktop/Master.bank", Encoding.ASCII.GetBytes("RIFF\x40\x1F\x00\x00FEV FMT stock-master")),
            ("ReadyOrNot/Content/FMOD/Desktop/Master.strings.bank", Encoding.ASCII.GetBytes("RIFF\x40\x1F\x00\x00FEV FMT stock-strings")),
            ("ReadyOrNot/Content/FMOD/Desktop/Weapons.bank", Encoding.ASCII.GetBytes("RIFF\x40\x1F\x00\x00FEV FMT stock-weapons")),
            ("ReadyOrNot/Content/Movies/ReadyOrNot_StartupMovie.mp4", Encoding.ASCII.GetBytes("\x00\x00\x00\x18ftypmp42stock-movie")),
            ("ReadyOrNot/Content/VO/SWATJudge/arrest_001.ogg", Encoding.ASCII.GetBytes("OggS\x00\x02stock-vo")),
        };

        var minute = 0;
        foreach (var (rel, bytes) in gameFiles)
            WriteFile(Path.Combine(GameRoot, rel.Replace('/', Path.DirectorySeparatorChar)), bytes, InstalledAt.AddMinutes(minute++));

        var saveFiles = new (string Rel, byte[] Bytes)[]
        {
            ("Saved/SaveGames/MetaGameProfile.sav", Encoding.ASCII.GetBytes("GVAS\x03\x00\x00\x00player-save")),
            ("Saved/Config/Windows/GameUserSettings.ini", Encoding.UTF8.GetBytes("[/Script/Engine.GameUserSettings]\r\nFullscreenMode=1\r\n")),
            ("Saved/Logs/ReadyOrNot.log", Encoding.UTF8.GetBytes("LogInit: Sandbox ready.\r\n")),
        };

        foreach (var (rel, bytes) in saveFiles)
            WriteFile(Path.Combine(LocalAppData, rel.Replace('/', Path.DirectorySeparatorChar)), bytes, LastPlayedAt.AddMinutes(minute++));
    }

    private void WriteSteamFiles()
    {
        static string Quote(string path) => path.Replace("\\", "\\\\");
        var updatedSeconds = new DateTimeOffset(InstalledAt).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var playedSeconds = new DateTimeOffset(LastPlayedAt).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        File.WriteAllText(
            Path.Combine(SteamApps, "libraryfolders.vdf"),
            $$"""
            "libraryfolders"
            {
            	"0"
            	{
            		"path"		"{{Quote(SteamLibrary)}}"
            		"label"		""
            		"contentid"		"4208737164771530297"
            		"totalsize"		"0"
            		"update_clean_bytes_tally"		"0"
            		"time_last_update_verified"		"{{updatedSeconds}}"
            		"apps"
            		{
            			"{{GameFolders.SteamAppId}}"		"55834574848"
            		}
            	}
            }
            """.ReplaceLineEndings("\n"),
            new UTF8Encoding(false));

        File.WriteAllText(
            Path.Combine(SteamApps, $"appmanifest_{GameFolders.SteamAppId}.acf"),
            $$"""
            "AppState"
            {
            	"appid"		"{{GameFolders.SteamAppId}}"
            	"universe"		"1"
            	"name"		"Ready or Not"
            	"StateFlags"		"4"
            	"installdir"		"Ready Or Not"
            	"LastUpdated"		"{{updatedSeconds}}"
            	"LastPlayed"		"{{playedSeconds}}"
            	"SizeOnDisk"		"55834574848"
            	"StagingSize"		"0"
            	"buildid"		"{{BuildId}}"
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
            """.ReplaceLineEndings("\n"),
            new UTF8Encoding(false));
    }

    // ---- Process / dotnet discovery --------------------------------------------------------------------------

    private static (string FileName, string[] PrefixArgs) ResolveCliLaunchSpec()
    {
        var baseDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var exeName = OperatingSystem.IsWindows() ? "mirrorgun-cli.exe" : "mirrorgun-cli";

        // 1. Sibling artifacts-path layout: .../bin/RonMods.Cli.Tests/<cfg> -> .../bin/RonMods.Cli/<cfg>
        var testProjectBin = Directory.GetParent(baseDir);
        var artifactsBinRoot = testProjectBin?.Parent;
        if (testProjectBin is not null && artifactsBinRoot is not null)
        {
            var siblingDir = Path.Combine(artifactsBinRoot.FullName, "RonMods.Cli", Path.GetFileName(baseDir));
            var siblingExe = Path.Combine(siblingDir, exeName);
            if (File.Exists(siblingExe) && File.Exists(Path.Combine(siblingDir, "mirrorgun-cli.runtimeconfig.json")))
                return (siblingExe, []);
        }

        // 2. Standard repository layout: tests/RonMods.Cli.Tests/bin/<Configuration>/<Tfm> -> src/RonMods.Cli/bin/<Configuration>/<Tfm>
        var tfm = Path.GetFileName(baseDir);
        var configDir = Directory.GetParent(baseDir);
        var binDir = configDir?.Parent;
        var testProjDir = binDir?.Parent;
        var testsDir = testProjDir?.Parent;
        var repoRoot = testsDir?.Parent;
        if (configDir is not null && repoRoot is not null)
        {
            var standardDir = Path.Combine(repoRoot.FullName, "src", "RonMods.Cli", "bin", configDir.Name, tfm);
            var standardExe = Path.Combine(standardDir, exeName);
            if (File.Exists(standardExe) && File.Exists(Path.Combine(standardDir, "mirrorgun-cli.runtimeconfig.json")))
                return (standardExe, []);
        }

        // 3. Fallback: invoke mirrorgun-cli.dll in AppContext.BaseDirectory via the active .NET 10 host.
        var cliDll = Path.Combine(baseDir, "mirrorgun-cli.dll");
        var depsFile = Path.Combine(baseDir, "RonMods.Cli.Tests.deps.json");
        var runtimeConfig = Path.Combine(baseDir, "RonMods.Cli.Tests.runtimeconfig.json");
        var dotnetExe = ResolveActiveDotnetExecutable();
        return (dotnetExe, ["exec", "--depsfile", depsFile, "--runtimeconfig", runtimeConfig, cliDll]);
    }

    private static string? ResolveActiveDotnetRoot()
    {
        var coreLib = typeof(object).Assembly.Location;
        if (string.IsNullOrWhiteSpace(coreLib))
            return null;

        // <dotnetRoot>/shared/Microsoft.NETCore.App/<version>/System.Private.CoreLib.dll
        var versionDir = Directory.GetParent(coreLib);
        var frameworkDir = versionDir?.Parent;
        var sharedDir = frameworkDir?.Parent;
        var dotnetRoot = sharedDir?.Parent?.FullName;
        if (string.IsNullOrWhiteSpace(dotnetRoot))
            return null;

        var hostName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        return File.Exists(Path.Combine(dotnetRoot, hostName)) ? dotnetRoot : null;
    }

    private static string ResolveActiveDotnetExecutable()
    {
        if (ResolveActiveDotnetRoot() is { } root)
            return Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        return OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
    }

    // ---- File / zip / minimal UE v11 pak helpers -------------------------------------------------------------

    private static string WriteZip(
        string destinationPath,
        IReadOnlyList<(string Path, byte[] Data)> entries,
        IReadOnlyList<string>? explicitFolders = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        var entryTime = new DateTimeOffset(2026, 11, 2, 9, 30, 0, TimeSpan.Zero);
        using var stream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8);

        if (explicitFolders is not null)
        {
            foreach (var folder in explicitFolders)
                zip.CreateEntry(folder.TrimEnd('/') + "/").LastWriteTime = entryTime;
        }

        foreach (var (path, data) in entries)
        {
            var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
            entry.LastWriteTime = entryTime;
            using var target = entry.Open();
            target.Write(data);
        }

        return destinationPath;
    }

    private static byte[] FakePeBytes(string label, int size)
    {
        var bytes = new byte[Math.Max(size, 64)];
        var header = Encoding.ASCII.GetBytes($"MZ\x90\x00|mg-sandbox|{label}|");
        header.CopyTo(bytes, 0);
        return bytes;
    }

    private static byte[] FakePe64Bytes(string marker, int size)
    {
        const int peOffset = 0x80;
        const int markerOffset = 0xA0;
        var markerBytes = Encoding.ASCII.GetBytes(marker);
        var bytes = new byte[Math.Max(size, markerOffset + markerBytes.Length + 16)];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x3C), peOffset);
        "PE\0\0"u8.CopyTo(bytes.AsSpan(peOffset));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(peOffset + 4), 0x8664); // IMAGE_FILE_MACHINE_AMD64
        markerBytes.CopyTo(bytes.AsSpan(markerOffset));
        return bytes;
    }

    private static string SanitizeIdentifier(string value) =>
        new([.. value.Where(char.IsAsciiLetterOrDigit).DefaultIfEmpty('X')]);

    private static void WriteFile(string path, byte[] bytes, DateTime? lastWriteUtc = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        if (lastWriteUtc is { } time)
            File.SetLastWriteTimeUtc(path, time);
    }

    /// <summary>
    /// Builds a valid uncompressed Unreal Engine v11 .pak archive readable by RonMods.Paks.PakReader.
    /// </summary>
    private static byte[] BuildPakBytes(string label, string mountPoint, IReadOnlyList<string> assetPaths)
    {
        var prefix = NormalizeMountPrefix(mountPoint);
        var assets = new List<(string Path, byte[] Data)>(assetPaths.Count * 2);
        foreach (var fullAsset in assetPaths)
        {
            var rel = fullAsset.StartsWith(prefix, StringComparison.Ordinal) ? fullAsset[prefix.Length..] : fullAsset;
            var uassetBytes = Encoding.UTF8.GetBytes($"UASSET|{label}|{fullAsset}");
            var uexpPath = Path.ChangeExtension(rel, ".uexp").Replace('\\', '/');
            var uexpBytes = Encoding.UTF8.GetBytes($"UEXP|{label}|{fullAsset}");
            assets.Add((rel, uassetBytes));
            assets.Add((uexpPath, uexpBytes));
        }

        return WritePakV11(mountPoint, assets, Fnv1a(label));
    }

    private static string NormalizeMountPrefix(string mount)
    {
        var path = mount.Replace('\\', '/');
        while (path.StartsWith("../", StringComparison.Ordinal))
            path = path[3..];
        return path.TrimStart('/');
    }

    private static byte[] WritePakV11(string mountPoint, IReadOnlyList<(string Path, byte[] Data)> assets, ulong pathHashSeed)
    {
        const uint pakMagic = 0x5A6F12E1;
        const int pakVersion = 11;

        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file, Encoding.ASCII, leaveOpen: true);
        using var encodedEntries = new MemoryStream();
        using var encoded = new BinaryWriter(encodedEntries, Encoding.ASCII, leaveOpen: true);
        var locations = new List<(string Path, int Location)>(assets.Count);

        foreach (var (path, data) in assets)
        {
            var recordOffset = file.Position;
            locations.Add((path, checked((int)encodedEntries.Position)));

            writer.Write(0L);
            writer.Write((long)data.Length);
            writer.Write((long)data.Length);
            writer.Write(0u);
            writer.Write(SHA1.HashData(data));
            writer.Write((byte)0);
            writer.Write(0u);
            writer.Write(data);

            encoded.Write(0xE0000000u);
            encoded.Write(checked((uint)recordOffset));
            encoded.Write((uint)data.Length);
        }

        var indexOffset = file.Position;
        var encodedBytes = encodedEntries.ToArray();
        var pathHashIndex = BuildPathHashIndex(locations, pathHashSeed);
        var fullDirectoryIndex = BuildFullDirectoryIndex(locations);
        var primarySize = FStringSize(mountPoint) + 4 + 8 + 2 * 4 + 2 * (8 + 8 + 20) + 4 + encodedBytes.Length + 4;
        var pathHashIndexOffset = indexOffset + primarySize;
        var fullDirectoryIndexOffset = pathHashIndexOffset + pathHashIndex.Length;

        using var primaryStream = new MemoryStream();
        using (var primary = new BinaryWriter(primaryStream, Encoding.ASCII, leaveOpen: true))
        {
            WriteFString(primary, mountPoint);
            primary.Write(assets.Count);
            primary.Write(pathHashSeed);
            primary.Write(1);
            primary.Write(pathHashIndexOffset);
            primary.Write((long)pathHashIndex.Length);
            primary.Write(SHA1.HashData(pathHashIndex));
            primary.Write(1);
            primary.Write(fullDirectoryIndexOffset);
            primary.Write((long)fullDirectoryIndex.Length);
            primary.Write(SHA1.HashData(fullDirectoryIndex));
            primary.Write(encodedBytes.Length);
            primary.Write(encodedBytes);
            primary.Write(0);
        }

        var primaryBytes = primaryStream.ToArray();
        writer.Write(primaryBytes);
        writer.Write(pathHashIndex);
        writer.Write(fullDirectoryIndex);

        writer.Write(new byte[16]);
        writer.Write((byte)0);
        writer.Write(pakMagic);
        writer.Write(pakVersion);
        writer.Write(indexOffset);
        writer.Write((long)primaryBytes.Length);
        writer.Write(SHA1.HashData(primaryBytes));
        writer.Write(new byte[5 * 32]);
        writer.Flush();
        return file.ToArray();
    }

    private static byte[] BuildPathHashIndex(List<(string Path, int Location)> locations, ulong seed)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(locations.Count);
        foreach (var (path, location) in locations)
        {
            var hash = 0xcbf29ce484222325UL + seed;
            foreach (var b in Encoding.Unicode.GetBytes(path.ToLowerInvariant()))
            {
                hash ^= b;
                hash *= 0x00000100000001b3UL;
            }
            writer.Write(hash);
            writer.Write(location);
        }
        writer.Write(0);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] BuildFullDirectoryIndex(List<(string Path, int Location)> locations)
    {
        var directories = new SortedDictionary<string, SortedDictionary<string, int>>(StringComparer.Ordinal);
        foreach (var (path, location) in locations)
        {
            var slash = path.LastIndexOf('/');
            var directory = slash < 0 ? "/" : path[..(slash + 1)];
            var name = path[(slash + 1)..];
            for (var parent = directory; ;)
            {
                if (!directories.ContainsKey(parent))
                    directories[parent] = new SortedDictionary<string, int>(StringComparer.Ordinal);
                if (parent == "/") break;
                var cut = parent.LastIndexOf('/', parent.Length - 2);
                parent = cut < 0 ? "/" : parent[..(cut + 1)];
            }
            directories[directory][name] = location;
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(directories.Count);
        foreach (var (directory, files) in directories)
        {
            WriteFString(writer, directory);
            writer.Write(files.Count);
            foreach (var (name, location) in files)
            {
                WriteFString(writer, name);
                writer.Write(location);
            }
        }
        writer.Flush();
        return stream.ToArray();
    }

    private static bool IsAscii(string text) => text.All(c => c < 128);

    private static int FStringSize(string text) =>
        text.Length == 0 ? 4 : IsAscii(text) ? 4 + text.Length + 1 : 4 + 2 * (text.Length + 1);

    private static void WriteFString(BinaryWriter writer, string text)
    {
        if (text.Length == 0)
        {
            writer.Write(0);
        }
        else if (IsAscii(text))
        {
            writer.Write(text.Length + 1);
            writer.Write(Encoding.ASCII.GetBytes(text));
            writer.Write((byte)0);
        }
        else
        {
            writer.Write(-(text.Length + 1));
            writer.Write(Encoding.Unicode.GetBytes(text));
            writer.Write((ushort)0);
        }
    }

    private static ulong Fnv1a(string text)
    {
        var hash = 0xcbf29ce484222325UL;
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            hash ^= b;
            hash *= 0x00000100000001b3UL;
        }
        return hash;
    }

    // ---- Cleanup ---------------------------------------------------------------------------------------------

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        for (var i = _owned.Count - 1; i >= 0; i--)
        {
            try { _owned[i].Dispose(); }
            catch { }
        }
        _owned.Clear();

        DeleteTree(Root);
    }

    private static void DeleteTree(string folder)
    {
        if (!Directory.Exists(folder))
            return;

        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    var attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                }

                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 7)
            {
                Thread.Sleep(100 * (attempt + 1));
            }
        }
    }
}

public sealed record DeployedPakInfo(int Slot, string ModFolder, string PakFileName, string FullPath);

public sealed record CliRunResult(int ExitCode, string Stdout, string Stderr)
{
    public ControlResponse ParseJsonResponse()
    {
        var raw = Stdout.Trim();
        Assert.False(string.IsNullOrWhiteSpace(raw), $"Expected JSON on stdout, but stdout was empty. ExitCode={ExitCode}, Stderr={Stderr}");
        var response = JsonSerializer.Deserialize<ControlResponse>(raw, ControlProtocol.Json);
        Assert.NotNull(response);
        return response!;
    }
}

/// <summary>
/// Live in-process <see cref="IModManager"/> wired to a <see cref="ControlPipeServer"/> (mirroring GUI hot-reload hosting).
/// </summary>
public sealed class HostedPipeInstance : IDisposable
{
    private readonly IDisposable _managerResources;
    private readonly IDisposable _envScope;
    private readonly Lock _historyGate = new();
    private readonly List<ManagerState> _snapshots = [];
    private int _stateChangedCount;
    private bool _disposed;

    internal HostedPipeInstance(
        CliSandboxFixture sandbox,
        IAppPaths paths,
        IModManager manager,
        IDisposable managerResources,
        IDisposable envScope)
    {
        Sandbox = sandbox;
        Paths = paths;
        Manager = manager;
        _managerResources = managerResources;
        _envScope = envScope;

        Manager.StateChanged += OnStateChanged;
        Dispatcher = new ControlDispatcher(manager, paths.DataRoot, "gui-pipe", () => "1.8.1-test");
        Server = new ControlPipeServer(paths.DataRoot, Dispatcher);
    }

    public CliSandboxFixture Sandbox { get; }
    public IAppPaths Paths { get; }
    public IModManager Manager { get; }
    public ControlDispatcher Dispatcher { get; }
    public ControlPipeServer Server { get; }

    public int StateChangedCount => Volatile.Read(ref _stateChangedCount);

    public IReadOnlyList<ManagerState> StateSnapshots
    {
        get
        {
            lock (_historyGate)
                return [.. _snapshots];
        }
    }

    public void StartListening() => Server.Listen();

    private void OnStateChanged(object? sender, ManagerState state)
    {
        Interlocked.Increment(ref _stateChangedCount);
        lock (_historyGate)
            _snapshots.Add(state);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        Manager.StateChanged -= OnStateChanged;
        Server.Dispose();
        _managerResources.Dispose();
        _envScope.Dispose();
    }
}

internal sealed class EnvironmentScope : IDisposable
{
    private static readonly string[] TrackedKeys =
    [
        "RONMODS_GAME",
        "RONMODS_LOCALAPPDATA",
        "RONMODS_DATA",
        "RONMODS_LIBRARY",
        "RONMODS_SANDBOX",
        "RONMODS_PROGRAM",
        "RONMODS_VORTEXDATA",
    ];

    private readonly Dictionary<string, string?> _previous = new(StringComparer.Ordinal);
    private bool _disposed;

    public EnvironmentScope(IReadOnlyDictionary<string, string> overrides)
    {
        foreach (var key in TrackedKeys)
        {
            _previous[key] = Environment.GetEnvironmentVariable(key);
            Environment.SetEnvironmentVariable(key, overrides.TryGetValue(key, out var value) ? value : null);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        foreach (var (key, value) in _previous)
            Environment.SetEnvironmentVariable(key, value);
    }
}

/// <summary>
/// Wraps <see cref="GameLocator"/> for in-process pipe host tests so a real Ready or Not game running
/// on the developer machine does not interfere with sandboxed deployment tests.
/// </summary>
internal sealed class SandboxGameLocator(IGameLocator inner) : IGameLocator
{
    public bool GameRunning { get; set; }
    public GameInstall? Detect() => inner.Detect();
    public GameInstall? FromFolder(string folder) => inner.FromFolder(folder);
    public bool IsGameRunning() => GameRunning;
    public void Launch() => inner.Launch();
    public void VerifyFiles() => inner.VerifyFiles();
    public IReadOnlySet<string>? OriginalFiles(GameInstall game) => inner.OriginalFiles(game);
    public string TempFolder => inner.TempFolder;
    public bool IsKnownToSteam(GameInstall game) => inner.IsKnownToSteam(game);
}
