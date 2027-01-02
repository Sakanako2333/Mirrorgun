using System.Text.Json;
using RonMods.Contracts;
using RonMods.Game;

namespace RonMods.Cli;

/// <summary>
/// Configures RONMODS_DATA / RONMODS_PROGRAM before constructing <see cref="AppPaths"/> so headless
/// CLI runs compute the exact same <see cref="IAppPaths.DefaultLibraryRoot"/> as Mirrorgun.exe
/// and never dirty settings.json. Restores any modified environment variables on <see cref="Dispose"/>.
/// </summary>
internal sealed class CliAppPaths : IDisposable
{
    public const string DataEnvVar = "RONMODS_DATA";
    public const string ProgramEnvVar = "RONMODS_PROGRAM";
    private const string GuiExeName = "Mirrorgun.exe";
    private const string PointerFileName = "library-location.json";
    private const string SettingsFileName = "settings.json";

    private readonly string? _previousDataEnv;
    private readonly string? _previousProgramEnv;
    private bool _disposed;

    private CliAppPaths(AppPaths paths, bool isDataRootRedirected, string? previousDataEnv, string? previousProgramEnv)
    {
        Paths = paths;
        IsDataRootRedirected = isDataRootRedirected;
        _previousDataEnv = previousDataEnv;
        _previousProgramEnv = previousProgramEnv;
    }

    public AppPaths Paths { get; }

    public string DataRoot => Paths.DataRoot;

    public string? ProgramFolder => Paths.ProgramFolder;

    /// <summary>True when --data-root or RONMODS_DATA redirected DataRoot away from the default user folder.</summary>
    public bool IsDataRootRedirected { get; }

    public static CliAppPaths Create(string? dataRootArg, string? programDirArg)
    {
        var previousDataEnv = Environment.GetEnvironmentVariable(DataEnvVar);
        var previousProgramEnv = Environment.GetEnvironmentVariable(ProgramEnvVar);

        try
        {
            var defaultDataRoot = NormalizeOverride(GetDefaultDataRoot());
            bool isDataRedirected;

            if (!string.IsNullOrWhiteSpace(dataRootArg))
            {
                var normalizedArg = NormalizeOverride(dataRootArg);
                if (string.Equals(normalizedArg, defaultDataRoot, StringComparison.OrdinalIgnoreCase))
                {
                    isDataRedirected = false;
                    if (!string.IsNullOrEmpty(previousDataEnv))
                        Environment.SetEnvironmentVariable(DataEnvVar, null);
                }
                else
                {
                    Environment.SetEnvironmentVariable(DataEnvVar, normalizedArg);
                    isDataRedirected = true;
                }
            }
            else if (!string.IsNullOrWhiteSpace(previousDataEnv))
            {
                var normalizedEnv = NormalizeOverride(previousDataEnv);
                if (string.Equals(normalizedEnv, defaultDataRoot, StringComparison.OrdinalIgnoreCase))
                {
                    isDataRedirected = false;
                    Environment.SetEnvironmentVariable(DataEnvVar, null);
                }
                else
                {
                    isDataRedirected = true;
                }
            }
            else
            {
                isDataRedirected = false;
            }

            if (!string.IsNullOrWhiteSpace(programDirArg))
                Environment.SetEnvironmentVariable(ProgramEnvVar, NormalizeOverride(programDirArg));

            var hasProgramOverride = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ProgramEnvVar));

            if (!hasProgramOverride && !isDataRedirected)
            {
                if (TryInferProgramFolder(Environment.ProcessPath, defaultDataRoot) is { } inferred)
                    Environment.SetEnvironmentVariable(ProgramEnvVar, inferred);
            }

            return new CliAppPaths(new AppPaths(), isDataRedirected, previousDataEnv, previousProgramEnv);
        }
        catch
        {
            Environment.SetEnvironmentVariable(DataEnvVar, previousDataEnv);
            Environment.SetEnvironmentVariable(ProgramEnvVar, previousProgramEnv);
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Environment.SetEnvironmentVariable(DataEnvVar, _previousDataEnv);
        Environment.SetEnvironmentVariable(ProgramEnvVar, _previousProgramEnv);
    }

    /// <summary>
    /// Infers the Mirrorgun.exe installation folder from existing user records in <paramref name="defaultDataRoot"/>
    /// (library-location.json first, then settings.json). Never guesses from unrelated directories once user data exists;
    /// falls back to the CLI's own directory only on a brand-new install with neither record file. Purely read-only.
    /// </summary>
    internal static string? TryInferProgramFolder(string? cliProcessPath, string defaultDataRoot)
    {
        var pointerPath = Path.Combine(defaultDataRoot, PointerFileName);
        var settingsPath = Path.Combine(defaultDataRoot, SettingsFileName);
        var hasPointer = File.Exists(pointerPath);
        var hasSettings = File.Exists(settingsPath);

        if (hasPointer)
        {
            var fromPointer = ReadJsonStringProperty(pointerPath, "path");
            if (TryProgramFolderFromLibraryPath(fromPointer) is { } dir)
                return dir;
        }

        if (hasSettings)
        {
            var fromSettings = ReadJsonStringProperty(settingsPath, "libraryRoot");
            if (TryProgramFolderFromLibraryPath(fromSettings) is { } dir)
                return dir;
        }

        // Existing user data without a matching portable Mirrorgun.exe: never guess from CLI location
        // (e.g. a build folder dist\fork-win-x64\ could otherwise trigger ModStore's auto library move).
        if (hasPointer || hasSettings)
            return null;

        return FindGuiInSameDirectory(cliProcessPath);
    }

    private static string? FindGuiInSameDirectory(string? cliProcessPath)
    {
        if (string.IsNullOrWhiteSpace(cliProcessPath))
            return null;

        try
        {
            var exeDir = Path.GetDirectoryName(Path.GetFullPath(cliProcessPath));
            if (string.IsNullOrWhiteSpace(exeDir))
                return null;

            if (File.Exists(Path.Combine(exeDir, GuiExeName)))
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(exeDir));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    private static string? ReadJsonStringProperty(string jsonFilePath, string propertyName)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(jsonFilePath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase)
                    && prop.Value.ValueKind == JsonValueKind.String)
                {
                    return prop.Value.GetString();
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        return null;
    }

    private static string? TryProgramFolderFromLibraryPath(string? libraryPath)
    {
        if (string.IsNullOrWhiteSpace(libraryPath) || !Path.IsPathFullyQualified(libraryPath))
            return null;

        try
        {
            var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryPath));
            if (!string.Equals(Path.GetFileName(trimmed), IAppPaths.LibraryFolderName, StringComparison.OrdinalIgnoreCase))
                return null;

            var programDir = Path.GetDirectoryName(trimmed);
            if (string.IsNullOrWhiteSpace(programDir))
                return null;

            if (File.Exists(Path.Combine(programDir, GuiExeName)))
                return Path.TrimEndingDirectorySeparator(programDir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        return null;
    }

    internal static string GetDefaultDataRoot()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(local) && OperatingSystem.IsWindows())
            local = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(local))
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
            local = !string.IsNullOrWhiteSpace(profile)
                ? (OperatingSystem.IsWindows() ? Path.Combine(profile, "AppData", "Local") : Path.Combine(profile, ".local", "share"))
                : Path.GetTempPath();
        }
        return Path.Combine(local, "Mirrorgun");
    }

    internal static string NormalizeOverride(string raw)
    {
        var cleaned = raw.Trim().Trim('"').Trim();
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(cleaned));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return cleaned;
        }
    }
}
