using RonMods.Contracts;

namespace RonMods.Game;

/// <summary>
/// The program's folders. Only computes paths; nothing is created or read. The RONMODS_* variables are read once,
/// when the object is made.
/// </summary>
public sealed class AppPaths : IAppPaths
{
    private readonly HostSystem _host;
    private readonly bool _dataRedirected;
    private readonly string? _libraryOverride;

    public AppPaths()
        : this(HostSystem.Current)
    {
    }

    internal AppPaths(HostSystem host)
    {
        _host = host;
        var data = host.OverridePath(HostSystem.DataVariable);
        _dataRedirected = data is not null;
        DataRoot = data ?? Path.Combine(LocalFolder(host), "Mirrorgun");
        GameLocalAppData = host.OverridePath(HostSystem.LocalAppDataVariable) ?? Path.Combine(LocalFolder(host), "ReadyOrNot");
        _libraryOverride = host.OverridePath(HostSystem.LibraryVariable);
        OnlyInside = host.OverridePath(HostSystem.SandboxVariable);
        // Vortex keeps its data for one player, or in the second place for all of them. A sandbox or a test run never looks at the real one.
        VortexFolders = host.OverridePath(HostSystem.VortexVariable) is { } vortex ? [vortex]
            : OnlyInside is not null || _dataRedirected || host.GameIsRedirected ? [] : [.. host.ApplicationData.Select(p => Path.Combine(p, "Vortex"))];
        // Only the published program: a test host or "dotnet" has a folder too, but not one to keep mods in.
        ProgramFolder = host.OverridePath(HostSystem.ProgramVariable)
            ?? (_dataRedirected || !string.Equals(Path.GetFileName(host.ProgramPath), "Mirrorgun.exe", StringComparison.OrdinalIgnoreCase) && !IsUpdateCopy(host.ProgramPath) ? null : Path.GetDirectoryName(host.ProgramPath));
    }

    private static bool IsUpdateCopy(string? program) => string.Equals(Path.GetFileName(program), "Mirrorgun.old.exe", StringComparison.OrdinalIgnoreCase);

    public string? ProgramFolder { get; }

    public string? ProgramFolderProblem(string? gameRoot)
    {
        if (ProgramFolder is not { } folder) return null;
        bool Inside(string? parent) => !string.IsNullOrWhiteSpace(parent)
            && (Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (Inside(_host.TempFolder))
            return Trf($"程序现在在临时文件夹里（{folder}），多半是直接从压缩包里打开的。Mod 会放在程序旁边，而临时文件夹随时会被清空。请先关掉程序，把压缩包解压到一个固定的文件夹，例如 D:\\Mirrorgun，再打开里面的 Mirrorgun.exe。");
        if (Inside(gameRoot) || folder.Replace('/', '\\').Contains("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase))
            return Trf($"程序现在在游戏文件夹里（{folder}）。Mod 会放在程序旁边，而 Steam 校验或游戏更新可能会动里面的文件。请先关掉程序，把它移到游戏文件夹外面，再打开。");
        if (_host.SyncedFolders.Any(Inside))
            return Trf($"程序现在在自动同步的文件夹里（{folder}）。Mod 会放在程序旁边，几十 GB 的文件会被上传到网盘。请先关掉程序，把它移到别的文件夹，例如 D:\\Mirrorgun，再打开。");
        return null;
    }

    public string DataRoot { get; }

    public string GameLocalAppData { get; }

    public string? OnlyInside { get; }

    public IReadOnlyList<string> VortexFolders { get; }

    public string DefaultLibraryRoot(string? gameRoot)
    {
        if (_libraryOverride is not null) return _libraryOverride;

        // A redirected data folder marks a test or development run. Its library stays inside that folder and never
        // goes to the top of the drive the game happens to be on.
        if (_dataRedirected && ProgramFolder is null) return Path.Combine(DataRoot, "Library");

        return ProgramFolder is { } program ? Path.Combine(program, IAppPaths.LibraryFolderName) : LegacyLibraryRoot(gameRoot);
    }

    public string LegacyLibraryRoot(string? gameRoot) =>
        Volumes.DefaultLibraryRoot(DataRoot, gameRoot, _host.IsWindows, _host.IsWindows ? [] : _host.MountPoints());

    private static string LocalFolder(HostSystem host)
    {
        if (host.LocalApplicationData is { Length: > 0 } known) return known;
        if (host.IsWindows && host.GetEnvironmentVariable("LOCALAPPDATA") is { Length: > 0 } fromVariable) return fromVariable;
        if (host.UserProfile is { Length: > 0 } profile)
            return host.IsWindows ? Path.Combine(profile, "AppData", "Local") : Path.Combine(profile, ".local", "share");
        return Path.GetTempPath();
    }
}
