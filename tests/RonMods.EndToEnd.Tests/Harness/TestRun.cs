using System.Globalization;

namespace RonMods.EndToEnd.Tests;

/// <summary>
/// The one folder this test run may write to, and the process-wide precautions.
/// RONMODS_E2E_TEMP moves the folder (for example onto another drive), RONMODS_E2E_KEEP=1 keeps it for inspection.
/// </summary>
internal static class TestRun
{
    private static readonly Lazy<string> RootFolder = new(CreateRoot);
    private static int _counter;

    public static string Root => RootFolder.Value;

    public static bool KeepFiles => Environment.GetEnvironmentVariable("RONMODS_E2E_KEEP") == "1";

    /// <summary>
    /// Makes the scenarios independent of the caller's shell: the RONMODS_* overrides are cleared (every scenario has
    /// its own sandbox and hands the paths over itself), and the temp folder moves into the run folder so that a module
    /// which uses the system temp folder still stays inside what this run cleans up.
    /// </summary>
    public static void PrepareProcess()
    {
        var root = Root;
        foreach (var name in new[] { "RONMODS_GAME", "RONMODS_LOCALAPPDATA", "RONMODS_DATA", "RONMODS_LIBRARY" })
            Environment.SetEnvironmentVariable(name, null);
        var temp = Path.Combine(root, "system-temp", "a", "b", "c");
        Directory.CreateDirectory(temp);
        foreach (var name in new[] { "TMPDIR", "TMP", "TEMP" })
            Environment.SetEnvironmentVariable(name, temp);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Cleanup();
    }

    /// <summary>A new empty folder below the run folder.</summary>
    public static string NewFolder(string name)
    {
        // Short on Windows, where the engine refuses paths over 260 characters and the sandbox itself is deep.
        var safe = new string([.. name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(OperatingSystem.IsWindows() ? 8 : 48)]);
        var folder = Path.Combine(Root, $"{Interlocked.Increment(ref _counter).ToString("000", CultureInfo.InvariantCulture)}-{safe}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static void Cleanup()
    {
        if (!RootFolder.IsValueCreated || KeepFiles) return;
        try
        {
            FileTools.DeleteTree(Root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not remove the test folder {Root}: {e.Message}");
        }
    }

    /// <summary>The path with every symbolic link resolved (/var is /private/var on macOS), so paths can be compared as text.</summary>
    public static string Canonical(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return full;
        var current = Path.GetPathRoot(full)!;
        foreach (var part in full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            var info = new DirectoryInfo(current);
            if (info.Exists && info.LinkTarget is not null)
                current = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? current;
        }
        return current;
    }

    public static bool SamePath(string? a, string? b)
    {
        if (a is null || b is null) return false;
        static string Clean(string p) => Canonical(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);
    }

    private static string CreateRoot()
    {
        var configured = Environment.GetEnvironmentVariable("RONMODS_E2E_TEMP");
        var parent = Canonical(string.IsNullOrWhiteSpace(configured) ? Path.GetTempPath() : configured);
        var root = Path.Combine(parent, $"ronmods-e2e-{Environment.ProcessId}-{DateTime.UtcNow:HHmmssfff}");
        Directory.CreateDirectory(root);
        return root;
    }
}
