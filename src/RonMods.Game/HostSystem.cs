using RonMods.Contracts;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace RonMods.Game;

internal enum RegistryRoot
{
    CurrentUser,
    LocalMachine,
}

/// <summary>
/// Everything this module asks of the machine apart from plain file access. Tests derive from it, so no test reads
/// the real registry, depends on the real process list, or starts a program.
/// </summary>
internal class HostSystem
{
    public const string DataVariable = "RONMODS_DATA";
    public const string LibraryVariable = "RONMODS_LIBRARY";
    public const string GameVariable = "RONMODS_GAME";
    public const string LocalAppDataVariable = "RONMODS_LOCALAPPDATA";
    public const string VortexVariable = "RONMODS_VORTEXDATA";
    public const string ProgramVariable = "RONMODS_PROGRAM";
    /// <summary>Unlike the others it forbids: see <see cref="IAppPaths.OnlyInside"/>.</summary>
    public const string SandboxVariable = "RONMODS_SANDBOX";

    public static HostSystem Current { get; } = new();

    public virtual bool IsWindows => OperatingSystem.IsWindows();

    public virtual string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public virtual string? ProgramPath => Environment.ProcessPath;
    public virtual string TempFolder => Path.GetTempPath();
    /// <summary>Folders that are copied to the cloud, as far as their programs say so.</summary>
    public virtual IReadOnlyList<string> SyncedFolders =>
        [.. new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }.Select(GetEnvironmentVariable).OfType<string>().Where(p => p.Length > 0).Distinct()];

    /// <summary>Empty when the system cannot tell.</summary>
    public virtual string LocalApplicationData =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>%AppData% and %ProgramData%. Empty off Windows.</summary>
    public virtual IReadOnlyList<string> ApplicationData => !IsWindows ? []
        : [.. new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.CommonApplicationData }.Select(f => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify)).Where(p => p.Length > 0)];

    /// <summary>Empty when the system cannot tell.</summary>
    public virtual string UserProfile =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>Code page used for Steam files that are not valid UTF-8 (written by very old clients or other tools).</summary>
    public virtual int AnsiCodePage => CultureInfo.CurrentCulture.TextInfo.ANSICodePage;

    /// <summary>
    /// One of the RONMODS_* variables as an absolute path; null when it is not set. A value that is not a usable
    /// path is returned as typed: the override still applies, so the real folders are never used in its place.
    /// </summary>
    public string? OverridePath(string variable)
    {
        var value = GetEnvironmentVariable(variable)?.Trim().Trim('"').Trim();
        if (string.IsNullOrEmpty(value)) return null;
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        }
        catch (Exception e) when (PathText.IsExpectedError(e))
        {
            return value;
        }
    }

    /// <summary>
    /// True while the game folder or the game's save folder is redirected, which only tests and development runs do.
    /// The copy of the game that Steam knows is then a different one, so nothing machine-wide may be used for it.
    /// </summary>
    public bool GameIsRedirected =>
        OverridePath(GameVariable) is not null || OverridePath(LocalAppDataVariable) is not null;

    /// <summary>%PUBLIC%, below which the game's built-in mod.io client keeps its downloads. Null when not applicable.</summary>
    public virtual string? PublicFolder
    {
        get
        {
            if (!IsWindows || GameIsRedirected) return null;
            var value = GetEnvironmentVariable("PUBLIC");
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
    }

    /// <summary>Null off Windows, and when the key or value does not exist or may not be read.</summary>
    public virtual string? ReadRegistryString(RegistryRoot root, string subKey, string valueName) =>
        OperatingSystem.IsWindows() ? ReadWindowsRegistry(root, subKey, valueName) : null;

    [SupportedOSPlatform("windows")]
    private static string? ReadWindowsRegistry(RegistryRoot root, string subKey, string valueName)
    {
        try
        {
            var hive = root == RegistryRoot.CurrentUser ? Registry.CurrentUser : Registry.LocalMachine;
            using var key = hive.OpenSubKey(subKey);
            return key?.GetValue(valueName) as string;
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>Mount points, used off Windows to tell whether two folders are on the same volume. Empty when unknown.</summary>
    public virtual IReadOnlyList<string> MountPoints()
    {
        try
        {
            return DriveInfo.GetDrives().Select(drive => drive.Name).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return [];
        }
    }

    /// <summary>Names of all other running processes, without ".exe". Empty when the system refuses to list them.</summary>
    public virtual IReadOnlyList<string> RunningProcessNames()
    {
        var names = new List<string>();
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException or UnauthorizedAccessException)
        {
            return names;
        }

        foreach (var process in processes)
        {
            try
            {
                if (process.Id != Environment.ProcessId) names.Add(process.ProcessName);
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // The process ended while the list was read.
            }
            finally
            {
                process.Dispose();
            }
        }

        return names;
    }

    /// <summary>Opens a URL with the shell, after making sure that this is a machine where that starts the right game.</summary>
    /// <exception cref="InvalidOperationException">Nothing was started; the message says why.</exception>
    /// <param name="purpose">Chinese verb phrase for the messages, e.g. "启动游戏".</param>
    public void ShellOpen(string url, string purpose)
    {
        if (!IsWindows)
            throw new InvalidOperationException(Trf($"这台电脑不是 Windows，不能通过 Steam {purpose}。没有启动任何程序。")).ForPlayer();
        if (GameIsRedirected)
            throw new InvalidOperationException(
                Trf($"游戏文件夹是用环境变量 {GameVariable} 或 {LocalAppDataVariable} 指定的测试目录，Steam 管理的是另一份游戏，所以没有通过 Steam {purpose}。")).ForPlayer();
        try
        {
            StartWithShell(url);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or PlatformNotSupportedException or FileNotFoundException)
        {
            throw new InvalidOperationException(
                Trf($"没能通过 Steam {purpose}：系统打不开 steam:// 链接。请确认 Steam 已经安装并且运行过，或者直接在 Steam 里{purpose}。"), e).ForPlayer();
        }
    }

    protected virtual void StartWithShell(string url)
    {
        using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}
